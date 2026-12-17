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
        })).ToList();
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
}
