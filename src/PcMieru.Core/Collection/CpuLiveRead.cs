using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("PCMieru")]

namespace PcMieru.Core.Collection;

// One worker writes the active native call and records whether any call missed its deadline.
// The UI observes the deadline while the call is in flight, including during navigation.
internal sealed class CpuLiveRead(Func<long> now)
{
    private static readonly long Duration = (long)CpuLiveSession.Period.TotalMilliseconds;
    private const long Idle = long.MinValue;
    private readonly Func<long> _now = now;
    private long _started = Idle;
    private volatile bool _expired;

    public long? ActiveDeadline
    {
        get
        {
            var started = Volatile.Read(ref _started);
            return started == Idle ? null : started + Duration;
        }
    }

    public bool Expired => _expired;

    public void Reset() => _expired = false;

    internal static T Call<T>(CpuLiveRead? read, CancellationToken token, Func<T> call)
    {
        using var operation = Begin(read, token);
        return call();
    }

    internal static Scope Begin(CpuLiveRead? read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (read is not null)
        {
            if (read.Expired)
            {
                throw new TimeoutException();
            }

            var started = read._now();
            Volatile.Write(ref read._started, started);
            return new Scope(read, started + Duration);
        }

        return default;
    }

    internal readonly struct Scope(CpuLiveRead read, long deadline) : IDisposable
    {
        public void Dispose()
        {
            if (read is not null)
            {
                read._expired = read._now() >= deadline;
                Volatile.Write(ref read._started, Idle);
            }
        }
    }
}
