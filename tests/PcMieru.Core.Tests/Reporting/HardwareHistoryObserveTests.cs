using PcMieru.Core;
using PcMieru.Core.Reporting;
using PcMieru.Core.Tests.Collection;

namespace PcMieru.Core.Tests.Reporting;

/// <summary>
/// <see cref="HardwareHistory"/> observing one series on a <see cref="ManualClock"/>: one reading at once and then one per period, a hung
/// source cut by the read budget, slow sources cut by the grace, a configuration that changes before or after the readings, and a
/// cancellation that records nothing. The live source is a script; no PDH and no SensorHost are touched.
/// </summary>
public sealed class HardwareHistoryObserveTests
{
    private const string Gen = "cpu:8";

    private static readonly HardwareSeriesKey ClockKey = new(HardwareHistoryCategory.Cpu, "cpu", "effectiveClockMhz");

    [Fact]
    public async Task Observing_four_seconds_reads_at_zero_two_and_four_and_closes_the_subscription()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        var history = new HardwareHistory(source, clock);
        var start = clock.GetUtcNow();

        var series = await DriveAsync(clock, () => history.ObserveAsync(Query(), TimeSpan.FromSeconds(4), CancellationToken.None));

        Assert.Equal(3, source.Reads);
        Assert.Equal([1000, 1001, 1002], Values(series));
        Assert.Equal([0, 2, 4], series.Points.Select(p => (p.TakenAtUtc - start).TotalSeconds).ToArray());
        Assert.Equal(TimeSpan.FromSeconds(4), clock.Elapsed);
        Assert.Equal(1, source.Opened);
        Assert.Equal(1, source.Disposed);
        Assert.Equal((HardwareHistoryCategory.Cpu, "cpu"), source.LastOpened);
        Assert.Equal(2, source.TopologyCalls);
        Assert.Equal(ValueStatus.Ok, series.State);
        Assert.Equal(Gen, series.TopologyGeneration);
        Assert.False(series.Truncated);
        Assert.Equal(3, history.Store.PointCount(ClockKey));
    }

    [Fact]
    public async Task A_plain_read_and_a_zero_observation_sample_nothing()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        var history = new HardwareHistory(source, clock);

        var empty = await history.ReadAsync(Query(), CancellationToken.None);
        Assert.Equal(ValueStatus.NotCollected, empty.State);
        Assert.Equal(HardwareHistoryReasons.NoObservation, empty.Reason);
        Assert.Equal(Gen, empty.TopologyGeneration);

        _ = await DriveAsync(clock, () => history.ObserveAsync(Query(), TimeSpan.FromSeconds(2), CancellationToken.None));
        Assert.Equal(2, source.Reads);
        var timers = clock.TimersCreated;

        var read = await history.ReadAsync(Query(), CancellationToken.None);
        var zero = await history.ObserveAsync(Query(), TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(2, read.Points.Count);
        Assert.Equal(2, zero.Points.Count);
        Assert.Equal(2, source.Reads);
        Assert.Equal(1, source.Opened);
        Assert.Equal(timers, clock.TimersCreated);
        Assert.Equal(TimeSpan.FromSeconds(2), clock.Elapsed);
    }

    [Fact]
    public async Task A_source_that_hangs_gives_back_what_was_read_before_the_budget_ran_out()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        var never = new TaskCompletionSource<HardwareLiveSample>();
        source.OnRead = (i, _) => i == 0 ? Task.FromResult(Sample(clock, 1)) : never.Task;
        var history = new HardwareHistory(source, clock);

        var series = await DriveAsync(clock, () => history.ObserveAsync(Query(), TimeSpan.FromSeconds(10), CancellationToken.None));

        // The second read started at 2 s and was given up at 2 + 6 s; nothing waited for the observation to end.
        Assert.Equal(TimeSpan.FromSeconds(8), clock.Elapsed);
        Assert.Equal([1], Values(series));
        Assert.Equal(ValueStatus.Ok, series.State);
        Assert.Equal(2, source.Reads);
        Assert.Equal(1, source.Disposed);
    }

    [Fact]
    public async Task Slow_reads_stop_at_the_observation_plus_the_grace()
    {
        var clock = new ManualClock();
        var first = new TaskCompletionSource<HardwareLiveSample>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<HardwareLiveSample>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new ScriptedSource(clock)
        {
            OnRead = (i, _) => i == 0 ? first.Task : second.Task,
        };
        var history = new HardwareHistory(source, clock);

        // A read completing and its timeout being disarmed are separate steps when the continuation is delayed.
        var run = history.ObserveAsync(Query(), TimeSpan.FromSeconds(4), CancellationToken.None);
        await ParkedAtAsync(6000);
        clock.Advance(TimeSpan.FromSeconds(5));
        first.SetResult(Sample(clock, 100));
        await ParkedAtAsync(7000);
        clock.AdvanceToNextTimer();

        await ParkedAtAsync(13000);
        clock.Advance(TimeSpan.FromSeconds(5));
        second.SetResult(Sample(clock, 101));
        await ParkedAtAsync(14000);
        clock.AdvanceToNextTimer();
        var series = await run.WaitAsync(Pulse.SafetyNet);

        // Read 1 ends at 5 s, read 2 (started at 7 s) at 12 s; at 14 s the limit of 4 + 8 s is past and the third read is not made.
        Assert.Equal([100, 101], Values(series));
        Assert.Equal(TimeSpan.FromSeconds(14), clock.Elapsed);
        Assert.Equal(2, source.Reads);
        Assert.Equal(1, source.Disposed);

        Task ParkedAtAsync(int dueMs) =>
            clock.Pulse.UntilAsync(() => clock.PendingMs is [var due] && due == dueMs, () => $"the history timer due at {dueMs} ms");
    }

    [Fact]
    public async Task Cancelling_records_nothing_and_closes_the_subscription()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        var history = new HardwareHistory(source, clock);
        using var cts = new CancellationTokenSource();

        var run = history.ObserveAsync(Query(), TimeSpan.FromSeconds(10), cts.Token);
        await clock.Pulse.UntilAsync(() => clock.PendingMs.Length > 0, () => "the wait before the second reading");
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(1, source.Reads);
        Assert.Equal(1, source.Disposed);
        Assert.Equal(0, history.Store.PointCount(ClockKey));
        Assert.Equal(0, history.Store.SeriesCount);
    }

    [Fact]
    public async Task A_configuration_change_during_the_observation_is_gone_and_records_nothing()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        source.OnRead = (i, _) => Task.FromResult(Sample(clock, i, generation: i == 0 ? Gen : "cpu:16"));
        var history = new HardwareHistory(source, clock);

        var series = await DriveAsync(clock, () => history.ObserveAsync(Query(), TimeSpan.FromSeconds(10), CancellationToken.None));

        Assert.Equal(ValueStatus.Gone, series.State);
        Assert.Equal(HardwareHistoryReasons.ConfigurationChanged, series.Reason);
        Assert.Equal("cpu:16", series.TopologyGeneration);
        Assert.Empty(series.Points);
        Assert.Equal(2, source.Reads);
        Assert.Equal(1, source.Disposed);
        Assert.Equal(0, history.Store.PointCount(ClockKey));
    }

    [Fact]
    public async Task A_configuration_change_after_the_observation_is_gone_and_records_nothing()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        source.OnTopology = call => TopologyOf(call == 1 ? Gen : "cpu:16", "cpu");
        var history = new HardwareHistory(source, clock);

        var series = await DriveAsync(clock, () => history.ObserveAsync(Query(), TimeSpan.FromSeconds(2), CancellationToken.None));

        Assert.Equal(ValueStatus.Gone, series.State);
        Assert.Equal(HardwareHistoryReasons.ConfigurationChanged, series.Reason);
        Assert.Equal("cpu:16", series.TopologyGeneration);
        Assert.Equal(2, source.Reads);
        Assert.Equal(2, source.TopologyCalls);
        Assert.Equal(0, history.Store.PointCount(ClockKey));
    }

    [Fact]
    public async Task A_device_the_configuration_no_longer_lists_is_gone_when_recorded_and_unknown_when_not()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        var history = new HardwareHistory(source, clock);
        history.Record(HardwareHistoryCategory.Cpu, "cpu", Sample(clock, 1));
        source.OnTopology = _ => TopologyOf(Gen);

        var gone = await history.ReadAsync(Query(), CancellationToken.None);
        Assert.Equal(ValueStatus.Gone, gone.State);
        Assert.Equal(HardwareHistoryReasons.DeviceGone, gone.Reason);
        Assert.Equal(Gen, gone.TopologyGeneration);
        Assert.Empty(gone.Points);

        var other = new HardwareHistoryQuery(new HardwareSeriesKey(HardwareHistoryCategory.Cpu, "cpu-b", "effectiveClockMhz"), TimeSpan.FromSeconds(120), 60);
        var unknown = await history.ReadAsync(other, CancellationToken.None);
        Assert.Equal(ValueStatus.NotCollected, unknown.State);
        Assert.Equal(HardwareHistoryReasons.UnknownDevice, unknown.Reason);

        var observed = await history.ObserveAsync(other, TimeSpan.FromSeconds(4), CancellationToken.None);
        Assert.Equal(HardwareHistoryReasons.UnknownDevice, observed.Reason);
        Assert.Equal(0, source.Opened);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public async Task A_source_with_no_frame_yet_is_asked_four_times_two_seconds_apart()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        source.OnTopology = _ => Task.FromResult(Value.NotCollected<HardwareTopology>("sensorhost", "no frame yet"));
        var history = new HardwareHistory(source, clock);

        var series = await DriveAsync(clock, () => history.ObserveAsync(Query(), TimeSpan.FromSeconds(4), CancellationToken.None));

        Assert.Equal(4, source.TopologyCalls);
        Assert.Equal(TimeSpan.FromSeconds(6), clock.Elapsed);
        Assert.Equal(0, source.Opened);
        Assert.Equal(ValueStatus.NotCollected, series.State);
        Assert.Equal(HardwareHistoryReasons.SourceUnavailable, series.Reason);
        Assert.Null(series.TopologyGeneration);

        // A plain read asks once and reads what was recorded (nothing), not "unavailable".
        var read = await history.ReadAsync(Query(), CancellationToken.None);
        Assert.Equal(5, source.TopologyCalls);
        Assert.Equal(HardwareHistoryReasons.NoObservation, read.Reason);
    }

    [Fact]
    public async Task A_source_that_cannot_list_the_category_is_unsupported_without_opening_anything()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        source.OnTopology = _ => Task.FromResult(Value.Unsupported<HardwareTopology>("pdh", "this process has no live CPU readings"));
        var history = new HardwareHistory(source, clock);

        var series = await DriveAsync(clock, () => history.ObserveAsync(Query(), TimeSpan.FromSeconds(10), CancellationToken.None));

        Assert.Equal(1, source.TopologyCalls);
        Assert.Equal(0, source.Opened);
        Assert.Equal(ValueStatus.Unsupported, series.State);
        Assert.Equal(HardwareHistoryReasons.SourceUnavailable, series.Reason);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public void Record_keeps_only_the_metrics_of_the_category()
    {
        var clock = new ManualClock();
        var history = new HardwareHistory(new ScriptedSource(clock), clock);
        var at = clock.GetUtcNow();
        var sample = new HardwareLiveSample(Gen, new Dictionary<string, HardwareLiveReading>(StringComparer.Ordinal)
        {
            ["effectiveClockMhz"] = new(at, 2000, Value.Ok(4000.0, "pdh")),
            ["powerWatts"] = new(at, 2000, Value.Ok(50.0, "pdh")),
            ["bogus"] = new(at, 2000, Value.Ok(1.0, "pdh")),
        });

        history.Record(HardwareHistoryCategory.Cpu, "cpu", sample);

        Assert.Equal(1, history.Store.SeriesCount);
        Assert.Equal(1, history.Store.PointCount(ClockKey));
        Assert.Equal(0, history.Store.PointCount(new HardwareSeriesKey(HardwareHistoryCategory.Cpu, "cpu", "powerWatts")));
        Assert.Equal(0, history.Store.PointCount(new HardwareSeriesKey(HardwareHistoryCategory.Cpu, "cpu", "bogus")));
    }

    [Fact]
    public async Task Samples_with_the_same_timestamp_make_one_point()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        var at = clock.GetUtcNow();
        source.OnRead = (_, _) => Task.FromResult(new HardwareLiveSample(Gen, new Dictionary<string, HardwareLiveReading>(StringComparer.Ordinal)
        {
            ["effectiveClockMhz"] = new(at, 2000, Value.Ok(1.0, "pdh")),
        }));
        var history = new HardwareHistory(source, clock);

        var series = await DriveAsync(clock, () => history.ObserveAsync(Query(), TimeSpan.FromSeconds(4), CancellationToken.None));

        Assert.Equal(3, source.Reads);
        Assert.Single(series.Points);
        Assert.False(series.Truncated);
        Assert.Equal(0, series.DroppedCount);
    }

    [Fact]
    public async Task A_read_asks_the_configuration_once_and_returns_what_was_recorded_even_when_it_throws()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        var history = new HardwareHistory(source, clock);
        history.Record(HardwareHistoryCategory.Cpu, "cpu", Sample(clock, 7));
        source.OnTopology = _ => throw new InvalidOperationException("boom");

        var series = await history.ReadAsync(Query(), CancellationToken.None);

        Assert.Equal(1, source.TopologyCalls);
        Assert.Equal([7], Values(series));
        Assert.Equal(Gen, series.TopologyGeneration);

        var observed = await history.ObserveAsync(Query(), TimeSpan.FromSeconds(4), CancellationToken.None);
        Assert.Equal(2, source.TopologyCalls);
        Assert.Equal(ValueStatus.NotCollected, observed.State);
        Assert.Equal(HardwareHistoryReasons.SourceUnavailable, observed.Reason);
        Assert.Equal(0, source.Opened);
    }

    [Fact]
    public async Task An_observation_longer_than_thirty_seconds_is_cut_to_thirty()
    {
        var clock = new ManualClock();
        var source = new ScriptedSource(clock);
        var history = new HardwareHistory(source, clock);

        var series = await DriveAsync(clock, () => history.ObserveAsync(Query(), TimeSpan.FromSeconds(60), CancellationToken.None));

        Assert.Equal(16, source.Reads);
        Assert.Equal(16, series.Points.Count);
        Assert.Equal(TimeSpan.FromSeconds(30), clock.Elapsed);
        Assert.Equal(1, source.Disposed);
    }

    private static HardwareHistoryQuery Query(int windowSec = 120, int limit = 60) => new(ClockKey, TimeSpan.FromSeconds(windowSec), limit);

    private static Task<Value<HardwareTopology>> TopologyOf(string generation, params string[] deviceIds) =>
        Task.FromResult(Value.Ok(new HardwareTopology(generation, deviceIds), "test"));

    private static HardwareLiveSample Sample(ManualClock clock, double value, string generation = Gen, string source = "pdh")
    {
        var at = clock.GetUtcNow();
        return new HardwareLiveSample(generation, new Dictionary<string, HardwareLiveReading>(StringComparer.Ordinal)
        {
            ["effectiveClockMhz"] = new(at, 2000, Value.Ok(value, source)),
            ["packagePowerWatts"] = new(at, 2000, Value.Ok(value / 100, source)),
        });
    }

    private static double[] Values(HardwareHistorySeries series) => series.Points.Select(p => p.Reading.Data).ToArray();

    /// <summary>
    /// Runs the call on the manual clock: whenever it parks on a timer (the period, the read budget, a slow read) the clock moves to that
    /// timer, until the call is done. Nothing is slept on; a call that never parks and never ends is caught by the pulse's safety net.
    /// </summary>
    private static async Task<T> DriveAsync<T>(ManualClock clock, Func<Task<T>> call)
    {
        var done = false;
        var run = RunAsync();
        while (!Volatile.Read(ref done))
        {
            await clock.Pulse.UntilAsync(() => Volatile.Read(ref done) || clock.PendingMs.Length > 0, () => "the history to park on a timer or to finish");
            if (!Volatile.Read(ref done))
            {
                clock.AdvanceToNextTimer();
            }
        }

        return await run;

        async Task<T> RunAsync()
        {
            try
            {
                return await call().ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref done, true);
                clock.Pulse.Raise();
            }
        }
    }

    /// <summary>A live source that answers from the test's functions and counts what the history did with it.</summary>
    private sealed class ScriptedSource : IHardwareLiveSource
    {
        public ScriptedSource(ManualClock clock)
        {
            OnRead = (i, _) => Task.FromResult(Sample(clock, 1000 + i));
        }

        /// <summary>Called with the ordinal of the call (1 for the first).</summary>
        public Func<int, Task<Value<HardwareTopology>>> OnTopology { get; set; } = _ => TopologyOf(Gen, "cpu");

        /// <summary>Called with the ordinal of the read (0 for the first) and the token.</summary>
        public Func<int, CancellationToken, Task<HardwareLiveSample>> OnRead { get; set; }

        public int TopologyCalls { get; private set; }

        public int Opened { get; private set; }

        public int Disposed { get; private set; }

        public int Reads { get; private set; }

        public (HardwareHistoryCategory Category, string DeviceId)? LastOpened { get; private set; }

        public Task<Value<HardwareTopology>> GetTopologyAsync(HardwareHistoryCategory category, CancellationToken ct) => OnTopology(++TopologyCalls);

        public IHardwareLiveSubscription Open(HardwareHistoryCategory category, string deviceId)
        {
            Opened++;
            LastOpened = (category, deviceId);
            return new Subscription(this);
        }

        private sealed class Subscription(ScriptedSource owner) : IHardwareLiveSubscription
        {
            public Task<HardwareLiveSample> ReadAsync(CancellationToken ct) => owner.OnRead(owner.Reads++, ct);

            public void Dispose() => owner.Disposed++;
        }
    }
}
