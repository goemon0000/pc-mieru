using System.ComponentModel;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Core.Hardware.Sensors;

/// <summary>Timings of <see cref="SensorHostClient"/>. The defaults are the product's; tests shorten them.</summary>
internal sealed record SensorHostOptions
{
    public static readonly SensorHostOptions Default = new();

    /// <summary>No line for this long means SensorHost (or a vendor driver inside it) is hung: kill and restart.</summary>
    public TimeSpan StaleAfter { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>How long a read waits for the very first reading of a freshly launched SensorHost.</summary>
    public TimeSpan FirstReadingWait { get; init; } = TimeSpan.FromSeconds(4);

    public TimeSpan BackoffStart { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan BackoffMax { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>SensorHost is stopped when nobody asked for a reading for this long, and started again by the next ask.</summary>
    public TimeSpan IdleStopAfter { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often the watchdog looks. Zero turns the timer off (tests call Tick themselves).</summary>
    public TimeSpan WatchdogInterval { get; init; } = TimeSpan.FromMilliseconds(500);
}

/// <summary>
/// <see cref="ISensorClient"/> that talks to PCMieru.SensorHost.exe. NVML and ADLX are loaded only inside that process: when a vendor
/// driver hangs, this side notices that no line arrived for six seconds, kills the process and starts a new one (waiting 1, 2, 4 ... 30 s
/// between failed starts). The process is launched by the first read, not at construction, so a program that never asks for GPU
/// sensors never starts it. A reading older than the timeout is never returned as if it were current.
/// While a one-second lease is held (<see cref="AcquireOneSecondLease"/>) the process is asked for a frame every second instead of every two,
/// and a process started or restarted meanwhile starts at one second.
/// </summary>
public sealed partial class SensorHostClient : ISensorClient, IFramedSensorClient, ISensorCadence
{
    private const string Src = "sensorhost";

    private readonly ISensorProcessFactory _factory;
    private readonly SensorHostOptions _options;
    private readonly Func<long> _nowMs;
    private readonly object _gate = new();

    /// <summary>Only ever held for a handful of instructions (never across a launch or a kill): it orders "read the count, tell the child" so the last word the child gets is the current one.</summary>
    private readonly object _pushGate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Timer? _watchdog;

    // Written under _gate, read without it (the lease calls and PushPeriod must not wait for a launch or a kill).
    private volatile ISensorProcess? _process;
    private volatile bool _restarting;
    private long _startedAt;
    private long _lastFrameAt = -1;
    private Value<IReadOnlyList<GpuSensorReading>>? _latest;
    private SourceOrigin? _latestOrigin;
    private SourceGap _gap = SourceGap.NotStarted;
    private long _generation;
    private int _leases; // Interlocked: taken and given back without _gate
    private string? _incompatible;
    private TaskCompletionSource _firstFrame = NewSignal();
    private int _failures;
    private long _nextStartAt;
    private string _problem = "SensorHost has not been started";
    private bool _missing;
    private bool _wanted;
    private long _lastAskedAt;
    private bool _disposed;

    // The GPU detail subscription (SPEC-1208 3.3). Its own small lock, taken for a handful of instructions and never across a launch or a
    // kill, so a UI thread that subscribes or leaves the detail view never waits on the child. Lock order: _gate, then _detailGate.
    private readonly object _detailGate = new();
    private string? _detailTarget;
    private GpuDetailReading? _latestDetail;
    private SourceOrigin? _detailOrigin;
    private long _detailAt = -1;
    private string? _detailProblem;

    // Circuit breaker for the detail: a host that died or stalled while a detail target was active may have been brought down by that very
    // detail read (a vendor call that hangs or crashes), and asking the next host for the same GPU would loop restart -> crash. The first such
    // failure puts the target here for the rest of this client's life; it is not pushed to any later host and its detail says why.
    private readonly HashSet<string> _detailBlocked = new(StringComparer.Ordinal);

    // Which GPU to blame when the host stops. Normally the one subscribed at that moment, but the target may have been switched while the old one
    // was still being read, and the host says which GPU hung: its first "the detail read did not finish" detail (all values Timeout) names the GPU
    // whose read it was. Per host process; cleared when a host starts and when it stops. Under _detailGate.
    private string? _hungDetailGpu;

    /// <summary>The reason shown in place of the detail of a GPU whose detail was switched off after a host restart.</summary>
    internal const string DetailDisabledReason = "detail-disabled-after-host-restart: SensorHost stopped while the detail of this GPU was being read, so it is not asked again until the app is restarted";

    /// <param name="exePath">PCMieru.SensorHost.exe. By default the one next to the running program.</param>
    public SensorHostClient(string? exePath = null)
        : this(new SystemSensorProcessFactory(exePath ?? SystemSensorProcessFactory.DefaultPath()), SensorHostOptions.Default)
    {
    }

    internal int? LivePid
    {
        get
        {
            lock (_gate)
            {
                return _process?.LivePid;
            }
        }
    }

    internal SensorHostClient(ISensorProcessFactory factory, SensorHostOptions options, Func<long>? nowMs = null, TimeProvider? displayTime = null)
    {
        _factory = factory;
        _options = options;
        _nowMs = nowMs ?? (static () => Environment.TickCount64);
        _displayTime = displayTime ?? TimeProvider.System;
        if (options.WatchdogInterval > TimeSpan.Zero)
        {
            _watchdog = new Timer(_ => Tick(), null, options.WatchdogInterval, options.WatchdogInterval);
        }
    }

    /// <summary>The number of failed launches, hangs and exits in a row. Zero while readings are arriving.</summary>
    internal int ConsecutiveFailures
    {
        get
        {
            lock (_gate)
            {
                return _failures;
            }
        }
    }

    internal bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _process is not null;
            }
        }
    }

    /// <summary>The period (ms) currently requested from SensorHost: 1000 while a one-second lease is held, otherwise 2000. Never waits for the gate.</summary>
    int IFramedSensorClient.RequestedPeriodMs => RequestedPeriod();

    /// <summary>True from the moment the child was stopped after a failure (a hang, an exit, a failed start) until the first frame of the next one.</summary>
    bool IFramedSensorClient.IsHostRestarting => _restarting;

    public async Task<Value<IReadOnlyList<GpuSensorReading>>> ReadGpuAsync(CancellationToken ct = default) =>
        (await ReadFramedAsync(ct).ConfigureAwait(false)).Gpus;

    Task<GpuSensorView> IFramedSensorClient.ReadGpuFramedAsync(CancellationToken ct) => ReadFramedAsync(ct);

    /// <summary>
    /// Never takes <c>_gate</c>: a launch (starting a process) and a kill both run under it and can take a while, and the caller is the recorder's
    /// thread, which must not wait for them. The running child changes at its next sampling boundary; a child that is being launched right now gets
    /// the period when its launch ends (<see cref="StartIfDueLocked"/> reads the count again), and one that dies is restarted at the then-current one.
    /// </summary>
    public IDisposable AcquireOneSecondLease()
    {
        if (Interlocked.Increment(ref _leases) == 1)
        {
            PushPeriod();
        }

        return new CadenceLease(this);
    }

    private void ReleaseLease()
    {
        int seen;
        do
        {
            seen = Volatile.Read(ref _leases);
            if (seen == 0)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref _leases, seen - 1, seen) != seen);

        if (seen == 1)
        {
            PushPeriod();
        }
    }

