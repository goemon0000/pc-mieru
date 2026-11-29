using PcMieru.Checks.Load;
using PcMieru.Core.Hardware.Sensors;
using Xunit;

namespace PcMieru.Checks.Tests.Load;

/// <summary>
/// A clock that moves only when the code under test moves it: a dispatch of <see cref="DutyCompute"/> and a wait of the owner thread. A wait returns
/// at once, so a run of a minute costs no real time and nothing here depends on how fast the machine is. The temperature thread is parked in its
/// first wait until the run ends: it has made its one reading by then, and it cannot see the time jump past the stale limit while the owner races ahead.
/// </summary>
internal sealed class DutyClock : ILoadClock
{
    private const string WatchThread = "PCMieru.GpuWatch";
    private readonly object _gate = new();
    private readonly List<TimeSpan> _waits = [];
    private long _ticks = 1000 * TimeSpan.TicksPerSecond; // not 0: the run's state keeps 0 for "not set"

    /// <summary>Set when the temperature thread has made its first reading and parked.</summary>
    public ManualResetEventSlim WatchParked { get; } = new(false);

    /// <summary>Added to every wait of the owner thread: a timer that sleeps a little longer than asked.</summary>
    public TimeSpan Oversleep { get; init; }

    /// <summary>Called on the owner thread at the start of every wait with its number (1 is the first), before anything happens in it. A test stops the run from here.</summary>
    public Action<int>? BeforeWait { get; set; }

    public long Timestamp => Volatile.Read(ref _ticks);

    /// <summary>The waits the owner thread asked for, the one that was cut short by a stop included.</summary>
    public IReadOnlyList<TimeSpan> Waits
    {
        get
        {
            lock (_gate)
            {
                return [.. _waits];
            }
        }
    }

    public TimeSpan Elapsed(long since) => TimeSpan.FromTicks(Timestamp - since);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

    public bool WaitCancelled(TimeSpan wait, CancellationToken ct)
    {
        if (Thread.CurrentThread.Name == WatchThread)
        {
            WatchParked.Set();
            ct.WaitHandle.WaitOne(); // the end of the run, a stop or a fault wakes it: it never asks the clock for another reading
            return true;
        }

        int n;
        lock (_gate)
        {
            _waits.Add(wait);
            n = _waits.Count;
        }

        BeforeWait?.Invoke(n);
        if (ct.IsCancellationRequested)
        {
            return true;
        }

        Advance(wait + Oversleep);
        return ct.IsCancellationRequested;
    }

    public IDisposable CallAfter(TimeSpan delay, Action callback) => new Nothing();

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>One dispatch of the fake device, on the fake clock.</summary>
internal readonly record struct DutyCall(long Start, long End, uint Iterations);

/// <summary>
/// A device that takes 25 microseconds of the fake clock for every iteration (a calibrated batch is then 30 ms) and answers every read-back
/// correctly. The test decides what a read-back costs and how much a batch varies. Nothing real is touched.
/// </summary>
internal sealed class DutyCompute(DutyClock clock) : IGpuCompute
{
    public static readonly GpuLuid Luid = new(7, 0);

    private const long TicksPerIteration = 250;
    private bool _started;
    private int _measured;
    private int _readBacks;
    private uint _seed;
    private uint _iterations;

    /// <summary>What the read-back with this number (1 is the first) costs. Every batch has one when the test sets VerifyEvery to zero.</summary>
    public Func<int, TimeSpan> ReadBackCost { get; init; } = static _ => TimeSpan.Zero;

    /// <summary>How long the measured batch with this number (0 is the first after calibration) takes, as a multiple of 30 ms.</summary>
    public Func<int, double> Jitter { get; init; } = static _ => 1.0;

    public List<DutyCall> Calls { get; } = [];

    /// <summary>The temperature thread did not park within the safety net: the run is not the one the test describes.</summary>
    public bool GateTimedOut { get; private set; }

    public int Elements => 1 << 20;

    public GpuDeviceIdentity Identity => new(Luid, false, "fake");

    public GpuCallResult Dispatch(uint seed, uint iters, TimeSpan deadline)
    {
        if (!_started)
        {
            // No time passes before the temperature thread has made its reading, so that it cannot find the last valid one too old.
            _started = true;
            GateTimedOut = !clock.WatchParked.Wait(TimeSpan.FromSeconds(30));
        }

        var start = clock.Timestamp;
        var scale = iters >= 1000 ? Jitter(_measured++) : 1.0; // calibration dispatches 64, 128 and 256 iterations
        clock.Advance(TimeSpan.FromTicks((long)(iters * TicksPerIteration * scale)));
        Calls.Add(new DutyCall(start, clock.Timestamp, iters));
        _seed = seed;
        _iterations = iters;
        return GpuCallResult.Success("Dispatch");
    }

