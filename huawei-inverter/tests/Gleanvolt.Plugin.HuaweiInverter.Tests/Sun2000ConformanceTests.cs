using Gleanvolt.Devices.Hosting;
using Gleanvolt.Modbus;
using Gleanvolt.Providers.Testing;

namespace Gleanvolt.Plugin.HuaweiInverter.Tests;

/// <summary>
/// What every inverter driver was held to in Gleanvolt (issue #319), for the SUN2000 through either topology. A
/// subclass names its recordings; every test here runs against them.
/// </summary>
public abstract class Sun2000ConformanceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Whether the recordings are of an inverter behind an EMMA.</summary>
    protected virtual bool BehindEmma => false;

    /// <summary>At night, battery idle, the house importing from the grid.</summary>
    protected abstract RegisterDump NightImporting { get; }

    /// <summary>The battery charging.</summary>
    protected abstract RegisterDump BatteryCharging { get; }

    /// <summary>A device of another family at the address: what the probe must not mistake for this one.</summary>
    protected abstract RegisterDump OtherFamily { get; }

    /// <summary>Every recording of this family; the range checks run on each.</summary>
    protected virtual IEnumerable<RegisterDump> Dumps => [NightImporting, BatteryCharging];

    /// <summary>How far from zero "idle" and "no sun" may read, in watts.</summary>
    protected virtual double IdleToleranceWatts => 100;

    private RegisterSnapshotSpec Spec => HuaweiSun2000Driver.SnapshotFor(BehindEmma);

    /// <summary>A driver on <paramref name="client"/>, through this suite's topology.</summary>
    protected HuaweiSun2000Driver CreateDriver(IModbusClient client) => new(client, behindEmma: BehindEmma);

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
    public async Task Every_reading_is_in_range()
    {
        foreach (var dump in Dumps)
        {
            var reading = await ReadAsync(dump);

            Assert.InRange(reading.BatterySocPercent, 0, 100);
            Assert.True(double.IsFinite(reading.PvWatts) && double.IsFinite(reading.GridWatts) && double.IsFinite(reading.BatteryWatts), Describe(dump));
            Assert.True(reading.PvWatts >= 0, Describe(dump) + ": PV cannot be negative.");
        }
    }

    [Fact]
    public async Task Reading_and_probing_write_nothing()
    {
        foreach (var dump in Dumps)
        {
            var client = new ReplayModbusClient(dump);
            var driver = CreateDriver(client);

            await driver.ReadAsync();
            await driver.ProbeAsync();

            Assert.Empty(client.Writes);
        }
    }

    [Fact]
    public async Task In_dry_run_holding_and_releasing_write_nothing()
    {
        var client = new ReplayModbusClient(WithMaxDischarge(NightImporting, 5000));
        var hold = CreateDriver(client).BatteryHold;

        await hold.ApplyAsync(hold: true, activePowerTargetWatts: 0, T0, dryRun: true);
        await hold.ApplyAsync(hold: false, activePowerTargetWatts: 0, T0.AddSeconds(5), dryRun: true);

        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task The_hold_writes_to_arm_and_to_release_and_nothing_in_a_steady_state()
    {
        var client = new ReplayModbusClient(WithMaxDischarge(NightImporting, 5000));
        var hold = CreateDriver(client).BatteryHold;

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
    }

    [Fact]
    public async Task The_probe_recognises_this_family()
    {
        foreach (var dump in Dumps)
        {
            Assert.True((await CreateDriver(new ReplayModbusClient(dump)).ProbeAsync()).Recognised, Describe(dump) + " was not recognised.");
        }
    }

    [Fact]
    public async Task The_probe_does_not_recognise_another_family()
    {
        try
        {
            Assert.False((await CreateDriver(new ReplayModbusClient(OtherFamily)).ProbeAsync()).Recognised);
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
        var driver = CreateDriver(client);

        await driver.ReadAsync();
        await driver.ProbeAsync();
        await driver.ReadModelNameAsync();

        var covered = Spec.Ranges
            .SelectMany(range => range.Addresses.Select(address => (range.UnitId, range.Table, address)))
            .ToHashSet();
        Assert.All(client.Reads.SelectMany(read => read.Addresses.Select(address => (read.UnitId, read.Table, address))),
            read => Assert.Contains(read, covered));
    }

    [Fact]
    public async Task A_snapshot_replays_the_driver_and_keeps_no_serial()
    {
        var snapshot = await RegisterSnapshot.TakeAsync(new ReplayModbusClient(NightImporting), Spec, new RegisterDump { Driver = "huawei" });

        Assert.Equal(await ReadAsync(NightImporting), await ReadAsync(snapshot));
        SerialRedacted(snapshot);
    }

    [Fact]
    public void The_recordings_keep_no_serial()
    {
        foreach (var dump in Dumps)
        {
            SerialRedacted(dump);
        }
    }

    /// <summary>Loads a fixture.</summary>
    protected static RegisterDump Load(string path) => RegisterDump.FromJson(File.ReadAllText(path));

    /// <summary>Loads a fixture by its file name.</summary>
    internal static RegisterDump LoadFixture(string name) => Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    // The fixtures have no maximum discharging power: the hold needs one to keep.
    private static RegisterDump WithMaxDischarge(RegisterDump dump, uint watts) => dump with
    {
        Holding = new Dictionary<ushort, ushort>(dump.Holding)
        {
            [HuaweiRegisterMap.MaxDischargePower] = (ushort)(watts >> 16),
            [HuaweiRegisterMap.MaxDischargePower + 1] = (ushort)watts,
        },
    };

    private Task<DriverReading> ReadAsync(RegisterDump dump) => CreateDriver(new ReplayModbusClient(dump)).ReadAsync();

    private void SerialRedacted(RegisterDump dump)
    {
        var serial = Spec.SerialNumber!;
        var characters = serial.Addresses
            .Where(dump.Holding.ContainsKey)
            .SelectMany(address => new[] { (char)(dump.Holding[address] >> 8), (char)(dump.Holding[address] & 0xFF) });

        Assert.All(characters, character => Assert.True(character is '\0' or RegisterSnapshot.RedactedCharacter,
            $"{Describe(dump)} keeps a serial number character '{character}'."));
    }

    private static string Describe(RegisterDump dump) =>
        string.IsNullOrEmpty(dump.Note) ? $"The {dump.Family} dump" : $"The {dump.Family} dump ({dump.Note})";
}
