using Gleanvolt.Devices.Hosting;
using Gleanvolt.Inverters;
using Gleanvolt.Plugins;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Inverter;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Plugin.GoodweInverter.Tests;

/// <summary>
/// The plugin against a fake ET on Modbus TCP and the SDK's test hub. The hold is a lasting setting, so every way it
/// ends without Gleanvolt is here: going quiet, stopping, and a crash. Export off stays through all of them.
/// </summary>
public sealed class GoodweInverterTests : IAsyncLifetime
{
    internal static readonly PluginInfo Plugin = new("goodwe-inverter", GoodweInverter.DeviceName, "GoodweInverter", 8109, 502);

    // FakeModbusServer writes as "0xADDR=VALUE", in hex.
    private static readonly string HoldPower = Write(GoodweRegisterMap.EmsPowerSet, 0);
    private static readonly string HoldMode = Write(GoodweRegisterMap.EmsMode, 2);
    private static readonly string AutoPower = Write(GoodweRegisterMap.EmsPowerSet, 0);
    private static readonly string AutoMode = Write(GoodweRegisterMap.EmsMode, 1);

    private readonly FakeModbusServer _box = new();
    private InverterPluginHarness _harness = null!;

    public Task InitializeAsync()
    {
        _harness = Harness(_box);
        Load(_box, "goodwe-battery-charging.json");
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
        await _box.DisposeAsync();
    }

    [Fact]
    public async Task A_reading_decodes_the_et_registers()
    {
        var hub = await _harness.ConnectAsync(Create());

        var reading = await hub.ReadAsync();

        Assert.Equal(new InverterFeatures(HasBatteryHold: true, HasPhaseOutput: true, HasExportControl: true), hub.Features);
        Assert.Equal(6600, reading.PvWatts);
        Assert.Equal(-1200, reading.GridWatts);
        Assert.Equal(3500, reading.BatteryWatts);
        Assert.Equal(62, reading.BatterySocPercent);
        Assert.Equal(1040, reading.OutputPerPhase?.L1);
        Assert.False(reading.HoldsExportOff);
        await InverterPluginHarness.Eventually(() => hub.Descriptions.Count > 0 && hub.Descriptions[^1].Model == "GW10K-ET", "the model should be described once read");
        Assert.Equal("goodwe", hub.Descriptions[^1].Driver);
        Assert.Equal(247, hub.Descriptions[^1].UnitId);
        Assert.Empty(_box.Writes);
    }

    [Fact]
    public async Task A_dry_run_hold_and_export_write_nothing()
    {
        var hub = await _harness.ConnectAsync(Create());

        var held = await hub.SetBatteryHoldAsync(true, 0, dryRun: true);
        var released = await hub.SetBatteryHoldAsync(false, 0, dryRun: true);
        var off = await hub.SetExportAsync(InverterExportTarget.Off, 8000, dryRun: true);

        Assert.True(held is { Held: true, Wrote: true, Error: null });
        Assert.False(released.Held);
        Assert.True(off is { ExportOn: false, Wrote: true, RegisterWatts: 8000 });
        Assert.Empty(_box.Writes);
        Assert.Null(_harness.State.Get(GoodweBatteryHold.OriginalKey));
        Assert.Null(_harness.State.Get(GoodweExportControl.OriginalKey));
    }

