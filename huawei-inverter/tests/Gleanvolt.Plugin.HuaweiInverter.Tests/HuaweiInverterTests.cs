using Gleanvolt.Devices.Hosting;
using Gleanvolt.Inverters;
using Gleanvolt.Plugins;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Inverter;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Plugin.HuaweiInverter.Tests;

/// <summary>
/// The plugin against a fake SUN2000 on Modbus TCP and the SDK's test hub. The hold is a lasting setting, so every way
/// it ends without Gleanvolt is here: going quiet, stopping, and a crash.
/// </summary>
public sealed class HuaweiInverterTests : IAsyncLifetime
{
    internal static readonly PluginInfo Plugin = new("huawei-inverter", "Huawei SUN2000 inverter", "HuaweiInverter", 8108, 502);

    private static readonly string Hold = $"0x{HuaweiRegisterMap.MaxDischargePower:X4}=0,0";
    private static readonly string Original = $"0x{HuaweiRegisterMap.MaxDischargePower:X4}=0,5000";

    private readonly FakeModbusServer _box = new();
    private InverterPluginHarness _harness = null!;

    public Task InitializeAsync()
    {
        _harness = Harness();
        Load(_box, "huawei-battery-charging.json");
        MaxDischarge(_box, 5000);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
        await _box.DisposeAsync();
    }

    [Fact]
    public async Task A_reading_decodes_the_sun2000_registers()
    {
        var huawei = Create();
        var hub = await _harness.ConnectAsync(huawei);

        var reading = await hub.ReadAsync();

        Assert.Equal(new InverterFeatures(HasBatteryHold: true, HasPhaseOutput: false, HasExportControl: false), hub.Features);
        Assert.Equal(6200, reading.PvWatts);
        Assert.Equal(-1200, reading.GridWatts);
        Assert.Equal(62.3, reading.BatterySocPercent, precision: 6);
        Assert.Null(reading.OutputPerPhase);
        await InverterPluginHarness.Eventually(() => hub.Descriptions.Count > 0 && hub.Descriptions[^1].Model.StartsWith("SUN2000", StringComparison.Ordinal), "the model should be described once read");
        Assert.Equal("huawei", hub.Descriptions[^1].Driver);
        Assert.Empty(_box.Writes);
    }

