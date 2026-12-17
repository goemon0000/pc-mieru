using System.Diagnostics;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Checks.Load;

/// <summary>The time limits of a GPU run (DESIGN-D 3.2, 3.3). The defaults are the design's numbers; a test passes small ones.</summary>
internal sealed record GpuLimits(TimeSpan Dispatch, TimeSpan Readback, TimeSpan Stop, TimeSpan Startup, TimeSpan StartRead, TimeSpan WatchdogGrace)
{
    /// <summary>1.5 s per dispatch and per readback, 2 s from the stop to the end of the procedure, 5 s for start-up (NVML, matching, the device), 1.5 s for a start reading.</summary>
    public static GpuLimits Default { get; } = new(
        Dispatch: TimeSpan.FromMilliseconds(1500),
        Readback: TimeSpan.FromMilliseconds(1500),
        Stop: TimeSpan.FromSeconds(2),
        Startup: TimeSpan.FromSeconds(5),
        StartRead: TimeSpan.FromMilliseconds(1500),
        WatchdogGrace: TimeSpan.FromMilliseconds(250));
}

/// <summary>The shape of a run. The defaults are DESIGN-D 3.3's: 4096 groups of 256, 30 ms batches, 75 % duty, 64 iterations to start, 256 values every ~2 s.</summary>
internal sealed record GpuLoadOptions(TimeSpan Duration)
{
    public int Groups { get; init; } = 4096;

    public TimeSpan TargetBatch { get; init; } = TimeSpan.FromMilliseconds(30);

    /// <summary>The share of the measured time that is spent inside a dispatch call. The rest after each batch is kept on the totals of the run, so the share comes to this and does not go over it.</summary>
    public double Duty { get; init; } = 0.75;

    public TimeSpan VerifyEvery { get; init; } = TimeSpan.FromSeconds(2);

    public int VerifyCount { get; init; } = 256;

    public GpuLimits Limits { get; init; } = GpuLimits.Default;

    /// <summary>Tests on WARP only: the device must then be the software adapter. The product leaves it false, which makes a software device a mismatch.</summary>
    public bool ExpectSoftware { get; init; }
}

/// <summary>
/// "In this process the GPU load is not tried again" (DESIGN-D 3.3): set when a native call did not return and the run was sealed without
/// the owner thread's confirmation. The product uses <see cref="Process"/>; a test makes its own so that it does not retire the others.
/// </summary>
internal sealed class GpuRetryLatch
{
    private int _retired;

    public static GpuRetryLatch Process { get; } = new();

    public bool Retired => Volatile.Read(ref _retired) != 0;

    public void Retire() => Volatile.Write(ref _retired, 1);
}

/// <summary>A device made for the target, or the reason it could not be (the adapter was no longer the selected one).</summary>
internal sealed record GpuComputeCreation(IGpuCompute? Compute, GpuTargetRefusal? Refusal, string Detail);

/// <summary>
/// What the supervising thread says about the run while it goes (the procedure turns it into progress). Both are called on the thread that called
/// <see cref="GpuLoadTest.Run"/>, never on the owner thread, and a handler that throws is ignored: it must not be able to stop the supervisor.
/// </summary>
internal sealed class GpuLoadObserver
{
    /// <summary>The first dispatch is permitted: matching and the start temperature are done, the load begins.</summary>
    public Action? Started { get; init; }

    /// <summary>About once a second: seconds since the first dispatch, and the Giter/s of the last second (null while only calibration is done).</summary>
    public Action<double, double?>? Tick { get; init; }
}

/// <summary>The pieces of a run that touch the machine: NVML, the target match, the adapter lease and the device. All called on the owner thread.</summary>
internal interface IGpuSession
{
    /// <summary>The source of the target's temperature, or null when NVML is not there.</summary>
    IGpuTemperatureSource? OpenTemperature(GpuLoadTarget target);

    /// <summary>Looks at the machine again and says whether it is still the one that was selected. Called once before the device exists.</summary>
    GpuTargetResult Verify(GpuLoadTarget target);

    /// <summary>Opens the adapter of the target, makes the device on it, gives the adapter lease back, and returns the device (the caller owns it).</summary>
    GpuComputeCreation CreateCompute(GpuLoadTarget target, int groups, ComLedger ledger);
}

