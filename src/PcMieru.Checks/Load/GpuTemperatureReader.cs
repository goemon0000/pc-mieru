using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Checks.Load;

/// <summary>One temperature read as the source gave it. Code 0 is a read; anything else is the vendor's own result code (or -1 for "no value").</summary>
internal readonly record struct GpuTemperatureSample(double Celsius, int Code)
{
    public static GpuTemperatureSample Of(double celsius) => new(celsius, 0);

    public static GpuTemperatureSample Failed(int code) => new(double.NaN, code);

    /// <summary>A normal return code and a value a GPU can have (DESIGN-D 3.2). Anything else is a missing reading, whatever the number says.</summary>
    public bool IsValid => Code == 0 && double.IsFinite(Celsius) && Celsius >= GpuTemperaturePolicy.MinPlausibleC && Celsius <= GpuTemperaturePolicy.MaxPlausibleC;
}

/// <summary>One blocking read of the target's temperature. It may never return: nothing but <see cref="GpuTemperatureReader"/> calls it.</summary>
internal interface IGpuTemperatureSource
{
    GpuTemperatureSample Read();
}

/// <summary>The real source: the shared NVML binding, the one temperature read of the selected device handle and nothing else.</summary>
internal sealed class NvmlGpuTemperatureSource(NvmlReader reader, NvmlHandle handle) : IGpuTemperatureSource
{
    public GpuTemperatureSample Read()
    {
        var value = reader.ReadTemperature(handle);
        return value.Ok ? GpuTemperatureSample.Of(value.Number) : GpuTemperatureSample.Failed(value.Code);
    }
}

internal enum GpuTemperatureReadStatus
{
    /// <summary>The source returned inside the deadline. The sample may still be a missing reading (see <see cref="GpuTemperatureSample.IsValid"/>).</summary>
    Value,

    /// <summary>The deadline passed. The read was abandoned and counted; whatever it returns later is thrown away.</summary>
    TimedOut,

    /// <summary>An earlier read is still inside the source. No new request was made, so no second thread ever enters the library.</summary>
    Busy,

    /// <summary>The wait was cancelled.</summary>
    Cancelled,

    /// <summary>The reader was disposed.</summary>
    Closed,
}

internal readonly record struct GpuTemperatureRead(GpuTemperatureReadStatus Status, GpuTemperatureSample Sample)
{
    public static GpuTemperatureRead Of(GpuTemperatureReadStatus status) => new(status, GpuTemperatureSample.Failed(-1));
}

/// <summary>What the watch needs from a reader. Tests script it; <see cref="GpuTemperatureReader"/> is the real one.</summary>
internal interface IGpuTemperatureReads
{
    GpuTemperatureRead Read(TimeSpan deadline, CancellationToken ct);
}

/// <summary>
/// Puts a deadline on every temperature read (DESIGN-D 3.2). The reads run one at a time on one thread of their own; the caller waits at most
/// the deadline, on a monotonic clock, and the wait can be cancelled. A read that does not come back is abandoned and counted, never awaited
/// for good, and while it is still inside the source no new request is made (<see cref="GpuTemperatureReadStatus.Busy"/>): a hung library is
/// not fed more threads. A value that arrives after its deadline belongs to nobody and is dropped; it is never handed to the next request.
/// <para>
/// The reader never frees anything the source uses: NVML lives as long as the process (DESIGN-D 3.2), so a read that is stuck inside it cannot
/// have the library pulled out from under it. <see cref="Dispose"/> only tells the thread to end when its read comes back, and does not wait.
/// </para>
/// </summary>
internal sealed class GpuTemperatureReader : IGpuTemperatureReads, IDisposable
{
    private readonly IGpuTemperatureSource _source;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _wake = new(0);
    private Request? _pending;
    private Request? _inFlight;
    private bool _closed;
    private int _abandoned;
    private int _sourceCalls;

    public GpuTemperatureReader(IGpuTemperatureSource source, string name = "PCMieru.GpuTemperature")
    {
        _source = source;
        new Thread(Loop) { IsBackground = true, Name = name }.Start();
    }

    /// <summary>Reads that hit their deadline and were abandoned.</summary>
    public int AbandonedReads => Volatile.Read(ref _abandoned);

