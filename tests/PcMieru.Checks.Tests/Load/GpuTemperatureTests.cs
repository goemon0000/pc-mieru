using System.Diagnostics;
using PcMieru.Checks.Load;

namespace PcMieru.Checks.Tests.Load;

/// <summary>A clock the test moves by hand. A wait advances it and returns at once, so a 500 ms grid costs no real time.</summary>
internal sealed class ManualGpuClock : ILoadClock
{
    private long _ticks;

    public long Timestamp => Volatile.Read(ref _ticks);

    public TimeSpan Elapsed(long since) => TimeSpan.FromTicks(Timestamp - since);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

    public bool WaitCancelled(TimeSpan wait, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return true;
        }

        Advance(wait);
        return false;
    }

    public IDisposable CallAfter(TimeSpan delay, Action callback) => new Nothing();

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>A reader that plays back what the test wrote, one answer per read, and moves the clock by the time each answer "took".</summary>
internal sealed class ScriptedTemperatureReads(ManualGpuClock clock, params ScriptedTemperatureReads.Step[] steps) : IGpuTemperatureReads
{
    private int _next;

    public List<TimeSpan> Deadlines { get; } = [];

    public int Used => _next;

    /// <summary>Inside the deadline: a valid reading.</summary>
    public static Step V(double celsius) => new(new GpuTemperatureRead(GpuTemperatureReadStatus.Value, GpuTemperatureSample.Of(celsius)), TimeSpan.Zero);

    /// <summary>The deadline passed (500 ms of the clock) and nothing came back.</summary>
    public static Step Miss() => new(GpuTemperatureRead.Of(GpuTemperatureReadStatus.TimedOut), TimeSpan.FromMilliseconds(500));

    /// <summary>An answer of the library that is an error.</summary>
    public static Step Error(int code) => new(new GpuTemperatureRead(GpuTemperatureReadStatus.Value, GpuTemperatureSample.Failed(code)), TimeSpan.Zero);

    /// <summary>A normal return code with a number that is no GPU temperature.</summary>
    public static Step Odd(double celsius) => V(celsius);

    /// <summary>A miss that took <paramref name="took"/> of the clock (the loop was late).</summary>
    public static Step MissAfter(TimeSpan took) => new(GpuTemperatureRead.Of(GpuTemperatureReadStatus.TimedOut), took);

    public GpuTemperatureRead Read(TimeSpan deadline, CancellationToken ct)
    {
        Deadlines.Add(deadline);
        if (_next >= steps.Length)
        {
            throw new InvalidOperationException("the script ran out: the run did not end where the test expected");
        }

        var step = steps[_next++];
        clock.Advance(step.Took);
        return step.Read;
    }

    internal readonly record struct Step(GpuTemperatureRead Read, TimeSpan Took);
}

public sealed class GpuTemperatureTests
{
    private static (GpuTemperatureWatch Watch, GpuRunState State, ManualGpuClock Clock, ScriptedTemperatureReads Reads) Watch(
        params ScriptedTemperatureReads.Step[] steps)
    {
        var clock = new ManualGpuClock();
        var reads = new ScriptedTemperatureReads(clock, steps);
        var state = new GpuRunState();
        return (new GpuTemperatureWatch(reads, clock, state), state, clock, reads);
    }

    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(500);

    // ---- the start rule ----

    [Theory]
    [InlineData(77.0, true)]
    [InlineData(77.9, true)]
    [InlineData(78.0, false)]
    [InlineData(79.0, false)]
    public void Start_is_refused_at_78_and_above(double celsius, bool starts)
    {
        var (watch, state, _, _) = Watch(ScriptedTemperatureReads.V(celsius));

        var check = watch.CheckStart(Deadline, CancellationToken.None);

        Assert.Equal(starts ? GpuStartCheckResult.Ok : GpuStartCheckResult.TooHot, check.Result);
        Assert.Equal(celsius, check.Celsius);
        Assert.Equal(starts, state.TryPermitDispatch());
        Assert.Equal(starts ? 1 : 0, state.PermittedDispatches);
        Assert.Equal(celsius, watch.MaxCelsius);
    }