/// <summary>The real session: shared NVML, the resolver over DXGI and NVML, the target's adapter lease and a device on exactly that adapter.</summary>
internal sealed class RealGpuSession : IGpuSession
{
    private readonly GpuTargetResolver _resolver = GpuTargetResolver.CreateDefault();

    public IGpuTemperatureSource? OpenTemperature(GpuLoadTarget target)
    {
        var reader = NvmlReader.OpenShared(out _);
        return reader is null ? null : new NvmlGpuTemperatureSource(reader, target.NvmlHandle);
    }

    public GpuTargetResult Verify(GpuLoadTarget target) => _resolver.Verify(target);

    public GpuComputeCreation CreateCompute(GpuLoadTarget target, int groups, ComLedger ledger)
    {
        // The lease is disposed at the end of this method on every path: the device holds its own references once it exists.
        using var lease = GpuTargetAdapter.Open(target, out var refusal);
        if (lease is null)
        {
            return new GpuComputeCreation(null, refusal ?? GpuTargetRefusal.ConfigurationChanged, "the adapter is not the selected one");
        }

        return new GpuComputeCreation(D3D11Compute.Create(new AdapterDeviceSource(lease.Adapter), groups, ledger), null, string.Empty);
    }
}

internal enum GpuStartRefusal
{
    /// <summary>The run started.</summary>
    None,

    /// <summary>An earlier run in this process was sealed because a native call never returned.</summary>
    Retired,

    TargetRefused,

    NoStartReading,

    /// <summary>The temperature was 78 C or more before the device was made.</summary>
    TooHotBeforeDevice,

    /// <summary>The device was made, and the fresh reading right before the first dispatch was 78 C or more. No dispatch was made.</summary>
    TooHotBeforeFirstDispatch,

    /// <summary>The created device is not the adapter of the target (LUID) or not hardware.</summary>
    DeviceMismatch,

    DeviceCreateFailed,
}

/// <summary>What one run is known to have done. A snapshot: the owner thread cannot change it after the run has returned.</summary>
internal sealed record GpuLoadResult
{
    public GpuStartRefusal Refusal { get; init; }

    public GpuTargetRefusal? TargetRefusal { get; init; }

    public string Detail { get; init; } = string.Empty;

    /// <summary>
    /// The refusal came from a call that did not return in time before the device existed (NVML, the match, the adapter), not from an answer: the
    /// temperature or the target is unavailable, which is not a device timeout (DESIGN-D 4.2).
    /// </summary>
    public bool TimedOut { get; init; }

    public GpuRunEnd? End { get; init; }

    public GpuCallResult? Fault { get; init; }

    public int Batches { get; init; }

    public long CheckedValues { get; init; }

    public int Mismatches { get; init; }

    public uint Iterations { get; init; }

    public double? StartCelsius { get; init; }

    public double? MaxCelsius { get; init; }

    public GpuHeatFinding? Heat { get; init; }

    public int PermittedDispatches { get; init; }

    public int AbandonedTemperatureReads { get; init; }

    public bool RanOnSoftware { get; init; }

    /// <summary>The first dispatch was permitted. False for every refusal and for a stop that came before the start.</summary>
    public bool Started { get; init; }

    /// <summary>From the first dispatch (calibration included) to the end of new dispatches being confirmed, on the run's clock. 0 when it never started.</summary>
    public double RunSeconds { get; init; }

    /// <summary>After calibration: seconds up to the last measured batch, and the work (billions of element-iterations) done in them.</summary>
    public double MeasuredSeconds { get; init; }

    public double MeasuredWork { get; init; }

    /// <summary>Seconds the measured dispatch calls took, from the call to the end of the poll. For the trial's internal evidence: not a row, not in the result file.</summary>
    public double BusySeconds { get; init; }

    /// <summary>
    /// The share of the measured time that was spent inside a dispatch call (0 when nothing was measured). The poll's lag is inside the call, so this is
    /// an upper bound of the share the card was busy, never a lower one. Internal evidence for the trial, never a row.
    /// </summary>
    public double Duty => MeasuredSeconds > 0 ? Math.Min(1.0, BusySeconds / MeasuredSeconds) : 0;

    /// <summary>Giter/s of each whole second since the first dispatch (the first one holds the calibration). The second that was cut by the end is not in it.</summary>
    public IReadOnlyList<double> Samples { get; init; } = [];

