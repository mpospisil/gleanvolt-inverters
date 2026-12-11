using Microsoft.Extensions.Logging.Abstractions;

namespace Gleanvolt.Plugin.GoodweInverter.Tests;

/// <summary>
/// The ET's battery hold: the EMS mode and its power are lasting settings, so every path that puts the original back --
/// release, a normal stop, the first command after a crash -- is tested, and so is every way the hold refuses to write.
/// </summary>
public class GoodweBatteryHoldTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);

    // The power first, then the mode: a "Charge PV" mode never meets a stale power.
    private static readonly string[] HoldWrites = ["47512=0", "47511=2"];
    private static readonly string[] AutoWrites = ["47512=0", "47511=1"];

    private static GoodweBatteryHold Hold(LiveInverter inverter, IDriverStateStore state) => new(inverter, state, NullLogger.Instance);

    [Fact]
    public async Task Holding_stores_the_original_before_writing_and_releasing_writes_it_back()
    {
        var inverter = LiveInverter.WithEms(1, 0);
        var state = new InMemoryDriverStateStore();
        var storedAtWrite = new List<string?>();
        inverter.BeforeWrite = _ => storedAtWrite.Add(state.Get(GoodweBatteryHold.OriginalKey));
        var hold = Hold(inverter, state);

        var armed = await hold.ApplyAsync(hold: true, 0, T0);

        Assert.True(armed is { Held: true, Wrote: true, ActivePowerTargetWatts: 0 });
        Assert.Equal(HoldWrites, inverter.Writes);
        Assert.All(storedAtWrite, stored => Assert.Equal("1,0", stored));

        var released = await hold.ApplyAsync(hold: false, 0, T0.AddMinutes(5));

        Assert.True(released is { Held: false, Wrote: true });
        Assert.Equal([.. HoldWrites, .. AutoWrites], inverter.Writes);
        Assert.Null(state.Get(GoodweBatteryHold.OriginalKey));
        Assert.Equal((ushort)1, inverter.Holding[47511]);
    }

    [Fact]
    public async Task An_original_mode_with_a_power_of_its_own_goes_back_whole()
    {
        var inverter = LiveInverter.WithEms(4, 3_000);
        var hold = Hold(inverter, new InMemoryDriverStateStore());

        await hold.ApplyAsync(hold: true, 0, T0);
        await hold.ApplyAsync(hold: false, 0, T0.AddMinutes(5));

        Assert.Equal([.. HoldWrites, "47512=3000", "47511=4"], inverter.Writes);
    }

    [Fact]
    public async Task An_original_that_cannot_be_stored_means_no_write()
    {
        var inverter = LiveInverter.WithEms(1, 0);

        await Assert.ThrowsAsync<IOException>(() => Hold(inverter, new FailingStore()).ApplyAsync(hold: true, 0, T0));

        Assert.Empty(inverter.Writes);
    }

    [Fact]
    public async Task A_hold_somebody_else_set_is_left_alone_on_both_sides()
    {
        var inverter = LiveInverter.WithEms(2, 0);
        var state = new InMemoryDriverStateStore();
        var hold = Hold(inverter, state);

        var armed = await hold.ApplyAsync(hold: true, 0, T0);
        var released = await hold.ApplyAsync(hold: false, 0, T0.AddMinutes(5));

        Assert.True(armed is { Held: true, Wrote: false });
        Assert.False(released.Wrote);
        Assert.Empty(inverter.Writes);
        Assert.Null(state.Get(GoodweBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task A_normal_stop_releases_a_hold()
    {
        var inverter = LiveInverter.WithEms(1, 0);
        var state = new InMemoryDriverStateStore();
        var hold = Hold(inverter, state);
        await hold.ApplyAsync(hold: true, 0, T0);

        Assert.True(await hold.ReleaseOnShutdownAsync());
        Assert.False(await hold.ReleaseOnShutdownAsync());

        Assert.Equal([.. HoldWrites, .. AutoWrites], inverter.Writes);
        Assert.Null(state.Get(GoodweBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task A_crash_is_put_right_by_the_first_command_that_wants_no_hold()
    {
        var inverter = LiveInverter.WithEms(2, 0);
        var state = new InMemoryDriverStateStore();
        state.Set(GoodweBatteryHold.OriginalKey, "1,0");

        var released = await Hold(inverter, state).ApplyAsync(hold: false, 0, T0);

        Assert.False(released.Held);
        Assert.Equal(AutoWrites, inverter.Writes);
        Assert.Null(state.Get(GoodweBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task A_crash_carries_on_when_a_hold_is_still_due()
    {
        var inverter = LiveInverter.WithEms(2, 0);
        var state = new InMemoryDriverStateStore();
        state.Set(GoodweBatteryHold.OriginalKey, "1,0");

        var held = await Hold(inverter, state).ApplyAsync(hold: true, 0, T0);

        Assert.True(held.Held);
        Assert.Empty(inverter.Writes);
        Assert.Equal("1,0", state.Get(GoodweBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task A_stored_original_the_owner_already_put_back_is_forgotten()
    {
        var inverter = LiveInverter.WithEms(1, 0);
        var state = new InMemoryDriverStateStore();
        state.Set(GoodweBatteryHold.OriginalKey, "1,0");

        await Hold(inverter, state).ApplyAsync(hold: false, 0, T0);

        Assert.Empty(inverter.Writes);
        Assert.Null(state.Get(GoodweBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task The_hold_itself_is_never_taken_as_the_original()
    {
        var inverter = LiveInverter.WithEms(2, 0);
        var state = new InMemoryDriverStateStore();
        state.Set(GoodweBatteryHold.OriginalKey, "2,0");

        Assert.True(await Hold(inverter, state).ApplyAsync(hold: false, 0, T0) is { Wrote: false });
        Assert.Empty(inverter.Writes);
    }

    [Fact]
    public async Task Dry_run_writes_and_stores_nothing()
    {
        var inverter = LiveInverter.WithEms(1, 0);
        var state = new InMemoryDriverStateStore();
        var hold = Hold(inverter, state);

        var armed = await hold.ApplyAsync(hold: true, 0, T0, dryRun: true);
        var released = await hold.ApplyAsync(hold: false, 0, T0.AddMinutes(5), dryRun: true);
        await hold.ReleaseOnShutdownAsync();

        Assert.True(armed is { Held: true, Wrote: true });
        Assert.True(released is { Held: false, Wrote: true });
        Assert.Empty(inverter.Writes);
        Assert.Null(state.Get(GoodweBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task Switching_dry_run_on_releases_a_live_hold_first()
    {
        var inverter = LiveInverter.WithEms(1, 0);
        var state = new InMemoryDriverStateStore();
        var hold = Hold(inverter, state);
        await hold.ApplyAsync(hold: true, 0, T0);

        await hold.ApplyAsync(hold: true, 0, T0.AddSeconds(5), dryRun: true);

        Assert.Equal([.. HoldWrites, .. AutoWrites], inverter.Writes);
        Assert.Null(state.Get(GoodweBatteryHold.OriginalKey));
    }

    [Fact]
    public async Task Arming_again_waits_a_minute_after_a_write_but_releasing_never_waits()
    {
        var inverter = LiveInverter.WithEms(1, 0);
        var hold = Hold(inverter, new InMemoryDriverStateStore());

        await hold.ApplyAsync(hold: true, 0, T0);
        await hold.ApplyAsync(hold: false, 0, T0.AddSeconds(5));
        var early = await hold.ApplyAsync(hold: true, 0, T0.AddSeconds(10));
        var later = await hold.ApplyAsync(hold: true, 0, T0.AddSeconds(70));

        Assert.True(early is { Held: false, Wrote: false });
        Assert.True(later is { Held: true, Wrote: true });
        Assert.Equal([.. HoldWrites, .. AutoWrites, .. HoldWrites], inverter.Writes);
    }

    [Fact]
    public async Task A_steady_state_writes_nothing()
    {
        var inverter = LiveInverter.WithEms(1, 0);
        var hold = Hold(inverter, new InMemoryDriverStateStore());

        await hold.ApplyAsync(hold: false, 0, T0);
        await hold.ApplyAsync(hold: true, 0, T0.AddSeconds(1));
        var steady = await hold.ApplyAsync(hold: true, 0, T0.AddSeconds(6));

        Assert.False(steady.Wrote);
        Assert.Equal(HoldWrites, inverter.Writes);
    }
}
