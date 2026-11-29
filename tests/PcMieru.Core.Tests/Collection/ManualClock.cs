using System.Diagnostics;
using PcMieru.Core.Collection;

namespace PcMieru.Core.Tests.Collection;

/// <summary>
/// A flag that tests wait on instead of sleeping: whoever changes something a test may be waiting for calls <see cref="Raise"/>, and
/// <see cref="UntilAsync"/> looks at its condition again after each one. The 30 s real-time limit is a safety net for a test that would
/// otherwise hang; it is never what a test measures.
/// </summary>
internal sealed class Pulse
{
    public static readonly TimeSpan SafetyNet = TimeSpan.FromSeconds(30);

    private TaskCompletionSource _next = Fresh();

    public void Raise() => _ = Interlocked.Exchange(ref _next, Fresh()).TrySetResult();

    public async Task UntilAsync(Func<bool> condition, Func<string> what)
    {
        var limit = Stopwatch.StartNew();
        while (true)
        {
            // Taken before the check, so a change between the two is not missed.
            var next = Volatile.Read(ref _next).Task;
            if (condition())
            {
                return;
            }

            var left = SafetyNet - limit.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                throw new TimeoutException("Gave up waiting for " + what());
            }

            try
            {
                await next.WaitAsync(left).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Looked at once more at the top, which then gives up.
            }
        }
    }

    private static TaskCompletionSource Fresh() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// A clock a test moves by hand, with working one-shot timers (Task.Delay, Task.WaitAsync and CancellationTokenSource all run on them).
/// It counts milliseconds, so every timer and every beat lands on a whole number and an assert can say exactly when something happened.
/// Nothing moves it but <see cref="Advance"/> and <see cref="AdvanceToNextTimer"/>: what the code under test does between two beats cannot
/// depend on how fast the machine is. The wall clock follows the same hand.
/// </summary>
internal sealed class ManualClock : TimeProvider
{
    private const long Start = 1_000_000; // a timestamp is never 0 here: the sampler keeps 0 for "never"
    private static readonly DateTimeOffset Epoch = new(2026, 11, 30, 3, 0, 0, TimeSpan.Zero);

    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private long _now = Start;
    private int _created;

    public ManualClock(Pulse? pulse = null) => Pulse = pulse ?? new Pulse();

    /// <summary>Raised whenever the clock moves or a timer is armed, fired or disposed.</summary>
    public Pulse Pulse { get; }

    public override long TimestampFrequency => 1000;

    /// <summary>How far the clock has been moved from where it started.</summary>
    public TimeSpan Elapsed
    {
        get
        {
            lock (_gate)
            {
                return TimeSpan.FromMilliseconds(_now - Start);
            }
        }
    }

    /// <summary>How many timers were ever armed (a timer that was disposed still counts).</summary>
    public int TimersCreated => Volatile.Read(ref _created);

    /// <summary>When each armed timer is due, in milliseconds from the start of the clock, earliest first.</summary>
    public int[] PendingMs
    {
        get
        {
            lock (_gate)
            {
                return [.. _timers.Where(t => t.DueAt is not null).Select(t => (int)(t.DueAt!.Value - Start)).Order()];
            }
        }
    }

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return Epoch.AddMilliseconds(_now - Start);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        _ = Interlocked.Increment(ref _created);
        _ = timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Moves the clock and runs, on this thread and earliest first, the callbacks of the timers that came due.</summary>
    public void Advance(TimeSpan by)
    {
        List<ManualTimer> due;
        lock (_gate)
        {
            _now += Ticks(by);
            due = [.. _timers.Where(t => t.DueAt is { } at && at <= _now).OrderBy(t => t.DueAt)];
            foreach (var timer in due)
            {
                timer.DueAt = null;
            }
        }

        Pulse.Raise();
        foreach (var timer in due)
        {
            timer.Fire();
        }
    }

