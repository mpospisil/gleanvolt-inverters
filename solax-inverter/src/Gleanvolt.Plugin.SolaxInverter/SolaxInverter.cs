using System.Globalization;
using Gleanvolt.Inverters;
using Gleanvolt.Modbus;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Inverter;

namespace Gleanvolt.Plugin.SolaxInverter;

/// <summary>
/// A SolaX hybrid inverter as Gleanvolt sees it: the driver built into Gleanvolt up to 1.4, behind the inverter contract.
///
/// <list type="bullet">
/// <item><b>The hold</b> is a timed command the inverter ends by itself (<c>HoldCommandDuration</c>, 60 s): going quiet
/// and stopping write nothing, the command lapses within one duration.</item>
/// <item><b>Export off</b> is a lasting setting. The driver marks in the data directory that the zero is its own, so a
/// restarted plugin still says <c>HoldsExportOff</c> and Gleanvolt's next command hands the limit back.</item>
/// <item><b>Dry run</b> comes with each command: it writes nothing and answers what would have been done.</item>
/// </list>
/// </summary>
public sealed class SolaxInverter : PluginInverter, IRegisterSnapshotSource
{
    public const string DriverId = "solax";
    public const string DeviceName = "SolaX inverter";

    /// <summary>The status when the address answers, but as something else: the charger, most likely.</summary>
    public static readonly Words NotSolax = new(
        "The address answers, but not as a SolaX inverter: is it the charger's? Check the address on this page.",
        "Adresa odpovídá, ale ne jako střídač SolaX: není to adresa nabíječky? Zkontrolujte adresu na této stránce.");

    private static readonly InverterFeatures SolaxFeatures = new(HasBatteryHold: true, HasPhaseOutput: true, HasExportControl: true);

    private readonly ModbusDevice _device;
    private readonly PluginSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<SolaxInverter> _logger;
    private readonly SolaxInverterDriver _driver;
    private volatile string? _serial;
    private volatile bool _recognised;

    public SolaxInverter(ModbusDevice device, PluginSettings settings, DeviceStateStore state, TimeProvider time, ILoggerFactory loggers)
    {
        _device = device;
        _settings = settings;
        _time = time;
        _logger = loggers.CreateLogger<SolaxInverter>();
        _driver = new SolaxInverterDriver(new DeviceClient(device), new PluginDriverState(state), loggers, OptionsFrom(settings));
        settings.Address.Changed += AddressChanged;
        settings.UnitId.Changed += AddressChanged;
    }

    public override InverterFeatures Features => SolaxFeatures;

    public override InverterDevice Device
    {
        get
        {
            var address = _device.Address;
            return new(DriverId, ModelOf(_serial) ?? string.Empty, DeviceName, address?.Host ?? string.Empty,
                address?.Port ?? SolaxSearch.Port, _device.UnitId);
        }
    }

    /// <summary>The serial number, once read; null before.</summary>
    public string? SerialNumber => _serial;

    /// <summary>The model a serial number names, or null.</summary>
    public static string? ModelOf(string? serial) => SolaxModels.Inverter(serial)?.Model;

    /// <summary>How the plugin's settings tune the driver: seconds, watts and seconds, Gleanvolt's 1.4 defaults when unset.</summary>
    public static SolaxOptions OptionsFrom(PluginSettings settings)
    {
        var defaults = new SolaxOptions();
        return new SolaxOptions
        {
            HoldCommandDuration = Seconds(settings.Get("holdCommandDuration").Current) ?? defaults.HoldCommandDuration,
            HoldRetargetThresholdWatts = Number(settings.Get("holdRetargetThreshold").Current) ?? defaults.HoldRetargetThresholdWatts,
            ExportOffSpacing = Seconds(settings.Get("exportOffSpacing").Current) ?? defaults.ExportOffSpacing,
        };
    }

    public override async Task<InverterReading> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Before the driver, which wraps any failure of its read in one of its own.
            _ = _device.Address ?? throw new NoAddressException();
            await RecogniseOnceAsync(cancellationToken).ConfigureAwait(false);

            var read = await _driver.ReadAsync(cancellationToken).ConfigureAwait(false);
            await ReadSerialOnceAsync(cancellationToken).ConfigureAwait(false);

            var reading = new InverterReading(
                _time.GetUtcNow(),
                read.PvWatts,
                read.GridWatts,
                read.BatteryWatts,
                read.BatterySocPercent,
                read.InverterOutputPerPhase is { } phases ? new PhasePower(phases.L1, phases.L2, phases.L3) : null,
                HoldsExportOff: _driver.ExportControl.HoldsExportOff);

