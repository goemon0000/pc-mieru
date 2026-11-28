namespace PcMieru.Checks.Load;

/// <summary>The numbers of the temperature rules (DESIGN-D 3.2). One place, so a test and the run read the same value.</summary>
internal static class GpuTemperaturePolicy
{
    /// <summary>A first reading at or above this refuses the start: no dispatch is made, calibration included.</summary>
    public const double StartRefusedAtC = 78;

    /// <summary>A valid reading at or above this stops the run at once.</summary>
    public const double StopAtC = 83;

    /// <summary>A reading outside this range is not a GPU temperature: it is a missing reading whatever the return code was.</summary>
    public const double MinPlausibleC = 1;

    public const double MaxPlausibleC = 150;

    /// <summary>The run asks for a reading on this grid of a monotonic clock.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>One read waits at most this long.</summary>
    public static readonly TimeSpan ReadDeadline = TimeSpan.FromMilliseconds(500);

    /// <summary>Readings missing in a row that stop the run.</summary>
    public const int MissingLimit = 3;

    /// <summary>The run stops when the last valid reading is this old, if that comes before <see cref="MissingLimit"/> misses.</summary>
    public static readonly TimeSpan StaleLimit = TimeSpan.FromMilliseconds(1500);
}

/// <summary>Why the run ended. Decided once, by whoever gets there first (<see cref="GpuRunState.TryFinish"/>).</summary>
internal enum GpuRunEnd
{
    /// <summary>The time asked for passed.</summary>
    Completed,

    UserStopped,

    /// <summary>A valid reading at or above the stop temperature.</summary>
    ThermalStop,

    /// <summary>Readings missing three times in a row, or the last valid one too old.</summary>
    TemperatureUnavailable,

    /// <summary>The D3D device failed: removed, reset, hung, a call that returned an error, or a device that was not the target.</summary>
    DeviceFault,

    /// <summary>A value the GPU computed was not the value the CPU computed.</summary>
    ComputeMismatch,

    /// <summary>
    /// The start was refused. It freezes the end like any other, so a stop that comes later (while the device is being given back) cannot turn the
    /// refusal into "stopped by the user". It is never shown in a result: the refusal is.
    /// </summary>
    Refused,
}

/// <summary>The reading that stopped the run, kept even if another end was decided first or after it.</summary>
internal sealed record GpuHeatFinding(double Celsius, long Timestamp);

/// <summary>
/// What the threads of one GPU run share: the end (decided once), the stop token it cancels, and the permission to put new work on the GPU.
/// The permission and the end are one state under one lock, so after the end is decided no new dispatch is ever permitted; the lock is never held
/// across a native call. A dispatch permitted before the end counts as already sent and is measured to its end.
/// </summary>
internal sealed class GpuRunState(ILoadClock? clock = null) : IDisposable
{
    // The clock of the run: the phase deadlines, the end and the stop limit are all measured on it, so a clock a test moves moves them together.
    private readonly ILoadClock _clock = clock ?? new RealLoadClock();
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private GpuRunEnd? _end;
    private string _endDetail = string.Empty;
    private bool _hold = true; // nothing is permitted until the start check has passed
    private int _permitted;
    private GpuHeatFinding? _heat;

    public CancellationToken StopToken => _stop.Token;

    /// <summary>The run clock's timestamp of the moment the end was decided (0 before). For the stop-limit measure.</summary>
    public long EndedAt { get; private set; }

    public GpuRunEnd? End
    {
        get
        {
            lock (_gate)
            {
                return _end;
            }
        }
    }

    public string EndDetail
    {
        get
        {
            lock (_gate)
            {
                return _endDetail;
            }
        }
    }

    /// <summary>The first reading at or above the stop temperature, if there was one.</summary>
    public GpuHeatFinding? Heat
    {
        get
        {
            lock (_gate)
            {
                return _heat;
            }
        }
    }