    /// <summary>The owner thread came back and cleaned up inside the stop limit. False when the run was sealed (a native call that did not return).</summary>
    public bool EndConfirmed { get; init; }

    /// <summary>
    /// The end was not confirmed: the stop limit passed with the owner thread still inside a native call, whatever ended the run (a stop, a fault, a
    /// refusal, the time up), the clean-up included. A run that was never tried again (<see cref="GpuStartRefusal.Retired"/>) ran nothing and is not sealed.
    /// </summary>
    public bool Sealed => !EndConfirmed && Refusal != GpuStartRefusal.Retired && (End is not null || Refusal != GpuStartRefusal.None);

    /// <summary>From the end being decided to the procedure returning.</summary>
    public TimeSpan StopTook { get; init; }

    public int ComAcquired { get; init; }

    public int ComReleased { get; init; }

    /// <summary>
    /// The gpu.safety evidence code this result carries (DESIGN-D 4.2), for the procedure of step 4 to read. Null when the run ended well or was
    /// stopped by the user, and also for a wrong computed value, which has no code of its own: a wrong value is reported by gpu.compute_errors with
    /// the evidence code compute_mismatch (DESIGN-D 4.2), not by gpu.safety.
    /// </summary>
    public CheckEvidenceCode? Evidence => Sealed && !TimedOut && Heat is null && End != GpuRunEnd.ThermalStop ? CheckEvidenceCode.GpuDeviceTimeout : Refusal switch
    {
        GpuStartRefusal.Retired => CheckEvidenceCode.GpuDeviceTimeout,
        GpuStartRefusal.TargetRefused => TargetRefusal is { } refusal ? GpuTargetRefusals.Evidence(refusal) : CheckEvidenceCode.GpuTargetUnavailable,
        GpuStartRefusal.NoStartReading => CheckEvidenceCode.GpuTemperatureUnavailable,
        GpuStartRefusal.TooHotBeforeDevice or GpuStartRefusal.TooHotBeforeFirstDispatch => CheckEvidenceCode.GpuStartHot,
        GpuStartRefusal.DeviceMismatch => CheckEvidenceCode.GpuTargetMismatch,
        GpuStartRefusal.DeviceCreateFailed => Fault is { Status: GpuCallStatus.DeviceLost } ? CheckEvidenceCode.GpuDeviceLost : null, // an error that is not a lost device has no code
        _ => End switch
        {
            GpuRunEnd.ThermalStop => CheckEvidenceCode.GpuThermalStop,
            GpuRunEnd.TemperatureUnavailable => CheckEvidenceCode.GpuTemperatureUnavailable,
            GpuRunEnd.DeviceFault => Fault switch
            {
                null or { Status: GpuCallStatus.TimedOut } => CheckEvidenceCode.GpuDeviceTimeout,
                { Status: GpuCallStatus.DeviceLost } => CheckEvidenceCode.GpuDeviceLost,
                _ => null, // the call returned an error that is not a lost device: no code
            },
            _ => null,
        },
    };
}

/// <summary>
/// One GPU load run (DESIGN-D 3.2, 3.3). The D3D device is made, used and released on one owner thread; the thread that calls <see cref="Run"/>
/// only supervises. The temperature is watched on a thread of its own through a reader with a deadline per read. The end is decided once
/// (<see cref="GpuRunState"/>), and a dispatch is permitted only while no end is decided and no reading is missing, so after the end no
/// new dispatch starts, the first calibration dispatch included.
/// <para>
/// Order on the owner thread: NVML, a fresh temperature (&lt; 78 C or no start), the target is looked at again (<c>Verify</c>), the adapter is
/// opened and the device made on it (the lease is given back), the device's own LUID and software flag are read and compared with the target
/// (a different adapter or a software device is a refusal), the temperature is read again (&lt; 78 C), the watch starts, then calibration,
/// batches and the answer check. Nothing is dispatched before all of that.
/// </para>
/// <para>
/// A call that does not return: the owner thread publishes what it is inside and since when. The supervisor ends the run when that is older
/// than the call's deadline (+ grace), and when the stop has been decided for longer than <see cref="GpuLimits.Stop"/> the result is sealed: the
/// supervisor returns with <see cref="GpuLoadResult.EndConfirmed"/> false and the process is barred from another GPU run. Nothing outside the
/// owner thread releases a COM pointer; when the stuck call returns, the owner thread finishes its clean-up and everything it has to say is dropped.
/// </para>
/// </summary>
internal sealed class GpuLoadTest(IGpuSession session, ILoadClock clock, GpuRetryLatch latch)
{
    public GpuLoadResult Run(GpuLoadTarget target, GpuLoadOptions options, CancellationToken userStop, GpuLoadObserver? observer = null)
    {
        if (latch.Retired)
        {
            return new GpuLoadResult { Refusal = GpuStartRefusal.Retired, Detail = "an earlier GPU run did not end; no retry in this process" };
        }

        var run = new Execution(session, clock, target, options, observer);
        return run.Go(userStop, latch);
    }

