using System.Globalization;
using Gleanvolt.Inverters;
using Gleanvolt.Modbus;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Inverter;

namespace Gleanvolt.Plugin.GoodweInverter;

/// <summary>
/// A GoodWe ET as Gleanvolt sees it. Expected, not verified on hardware.
///
/// <list type="bullet">
/// <item><b>The hold is a lasting setting</b> (the EMS mode "Charge PV" at 0 W), so the plugin ends it whenever Gleanvolt
/// can't: after two minutes without word from Gleanvolt, and as the plugin stops. A hold left by a crash is put right by
/// Gleanvolt's first command after the start, or by the same two minutes when no command comes.</item>
/// <item><b>Export off</b> is a lasting setting too. The driver keeps the limit and its switch as they were, in the data
/// directory, so a restarted plugin still says <c>HoldsExportOff</c> and Gleanvolt's next command hands them back. Going
/// quiet leaves export as it is.</item>
/// <item><b>Dry run</b> comes with each command: it writes nothing and answers what would have been done.</item>
/// </list>
/// </summary>
public sealed class GoodweInverter : PluginInverter, IRegisterSnapshotSource
{
    public const string DeviceName = "GoodWe inverter";

    /// <summary>The status when the address answers, but not as a GoodWe.</summary>
    public static readonly Words NotGoodwe = new(
        "The address answers, but not as a GoodWe inverter on this unit ID. Check the address and unit ID on this page.",
        "Adresa odpovídá, ale ne jako střídač GoodWe s tímto Unit ID. Zkontrolujte adresu a Unit ID na této stránce.");

    private static readonly InverterFeatures GoodweFeatures = new(HasBatteryHold: true, HasPhaseOutput: true, HasExportControl: true);

    private readonly ModbusDevice _device;
    private readonly TimeProvider _time;
    private readonly ILogger<GoodweInverter> _logger;
    private readonly GoodweEtDriver _driver;
    private volatile string? _model;
    private volatile bool _recognised;

    public GoodweInverter(ModbusDevice device, PluginSettings settings, DeviceStateStore state, TimeProvider time, ILoggerFactory loggers)
    {
        _device = device;
        _time = time;
        _logger = loggers.CreateLogger<GoodweInverter>();
        _driver = new GoodweEtDriver(new DeviceClient(device), new PluginDriverState(state), loggers, OptionsFrom(settings), time);
        settings.Address.Changed += AddressChanged;
        settings.UnitId.Changed += AddressChanged;
    }

    /// <summary>The model name the inverter reported, once read; null before.</summary>
    public string? Model => _model;

    public override InverterFeatures Features => GoodweFeatures;

    public override InverterDevice Device
    {
        get
        {
            var address = _device.Address;
            return new(GoodweEtDriver.DriverId, _model ?? string.Empty, DeviceName, address?.Host ?? string.Empty,
                address?.Port ?? GoodweSearch.Port, _device.UnitId);
        }
    }

    /// <summary>How the plugin's settings tune the driver: <c>exportOffSpacing</c> in seconds, the default when unset.</summary>
    public static GoodweOptions OptionsFrom(PluginSettings settings)
    {
        var spacing = double.TryParse(settings.Get("exportOffSpacing").Current, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : (TimeSpan?)null;
        return spacing is { } value ? new GoodweOptions { ExportOffSpacing = value } : new GoodweOptions();
    }

    public override async Task<InverterReading> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            _ = _device.Address ?? throw new NoAddressException();
            await RecogniseOnceAsync(cancellationToken).ConfigureAwait(false);

            var read = await _driver.ReadAsync(cancellationToken).ConfigureAwait(false);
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
        catch (NotGoodweException)
        {
            _logger.LogWarning("The inverter's address answers, but not as a GoodWe inverter.");
            Problem(NotGoodwe, ProviderStatusCodes.NotSetUp, needsOwner: true);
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
    /// Two minutes without Gleanvolt: the hold is released, so the battery isn't left blocked. Export off stays, kept for
    /// Gleanvolt to hand back when it is heard from again.
    /// </summary>
    public override async Task GleanvoltWentQuietAsync(CancellationToken cancellationToken)
    {
        if (await _driver.BatteryHold.ReleaseOnShutdownAsync(cancellationToken).ConfigureAwait(false))
        {
            RaiseChanged();
        }
    }

    /// <summary>The plugin stops: the hold is released, so the battery isn't left blocked.</summary>
    public override Task StopAsync(CancellationToken cancellationToken) =>
        _driver.BatteryHold.ReleaseOnShutdownAsync(cancellationToken);

    /// <summary>The registers the driver reads and their neighbours, without the serial number.</summary>
    public Task<RegisterDump> TakeSnapshotAsync(CancellationToken cancellationToken) =>
        RegisterSnapshot.TakeAsync(
            new DeviceClient(_device),
            GoodweEtDriver.Snapshot,
            new RegisterDump { Driver = GoodweEtDriver.DriverId, Family = _model is { } model ? $"GoodWe {model}" : "GoodWe" },
            cancellationToken);

    /// <summary>
    /// What answers at <paramref name="address"/>, read once: its model name and state of charge. Throws when it isn't a
    /// GoodWe on <paramref name="unitId"/>.
    /// </summary>
    public Task<string> CheckAsync(DeviceAddress address, byte unitId, CancellationToken cancellationToken) =>
        _device.AtAsync(address, unitId, async client =>
        {
            var driver = new GoodweEtDriver(client);
            var probe = await driver.ProbeAsync(cancellationToken).ConfigureAwait(false);
            if (!probe.Recognised)
            {
                throw new InvalidOperationException("it answers, but not as a GoodWe inverter.");
            }

            return $"{await driver.ReadModelNameAsync(cancellationToken).ConfigureAwait(false)}, {probe.Reading:0} %";
        }, cancellationToken);

    // Once per address: what answers must be a GoodWe before its registers reach Gleanvolt. The model comes with it.
    private async Task RecogniseOnceAsync(CancellationToken cancellationToken)
    {
        if (_recognised)
        {
            return;
        }

        if (!(await _driver.ProbeAsync(cancellationToken).ConfigureAwait(false)).Recognised)
        {
            throw new NotGoodweException();
        }

        _recognised = true;
        try
        {
            _model = await _driver.ReadModelNameAsync(cancellationToken).ConfigureAwait(false) is { Length: > 0 } name ? name : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug("Could not read the inverter's model name: {Reason}", ex.Message);
        }

        if (_model is not null)
        {
            RaiseDeviceChanged();
        }
    }

    private void AddressChanged()
    {
        _model = null;
        _recognised = false;
        RaiseDeviceChanged();
        RaiseChanged();
    }

    private sealed class NotGoodweException() : Exception("The address answers, but not as a GoodWe inverter.");
}
