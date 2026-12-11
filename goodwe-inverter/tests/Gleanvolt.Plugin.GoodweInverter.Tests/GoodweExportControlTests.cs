using Microsoft.Extensions.Logging.Abstractions;

namespace Gleanvolt.Plugin.GoodweInverter.Tests;

/// <summary>
/// The ET's export control: a limit (47510, watts) and the switch that makes it apply (47509), both lasting settings.
/// Off keeps both and writes 0 with the switch on; On and Release put both back; with the switch off the inverter has no
/// limit, and none is reported.
/// </summary>
public class GoodweExportControlTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Spacing = TimeSpan.FromMinutes(1);

    private static GoodweExportControl Control(LiveInverter inverter, IDriverStateStore state) =>
        new(inverter, state, NullLogger.Instance, Spacing);

    private static InMemoryDriverStateStore Kept(string original)
    {
        var state = new InMemoryDriverStateStore();
        state.Set(GoodweExportControl.OriginalKey, original);
        return state;
    }

    [Fact]
    public async Task Off_with_the_switch_off_keeps_both_then_writes_the_limit_before_the_switch()
    {
        var inverter = LiveInverter.WithExport(enabled: false, 10_000);
        var state = new InMemoryDriverStateStore();
        var keptAtWrite = new List<string?>();
        inverter.BeforeWrite = _ => keptAtWrite.Add(state.Get(GoodweExportControl.OriginalKey));
        var control = Control(inverter, state);

        var result = await control.ApplyAsync(ExportTarget.Off, false, 8_000, T0);

        Assert.True(result is { ExportOn: false, Wrote: true, InverterAtZero: false, Error: null, LimitWatts: 0, ReadWatts: null, RegisterWatts: 0 });
        Assert.Equal(["47510=0", "47509=1"], inverter.Writes);
        Assert.All(keptAtWrite, kept => Assert.Equal("0,10000", kept));
        Assert.True(control.HoldsExportOff);
    }

    [Fact]
    public async Task Off_with_the_switch_on_writes_only_the_limit()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 8_000);
        var state = new InMemoryDriverStateStore();

        var result = await Control(inverter, state).ApplyAsync(ExportTarget.Off, false, 8_000, T0);

        Assert.True(result is { ExportOn: false, Wrote: true, ReadWatts: 8_000, LimitWatts: 0 });
        Assert.Equal(["47510=0"], inverter.Writes);
        Assert.Equal("1,8000", state.Get(GoodweExportControl.OriginalKey));
    }

    [Theory]
    [InlineData(ExportTarget.Release)]
    [InlineData(ExportTarget.On)]
    [InlineData(ExportTarget.Maximum)]
    public async Task Handing_back_puts_the_switch_and_the_limit_back_as_they_were(ExportTarget target)
    {
        var inverter = LiveInverter.WithExport(enabled: false, 10_000);
        var state = new InMemoryDriverStateStore();
        var control = Control(inverter, state);
        await control.ApplyAsync(ExportTarget.Off, false, 8_000, T0);

        var result = await control.ApplyAsync(target, false, 8_000, T0.AddSeconds(5));

        Assert.True(result is { ExportOn: true, Wrote: true, Error: null, LimitWatts: null });
        Assert.Equal(["47510=0", "47509=1", "47510=10000", "47509=0"], inverter.Writes);
        Assert.Null(state.Get(GoodweExportControl.OriginalKey));
        Assert.False(control.HoldsExportOff);
    }

    [Fact]
    public async Task Release_puts_back_the_owners_own_limit_never_a_bigger_one()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 0);
        var control = Control(inverter, Kept("1,4000"));

        var result = await control.ApplyAsync(ExportTarget.Release, false, 10_000, T0);

        Assert.True(result is { ExportOn: true, LimitWatts: 4_000 });
        Assert.Equal(["47510=4000"], inverter.Writes);
    }

    [Fact]
    public async Task A_restarted_plugin_still_holds_export_off_and_hands_it_back()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 0);
        var control = Control(inverter, Kept("0,10000"));

        Assert.True(control.HoldsExportOff);
        await control.ApplyAsync(ExportTarget.Release, false, null, T0);

        Assert.Equal(["47510=10000", "47509=0"], inverter.Writes);
        Assert.False(control.HoldsExportOff);
    }

    [Fact]
    public async Task Off_over_a_zero_somebody_else_set_keeps_nothing_and_writes_nothing()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 0);
        var control = Control(inverter, new InMemoryDriverStateStore());

        var result = await control.ApplyAsync(ExportTarget.Off, false, 8_000, T0);

        Assert.True(result is { ExportOn: false, Wrote: false, ReadWatts: 0 });
        Assert.False(control.HoldsExportOff);
        Assert.Empty(inverter.Writes);
    }

    [Fact]
    public async Task On_raises_a_zero_somebody_else_set_to_the_maximum()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 0);

        var result = await Control(inverter, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.On, false, 8_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: true, LimitWatts: 8_000 });
        Assert.Equal(["47510=8000"], inverter.Writes);
    }

    [Fact]
    public async Task On_with_no_maximum_over_somebody_elses_zero_is_refused()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 0);

        var result = await Control(inverter, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.On, false, null, T0);

        Assert.True(result is { ExportOn: false, Wrote: false, InverterAtZero: true });
        Assert.Empty(inverter.Writes);
    }

    [Fact]
    public async Task Release_leaves_a_zero_somebody_else_set()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 0);

        var result = await Control(inverter, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.Release, false, 8_000, T0);

        Assert.True(result is { ExportOn: false, Wrote: false });
        Assert.Empty(inverter.Writes);
    }

    [Fact]
    public async Task Maximum_sets_a_limit_that_is_switched_on()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 10_000);

        var result = await Control(inverter, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.Maximum, false, 6_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: true, LimitWatts: 6_000, ReadWatts: 10_000 });
        Assert.Equal(["47510=6000"], inverter.Writes);
    }

    [Fact]
    public async Task Maximum_leaves_a_limit_that_is_switched_off()
    {
        var inverter = LiveInverter.WithExport(enabled: false, 10_000);

        var result = await Control(inverter, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.Maximum, false, 6_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: false, LimitWatts: null, ReadWatts: null, RegisterWatts: null });
        Assert.Empty(inverter.Writes);
    }

    [Fact]
    public async Task With_the_switch_off_no_limit_is_reported()
    {
        var inverter = LiveInverter.WithExport(enabled: false, 10_000);

        var result = await Control(inverter, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.Unchanged, false, null, T0);

        Assert.True(result is { ExportOn: true, Wrote: false, LimitWatts: null, ReadWatts: null, RegisterWatts: null, Error: null });
    }

    [Fact]
    public async Task A_limit_somebody_raised_drops_the_record_without_writing()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 5_000);
        var state = Kept("0,10000");

        var result = await Control(inverter, state).ApplyAsync(ExportTarget.Release, false, 8_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: false, Error: null });
        Assert.Empty(inverter.Writes);
        Assert.Null(state.Get(GoodweExportControl.OriginalKey));
    }

    [Fact]
    public async Task A_steady_state_writes_nothing()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 8_000);
        var control = Control(inverter, new InMemoryDriverStateStore());

        await control.ApplyAsync(ExportTarget.Off, false, 8_000, T0);
        await control.ApplyAsync(ExportTarget.Off, false, 8_000, T0.AddMinutes(5));
        await control.ApplyAsync(ExportTarget.Unchanged, false, 8_000, T0.AddMinutes(6));

        Assert.Equal(["47510=0"], inverter.Writes);
    }

    [Fact]
    public async Task Turning_off_again_is_spaced_but_on_never_is()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 8_000);
        var control = Control(inverter, new InMemoryDriverStateStore());

        await control.ApplyAsync(ExportTarget.Off, false, 8_000, T0);
        await control.ApplyAsync(ExportTarget.On, false, 8_000, T0.AddSeconds(5));
        var early = await control.ApplyAsync(ExportTarget.Off, false, 8_000, T0.AddSeconds(10));
        var later = await control.ApplyAsync(ExportTarget.Off, false, 8_000, T0.AddSeconds(70));

        Assert.True(early is { ExportOn: true, Wrote: false });
        Assert.True(later is { ExportOn: false, Wrote: true });
        Assert.Equal(["47510=0", "47510=8000", "47510=0"], inverter.Writes);
    }

    [Fact]
    public async Task Dry_run_writes_and_keeps_nothing_and_still_reports_the_real_registers()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 8_000);
        var state = new InMemoryDriverStateStore();
        var control = Control(inverter, state);

        var off = await control.ApplyAsync(ExportTarget.Off, true, 8_000, T0);
        var again = await control.ApplyAsync(ExportTarget.Off, true, 8_000, T0.AddMinutes(5));
        var back = await control.ApplyAsync(ExportTarget.Release, true, 8_000, T0.AddMinutes(6));

        Assert.True(off is { ExportOn: false, Wrote: true, LimitWatts: 0, ReadWatts: 8_000, RegisterWatts: 8_000 });
        Assert.True(again is { ExportOn: false, Wrote: false, ReadWatts: 0, RegisterWatts: 8_000 });
        Assert.True(back is { ExportOn: true, Wrote: true, LimitWatts: 8_000 });
        Assert.Empty(inverter.Writes);
        Assert.Null(state.Get(GoodweExportControl.OriginalKey));
        Assert.False(control.HoldsExportOff);
    }

    [Fact]
    public async Task Dry_run_is_decided_per_call()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 8_000);
        var control = Control(inverter, new InMemoryDriverStateStore());

        await control.ApplyAsync(ExportTarget.Off, true, 8_000, T0);
        var live = await control.ApplyAsync(ExportTarget.Off, false, 8_000, T0.AddSeconds(5));

        Assert.True(live is { Wrote: true, ReadWatts: 8_000 });
        Assert.Equal(["47510=0"], inverter.Writes);
    }

    [Fact]
    public async Task A_store_that_fails_means_no_zero_write()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 8_000);

        var result = await Control(inverter, new FailingStore()).ApplyAsync(ExportTarget.Off, false, 8_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: false });
        Assert.NotNull(result.Error);
        Assert.Empty(inverter.Writes);
    }

    [Fact]
    public async Task A_failed_zero_write_forgets_the_record_kept_for_it()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 8_000);
        inverter.BeforeWrite = _ => throw new IOException("link down");
        var state = new InMemoryDriverStateStore();

        var result = await Control(inverter, state).ApplyAsync(ExportTarget.Off, false, 8_000, T0);

        Assert.True(result is { ExportOn: true, Wrote: false });
        Assert.Contains("link down", result.Error, StringComparison.Ordinal);
        Assert.Null(state.Get(GoodweExportControl.OriginalKey));
    }

    [Fact]
    public async Task A_failed_hand_back_keeps_the_record()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 0);
        inverter.BeforeWrite = _ => throw new IOException("link down");
        var state = Kept("1,8000");

        var result = await Control(inverter, state).ApplyAsync(ExportTarget.Release, false, 8_000, T0);

        Assert.True(result is { ExportOn: false, Wrote: false });
        Assert.NotNull(result.Error);
        Assert.Equal("1,8000", state.Get(GoodweExportControl.OriginalKey));
    }

    [Fact]
    public async Task An_unreadable_limit_is_an_error_not_an_exception()
    {
        var inverter = LiveInverter.WithExport(enabled: true, 8_000);
        inverter.ReadFailure = new IOException("link down");

        var result = await Control(inverter, new InMemoryDriverStateStore()).ApplyAsync(ExportTarget.Off, false, 8_000, T0);

        Assert.True(result is { ExportOn: null, Wrote: false, LimitWatts: null });
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData("junk")]
    [InlineData("1,0")]
    [InlineData("2,5000")]
    public void A_record_that_is_not_a_setting_to_hand_back_is_no_record(string stored) =>
        Assert.False(Control(LiveInverter.WithExport(true, 0), Kept(stored)).HoldsExportOff);
}