    private sealed class Execution(IGpuSession session, ILoadClock clock, GpuLoadTarget target, GpuLoadOptions options, GpuLoadObserver? observer)
    {
        // The most lost time (seconds) the rests make up for at once: 0.25 s is paid back by 0.75 s of batches with no rest at all at Duty 0.75.
        private const double MaxCatchUp = 0.25;

        private readonly object _gate = new();
        private readonly GpuRunState _state = new(clock);
        private readonly ComLedger _ledger = new();
        private readonly ManualResetEventSlim _ownerDone = new(false);
        private readonly GpuLimits _limits = options.Limits;
        private string? _phaseOp;
        private long _phaseSince;
        private TimeSpan _phaseDeadline;
        private bool _runStarted;
        private long _runStart;
        private GpuTemperatureReader? _reader;
        private GpuTemperatureWatch? _watch;
        private Thread? _monitor;
        private bool _timedOut; // the refusal is a call that did not return before the device existed
        private long _ownerDoneAt; // the owner thread's own clock at the moment it was done: the end is confirmed by it, not by when the supervisor looked
        private IGpuCompute? _compute; // the device, from the moment it exists: only the owner thread touches it, and it gives it back whatever happens
        private GpuStartRefusal _refusal;
        private GpuTargetRefusal? _targetRefusal;
        private string _detail = string.Empty;
        private GpuCallResult? _fault;
        private int _batches;
        private long _checked;
        private int _mismatches;
        private uint _iterations;
        private bool _software;
        private bool _released; // the run has returned: whatever the owner thread says from here on is dropped
        private bool _measuring; // calibration is done: batches count for the throughput
        private double _measureFrom; // seconds since the first dispatch at which the measuring began
        private double _lastAt; // seconds since the first dispatch of the last measured batch's end
        private double _work; // billions of element-iterations of the measured batches
        private double _busy; // seconds the measured dispatch calls took (their wall time, the poll's lag included)
        private double _letGo; // seconds of lost time the rest does not make up (owner thread only, see Rest)
        private readonly List<double> _bins = [];
        private bool _announced;
        private double _lastTickSeconds;
        private double _lastTickWork;

        private static readonly TimeSpan ReadStopGrace = TimeSpan.FromMilliseconds(500);

