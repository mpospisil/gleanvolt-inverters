using System.Globalization;
using Microsoft.Extensions.Logging;
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.GoodweInverter;

/// <summary>
/// The GoodWe ET's battery hold: the EMS mode (<see cref="GoodweRegisterMap.EmsMode"/>) set to "Charge PV" with its
/// power (<see cref="GoodweRegisterMap.EmsPowerSet"/>) at 0, so the battery charges from PV only and never discharges, as
/// evcc holds it; the mode and power that were there are written back to release. Written only on a change of state,
/// never every poll. Huawei's pattern, with a pair of registers in place of one.
///
/// <para><b>A lasting setting.</b> If Gleanvolt stops during a hold without releasing it, the battery stays blocked
/// until something writes the registers again. So:</para>
/// <list type="bullet">
/// <item>The original mode and power are stored (<see cref="IDriverStateStore"/>, on disk in the host) <i>before</i> the
/// hold is written; a store that fails means no write.</item>
/// <item>They are written back on release, and whenever Gleanvolt can no longer end the hold itself
/// (<see cref="ReleaseOnShutdownAsync"/>): the plugin stopping, and Gleanvolt going quiet.</item>
/// <item>The first command after a start recovers from a crash: if an original is stored, the registers read the hold
/// and no hold is due, the original goes back, and the log says so.</item>
/// <item>The hold's own setting is never stored as the original. Registers that already read it with nothing stored
/// are somebody else's setting: logged and left alone.</item>
/// </list>
///
/// <para><b>The power first, then the mode,</b> each with the function code evcc uses (multiple for the power, single
/// for the mode): a mode of "Charge PV" never meets a stale power that would let it charge from the grid.</para>
///
/// <para><b>Arming is spaced</b> (<see cref="MinArmInterval"/>): the settings may live in memory with a limited number
/// of writes. Releasing is never delayed.</para>
///
/// <para><b>Dry run is decided per command.</b> A dry run writes and stores nothing. When a command's dry run differs
/// from the last one's, a live hold still on the inverter is released first.</para>
///
/// <para>The target the controller computes is not used: the hold blocks discharge outright.</para>
/// </summary>
public sealed class GoodweBatteryHold
{
    /// <summary>The state key the original EMS mode and power are kept under ("mode,watts").</summary>
    public const string OriginalKey = "goodwe:emsOriginal";

    /// <summary>The shortest time between a write and the next arming.</summary>
    public static TimeSpan MinArmInterval { get; } = TimeSpan.FromMinutes(1);

    private static readonly EmsSetting Held = new(GoodweRegisterMap.EmsModeChargePv, 0);

    private readonly IModbusClient _client;
    private readonly IDriverStateStore _state;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    private bool _dryRun;
    private bool _recovered;
    private bool _held;
    private DateTimeOffset? _armedAt;
    private DateTimeOffset? _lastWriteAt;

    // In dry run nothing is stored, so the original a release would write back is remembered here, for the log only.
    private EmsSetting? _dryRunOriginal;

