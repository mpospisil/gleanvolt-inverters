using Gleanvolt.Devices.Hosting;
using Gleanvolt.Inverters;
using Gleanvolt.Plugins;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Inverter;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gleanvolt.Plugin.SolaxInverter.Tests;

/// <summary>
/// The plugin against a fake SolaX inverter on Modbus TCP and the SDK's test hub: what it reads, what it writes, and
/// that a dry run writes nothing.
/// </summary>
public sealed class SolaxInverterTests : IAsyncLifetime
{
    internal static readonly PluginInfo Plugin = new("solax-inverter", "SolaX inverter", "SolaxInverter", 8107, 502);

    private static readonly string HoldBlock =
        $"0x{InverterRegisterMap.PowerControlBlockStart.Address:X4}={string.Join(',', PowerControlPayload.Hold(0, 60))}";

    private readonly FakeModbusServer _box = new();
    private InverterPluginHarness _harness = null!;
    private SolaxInverter _solax = null!;

    public Task InitializeAsync()
    {
        _harness = new InverterPluginHarness(Plugin, new Dictionary<string, string?> { ["SolaxInverter:Host"] = $"127.0.0.1:{_box.Port}" });
        _solax = Create();

        // An X3-Hybrid G4 at noon: 2.2 kW of sun, the battery giving 800 W, exporting 1.2 kW, export limited to 7.5 kW.
        Fill(_box);
        _box.Input[(ushort)InverterRegister.Powerdc1] = 1500;
        _box.Input[(ushort)InverterRegister.Powerdc2] = 700;
        _box.Input[(ushort)InverterRegister.BatteryPowerCharge1] = unchecked((ushort)-800);
        _box.Input[(ushort)InverterRegister.BatteryCapacity] = 63;
        _box.Input[(ushort)InverterRegister.FeedinPowerLow] = 1200;
        _box.Input[(ushort)InverterRegister.GridPowerR] = 1000;
        _box.Input[(ushort)InverterRegister.GridPowerS] = 1100;
        _box.Input[(ushort)InverterRegister.GridPowerT] = 1200;
        _box.Holding[InverterRegisterMap.ExportLimitRead] = 750;
        Serial(_box, "H34A2B3C4D5E6F");

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
        await _box.DisposeAsync();
    }

    [Fact]
    public async Task A_reading_carries_power_soc_and_phases()
    {
        var hub = await _harness.ConnectAsync(_solax);

        var reading = await hub.ReadAsync();

        Assert.Equal(new InverterFeatures(HasBatteryHold: true, HasPhaseOutput: true, HasExportControl: true), hub.Features);
        Assert.Equal(2200, reading.PvWatts);
        Assert.Equal(-1200, reading.GridWatts);
        Assert.Equal(-800, reading.BatteryWatts);
        Assert.Equal(63, reading.BatterySocPercent);
        Assert.Equal(new PhasePower(1000, 1100, 1200), reading.OutputPerPhase);
        Assert.False(reading.HoldsExportOff);
        await InverterPluginHarness.Eventually(() => hub.Descriptions.Count > 0 && hub.Descriptions[^1].Model == "X3-Hybrid G4", "the model should be described once read");
        Assert.Equal(new InverterDevice("solax", "X3-Hybrid G4", "SolaX inverter", "127.0.0.1", _box.Port, 1), hub.Descriptions[^1]);
    }

    [Fact]
    public async Task A_dry_run_hold_writes_nothing()
    {
        var hub = await _harness.ConnectAsync(_solax);

        var held = await hub.SetBatteryHoldAsync(true, 0, dryRun: true);
        var released = await hub.SetBatteryHoldAsync(false, 0, dryRun: true);

        Assert.Null(held.Error);
        Assert.True(held.Held);
        Assert.True(held.Wrote);
        Assert.False(released.Held);
        Assert.Empty(_box.Writes);
    }

    [Fact]
    public async Task A_live_hold_writes_the_power_control_block()
    {
        var hub = await _harness.ConnectAsync(_solax);

        var held = await hub.SetBatteryHoldAsync(true, 0);

        Assert.Null(held.Error);
        Assert.True(held.Held);
        Assert.Equal(0, held.ActivePowerTargetWatts);
        Assert.Equal([HoldBlock], _box.Writes);
    }

