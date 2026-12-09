using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("PCMieru")]

namespace PcMieru.Core.Collection;

internal static class CpuLiveDeadline
{
    // A missing event is adjudicated only once the deadline has passed.
    public static ValueStatus? Decide(long? deadline, long? eventAt, ValueStatus result, bool cancelled)
    {
        if (cancelled)
        {
            return null;
        }

        return deadline is long due && (eventAt is null || eventAt.Value > due)
            ? ValueStatus.Timeout : result;
    }

    public static long Check(long? deadline, long? eventAt, long now, long next, Action expire)
    {
        if (deadline is long due && eventAt is null && now <= due)
        {
            return Math.Min(next, due + 1);
        }

        if (Decide(deadline, eventAt, ValueStatus.NotCollected, cancelled: false) == ValueStatus.Timeout)
        {
            expire();
        }

        return next;
    }
}

// Native returns and slot releases are published by the worker. The gate protects
// the timestamps and lets a waiter bind to a native deadline even between UI ticks.
internal sealed class CpuLiveRead(Func<long> now)
{
    private static readonly long Duration = (long)CpuLiveSession.Period.TotalMilliseconds;
    private readonly object _gate = new();
    private long? _deadline;
    private long? _returnedAt;
    private long? _releasedAt;
    private List<SlotWait>? _waitingForNativeStart;

    public long? ActiveDeadline
    {
        get
        {
            lock (_gate)
            {
                return _returnedAt is null ? _deadline : null;
            }
        }
    }

    public bool Expired
    {
        get
        {
            lock (_gate)
            {
                return _returnedAt is not null
                    && CpuLiveDeadline.Decide(_deadline, _returnedAt, ValueStatus.Ok, cancelled: false) == ValueStatus.Timeout;
            }
        }
    }

    public ValueStatus? Result(ValueStatus result, bool cancelled)
    {
        lock (_gate)
        {
            return CpuLiveDeadline.Decide(_deadline, _returnedAt, result, cancelled);
        }
    }

    public long Check(long now, long next, Action expire)
    {
        long? deadline;
        long? returnedAt;
        lock (_gate)
        {
            (deadline, returnedAt) = (_deadline, _returnedAt);
        }

        return CpuLiveDeadline.Check(deadline, returnedAt, now, next, expire);
    }

    public void Reset()
    {
        lock (_gate)
        {
            _deadline = null;
            _returnedAt = null;
        }
    }

    public SlotWait WaitForSlot(long started)
    {
        lock (_gate)
        {
            var wait = new SlotWait(this, started + Duration);
            if (_deadline is long deadline && _returnedAt is null)
            {
                wait.Start(deadline);
            }
            else if (_releasedAt is null)
            {
                // A reserved slot may still be starting. Cleanup by itself has no deadline.
                (_waitingForNativeStart ??= []).Add(wait);
            }

            return wait;
        }
    }

    public void ReleaseSlot(ref CpuLiveRead? slot)
    {
        lock (_gate)
        {
            _releasedAt = now();
            _waitingForNativeStart = null;
            Volatile.Write(ref slot, null);
        }
    }

    internal sealed class SlotWait(CpuLiveRead owner, long earliestDeadline) : IDisposable
    {
        private long? _deadline;

        public void Start(long nativeDeadline) => _deadline = Math.Max(earliestDeadline, nativeDeadline);

        public long Check(long now, long next, Action expire)
        {
            long? deadline;
            long? releasedAt;
            lock (owner._gate)
            {
                (deadline, releasedAt) = (_deadline, owner._releasedAt);
            }

            return CpuLiveDeadline.Check(deadline, releasedAt, now, next, expire);
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._waitingForNativeStart?.Remove(this);
            }
        }
    }

    internal static T Call<T>(CpuLiveRead? read, CancellationToken token, Func<T> call)
    {
        using var operation = Begin(read, token);
        return call();
    }

    internal static Scope Begin(CpuLiveRead? read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (read is null)
        {
            return default;
        }

        if (read.Expired)
        {
            throw new TimeoutException();
        }

        lock (read._gate)
        {
            var deadline = read.Now() + Duration;
            read._deadline = deadline;
            read._returnedAt = null;
            if (read._waitingForNativeStart is { } waiting)
            {
                foreach (var wait in waiting)
                {
                    wait.Start(deadline);
                }

                read._waitingForNativeStart = null;
            }
        }

        return new Scope(read);
    }

    private long Now() => now();

    internal readonly struct Scope(CpuLiveRead read) : IDisposable
    {
        public void Dispose()
        {
            if (read is not null)
            {
                lock (read._gate)
                {
                    read._returnedAt = read.Now();
                }
            }
        }
    }
}