        public GpuLoadResult Go(CancellationToken userStop, GpuRetryLatch latch)
        {
            using var registration = userStop.Register(() => _state.TryFinish(GpuRunEnd.UserStopped, "stopped by the user"));
            var owner = new Thread(Own) { IsBackground = true, Name = "PCMieru.GpuOwner" };
            owner.Start();

            while (!_ownerDone.Wait(TimeSpan.FromMilliseconds(10)))
            {
                Supervise();
                Observe();
                if (_state.End is not null && clock.Elapsed(_state.EndedAt) >= _limits.Stop)
                {
                    break;
                }
            }

            // Confirmed when the owner thread is done, and it was done inside the limit by its own time: a supervisor that looked late (a handler of the
            // caller, a pause) does not turn a clean end into a seal, and an owner that is still away is not confirmed.
            var confirmed = _ownerDone.IsSet && (_state.End is null || OwnerEndedInside());
            if (!confirmed)
            {
                latch.Retire();
            }
            else
            {
                _monitor?.Join(_limits.Stop);
            }

            // A temperature read that missed its deadline and is still inside the library: nothing more is asked of it in this process, so a hung NVML
            // is never fed another thread (a retry would make one per run).
            // A read that a stop cut short counts the same once it has not come back within a short grace: the stop only ended the wait.
            if (_reader is { } reader && (reader.HungRead || reader.StillInside(ReadStopGrace)))
            {
                latch.Retire();
            }

            var stopTook = _state.End is null ? TimeSpan.Zero : clock.Elapsed(_state.EndedAt);
            GpuLoadResult result;
            lock (_gate)
            {
                _released = true;
                result = new GpuLoadResult
                {
                    Refusal = _refusal,
                    TargetRefusal = _targetRefusal,
                    TimedOut = _timedOut,
                    Detail = _state.End is null or GpuRunEnd.Refused ? _detail : _state.EndDetail,
                    End = _state.End is GpuRunEnd.Refused ? null : _state.End,
                    Fault = _fault,
                    Batches = _batches,
                    CheckedValues = _checked,
                    Mismatches = _mismatches,
                    Iterations = _iterations,
                    StartCelsius = _watch?.StartCelsius,
                    MaxCelsius = _watch?.MaxCelsius,
                    Heat = _state.Heat,
                    PermittedDispatches = _state.PermittedDispatches,
                    AbandonedTemperatureReads = _reader?.AbandonedReads ?? 0,
                    RanOnSoftware = _software,
                    Started = _runStarted,
                    RunSeconds = _runStarted ? clock.Elapsed(_runStart).TotalSeconds : 0,
                    MeasuredSeconds = Math.Max(0, _lastAt - _measureFrom),
                    MeasuredWork = _work,
                    BusySeconds = _busy,
                    Samples = CompleteSeconds(),
                    EndConfirmed = confirmed,
                    StopTook = stopTook,
                    ComAcquired = _ledger.Acquired,
                    ComReleased = _ledger.Released,
                };
            }

            _reader?.Dispose();
            return result;
        }

        // The whole seconds of work since the first dispatch (the caller holds the lock). The second the end cut short is not counted.
        private double[] CompleteSeconds()
        {
            var whole = Math.Min(_bins.Count, (int)Math.Floor(_lastAt));
            return whole <= 0 ? [] : [.. _bins.Take(whole)];
        }

        // Progress for the caller, on the supervising thread: "started" once, then about every second while the run is on.
        private void Observe()
        {
            if (observer is null)
            {
                return;
            }

            try
            {
                bool started;
                long runStart;
                double work;
                lock (_gate)
                {
                    started = _runStarted;
                    runStart = _runStart;
                    work = _work;
                }

                if (!started || _state.End is not null)
                {
                    return;
                }

                var seconds = Math.Min(clock.Elapsed(runStart).TotalSeconds, options.Duration.TotalSeconds);
                if (!_announced)
                {
                    _announced = true;
                    observer.Started?.Invoke();
                    return;
                }

                if (seconds - _lastTickSeconds < 1.0)
                {
                    return;
                }

                double? rate = work <= 0 ? null : (work - _lastTickWork) / (seconds - _lastTickSeconds);
                _lastTickSeconds = seconds;
                _lastTickWork = work;
                observer.Tick?.Invoke(seconds, rate);
            }
            catch (Exception)
            {
                // A handler of the caller must not be able to stop the supervisor: the run goes on and ends by its own rules.
            }
        }

        // From the end being decided to the owner thread being done, on the run's clock (the later reading is taken last, so the difference is never short).
        private bool OwnerEndedInside()
        {
            var sinceOwner = clock.Elapsed(Volatile.Read(ref _ownerDoneAt));
            var sinceEnd = clock.Elapsed(_state.EndedAt);
            return sinceEnd - sinceOwner <= _limits.Stop + TimeSpan.FromMilliseconds(50);
        }