    /// <summary>Moves the clock to the due time of the earliest armed timer, which fires.</summary>
    public void AdvanceToNextTimer()
    {
        TimeSpan by;
        lock (_gate)
        {
            var next = _timers.Where(t => t.DueAt is not null).Select(t => t.DueAt!.Value).DefaultIfEmpty(-1).Min();
            if (next < 0)
            {
                throw new InvalidOperationException("No timer is armed, so there is nothing to move the clock to.");
            }

            by = TimeSpan.FromMilliseconds(Math.Max(0, next - _now));
        }

        Advance(by);
    }

    // Whole clock ticks (milliseconds) in a span, rounded up, in integer arithmetic.
    private static long Ticks(TimeSpan span) => (span.Ticks + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond;

    private sealed class ManualTimer(ManualClock owner, TimerCallback callback, object? state) : ITimer
    {
        public long? DueAt { get; set; }

        // One-shot: no timer in the code under test repeats, so a period is ignored.
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                if (!owner._timers.Contains(this))
                {
                    owner._timers.Add(this);
                }

                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    DueAt = null;
                }
                else if (dueTime <= TimeSpan.Zero)
                {
                    DueAt = null;
                    ThreadPool.QueueUserWorkItem(_ => Fire());
                }
                else
                {
                    DueAt = owner._now + Ticks(dueTime);
                }
            }

            owner.Pulse.Raise();
            return true;
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (owner._gate)
            {
                _ = owner._timers.Remove(this);
                DueAt = null;
            }

            owner.Pulse.Raise();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// A <see cref="SamplerLoop"/> on a <see cref="ManualClock"/>, with a <see cref="ScriptedSource"/> on the same clock. A test starts the loop and then
/// moves the clock one timer at a time, each time waiting until the loop has done everything it will do at that moment and is parked again:
/// it has taken the expected number of samples and armed exactly the timers expected (its own wait, and a sample's work if one is running).
/// Nothing is slept on and nothing is measured against the machine's clock.
/// </summary>
internal sealed class LoopRig : IDisposable
{
    public LoopRig(TimeSpan? interval = null, TimeSpan? minimized = null, TimeSpan? sampleTakes = null)
    {
        Clock = new ManualClock();
        Source = new ScriptedSource { Clock = Clock, Pulse = Clock.Pulse, Duration = sampleTakes ?? TimeSpan.Zero };
        Control = new TestControl();
        if (interval is { } i)
        {
            Control.Interval = i;
        }

        if (minimized is { } m)
        {
            Control.MinimizedInterval = m;
        }

        Loop = new SamplerLoop(Source, Control, null, SamplerLoop.RecordingPeriod, SamplerLoop.RecordingQueueLength, Clock);
        Loop.Sampled += _ => Clock.Pulse.Raise();
    }

    public ManualClock Clock { get; }

    public ScriptedSource Source { get; }

    public TestControl Control { get; }

    public SamplerLoop Loop { get; }

    public Task UntilAsync(Func<bool> condition, string what) =>
        Clock.Pulse.UntilAsync(condition, () => $"{what} (calls {Source.Calls}, timers armed at [{string.Join(", ", Clock.PendingMs)}] ms, clock at {Clock.Elapsed.TotalMilliseconds} ms)");

    /// <summary>Waits until the source was called exactly <paramref name="calls"/> times and exactly the timers due at <paramref name="pendingMs"/> (ms from the start) are armed.</summary>
    public Task ParkedAsync(int calls, params int[] pendingMs) =>
        UntilAsync(() => Source.Calls == calls && Clock.PendingMs.SequenceEqual(pendingMs.Order()), $"{calls} calls and timers due at [{string.Join(", ", pendingMs)}] ms");

    /// <summary>Moves the clock to the earliest armed timer, then waits until the loop is parked again as <see cref="ParkedAsync"/> says.</summary>
    public async Task StepAsync(int calls, params int[] pendingMs)
    {
        Clock.AdvanceToNextTimer();
        await ParkedAsync(calls, pendingMs);
    }

    public void Dispose() => Loop.Dispose();
}
