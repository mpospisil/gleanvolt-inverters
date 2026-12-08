using Gleanvolt.Devices.Hosting;
using Gleanvolt.Modbus;
using Gleanvolt.Providers.Testing;

namespace Gleanvolt.Plugin.SolaxInverter.Tests;

/// <summary>
/// The driver against the conformance tests every inverter driver was held to in Gleanvolt (issue #319), on real
/// recordings of the reference installation. The EV charger's recording caught a probe that took it for an inverter:
/// its 0x001C reads 24, a plausible state of charge.
/// </summary>
public class SolaxConformanceTests
{
    private const double IdleToleranceWatts = 100;
    private static readonly DateTimeOffset T0 = new(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);

    private static RegisterDump NightImporting => Load("solax-night-importing.json");

    private static RegisterDump BatteryCharging => Load("solax-battery-charging.json");

    private static RegisterDump OtherFamily => Load("solax-ev-charger.json");

    private static RegisterDump NightDischarging => Load("solax-night-discharging.json");

    private static RegisterDump NightEvCharging => Load("solax-night-ev-charging.json");

    private static IEnumerable<RegisterDump> Dumps => [NightImporting, BatteryCharging, NightDischarging, NightEvCharging];

    [Fact]
    public async Task Night_import_reads_as_positive_grid_with_no_sun_and_the_battery_idle()
    {
        var reading = await ReadAsync(NightImporting);

        Assert.True(reading.GridWatts > 0, $"Importing at night must read as positive grid; read {reading.GridWatts} W.");
        Assert.InRange(reading.PvWatts, 0, IdleToleranceWatts);
        Assert.InRange(reading.BatteryWatts, -IdleToleranceWatts, IdleToleranceWatts);
    }

    [Fact]
    public async Task A_charging_battery_reads_as_positive_battery()
    {
        var reading = await ReadAsync(BatteryCharging);

        Assert.True(reading.BatteryWatts > IdleToleranceWatts, $"A charging battery must read as positive; read {reading.BatteryWatts} W.");
    }

    [Fact]
    public async Task A_discharging_battery_at_night_reads_as_negative_battery_with_no_sun()
    {
        var reading = await ReadAsync(NightDischarging);

        Assert.True(reading.BatteryWatts < -IdleToleranceWatts, $"A discharging battery must read as negative; read {reading.BatteryWatts} W.");
        Assert.InRange(reading.PvWatts, 0, IdleToleranceWatts);
        Assert.InRange(reading.BatterySocPercent, 1, 100);
    }

    [Fact]
    public async Task A_car_charging_at_night_reads_as_the_meters_own_import()
    {
        var reading = await ReadAsync(NightEvCharging);

        // The meter read 7485 W. It is blind on L3 at the reference installation, and scaling for that is Gleanvolt's
        // job, not the driver's: the driver reports what the meter says.
        Assert.Equal(7485, reading.GridWatts);
        Assert.InRange(reading.BatteryWatts, -IdleToleranceWatts, IdleToleranceWatts);
        Assert.InRange(reading.PvWatts, 0, IdleToleranceWatts);
    }

    [Fact]
    public async Task Every_reading_is_in_range_and_has_its_phases()
    {
        foreach (var dump in Dumps)
        {
            var reading = await ReadAsync(dump);

            Assert.InRange(reading.BatterySocPercent, 0, 100);
            Assert.True(double.IsFinite(reading.PvWatts) && double.IsFinite(reading.GridWatts) && double.IsFinite(reading.BatteryWatts), Describe(dump));
            Assert.True(reading.PvWatts >= 0, Describe(dump) + ": PV cannot be negative.");
            Assert.NotNull(reading.InverterOutputPerPhase);
        }
    }

    [Fact]
    public async Task Reading_and_probing_write_nothing()
    {
        foreach (var dump in Dumps)
        {
            var client = new ReplayModbusClient(dump);
            var driver = Driver(client);

            await driver.ReadAsync();
            await driver.ProbeAsync();

            Assert.Empty(client.Writes);
        }
    }

