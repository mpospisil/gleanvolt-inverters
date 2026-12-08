using Gleanvolt.Inverters;

namespace Gleanvolt.Plugin.SolaxInverter;

// The few types the driver shared with Gleanvolt's other built-in drivers up to 1.4, kept here as they were.

/// <summary>A register, named for logs.</summary>
public sealed record RegisterDescriptor(ushort Address, string Name, string Unit);

/// <summary>The inverter's output per phase, in watts.</summary>
public sealed record PhaseWatts(double L1, double L2, double L3);

/// <summary>One reading of the inverter, in the contract's units and signs (grid positive = importing).</summary>
public sealed record DriverReading(double PvWatts, double GridWatts, double BatteryWatts, double BatterySocPercent, PhaseWatts? InverterOutputPerPhase);

/// <summary>Whether a device answered the probe as a SolaX inverter, and the state of charge it read.</summary>
public sealed record InverterProbeResult(bool Recognised, ushort Value);

/// <summary>
/// What the battery discharge hold believes the inverter is doing. Reported state, not a read-back: the command
/// register cannot be read back.
/// </summary>
/// <param name="Held">Whether a hold command is currently armed.</param>
/// <param name="ActivePowerTargetWatts">The target last written, or null when not held.</param>
/// <param name="ArmedAt">When the currently-armed command was written, or null when not held.</param>
/// <param name="Wrote">Whether this cycle issued a write (true on arm, release, retarget and renewal).</param>
public readonly record struct BatteryHoldState(bool Held, double? ActivePowerTargetWatts, DateTimeOffset? ArmedAt, bool Wrote);

/// <summary>Where Gleanvolt wants grid export to be (the contract's <c>InverterExportTarget</c>).</summary>
public enum ExportTarget
{
    /// <summary>Leave it as it is; read only.</summary>
    Unchanged,

    /// <summary>Export allowed: a limit of 0 is raised to the maximum given; a non-zero limit is left as it is.</summary>
    On,

    /// <summary>Export blocked: the limit is written as 0, after the driver marks that it set the zero.</summary>
    Off,

    /// <summary>Stop controlling: if the driver holds export off, the maximum is written and the marker cleared.</summary>
    Release,

    /// <summary>The owner saved a maximum: it is written whatever the limit reads now, and the marker is cleared.</summary>
    Maximum,
}

/// <summary>What <see cref="SolaxExportControl.ApplyAsync"/> found and did.</summary>
public sealed record ExportControlState(
    bool? ExportOn, bool Wrote, bool InverterAtZero, string? Error, int? LimitWatts = null, int? ReadWatts = null,
    int? RegisterWatts = null);

/// <summary>
/// A few values the driver must keep across a restart. Throws from <see cref="Set"/> when a value cannot be kept: the
/// driver must not change a lasting setting whose record it could not keep.
/// </summary>
public interface IDriverStateStore
{
    /// <summary>The value under <paramref name="key"/>, or null when there is none.</summary>
    string? Get(string key);

    /// <summary>Stores the value, or removes the key when it is null. Throws when it cannot.</summary>
    void Set(string key, string? value);
}

/// <summary>A store that forgets everything when the process ends: for tests.</summary>
public sealed class InMemoryDriverStateStore : IDriverStateStore
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? Get(string key)
    {
        lock (_values)
        {
            return _values.GetValueOrDefault(key);
        }
    }

    public void Set(string key, string? value)
    {
        lock (_values)
        {
            if (value is null)
            {
                _values.Remove(key);
            }
            else
            {
                _values[key] = value;
            }
        }
    }
}

/// <summary>The plugin's <see cref="DeviceStateStore"/> as the driver expects it: a value that could not be kept throws.</summary>
public sealed class PluginDriverState(DeviceStateStore store) : IDriverStateStore
{
    public string? Get(string key) => store.Get(key);

    public void Set(string key, string? value)
    {
        if (!store.Set(key, value))
        {
            throw new IOException($"The plugin could not keep '{key}' in its data directory.");
        }
    }
}
