using PcMieru.SensorHost;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>
/// The frame loop of the sensor host goes on after a detail worker has missed its wait, and that worker comes back later into the same
/// sampler state. The state must survive two threads, and a worker stuck inside a vendor call must not be able to stop the frame loop.
/// </summary>
public class GpuSamplerCachesTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(20);

    // A stuck vendor call outlasts the wait on it, so a lock held across it shows as a timeout of that wait and not as a race between two equal waits.
    private static readonly TimeSpan StuckFor = TimeSpan.FromSeconds(60);

    [Fact]
    public void Settled_values_survive_two_threads_writing_at_once()
    {
        var cache = new SettledCache<int>();
        var failures = new List<Exception>();
        var threads = Enumerable.Range(0, 6).Select(t => new Thread(() =>
        {
            try
            {
                for (var i = 0; i < 20_000; i++)
                {
                    var index = (i * 7 + t) % 3000;
                    var got = cache.GetOrRead(index, () => index * 2, _ => true);
                    if (got != index * 2)
                    {
                        throw new InvalidOperationException("wrong value");
                    }
                }
            }
            catch (Exception ex)
            {
                lock (failures)
                {
                    failures.Add(ex);
                }
            }
        }) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        foreach (var t in threads)
        {
            Assert.True(t.Join(Bound), "a writer did not finish (the dictionary is corrupt)");
        }

        Assert.Empty(failures);
        for (var index = 0; index < 3000; index++)
        {
            Assert.Equal(index * 2, cache.GetOrRead(index, () => -1, _ => true));
        }
    }

    [Fact]
    public void An_unsettled_read_is_not_kept_and_is_read_again()
    {
        var cache = new SettledCache<int>();
        var reads = 0;
        Assert.Equal(1, cache.GetOrRead(0, () => ++reads, v => v >= 2));
        Assert.Equal(2, cache.GetOrRead(0, () => ++reads, v => v >= 2));
        Assert.Equal(2, cache.GetOrRead(0, () => ++reads, v => v >= 2));
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task A_read_stuck_in_a_vendor_call_does_not_block_a_cached_value_or_another_index()
    {
        var cache = new SettledCache<int>();
        cache.GetOrRead(1, () => 11, _ => true);
        using var inRead = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var stuck = Task.Run(() => cache.GetOrRead(0, () =>
        {
            inRead.Set();
            release.Wait(StuckFor);
            return 5;
        }, _ => true));
        Assert.True(inRead.Wait(Bound));
        try
        {
            var other = Task.Run(() => (cache.GetOrRead(1, () => -1, _ => true), cache.GetOrRead(2, () => 22, _ => true)));
            Assert.Equal((11, 22), await other.WaitAsync(Bound));
        }
        finally
        {
            release.Set();
        }

        Assert.Equal(5, await stuck.WaitAsync(Bound));
    }

    [Fact]
    public async Task A_map_build_stuck_in_a_vendor_call_does_not_block_a_map_that_is_still_fresh()
    {
        var cache = new SlotMapCache<string>();
        var first = cache.Get(0, 60_000, () => ["a"]);
        using var inBuild = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        // The map is stale at t=100_000 (older than the life), so this build starts and sticks.
        var stuck = Task.Run(() => cache.Get(100_000, 60_000, () =>
        {
            inBuild.Set();
            release.Wait(StuckFor);
            return ["b"];
        }));
        Assert.True(inBuild.Wait(Bound));
        try
        {
            // The frame loop meanwhile still holds the old map and asks within its life: it gets it at once.
            var meanwhile = Task.Run(() => cache.Get(30_000, 60_000, () => throw new InvalidOperationException("must not rebuild")));
            Assert.Same(first, await meanwhile.WaitAsync(Bound));
        }
        finally
        {
            release.Set();
        }

        Assert.Equal(["b"], await stuck.WaitAsync(Bound));
        Assert.Equal(["b"], cache.Get(100_001, 60_000, () => throw new InvalidOperationException("fresh now")));
    }

    [Fact]
    public void The_map_is_rebuilt_only_after_its_life()
    {
        var cache = new SlotMapCache<int>();
        var builds = 0;
        List<int> Build() => [++builds];
        var a = cache.Get(1_000, 60_000, Build);
        var b = cache.Get(61_000, 60_000, Build);
        Assert.Same(a, b);
        var c = cache.Get(61_001, 60_000, Build);
        Assert.NotSame(a, c);
        Assert.Equal(2, builds);
    }

    [Fact]
    public async Task The_call_gate_lets_one_thread_into_the_library_and_tells_the_next_one_to_go_on_when_the_first_is_stuck()
    {
        var gate = new VendorCallGate();
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var stuck = Task.Run(() => gate.TryRun((int)StuckFor.TotalMilliseconds, () => { inside.Set(); release.Wait(StuckFor); return 1; }, out _));
        Assert.True(inside.Wait(Bound));
        try
        {
            // The second thread does not get in, and is told within its own short wait (the library is never entered twice at once).
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var entered = false;
            var got = gate.TryRun(50, () => { entered = true; return 2; }, out var result);
            Assert.False(got);
            Assert.False(entered);
            Assert.Equal(0, result);
            Assert.True(clock.Elapsed < Bound, $"the refused caller waited {clock.Elapsed}");
        }
        finally
        {
            release.Set();
        }

        Assert.True(await stuck.WaitAsync(Bound));
        Assert.True(gate.TryRun(50, () => 3, out var after));
        Assert.Equal(3, after);
    }

    [Fact]
    public void The_call_gate_never_has_two_threads_inside_at_once()
    {
        var gate = new VendorCallGate();
        var inside = 0;
        var worst = 0;
        var threads = Enumerable.Range(0, 6).Select(_ => new Thread(() =>
        {
            for (var i = 0; i < 2_000; i++)
            {
                gate.TryRun(10_000, () =>
                {
                    var now = Interlocked.Increment(ref inside);
                    InterlockedMax(ref worst, now);
                    Thread.SpinWait(20);
                    Interlocked.Decrement(ref inside);
                    return 0;
                }, out _);
            }
        }) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        foreach (var t in threads)
        {
            Assert.True(t.Join(Bound));
        }

        Assert.Equal(1, worst);
    }

    [Fact]
    public async Task The_call_gate_counts_every_caller_it_turned_away()
    {
        var gate = new VendorCallGate();
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var stuck = Task.Run(() => gate.TryRun((int)StuckFor.TotalMilliseconds, () => { inside.Set(); release.Wait(StuckFor); return 1; }, out _));
        Assert.True(inside.Wait(Bound));
        try
        {
            Assert.Equal(0, gate.Refusals);
            Assert.False(gate.TryRun(10, () => 2, out _));
            Assert.False(gate.TryRun(10, () => 2, out _));
            Assert.Equal(2, gate.Refusals);
        }
        finally
        {
            release.Set();
        }

        Assert.True(await stuck.WaitAsync(Bound));
        Assert.True(gate.TryRun(10, () => 3, out _));
        Assert.Equal(2, gate.Refusals); // a caller that got in is not counted
    }

    // The frame loop of SensorHost, reduced to what decides the end: a detail worker stuck in the vendor library holds the gate shut, each frame reads once
    // (as ReadLive does) and is turned away, and the frame goes on. Without the watch the process would write such frames for ever and the parent, which only
    // looks for silence, would never replace it.
    [Fact]
    public async Task A_hung_detail_worker_that_keeps_the_gate_shut_ends_the_host_after_the_limit()
    {
        var gate = new VendorCallGate();
        var watch = new StuckFrameWatch(StuckFrameWatch.DefaultLimit);
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var worker = Task.Run(() => gate.TryRun((int)StuckFor.TotalMilliseconds, () => { inside.Set(); release.Wait(StuckFor); return 1; }, out _));
        Assert.True(inside.Wait(Bound));
        try
        {
            var framesWritten = 0;
            var ended = false;
            for (var frame = 1; frame <= 50 && !ended; frame++)
            {
                Assert.False(gate.TryRun(1, () => 0, out _)); // the frame's AMD read: turned away
                ended = watch.EndOfFrame(detailHung: true, gate.Refusals);
                if (!ended)
                {
                    framesWritten++;
                }
            }

            Assert.True(ended, "the host went on writing frames for ever");
            Assert.Equal(StuckFrameWatch.DefaultLimit - 1, framesWritten);
        }
        finally
        {
            release.Set();
        }

        Assert.True(await worker.WaitAsync(Bound));
    }

    [Fact]
    public void The_watch_counts_only_frames_in_a_row_that_were_turned_away_while_the_detail_is_hung()
    {
        var watch = new StuckFrameWatch(3);
        long refusals = 0;

        // A detail that is not hung (a slow worker that is still inside its wait) never ends the host, however many reads were turned away.
        for (var i = 0; i < 10; i++)
        {
            refusals += 2;
            Assert.False(watch.EndOfFrame(detailHung: false, refusals));
        }

        // Two turned-away frames, then one that got through: the count starts again.
        refusals += 1;
        Assert.False(watch.EndOfFrame(true, refusals));
        refusals += 1;
        Assert.False(watch.EndOfFrame(true, refusals));
        Assert.False(watch.EndOfFrame(true, refusals)); // the worker came back: nothing was turned away in this frame
        refusals += 1;
        Assert.False(watch.EndOfFrame(true, refusals));
        refusals += 1;
        Assert.False(watch.EndOfFrame(true, refusals));
        refusals += 1;
        Assert.True(watch.EndOfFrame(true, refusals));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}