    public GoodweBatteryHold(IModbusClient client, IDriverStateStore state, ILogger logger, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(logger);
        _client = client;
        _state = state;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public async Task<BatteryHoldState> ApplyAsync(
        bool hold, double activePowerTargetWatts, DateTimeOffset now, bool dryRun = false, CancellationToken cancellationToken = default)
    {
        if (dryRun != _dryRun)
        {
            if (Stored() is not null)
            {
                _logger.LogInformation(
                    "Dry run switched {State}: releasing the GoodWe battery hold a live command left on the inverter first.",
                    dryRun ? "on" : "off");
                await ReleaseStoredAsync(now, cancellationToken).ConfigureAwait(false);
            }

            _dryRun = dryRun;
            _held = false;
            _armedAt = null;
            _dryRunOriginal = null;
        }

        if (!_recovered)
        {
            await RecoverAsync(hold, now, cancellationToken).ConfigureAwait(false);
            _recovered = true;
        }

        if (hold == _held)
        {
            return State(wrote: false);
        }

        return hold
            ? await ArmAsync(now, cancellationToken).ConfigureAwait(false)
            : await ReleaseAsync(now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Ends the hold because Gleanvolt can't: the plugin is stopping, or Gleanvolt went quiet. A stored original is
    /// written back whatever the last command's dry run; a dry-run hold only forgets itself. True when it wrote.
    /// </summary>
    public async Task<bool> ReleaseOnShutdownAsync(CancellationToken cancellationToken = default)
    {
        var wrote = false;
        if (Stored() is not null)
        {
            _logger.LogInformation("Releasing the GoodWe battery hold so the battery is not left blocked.");
            await ReleaseStoredAsync(_time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            wrote = true;
        }
        else if (_held && _dryRun)
        {
            _logger.LogInformation("[DRY RUN] would release the GoodWe battery hold.");
        }

        _held = false;
        _armedAt = null;
        _dryRunOriginal = null;
        return wrote;
    }

    private async Task ReleaseStoredAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (Stored() is not { } original)
        {
            return;
        }

        await WriteAsync(original, cancellationToken).ConfigureAwait(false);
        _state.Set(OriginalKey, null);
        _lastWriteAt = now;
        _held = false;
        _armedAt = null;
    }

    // A stored original means the last run changed the settings and did not put them back.
    private async Task RecoverAsync(bool hold, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (Stored() is not { } original)
        {
            return;
        }

        var current = await ReadAsync(cancellationToken).ConfigureAwait(false);
        if (current != Held)
        {
            // Put back by someone else (SEMS, an installer): the stored value is stale.
            _logger.LogInformation(
                "A stored original EMS setting ({Original}) was found, but the inverter reads {Current}: the hold was already "
                + "released. Forgetting the stored value.",
                original, current);
            _state.Set(OriginalKey, null);
            return;
        }

        if (hold)
        {
            _logger.LogInformation(
                "The GoodWe battery hold from before the restart is still on (EMS {Held}, original {Original} stored); keeping it.",
                Held, original);
            _held = true;
            _armedAt = now;
            return;
        }

        _logger.LogWarning(
            "The GoodWe battery hold was left on by an earlier run (EMS {Held}); restoring the original {Original}.", Held, original);
        await WriteAsync(original, cancellationToken).ConfigureAwait(false);
        _state.Set(OriginalKey, null);
        _lastWriteAt = now;
    }

    private async Task<BatteryHoldState> ArmAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_lastWriteAt is { } last && now - last < MinArmInterval)
        {
            _logger.LogDebug("GoodWe battery hold: not arming within {Interval} of the last write.", MinArmInterval);
            return State(wrote: false);
        }

        var current = await ReadAsync(cancellationToken).ConfigureAwait(false);
        if (current == Held)
        {
            // Never store the hold as the original: a release would write it back and block the battery for good.
            _logger.LogWarning(
                "The GoodWe battery hold was asked for, but the EMS setting already reads {Held} and no original is stored: it "
                + "was set by someone else. Leaving it alone; Gleanvolt will not change it on release either.",
                Held);
            _held = true;
            _armedAt = now;
            return State(wrote: false);
        }

        if (_dryRun)
        {
            _dryRunOriginal = current;
            _logger.LogInformation("[DRY RUN] would hold the GoodWe battery: EMS {Original} -> {Held}.", current, Held);
        }
        else
        {
            // Stored first: if it cannot be kept, the hold is not written.
            _state.Set(OriginalKey, current.ToString());
            _logger.LogInformation("Holding the GoodWe battery: EMS {Original} -> {Held}.", current, Held);
            await WriteAsync(Held, cancellationToken).ConfigureAwait(false);
        }

        _held = true;
        _armedAt = now;
        _lastWriteAt = now;
        return State(wrote: true);
    }

    private async Task<BatteryHoldState> ReleaseAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_dryRun)
        {
            _logger.LogInformation(
                "[DRY RUN] would release the GoodWe battery hold: EMS {Held} -> {Original}.",
                Held, (object?)_dryRunOriginal ?? "the stored original");
            _dryRunOriginal = null;
            return Released(now, wrote: true);
        }

        if (Stored() is not { } original)
        {
            _logger.LogWarning("Releasing the GoodWe battery hold, but no original EMS setting is stored; the inverter is left as it is.");
            return Released(now, wrote: false);
        }

        _logger.LogInformation("Releasing the GoodWe battery hold: EMS {Held} -> {Original}.", Held, original);
        await WriteAsync(original, cancellationToken).ConfigureAwait(false);
        _state.Set(OriginalKey, null);
        _lastWriteAt = now;
        return Released(now, wrote: true);
    }

    private BatteryHoldState Released(DateTimeOffset now, bool wrote)
    {
        _held = false;
        _armedAt = null;
        if (wrote)
        {
            _lastWriteAt = now;
        }

        return State(wrote);
    }

    private BatteryHoldState State(bool wrote) =>
        new(_held, _held ? 0 : null, _held ? _armedAt : null, wrote);

    private EmsSetting? Stored() => EmsSetting.Parse(_state.Get(OriginalKey)) is { } stored && stored != Held ? stored : null;

    private async Task<EmsSetting> ReadAsync(CancellationToken cancellationToken)
    {
        var registers = await _client.ReadHoldingRegistersAsync(GoodweRegisterMap.EmsMode, 2, cancellationToken).ConfigureAwait(false);
        return new EmsSetting(registers[0], registers[1]);
    }

    private async Task WriteAsync(EmsSetting setting, CancellationToken cancellationToken)
    {
        await _client.WriteMultipleRegistersAsync(GoodweRegisterMap.EmsPowerSet, [setting.Watts], cancellationToken).ConfigureAwait(false);
        await _client.WriteSingleRegisterAsync(GoodweRegisterMap.EmsMode, setting.Mode, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The EMS mode and its power, as the inverter holds them.</summary>
    private readonly record struct EmsSetting(ushort Mode, ushort Watts)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Mode},{Watts}");

        public static EmsSetting? Parse(string? value) =>
            value?.Split(',') is [var mode, var watts]
            && ushort.TryParse(mode, NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            && ushort.TryParse(watts, NumberStyles.None, CultureInfo.InvariantCulture, out var w)
                ? new EmsSetting(m, w)
                : null;
    }
}
