using Gleanvolt.Devices.Hosting;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Gleanvolt.Modbus;

namespace Gleanvolt.Plugin.SolaxInverter.Tests;

/// <summary>
/// SolaX export control: the limit is a lasting setting, read at 0x00B6 and written at 0x0042 (raw, in tens
/// of watts). Gleanvolt keeps no original: it marks that it set the limit to 0, and switching on, a Save or a
/// hand-back writes the maximum it is given.
/// </summary>
public class SolaxExportControlTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Spacing = TimeSpan.FromMinutes(1);

    private static ReplayModbusClient Inverter(ushort limit) => new(new RegisterDump
    {
        Holding = new Dictionary<ushort, ushort> { [InverterRegisterMap.ExportLimitRead] = limit },
    });

    private static SolaxExportControl Control(IModbusClient client, IDriverStateStore state) =>
        new(client, state, NullLogger.Instance, Spacing);

    private static RegisterWrite Limit(ushort value) => new(InverterRegisterMap.ExportLimitWrite, [value]);

    private static void AssertWrites(ReplayModbusClient client, params RegisterWrite[] expected) =>
        Assert.Equal(
            expected.Select(write => (write.Start, string.Join(",", write.Values), write.UnitId)),
            client.Writes.Select(write => (write.Start, string.Join(",", write.Values), write.UnitId)));

    private static InMemoryDriverStateStore Marked()
    {
        var state = new InMemoryDriverStateStore();
        state.Set(SolaxExportControl.MarkerKey, "1");
        return state;
    }

    [Fact]
    public async Task Off_marks_and_writes_zero()
    {
        var state = new InMemoryDriverStateStore();
        var client = new LiveClient(750);
        var markedAtWrite = new List<string?>();
        client.BeforeWrite = () => markedAtWrite.Add(state.Get(SolaxExportControl.MarkerKey));
        var control = Control(client, state);

        var result = await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0);

        Assert.True(result is { ExportOn: false, Wrote: true, InverterAtZero: false, Error: null, LimitWatts: 0, ReadWatts: 7_500 });
        Assert.NotNull(markedAtWrite.Single());
        Assert.True(control.HoldsExportOff);
        AssertWrites(client.Inner, Limit(0));
    }

    [Fact]
    public async Task Off_over_a_zero_somebody_else_set_does_not_mark()
    {
        var client = Inverter(0);
        var state = new InMemoryDriverStateStore();
        var control = Control(client, state);

        var result = await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0);

        Assert.True(result is { ExportOn: false, Wrote: false });
        Assert.False(control.HoldsExportOff);
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task On_writes_the_maximum()
    {
        var client = Inverter(0);
        var state = Marked();
        var control = Control(client, state);

        var result = await control.ApplyAsync(ExportTarget.On, false, 7_500, T0);

        Assert.True(result is { ExportOn: true, Wrote: true, Error: null, LimitWatts: 7_500 });
        AssertWrites(client, Limit(750));
        Assert.False(control.HoldsExportOff);
        Assert.Null(state.Get(SolaxExportControl.MarkerKey));
    }

    [Fact]
    public async Task On_writes_the_maximum_over_a_zero_somebody_else_set()
    {
        var client = Inverter(0);

        var result = await Control(client, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.On, false, 6_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: true, InverterAtZero: false });
        AssertWrites(client, Limit(600));
    }

    [Fact]
    public async Task On_with_no_maximum_and_the_inverter_at_zero_is_refused()
    {
        var client = Inverter(0);

        var result = await Control(client, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.On, false, null, T0);

        Assert.True(result is { InverterAtZero: true, Wrote: false, ExportOn: false });
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task On_with_no_maximum_leaves_a_non_zero_limit()
    {
        var client = Inverter(750);

        var result = await Control(client, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.On, false, null, T0);

        Assert.True(result is { InverterAtZero: false, Wrote: false, ExportOn: true, LimitWatts: 7_500 });
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task On_leaves_a_different_non_zero_limit_alone()
    {
        // Export is on at a limit somebody set in the SolaX app: it is theirs, not to be fought.
        var client = Inverter(650);

        var result = await Control(client, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.On, false, 7_500, T0);

        Assert.True(result is { ExportOn: true, Wrote: false, LimitWatts: 6_500 });
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task Maximum_writes_over_a_different_limit()
    {
        var client = Inverter(750);

        var result = await Control(client, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.Maximum, false, 6_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: true, LimitWatts: 6_000 });
        AssertWrites(client, Limit(600));
    }

    [Fact]
    public async Task Maximum_writes_over_zero_and_clears_the_marker()
    {
        var client = Inverter(0);
        var state = Marked();

        var result = await Control(client, state).ApplyAsync(ExportTarget.Maximum, false, 6_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: true });
        AssertWrites(client, Limit(600));
        Assert.Null(state.Get(SolaxExportControl.MarkerKey));
    }

    [Fact]
    public async Task Maximum_at_the_limit_writes_nothing()
    {
        var client = Inverter(600);

        var result = await Control(client, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.Maximum, false, 6_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: false, Error: null, LimitWatts: 6_000 });
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task The_maximum_is_rounded_to_tens_of_watts()
    {
        var client = Inverter(750);

        await Control(client, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.Maximum, false, 6_005, T0);

        AssertWrites(client, Limit(601));
    }

    [Fact]
    public async Task A_steady_state_writes_nothing()
    {
        var client = new LiveClient(750);
        var control = Control(client, new InMemoryDriverStateStore());

        await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0);
        var again = await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0.AddMinutes(5));

        Assert.Equal(0, client.Limit);
        Assert.Single(client.Inner.Writes);
        Assert.True(again is { Wrote: false, ExportOn: false });
    }

    [Fact]
    public async Task Release_writes_the_maximum_and_clears_the_marker()
    {
        var client = Inverter(0);
        var state = Marked();
        var control = Control(client, state);

        var result = await control.ApplyAsync(ExportTarget.Release, false, 7_500, T0);

        Assert.True(result is { ExportOn: true, Wrote: true, Error: null, LimitWatts: 7_500 });
        AssertWrites(client, Limit(750));
        Assert.False(control.HoldsExportOff);
    }

    [Fact]
    public async Task Release_without_the_marker_only_reads()
    {
        var client = Inverter(0);

        var result = await Control(client, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.Release, false, 7_500, T0);

        Assert.True(result is { ExportOn: false, Wrote: false, LimitWatts: 0 });
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task Release_after_somebody_raised_the_limit_clears_the_marker_without_writing()
    {
        var client = Inverter(650);
        var state = Marked();
        var control = Control(client, state);

        var result = await control.ApplyAsync(ExportTarget.Release, false, 7_500, T0);

        Assert.True(result is { ExportOn: true, Wrote: false, Error: null });
        Assert.Empty(client.Writes);
        Assert.False(control.HoldsExportOff);
    }

    [Fact]
    public async Task Release_with_no_maximum_keeps_the_marker()
    {
        var client = Inverter(0);
        var control = Control(client, Marked());

        var result = await control.ApplyAsync(ExportTarget.Release, false, null, T0);

        Assert.False(result.Wrote);
        Assert.Empty(client.Writes);
        Assert.True(control.HoldsExportOff);
    }

    [Fact]
    public async Task Legacy_original_counts_as_held_off()
    {
        // An earlier build stored the original before writing 0: that is Gleanvolt's zero, and handing back
        // writes the maximum and removes the old keys.
        var client = Inverter(0);
        var state = new InMemoryDriverStateStore();
        state.Set(SolaxExportControl.LegacyOriginalKey, "750");
        state.Set(SolaxExportControl.LegacyWrittenKey, "600");
        var control = Control(client, state);

        Assert.True(control.HoldsExportOff);

        var result = await control.ApplyAsync(ExportTarget.Release, false, 7_500, T0);

        Assert.True(result is { Wrote: true, ExportOn: true });
        AssertWrites(client, Limit(750));
        Assert.False(control.HoldsExportOff);
        Assert.Null(state.Get(SolaxExportControl.LegacyOriginalKey));
        Assert.Null(state.Get(SolaxExportControl.LegacyWrittenKey));
    }

    [Fact]
    public async Task Turning_off_again_is_spaced_but_on_never_is()
    {
        var client = new LiveClient(750);
        var control = Control(client, new InMemoryDriverStateStore());

        await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0);
        AssertWrites(client.Inner, Limit(0));

        // Somebody raises the limit again within the spacing: switching off waits.
        client.Limit = 750;
        var tooSoon = await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0.AddSeconds(20));
        Assert.False(tooSoon.Wrote);
        AssertWrites(client.Inner, Limit(0));

        // On is never delayed.
        client.Limit = 0;
        var on = await control.ApplyAsync(ExportTarget.On, false, 7_500, T0.AddSeconds(1));
        Assert.True(on.Wrote);
        AssertWrites(client.Inner, Limit(0), Limit(750));
    }

    [Fact]
    public async Task Dry_run_writes_and_persists_nothing()
    {
        var client = Inverter(750);
        var state = new InMemoryDriverStateStore();
        var control = Control(client, state);

        var off = await control.ApplyAsync(ExportTarget.Off, true, 7_500, T0);
        Assert.True(off is { ExportOn: false, Wrote: true, LimitWatts: 0 });
        Assert.False(control.HoldsExportOff);

        var on = await control.ApplyAsync(ExportTarget.Maximum, true, 6_000, T0.AddMinutes(5));
        Assert.True(on is { ExportOn: true, Wrote: true, LimitWatts: 6_000 });

        Assert.Empty(client.Writes);
        Assert.Null(state.Get(SolaxExportControl.MarkerKey));
    }

    [Fact]
    public async Task Dry_run_after_a_simulated_zero_still_reports_the_real_register()
    {
        var client = Inverter(750);
        var control = Control(client, new InMemoryDriverStateStore());

        var off = await control.ApplyAsync(ExportTarget.Off, true, 7_500, T0);
        var next = await control.ApplyAsync(ExportTarget.Off, true, 7_500, T0.AddMinutes(5));

        // The decisions follow the simulated 0; the register is read every call and reported as it is.
        Assert.True(off is { LimitWatts: 0, ReadWatts: 7_500, RegisterWatts: 7_500 });
        Assert.True(next is { ExportOn: false, Wrote: false, LimitWatts: 0, ReadWatts: 0, RegisterWatts: 7_500 });
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task A_live_write_reports_the_register_as_written()
    {
        var client = new LiveClient(750);
        var control = Control(client, new InMemoryDriverStateStore());

        var off = await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0);

        Assert.True(off is { LimitWatts: 0, RegisterWatts: 0 });
    }

    [Fact]
    public async Task Dry_run_release_clears_the_marker_only_in_memory()
    {
        var client = Inverter(0);
        var state = Marked();
        var control = Control(client, state);

        var result = await control.ApplyAsync(ExportTarget.Release, true, 7_500, T0);
        var again = await control.ApplyAsync(ExportTarget.Release, true, 7_500, T0.AddMinutes(5));

        Assert.True(result is { ExportOn: true, Wrote: true, Error: null });
        Assert.False(again.Wrote);
        Assert.True(control.HoldsExportOff);
        Assert.Empty(client.Writes);
        Assert.Equal("1", state.Get(SolaxExportControl.MarkerKey));
    }

    [Fact]
    public async Task Dry_run_is_decided_per_call()
    {
        var client = new LiveClient(750);
        var state = new InMemoryDriverStateStore();
        var control = Control(client, state);

        // A dry run first: the switch off is only simulated.
        var simulated = await control.ApplyAsync(ExportTarget.Off, true, 7_500, T0);
        Assert.True(simulated is { ExportOn: false, Wrote: true });
        Assert.Empty(client.Inner.Writes);

        // Live straight after: the simulated state is dropped, the real register read, and neither the
        // simulated zero nor its spacing holds the real switch off back.
        var live = await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0.AddSeconds(10));
        Assert.True(live is { ExportOn: false, Wrote: true });
        AssertWrites(client.Inner, Limit(0));
        Assert.True(control.HoldsExportOff);

        // Dry run again starts fresh from what is real: the switch on is simulated, the marker untouched.
        var simulatedOn = await control.ApplyAsync(ExportTarget.On, true, 7_500, T0.AddMinutes(5));
        Assert.True(simulatedOn is { ExportOn: true, Wrote: true });
        AssertWrites(client.Inner, Limit(0));
        Assert.True(control.HoldsExportOff);

        // And live again reads the real zero, not the simulated 750.
        var real = await control.ApplyAsync(ExportTarget.Unchanged, false, 7_500, T0.AddMinutes(10));
        Assert.False(real.ExportOn);
    }

    [Fact]
    public async Task A_failed_zero_write_forgets_the_marker_set_for_it()
    {
        var state = new InMemoryDriverStateStore();
        var control = Control(new FailingWriteClient(Inverter(750)), state);

        var result = await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0);

        Assert.NotNull(result.Error);
        Assert.False(result.Wrote);
        Assert.False(control.HoldsExportOff);
    }

    [Fact]
    public async Task A_zero_write_refused_by_the_write_gate_leaves_no_marker()
    {
        var state = new InMemoryDriverStateStore();
        var control = Control(new FailingWriteClient(Inverter(750), new ModbusWriteRefusedException("writes are off")), state);

        var result = await control.ApplyAsync(ExportTarget.Off, false, 7_500, T0);

        Assert.Contains("writes are off", result.Error);
        Assert.False(control.HoldsExportOff);
    }

    [Fact]
    public async Task A_failed_release_write_keeps_the_marker()
    {
        var control = Control(new FailingWriteClient(Inverter(0)), Marked());

        var result = await control.ApplyAsync(ExportTarget.Release, false, 7_500, T0);

        Assert.NotNull(result.Error);
        Assert.False(result.Wrote);
        Assert.True(control.HoldsExportOff);
    }

    [Fact]
    public async Task A_store_that_fails_means_no_zero_write()
    {
        var client = Inverter(750);

        var result = await Control(client, new FailingStore()).ApplyAsync(ExportTarget.Off, false, 7_500, T0);

        Assert.NotNull(result.Error);
        Assert.False(result.Wrote);
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task A_marker_that_cannot_be_cleared_is_an_error_not_an_exception()
    {
        var client = Inverter(0);

        var result = await Control(client, new StoreFailingOnClear()).ApplyAsync(ExportTarget.Release, false, 7_500, T0);

        Assert.NotNull(result.Error);
        Assert.True(result is { ExportOn: true, Wrote: true });
        AssertWrites(client, Limit(750));
    }

    [Fact]
    public async Task An_unreadable_limit_is_an_error_not_an_exception()
    {
        var result = await Control(new ReplayModbusClient(new RegisterDump()), new InMemoryDriverStateStore())
            .ApplyAsync(ExportTarget.On, false, 7_500, T0);

        Assert.True(result is { ExportOn: null, Wrote: false, LimitWatts: null });
        Assert.NotNull(result.Error);
    }

    // A client whose 0x00B6 follows writes to 0x0042, as the inverter does; ReplayModbusClient does not.
    private sealed class LiveClient(ushort limit) : IModbusClient
    {
        public ReplayModbusClient Inner { get; } = Inverter(limit);

        public ushort Limit { get; set; } = limit;

        public Action? BeforeWrite { get; set; }

        public bool IsConnected => Inner.IsConnected;

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Inner.ConnectAsync(cancellationToken);

        public Task<ushort[]> ReadHoldingRegistersAsync(ushort startAddress, ushort numberOfPoints, CancellationToken cancellationToken = default) =>
            startAddress == InverterRegisterMap.ExportLimitRead && numberOfPoints == 1
                ? Task.FromResult(new[] { Limit })
                : Inner.ReadHoldingRegistersAsync(startAddress, numberOfPoints, cancellationToken);

        public Task<ushort[]> ReadInputRegistersAsync(ushort startAddress, ushort numberOfPoints, CancellationToken cancellationToken = default) =>
            Inner.ReadInputRegistersAsync(startAddress, numberOfPoints, cancellationToken);

        public async Task WriteSingleRegisterAsync(ushort address, ushort value, CancellationToken cancellationToken = default)
        {
            BeforeWrite?.Invoke();
            await Inner.WriteSingleRegisterAsync(address, value, cancellationToken);
            if (address == InverterRegisterMap.ExportLimitWrite)
            {
                Limit = value;
            }
        }

        public Task WriteMultipleRegistersAsync(ushort startAddress, ushort[] values, CancellationToken cancellationToken = default) =>
            Inner.WriteMultipleRegistersAsync(startAddress, values, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Holds the marker, but clearing it (Set to null) fails.
    private sealed class StoreFailingOnClear : IDriverStateStore
    {
        public string? Get(string key) => key == SolaxExportControl.MarkerKey ? "1" : null;

        public void Set(string key, string? value)
        {
            if (value is null)
            {
                throw new IOException("disk full");
            }
        }
    }

    private sealed class FailingStore : IDriverStateStore
    {
        public string? Get(string key) => null;

        public void Set(string key, string? value) => throw new IOException("disk full");
    }

    private sealed class FailingWriteClient(IModbusClient inner, Exception? failure = null) : IModbusClient
    {
        public bool IsConnected => inner.IsConnected;

        public Task ConnectAsync(CancellationToken cancellationToken = default) => inner.ConnectAsync(cancellationToken);

        public Task<ushort[]> ReadHoldingRegistersAsync(ushort startAddress, ushort numberOfPoints, CancellationToken cancellationToken = default) =>
            inner.ReadHoldingRegistersAsync(startAddress, numberOfPoints, cancellationToken);

        public Task<ushort[]> ReadInputRegistersAsync(ushort startAddress, ushort numberOfPoints, CancellationToken cancellationToken = default) =>
            inner.ReadInputRegistersAsync(startAddress, numberOfPoints, cancellationToken);

        public Task WriteSingleRegisterAsync(ushort address, ushort value, CancellationToken cancellationToken = default) =>
            Task.FromException(failure ?? new IOException("link down"));

        public Task WriteMultipleRegistersAsync(ushort startAddress, ushort[] values, CancellationToken cancellationToken = default) =>
            Task.FromException(failure ?? new IOException("link down"));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
