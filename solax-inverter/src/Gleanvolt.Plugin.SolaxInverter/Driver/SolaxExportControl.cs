using System.Globalization;
using Microsoft.Extensions.Logging;
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.SolaxInverter;

/// <summary>
/// SolaX grid export control: the export control user limit, read at
/// <see cref="InverterRegisterMap.ExportLimitRead"/> and written at
/// <see cref="InverterRegisterMap.ExportLimitWrite"/>. The raw value is in tens of watts (750 = 7.5 kW); the
/// maximum given in watts is written as watts / 10, rounded. Writing 0 switches export off; switching it on, a
/// Save and a hand-back write the maximum the caller gives. No original limit is kept: the maximum is the limit.
///
/// <list type="bullet">
/// <item>Before writing 0 the driver marks (<see cref="MarkerKey"/>, persisted in <see cref="IDriverStateStore"/>)
/// that the zero is its own; a store that fails means no write, and a write that fails takes the marker set for it
/// away again. A successful non-zero write clears it, as does a hand-back that finds the limit raised already.</item>
/// <item>The marker is what makes a hand-back write the maximum once, and what the coordinator warns about while
/// it is not controlling (export may still be off).</item>
/// <item>An original stored by an earlier build (<see cref="LegacyOriginalKey"/>) counts as the marker; it and
/// <see cref="LegacyWrittenKey"/> are removed when the marker is cleared.</item>
/// <item>A 0 somebody else set is not marked: <see cref="ExportTarget.On"/> raises it to the maximum when one is
/// given, else reports <see cref="ExportControlState.InverterAtZero"/>.</item>
/// <item>Switching off again is spaced; switching on never is.</item>
/// <item>Dry-run, decided per call, logs the write and keeps the would-be limit and marker in memory (decisions use
/// the would-be limit; the real register is still read every call and reported as
/// <see cref="ExportControlState.RegisterWatts"/>), reading a
/// marker a live run stored but never setting or clearing it. A call whose dry run differs from the last call's
/// drops that simulated state and starts fresh from the inverter and the store.</item>
/// </list>
/// </summary>
public sealed class SolaxExportControl
{
    /// <summary>The state key that marks the export limit 0 as written by Gleanvolt.</summary>
    public const string MarkerKey = "solax:exportOff";

    /// <summary>Where an earlier build stored the original limit; present, it counts as the marker.</summary>
    public const string LegacyOriginalKey = "solax:exportLimitOriginal";

    /// <summary>Where an earlier build stored the last non-zero limit it wrote; removed with the marker.</summary>
    public const string LegacyWrittenKey = "solax:exportLimitWritten";

    private readonly IModbusClient _client;
    private readonly IDriverStateStore _state;
    private readonly ILogger _logger;
    private readonly TimeSpan _offSpacing;

    // Real writes only: a simulated write keeps its own time in the dry-run state below.
    private DateTimeOffset? _lastWriteAt;

    // The last call's dry run: a call that differs drops the simulated state below.
    private bool _dryRun;

    // Dry-run stores and writes nothing, so what it would have is kept here. After the first simulated write the
    // decisions use this limit, not the real register (which is still read and reported), so they stop following
    // the inverter until dry-run is turned off. The marker: null follows the store, true/false is the simulated one.
    private ushort? _dryLimit;
    private bool? _dryMarker;
    private DateTimeOffset? _dryLastWriteAt;

    // A hand-back with no maximum to write is warned about once, not every poll.
    private bool _warnedNoMaximum;

