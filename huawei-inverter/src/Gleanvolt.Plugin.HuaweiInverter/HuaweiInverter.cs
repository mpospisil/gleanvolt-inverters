using Gleanvolt.Inverters;
using Gleanvolt.Modbus;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Inverter;

namespace Gleanvolt.Plugin.HuaweiInverter;

/// <summary>
/// A Huawei SUN2000 as Gleanvolt sees it: the driver built into Gleanvolt up to 1.4, behind the inverter contract.
/// Expected, not verified on hardware.
///
/// <para><b>The hold is a lasting setting</b> (the maximum discharging power written as 0), so the plugin ends it
/// whenever Gleanvolt can't: after two minutes without word from Gleanvolt, and as the plugin stops. A hold left by a
/// crash is put right by Gleanvolt's first command after the start (the driver's recovery), or by the same two
/// minutes when no command comes.</para>
/// </summary>
public sealed class HuaweiInverter : PluginInverter, IRegisterSnapshotSource
{
    public const string DeviceName = "Huawei SUN2000";

    private static readonly InverterFeatures Sun2000Features = new(HasBatteryHold: true, HasPhaseOutput: false, HasExportControl: false);

    private readonly ModbusDevice _device;
    private readonly TimeProvider _time;
    private readonly ILogger<HuaweiInverter> _logger;
    private readonly HuaweiSun2000Driver _driver;
    private volatile string? _model;

    /// <exception cref="ArgumentException">The <c>topology</c> setting is neither <c>dongle</c> nor <c>emma</c>.</exception>
    public HuaweiInverter(ModbusDevice device, PluginSettings settings, DeviceStateStore state, TimeProvider time, ILoggerFactory loggers)
    {
        _device = device;
        _time = time;
        _logger = loggers.CreateLogger<HuaweiInverter>();
        BehindEmma = HuaweiSun2000Driver.IsBehindEmma(settings.Get("topology").Current);
        _driver = new HuaweiSun2000Driver(new DeviceClient(device), loggers, time, BehindEmma, new PluginDriverState(state));
        settings.Address.Changed += AddressChanged;
        settings.UnitId.Changed += AddressChanged;
    }

    /// <summary>Whether the inverter is read through an EMMA (the <c>topology</c> setting, read at start).</summary>
    public bool BehindEmma { get; }

    /// <summary>The model name the inverter reported, once read; null before.</summary>
    public string? Model => _model;

    public override InverterFeatures Features => Sun2000Features;

    public override InverterDevice Device
    {
        get
        {
            var address = _device.Address;
            return new(HuaweiSun2000Driver.DriverId, _model ?? string.Empty, DeviceName, address?.Host ?? string.Empty,
                address?.Port ?? HuaweiSearch.Port, _device.UnitId);
        }
    }

    public override async Task<InverterReading> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            _ = _device.Address ?? throw new NoAddressException();

            var read = await _driver.ReadAsync(cancellationToken).ConfigureAwait(false);
            await ReadModelOnceAsync(cancellationToken).ConfigureAwait(false);

            var reading = new InverterReading(_time.GetUtcNow(), read.PvWatts, read.GridWatts, read.BatteryWatts, read.BatterySocPercent);
            LastReading = reading;
            Healthy();
            return reading;
        }
        catch (NoAddressException)
        {
            Problem(InverterText.NoAddress, ProviderStatusCodes.NotSetUp, needsOwner: true);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Reading the inverter failed: {Reason}", ex.Message);
            Problem(InverterText.Unreachable.Format(ex.Message), ProviderStatusCodes.Unreachable, needsOwner: false);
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

    /// <summary>The SUN2000 has no export control here; Gleanvolt never asks, since <see cref="Features"/> says so.</summary>
    public override Task<InverterExportResult> SetExportAsync(InverterExportCommand command, CancellationToken cancellationToken) =>
        Task.FromResult(new InverterExportResult(command.Id, null, false, false, "This inverter has no export control."));

    /// <summary>Two minutes without Gleanvolt: the hold is released, so the battery isn't left blocked.</summary>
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
            HuaweiSun2000Driver.SnapshotFor(BehindEmma),
            new RegisterDump { Driver = HuaweiSun2000Driver.DriverId, Family = _model ?? "Huawei SUN2000" },
            cancellationToken);

    /// <summary>
    /// What answers at <paramref name="address"/>, read once: its model name and state of charge. Throws when it isn't a
    /// SUN2000 (behind an EMMA: when no EMMA answers, or no SUN2000 behind it on <paramref name="unitId"/>).
    /// </summary>
    public Task<string> CheckAsync(DeviceAddress address, byte unitId, CancellationToken cancellationToken) =>
        _device.AtAsync(address, unitId, async client =>
        {
            var driver = new HuaweiSun2000Driver(client, behindEmma: BehindEmma);
            var probe = await driver.ProbeAsync(cancellationToken).ConfigureAwait(false);
            if (!probe.Recognised)
            {
                throw new InvalidOperationException("it answers, but not as a Huawei SUN2000.");
            }

            return $"{await driver.ReadModelNameAsync(cancellationToken).ConfigureAwait(false)}, {probe.Reading:0.#} %";
        }, cancellationToken);

    private async Task ReadModelOnceAsync(CancellationToken cancellationToken)
    {
        if (_model is not null)
        {
            return;
        }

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
        RaiseDeviceChanged();
        RaiseChanged();
    }
}
