using System.Globalization;
using Microsoft.Extensions.Logging;
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.GoodweInverter;

/// <summary>
/// GoodWe ET grid export control: the export limit (<see cref="GoodweRegisterMap.ExportLimit"/>, watts) and the switch
/// that makes it apply (<see cref="GoodweRegisterMap.ExportLimitEnabled"/>), both lasting settings. SolaX's export
/// control, with one difference the switch brings: the limit with its switch off means no limit at all, so the driver
/// keeps <b>both as they were</b> and puts both back, instead of writing a maximum.
///
/// <list type="bullet">
/// <item><b>Off</b> keeps the switch and the limit as they were (<see cref="OriginalKey"/>, persisted in
/// <see cref="IDriverStateStore"/>) <i>before</i> it writes the limit 0 and switches it on, in that order, as evcc does,
/// so the inverter never applies a stale limit. A store that fails means no write; a write that fails takes the record
/// set for it away again. The record is also the marker that the zero is the driver's own
/// (<see cref="HoldsExportOff"/>), so a restarted plugin still hands it back.</item>
/// <item><b>On</b> and <b>Release</b> put the kept switch and limit back. A zero somebody else set is theirs: On raises it
/// to the maximum given, else reports <see cref="ExportControlState.InverterAtZero"/>; Release leaves it.</item>
/// <item><b>Maximum</b> (the owner saved one in Gleanvolt) sets a limit that is switched on to it. A limit switched off is
/// left off: no limit is already more than any maximum, and switching one on would cap export where the owner had none.</item>
/// <item>A limit somebody raised while the record says the zero is the driver's: the record is dropped, nothing written.</item>
/// <item>The limit is reported in watts only while its switch is on (<see cref="ExportControlState.ReadWatts"/>,
/// <see cref="ExportControlState.RegisterWatts"/>, <see cref="ExportControlState.LimitWatts"/>); with the switch off they
/// are null, so Gleanvolt doesn't take an unused value as the owner's maximum.</item>
/// <item>Switching off again is spaced; switching on never is.</item>
/// <item>Dry run, decided per call, writes and stores nothing: the would-be switch, limit and record are kept in memory,
/// and the real registers are still read every call and reported. A call whose dry run differs from the last one's
/// drops that simulated state.</item>
/// </list>
/// </summary>
public sealed class GoodweExportControl
{
    /// <summary>The state key the switch and limit are kept under ("enabled,watts") while the driver holds export off.</summary>
    public const string OriginalKey = "goodwe:exportOriginal";

    private readonly IModbusClient _client;
    private readonly IDriverStateStore _state;
    private readonly ILogger _logger;
    private readonly TimeSpan _offSpacing;

    // Real writes only: a simulated write keeps its own time in the dry-run state below.
    private DateTimeOffset? _lastWriteAt;

    // The last call's dry run: a call that differs drops the simulated state below.
    private bool _dryRun;

    // Dry run stores and writes nothing, so what it would have is kept here. After the first simulated write the
    // decisions use these, not the real registers (which are still read and reported). The record: _dryRecordSet false
    // follows the store; true means _dryRecord is the simulated one (null: none).
    private ExportSetting? _dryRegisters;
    private bool _dryRecordSet;
    private ExportSetting? _dryRecord;
    private DateTimeOffset? _dryLastWriteAt;

    // A zero somebody else set, with no maximum to raise it to, is warned about once, not every poll.
    private bool _warnedAtZero;