    public GpuCallResult ReadBack(int count, TimeSpan deadline, out uint[] values)
    {
        clock.Advance(ReadBackCost(++_readBacks));
        values = new uint[count];
        for (uint i = 0; i < values.Length; i++)
        {
            values[i] = D3D11Compute.Reference(i, _seed, _iterations);
        }

        return GpuCallResult.Success("ReadBack");
    }

    public void Dispose()
    {
    }
}

internal sealed class ConstantTemperature : IGpuTemperatureSource
{
    public GpuTemperatureSample Read() => GpuTemperatureSample.Of(50);
}

internal sealed class DutySession(DutyCompute compute) : IGpuSession
{
    public IGpuTemperatureSource? OpenTemperature(GpuLoadTarget target) => new ConstantTemperature();

    public GpuTargetResult Verify(GpuLoadTarget target) => GpuTargetResult.Of(target);

    public GpuComputeCreation CreateCompute(GpuLoadTarget target, int groups, ComLedger ledger) => new(compute, null, string.Empty);
}

/// <summary>
/// The share of the measured time that is spent inside a dispatch call (<see cref="GpuLoadResult.Duty"/>) comes to the duty that was asked for
/// (DESIGN-D 3.3). The device and the clock are fakes, the clock moves only by the work and the waits of the run, so the numbers are exact: nothing
/// here depends on the speed of the machine. The rest after a batch used to be worked out from that batch alone (took x (1 - duty) / duty), so
/// whatever else took time between two batches (the answer check, the timer's overshoot) was idle time the rest did not make up for.
/// </summary>
public sealed class GpuLoadDutyTests
{
    private static GpuLoadTarget Target() => new("fake", DutyCompute.Luid, new GpuPciLocation(0, 0, 0), new NvmlHandle(IntPtr.Zero, 0), "fake", "test");

    // Every batch is checked (VerifyEvery 0). The limits are long on the fake clock: a call that takes a second of it is not a call that never returns.
    private static GpuLoadOptions Options(double seconds, double duty = 0.75) => new(TimeSpan.FromSeconds(seconds))
    {
        Groups = 16,
        VerifyEvery = TimeSpan.Zero,
        VerifyCount = 8,
        Duty = duty,
        Limits = new GpuLimits(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(250)),
    };

    private static GpuLoadResult Run(DutyCompute compute, DutyClock clock, GpuLoadOptions options, CancellationToken stop = default)
    {
        var result = new GpuLoadTest(new DutySession(compute), clock, new GpuRetryLatch()).Run(Target(), options, stop);
        Assert.False(compute.GateTimedOut, "the temperature thread never parked: the run is not the one the test describes");
        Assert.Equal(GpuStartRefusal.None, result.Refusal);
        Assert.True(result.EndConfirmed);
        Assert.InRange(result.Iterations, 1199u, 1200u); // the fake's own arithmetic: 30 ms batches
        return result;
    }

    /// <summary>One measured batch: the busy seconds up to its end, the seconds from the start of the measuring to its end, and its own length.</summary>
    private readonly record struct Batch(double Busy, double Elapsed, double Took);

    // The measured batches are the dispatches with the final iteration count; the end of the dispatch before the first of them is where the measuring began.
    private static List<Batch> Measured(DutyCompute compute, GpuLoadResult result)
    {
        var calls = compute.Calls;
        var first = calls.FindIndex(c => c.Iterations == result.Iterations);
        Assert.True(first > 0, "calibration made at least one dispatch before the first measured batch");
        var from = calls[first - 1].End;
        var batches = new List<Batch>();
        var busy = 0.0;
        for (var i = first; i < calls.Count; i++)
        {
            var took = TimeSpan.FromTicks(calls[i].End - calls[i].Start).TotalSeconds;
            busy += took;
            batches.Add(new Batch(busy, TimeSpan.FromTicks(calls[i].End - from).TotalSeconds, took));
        }

        // The log of the fake and the run's own totals say the same, or this test is not looking at what it says it is.
        Assert.Equal(batches[^1].Busy / batches[^1].Elapsed, result.Duty, 6);
        return batches;
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(0.9)]
    public void With_a_check_after_every_batch_and_a_timer_that_oversleeps_the_duty_comes_to_what_was_asked(double duty)
    {
        // Between two batches: a 3 ms check and 1 ms of oversleep in every wait. The rest worked out from the batch alone gave 30 / (30 + 3 + 10 + 1) = 0.68 at 0.75.
        var clock = new DutyClock { Oversleep = TimeSpan.FromMilliseconds(1) };
        var compute = new DutyCompute(clock) { ReadBackCost = static _ => TimeSpan.FromMilliseconds(3) };

        var result = Run(compute, clock, Options(20, duty));

        Assert.Equal(GpuRunEnd.Completed, result.End);
        Assert.True(result.Batches > 100);
        Assert.InRange(result.Duty, duty - 0.02, duty + 0.02);
        Measured(compute, result);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(0.9)]
    public void At_no_batch_is_the_measured_duty_over_the_duty_by_more_than_the_batch_that_has_just_ended(double duty)
    {
        // Batches of 18 to 42 ms and checks of 0 to 2 ms, in a fixed order that has no pattern the rest could lean on.
        var clock = new DutyClock { Oversleep = TimeSpan.FromMilliseconds(2) };
        var compute = new DutyCompute(clock)
        {
            Jitter = static n => 0.6 + 0.8 * ((n * 7) % 10) / 9.0,
            ReadBackCost = static n => TimeSpan.FromMilliseconds(n % 3),
        };

        var result = Run(compute, clock, Options(20, duty));

        Assert.Equal(GpuRunEnd.Completed, result.End);
        var batches = Measured(compute, result);
        Assert.True(batches.Count > 100);
        for (var k = 0; k < batches.Count; k++)
        {
            // The batches before this one had the run's whole time to themselves up to the end of the last rest, so only this batch can be over: busy <= duty x elapsed + (1 - duty) x took.
            var b = batches[k];
            Assert.True(b.Busy <= duty * b.Elapsed + (1 - duty) * b.Took + 1e-6, $"batch {k}: busy {b.Busy:0.0000} s of {b.Elapsed:0.0000} s is a duty of {b.Busy / b.Elapsed:0.0000}, over {duty}");
        }

        Assert.InRange(result.Duty, duty - 0.02, duty + 0.005);
    }