    /// <summary>Dispatches that were permitted (each one is a call to the GPU that was allowed to start).</summary>
    public int PermittedDispatches
    {
        get
        {
            lock (_gate)
            {
                return _permitted;
            }
        }
    }

    /// <summary>True for the caller that decided the end. Everyone after gets false and the first reason stands.</summary>
    public bool TryFinish(GpuRunEnd reason, string detail)
    {
        lock (_gate)
        {
            if (_end is not null)
            {
                return false;
            }

            _end = reason;
            _endDetail = detail;
            EndedAt = _clock.Timestamp;
        }

        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Disposed by a late finish after the run's own end: the state is already decided and nobody waits on the token.
        }

        return true;
    }

    /// <summary>Whether a new dispatch may start now, and counts it if so. False after the end and while a reading is missing.</summary>
    public bool TryPermitDispatch()
    {
        lock (_gate)
        {
            if (_end is not null || _hold)
            {
                return false;
            }

            _permitted++;
            return true;
        }
    }

    /// <summary>Withholds (true) or allows (false) new dispatches. Has no effect on one that was already permitted.</summary>
    public void SetHold(bool hold)
    {
        lock (_gate)
        {
            _hold = hold;
        }
    }

    public void NoteHeat(double celsius, long timestamp)
    {
        lock (_gate)
        {
            _heat ??= new GpuHeatFinding(celsius, timestamp);
        }
    }

    public void Dispose() => _stop.Dispose();
}

internal enum GpuStartCheckResult
{
    Ok,

    /// <summary>A valid reading at or above 78 C.</summary>
    TooHot,

    /// <summary>No valid reading: an error, a missing value, a value out of range, or the deadline.</summary>
    NoReading,
}

internal readonly record struct GpuStartCheck(GpuStartCheckResult Result, double Celsius, GpuTemperatureReadStatus Status);

/// <summary>
/// The temperature rules of a GPU run (DESIGN-D 3.2) over a reader, a clock and the run's shared state. <see cref="CheckStart"/> is the start
/// rule and is called twice (before the device is made, and again right before the first dispatch, so a card that heated up while the device was
/// being made is refused with no dispatch). <see cref="Run"/> is the stop rule on a thread of its own: a reading on a 500 ms grid, 83 C stops, a
/// missing reading withholds new dispatches and three in a row (or a last valid reading older than 1.5 s) stops. A value that comes back after its
/// deadline is never reused: the reader drops it.
/// </summary>
internal sealed class GpuTemperatureWatch
{
    private readonly IGpuTemperatureReads _reads;
    private readonly ILoadClock _clock;
    private readonly GpuRunState _state;
    private readonly object _lock = new();
    private long _lastValidAt;
    private bool _haveValid;
    private int _consecutiveMisses;
    private double? _start;
    private double? _max;
    private int _readCount;
    private int _missed;

    public GpuTemperatureWatch(IGpuTemperatureReads reads, ILoadClock clock, GpuRunState state)
    {
        _reads = reads;
        _clock = clock;
        _state = state;
    }

    /// <summary>The valid reading that decided the start: the last one a start check took (the one right before the first dispatch, or the one that refused). Null if there was none.</summary>
    public double? StartCelsius
    {
        get
        {
            lock (_lock)
            {
                return _start;
            }
        }
    }

    /// <summary>The highest valid reading of the run, the start checks' included.</summary>
    public double? MaxCelsius
    {
        get
        {
            lock (_lock)
            {
                return _max;
            }
        }
    }

    public int Reads => Volatile.Read(ref _readCount);

    public int MissedReads => Volatile.Read(ref _missed);