    [Fact]
    public async Task Export_off_writes_zero_and_is_remembered_across_a_restart()
    {
        var hub = await _harness.ConnectAsync(_solax);

        var off = await hub.SetExportAsync(InverterExportTarget.Off, maximumWatts: 7500);
        _box.Holding[InverterRegisterMap.ExportLimitRead] = 0;

        Assert.False(off.ExportOn);
        Assert.True(off.HoldsExportOff);
        Assert.Equal([$"0x{InverterRegisterMap.ExportLimitWrite:X4}=0"], _box.Writes);

        // A new process on the same data directory.
        var restarted = new SolaxInverter(_harness.Modbus(), _harness.Settings, new DeviceStateStore(_harness.Files), TimeProvider.System, NullLoggerFactory.Instance);
        Assert.True((await restarted.ReadAsync(CancellationToken.None)).HoldsExportOff);

        var back = await restarted.SetExportAsync(Export(InverterExportTarget.Release, 7500), CancellationToken.None);

        Assert.True(back.ExportOn);
        Assert.False(back.HoldsExportOff);
        Assert.Equal($"0x{InverterRegisterMap.ExportLimitWrite:X4}=750", _box.Writes.Last());
        Assert.False((await restarted.ReadAsync(CancellationToken.None)).HoldsExportOff);
    }