    [Fact]
    public void Start_is_refused_without_a_valid_reading()
    {
        foreach (var step in new[]
                 {
                     ScriptedTemperatureReads.Miss(), ScriptedTemperatureReads.Error(3), ScriptedTemperatureReads.Error(-1),
                     ScriptedTemperatureReads.Odd(0), ScriptedTemperatureReads.Odd(-5), ScriptedTemperatureReads.Odd(255), ScriptedTemperatureReads.Odd(double.NaN),
                 })
        {
            var (watch, state, _, _) = Watch(step);

            var check = watch.CheckStart(Deadline, CancellationToken.None);

            Assert.Equal(GpuStartCheckResult.NoReading, check.Result);
            Assert.False(state.TryPermitDispatch());
            Assert.Equal(0, state.PermittedDispatches);
            Assert.Null(watch.MaxCelsius);
        }
    }

    [Fact]
    public void A_card_that_heats_up_while_the_device_is_made_is_refused_at_the_second_check_with_no_dispatch()
    {
        // The first reading is before the device exists; the second is the fresh one right before the first calibration dispatch.
        var (watch, state, _, _) = Watch(ScriptedTemperatureReads.V(70), ScriptedTemperatureReads.V(78));

        Assert.Equal(GpuStartCheckResult.Ok, watch.CheckStart(Deadline, CancellationToken.None).Result);
        var second = watch.CheckStart(Deadline, CancellationToken.None);

        Assert.Equal(GpuStartCheckResult.TooHot, second.Result);
        Assert.False(state.TryPermitDispatch());
        Assert.Equal(0, state.PermittedDispatches);
        Assert.Equal(78, watch.StartCelsius); // the reading that decided the start (here: refused it), not the first one
        Assert.Equal(78, watch.MaxCelsius); // the refusing reading counts for the maximum too
    }

    [Fact]
    public void Two_cool_start_checks_open_the_door_and_the_dispatch_is_counted()
    {
        var (watch, state, _, _) = Watch(ScriptedTemperatureReads.V(60), ScriptedTemperatureReads.V(61));

        watch.CheckStart(Deadline, CancellationToken.None);
        watch.CheckStart(Deadline, CancellationToken.None);

        Assert.True(state.TryPermitDispatch());
        Assert.Equal(1, state.PermittedDispatches);
        Assert.Equal(61, watch.StartCelsius); // the fresh reading right before the first dispatch decided the start
        Assert.Equal(61, watch.MaxCelsius);
    }

    [Fact]
    public void A_reading_of_the_stop_rule_is_never_the_start_temperature()
    {
        var (watch, _, _, _) = Watch(ScriptedTemperatureReads.V(60));

        watch.Poll();

        Assert.Null(watch.StartCelsius);
        Assert.Equal(60, watch.MaxCelsius);
    }

    // ---- the stop rule ----

    [Fact]
    public void Run_stops_at_83_and_keeps_the_reading_and_82_does_not_stop()
    {
        var (watch, state, _, _) = Watch(
            ScriptedTemperatureReads.V(70), ScriptedTemperatureReads.V(80), ScriptedTemperatureReads.V(82), ScriptedTemperatureReads.V(83));
        watch.CheckStart(Deadline, CancellationToken.None);
        Assert.True(state.TryPermitDispatch());

        watch.Poll();
        watch.Poll();
        Assert.Null(state.End);
        Assert.True(state.TryPermitDispatch());

        watch.Poll();

        Assert.Equal(GpuRunEnd.ThermalStop, state.End);
        Assert.Equal(83, state.Heat!.Celsius);
        Assert.Equal(83, watch.MaxCelsius);
        var permittedBefore = state.PermittedDispatches;
        Assert.False(state.TryPermitDispatch());
        Assert.Equal(permittedBefore, state.PermittedDispatches); // after the stop, no new dispatch is permitted
        Assert.True(state.StopToken.IsCancellationRequested);
    }