    private int RequestedPeriod() => Volatile.Read(ref _leases) > 0 ? SensorCadence.FastMs : SensorCadence.SlowMs;

    /// <summary>Tells the running child the period that is requested NOW. The count is read inside the gate, so two pushes that cross each other leave the child with the latest.</summary>
    private void PushPeriod()
    {
        lock (_pushGate)
        {
            try
            {
                _process?.SetPeriod(RequestedPeriod()); // never waits (latest wins); a process that is gone drops it
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
            {
                // The child is being torn down; the watchdog restarts it, and a start reads the count.
            }
        }
    }

    /// <summary>The GPU the detail is being read for right now, or null. For tests and the status line.</summary>
    internal string? DetailTarget
    {
        get
        {
            lock (_detailGate)
            {
                return _detailTarget;
            }
        }
    }

    void IFramedSensorClient.SetGpuDetail(string? gpuId)
    {
        lock (_detailGate)
        {
            var target = gpuId is not null && GpuDetailTarget.IsValidId(gpuId) ? gpuId : null;
            if (string.Equals(target, _detailTarget, StringComparison.Ordinal))
            {
                return;
            }

            _detailTarget = target;
            ClearDetailLocked();
            PushDetailLocked();
        }
    }

    /// <summary>True when the detail of this GPU was switched off after a host restart. For tests and the status line.</summary>
    internal bool IsDetailDisabled(string gpuId)
    {
        lock (_detailGate)
        {
            return _detailBlocked.Contains(gpuId);
        }
    }

    Task<GpuDetailView> IFramedSensorClient.ReadGpuDetailAsync(string gpuId, CancellationToken ct) =>
        ReadGpuDetailAsync(gpuId, allowUnsupportedBase: false, ct);

    // IGCL detail is identified directly by DXGI LUID. The independent NVML/ADLX base
    // frame can be unsupported on an Intel-only PC, while still carrying valid detail.
    internal Task<GpuDetailView> ReadIntelGpuDetailAsync(string gpuId, CancellationToken ct) =>
        ReadGpuDetailAsync(gpuId, allowUnsupportedBase: true, ct);

    private async Task<GpuDetailView> ReadGpuDetailAsync(string gpuId, bool allowUnsupportedBase, CancellationToken ct)
    {
        // The same ask as a plain read: it starts SensorHost if needed, counts as "somebody is looking" for the idle stop, and never waits
        // on a native call (only on the arrival of a frame, bounded by FirstReadingWait).
        var view = await ReadFramedAsync(ct).ConfigureAwait(false);
        lock (_detailGate)
        {
            if (_detailBlocked.Contains(gpuId))
            {
                // Said before anything else: a host that is down because of this detail must not hide the reason behind "restarting".
                // Unsupported, not Error: the app has chosen not to ask (a standing state until restart), nothing is failing now and a retry is pointless.
                return new GpuDetailView(null, ValueStatus.Unsupported, DetailDisabledReason, view.Origin);
            }
        }

        if (view.Gpus.Status != ValueStatus.Ok
            && !(allowUnsupportedBase && view.Gpus.Status == ValueStatus.Unsupported && view.Origin.Frame is not null))
        {
            return new GpuDetailView(null, view.Gpus.Status, view.Gpus.Detail ?? "SensorHost gave no GPU reading", view.Origin);
        }

        lock (_detailGate)
        {
            if (!string.Equals(_detailTarget, gpuId, StringComparison.Ordinal))
            {
                return new GpuDetailView(null, ValueStatus.NotCollected, "the detail of this GPU was not requested", view.Origin);
            }

            if (_latestDetail is not { } detail || _detailOrigin is not { } origin)
            {
                return new GpuDetailView(null, _detailProblem is null ? ValueStatus.NotCollected : ValueStatus.Error, _detailProblem ?? "waiting for the first GPU detail", view.Origin);
            }

            if (_nowMs() - _detailAt > (long)_options.StaleAfter.TotalMilliseconds)
            {
                // No detail for a while although frames come (the host stopped taking it): the old numbers are not shown as current.
                return new GpuDetailView(null, ValueStatus.Timeout, "the GPU detail has not been updated for " + _options.StaleAfter.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s", origin);
            }

            return new GpuDetailView(detail, ValueStatus.Ok, string.Empty, origin);
        }
    }

    private void ClearDetailLocked()
    {
        _latestDetail = null;
        _detailOrigin = null;
        _detailAt = -1;
        _detailProblem = null;
    }

    /// <summary>Tells the running child which GPU's detail is wanted now (or none). Caller holds <c>_detailGate</c>; never waits.</summary>
    private void PushDetailLocked()
    {
        try
        {
            // A target the breaker has switched off is not sent to any host (the running one is told "off").
            var target = _detailTarget is { } wanted && _detailBlocked.Contains(wanted) ? null : _detailTarget;
            _process?.SetDetailTarget(target);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
        {
            // The child is being torn down; a start sends the target again.
        }
    }

    /// <summary>A detail that came with a frame: kept only when it is about the GPU asked for and passes the checks. Only the detail is refused, never the frame.</summary>
    private void AcceptDetail(SensorFrame frame, SourceOrigin origin, string? detailError)
    {
        lock (_detailGate)
        {
            if (_hungDetailGpu is null && frame.Detail is { } hung && IsHungMarker(hung) && GpuDetailTarget.IsValidId(hung.GpuId))
            {
                // Noted before the target check below: a hang on the GPU asked for before the last change still names the culprit.
                _hungDetailGpu = hung.GpuId;
            }

            var target = _detailTarget;
            if (frame.Detail is null && detailError is not null && target is not null)
            {
                // A detail came but did not fit this build: only it is dropped, the frame above it was already taken.
                _detailProblem = detailError;
                return;
            }

            if (frame.Detail is null || target is null || !string.Equals(frame.Detail.GpuId, target, StringComparison.Ordinal))
            {
                // No detail on this frame, nobody asked, or it is the answer to the GPU asked for before the last change: nothing to say.
                return;
            }

            var reject = GpuDetailCheck.Reject(frame.Detail, target);
            if (reject is not null)
            {
                _detailProblem = reject;
                return;
            }

            _latestDetail = frame.Detail;
            _detailOrigin = origin;
            _detailAt = _nowMs();
            _detailProblem = null;
        }
    }

    // What SensorHost writes when a detail read did not come back (GpuDetailMapper.Unavailable with Timeout): every value Timeout. A read that
    // ends normally never gives Timeout on these, so this is the host saying "this GPU's read hung".
    private static bool IsHungMarker(GpuDetailReading detail) =>
        detail.Vbios.Status == ValueStatus.Timeout
        && detail.PcieGeneration.Status == ValueStatus.Timeout
        && detail.GpuClockMhz.Status == ValueStatus.Timeout
        && detail.TemperatureC.Status == ValueStatus.Timeout;

    private GpuSensorView Missing(Value<IReadOnlyList<GpuSensorReading>> value, SourceGap gap) =>
        new(value, SourceOrigin.Missing(gap, RequestedPeriod()));

    private async Task<GpuSensorView> ReadFramedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Task wait;
        lock (_gate)
        {
            if (_disposed)
            {
                return Missing(Value.Gone<IReadOnlyList<GpuSensorReading>>(Src, "the sensor client was shut down"), SourceGap.NotStarted);
            }

            if (_incompatible is not null)
            {
                return Missing(Value.Failed<IReadOnlyList<GpuSensorReading>>(Src, _incompatible), SourceGap.ReadFailed);
            }

            if (_missing)
            {
                return Missing(Value.Unsupported<IReadOnlyList<GpuSensorReading>>(Src, _problem), SourceGap.Unsupported);
            }

            var now = _nowMs();
            _wanted = true;
            _lastAskedAt = now;
            StartIfDueLocked(now);
            if (_missing)
            {
                // The launch just found the executable missing: say so now, not only on the next ask.
                return Missing(Value.Unsupported<IReadOnlyList<GpuSensorReading>>(Src, _problem), SourceGap.Unsupported);
            }

            if (Fresh(now, out var fresh))
            {
                return fresh;
            }

            if (_process is null || _displayOnly)
            {
                return Missing(NotRunning(now), _gap);
            }

            wait = _firstFrame.Task;
        }

        // A process was launched (now or earlier) and has not produced a reading yet.
        try
        {
            await wait.WaitAsync(_options.FirstReadingWait, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }

        lock (_gate)
        {
            if (_disposed)
            {
                // Dispose woke us up: say so, instead of "not started".
                return Missing(Value.Gone<IReadOnlyList<GpuSensorReading>>(Src, "the sensor client was shut down"), SourceGap.NotStarted);
            }

            if (_incompatible is not null)
            {
                return Missing(Value.Failed<IReadOnlyList<GpuSensorReading>>(Src, _incompatible), SourceGap.ReadFailed);
            }

            var now = _nowMs();
            if (Fresh(now, out var fresh))
            {
                return fresh;
            }

            if (_process is null)
            {
                return Missing(NotRunning(now), _gap);
            }

            return Missing(
                Value.Missing<IReadOnlyList<GpuSensorReading>>(
                    ValueStatus.Timeout,
                    Src,
                    _lastFrameAt >= 0 ? "SensorHost has stopped answering and will be restarted" : "SensorHost has not produced a reading yet"),
                _lastFrameAt >= 0 ? SourceGap.HostRestart : SourceGap.NotStarted);
        }
    }

    /// <summary>One look of the watchdog. Public for tests through InternalsVisibleTo; the timer calls it twice a second.</summary>
    internal void Tick()
    {
        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                var now = _nowMs();
                var process = _process;
                if (_displayOnly)
                {
                    return; // The on-demand request has its own deadline and owns this child's cleanup.
                }

                if (_displayExchange is null && _wanted && now - _lastAskedAt >= (long)_options.IdleStopAfter.TotalMilliseconds)
                {
                    // Nobody has looked at GPU sensors for a while. This is not a failure and does not back off. Checked before the
                    // "restart a dead host" branch so a host that keeps failing is not relaunched for an app that stopped asking.
                    _wanted = false;
                    if (process is not null)
                    {
                        StopLocked("stopped because nothing asked for GPU readings", false, now);
                    }

                    return;
                }

                if (process is null)
                {
                    if (_wanted)
                    {
                        StartIfDueLocked(now);
                    }

                    return;
                }

                if (process.HasExited)
                {
                    var tail = process.StderrTail;
                    FailLocked(now, $"SensorHost exited (code {process.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}){(tail.Length > 0 ? ": " + tail : string.Empty)}");
                    return;
                }

                var reference = _lastFrameAt >= 0 ? _lastFrameAt : _startedAt;
                if (now - reference > (long)_options.StaleAfter.TotalMilliseconds)
                {
                    FailLocked(now, $"SensorHost gave no reading for {_options.StaleAfter.TotalSeconds:0.#} s and was restarted");
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The watchdog must never take the process down.
            lock (_gate)
            {
                _problem = "the SensorHost watchdog failed: " + ex.GetType().Name;
            }
        }
    }

    public void Dispose()
    {
        ISensorProcess? process;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            process = _process;
            _process = null;
            _displayExchange?.Writer.TryComplete();
            _restarting = false;
            _latest = null;
            _firstFrame.TrySetResult();
        }

        _watchdog?.Dispose();
        _lifetime.Cancel();
        if (process is not null)
        {
            // Closing the input is the polite stop; a host stuck inside a vendor driver will not notice, so it is killed after a short wait.
            process.CloseInput();
            if (!process.WaitForExit(300))
            {
                process.Kill();
            }

            process.Dispose();
        }

        _lifetime.Dispose();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool Fresh(long now, out GpuSensorView view)
    {
        if (_latest is { } latest && _latestOrigin is { } origin && _lastFrameAt >= 0 && now - _lastFrameAt <= (long)_options.StaleAfter.TotalMilliseconds)
        {
            view = new GpuSensorView(latest, origin);
            return true;
        }

        view = default;
        return false;
    }

    private Value<IReadOnlyList<GpuSensorReading>> NotRunning(long now)
    {
        var wait = Math.Max(0, _nextStartAt - now);
        var retry = wait > 0 ? $"; trying again in {Math.Ceiling(wait / 1000.0):0} s" : string.Empty;
        return Value.Failed<IReadOnlyList<GpuSensorReading>>(Src, _problem + retry);
    }

    private void StartIfDueLocked(long now)
    {
        if (_disposed || _process is not null || _missing || _incompatible is not null || now < _nextStartAt)
        {
            return;
        }

        ISensorProcess process;
        var generation = _generation + 1;
        var launchPeriod = RequestedPeriod();
        try
        {
            // A restart with a lease held starts at one second at once: the new child never runs at two seconds and waits for a request.
            process = _factory.Start(launchPeriod, generation);
        }
        catch (FileNotFoundException ex)
        {
            // Not a transient failure: retrying every second would only spend CPU. A restart of the app is what fixes a missing file.
            _missing = true;
            _problem = ex.Message;
            return;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            FailLocked(now, "SensorHost could not be started: " + ex.Message);
            return;
        }

        _ = Interlocked.Exchange(ref _process, process); // a full fence: the count is read AFTER the child is visible to PushPeriod
        _generation = generation;
        _startedAt = now;
        _lastFrameAt = -1;
        _latest = null;
        _latestOrigin = null;
        _firstFrame = NewSignal();
        _problem = "SensorHost is starting";
        _ = Task.Run(() => ReadLoopAsync(process), _lifetime.Token);
        if (RequestedPeriod() != launchPeriod)
        {
            // A lease was taken or given back while the process was being launched (the gate was held, the lease calls do not wait for it): the
            // child started at the old period, and nobody had it yet to tell. Whoever came after the line above pushes by themselves.
            PushPeriod();
        }

        // A new child knows nothing of the subscription: say again which GPU's detail is wanted, and forget what the old child gave.
        lock (_detailGate)
        {
            ClearDetailLocked();
            _hungDetailGpu = null;
            if (_detailTarget is { } wanted && !_detailBlocked.Contains(wanted))
            {
                PushDetailLocked();
            }
        }
    }

    private async Task ReadLoopAsync(ISensorProcess process)
    {
        try
        {
            while (await process.ReadLineAsync(_lifetime.Token).ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0)
                {
                    continue;
                }

                if (line.StartsWith(DisplayProtectionProtocol.Prefix, StringComparison.Ordinal))
                {
                    ReceiveDisplayProtection(process, line);
                    continue;
                }

                var ok = SensorFrameParser.TryParse(line, out var frame, out var error, out var incompatible, out var detailError);
                lock (_gate)
                {
                    if (_process != process)
                    {
                        return;
                    }

                    if (incompatible)
                    {
                        // A SensorHost of another build (old child + new parent, or the reverse). Restarting it cannot make it speak this
                        // schema, so this is a standing failure with its own words, not a silent restart loop that hides the reason.
                        _incompatible = "SensorHost does not match this app: " + error;
                        StopLocked(_incompatible, true, _nowMs());
                        return;
                    }

                    if (!ok)
                    {
                        _problem = "SensorHost wrote something unreadable: " + error;
                        continue;
                    }

                    _latest = frame!.Gpus;
                    var origin = new SourceOrigin(
                        new FrameId(frame.GenerationId > 0 ? frame.GenerationId : _generation, frame.Sequence),
                        frame.MonotonicUs,
                        frame.PeriodMs);
                    _latestOrigin = origin;
                    AcceptDetail(frame, origin, detailError);
                    _lastFrameAt = _nowMs();
                    _failures = 0;
                    _restarting = false;
                    _problem = "SensorHost is running";
                    _firstFrame.TrySetResult();
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The process went away; the watchdog notices and restarts it.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not expected. The loop ends here, so the host will be silent and the watchdog restarts it; keep the reason for the message.
            lock (_gate)
            {
                if (_process == process)
                {
                    _problem = "reading the SensorHost output failed: " + ex.GetType().Name;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (_process == process)
                {
                    // Wake anybody waiting for a first reading that will not come.
                    _firstFrame.TrySetResult();
                    _displayExchange?.Writer.TryComplete();
                }
            }
        }
    }

    /// <summary>Kills and drops the current process and schedules the next start with exponential backoff.</summary>
    private void FailLocked(long now, string reason)
    {
        StopLocked(reason, true, now);
        _failures++;
        var factor = Math.Pow(2, Math.Min(_failures - 1, 16));
        var delayMs = Math.Min(_options.BackoffMax.TotalMilliseconds, _options.BackoffStart.TotalMilliseconds * factor);
        _nextStartAt = now + (long)delayMs;
    }

    private void StopLocked(string reason, bool failure, long now)
    {
        var process = _process;
        _process = null;
        _displayOnly = false;
        _displayExchange?.Writer.TryComplete();
        _latest = null;
        _latestOrigin = null;
        _lastFrameAt = -1;
        _problem = reason;
        _gap = failure ? SourceGap.HostRestart : SourceGap.NotStarted;
        lock (_detailGate)
        {
            // A child that was told a detail target and then failed (exit, silence) is taken to have failed because of it: the first time, that
            // target is switched off for good. A standing version mismatch and a polite idle stop are not failures of the detail.
            // The GPU the host itself reported as hung is the one to blame; only without that report is it the one subscribed now (the host may
            // have stopped before it could say, and the target may be a different GPU than the one the stuck read was on: see _hungDetailGpu).
            if (failure && process is not null && _incompatible is null && (_hungDetailGpu ?? _detailTarget) is { } active)
            {
                _detailBlocked.Add(active);
            }

            _hungDetailGpu = null;
            ClearDetailLocked(); // the subscription stays; what the stopped child gave does not
        }

        _restarting = failure && _incompatible is null; // a standing mismatch is not a restart: restarting cannot cure it
        if (!failure)
        {
            _nextStartAt = now;
        }

        _firstFrame.TrySetResult();
        if (process is not null)
        {
            process.CloseInput();
            process.Kill();
            process.Dispose();
        }
    }

    /// <summary>One one-second lease. Disposing twice gives back one count only.</summary>
    private sealed class CadenceLease(SensorHostClient owner) : IDisposable
    {
        private SensorHostClient? _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.ReleaseLease();
    }
}