            LastReading = reading;
            Healthy();
            return reading;
        }
        catch (NoAddressException)
        {
            Problem(InverterText.NoAddress, ProviderStatusCodes.NotSetUp, needsOwner: true);
            throw;
        }
        catch (NotSolaxException)
        {
            _logger.LogWarning("The inverter's address answers, but not as a SolaX inverter.");
            Problem(NotSolax, ProviderStatusCodes.NotSetUp, needsOwner: true);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var reason = ex.InnerException?.Message ?? ex.Message;
            _logger.LogWarning("Reading the inverter failed: {Reason}", reason);
            Problem(InverterText.Unreachable.Format(reason), ProviderStatusCodes.Unreachable, needsOwner: false);
            throw;
        }
    }

    public override async Task<InverterHoldResult> SetBatteryHoldAsync(InverterHoldCommand command, CancellationToken cancellationToken)
    {
        var state = await _driver.BatteryHold
            .ApplyAsync(command.Hold, command.ActivePowerTargetWatts, _time.GetUtcNow(), command.DryRun, cancellationToken)
            .ConfigureAwait(false);
        RaiseChanged();
        return new InverterHoldResult(command.Id, null, state.Held, state.ActivePowerTargetWatts, state.ArmedAt, state.Wrote);
    }

    public override async Task<InverterExportResult> SetExportAsync(InverterExportCommand command, CancellationToken cancellationToken)
    {
        var target = command.Target switch
        {
            InverterExportTarget.On => ExportTarget.On,
            InverterExportTarget.Off => ExportTarget.Off,
            InverterExportTarget.Release => ExportTarget.Release,
            InverterExportTarget.Maximum => ExportTarget.Maximum,
            _ => ExportTarget.Unchanged,
        };

        var state = await _driver.ExportControl
            .ApplyAsync(target, command.DryRun, command.MaximumWatts, _time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        RaiseChanged();
        return new InverterExportResult(command.Id, state.ExportOn, state.Wrote, state.InverterAtZero, state.Error,
            state.LimitWatts, state.ReadWatts, state.RegisterWatts, _driver.ExportControl.HoldsExportOff);
    }

    /// <summary>
    /// Nothing to write: the hold lapses on the inverter's own timer within one command duration, and export off stays
    /// marked for Gleanvolt to hand back when it is heard from again.
    /// </summary>
    public override Task GleanvoltWentQuietAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Gleanvolt went quiet: the hold lapses on the inverter's own timer; nothing is written.");
        return Task.CompletedTask;
    }

    /// <summary>The registers the driver reads, the serial number cut to its model prefix.</summary>
    public Task<RegisterDump> TakeSnapshotAsync(CancellationToken cancellationToken) =>
        _device.UseAsync(client => RegisterSnapshot.TakeAsync(
            client,
            SolaxInverterDriver.Snapshot,
            new RegisterDump { Driver = DriverId, Family = ModelOf(_serial) is { } model ? $"SolaX {model}" : "SolaX" },
            cancellationToken), cancellationToken);

    /// <summary>
    /// What the inverter at <paramref name="address"/> is, read once: its model and its state of charge. Throws when it
    /// doesn't answer as a SolaX inverter: the charger's register at the same address reads a small number too, so the
    /// serial number's model prefix decides.
    /// </summary>
    public Task<string> CheckAsync(DeviceAddress address, byte unitId, CancellationToken cancellationToken) =>
        _device.AtAsync(address, unitId, async client =>
        {
            var probe = await new SolaxInverterDriver(client, new InMemoryDriverStateStore()).ProbeAsync(cancellationToken).ConfigureAwait(false);
            if (!probe.Recognised)
            {
                throw new InvalidOperationException(
                    $"it answers, but not as a SolaX inverter (its state of charge register reads {probe.Value}): is this the charger's address?");
            }

            var serial = await SolaxSearch.SerialAsync(client, cancellationToken).ConfigureAwait(false);
            return $"{ModelOf(serial) ?? "SolaX inverter"}{(serial is null ? string.Empty : $" ({serial})")}, {probe.Value} %";
        }, cancellationToken);

    // Once per address, the probe the Test uses: the charger's registers read too, and junk must not reach Gleanvolt.
    private async Task RecogniseOnceAsync(CancellationToken cancellationToken)
    {
        if (_recognised)
        {
            return;
        }

        if (!(await _driver.ProbeAsync(cancellationToken).ConfigureAwait(false)).Recognised)
        {
            throw new NotSolaxException();
        }

        _recognised = true;
    }

    private async Task ReadSerialOnceAsync(CancellationToken cancellationToken)
    {
        if (_serial is not null)
        {
            return;
        }

        try
        {
            _serial = await _device.UseAsync(client => SolaxSearch.SerialAsync(client, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The model is for the owner's eyes: a reading does not fail for it.
            _logger.LogDebug("Could not read the inverter's serial number: {Reason}", ex.Message);
        }

        if (_serial is not null)
        {
            RaiseDeviceChanged();
        }
    }

    private void AddressChanged()
    {
        _serial = null;
        _recognised = false;
        RaiseDeviceChanged();
        RaiseChanged();
    }

    private sealed class NotSolaxException() : Exception("The address answers, but not as a SolaX inverter.");

    private static TimeSpan? Seconds(string? value) =>
        Number(value) is { } seconds and > 0 ? TimeSpan.FromSeconds(seconds) : null;

    private static double? Number(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number >= 0 ? number : null;
}