    [Fact]
    public async Task In_dry_run_holding_and_releasing_write_nothing()
    {
        var client = new ReplayModbusClient(NightImporting);
        var hold = Driver(client).BatteryHold;

        await hold.ApplyAsync(hold: true, activePowerTargetWatts: 0, T0, dryRun: true);
        await hold.ApplyAsync(hold: false, activePowerTargetWatts: 0, T0.AddSeconds(5), dryRun: true);

        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task A_dry_run_hold_does_not_make_a_live_one_look_armed()
    {
        var client = new ReplayModbusClient(NightImporting);
        var hold = Driver(client).BatteryHold;

        await hold.ApplyAsync(hold: true, activePowerTargetWatts: 0, T0, dryRun: true);
        var live = await hold.ApplyAsync(hold: true, activePowerTargetWatts: 0, T0.AddSeconds(1));

        Assert.True(live.Wrote);
        Assert.Single(client.Writes);
    }

    [Fact]
    public async Task The_hold_writes_to_arm_and_to_release_and_nothing_in_a_steady_state()
    {
        var client = new ReplayModbusClient(NightImporting);
        var hold = Driver(client).BatteryHold;

        var released = await hold.ApplyAsync(hold: false, activePowerTargetWatts: 0, T0);
        Assert.Empty(client.Writes);
        Assert.False(released.Wrote);

        var armed = await hold.ApplyAsync(hold: true, activePowerTargetWatts: 0, T0);
        Assert.True(armed.Held);
        Assert.True(armed.Wrote);
        var afterArm = client.Writes.Count;
        Assert.True(afterArm > 0, "Arming the hold must write.");

        var steady = await hold.ApplyAsync(hold: true, activePowerTargetWatts: 0, T0.AddSeconds(1));
        Assert.False(steady.Wrote);
        Assert.Equal(afterArm, client.Writes.Count);

        var release = await hold.ApplyAsync(hold: false, activePowerTargetWatts: 0, T0.AddSeconds(2));
        Assert.False(release.Held);
        Assert.True(release.Wrote);
        Assert.True(client.Writes.Count > afterArm, "Releasing a hold must write the release.");

        var afterRelease = client.Writes.Count;
        await hold.ApplyAsync(hold: false, activePowerTargetWatts: 0, T0.AddSeconds(3));
        Assert.Equal(afterRelease, client.Writes.Count);
    }

    [Fact]
    public async Task The_probe_recognises_this_family()
    {
        foreach (var dump in Dumps)
        {
            Assert.True((await Driver(new ReplayModbusClient(dump)).ProbeAsync()).Recognised, Describe(dump) + " was not recognised.");
        }
    }

    [Fact]
    public async Task The_probe_does_not_recognise_the_charger()
    {
        try
        {
            Assert.False((await Driver(new ReplayModbusClient(OtherFamily)).ProbeAsync()).Recognised);
        }
        catch (ModbusDeviceException)
        {
            // A device that keeps nothing at the address the family is known by: a refusal too.
        }
    }

    [Fact]
    public async Task The_snapshot_covers_every_register_the_driver_reads()
    {
        var client = new ReplayModbusClient(NightImporting);
        var driver = Driver(client);

        await driver.ReadAsync();
        await driver.ProbeAsync();
        await driver.ExportControl.ApplyAsync(ExportTarget.Unchanged, false, null, T0);

        var covered = SolaxInverterDriver.Snapshot.Ranges
            .SelectMany(range => range.Addresses.Select(address => (range.UnitId, range.Table, address)))
            .ToHashSet();
        Assert.All(client.Reads.SelectMany(read => read.Addresses.Select(address => (read.UnitId, read.Table, address))),
            read => Assert.Contains(read, covered));
    }

    [Fact]
    public async Task A_snapshot_replays_the_driver_and_keeps_only_the_serial_prefix()
    {
        var snapshot = await RegisterSnapshot.TakeAsync(
            new ReplayModbusClient(NightImporting), SolaxInverterDriver.Snapshot, new RegisterDump { Driver = "solax" });

        Assert.Equal(await ReadAsync(NightImporting), await ReadAsync(snapshot));
        SerialRedacted(snapshot);
    }

    [Fact]
    public void The_recordings_keep_only_the_serial_prefix()
    {
        // The fixtures are committed: a serial number in one is an installation's identity in a public repository.
        foreach (var dump in Dumps.Append(OtherFamily))
        {
            SerialRedacted(dump);
        }
    }

    internal static RegisterDump Load(string name) =>
        RegisterDump.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)));

    private static SolaxInverterDriver Driver(IModbusClient client) => new(client, new InMemoryDriverStateStore());

    private static Task<DriverReading> ReadAsync(RegisterDump dump) => Driver(new ReplayModbusClient(dump)).ReadAsync();

    private static void SerialRedacted(RegisterDump dump)
    {
        var serial = SolaxInverterDriver.Snapshot.SerialNumber!;
        var characters = serial.Addresses
            .Where(dump.Holding.ContainsKey)
            .SelectMany(address => new[] { (char)(dump.Holding[address] >> 8), (char)(dump.Holding[address] & 0xFF) })
            .ToList();

        for (var index = SolaxInverterDriver.ModelPrefixLength; index < characters.Count; index++)
        {
            Assert.True(characters[index] is '\0' or RegisterSnapshot.RedactedCharacter,
                $"{Describe(dump)}: serial number character {index} is '{characters[index]}', past the prefix.");
        }
    }

    private static string Describe(RegisterDump dump) =>
        string.IsNullOrEmpty(dump.Note) ? $"The {dump.Family} dump" : $"The {dump.Family} dump ({dump.Note})";
}