        // The supervisor's rules: the time is up, or a native call has been inside longer than its deadline.
        private void Supervise()
        {
            string? op;
            long since;
            TimeSpan deadline;
            bool started;
            long runStart;
            lock (_gate)
            {
                op = _phaseOp;
                since = _phaseSince;
                deadline = _phaseDeadline;
                started = _runStarted;
                runStart = _runStart;
            }

            if (started && clock.Elapsed(runStart) >= options.Duration)
            {
                _state.TryFinish(GpuRunEnd.Completed, "the time was up");
            }

            if (op is not null && clock.Elapsed(since) > deadline + _limits.WatchdogGrace)
            {
                // Before the device exists a call that does not return is the temperature or the target being unavailable (a refusal), not a device that
                // timed out. Only a call into the device that does not return is a device fault.
                switch (op)
                {
                    case "nvml":
                        Refuse(GpuStartRefusal.NoStartReading, "NVML did not return", timedOut: true);
                        break;
                    case "target" or "device":
                        Refuse(GpuStartRefusal.TargetRefused, $"{op} did not return", GpuTargetRefusal.EnumerationIncomplete, timedOut: true);
                        break;
                    default:
                        _state.TryFinish(GpuRunEnd.DeviceFault, $"{op} did not return");
                        break;
                }
            }
        }

        private void Enter(string op, TimeSpan deadline)
        {
            lock (_gate)
            {
                _phaseOp = op;
                _phaseSince = clock.Timestamp;
                _phaseDeadline = deadline;
            }
        }

        private void Leave()
        {
            lock (_gate)
            {
                _phaseOp = null;
            }
        }

        // The first refusal stands (the supervisor's watchdog and the owner thread may both have one to give).
        private void Refuse(GpuStartRefusal refusal, string detail, GpuTargetRefusal? target = null, bool timedOut = false)
        {
            lock (_gate)
            {
                if (_released || _refusal != GpuStartRefusal.None)
                {
                    return;
                }

                _refusal = refusal;
                _detail = detail;
                _targetRefusal = target;
                _timedOut = timedOut;
            }

            // The refusal is the end: a stop that comes later (the device is still being given back) cannot replace it. A stop that came first stands.
            _state.TryFinish(GpuRunEnd.Refused, detail);
        }

        private void Fault(GpuCallResult call)
        {
            lock (_gate)
            {
                if (!_released)
                {
                    _fault ??= call;
                }
            }

            _state.TryFinish(GpuRunEnd.DeviceFault, call.ToString());
        }

        private void Own()
        {
            try
            {
                var compute = Start();
                if (compute is not null)
                {
                    Work(compute);
                }
            }
            catch (GpuDeviceException ex)
            {
                Failed(ex.What, $"{ex.What} 0x{ex.HResult:X8}", ex.HResult);
            }
            catch (Exception ex)
            {
                if (_compute is null)
                {
                    // No device yet and not Direct3D's own failure (NVML, the match, DXGI): the card could not be matched (DESIGN-D 4.2), not a lost device.
                    Refuse(GpuStartRefusal.TargetRefused, ex.GetType().Name, GpuTargetRefusal.EnumerationIncomplete);
                }
                else
                {
                    Failed("owner", ex.GetType().Name, 0);
                }
            }
            finally
            {
                try
                {
                    // Only this thread releases the device, and only now: also after a stop, a fault, a failure half way through the start, or a seal made while it was away.
                    _compute?.Dispose();
                }
                catch (Exception)
                {
                    // Nothing is left to report to: the run was decided before this.
                }

                Volatile.Write(ref _ownerDoneAt, clock.Timestamp);
                _ownerDone.Set();
            }
        }

        // A failure on the owner thread: before the watch started it is a refusal to start; after, the end of the run.
        // Only an HRESULT that says the card was lost is "lost": any other error is a failure with no code of its own.
        private void Failed(string what, string detail, int hresult)
        {
            bool started;
            var call = new GpuCallResult(D3D11Compute.IsDeviceLost(hresult) ? GpuCallStatus.DeviceLost : GpuCallStatus.Failed, hresult, 0, what);
            lock (_gate)
            {
                started = _runStarted;
                if (!started && !_released && call.Status == GpuCallStatus.DeviceLost)
                {
                    _fault ??= call;
                }
            }

            if (started)
            {
                Fault(call);
            }
            else
            {
                Refuse(GpuStartRefusal.DeviceCreateFailed, detail);
            }
        }