    [Fact]
    public async Task A_live_hold_writes_charge_pv_at_zero_and_keeps_the_original()
    {
        var hub = await _harness.ConnectAsync(Create());

        var held = await hub.SetBatteryHoldAsync(true, 0);

        Assert.True(held is { Held: true, Error: null });
        Assert.Equal([HoldPower, HoldMode], _box.Writes);
        Assert.Equal("1,0", new DeviceStateStore(_harness.Files).Get(GoodweBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task Two_quiet_minutes_write_the_original_back_once_and_leave_export_off()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var goodwe = Create(time);
        var hub = await _harness.ConnectAsync(goodwe, quietAfter: TimeSpan.FromMinutes(2), time: time);
        await hub.SetBatteryHoldAsync(true, 0);
        await hub.SetExportAsync(InverterExportTarget.Off, 8000);
        Held(_box);

        time.Advance(TimeSpan.FromMinutes(2));
        await InverterPluginHarness.Eventually(() => _box.Writes.Count == 5, "the quiet minutes should release the hold");
        time.Advance(TimeSpan.FromMinutes(2));
        await Task.Delay(300);

        Assert.Equal([HoldPower, HoldMode, Write(GoodweRegisterMap.ExportLimit, 0), AutoPower, AutoMode], _box.Writes);
        Assert.Null(_harness.State.Get(GoodweBatteryHold.OriginalKey));
        Assert.Equal("1,8000", _harness.State.Get(GoodweExportControl.OriginalKey));
    }

    [Fact]
    public async Task Stopping_the_plugin_writes_the_original_back()
    {
        var goodwe = Create();
        var hub = await _harness.ConnectAsync(goodwe);
        await hub.SetBatteryHoldAsync(true, 0);
        Held(_box);

        await goodwe.StopAsync(CancellationToken.None);
        await goodwe.StopAsync(CancellationToken.None);

        Assert.Equal([HoldPower, HoldMode, AutoPower, AutoMode], _box.Writes);
    }

    [Fact]
    public async Task A_hold_left_by_a_crash_is_released_by_gleanvolts_first_command()
    {
        LeftByACrash();
        var hub = await _harness.ConnectAsync(Create());

        var released = await hub.SetBatteryHoldAsync(false, 0);

        Assert.False(released.Held);
        Assert.Equal([AutoPower, AutoMode], _box.Writes);
        Assert.Null(_harness.State.Get(GoodweBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task A_hold_left_by_a_crash_is_released_when_gleanvolt_never_comes()
    {
        LeftByACrash();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);

        await _harness.ConnectAsync(Create(time), attaches: false, quietAfter: TimeSpan.FromMinutes(2), time: time);
        await _harness.Hub!.DisposeAsync();
        time.Advance(TimeSpan.FromMinutes(2));

        await InverterPluginHarness.Eventually(() => _box.Writes.Count == 2, "the failsafe should put the original back");
        Assert.Equal([AutoPower, AutoMode], _box.Writes);
    }

    [Fact]
    public async Task Export_off_is_reported_after_a_restart_and_handed_back()
    {
        _box.Holding[GoodweRegisterMap.ExportLimit] = 0;
        _harness.State.Set(GoodweExportControl.OriginalKey, "1,8000");
        var hub = await _harness.ConnectAsync(Create());

        var reading = await hub.ReadAsync();
        var released = await hub.SetExportAsync(InverterExportTarget.Release, 8000);

        Assert.True(reading.HoldsExportOff);
        Assert.True(released is { ExportOn: true, Wrote: true, HoldsExportOff: false });
        Assert.Equal([Write(GoodweRegisterMap.ExportLimit, 8000)], _box.Writes);
    }

    [Fact]
    public async Task Something_else_at_the_address_is_a_problem_for_the_owner()
    {
        await using var solax = new FakeModbusServer();
        foreach (var (address, value) in GoodweConformanceTests.LoadFixture("solax-inverter.json").Input)
        {
            solax.Input[address] = value;
        }

        solax.Holding[GoodweRegisterMap.ModelName] = 0x5833;   // "X3"
        for (ushort i = 1; i < GoodweRegisterMap.ModelNameCount; i++)
        {
            solax.Holding[(ushort)(GoodweRegisterMap.ModelName + i)] = 0;
        }

        await using var harness = Harness(solax);
        var goodwe = new GoodweInverter(harness.Modbus(), harness.Settings, harness.State, TimeProvider.System, NullLoggerFactory.Instance);

        await Assert.ThrowsAnyAsync<Exception>(() => goodwe.ReadAsync(CancellationToken.None));

        Assert.Equal(ProviderStatusCodes.NotSetUp, goodwe.Status?.Code);
        Assert.Empty(solax.Writes);
    }

    [Fact]
    public async Task An_unreachable_inverter_is_a_problem_on_the_page_and_recovers()
    {
        await using var harness = new InverterPluginHarness(Plugin);
        var goodwe = new GoodweInverter(harness.Modbus(), harness.Settings, harness.State, TimeProvider.System, NullLoggerFactory.Instance);
        var nowhere = new FakeModbusServer();
        var closedPort = nowhere.Port;
        await nowhere.DisposeAsync();

        await Assert.ThrowsAsync<NoAddressException>(() => goodwe.ReadAsync(CancellationToken.None));
        Assert.Equal(ProviderStatusCodes.NotSetUp, goodwe.Status?.Code);

        harness.Settings.Address.Save($"127.0.0.1:{closedPort}");
        await Assert.ThrowsAnyAsync<Exception>(() => goodwe.ReadAsync(CancellationToken.None));
        Assert.Equal(ProviderStatusCodes.Unreachable, goodwe.Status?.Code);

        harness.Settings.Address.Save($"127.0.0.1:{_box.Port}");
        await goodwe.ReadAsync(CancellationToken.None);
        Assert.True(goodwe.Status?.Healthy);
    }

    [Fact]
    public async Task The_search_recognises_a_goodwe_by_its_model_name()
    {
        await using var solax = new FakeModbusServer();
        foreach (var (address, value) in GoodweConformanceTests.LoadFixture("solax-inverter.json").Input)
        {
            solax.Input[address] = value;
        }

        var search = new GoodweSearch(_harness.Modbus());

        Assert.Equal("GW10K-ET", await search.ProbeAsync(_box.Address, CancellationToken.None));
        Assert.Null(await search.ProbeAsync(solax.Address, CancellationToken.None));
    }

    [Fact]
    public async Task The_check_names_the_model_and_the_state_of_charge()
    {
        var goodwe = Create();

        Assert.Equal("GW10K-ET, 62 %", await goodwe.CheckAsync(_box.Address, 247, CancellationToken.None));
    }

    [Fact]
    public async Task The_snapshot_reads_every_range_and_blanks_the_serial()
    {
        var dump = await Create().TakeSnapshotAsync(CancellationToken.None);

        Assert.Equal("goodwe", dump.Driver);
        Assert.Contains(GoodweRegisterMap.MeterPowerTotal, dump.Holding.Keys);
        Assert.Contains(GoodweRegisterMap.EmsMode, dump.Holding.Keys);
        var serial = Enumerable.Range(GoodweRegisterMap.SerialNumber, GoodweRegisterMap.SerialNumberCount)
            .SelectMany(address => new[] { (char)(dump.Holding[(ushort)address] >> 8), (char)(dump.Holding[(ushort)address] & 0xFF) });
        Assert.All(serial, character => Assert.True(character is '\0' or RegisterSnapshot.RedactedCharacter, $"The snapshot keeps '{character}' of the serial."));
        Assert.Empty(_box.Writes);
    }

    private static string Write(ushort address, int value) => $"0x{address:X4}={value}";

    internal static void Load(FakeModbusServer box, string fixture)
    {
        foreach (var (address, value) in GoodweConformanceTests.LoadFixture(fixture).Holding)
        {
            box.Holding[address] = value;
        }

        // The fixtures keep no serial; the snapshot reads it to remove it, so the fake has one.
        for (ushort i = 0; i < GoodweRegisterMap.SerialNumberCount; i++)
        {
            box.Holding[(ushort)(GoodweRegisterMap.SerialNumber + i)] = 0x3930;
        }
    }

    private GoodweInverter Create(TimeProvider? time = null) =>
        new(_harness.Modbus(), _harness.Settings, _harness.State, time ?? TimeProvider.System, NullLoggerFactory.Instance);

    private static InverterPluginHarness Harness(FakeModbusServer box) =>
        new(Plugin, new Dictionary<string, string?> { ["GoodweInverter:Host"] = $"127.0.0.1:{box.Port}", ["GoodweInverter:UnitId"] = "247" });

    // The inverter takes the hold's writes: the EMS registers now read "Charge PV" at 0 W.
    private static void Held(FakeModbusServer box)
    {
        box.Holding[GoodweRegisterMap.EmsMode] = GoodweRegisterMap.EmsModeChargePv;
        box.Holding[GoodweRegisterMap.EmsPowerSet] = 0;
    }

    // The last run held the battery and died: the hold on the inverter, the original in the state file.
    private void LeftByACrash()
    {
        Held(_box);
        _harness.State.Set(GoodweBatteryHold.OriginalKey, "1,0");
    }
}
