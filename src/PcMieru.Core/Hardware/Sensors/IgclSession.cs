namespace PcMieru.Core.Hardware.Sensors;

/// <summary>
/// Keeps ONE open IGCL library for the SensorHost and decides when it is opened again. The library is opened on first need and kept. A failed
/// open is remembered with its reason and tried again only after <c>retryMs</c> (a driver installed meanwhile), so a missing driver costs one
/// look a minute. When what the library answers says it is stale (the device was lost or reset, or the adapter's LUID no longer appears in it:
/// a driver restart gives new LUIDs), <see cref="Invalidate"/> closes it and the next open is allowed only after the same wait, never at once in
/// a loop. Closing is the caller's <c>close</c> (ctlClose); the DLL itself is never unloaded.
/// </summary>
internal sealed class IgclSession<T>
    where T : class
{
    private readonly Func<(T? Value, string Reason, ValueStatus Status)> _open;
    private readonly Action<T> _close;
    private readonly Func<long> _nowMs;
    private readonly long _retryMs;
    private T? _current;
    private long? _lastAttemptAt;
    private string _lastReason = string.Empty;
    private ValueStatus _lastStatus = ValueStatus.Unsupported;

    public IgclSession(Func<(T? Value, string Reason, ValueStatus Status)> open, Action<T> close, Func<long> nowMs, long retryMs)
    {
        _open = open;
        _close = close;
        _nowMs = nowMs;
        _retryMs = retryMs;
    }

    /// <summary>How many times the library was really opened (a test and a log line can see that a retry did not open it twice).</summary>
    public int Opens { get; private set; }

    public T? Get(out string reason, out ValueStatus status)
    {
        if (_current is not null)
        {
            reason = string.Empty;
            status = ValueStatus.Ok;
            return _current;
        }

        var now = _nowMs();
        if (_lastAttemptAt is long at && now - at < _retryMs)
        {
            reason = _lastReason;
            status = _lastStatus;
            return null;
        }

        _lastAttemptAt = now;
        var (value, why, st) = _open();
        if (value is null)
        {
            _lastReason = why;
            _lastStatus = st;
            reason = why;
            status = st;
            return null;
        }

        Opens++;
        _current = value;
        reason = string.Empty;
        status = ValueStatus.Ok;
        return value;
    }

    /// <summary>Closes the open library (if any) and starts the wait before the next open; the reason is what the next callers are told meanwhile.</summary>
    public void Invalidate(string why)
    {
        if (_current is { } old)
        {
            _current = null;
            try
            {
                _close(old);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // a close that throws must not stop the session from recovering
            }
        }

        _lastAttemptAt = _nowMs();
        _lastReason = $"IGCL was closed ({why}); it is opened again after {_retryMs / 1000} s";
        _lastStatus = ValueStatus.Error;
    }

    /// <summary>True when what IGCL gave for one GPU says its handles are stale: any value failed with "device lost".</summary>
    public static bool IsStale(IgclDetailRaw raw) =>
        IsLost(raw.PcieGeneration) || IsLost(raw.PcieWidth) || IsLost(raw.PcieMaxGeneration) || IsLost(raw.PcieMaxWidth)
        || IsLost(raw.GpuMhz) || IsLost(raw.MemoryMhz) || IsLost(raw.TemperatureC) || IsLost(raw.FanRpm)
        || IsLost(raw.GpuPowerW) || IsLost(raw.PowerLimitW) || IsLost(raw.MemoryUsedBytes) || IsLost(raw.MemoryTotalBytes)
        || raw.VramType.Code == IgclResult.DeviceLost;

    /// <summary>True when the match failed only because the open library no longer lists the adapter's LUID (see <see cref="IgclMatchResult.LuidNotListed"/>).</summary>
    public static bool IsStale(IgclMatchResult match) => !match.Matched && match.LuidNotListed;

    private static bool IsLost(VendorNumber n) => n.Code == IgclResult.DeviceLost;
}