    [Fact]
    public void Run_loops_on_a_grid_until_the_stop_and_ends_by_itself()
    {
        var (watch, state, clock, reads) = Watch(
            ScriptedTemperatureReads.V(70), ScriptedTemperatureReads.V(75), ScriptedTemperatureReads.V(82), ScriptedTemperatureReads.V(84));
        watch.CheckStart(Deadline, CancellationToken.None);

        watch.Run();

        Assert.Equal(GpuRunEnd.ThermalStop, state.End);
        Assert.Equal(84, state.Heat!.Celsius);
        Assert.Equal(4, reads.Used);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), clock.Elapsed(0)); // two waits of one grid step between three polls
    }

    [Fact]
    public void A_missing_reading_withholds_new_dispatches_and_a_fresh_safe_value_resumes()
    {
        var (watch, state, _, _) = Watch(ScriptedTemperatureReads.V(70), ScriptedTemperatureReads.Miss(), ScriptedTemperatureReads.V(71));
        watch.CheckStart(Deadline, CancellationToken.None);

        watch.Poll();
        Assert.Null(state.End);
        Assert.False(state.TryPermitDispatch());

        watch.Poll();
        Assert.Null(state.End);
        Assert.True(state.TryPermitDispatch());
        Assert.Equal(1, watch.MissedReads);
    }

    [Fact]
    public void Three_misses_in_a_row_stop_and_two_do_not()
    {
        var (watch, state, _, _) = Watch(
            ScriptedTemperatureReads.V(70), ScriptedTemperatureReads.Miss(), ScriptedTemperatureReads.Error(9), ScriptedTemperatureReads.V(70),
            ScriptedTemperatureReads.Miss(), ScriptedTemperatureReads.Miss(), ScriptedTemperatureReads.Miss());
        watch.CheckStart(Deadline, CancellationToken.None);

        watch.Poll();
        watch.Poll();
        Assert.Null(state.End); // two in a row
        watch.Poll(); // a valid one breaks the run of misses
        Assert.Null(state.End);

        watch.Poll();
        watch.Poll();
        Assert.Null(state.End);
        watch.Poll();

        Assert.Equal(GpuRunEnd.TemperatureUnavailable, state.End);
        Assert.Contains("3", state.EndDetail);
        Assert.False(state.TryPermitDispatch());
    }

    [Fact]
    public void A_reading_that_is_too_old_stops_before_three_misses()
    {
        // One miss, but the loop was so late that the last valid reading is 1.6 s old: the earlier of the two rules decides.
        var (watch, state, _, _) = Watch(ScriptedTemperatureReads.V(70), ScriptedTemperatureReads.MissAfter(TimeSpan.FromMilliseconds(1600)));
        watch.CheckStart(Deadline, CancellationToken.None);

        watch.Poll();

        Assert.Equal(GpuRunEnd.TemperatureUnavailable, state.End);
        Assert.Contains("too old", state.EndDetail);
        Assert.Equal(1, watch.MissedReads);
    }

    [Fact]
    public void The_read_never_waits_past_the_point_where_the_last_valid_reading_becomes_too_old()
    {
        var (watch, state, clock, reads) = Watch(ScriptedTemperatureReads.V(70), ScriptedTemperatureReads.V(70), ScriptedTemperatureReads.MissAfter(TimeSpan.FromMilliseconds(100)));
        watch.CheckStart(Deadline, CancellationToken.None);
        watch.Poll(); // fresh: the full 500 ms
        clock.Advance(TimeSpan.FromMilliseconds(1200));

        watch.Poll(); // 300 ms are left of the 1.5 s

        Assert.Equal(GpuTemperaturePolicy.ReadDeadline, reads.Deadlines[1]);
        Assert.Equal(TimeSpan.FromMilliseconds(300), reads.Deadlines[2]);
        Assert.Null(state.End);
    }

    [Fact]
    public void The_first_end_stands_and_a_later_one_changes_nothing()
    {
        var state = new GpuRunState();

        Assert.True(state.TryFinish(GpuRunEnd.UserStopped, "user"));
        Assert.False(state.TryFinish(GpuRunEnd.ThermalStop, "late"));
        state.NoteHeat(84, 10);

        Assert.Equal(GpuRunEnd.UserStopped, state.End);
        Assert.Equal("user", state.EndDetail);
        Assert.Equal(84, state.Heat!.Celsius); // an earlier finding is kept whichever end won
    }

    // ---- the reader: a deadline on every read ----

    private static readonly TimeSpan ReaderGuard = TimeSpan.FromSeconds(30);

    private sealed class BlockingSource : IGpuTemperatureSource
    {
        private int _calls;
        private int _inside;

        public ManualResetEventSlim Gate { get; } = new(false);

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int MaxConcurrent { get; private set; }

        public int Calls => Volatile.Read(ref _calls);

        public GpuTemperatureSample Read()
        {
            var n = Interlocked.Increment(ref _calls);
            var inside = Interlocked.Increment(ref _inside);
            MaxConcurrent = Math.Max(MaxConcurrent, inside);
            try
            {
                if (n == 1)
                {
                    Entered.TrySetResult();
                    Gate.Wait();
                    return GpuTemperatureSample.Of(99); // the late value: it must never reach anyone
                }

                return GpuTemperatureSample.Of(55);
            }
            finally
            {
                Interlocked.Decrement(ref _inside);
            }
        }
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.Elapsed < ReaderGuard)
        {
            Thread.Sleep(5);
        }

        Assert.True(condition());
    }

    [Fact]
    public async Task A_hung_read_hits_the_deadline_is_counted_and_never_awaited()
    {
        var source = new BlockingSource();
        using var reader = new GpuTemperatureReader(source);
        try
        {
            var first = await Task.Run(() => reader.Read(TimeSpan.FromMilliseconds(80), CancellationToken.None)).WaitAsync(ReaderGuard);

            // The timeout can beat worker startup, so wait for the first read to enter before testing Busy and the call count.
            await source.Entered.Task.WaitAsync(ReaderGuard);
            Assert.Equal(GpuTemperatureReadStatus.TimedOut, first.Status);
            Assert.False(source.Gate.IsSet);
            Assert.Equal(1, reader.AbandonedReads);
            Assert.True(reader.Busy);
            Assert.True(reader.HungRead, "a read that missed its deadline and is still inside the source is a hung read");

            // While the read is inside the source no second request is made: one thread in the library at most. Busy is answered before any wait
            // (a read that waited would have ended TimedOut, or with the late 99).
            var second = await Task.Run(() => reader.Read(TimeSpan.FromSeconds(10), CancellationToken.None)).WaitAsync(ReaderGuard);
            Assert.Equal(GpuTemperatureReadStatus.Busy, second.Status);
            Assert.False(source.Gate.IsSet);
            Assert.Equal(1, source.Calls);
        }
        finally
        {
            source.Gate.Set();
        }

        // The late 99 is dropped; the next request gets its own, newer value.
        WaitUntil(() => !reader.Busy);
        Assert.False(reader.HungRead, "a read that came back late is not hung any more");
        var next = reader.Read(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(GpuTemperatureReadStatus.Value, next.Status);
        Assert.Equal(55, next.Sample.Celsius);
        Assert.Equal(1, source.MaxConcurrent);
        Assert.Equal(1, reader.AbandonedReads);
    }

    [Fact]
    public async Task A_wait_can_be_cancelled_and_the_cancelled_read_is_abandoned()
    {
        var source = new BlockingSource();
        using var reader = new GpuTemperatureReader(source);
        using var cts = new CancellationTokenSource();
        try
        {
            // Cancel only after the blocked read has started, regardless of how late the reader worker runs.
            var reading = Task.Run(() => reader.Read(ReaderGuard, cts.Token));
            await source.Entered.Task.WaitAsync(ReaderGuard);
            await cts.CancelAsync();
            var read = await reading.WaitAsync(ReaderGuard);

            // The source is still shut and the deadline is 30 s: only the cancel can have ended the wait.
            Assert.Equal(GpuTemperatureReadStatus.Cancelled, read.Status);
            Assert.False(source.Gate.IsSet);
            Assert.Equal(1, reader.AbandonedReads);
            Assert.True(reader.Busy);
            Assert.False(reader.HungRead, "a read cut short by a stop is not a read that missed its deadline");
        }
        finally
        {
            source.Gate.Set();
        }
    }

    [Fact]
    public void A_read_inside_the_deadline_returns_its_value_and_a_throwing_source_is_a_missing_reading()
    {
        using var ok = new GpuTemperatureReader(new FuncSource(() => GpuTemperatureSample.Of(64)));
        var good = ok.Read(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(GpuTemperatureReadStatus.Value, good.Status);
        Assert.Equal(64, good.Sample.Celsius);
        Assert.True(good.Sample.IsValid);

        using var bad = new GpuTemperatureReader(new FuncSource(() => throw new InvalidOperationException("driver")));
        var broken = bad.Read(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(GpuTemperatureReadStatus.Value, broken.Status);
        Assert.False(broken.Sample.IsValid);
        Assert.Equal(0, bad.AbandonedReads);
        Assert.Equal(GpuTemperatureReadStatus.Value, bad.Read(TimeSpan.FromSeconds(5), CancellationToken.None).Status); // the thread lived on
    }

    [Fact]
    public void A_disposed_reader_makes_no_request()
    {
        var calls = 0;
        var reader = new GpuTemperatureReader(new FuncSource(() =>
        {
            calls++;
            return GpuTemperatureSample.Of(60);
        }));
        reader.Dispose();

        var read = reader.Read(TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.Equal(GpuTemperatureReadStatus.Closed, read.Status);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task A_hung_real_reader_under_the_watch_ends_the_run_as_unavailable_in_bounded_time()
    {
        // The reader and the watch together, on a real clock with small numbers: the run ends by the missing-reading rule, not by waiting.
        var source = new BlockingSource();
        using var reader = new GpuTemperatureReader(source);
        var state = new GpuRunState();
        var watch = new GpuTemperatureWatch(reader, new RealLoadClock(), state);
        try
        {
            // Keep the source held until the start check returns, with a guard in case the deadline path breaks.
            var check = await Task.Run(() => watch.CheckStart(TimeSpan.FromMilliseconds(80), CancellationToken.None)).WaitAsync(ReaderGuard);

            Assert.Equal(GpuStartCheckResult.NoReading, check.Result);
            Assert.False(state.TryPermitDispatch());
            Assert.Equal(1, reader.AbandonedReads);

            // The watch then runs on its own thread, as in a run: the read is still inside the source, so every poll is refused as busy and three
            // missing readings in a row end the run as "unavailable", without waiting for the source. "Bounded" is counted in polls, not in seconds:
            // the start check and exactly three polls were all missing (the source is still shut, so only the missing-reading rule can have ended the run).
            await Task.Run(watch.Run).WaitAsync(ReaderGuard);

            Assert.Equal(GpuRunEnd.TemperatureUnavailable, state.End);
            Assert.Equal(4, watch.Reads); // the start check and three polls
            Assert.Equal(4, watch.MissedReads);
            Assert.False(source.Gate.IsSet);
            Assert.Equal(1, source.Calls); // never a second thread in the library
            Assert.True(reader.HungRead);
        }
        finally
        {
            source.Gate.Set();
        }
    }

    private sealed class FuncSource(Func<GpuTemperatureSample> read) : IGpuTemperatureSource
    {
        public GpuTemperatureSample Read() => read();
    }

    [Fact]
    public void The_end_is_stamped_by_the_clock_of_the_run_not_by_the_system_one()
    {
        var clock = new ManualGpuClock();
        clock.Advance(TimeSpan.FromSeconds(7));
        using var state = new GpuRunState(clock);
        Assert.Equal(0, state.EndedAt);

        Assert.True(state.TryFinish(GpuRunEnd.UserStopped, "stopped"));
        Assert.Equal(TimeSpan.FromSeconds(7).Ticks, state.EndedAt);

        // The stop limit is measured against it: a clock that moves 2 s after the end says 2 s, whatever the system clock did meanwhile.
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(2), clock.Elapsed(state.EndedAt));

        // The first end stands: a second one does not move the stamp.
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(state.TryFinish(GpuRunEnd.ThermalStop, "later"));
        Assert.Equal(TimeSpan.FromSeconds(7).Ticks, state.EndedAt);
    }
}
