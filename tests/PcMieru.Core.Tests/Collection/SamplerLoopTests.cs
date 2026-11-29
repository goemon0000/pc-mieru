using System.Diagnostics;
using PcMieru.Core.Collection;

namespace PcMieru.Core.Tests.Collection;

/// <summary>A source that records what the loop asks of it. Each snapshot's IntervalMs carries its sequence number (1, 2, 3...).</summary>
internal sealed class ScriptedSource : ISnapshotSource
{
    private readonly object _lock = new();
    private readonly List<string> _log = [];
    private readonly List<long> _starts = [];
    private int _calls;
    private int _running;
    private int _peak;
    private int _held;

    public TimeSpan Duration { get; set; }

    /// <summary>The clock the call times and <see cref="Duration"/> run on: the system's, unless a test hands in a manual one.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Raised whenever a call starts, blocks, is let go or ends, so a test can wait on that instead of polling.</summary>
    public Pulse? Pulse { get; set; }

    /// <summary>While set, a call blocks until it is completed or the call is cancelled (a sampler that is stuck).</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>Calls that are blocked on <see cref="Hold"/> right now.</summary>
    public int Held => Volatile.Read(ref _held);

    /// <summary>Returns the exception to throw for the n-th call (1-based), or null.</summary>
    public Func<int, Exception?>? Fail { get; set; }

    public int Calls => Volatile.Read(ref _calls);

    public int PeakConcurrency => Volatile.Read(ref _peak);

    public int Resets
    {
        get
        {
            lock (_lock)
            {
                return _log.Count(l => l == "reset");
            }
        }
    }

    public string[] Log
    {
        get
        {
            lock (_lock)
            {
                return [.. _log];
            }
        }
    }

    /// <summary>Gaps between the starts of consecutive calls, in milliseconds.</summary>
    public double[] StartGapsMs
    {
        get
        {
            lock (_lock)
            {
                return [.. _starts.Zip(_starts.Skip(1), (a, b) => Clock.GetElapsedTime(a, b).TotalMilliseconds)];
            }
        }
    }

    public void ResetBaseline()
    {
        lock (_lock)
        {
            _log.Add("reset");
        }
    }

    public async Task<Snapshot> SampleAsync(CancellationToken ct = default)
    {
        int n;
        lock (_lock)
        {
            n = ++_calls;
            _log.Add("sample");
            _starts.Add(Clock.GetTimestamp());
        }

        Pulse?.Raise();
        var now = Interlocked.Increment(ref _running);
        int seen;
        do
        {
            seen = Volatile.Read(ref _peak);
        }
        while (now > seen && Interlocked.CompareExchange(ref _peak, now, seen) != seen);

        try
        {
            if (Hold is { } hold)
            {
                _ = Interlocked.Increment(ref _held);
                Pulse?.Raise();
                try
                {
                    await hold.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    _ = Interlocked.Decrement(ref _held);
                    Pulse?.Raise();
                }
            }

            if (Duration > TimeSpan.Zero)
            {
                await Task.Delay(Duration, Clock, ct).ConfigureAwait(false);
            }

            if (Fail?.Invoke(n) is { } error)
            {
                throw error;
            }

            return FakeSnapshots.Create(DateTime.UtcNow, tick: n, intervalMs: n);
        }
        finally
        {
            _ = Interlocked.Decrement(ref _running);
            Pulse?.Raise();
        }
    }

    public void Dispose()
    {
    }
}

internal sealed class TestControl : ISamplerControl
{
    private long _interval = TimeSpan.FromMilliseconds(40).Ticks;
    private long _minimizedInterval = TimeSpan.FromMilliseconds(400).Ticks;
    private int _minimized;
    private int _paused;

    public TimeSpan Interval
    {
        get => TimeSpan.FromTicks(Volatile.Read(ref _interval));
        set => Volatile.Write(ref _interval, value.Ticks);
    }

    public TimeSpan MinimizedInterval
    {
        get => TimeSpan.FromTicks(Volatile.Read(ref _minimizedInterval));
        set => Volatile.Write(ref _minimizedInterval, value.Ticks);
    }

    public bool Minimized
    {
        get => Volatile.Read(ref _minimized) != 0;
        set => Volatile.Write(ref _minimized, value ? 1 : 0);
    }

    public bool Paused
    {
        get => Volatile.Read(ref _paused) != 0;
        set => Volatile.Write(ref _paused, value ? 1 : 0);
    }