    public GoodweExportControl(IModbusClient client, IDriverStateStore state, ILogger logger, TimeSpan offSpacing)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(logger);
        _client = client;
        _state = state;
        _logger = logger;
        _offSpacing = offSpacing;
    }

    /// <summary>Whether the persisted record says the zero is the driver's: a dry run's never changes it.</summary>
    public bool HoldsExportOff => StoredRecord() is not null;

    public async Task<ExportControlState> ApplyAsync(
        ExportTarget target, bool dryRun, int? maximumWatts, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ushort? maximum = maximumWatts is { } watts ? (ushort)Math.Clamp(watts, 1, ushort.MaxValue) : null;

        if (dryRun != _dryRun)
        {
            _dryRun = dryRun;
            _dryRegisters = null;
            _dryRecordSet = false;
            _dryRecord = null;
            _dryLastWriteAt = null;
        }

        ExportSetting register;
        try
        {
            var registers = await _client.ReadHoldingRegistersAsync(GoodweRegisterMap.ExportLimitEnabled, 2, cancellationToken).ConfigureAwait(false);
            register = new ExportSetting(registers[0] != 0, registers[1]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ExportControlState(null, false, false, $"The export limit could not be read: {ex.Message}");
        }

        var reading = _dryRegisters ?? register;

        ExportControlState State(bool wrote, bool atZero, string? error, ExportSetting after) =>
            new(!after.AtZero, wrote, atZero, error, after.Watts, reading.Watts, (_dryRun ? register : after).Watts);

        ExportSetting? write = null;
        var atZero = false;
        var recordedNow = false;

        switch (target)
        {
            case ExportTarget.Off when !reading.AtZero:
                if ((_dryRun ? _dryLastWriteAt : _lastWriteAt) is { } last && now - last < _offSpacing)
                {
                    _logger.LogDebug("GoodWe export control: not switching export off within {Spacing} of the last write.", _offSpacing);
                    break;
                }

                if (Record() is null)
                {
                    try
                    {
                        // Kept first: if it cannot be kept, 0 is not written.
                        SetRecord(reading);
                        recordedNow = true;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        return State(false, false, $"The export switch-off could not be recorded, so export was left on: {ex.Message}", reading);
                    }
                }

                write = new ExportSetting(true, 0);
                break;

            case ExportTarget.On or ExportTarget.Release or ExportTarget.Maximum when reading.AtZero && Record() is { } original:
                write = original;
                break;

            case ExportTarget.On when reading.AtZero:
                if (maximum is null)
                {
                    atZero = true;
                    _logger.Log(
                        _warnedAtZero ? LogLevel.Debug : LogLevel.Warning,
                        "Export was asked for, but the GoodWe export limit is on at 0 W, set by someone else, and no maximum export power is known. Leaving it alone.");
                    _warnedAtZero = true;
                    break;
                }

                write = reading with { Limit = maximum.Value };
                break;

            case ExportTarget.Maximum when maximum is { } desired && reading.Enabled && !reading.AtZero && reading.Limit != desired:
                write = reading with { Limit = desired };
                break;
        }

        if (write is not { } value)
        {
            // Export is on although the record says the zero is the driver's: somebody raised the limit or switched it
            // off, so it is no longer the driver's to give back. Off keeps it (it is about to write 0 again).
            var stale = !reading.AtZero && target is (ExportTarget.On or ExportTarget.Release or ExportTarget.Maximum) && Record() is not null
                ? TryClearRecord("The export limit was changed by someone else")
                : null;
            return State(false, atZero, stale, reading);
        }

        try
        {
            await WriteAsync(reading, value, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (recordedNow)
            {
                // Kept only for this write, which did not happen: nothing was changed.
                TryClearRecord("The export limit could not be written");
            }

            return State(false, false, $"The export limit could not be written: {ex.Message}", reading);
        }

        if (_dryRun)
        {
            _dryLastWriteAt = now;
        }
        else
        {
            _lastWriteAt = now;
        }

        var error = !value.AtZero && Record() is not null ? TryClearRecord("The export limit was written") : null;
        return State(true, false, error, value);
    }

    // The limit first, then the switch, each only when it differs: evcc's order, so a limit never applies stale.
    private async Task WriteAsync(ExportSetting from, ExportSetting to, CancellationToken cancellationToken)
    {
        if (_dryRun)
        {
            _logger.LogInformation("[DRY RUN] would write the GoodWe export limit: {From} -> {To}.", from, to);
            _dryRegisters = to;
            return;
        }

        _logger.LogInformation("Writing the GoodWe export limit: {From} -> {To}.", from, to);
        if (to.Limit != from.Limit)
        {
            await _client.WriteSingleRegisterAsync(GoodweRegisterMap.ExportLimit, to.Limit, cancellationToken).ConfigureAwait(false);
        }

        if (to.Enabled != from.Enabled)
        {
            await _client.WriteSingleRegisterAsync(GoodweRegisterMap.ExportLimitEnabled, to.Enabled ? (ushort)1 : (ushort)0, cancellationToken).ConfigureAwait(false);
        }
    }

    private ExportSetting? Record() => _dryRun && _dryRecordSet ? _dryRecord : StoredRecord();

    private ExportSetting? StoredRecord() => ExportSetting.Parse(_state.Get(OriginalKey));

    private void SetRecord(ExportSetting? record)
    {
        if (_dryRun)
        {
            _dryRecordSet = true;
            _dryRecord = record;
            return;
        }

        _state.Set(OriginalKey, record?.ToString());
    }

    // Clears the record; a store that fails is reported, never thrown, so ApplyAsync does not throw.
    private string? TryClearRecord(string what)
    {
        try
        {
            SetRecord(null);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "{What}, but the record that Gleanvolt switched export off could not be cleared.", what);
            return $"{what}, but the record that Gleanvolt switched export off could not be cleared: {ex.Message}";
        }
    }

    /// <summary>The export limit's switch and value, as the inverter holds them.</summary>
    private readonly record struct ExportSetting(bool Enabled, ushort Limit)
    {
        /// <summary>Export blocked: the limit applies, and it is 0.</summary>
        public bool AtZero => Enabled && Limit == 0;

        /// <summary>The limit in watts while it applies; null with the switch off (no limit).</summary>
        public int? Watts => Enabled ? Limit : null;

        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{(Enabled ? 1 : 0)},{Limit}");

        // A record that isn't two numbers is no record: better to hand nothing back than something invented.
        public static ExportSetting? Parse(string? value) =>
            value?.Split(',') is [var enabled, var limit]
            && ushort.TryParse(enabled, NumberStyles.None, CultureInfo.InvariantCulture, out var on) && on <= 1
            && ushort.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var watts)
            && !(on == 1 && watts == 0)
                ? new ExportSetting(on == 1, watts)
                : null;
    }
}
