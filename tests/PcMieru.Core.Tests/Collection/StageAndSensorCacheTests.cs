using System.Diagnostics;
using PcMieru.Core.Collection;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Core.Tests.Collection;

public sealed class GuardedStageTests
{
    // Real-time waits here are hang guards: a test that waits that long has failed, it is never what a test measures.
    private static async Task<bool> WaitUntil(Func<bool> condition, int milliseconds = 30_000)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.ElapsedMilliseconds > milliseconds)
            {
                return false;
            }

            await Task.Delay(10);
        }

        return true;
    }

    // The call runs on a thread of its own: a thread pool that other tests have kept busy must not decide when it starts (the join
    // limit is the thing under test in some of these tests, so the start must not eat into it).
    private static GuardedStage<string> OnOwnThread() =>
        new(run: static work => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));

    [Fact]
    public void A_call_that_returns_in_time_gives_its_result()
    {
        var stage = OnOwnThread();

        Assert.True(stage.Start(static () => "done"));
        Assert.True(stage.TryJoin(Pulse.SafetyNet, out var result, out var failure, out _)); // a hang guard: nothing here measures how long the call takes

        Assert.Equal("done", result);
        Assert.Null(failure);
    }

    [Fact]
    public void A_given_run_hook_decides_where_the_call_starts_and_the_default_still_uses_the_pool()
    {
        var hooked = 0;
        var viaHook = new GuardedStage<string>(run: work =>
        {
            Interlocked.Increment(ref hooked);
            return Task.FromResult(work()); // runs on the calling thread: no pool involved at all
        });
        var callerThread = Environment.CurrentManagedThreadId;
        var ranOn = -1;

        Assert.True(viaHook.Start(() =>
        {
            ranOn = Environment.CurrentManagedThreadId;
            return "hooked";
        }));
        Assert.True(viaHook.TryJoin(Pulse.SafetyNet, out var hookedResult, out _, out _));
        Assert.Equal("hooked", hookedResult);
        Assert.Equal(1, hooked);
        Assert.Equal(callerThread, ranOn);

        var plain = new GuardedStage<string>();
        var onPool = false;
        Assert.True(plain.Start(() =>
        {
            onPool = Thread.CurrentThread.IsThreadPoolThread;
            return "pooled";
        }));
        Assert.True(plain.TryJoin(Pulse.SafetyNet, out var plainResult, out _, out _));
        Assert.Equal("pooled", plainResult);
        Assert.True(onPool);
    }

    [Fact]
    public void Joining_with_nothing_started_fails_with_a_reason()
    {
        var stage = new GuardedStage<string>();

        Assert.False(stage.TryJoin(TimeSpan.FromMilliseconds(10), out var result, out var failure, out var status));

        Assert.Null(result);
        Assert.Equal("no call was started", failure);
        Assert.Equal(ValueStatus.Error, status);
    }

    [Fact]
    public void An_exception_is_a_failure_with_the_exception_named_and_not_a_throw()
    {
        var stage = OnOwnThread();
        _ = stage.Start(static () => throw new InvalidOperationException("boom"));

        Assert.False(stage.TryJoin(Pulse.SafetyNet, out var result, out var failure, out var status));

        Assert.Null(result);
        Assert.Equal("InvalidOperationException: boom", failure);
        Assert.Equal(ValueStatus.Error, status);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("ru-RU")]
    public void The_timeout_text_writes_a_fractional_wait_the_same_under_every_region(string region)
    {
        // 12-17 audit (3): the wait was formatted with the region of the PC ("1,5 s" on de-DE); the text goes into reports and logs.
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(region);
            var stage = new GuardedStage<string>(wait: static (_, _) => false);
            Assert.True(stage.Start(static () => "x"));
            Assert.False(stage.TryJoin(TimeSpan.FromSeconds(1.5), out _, out var failure, out var status));
            Assert.Equal(ValueStatus.Timeout, status);
            Assert.Equal("did not answer within 1.5 s", failure);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void Duration_text_is_invariant_for_a_wait_and_for_a_countdown(string region)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(region);
            Assert.Equal("1.5", DurationText.Seconds(TimeSpan.FromSeconds(1.5)));
            Assert.Equal("3", DurationText.Seconds(TimeSpan.FromSeconds(3)));
            Assert.Equal("0.3", DurationText.Seconds(TimeSpan.FromMilliseconds(300)));
            Assert.Equal("2", DurationText.WholeSecondsUp(1.2));
            Assert.Equal("0", DurationText.WholeSecondsUp(0));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public async Task A_stuck_call_times_out_and_blocks_a_second_call_until_it_finishes()
    {
        using var release = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var stage = OnOwnThread();
        var started = 0;
        Assert.True(stage.Start(() =>
        {
            Interlocked.Increment(ref started);
            entered.Set();
            release.Wait();
            return "late";
        }));
        Assert.True(entered.Wait(Pulse.SafetyNet), "the call never started"); // the wait below is then on a call that is surely stuck

        Assert.False(stage.TryJoin(TimeSpan.FromMilliseconds(80), out _, out var failure, out var status)); // nothing but release lets the call return
        Assert.Equal(ValueStatus.Timeout, status);
        Assert.Contains("did not answer", failure);
        Assert.True(stage.IsBusy);

        // The next tick must not start a second call into the same sampler, and must not wait on the stuck one either.
        Assert.False(stage.Start(static () => "second"));
        // A skipped stage fails at once: with a day to wait, the only way back before the hang guard is not to wait at all.
        var skipped = Task.Run(() =>
        {
            var ok = stage.TryJoin(TimeSpan.FromDays(1), out _, out var why, out var how);
            return (ok, why, how);
        });
        var (joined, again, againStatus) = await skipped.WaitAsync(Pulse.SafetyNet);
        Assert.False(joined);
        Assert.Equal(GuardedStage<string>.StillRunning, again);
        Assert.Equal(ValueStatus.Timeout, againStatus);
        Assert.Equal(1, Volatile.Read(ref started));

        release.Set();
        Assert.True(await WaitUntil(() => !stage.IsBusy));

        Assert.True(stage.Start(static () => "third"));
        Assert.True(stage.TryJoin(Pulse.SafetyNet, out var third, out _, out _));
        Assert.Equal("third", third);
    }

    [Fact]
    public async Task A_call_that_fails_after_its_tick_gave_up_does_not_surface_as_an_unobserved_exception()
    {
        var unobserved = 0;

        // Only this test's own exception counts: other tests in the process may leave unrelated ones around.
        void Handler(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.InnerExceptions.Any(static x => x.Message == "after the tick left"))
            {
                Interlocked.Increment(ref unobserved);
            }
        }

        TaskScheduler.UnobservedTaskException += Handler;
        try
        {
            using var release = new ManualResetEventSlim(false);
            var stage = OnOwnThread();
            _ = stage.Start(() =>
            {
                release.Wait();
                throw new InvalidOperationException("after the tick left");
            });
            Assert.False(stage.TryJoin(TimeSpan.FromMilliseconds(30), out _, out _, out _));

            release.Set();
            Assert.True(await WaitUntil(() => !stage.IsBusy));
            await Task.Delay(50);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.Equal(0, Volatile.Read(ref unobserved));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Handler;
        }
    }
}