    public TimeSpan EffectiveInterval => Minimized ? MinimizedInterval : Interval;

    public bool GpuActive => ActiveGpuSubscriptions > 0;

    /// <summary>How many times the GPU was subscribed, ever.</summary>
    public int GpuSubscriptions => Volatile.Read(ref _subscriptions);

    /// <summary>Subscriptions that have not been disposed.</summary>
    public int ActiveGpuSubscriptions => Volatile.Read(ref _activeSubscriptions);

    private int _subscriptions;
    private int _activeSubscriptions;

    public IDisposable SubscribeGpu()
    {
        _ = Interlocked.Increment(ref _subscriptions);
        _ = Interlocked.Increment(ref _activeSubscriptions);
        return new Subscription(this);
    }

    private sealed class Subscription(TestControl owner) : IDisposable
    {
        private TestControl? _owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } o)
            {
                _ = Interlocked.Decrement(ref o._activeSubscriptions);
            }
        }
    }
}

/// <summary>A SensorHost cadence control that only counts: how many leases were taken and how many are still held.</summary>
internal sealed class CountingCadence : ISensorCadence
{
    private int _acquired;
    private int _active;

    public int Acquired => Volatile.Read(ref _acquired);

    public int Active => Volatile.Read(ref _active);

    public IDisposable AcquireOneSecondLease()
    {
        _ = Interlocked.Increment(ref _acquired);
        _ = Interlocked.Increment(ref _active);
        return new Lease(this);
    }

    private sealed class Lease(CountingCadence owner) : IDisposable
    {
        private CountingCadence? _owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } o)
            {
                _ = Interlocked.Decrement(ref o._active);
            }
        }
    }
}

public sealed class HistoryRingTests
{
    [Fact]
    public void It_keeps_the_newest_entries_oldest_first_once_it_wraps()
    {
        var ring = new HistoryRing<int>(4);
        for (var i = 1; i <= 3; i++)
        {
            ring.Add(i);
        }

        Assert.Equal([1, 2, 3], ring.ToArray());

        for (var i = 4; i <= 10; i++)
        {
            ring.Add(i);
        }

        Assert.Equal(4, ring.Count);
        Assert.Equal([7, 8, 9, 10], ring.ToArray());
    }

    [Fact]
    public void A_copy_taken_earlier_does_not_change_when_more_arrive()
    {
        var ring = new HistoryRing<int>(3);
        ring.Add(1);
        var copy = ring.ToArray();

        ring.Add(2);

        Assert.Equal([1], copy);
    }

    [Fact]
    public void Clear_empties_it_and_it_can_be_filled_again()
    {
        var ring = new HistoryRing<string>(2);
        ring.Add("a");
        ring.Add("b");
        ring.Add("c");

        ring.Clear();
        Assert.Empty(ring.ToArray());
        ring.Add("d");

        Assert.Equal(["d"], ring.ToArray());
    }

    [Fact]
    public void A_capacity_below_one_is_refused()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new HistoryRing<int>(0));
    }

    [Fact]
    public async Task Writers_on_several_threads_never_lose_the_cap_or_corrupt_it()
    {
        var ring = new HistoryRing<int>(50);
        var writers = Enumerable.Range(0, 4).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 5000; i++)
            {
                ring.Add((t * 100_000) + i);
                if (i % 500 == 0)
                {
                    Assert.True(ring.ToArray().Length <= 50);
                }
            }
        }));

        await Task.WhenAll(writers);

        Assert.Equal(50, ring.Count);
        Assert.Equal(50, ring.ToArray().Distinct().Count());
    }
}

// Wall-clock asserts; nothing runs beside them.
[CollectionDefinition("Timing", DisableParallelization = true)]
public sealed class TimingCollection;

