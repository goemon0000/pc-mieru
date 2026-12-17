namespace PcMieru.Gui.Tests;

/// <summary>The details cache: an answer is applied (and <see cref="DetailsCache.Loaded"/> fired) on the owner's UI thread only; with no handle to hand it to, it is dropped and does not block a later ask.</summary>
public class DetailsCacheTests
{
    private static readonly ProcessKey Key = new(4242, 1);

    private static ProcessDetails Details(ProcessKey key) => new(
        key,
        Value.Unsupported<string>("stub", "x"),
        Value.Unsupported<string>("stub", "x"),
        Value.Unsupported<string>("stub", "x"),
        Value.Ok("Product", "stub"),
        Value.Unsupported<string>("stub", "x"),
        Value.Unsupported<string>("stub", "x"),
        Value.Unsupported<string>("stub", "x"),
        Value.Unsupported<bool>("stub", "x"),
        Value.Unsupported<SignatureInfo>("stub", "x"),
        [],
        null);

    private sealed class Provider(ManualResetEventSlim? gate) : IProcessDetailsProvider
    {
        public int Calls;

        public Task<ProcessDetails> GetAsync(ProcessKey key, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.Run(() =>
            {
                gate?.Wait(TimeSpan.FromSeconds(30)); // short-wait-ok: only a hang guard, the test releases it
                return Details(key);
            }, ct);
        }
    }

    [Fact]
    public void An_answer_is_announced_and_kept_on_the_UI_thread_of_a_window_with_a_handle()
    {
        Ui.Run(_ =>
        {
            using var owner = new Control();
            GC.KeepAlive(owner.Handle);
            var cache = new DetailsCache(new Provider(null), owner);
            var threads = new List<int>();
            cache.Loaded += _ =>
            {
                lock (threads)
                {
                    threads.Add(Environment.CurrentManagedThreadId);
                }
            };

            Assert.Null(cache.TryGet(Key));
            Assert.True(Ui.PumpUntil(() => cache.TryGet(Key) is not null), "the details never arrived");
            lock (threads)
            {
                Assert.NotEmpty(threads);
                Assert.All(threads, id => Assert.Equal(Environment.CurrentManagedThreadId, id));
            }
        });
    }

    [Fact]
    public void An_answer_that_arrives_while_the_owner_has_no_handle_is_dropped_off_the_UI_thread_and_a_later_ask_works()
    {
        Ui.Run(_ =>
        {
            using var answerNow = new ManualResetEventSlim(false);
            var provider = new Provider(answerNow);
            using var owner = new Control();   // no handle yet
            var cache = new DetailsCache(provider, owner);
            var threads = new List<int>();
            cache.Loaded += _ =>
            {
                lock (threads)
                {
                    threads.Add(Environment.CurrentManagedThreadId);
                }
            };

            Assert.Null(cache.TryGet(Key));
            answerNow.Set();
            // Without a handle nothing may be applied, on the pool thread that has the answer or anywhere else.
            Assert.False(Ui.PumpUntil(() => { lock (threads) { return threads.Count > 0; } }, 500), "the answer was applied although the owner had no handle");

            GC.KeepAlive(owner.Handle);
            Assert.True(Ui.PumpUntil(() => cache.TryGet(Key) is not null), "a later ask was never answered");
            lock (threads)
            {
                Assert.All(threads, id => Assert.Equal(Environment.CurrentManagedThreadId, id));
            }
        });
    }
}