        // Everything before the first dispatch. Returns the device when the run may start, null (with the refusal set) when it may not.
        private IGpuCompute? Start()
        {
            Enter("nvml", _limits.Startup);
            var source = session.OpenTemperature(target);
            Leave();
            if (_state.End is not null)
            {
                return null; // the end was decided while NVML was being opened (a stop, or the watchdog's refusal): nothing more is started
            }

            if (source is null)
            {
                Refuse(GpuStartRefusal.TargetRefused, "NVML is not available", GpuTargetRefusal.NvmlUnavailable);
                return null;
            }

            var reader = new GpuTemperatureReader(source);
            var watch = new GpuTemperatureWatch(reader, clock, _state);
            lock (_gate)
            {
                _reader = reader;
                _watch = watch;
            }

            var first = watch.CheckStart(_limits.StartRead, _state.StopToken);
            if (first.Result != GpuStartCheckResult.Ok)
            {
                RefuseTemperature(first, GpuStartRefusal.TooHotBeforeDevice);
                return null;
            }

            Enter("target", _limits.Startup);
            var verified = session.Verify(target);
            Leave();
            if (_state.End is not null)
            {
                return null;
            }

            if (!verified.Ok)
            {
                Refuse(GpuStartRefusal.TargetRefused, verified.Detail, verified.Refusal);
                return null;
            }

            Enter("device", _limits.Startup);
            var created = session.CreateCompute(target, options.Groups, _ledger);
            Leave();
            if (created.Compute is null)
            {
                Refuse(GpuStartRefusal.TargetRefused, created.Detail, created.Refusal);
                return null;
            }

            var compute = created.Compute;
            _compute = compute;
            if (_state.End is not null)
            {
                return compute; // made after the end was decided: no check, no dispatch, only the owner thread's clean-up
            }

            var identity = compute.Identity;
            lock (_gate)
            {
                _software = identity.IsSoftware;
            }

            if (identity.Luid != target.Luid || identity.IsSoftware != options.ExpectSoftware)
            {
                Refuse(GpuStartRefusal.DeviceMismatch, $"the device is {identity.Luid.Text} (software {identity.IsSoftware}), the target is {target.Luid.Text}");
                return compute;
            }

            var second = watch.CheckStart(_limits.StartRead, _state.StopToken);
            if (second.Result != GpuStartCheckResult.Ok)
            {
                RefuseTemperature(second, GpuStartRefusal.TooHotBeforeFirstDispatch);
                return compute;
            }

            Leave();
            lock (_gate)
            {
                _runStart = clock.Timestamp;
                _runStarted = true;
            }

            _monitor = new Thread(watch.Run) { IsBackground = true, Name = "PCMieru.GpuWatch" };
            _monitor.Start();
            return compute;
        }

        private void RefuseTemperature(GpuStartCheck check, GpuStartRefusal tooHot)
        {
            if (check.Result == GpuStartCheckResult.TooHot)
            {
                Refuse(tooHot, $"{check.Celsius:0} C at the start");
            }
            else
            {
                Refuse(GpuStartRefusal.NoStartReading, $"no valid temperature reading ({check.Status})");
            }
        }

        private void Work(IGpuCompute compute)
        {
            bool ok;
            lock (_gate)
            {
                ok = _refusal == GpuStartRefusal.None;
            }

            if (!ok)
            {
                return;
            }

            var iterations = Calibrate(compute);
            if (iterations == 0)
            {
                return;
            }

            lock (_gate)
            {
                _iterations = iterations;
                _measureFrom = clock.Elapsed(_runStart).TotalSeconds;
                _lastAt = _measureFrom;
                _measuring = true;
            }

            var seed = 1u;
            var lastCheck = 0L;
            var checkedOnce = false;
            while (!_state.StopToken.IsCancellationRequested)
            {
                if (clock.Elapsed(_runStart) >= options.Duration)
                {
                    _state.TryFinish(GpuRunEnd.Completed, "the time was up");
                    return;
                }

                if (!Batch(compute, seed, iterations, out _))
                {
                    return;
                }

                if (!checkedOnce || clock.Elapsed(lastCheck) >= options.VerifyEvery)
                {
                    if (!Verify(compute, seed, iterations))
                    {
                        return;
                    }

                    checkedOnce = true;
                    lastCheck = clock.Timestamp;
                }

                seed++;
                var rest = Rest();
                if (rest > TimeSpan.Zero && clock.WaitCancelled(rest, _state.StopToken))
                {
                    return;
                }
            }
        }

