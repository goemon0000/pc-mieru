using System.Drawing.Imaging;

namespace PcMieru.Gui.Tests;

/// <summary>The list's program icons: keyed by path, never blocking, never guessing, bounded, and quiet about failures.</summary>
public class ProcessIconCacheTests
{
    private static byte[] Png()
    {
        using var bitmap = new Bitmap(32, 32);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private sealed class StubIcons(Func<string, Value<byte[]>> answer) : IProcessIconSource
    {
        public int Calls;

        public Task<Value<byte[]>> GetPngAsync(string path, int size = 32, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.Run(() => answer(path), ct);
        }
    }

    /// <summary>A window with a handle: the answers are handed to its UI thread (the thread of the test, which pumps).</summary>
    private static Control Window()
    {
        var owner = new Control();
        _ = owner.Handle;
        return owner;
    }

    /// <summary>Counts what <see cref="ProcessIconCache.Loaded"/> says and returns whether it has fired; the handler remembers the threads it ran on.</summary>
    private static Func<bool> Loaded(ProcessIconCache cache, List<int>? threads = null)
    {
        var fired = 0;
        cache.Loaded += () =>
        {
            if (threads is not null)
            {
                lock (threads)
                {
                    threads.Add(Environment.CurrentManagedThreadId);
                }
            }

            Interlocked.Increment(ref fired);
        };
        return () => Volatile.Read(ref fired) > 0;
    }

    [Fact]
    public void An_icon_is_fetched_once_off_the_calling_thread_and_announced()
    {
        Ui.Run(_ =>
        {
            var png = Png();
            var source = new StubIcons(_ => Value.Ok(png, "stub"));
            using var owner = Window();
            using var cache = new ProcessIconCache(source, owner);
            var loaded = Loaded(cache);

            Assert.Null(cache.TryGet(@"C:\app\a.exe")); // first call: not there yet, never blocks
            Assert.True(Ui.PumpUntil(loaded), "the icon was never announced");

            var icon = cache.TryGet(@"C:\app\a.exe");
            Assert.NotNull(icon);
            Assert.Same(icon, cache.TryGet(@"C:\APP\A.EXE")); // the same file by another spelling is the same entry
            Assert.Equal(1, source.Calls);
        });
    }

    [Fact]
    public void A_file_without_an_icon_is_remembered_and_not_asked_again()
    {
        Ui.Run(_ =>
        {
            var source = new StubIcons(_ => Value.Unsupported<byte[]>("stub", "no icon"));
            using var owner = Window();
            using var cache = new ProcessIconCache(source, owner);
            var loaded = Loaded(cache);

            Assert.Null(cache.TryGet(@"C:\app\none.exe"));
            Assert.True(Ui.PumpUntil(loaded), "the answer was never announced");
            for (var i = 0; i < 5; i++)
            {
                Assert.Null(cache.TryGet(@"C:\app\none.exe"));
            }

            Assert.Equal(1, source.Calls);
            Assert.Equal(1, cache.Count);
        });
    }

    [Fact]
    public void A_transient_failure_is_asked_again_only_after_the_interval()
    {
        Ui.Run(_ =>
        {
            var now = 1_000L;
            var fail = true;
            var png = Png();
            var source = new StubIcons(_ => fail ? Value.Missing<byte[]>(ValueStatus.Timeout, "stub", "slow") : Value.Ok(png, "stub"));
            using var owner = Window();
            using var cache = new ProcessIconCache(source, owner, () => Interlocked.Read(ref now));

            var first = Loaded(cache);
            Assert.Null(cache.TryGet(@"C:\app\slow.exe"));
            Assert.True(Ui.PumpUntil(first), "the failure was never announced");
            Assert.Equal(1, source.Calls);

            // Repaints right after the failure do not hammer the source.
            Assert.Null(cache.TryGet(@"C:\app\slow.exe"));
            Interlocked.Add(ref now, 10_000);
            Assert.Null(cache.TryGet(@"C:\app\slow.exe"));
            Assert.Equal(1, source.Calls);

            // After the interval it asks again, and this time it works.
            fail = false;
            Interlocked.Add(ref now, 40_000);
            var second = Loaded(cache);
            Assert.Null(cache.TryGet(@"C:\app\slow.exe"));
            Assert.True(Ui.PumpUntil(second), "the second answer was never announced");
            Assert.Equal(2, source.Calls);
            Assert.NotNull(cache.TryGet(@"C:\app\slow.exe"));
        });
    }

    [Fact]
    public void Bytes_that_are_not_an_image_count_as_no_icon()
    {
        Ui.Run(_ =>
        {
            var source = new StubIcons(_ => Value.Ok(new byte[] { 1, 2, 3, 4 }, "stub"));
            using var owner = Window();
            using var cache = new ProcessIconCache(source, owner);
            var loaded = Loaded(cache);

            Assert.Null(cache.TryGet(@"C:\app\bad.exe"));
            Assert.True(Ui.PumpUntil(loaded), "the answer was never announced");
            Assert.Null(cache.TryGet(@"C:\app\bad.exe"));
            Assert.Equal(1, source.Calls);
        });
    }

    [Fact]
    public void An_empty_path_asks_nobody()
    {
        var source = new StubIcons(_ => Value.Ok(Png(), "stub"));
        using var owner = new Control();
        using var cache = new ProcessIconCache(source, owner);
        Assert.Null(cache.TryGet(string.Empty));
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public void Dispose_frees_the_images_and_later_answers_are_dropped()
    {
        Ui.Run(_ =>
        {
            var png = Png();
            var source = new StubIcons(_ => Value.Ok(png, "stub"));
            using var owner = Window();
            var cache = new ProcessIconCache(source, owner);
            var loaded = Loaded(cache);
            Assert.Null(cache.TryGet(@"C:\app\a.exe"));
            Assert.True(Ui.PumpUntil(loaded), "the icon was never announced");
            var icon = cache.TryGet(@"C:\app\a.exe");
            Assert.NotNull(icon);

            cache.Dispose();

            Assert.Equal(0, cache.Count);
            Assert.Null(cache.TryGet(@"C:\app\a.exe")); // disposed: nothing is looked up any more
            Assert.Throws<ArgumentException>(() => icon!.Width.ToString()); // GDI+ says the image is gone
        });
    }

    [Fact]
    public void An_answer_whose_post_fails_because_the_window_went_away_does_not_stay_pending_forever()
    {
        Ui.Run(_ =>
        {
            var png = Png();
            var source = new StubIcons(_ => Value.Ok(png, "stub"));
            using var owner = Window();
            var posts = 0;
            using var cache = new ProcessIconCache(source, owner, post: done =>
            {
                if (Interlocked.Increment(ref posts) == 1)
                {
                    throw new InvalidOperationException("the handle went away between the check and the post");
                }

                owner.BeginInvoke(done);
            });
            var loaded = Loaded(cache);

            Assert.Null(cache.TryGet(@"C:\app\a.exe"));
            // The path must leave the pending set after the failed post: only then does a later ask fetch again (the polling here is that later ask).
            Assert.True(Ui.PumpUntil(() =>
            {
                GC.KeepAlive(cache.TryGet(@"C:\app\a.exe"));
                return loaded();
            }, 5000), "the path stayed pending after the failed post: nobody asks again");
            Assert.Equal(2, source.Calls);
            Assert.NotNull(cache.TryGet(@"C:\app\a.exe"));
        });
    }

    [Fact]
    public void An_answer_that_arrives_while_the_owner_has_no_handle_is_dropped_off_the_UI_thread_and_a_later_ask_works()
    {
        Ui.Run(_ =>
        {
            var png = Png();
            using var answerNow = new ManualResetEventSlim(false);
            var source = new StubIcons(_ =>
            {
                answerNow.Wait(TimeSpan.FromSeconds(30)); // short-wait-ok: only a hang guard, the test releases it
                return Value.Ok(png, "stub");
            });
            using var owner = new Control();   // no handle yet
            using var cache = new ProcessIconCache(source, owner);
            var threads = new List<int>();
            var loaded = Loaded(cache, threads);

            Assert.Null(cache.TryGet(@"C:\app\a.exe"));
            answerNow.Set();
            // Without a handle nothing may be applied: not on the pool thread that has the answer, and nowhere else either.
            Assert.False(Ui.PumpUntil(() => loaded() || cache.Count > 0, 500), "the answer was applied although the owner had no handle");

            // The window gets its handle: the same path is asked for again (the dropped answer did not leave it pending) and now arrives on this thread.
            GC.KeepAlive(owner.Handle);
            Assert.True(Ui.PumpUntil(() =>
            {
                GC.KeepAlive(cache.TryGet(@"C:\app\a.exe"));
                return loaded();
            }), "a later ask was never answered");
            lock (threads)
            {
                Assert.All(threads, id => Assert.Equal(Environment.CurrentManagedThreadId, id));
            }

            Assert.NotNull(cache.TryGet(@"C:\app\a.exe"));
        });
    }
}