public sealed class SamplerLoopTests
{
    private static async Task<bool> UntilAsync(Func<bool> condition, int timeoutMs = 30_000)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(5);
        }

        return condition();
    }

    [Fact]
    public async Task It_resets_the_baseline_before_the_first_sample_and_then_samples_on_a_beat_never_faster_than_the_interval()
    {
        using var rig = new LoopRig(interval: TimeSpan.FromMilliseconds(60));

        rig.Loop.Start();
        rig.Loop.Start(); // a second Start must not run a second loop
        await rig.ParkedAsync(1, 60);
        for (var call = 2; call <= 8; call++)
        {
            await rig.StepAsync(call, call * 60);
        }

        await rig.Loop.StopAsync();

        Assert.Equal("reset", rig.Source.Log[0]);
        Assert.Equal("sample", rig.Source.Log[1]);
        Assert.Equal(1, rig.Source.Resets);
        Assert.Equal(1, rig.Source.PeakConcurrency);
        Assert.Equal([60.0, 60.0, 60.0, 60.0, 60.0, 60.0, 60.0], rig.Source.StartGapsMs); // one beat apart, to the millisecond
        Assert.False(rig.Loop.Running);
    }

    [Fact]
    public async Task The_next_sample_is_one_interval_after_the_start_of_the_last_not_after_its_end()
    {
        // A beat of 200 ms with 80 ms of work: the next sample starts 200 ms after the last one started, not 280 ms.
        using var rig = new LoopRig(interval: TimeSpan.FromMilliseconds(200), sampleTakes: TimeSpan.FromMilliseconds(80));

        rig.Loop.Start();
        await rig.ParkedAsync(1, 80); // sample 1 started at 0 and works until 80
        for (var call = 1; call <= 3; call++)
        {
            var started = (call - 1) * 200;
            await rig.StepAsync(call, started + 200); // the work is done at +80; the loop waits for the beat, one interval after the start
            await rig.StepAsync(call + 1, started + 280); // the beat: the next sample starts at +200 and works until +280
        }

        await rig.Loop.StopAsync();

        Assert.Equal([200.0, 200.0, 200.0], rig.Source.StartGapsMs);
    }

    [Fact]
    public async Task A_sample_that_overruns_the_beat_is_not_followed_by_another_at_once_and_never_overlaps()
    {
        using var rig = new LoopRig(interval: TimeSpan.FromMilliseconds(40), sampleTakes: TimeSpan.FromMilliseconds(120));

        rig.Loop.Start();
        await rig.ParkedAsync(1, 120);
        for (var call = 1; call <= 3; call++)
        {
            var started = (call - 1) * 130;
            await rig.StepAsync(call, started + 130); // the 120 ms of work are done and the 40 ms beat is long past: a quarter interval (10 ms) of rest
            await rig.StepAsync(call + 1, started + 250); // the next sample starts at +130 and works until +250
        }

        await rig.Loop.StopAsync();

        Assert.Equal(1, rig.Source.PeakConcurrency);
        Assert.Equal([130.0, 130.0, 130.0], rig.Source.StartGapsMs); // 120 ms of work plus the rest
    }

    [Fact]
    public async Task Pausing_stops_sampling_and_resuming_drops_the_baseline_first()
    {
        using var rig = new LoopRig(interval: TimeSpan.FromMilliseconds(30));
        rig.Loop.Start();
        await rig.ParkedAsync(1, 30);
        await rig.StepAsync(2, 60);
        await rig.StepAsync(3, 90); // samples at 0, 30 and 60

        rig.Control.Paused = true;
        await rig.StepAsync(3, 340); // at the end of its 30 ms wait the loop sees the pause and rests one 250 ms slice
        await rig.StepAsync(3, 590);
        await rig.StepAsync(3, 840);
        var atPause = rig.Source.Calls;
        Assert.Equal(3, atPause);
        Assert.Equal(1, rig.Source.Resets);

        rig.Control.Paused = false;
        await rig.StepAsync(4, 870); // seen at the end of the slice it is in (840): the baseline goes and the first sample after the pause is taken at once
        await rig.Loop.StopAsync();

        Assert.Equal(2, rig.Source.Resets);
        var log = rig.Source.Log;
        var resume = Array.LastIndexOf(log, "reset");
        Assert.Equal("sample", log[resume + 1]); // the first sample after the pause is the one without a baseline
        Assert.Equal(atPause, log[..resume].Count(l => l == "sample"));
    }

    [Fact]
    public async Task A_refresh_request_is_ignored_while_paused()
    {
        using var rig = new LoopRig(interval: TimeSpan.FromSeconds(30));
        rig.Loop.Start();
        await rig.ParkedAsync(1, 250); // the beat is 30 s away: the loop waits one 250 ms slice at a time

        rig.Control.Paused = true;
        await rig.StepAsync(1, 500); // at 250, the end of the slice: the loop sees the pause and rests in slices

        var waits = rig.Clock.TimersCreated;
        rig.Loop.RequestSampleNow();
        // It wakes for the request (the clock stays at 250), drops it and rests another slice, which is due at 500 again: a new timer, not the old one.
        await rig.UntilAsync(() => rig.Clock.TimersCreated > waits && rig.Clock.PendingMs.SequenceEqual(new[] { 500 }), "the paused loop to wake for the request and wait again");
        Assert.Equal(TimeSpan.FromMilliseconds(250), rig.Clock.Elapsed);
        Assert.Equal(1, rig.Source.Calls);

        await rig.StepAsync(1, 750);
        await rig.StepAsync(1, 1000);

        Assert.Equal(1, rig.Source.Calls);
    }

    [Fact]
    public async Task A_refresh_request_samples_now_instead_of_waiting_for_the_beat()
    {
        using var rig = new LoopRig(interval: TimeSpan.FromSeconds(30));
        rig.Loop.Start();
        await rig.ParkedAsync(1, 250);

        rig.Loop.RequestSampleNow();

        await rig.ParkedAsync(2, 250);
        Assert.Equal(TimeSpan.Zero, rig.Clock.Elapsed); // the second sample came with no beat gone by (the next one is 30 s away)
        await rig.StepAsync(2, 500);
        await rig.StepAsync(2, 750);
        Assert.Equal(2, rig.Source.Calls);
    }

    [Fact]
    public async Task A_burst_of_refresh_requests_during_a_sample_costs_one_more_sample_not_one_each()
    {
        using var rig = new LoopRig(interval: TimeSpan.FromSeconds(30), sampleTakes: TimeSpan.FromMilliseconds(200));
        rig.Loop.Start();
        await rig.ParkedAsync(1, 200); // the first sample is now running for 200 ms

        for (var i = 0; i < 5; i++)
        {
            rig.Loop.RequestSampleNow();
        }

        await rig.StepAsync(2, 400); // the first one is done: the burst was one wake, so one more sample starts at once
        await rig.StepAsync(2, 650); // the second is done and the loop is back on its slices: nothing else is queued
        await rig.StepAsync(2, 900);

        Assert.Equal(2, rig.Source.Calls);
    }

    [Fact]
    public async Task Minimizing_slows_the_beat_within_a_slice_and_restoring_speeds_it_up()
    {
        using var rig = new LoopRig(interval: TimeSpan.FromMilliseconds(40), minimized: TimeSpan.FromMilliseconds(500));
        rig.Loop.Start();
        await rig.ParkedAsync(1, 40);
        await rig.StepAsync(2, 80);
        await rig.StepAsync(3, 120); // samples at 0, 40 and 80; the 40 ms beat is next due at 120

        // Nothing wakes the loop: it reads the setting again at the end of the slice it is in (120). The 500 ms beat, counted from the
        // sample at 80, is due at 580, 460 ms away, so it rests one 250 ms slice (to 370) and then the 210 ms that are left.
        rig.Control.Minimized = true;
        await rig.StepAsync(3, 370);
        await rig.StepAsync(3, 580);
        await rig.StepAsync(4, 830); // the slow sample at 580; its next beat (1080) is again further than a slice away

        // Restored: seen at the end of the slice it is in (830), where the 40 ms beat from 580 is long past, so the next sample is taken at once.
        rig.Control.Minimized = false;
        await rig.StepAsync(5, 870);
        await rig.StepAsync(6, 910);
        await rig.StepAsync(7, 950);
        await rig.StepAsync(8, 990);
        await rig.Loop.StopAsync();

        Assert.Equal([40.0, 40.0, 500.0, 250.0, 40.0, 40.0, 40.0], rig.Source.StartGapsMs);
    }

    [Fact]
    public async Task History_holds_the_last_sixty_snapshots_oldest_first_and_Latest_is_the_newest()
    {
        var source = new ScriptedSource();
        var control = new TestControl { Interval = TimeSpan.FromMilliseconds(1) };
        using var loop = new SamplerLoop(source, control);
        loop.Start();
        Assert.True(await UntilAsync(() => source.Calls >= 75));
        await loop.StopAsync();

        var history = loop.History;
        Assert.Equal(SamplerLoop.HistoryLength, history.Count);
        var sequence = history.Select(s => s.IntervalMs).ToArray();
        Assert.Equal(sequence.OrderBy(n => n), sequence);
        Assert.Equal(Enumerable.Range(sequence[0], 60), sequence); // consecutive: nothing dropped from the middle
        Assert.Same(history[^1], loop.Latest);
        Assert.True(sequence[0] > 1, "the first samples should have been forgotten");
    }

    [Fact]
    public async Task A_failed_sample_is_reported_and_the_loop_carries_on_without_it_in_the_history()
    {
        var source = new ScriptedSource { Fail = n => n == 2 ? new InvalidOperationException("counter exploded") : null };
        var control = new TestControl { Interval = TimeSpan.FromMilliseconds(20) };
        using var loop = new SamplerLoop(source, control);
        var failures = new List<Exception>();
        loop.Failed += ex =>
        {
            lock (failures)
            {
                failures.Add(ex);
            }
        };

        loop.Start();
        Assert.True(await UntilAsync(() => source.Calls >= 5));
        await loop.StopAsync();

        lock (failures)
        {
            var failure = Assert.Single(failures);
            Assert.Equal("counter exploded", failure.Message);
        }

        var sequence = loop.History.Select(s => s.IntervalMs).ToArray();
        Assert.DoesNotContain(2, sequence);
        Assert.Contains(1, sequence);
        Assert.Contains(3, sequence);
    }

    [Fact]
    public async Task A_listener_that_throws_does_not_stop_the_loop_or_the_other_listeners()
    {
        var source = new ScriptedSource();
        var control = new TestControl { Interval = TimeSpan.FromMilliseconds(20) };
        using var loop = new SamplerLoop(source, control);
        var good = 0;
        loop.Sampled += _ => throw new InvalidOperationException("listener bug");
        loop.Sampled += _ => Interlocked.Increment(ref good);

        loop.Start();
        Assert.True(await UntilAsync(() => Volatile.Read(ref good) >= 4));
        await loop.StopAsync();

        Assert.True(source.Calls >= 4);
        Assert.Equal(Volatile.Read(ref good), loop.History.Count);
    }

    [Fact]
    public async Task Stopping_cancels_a_sample_that_is_in_flight_and_ends_the_loop()
    {
        using var rig = new LoopRig(sampleTakes: TimeSpan.FromSeconds(30)); // on the manual clock these 30 s never pass
        rig.Loop.Start();
        await rig.ParkedAsync(1, 30_000);
        Assert.True(rig.Loop.Running);

        await rig.Loop.StopAsync().WaitAsync(Pulse.SafetyNet); // nothing but cancelling the sample can end it

        Assert.False(rig.Loop.Running);
        Assert.Empty(rig.Loop.History);
    }

    [Fact]
    public async Task Dispose_returns_promptly_is_repeatable_and_a_disposed_loop_refuses_to_start()
    {
        using var rig = new LoopRig(sampleTakes: TimeSpan.FromSeconds(30)); // on the manual clock these 30 s never pass
        var loop = rig.Loop;
        loop.Start();
        await rig.ParkedAsync(1, 30_000);

        loop.Dispose(); // only reaching the sample with the cancel lets the loop end; Dispose itself gives up after 3 s
        loop.Dispose();

        Assert.True(SpinWait.SpinUntil(() => !loop.Running, Pulse.SafetyNet), "the loop did not end after Dispose");
        _ = Assert.Throws<ObjectDisposedException>(loop.Start);
        loop.RequestSampleNow(); // must not throw after Dispose
    }

    [Fact]
    public void A_loop_that_was_never_started_has_nothing_and_is_not_running()
    {
        using var loop = new SamplerLoop(new ScriptedSource(), new TestControl());

        Assert.False(loop.Running);
        Assert.Null(loop.Latest);
        Assert.Empty(loop.History);
    }

    [Trait("Category", "RealMachine")]
    [Fact]
    public async Task The_real_source_drives_the_loop_and_the_second_snapshot_has_rates()
    {
        using var source = new WindowsSnapshotSource(static () => DateTime.UtcNow, new SamplerSettings { GpuDefaultOn = false });
        var control = new TestControl { Interval = TimeSpan.FromMilliseconds(300) };
        using var loop = new SamplerLoop(source, control);

        loop.Start();
        Assert.True(await UntilAsync(() => loop.History.Count >= 3, 30_000));
        await loop.StopAsync();

        var history = loop.History;
        Assert.Equal(ValueStatus.NotCollected, history[0].System.Cpu.TotalPercent.Status);
        Assert.True(history[1].System.Cpu.TotalPercent.IsOk, history[1].System.Cpu.TotalPercent.Detail);
        Assert.True(history[2].TakenAtUtc > history[1].TakenAtUtc);
    }
}