    /// <summary>How many times the source was called (a read that was refused as busy does not count).</summary>
    public int SourceCalls => Volatile.Read(ref _sourceCalls);

    /// <summary>A read that missed its deadline is still inside the source: it has not come back in at least one whole deadline (a read cut short by a stop does not count).</summary>
    public bool HungRead
    {
        get
        {
            lock (_gate)
            {
                return _inFlight is { TimedOut: true };
            }
        }
    }

    /// <summary>
    /// A read is still inside the source after <paramref name="grace"/> (a read that a stop cut short has had that long to come back). Unlike
    /// <see cref="HungRead"/> it does not need the read to have missed its deadline: the library has not answered, and that is all the caller needs.
    /// </summary>
    public bool StillInside(TimeSpan grace)
    {
        Request? request;
        lock (_gate)
        {
            request = _inFlight;
        }

        return request is not null && !request.Done.Wait(grace);
    }

    /// <summary>A read is still inside the source (the thread may be in the vendor library).</summary>
    public bool Busy
    {
        get
        {
            lock (_gate)
            {
                return _inFlight is not null;
            }
        }
    }

    public GpuTemperatureRead Read(TimeSpan deadline, CancellationToken ct)
    {
        Request request;
        lock (_gate)
        {
            if (_closed)
            {
                return GpuTemperatureRead.Of(GpuTemperatureReadStatus.Closed);
            }

            if (_inFlight is not null)
            {
                return GpuTemperatureRead.Of(GpuTemperatureReadStatus.Busy);
            }

            request = new Request();
            _pending = request;
            _inFlight = request;
        }

        _wake.Release();
        bool done;
        try
        {
            done = request.Done.Wait(deadline < TimeSpan.Zero ? TimeSpan.Zero : deadline, ct);
        }
        catch (OperationCanceledException)
        {
            Abandon(request, timedOut: false);
            return GpuTemperatureRead.Of(GpuTemperatureReadStatus.Cancelled);
        }

        if (done)
        {
            return new GpuTemperatureRead(GpuTemperatureReadStatus.Value, request.Sample);
        }

        // A value that landed between the end of the wait and here still came back in time for practical purposes: take it.
        return Abandon(request, timedOut: true) ? GpuTemperatureRead.Of(GpuTemperatureReadStatus.TimedOut) : new GpuTemperatureRead(GpuTemperatureReadStatus.Value, request.Sample);
    }

    /// <summary>Tells the thread to end once its current read (if any) comes back. Does not wait and releases nothing the source uses.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
        }

        _wake.Release();
    }

    // True when the request was still open and is now abandoned.
    private bool Abandon(Request request, bool timedOut)
    {
        lock (_gate)
        {
            if (request.Done.IsSet)
            {
                return false;
            }

            request.Abandoned = true;
            request.TimedOut = timedOut;
            _abandoned++;
            return true;
        }
    }

    private void Loop()
    {
        while (true)
        {
            _wake.Wait();
            Request? request;
            lock (_gate)
            {
                request = _pending;
                _pending = null;
                if (request is null)
                {
                    if (_closed)
                    {
                        return;
                    }

                    continue;
                }
            }

            Interlocked.Increment(ref _sourceCalls);
            GpuTemperatureSample sample;
            try
            {
                sample = _source.Read();
            }
            catch (Exception)
            {
                // A source that throws is a missing reading, not a dead thread: the watch counts it like any other.
                sample = GpuTemperatureSample.Failed(-2);
            }

            lock (_gate)
            {
                if (!request.Abandoned)
                {
                    request.Sample = sample;
                }

                // Open the door again either way; an abandoned read's value was dropped above and is not seen by the next request.
                if (ReferenceEquals(_inFlight, request))
                {
                    _inFlight = null;
                }

                request.Done.Set();
                if (_closed)
                {
                    return;
                }
            }
        }
    }

    private sealed class Request
    {
        public ManualResetEventSlim Done { get; } = new(false);

        public GpuTemperatureSample Sample { get; set; } = GpuTemperatureSample.Failed(-1);

        public bool Abandoned { get; set; }

        /// <summary>It was abandoned because its deadline passed (not because the wait was cancelled).</summary>
        public bool TimedOut { get; set; }
    }
}