    [Fact]
    public async Task Maximum_writes_the_limit_back()
    {
        _box.Holding[InverterRegisterMap.ExportLimitRead] = 300;

        var result = await _solax.SetExportAsync(Export(InverterExportTarget.Maximum, 7500), CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal(7500, result.LimitWatts);
        Assert.Equal([$"0x{InverterRegisterMap.ExportLimitWrite:X4}=750"], _box.Writes);
    }

    [Fact]
    public async Task A_dry_run_export_writes_nothing()
    {
        var hub = await _harness.ConnectAsync(_solax);

        var off = await hub.SetExportAsync(InverterExportTarget.Off, maximumWatts: 7500, dryRun: true);

        Assert.Null(off.Error);
        Assert.False(off.ExportOn);
        Assert.True(off.Wrote);
        Assert.False(off.HoldsExportOff);
        Assert.Empty(_box.Writes);
    }

    [Fact]
    public async Task An_unreachable_inverter_is_a_problem_on_the_page_and_recovers()
    {
        await using var harness = new InverterPluginHarness(Plugin);
        var solax = new SolaxInverter(harness.Modbus(), harness.Settings, harness.State, TimeProvider.System, NullLoggerFactory.Instance);
        var nowhere = new FakeModbusServer();
        var closedPort = nowhere.Port;
        await nowhere.DisposeAsync();

        // No address at all: the owner has to enter one.
        await Assert.ThrowsAsync<NoAddressException>(() => solax.ReadAsync(CancellationToken.None));
        Assert.Equal(ProviderStatusCodes.NotSetUp, solax.Status?.Code);
        Assert.True(solax.Status?.NeedsOwner);

        // An address nothing answers at.
        harness.Settings.Address.Save($"127.0.0.1:{closedPort}");
        await Assert.ThrowsAnyAsync<Exception>(() => solax.ReadAsync(CancellationToken.None));
        Assert.Equal(ProviderStatusCodes.Unreachable, solax.Status?.Code);
        Assert.False(solax.Status?.Healthy);

        // Fixed: the next read recovers.
        harness.Settings.Address.Save($"127.0.0.1:{_box.Port}");
        var reading = await solax.ReadAsync(CancellationToken.None);

        Assert.Equal(63, reading.BatterySocPercent);
        Assert.True(solax.Status?.Healthy);
        Assert.Same(reading, solax.LastReading);
    }

    [Fact]
    public async Task An_address_that_answers_as_the_charger_is_a_problem_and_feeds_no_reading()
    {
        // The charger at the inverter's address (.6 for .10): its registers read, its serial number is refused.
        await using var charger = new FakeModbusServer();
        Fill(charger);
        foreach (var (address, value) in SolaxConformanceTests.Load("solax-ev-charger.json").Input)
        {
            charger.Input[address] = value;
        }

        _harness.Settings.Address.Save($"127.0.0.1:{charger.Port}");

        await Assert.ThrowsAnyAsync<Exception>(() => _solax.ReadAsync(CancellationToken.None));
        Assert.False(_solax.Status?.Healthy);
        Assert.True(_solax.Status?.NeedsOwner);
        Assert.Contains("not as a SolaX inverter", _solax.Status?.Message, StringComparison.Ordinal);
        Assert.Null(_solax.LastReading);

        // The right address: read, and healthy.
        _harness.Settings.Address.Save($"127.0.0.1:{_box.Port}");
        var reading = await _solax.ReadAsync(CancellationToken.None);

        Assert.Equal(63, reading.BatterySocPercent);
        Assert.True(_solax.Status?.Healthy);
    }

    [Fact]
    public async Task The_search_recognises_a_solax_inverter_by_its_serial()
    {
        await using var charger = new FakeModbusServer();
        foreach (var (address, value) in SolaxConformanceTests.Load("solax-ev-charger.json").Input)
        {
            charger.Input[address] = value;
        }

        var search = new SolaxSearch(_harness.Modbus());

        Assert.Equal("X3-Hybrid G4 (H34A2B3C4D5E6F)", await search.ProbeAsync(_box.Address, CancellationToken.None));
        Assert.Null(await search.ProbeAsync(charger.Address, CancellationToken.None));
    }

    [Fact]
    public async Task Going_quiet_writes_nothing()
    {
        var hub = await _harness.ConnectAsync(_solax);
        await hub.SetBatteryHoldAsync(true, 0);
        await hub.SetExportAsync(InverterExportTarget.Off, maximumWatts: 7500);
        var before = _box.Writes.Count;

        await _solax.GleanvoltWentQuietAsync(CancellationToken.None);

        Assert.Equal(before, _box.Writes.Count);
        Assert.True(_harness.State.Get(SolaxExportControl.MarkerKey) is not null, "the export marker stays for the next contact");
    }

    [Fact]
    public async Task The_settings_tune_the_hold()
    {
        await using var harness = new InverterPluginHarness(Plugin, new Dictionary<string, string?>
        {
            ["SolaxInverter:Host"] = $"127.0.0.1:{_box.Port}",
            ["SolaxInverter:HoldCommandDuration"] = "120",
        });
        var solax = new SolaxInverter(harness.Modbus(), harness.Settings, harness.State, TimeProvider.System, NullLoggerFactory.Instance);

        await solax.SetBatteryHoldAsync(new InverterHoldCommand(RequestId.New(), true, 0, false, "test"), CancellationToken.None);

        Assert.Equal([$"0x{InverterRegisterMap.PowerControlBlockStart.Address:X4}={string.Join(',', PowerControlPayload.Hold(0, 120))}"], _box.Writes);
    }

    private SolaxInverter Create() =>
        new(_harness.Modbus(), _harness.Settings, _harness.State, TimeProvider.System, NullLoggerFactory.Instance);

    private static InverterExportCommand Export(InverterExportTarget target, int? maximum, bool dryRun = false) =>
        new(RequestId.New(), target, maximum, dryRun, "test");

    // The telemetry block, all zero: the fake answers "illegal address" for a register it does not have.
    internal static void Fill(FakeModbusServer box)
    {
        for (ushort address = 0; address < InverterRegisterMap.TelemetryBlockCount; address++)
        {
            box.Input[address] = 0;
        }
    }

    internal static void Serial(FakeModbusServer box, string serial)
    {
        for (ushort i = 0; i < InverterRegisterMap.SerialNumberCount; i++)
        {
            var a = i * 2 < serial.Length ? serial[i * 2] : '\0';
            var b = i * 2 + 1 < serial.Length ? serial[i * 2 + 1] : '\0';
            box.Holding[(ushort)(InverterRegisterMap.SerialNumberStart + i)] = (ushort)(a << 8 | b);
        }
    }
}
