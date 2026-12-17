namespace PcMieru.SensorHost;

// The state the GPU sampler shares between the frame loop and a detail-read worker that outlived its wait (Program.cs: after DetailWaitMs the loop
// goes on while the worker may still be inside the vendor library, and comes back later). Both threads reach these two caches, so each guards
// its own state with a lock. These cache locks are NEVER held across a vendor call: a worker hung in NVML/DXGI must not be able to stop the frame loop
// by holding it. NVML is documented as thread-safe (NVML API Reference, introduction: "NVML is thread-safe so it is safe to make simultaneous NVML calls from multiple threads"), so its calls
// run unguarded; ADLX is documented nowhere as safe from two threads, so every ADLX read goes through a VendorCallGate (one thread in the library at a time, a bounded wait for the turn).

/// <summary>The GPU slot map, rebuilt at most once per lifetime. The list a caller gets is never changed afterwards (a rebuild swaps in a new one).</summary>
internal sealed class SlotMapCache<T>
{
    private readonly object _gate = new();
    private List<T>? _slots;
    private long _builtAt;

    public List<T> Get(long now, long lifetimeMs, Func<List<T>> build)
    {
        lock (_gate)
        {
            if (_slots is not null && now - _builtAt <= lifetimeMs)
            {
                return _slots;
            }
        }

        // Outside the lock: the build calls the vendor libraries. Two threads may both build; the one that started later is kept and both lists are complete.
        var built = build();
        lock (_gate)
        {
            // A build that started earlier than the one already kept (a stuck worker coming back late) does not replace it.
            if (_slots is null || now >= _builtAt)
            {
                _slots = built;
                _builtAt = now;
            }

            return _slots;
        }
    }
}

/// <summary>Values that do not change while the driver is loaded: kept per GPU index once read in full, read again while a read is still unsettled.</summary>
internal sealed class SettledCache<T>
{
    private readonly object _gate = new();
    private readonly Dictionary<int, T> _values = [];

    public T GetOrRead(int index, Func<T> read, Func<T, bool> settled)
    {
        lock (_gate)
        {
            if (_values.TryGetValue(index, out var cached))
            {
                return cached;
            }
        }

        var value = read();
        if (settled(value))
        {
            lock (_gate)
            {
                _values[index] = value;
            }
        }

        return value;
    }
}

/// <summary>
/// Lets one thread at a time into a vendor library (in use for ADLX only; NVML and IGCL have no gate) whose documentation does not promise that calls from two threads are safe (ADLX: AMD's ADLX manual says nothing about threads; NVML says it is thread-safe and
/// needs no gate). A caller that cannot get in within <paramref name="waitMs"/> (the thread in there is stuck, or slow) is told so and goes on: the gate is the ONLY lock held across a vendor call, nothing else is
/// taken inside it or while waiting for it, and the wait is bounded, so a worker hung inside the library cannot hold the frame loop.
/// </summary>
internal sealed class VendorCallGate
{
    private readonly object _gate = new();
    private long _refusals;

    /// <summary>How many callers were turned away so far (never goes down).</summary>
    public long Refusals => Interlocked.Read(ref _refusals);

    public bool TryRun<T>(int waitMs, Func<T> call, out T result)
    {
        if (!Monitor.TryEnter(_gate, waitMs))
        {
            Interlocked.Increment(ref _refusals);
            result = default!;
            return false;
        }

        try
        {
            result = call();
            return true;
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }
}

/// <summary>
/// Tells the frame loop when to give up on ADLX when a detail worker is stuck in it (the only library behind a gate). After the worker did not come back (detailHung) every frame's
/// reads of ADLX are turned away at the <see cref="VendorCallGate"/>, so frames keep coming (all values failed) and the parent's watchdog, which only
/// looks for silence, never replaces this process. Before the gate existed the frame side blocked in the same call and the watchdog replaced the host after
/// six seconds; this restores that way back: after <see cref="Limit"/> frames in a row that were turned away the loop ends the process, and the parent starts a
/// new one and does not ask it for the same detail again (SensorHostClient: circuit breaker), so the new one does not meet the same hang.
/// 3 frames: the frame in which the worker was started (N) waits DetailWaitMs (2.5 s) for it and then writes itself without a refusal (its reads came before the worker started).
/// That frame ran late, so the loop does not sleep but restarts its cadence from now (Program.cs: next = now): frame N+1 starts at once and is the first turned-away frame (each
/// turned-away read costs at most the gate's 100 ms wait), then the loop sleeps one period before N+2 and again before N+3, which is the third and ends the process. That is
/// about 2.6 s + 2 periods after the worker started: about 4.6 s at a period of 1 s, about 6.6 s at 2 s, the same order as the parent's six seconds of silence. A limit of
/// 1 or 2 would end the process on a worker that merely comes back a little late (one or two turned-away frames), for nothing, and each such end switches that GPU's
/// detail off for the rest of the app's life.
/// Only the ADLX gate is counted (see <see cref="VendorCallGate"/>: NVML and IGCL have no gate, so no refusals); a detail read that hangs inside NVML is caught only by the old
/// six seconds of silence in the parent's watchdog.
/// </summary>
internal sealed class StuckFrameWatch(int limit)
{
    public const int DefaultLimit = 3;

    private long _seenRefusals;
    private int _streak;

    public int Limit { get; } = limit;

    /// <summary>Called once per frame, after the frame's reads. True when the process should end now.</summary>
    public bool EndOfFrame(bool detailHung, long refusalsSoFar)
    {
        var turnedAway = refusalsSoFar > _seenRefusals;
        _seenRefusals = refusalsSoFar;
        _streak = detailHung && turnedAway ? _streak + 1 : 0;
        return _streak >= Limit;
    }
}
