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
/// Lets one thread at a time into a vendor library whose documentation does not promise that calls from two threads are safe (ADLX: AMD's ADLX manual says nothing about threads; NVML says it is thread-safe and
/// needs no gate). A caller that cannot get in within <paramref name="waitMs"/> (the thread in there is stuck, or slow) is told so and goes on: the gate is the ONLY lock held across a vendor call, nothing else is
/// taken inside it or while waiting for it, and the wait is bounded, so a worker hung inside the library cannot hold the frame loop.
/// </summary>
internal sealed class VendorCallGate
{
    private readonly object _gate = new();

    public bool TryRun<T>(int waitMs, Func<T> call, out T result)
    {
        if (!Monitor.TryEnter(_gate, waitMs))
        {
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