        // The rest after a batch, kept on the totals of the measured run and not on the last batch alone: busy / Duty is how long the run should have
        // taken by now, and what is left of it after the time that really passed is the rest. Everything that is not a dispatch call counts as time
        // passed (the answer check, the timer's overshoot, the waits for a permit, the loop itself), so what an earlier rest or batch lost is made up by
        // this one, and the busy share of the measured time comes to Duty and, but for the batch that has just ended, does not go over it. Zero or
        // below: the run is behind, and the next batch starts at once. A stall is not paid back in full (MaxCatchUp): a long stretch of batches with no rest
        // at all is not the load that was asked for either, so what is owed beyond that is let go and the run ends a little under Duty.
        private TimeSpan Rest()
        {
            double busy;
            double from;
            lock (_gate)
            {
                busy = _busy;
                from = _measureFrom;
            }

            var behind = clock.Elapsed(_runStart).TotalSeconds - from - busy / Math.Max(0.05, options.Duty) - _letGo;
            if (behind > MaxCatchUp)
            {
                _letGo += behind - MaxCatchUp;
                behind = MaxCatchUp;
            }

            return behind >= 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)(-behind * TimeSpan.TicksPerSecond));
        }

        // 64 iterations to start (the old port's), doubling to 5 ms, then scaled to the target batch. Every dispatch here asks permission first.
        private uint Calibrate(IGpuCompute compute)
        {
            uint iterations = 64;
            if (!Batch(compute, 1, iterations, out var took))
            {
                return 0;
            }

            while (took.TotalMilliseconds < 5 && iterations < (1u << 20))
            {
                iterations *= 2;
                if (!Batch(compute, 1, iterations, out took))
                {
                    return 0;
                }
            }

            if (took.TotalMilliseconds <= 0)
            {
                return iterations;
            }

            var scaled = iterations * options.TargetBatch.TotalMilliseconds / took.TotalMilliseconds;
            return (uint)Math.Clamp(scaled, 16, 1 << 22);
        }

        // One dispatch, with permission first. False when the run is over (stopped, a fault, or the end was decided while it waited for a reading).
        private bool Batch(IGpuCompute compute, uint seed, uint iterations, out TimeSpan took)
        {
            took = TimeSpan.Zero;
            while (!_state.TryPermitDispatch())
            {
                if (_state.End is not null || _state.StopToken.IsCancellationRequested)
                {
                    return false;
                }

                // A reading is missing: new work waits for a fresh safe value (or for the end).
                clock.WaitCancelled(TimeSpan.FromMilliseconds(25), _state.StopToken);
            }

            var started = clock.Timestamp;
            Enter("dispatch", _limits.Dispatch);
            var call = compute.Dispatch(seed, iterations, _limits.Dispatch);
            Leave();
            took = clock.Elapsed(started);
            if (!call.Ok)
            {
                Fault(call);
                return false;
            }

            lock (_gate)
            {
                if (!_released)
                {
                    _batches++;
                    if (_measuring)
                    {
                        var at = clock.Elapsed(_runStart).TotalSeconds;
                        var billions = compute.Elements * (double)iterations / 1e9;
                        var bin = (int)Math.Floor(at);
                        while (_bins.Count <= bin)
                        {
                            _bins.Add(0);
                        }

                        _bins[bin] += billions;
                        _work += billions;
                        _busy += took.TotalSeconds;
                        _lastAt = at;
                    }
                }
            }

            return true;
        }

        // Up to 256 values of the batch just made against the CPU's. A wrong value is recorded and ends the run.
        private bool Verify(IGpuCompute compute, uint seed, uint iterations)
        {
            if (_state.StopToken.IsCancellationRequested)
            {
                return false; // the end is decided: nothing more is asked of the device, a read-back included
            }

            Enter("readback", _limits.Readback);
            var call = compute.ReadBack(options.VerifyCount, _limits.Readback, out var values);
            Leave();
            if (!call.Ok)
            {
                Fault(call);
                return false;
            }

            var wrong = 0;
            for (uint i = 0; i < values.Length; i++)
            {
                if (values[i] != D3D11Compute.Reference(i, seed, iterations))
                {
                    wrong++;
                }
            }

            lock (_gate)
            {
                if (!_released)
                {
                    _checked += values.Length;
                    _mismatches += wrong;
                }
            }

            if (wrong > 0)
            {
                _state.TryFinish(GpuRunEnd.ComputeMismatch, $"{wrong} of {values.Length} values differ from the CPU's");
                return false;
            }

            return true;
        }
    }
}
