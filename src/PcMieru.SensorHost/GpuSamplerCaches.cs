namespace PcMieru.SensorHost;

// The state the GPU sampler shares between the frame loop and a detail-read worker that outlived its wait (Program.cs: after DetailWaitMs the loop
// goes on while the worker may still be inside the vendor library, and comes back later). Both threads reach these two caches, so each guards
// its own state with a lock. The lock is NEVER held across a vendor call: a worker hung in NVML/DXGI must not be able to stop the frame loop
// by holding it.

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

        // Outside the lock: the build calls the vendor libraries. Two threads may both build; the later swap wins and both lists are complete.
        var built = build();
        lock (_gate)
        {
            _slots = built;
            _builtAt = now;
            return built;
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