    [Fact]
    public async Task A_dry_run_hold_writes_nothing()
    {
        var hub = await _harness.ConnectAsync(Create());

        var held = await hub.SetBatteryHoldAsync(true, 0, dryRun: true);
        var released = await hub.SetBatteryHoldAsync(false, 0, dryRun: true);

        Assert.Null(held.Error);
        Assert.True(held.Held);
        Assert.True(held.Wrote);
        Assert.False(released.Held);
        Assert.Empty(_box.Writes);
        Assert.Null(_harness.State.Get(HuaweiBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task A_live_hold_writes_zero_and_keeps_the_original()
    {
        var hub = await _harness.ConnectAsync(Create());

        var held = await hub.SetBatteryHoldAsync(true, 0);

        Assert.Null(held.Error);
        Assert.True(held.Held);
        Assert.Equal([Hold], _box.Writes);
        Assert.Equal("5000", new DeviceStateStore(_harness.Files).Get(HuaweiBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task Two_quiet_minutes_write_the_original_back_once()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var huawei = Create();
        var hub = await _harness.ConnectAsync(huawei, quietAfter: TimeSpan.FromMinutes(2), time: time);
        await hub.SetBatteryHoldAsync(true, 0);
        Zero(_box);

        time.Advance(TimeSpan.FromMinutes(2));
        await InverterPluginHarness.Eventually(() => _box.Writes.Count == 2, "the quiet minutes should release the hold");
        time.Advance(TimeSpan.FromMinutes(2));
        await Task.Delay(300);
        await huawei.StopAsync(CancellationToken.None);

        Assert.Equal([Hold, Original], _box.Writes);
        Assert.Null(_harness.State.Get(HuaweiBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task Stopping_the_plugin_writes_the_original_back()
    {
        var huawei = Create();
        var hub = await _harness.ConnectAsync(huawei);
        await hub.SetBatteryHoldAsync(true, 0);
        Zero(_box);

        await huawei.StopAsync(CancellationToken.None);
        await huawei.StopAsync(CancellationToken.None);

        Assert.Equal([Hold, Original], _box.Writes);
    }

    [Fact]
    public async Task A_hold_left_by_a_crash_is_released_by_gleanvolts_first_command()
    {
        LeftByACrash();
        var hub = await _harness.ConnectAsync(Create());

        var released = await hub.SetBatteryHoldAsync(false, 0);

        Assert.False(released.Held);
        Assert.Equal([Original], _box.Writes);
        Assert.Null(_harness.State.Get(HuaweiBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task A_hold_left_by_a_crash_is_released_when_gleanvolt_never_comes()
    {
        LeftByACrash();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);

        // A Gleanvolt that never answers: the two minutes count from the start, connected or not.
        await _harness.ConnectAsync(Create(), attaches: false, quietAfter: TimeSpan.FromMinutes(2), time: time);
        await _harness.Hub!.DisposeAsync();
        time.Advance(TimeSpan.FromMinutes(2));

        await InverterPluginHarness.Eventually(() => _box.Writes.Count == 1, "the failsafe should put the original back");
        Assert.Equal([Original], _box.Writes);
    }

    [Fact]
    public async Task A_hold_left_by_a_crash_carries_on_when_gleanvolt_still_holds()
    {
        LeftByACrash();
        var hub = await _harness.ConnectAsync(Create());

        var held = await hub.SetBatteryHoldAsync(true, 0);

        Assert.True(held.Held);
        Assert.Empty(_box.Writes);
        Assert.Equal("5000", _harness.State.Get(HuaweiBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task Switching_dry_run_on_releases_a_live_hold_first()
    {
        var hub = await _harness.ConnectAsync(Create());
        await hub.SetBatteryHoldAsync(true, 0);
        Zero(_box);

        var dry = await hub.SetBatteryHoldAsync(true, 0, dryRun: true);

        // Arming again waits out the driver's minute after a write, in dry run too.
        Assert.Null(dry.Error);
        Assert.Equal([Hold, Original], _box.Writes);
        Assert.Null(_harness.State.Get(HuaweiBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task Behind_an_emma_the_inverter_reads_through_it()
    {
        await using var box = new FakeModbusServer();
        Load(box, "huawei-emma-battery-charging.json");
        await using var harness = Harness(box, ("HuaweiInverter:Topology", "emma"));
        harness.Recorder.Start();
        var huawei = new HuaweiInverter(harness.Modbus(), harness.Settings, harness.State, TimeProvider.System, NullLoggerFactory.Instance);

        var reading = await huawei.ReadAsync(CancellationToken.None);

        Assert.True(huawei.BehindEmma);
        Assert.Equal(-1500, reading.GridWatts);
        Assert.Equal(7200, reading.PvWatts);
        Assert.Equal(4000, reading.BatteryWatts);
        Assert.Contains($"unit 0 read holding 0x{HuaweiRegisterMap.EmmaGridActivePower:X4}", harness.Recorder.ToJson("huawei-inverter", "1", null), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_topology_stops_the_plugin_at_start()
    {
        await using var harness = Harness(_box, ("HuaweiInverter:Topology", "smartlogger"));

        var refused = Assert.Throws<ArgumentException>(() =>
            new HuaweiInverter(harness.Modbus(), harness.Settings, harness.State, TimeProvider.System, NullLoggerFactory.Instance));
        Assert.Contains("smartlogger", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreachable_inverter_is_a_problem_on_the_page_and_recovers()
    {
        await using var harness = new InverterPluginHarness(Plugin);
        var huawei = new HuaweiInverter(harness.Modbus(), harness.Settings, harness.State, TimeProvider.System, NullLoggerFactory.Instance);
        var nowhere = new FakeModbusServer();
        var closedPort = nowhere.Port;
        await nowhere.DisposeAsync();

        await Assert.ThrowsAsync<NoAddressException>(() => huawei.ReadAsync(CancellationToken.None));
        Assert.Equal(ProviderStatusCodes.NotSetUp, huawei.Status?.Code);

        harness.Settings.Address.Save($"127.0.0.1:{closedPort}");
        await Assert.ThrowsAnyAsync<Exception>(() => huawei.ReadAsync(CancellationToken.None));
        Assert.Equal(ProviderStatusCodes.Unreachable, huawei.Status?.Code);

        harness.Settings.Address.Save($"127.0.0.1:{_box.Port}");
        await huawei.ReadAsync(CancellationToken.None);
        Assert.True(huawei.Status?.Healthy);
    }

    [Fact]
    public async Task The_search_recognises_a_sun2000_by_its_model_name()
    {
        await using var solax = new FakeModbusServer();
        foreach (var (address, value) in Sun2000ConformanceTests.LoadFixture("solax-inverter.json").Input)
        {
            solax.Input[address] = value;
        }

        var search = new HuaweiSearch(_harness.Modbus());

        Assert.StartsWith("SUN2000", await search.ProbeAsync(_box.Address, CancellationToken.None), StringComparison.Ordinal);
        Assert.Null(await search.ProbeAsync(solax.Address, CancellationToken.None));
    }

    [Fact]
    public async Task Export_is_refused_and_writes_nothing()
    {
        var result = await Create().SetExportAsync(
            new InverterExportCommand(RequestId.New(), InverterExportTarget.Off, 5000, false, "test"), CancellationToken.None);

        Assert.Equal("This inverter has no export control.", result.Error);
        Assert.Empty(_box.Writes);
    }

    internal static void Load(FakeModbusServer box, string fixture)
    {
        // The fake answers every unit alike: an EMMA's unit 0 goes in with the inverter's registers.
        var dump = Sun2000ConformanceTests.LoadFixture(fixture);
        foreach (var (address, value) in dump.Holding.Concat(dump.Units.Values.SelectMany(unit => unit.Holding)))
        {
            box.Holding[address] = value;
        }
    }

    internal static void MaxDischarge(FakeModbusServer box, uint watts)
    {
        box.Holding[HuaweiRegisterMap.MaxDischargePower] = (ushort)(watts >> 16);
        box.Holding[HuaweiRegisterMap.MaxDischargePower + 1] = (ushort)watts;
    }

    private HuaweiInverter Create() =>
        new(_harness.Modbus(), _harness.Settings, _harness.State, TimeProvider.System, NullLoggerFactory.Instance);

    private InverterPluginHarness Harness() => Harness(_box);

    private static InverterPluginHarness Harness(FakeModbusServer box, params (string Key, string Value)[] more)
    {
        var configuration = new Dictionary<string, string?> { ["HuaweiInverter:Host"] = $"127.0.0.1:{box.Port}" };
        foreach (var (key, value) in more)
        {
            configuration[key] = value;
        }

        return new InverterPluginHarness(Plugin, configuration);
    }

    // The inverter takes the write: the register now reads 0.
    private static void Zero(FakeModbusServer box) => MaxDischarge(box, 0);

    // The last run held the battery and died: 0 on the inverter, the original in the state file.
    private void LeftByACrash()
    {
        Zero(_box);
        _harness.State.Set(HuaweiBatteryHold.OriginalKey, "5000");
    }
}
