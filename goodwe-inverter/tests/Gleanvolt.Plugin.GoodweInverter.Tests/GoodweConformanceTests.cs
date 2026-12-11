using Gleanvolt.Devices.Hosting;
using Gleanvolt.Modbus;
using Gleanvolt.Providers.Testing;

namespace Gleanvolt.Plugin.GoodweInverter.Tests;

/// <summary>
/// The ET driver against the recordings under Fixtures/: the signs Gleanvolt needs, the probe, and that reading writes
/// nothing. Every GoodWe fixture is <b>synthetic</b> until a tester's snapshot replaces it (Fixtures/README.md).
/// </summary>
public class GoodweConformanceTests
{
    private const double IdleToleranceWatts = 100;

    internal static RegisterDump LoadFixture(string name) =>
        RegisterDump.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)));

    private static RegisterDump NightImporting => LoadFixture("goodwe-night-importing.json");

    private static RegisterDump BatteryCharging => LoadFixture("goodwe-battery-charging.json");

    private static RegisterDump NightDischarging => LoadFixture("goodwe-night-discharging.json");

    private static IEnumerable<RegisterDump> Dumps => [NightImporting, BatteryCharging, NightDischarging];

    private static Task<DriverReading> ReadAsync(RegisterDump dump) => new GoodweEtDriver(new ReplayModbusClient(dump)).ReadAsync();

    [Fact]
    public async Task Night_import_reads_as_positive_grid_with_no_sun_and_the_battery_idle()
    {
        var reading = await ReadAsync(NightImporting);

        Assert.Equal(850, reading.GridWatts);
        Assert.Equal(0, reading.PvWatts);
        Assert.InRange(reading.BatteryWatts, -IdleToleranceWatts, IdleToleranceWatts);
        Assert.Equal(10, reading.BatterySocPercent);
    }

    [Fact]
    public async Task A_charging_battery_reads_as_positive_and_export_as_negative()
    {
        var reading = await ReadAsync(BatteryCharging);

        Assert.Equal(3500, reading.BatteryWatts);
        Assert.Equal(-1200, reading.GridWatts);
        Assert.Equal(6600, reading.PvWatts);
        Assert.Equal(62, reading.BatterySocPercent);
        Assert.Equal(new PhaseWatts(1040, 1030, 1030), reading.InverterOutputPerPhase);
    }

    [Fact]
    public async Task A_discharging_battery_reads_as_negative()
    {
        var reading = await ReadAsync(NightDischarging);

        Assert.Equal(-1200, reading.BatteryWatts);
        Assert.Equal(50, reading.GridWatts);
    }

    [Fact]
    public async Task Every_reading_is_in_range()
    {
        foreach (var dump in Dumps)
        {
            var reading = await ReadAsync(dump);

            Assert.InRange(reading.BatterySocPercent, 0, 100);
            Assert.True(reading.PvWatts >= 0, dump.Note);
            Assert.True(double.IsFinite(reading.GridWatts) && double.IsFinite(reading.BatteryWatts), dump.Note);
        }
    }

    [Fact]
    public void An_unused_mppt_input_reading_all_ones_counts_as_no_power()
    {
        var runtime = new ushort[GoodweRegisterMap.RuntimeBlockCount];
        runtime[1] = 2_000;                         // PV1, low word
        runtime[(4 * 2) + 0] = 0xFFFF;               // PV3, both words all ones
        runtime[(4 * 2) + 1] = 0xFFFF;

        var reading = GoodweEtDriver.Decode(runtime, new ushort[GoodweRegisterMap.MeterBlockCount], 50);

        Assert.Equal(2_000, reading.PvWatts);
    }

    [Fact]
    public async Task Reading_and_probing_write_nothing()
    {
        foreach (var dump in Dumps)
        {
            var client = new ReplayModbusClient(dump);
            var driver = new GoodweEtDriver(client);

            await driver.ReadAsync();
            await driver.ProbeAsync();

            Assert.Empty(client.Writes);
        }
    }

    [Fact]
    public async Task The_probe_recognises_a_goodwe_by_its_model_name()
    {
        foreach (var dump in Dumps)
        {
            var probe = await new GoodweEtDriver(new ReplayModbusClient(dump)).ProbeAsync();
            Assert.True(probe.Recognised, dump.Note);
        }

        Assert.Equal("GW10K-ET", await new GoodweEtDriver(new ReplayModbusClient(NightImporting)).ReadModelNameAsync());
    }

    [Fact]
    public async Task The_probe_does_not_recognise_another_family()
    {
        try
        {
            Assert.False((await new GoodweEtDriver(new ReplayModbusClient(LoadFixture("solax-inverter.json"))).ProbeAsync()).Recognised);
        }
        catch (ModbusDeviceException)
        {
            // A device that keeps nothing at the model name's address: a refusal too.
        }
    }

    [Fact]
    public async Task The_snapshot_covers_every_register_the_driver_reads()
    {
        var client = new ReplayModbusClient(BatteryCharging);
        var driver = new GoodweEtDriver(client);

        await driver.ReadAsync();
        await driver.ProbeAsync();
        await driver.BatteryHold.ApplyAsync(hold: true, 0, DateTimeOffset.UnixEpoch, dryRun: true);
        await driver.ExportControl.ApplyAsync(ExportTarget.Unchanged, dryRun: true, null, DateTimeOffset.UnixEpoch);

        var covered = GoodweEtDriver.Snapshot.Ranges
            .SelectMany(range => range.Addresses.Select(address => (range.Table, address)))
            .ToHashSet();
        Assert.All(client.Reads.SelectMany(read => read.Addresses.Select(address => (read.Table, address))),
            read => Assert.Contains(read, covered));
    }

    [Theory]
    [InlineData("goodwe-night-importing.json")]
    [InlineData("goodwe-battery-charging.json")]
    [InlineData("goodwe-night-discharging.json")]
    public void The_recordings_keep_no_serial_number(string file)
    {
        var holding = LoadFixture(file).Holding;

        Assert.All(
            Enumerable.Range(GoodweRegisterMap.SerialNumber, GoodweRegisterMap.SerialNumberCount),
            address => Assert.False(holding.ContainsKey((ushort)address), $"{file} keeps the serial number at {address}."));
    }
}