public sealed class GpuSensorCacheTests
{
    private sealed class FakeSensors(Func<CancellationToken, Task<Value<IReadOnlyList<GpuSensorReading>>>> read) : ISensorClient
    {
        public int Calls;

        public Task<Value<IReadOnlyList<GpuSensorReading>>> ReadGpuAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return read(ct);
        }

        public void Dispose()
        {
        }
    }

    private static GpuSensorReading Reading() => new(
        "luid_0x00000000_0x000166ca",
        "NVIDIA GeForce RTX 5070",
        Value.Ok(61.0, "NVML"),
        Value.Ok(90.0, "NVML"),
        Value.Ok(250.0, "NVML"),
        Value.Ok(35.0, "NVML"),
        Value.Ok(2400.0, "NVML"));

    private static Task<Value<IReadOnlyList<GpuSensorReading>>> Ok() =>
        Task.FromResult(Value.Ok<IReadOnlyList<GpuSensorReading>>([Reading()], "SensorHost"));

    private static async Task<Value<IReadOnlyList<GpuSensorReading>>> Settled(GpuSensorCache cache)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var now = cache.Current();
            if (now.Status != ValueStatus.NotCollected || deadline.ElapsedMilliseconds > 30_000) // a hang guard, not a measurement
            {
                return now;
            }

            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task The_first_call_never_waits_and_says_nothing_was_read_yet()
    {
        using var client = new FakeSensors(static _ => new TaskCompletionSource<Value<IReadOnlyList<GpuSensorReading>>>().Task);
        var cache = new GpuSensorCache(() => client);

        // The client never answers, so the only way this call comes back before the hang guard is by not waiting for it.
        var first = await Task.Run(cache.Current).WaitAsync(Pulse.SafetyNet);

        Assert.Equal(ValueStatus.NotCollected, first.Status);
        Assert.True(await WaitUntilCalled(client), "the refresh never reached the stuck client"); // it was really asked, and is still stuck
    }

    private static async Task<bool> WaitUntilCalled(FakeSensors client)
    {
        var deadline = Stopwatch.StartNew();
        while (Volatile.Read(ref client.Calls) == 0)
        {
            if (deadline.ElapsedMilliseconds > 30_000)
            {
                return false;
            }

            await Task.Delay(10);
        }

        return true;
    }

    [Fact]
    public async Task A_good_answer_is_served_from_the_next_call()
    {
        using var client = new FakeSensors(static _ => Ok());
        // A clock that stands still: the refresh interval never elapses while Settled polls, so "one read" does not depend on how
        // fast the machine gets the first answer back (on a loaded runner two seconds can pass, and a second read then is correct).
        var cache = new GpuSensorCache(() => client, static () => 1_000_000);

        var settled = await Settled(cache);

        Assert.True(settled.IsOk);
        Assert.Equal(61.0, Assert.Single(settled.Data!).TemperatureC.Data);
        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task Calls_inside_the_refresh_interval_do_not_start_more_reads()
    {
        using var client = new FakeSensors(static _ => Ok());
        var cache = new GpuSensorCache(() => client, static () => 1_000_000); // a clock that stands still: no time ever passes inside the interval
        _ = await Settled(cache);

        for (var i = 0; i < 20; i++)
        {
            _ = cache.Current();
        }

        await Task.Delay(100);
        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task No_registered_client_is_unsupported_with_a_reason()
    {
        var cache = new GpuSensorCache(static () => null);

        var settled = await Settled(cache);

        Assert.Equal(ValueStatus.Unsupported, settled.Status);
        Assert.Contains("no sensor client", settled.Detail);
    }

    [Fact]
    public async Task A_resolver_that_throws_is_an_error_with_the_exception_named()
    {
        var cache = new GpuSensorCache(static () => throw new InvalidOperationException("registry is not ready"));

        var settled = await Settled(cache);

        Assert.Equal(ValueStatus.Error, settled.Status);
        Assert.Contains("InvalidOperationException", settled.Detail);
        Assert.Contains("registry is not ready", settled.Detail);
    }

    [Fact]
    public async Task A_client_that_throws_is_an_error_and_one_that_is_cancelled_is_a_timeout()
    {
        using var broken = new FakeSensors(static _ => throw new IOException("pipe closed"));
        var errorCache = new GpuSensorCache(() => broken);
        var error = await Settled(errorCache);
        Assert.Equal(ValueStatus.Error, error.Status);
        Assert.Contains("pipe closed", error.Detail);

        using var cancelled = new FakeSensors(static _ => throw new OperationCanceledException());
        var timeoutCache = new GpuSensorCache(() => cancelled);
        var timeout = await Settled(timeoutCache);
        Assert.Equal(ValueStatus.Timeout, timeout.Status);
    }

    [Fact]
    public async Task The_clients_own_failed_answer_is_kept_as_it_is()
    {
        using var client = new FakeSensors(static _ =>
            Task.FromResult(Value.Unsupported<IReadOnlyList<GpuSensorReading>>("SensorHost", "no vendor library found")));
        var cache = new GpuSensorCache(() => client);

        var settled = await Settled(cache);

        Assert.Equal(ValueStatus.Unsupported, settled.Status);
        Assert.Equal("no vendor library found", settled.Detail);
    }

    [Fact]
    public async Task Clear_goes_back_to_not_read_yet_at_once()
    {
        using var client = new FakeSensors(static _ => Ok());
        var cache = new GpuSensorCache(() => client);
        Assert.True((await Settled(cache)).IsOk);

        cache.Clear();
        var after = cache.Current();

        Assert.Equal(ValueStatus.NotCollected, after.Status);
    }
}