    [Fact]
    public void When_the_time_between_batches_alone_is_longer_than_the_rest_there_is_no_wait_and_the_run_still_ends_on_time()
    {
        // A 20 ms check after every 30 ms batch: the run is behind a duty of 0.75 from the first batch on and has nothing to wait for.
        var clock = new DutyClock();
        var compute = new DutyCompute(clock) { ReadBackCost = static _ => TimeSpan.FromMilliseconds(20) };

        var result = Run(compute, clock, Options(10));

        Assert.Equal(GpuRunEnd.Completed, result.End);
        Assert.Empty(clock.Waits);
        Assert.InRange(result.RunSeconds, 10.0, 10.15);
        Assert.InRange(result.Duty, 0.59, 0.62); // 30 ms of 50: the best it can do, and under the duty
        Assert.True(result.Batches > 100);
    }

    [Fact]
    public void A_stop_that_comes_during_a_rest_ends_it_at_once_and_no_batch_follows()
    {
        using var cts = new CancellationTokenSource();
        var clock = new DutyClock();
        var compute = new DutyCompute(clock) { ReadBackCost = static _ => TimeSpan.FromMilliseconds(1) };
        var timeAtStop = 0L;
        var callsAtStop = -1;
        clock.BeforeWait = n =>
        {
            if (n == 5)
            {
                timeAtStop = clock.Timestamp;
                callsAtStop = compute.Calls.Count;
                cts.Cancel(); // on the owner thread, inside the wait: the stop token is cancelled when this returns
            }
        };

        var result = Run(compute, clock, Options(60), cts.Token);

        Assert.Equal(GpuRunEnd.UserStopped, result.End);
        Assert.Equal(5, clock.Waits.Count);
        Assert.True(clock.Waits[4] >= TimeSpan.FromMilliseconds(5), "the wait that was cut short was a real rest");
        Assert.Equal(timeAtStop, clock.Timestamp); // the rest did not run its length
        Assert.Equal(TimeSpan.Zero, result.StopTook);
        Assert.Equal(callsAtStop, compute.Calls.Count); // and nothing was dispatched after it
    }

    [Fact]
    public void A_stall_is_made_up_only_in_part_so_that_the_batches_do_not_run_for_long_with_no_rest_at_all()
    {
        // The 100th check takes a whole second. Paid back in full that is three seconds of batches one after the other (100); the run pays back 0.25 s of it (about 28 batches).
        var clock = new DutyClock();
        var compute = new DutyCompute(clock) { ReadBackCost = static n => n == 100 ? TimeSpan.FromSeconds(1) : TimeSpan.FromMilliseconds(1) };
        var dispatchesAtWait = new List<int>();
        clock.BeforeWait = _ => dispatchesAtWait.Add(compute.Calls.Count);

        var result = Run(compute, clock, Options(30));

        Assert.Equal(GpuRunEnd.Completed, result.End);
        var longest = 0;
        for (var i = 1; i < dispatchesAtWait.Count; i++)
        {
            longest = Math.Max(longest, dispatchesAtWait[i] - dispatchesAtWait[i - 1]);
        }

        Assert.InRange(longest, 15, 35);
        Assert.InRange(result.Duty, 0.71, 0.76); // under 0.75 by the time that was let go, a little over 0.7 s of 30
    }
}