    /// <summary>
    /// The start rule: one read within <paramref name="deadline"/>. Ok only for a valid reading below 78 C, and only then are new dispatches
    /// allowed. The reading counts for the maximum like any other.
    /// </summary>
    public GpuStartCheck CheckStart(TimeSpan deadline, CancellationToken ct)
    {
        var read = _reads.Read(deadline, ct);
        Interlocked.Increment(ref _readCount);
        if (read.Status != GpuTemperatureReadStatus.Value || !read.Sample.IsValid)
        {
            Interlocked.Increment(ref _missed);
            _state.SetHold(true);
            return new GpuStartCheck(GpuStartCheckResult.NoReading, double.NaN, read.Status);
        }

        var celsius = read.Sample.Celsius;
        Note(celsius, startCheck: true);
        if (celsius >= GpuTemperaturePolicy.StartRefusedAtC)
        {
            _state.SetHold(true);
            return new GpuStartCheck(GpuStartCheckResult.TooHot, celsius, read.Status);
        }

        _consecutiveMisses = 0;
        _state.SetHold(false);
        return new GpuStartCheck(GpuStartCheckResult.Ok, celsius, read.Status);
    }

    /// <summary>The stop rule, on its own thread, until the run ends. Every wait is cut short by the end.</summary>
    public void Run()
    {
        while (!_state.StopToken.IsCancellationRequested)
        {
            var cycle = _clock.Timestamp;
            Poll();
            if (_state.End is not null)
            {
                return;
            }

            var wait = GpuTemperaturePolicy.PollInterval - _clock.Elapsed(cycle);
            if (wait > TimeSpan.Zero && _clock.WaitCancelled(wait, _state.StopToken))
            {
                return;
            }
        }
    }

    /// <summary>One cycle of the stop rule: one read, then the verdict on it. Public so a test can step it.</summary>
    public void Poll()
    {
        if (_state.End is not null)
        {
            return;
        }

        // The read never waits past the point where the last valid reading becomes too old.
        var left = _haveValid ? GpuTemperaturePolicy.StaleLimit - _clock.Elapsed(_lastValidAt) : GpuTemperaturePolicy.ReadDeadline;
        if (left <= TimeSpan.Zero)
        {
            Stale();
            return;
        }

        var read = _reads.Read(left < GpuTemperaturePolicy.ReadDeadline ? left : GpuTemperaturePolicy.ReadDeadline, _state.StopToken);
        Interlocked.Increment(ref _readCount);
        if (read.Status is GpuTemperatureReadStatus.Cancelled or GpuTemperatureReadStatus.Closed)
        {
            return;
        }

        if (read.Status == GpuTemperatureReadStatus.Value && read.Sample.IsValid)
        {
            Accept(read.Sample.Celsius);
            return;
        }

        Interlocked.Increment(ref _missed);
        _consecutiveMisses++;
        _state.SetHold(true); // new work waits until a fresh safe value comes back
        if (_consecutiveMisses >= GpuTemperaturePolicy.MissingLimit)
        {
            _state.TryFinish(GpuRunEnd.TemperatureUnavailable, $"{_consecutiveMisses} readings missing in a row");
        }
        else if (_haveValid && _clock.Elapsed(_lastValidAt) >= GpuTemperaturePolicy.StaleLimit)
        {
            Stale();
        }
    }

    private void Accept(double celsius)
    {
        var now = _clock.Timestamp;
        Note(celsius);
        _consecutiveMisses = 0;
        if (celsius >= GpuTemperaturePolicy.StopAtC)
        {
            // The reading and its time are kept first, then the end is decided: whichever end wins, the heat is in the result.
            _state.NoteHeat(celsius, now);
            _state.TryFinish(GpuRunEnd.ThermalStop, $"{celsius:0} C");
            return;
        }

        _state.SetHold(false);
    }

    private void Stale() => _state.TryFinish(GpuRunEnd.TemperatureUnavailable, "the last valid reading is too old");

    private void Note(double celsius, bool startCheck = false)
    {
        lock (_lock)
        {
            _lastValidAt = _clock.Timestamp;
            _haveValid = true;
            if (startCheck)
            {
                _start = celsius; // only a start check sets it: a reading of the stop rule is never "the start"
            }

            _max = _max is { } m && m >= celsius ? m : celsius;
        }
    }
}
