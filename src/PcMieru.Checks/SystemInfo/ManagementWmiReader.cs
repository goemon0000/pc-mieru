using System.Management;
using System.Runtime.InteropServices;

namespace PcMieru.Checks.SystemInfo;

/// <summary>
/// The real WMI reader: the whole question (connect, execute, enumerate, map every row) runs on a worker thread of the WMI lane, and
/// the caller waits for it only until the deadline, on the monotonic clock. The executor is also given the time that is left as the
/// per-Next timeout of the enumeration (the connect has no timeout of its own, see <see cref="ManagementWmiExecutor"/>), so a call that
/// honours it comes back by itself; a call that does not (or a connect that waits for WMI's own maximum, about two minutes) is left on
/// its thread, holds its SLOT until it returns, and its late rows are dropped. The caller is never held by it.
/// </summary>
internal sealed class ManagementWmiReader : IWmiReader
{
    private readonly IWmiExecutor _executor;
    private readonly QueryLane _lane;

    public ManagementWmiReader()
        : this(new ManagementWmiExecutor(), QueryLanes.Wmi)
    {
    }

    internal ManagementWmiReader(IWmiExecutor executor, QueryLane lane)
    {
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(lane);
        _executor = executor;
        _lane = lane;
    }

    public Task<CheckReading<IReadOnlyList<T>>> ReadAsync<T>(WmiQuery<T> query, QueryDeadline deadline, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(deadline);
        return _lane.RunAsync(job => ReadOnThisThread(query, deadline, job, ct), deadline, ct);
    }

    /// <summary>The whole question, on the calling thread. The lane runs it on its worker thread; a test can call it directly.</summary>
    internal CheckReading<IReadOnlyList<T>> ReadOnThisThread<T>(WmiQuery<T> query, QueryDeadline deadline, LaneJob job, CancellationToken ct)
    {
        var rows = new List<T>();
        var reading = VisitOnThisThread(query.Scope, query.Text, deadline, job, ct, row =>
        {
            rows.Add(query.Map(row));
            return true;
        });
        return reading.HasValue ? CheckReading<IReadOnlyList<T>>.Ok(rows)
            : CheckReading<IReadOnlyList<T>>.Missing(reading.Reason!.Value);
    }

    internal CheckReading<bool> VisitOnThisThread(string scope, string query, QueryDeadline deadline, LaneJob job,
        CancellationToken ct, Func<IWmiRow, bool> visit)
    {
        if (Stopping(job, ct))
        {
            return CheckReading<bool>.Stopped();
        }

        if (deadline.IsExpired)
        {
            return CheckReading<bool>.TimedOut();
        }

        var exhausted = true;
        var mapperFailed = false;
        bool StoppedOrExpired() => Stopping(job, ct) || deadline.IsExpired;
        try
        {
            _executor.Run(scope, query, deadline.RemainingAtLeastOneMillisecond(), StoppedOrExpired, row =>
            {
                // Hand each row to the visitor while the caller is still waiting and the deadline allows it.
                if (StoppedOrExpired())
                {
                    return false;
                }

                try
                {
                    exhausted = visit(row);
                }
                catch (Exception)
                {
                    mapperFailed = true;
                    return false;
                }

                return exhausted;
            });
        }
        catch (Exception ex)
        {
            return CheckReading<bool>.Missing(WmiFailure.Classify(ex));
        }

        if (mapperFailed)
        {
            return CheckReading<bool>.Failed();
        }

        // Report whether the enumeration ended on its own or the visitor reached its cap.
        if (Stopping(job, ct))
        {
            return CheckReading<bool>.Stopped();
        }

        if (deadline.IsExpired)
        {
            return CheckReading<bool>.TimedOut();
        }

        return CheckReading<bool>.Ok(exhausted);
    }

    private static bool Stopping(LaneJob job, CancellationToken ct) => job.IsAbandoned || ct.IsCancellationRequested;
}

/// <summary>What a failed WMI call means for the reading: only the reason is kept, never the message (it can name a machine or a path).</summary>
internal static class WmiFailure
{
    private const int EAccessDenied = unchecked((int)0x80070005);

    public static CheckReason Classify(Exception ex) => ex switch
    {
        UnauthorizedAccessException => CheckReason.Denied,
        TimeoutException => CheckReason.Timeout,
        ManagementException m => Classify(m.ErrorCode),
        COMException c when c.HResult == EAccessDenied => CheckReason.Denied,
        _ => CheckReason.Error,
    };

    public static CheckReason Classify(ManagementStatus status) => status switch
    {
        ManagementStatus.AccessDenied => CheckReason.Denied,
        ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass => CheckReason.Unsupported,
        ManagementStatus.Timedout => CheckReason.Timeout,
        _ => CheckReason.Error,
    };
}