    public SolaxExportControl(IModbusClient client, IDriverStateStore state, ILogger logger, TimeSpan offSpacing)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(logger);
        _client = client;
        _state = state;
        _logger = logger;
        _offSpacing = offSpacing;
    }

    // The persisted marker only: a dry run's simulated switch-off or hand-back never changes it.
    public bool HoldsExportOff => StoredMarker();

    public async Task<ExportControlState> ApplyAsync(
        ExportTarget target, bool dryRun, int? maximumWatts, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        // Raw is tens of watts; the settings keep the maximum in range, this only keeps it a register value.
        ushort? maximum = maximumWatts is { } watts
            ? (ushort)Math.Clamp((int)Math.Round(watts / 10m, MidpointRounding.AwayFromZero), 1, ushort.MaxValue)
            : null;

        if (dryRun != _dryRun)
        {
            // Dry run switched since the last call: what it simulated no longer applies either way.
            _dryRun = dryRun;
            _dryLimit = null;
            _dryMarker = null;
            _dryLastWriteAt = null;
        }

        // The real register is always read, also in dry run, so the owner sees what the inverter holds; the
        // decisions below work on the simulated limit once dry run has "written" one.
        ushort register;
        try
        {
            var registers = await _client.ReadHoldingRegistersAsync(InverterRegisterMap.ExportLimitRead, 1, cancellationToken).ConfigureAwait(false);
            register = registers[0];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ExportControlState(null, false, false, $"The export limit could not be read: {ex.Message}");
        }

        var reading = _dryLimit ?? register;

        // The outcome, with the limit after this call and as read (both simulated in dry run), and the real
        // register after it (in dry run nothing was written, so as read), in watts.
        ExportControlState State(bool? exportOn, bool wrote, bool atZero, string? error, ushort limit) =>
            new(exportOn, wrote, atZero, error, limit * 10, reading * 10, (_dryRun ? register : limit) * 10);

        ushort? write = null;
        var atZero = false;
        var markedNow = false;

        switch (target)
        {
            case ExportTarget.Off when reading > 0:
                if ((_dryRun ? _dryLastWriteAt : _lastWriteAt) is { } last && now - last < _offSpacing)
                {
                    _logger.LogDebug("SolaX export control: not switching export off within {Spacing} of the last write.", _offSpacing);
                    break;
                }

                if (!Marked())
                {
                    try
                    {
                        // Marked first: if it cannot be kept, 0 is not written.
                        SetMarker(true);
                        markedNow = true;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        return State(true, false, false, $"The export switch-off could not be recorded, so export was left on: {ex.Message}", reading);
                    }
                }

                write = 0;
                break;

            case ExportTarget.On when reading == 0:
                if (maximum is null)
                {
                    atZero = true;
                    _logger.LogWarning(
                        "Export was asked for, but the SolaX export limit reads 0 and no maximum export power is known. Leaving it alone.");
                    break;
                }

                write = maximum;
                break;

            case ExportTarget.Release when reading == 0 && Marked():
                if (maximum is null)
                {
                    // Every poll would say it again while nothing changes: warned once, then at debug.
                    _logger.Log(
                        _warnedNoMaximum ? LogLevel.Debug : LogLevel.Warning,
                        "Gleanvolt set the SolaX export limit to 0, but no maximum export power is known to write back. Leaving it at 0.");
                    _warnedNoMaximum = true;
                    break;
                }

                write = maximum;
                break;

            case ExportTarget.Maximum when maximum is { } desired && reading != desired:
                write = desired;
                break;
        }

        if (write is not { } value)
        {
            // Export is on although the marker says Gleanvolt switched it off: somebody raised the limit, so the
            // zero is no longer Gleanvolt's to give back. Off keeps it (it is about to write 0 again), Unchanged only reads.
            var stale = reading > 0 && target is (ExportTarget.On or ExportTarget.Release or ExportTarget.Maximum) && Marked()
                ? TryClearMarker("The export limit was raised by someone else")
                : null;
            return State(reading > 0, false, atZero, stale, reading);
        }

        try
        {
            await WriteLimitAsync(reading, value, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (markedNow)
            {
                // Marked only for this write, which did not happen: nothing was changed.
                TryClearMarker("The export limit could not be written");
            }

            return State(reading > 0, false, false, $"The export limit could not be written: {ex.Message}", reading);
        }

        if (_dryRun)
        {
            _dryLastWriteAt = now;
        }
        else
        {
            _lastWriteAt = now;
        }

        var error = value > 0 && Marked() ? TryClearMarker("The export limit was written") : null;
        return State(value > 0, true, false, error, value);
    }

    private async Task WriteLimitAsync(ushort reading, ushort value, CancellationToken cancellationToken)
    {
        if (_dryRun)
        {
            _logger.LogInformation("[DRY RUN] would write the SolaX export limit: {From} -> {To} (x10 W).", reading, value);
            _dryLimit = value;
            return;
        }

        _logger.LogInformation("Writing the SolaX export limit: {From} -> {To} (x10 W).", reading, value);
        await _client.WriteSingleRegisterAsync(InverterRegisterMap.ExportLimitWrite, value, cancellationToken).ConfigureAwait(false);
    }

    private bool Marked() => _dryRun ? _dryMarker ?? StoredMarker() : StoredMarker();

    private bool StoredMarker() =>
        _state.Get(MarkerKey) is not null
        || (ushort.TryParse(_state.Get(LegacyOriginalKey), NumberStyles.None, CultureInfo.InvariantCulture, out var original) && original != 0);

    private void SetMarker(bool on)
    {
        if (_dryRun)
        {
            _dryMarker = on;
            return;
        }

        if (on)
        {
            _state.Set(MarkerKey, "1");
            return;
        }

        _state.Set(MarkerKey, null);
        if (_state.Get(LegacyOriginalKey) is not null)
        {
            _state.Set(LegacyOriginalKey, null);
        }

        if (_state.Get(LegacyWrittenKey) is not null)
        {
            _state.Set(LegacyWrittenKey, null);
        }
    }

    // Clears the marker; a store that fails is reported, never thrown, so ApplyAsync does not throw.
    private string? TryClearMarker(string what)
    {
        try
        {
            SetMarker(false);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "{What}, but the record that Gleanvolt switched export off could not be cleared.", what);
            return $"{what}, but the record that Gleanvolt switched export off could not be cleared: {ex.Message}";
        }
    }
}
