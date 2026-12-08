using Gleanvolt.Devices.Hosting;
using Gleanvolt.Providers.Testing;
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.HuaweiInverter.Tests;

/// <summary>
/// The SUN2000 driver behind an EMMA (issue #322) against the conformance tests: the grid from the EMMA on
/// unit 0, PV and the battery from the inverter through it. The fixtures are <b>synthetic</b>, from evcc's
/// <c>huawei-emma.yaml</c>; the EMMA's grid sign is the assumption a tester's dump (#325) has to confirm.
/// </summary>
public class HuaweiEmmaConformanceTests : Sun2000ConformanceTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    protected override bool BehindEmma => true;

    protected override RegisterDump NightImporting => Load(Fixture("huawei-emma-night-importing.json"));

    protected override RegisterDump BatteryCharging => Load(Fixture("huawei-emma-battery-charging.json"));

    /// <summary>A SolaX inverter at the address: no EMMA answers on unit 0, and no SUN2000 behind it.</summary>
    protected override RegisterDump OtherFamily => Load(Fixture("solax-inverter.json"));

    [Fact]
    public async Task The_grid_is_read_from_the_emma_and_the_rest_from_the_inverter()
    {
        var client = new ReplayModbusClient(BatteryCharging);

        var reading = await CreateDriver(client).ReadAsync();

        Assert.Equal(-1500, reading.GridWatts);
        Assert.Equal(7200, reading.PvWatts);
        Assert.Equal(4000, reading.BatteryWatts);
        Assert.Equal([null, (byte?)0, null], client.Reads.Select(read => read.UnitId));
        Assert.Equal(HuaweiRegisterMap.EmmaGridActivePower, client.Reads[1].Start);
    }

    [Fact]
    public async Task Through_the_dongle_the_same_recording_has_no_meter_to_read()
    {
        // The topology matters: without it, the driver asks the inverter for a meter it does not have here.
        var driver = new HuaweiSun2000Driver(new ReplayModbusClient(NightImporting));

        await Assert.ThrowsAsync<ModbusDeviceException>(() => driver.ReadAsync());
    }

    [Fact]
    public async Task The_probe_asks_the_emma_before_the_inverter()
    {
        var client = new ReplayModbusClient(NightImporting);

        var probe = await CreateDriver(client).ProbeAsync();

        Assert.True(probe.Recognised);
        Assert.Equal((byte?)0, client.Reads[0].UnitId);
    }

    [Fact]
    public void An_unknown_topology_is_refused()
    {
        Assert.Throws<ArgumentException>(() => HuaweiSun2000Driver.IsBehindEmma("smartlogger"));
        Assert.False(HuaweiSun2000Driver.IsBehindEmma("dongle"));
        Assert.False(HuaweiSun2000Driver.IsBehindEmma(""));
        Assert.True(HuaweiSun2000Driver.IsBehindEmma("EMMA"));
    }
}
