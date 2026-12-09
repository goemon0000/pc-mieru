using PcMieru.Core.Collection;

namespace PcMieru.Gui;

/// <summary>
/// The window's view of the one sampler: Core's <see cref="SamplerLoop"/> takes the samples on its own thread, and this class
/// hands each snapshot to whoever listens, on the UI thread. It owns no timer and never samples while the loop is running, so a
/// report built at the same time reads the same history instead of shortening the loop's deltas. If the UI is busy the
/// newest snapshot replaces the one that was waiting (the list gets slower, not a growing queue).
/// The user picks the interval and may pause; the window asks for slow mode while minimized (5 s, never faster than the
/// user's own choice). After a pause the loop drops the baseline itself; after a system sleep this does, so the first
/// sample afterwards shows "not collected" for rates instead of an average over the gap.
/// </summary>
internal sealed class SnapshotPump : IDisposable
{
    public const int HistoryLength = SamplerLoop.HistoryLength;

    /// <summary>The interval used while minimized or hidden (the loop's own value).</summary>
    public const int SlowIntervalMs = 5000;

    /// <summary>How long <see cref="TickAsync"/> waits for the loop before it gives up and lets the next beat show the result.</summary>
    private static readonly TimeSpan TickTimeout = TimeSpan.FromSeconds(10);

    private readonly SamplerLoop _loop;
    private readonly ISnapshotSource _source;
    private readonly ISamplerControl _settings;
    private readonly Control _ui;
    private readonly List<Snapshot> _history = [];
    private readonly List<TaskCompletionSource> _waiters = [];
    private readonly CancellationTokenSource _cancel = new();
    private int _intervalMs;
    private bool _started;
    private bool _powerHooked;
    private bool _disposed;
    private Snapshot? _pending;

    public SnapshotPump(PcMieruServices services, int intervalMs = 1000)
        : this(services.Sampler, services.Snapshots, intervalMs)
    {
    }

    public SnapshotPump(SamplerLoop loop, ISnapshotSource source, int intervalMs = 1000)
    {
        _loop = loop;
        _source = source;
        _settings = loop.Control;
        _intervalMs = GuiSettings.Snap(intervalMs);
        _settings.Interval = TimeSpan.FromMilliseconds(_intervalMs);

        // Built on the UI thread: the loop's events come from a pool thread and are posted back through this handle.
        _ui = new Control();
        _ = _ui.Handle;
        _loop.Sampled += OnLoopSampled;
        _loop.Failed += OnLoopFailed;
    }

    public event Action<Snapshot>? Sampled;

    public event Action<Exception>? Failed;

    /// <summary>Raised when interval, pause or slow mode changed (the status bar and Settings listen).</summary>
    public event Action? StateChanged;

    public Snapshot? Latest { get; private set; }

    /// <summary>Oldest first, at most <see cref="HistoryLength"/> entries. Only the UI thread reads or writes it.</summary>
    public IReadOnlyList<Snapshot> History => _history;

    /// <summary>True while the loop is sampling: started, not paused.</summary>
    public bool Running => _started && !_settings.Paused && _loop.Running;

    public bool Paused => _settings.Paused;

    public bool SlowMode => _settings.Minimized;

    /// <summary>The interval the user chose.</summary>
    public int IntervalMs => _intervalMs;

    /// <summary>The interval actually in force (slow mode raises it to 5 s, never lowers it).</summary>
    public int EffectiveIntervalMs => (int)_settings.EffectiveInterval.TotalMilliseconds;

    /// <summary>
    /// The period the sampler loop waits between samples right now, in milliseconds: the recording's own while a recording holds a lease (the user's
    /// interval and slow mode do not show it), otherwise the same as <see cref="EffectiveIntervalMs"/>. Read only.
    /// </summary>
    public int LoopPeriodMs => (int)_loop.EffectivePeriod.TotalMilliseconds;

    /// <summary>How many recording leases the loop holds right now (0: nothing is recording). Read only.</summary>
    public int RecordingLeases => _loop.LeaseCount;

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        HookPower();
        _history.Clear();
        _loop.Start(); // resets the baseline; a paused loop waits for the resume
        StateChanged?.Invoke();
    }

    /// <summary>Stops delivering. The loop itself belongs to the services and stops with them.</summary>
    public void Stop()
    {
        _started = false;
        Interlocked.Exchange(ref _pending, null);
        CompleteWaiters();
        StateChanged?.Invoke();
    }

    public void SetInterval(int intervalMs)
    {
        var snapped = GuiSettings.Snap(intervalMs);
        if (snapped == _intervalMs)
        {
            return;
        }

        _intervalMs = snapped;
        _settings.Interval = TimeSpan.FromMilliseconds(snapped);
        StateChanged?.Invoke();
    }

    public void SetPaused(bool paused)
    {
        if (_settings.Paused == paused)
        {
            return;
        }

        _settings.Paused = paused; // the loop drops its baseline when it sees the resume
        if (!paused && _started)
        {
            _loop.RequestSampleNow();
        }

        StateChanged?.Invoke();
    }

    public void SetSlowMode(bool slow)
    {
        if (_settings.Minimized == slow)
        {
            return;
        }

        _settings.Minimized = slow;
        if (!slow && _started)
        {
            _loop.RequestSampleNow(); // back to the normal beat: show something current at once
        }

        StateChanged?.Invoke();
    }

    /// <summary>
    /// Asks for a sample now (after an action, F5) and returns once it has been delivered, on the caller's UI context.
    /// Paused, the loop takes nothing, so one sample is taken here instead (nobody else is sampling then), unless a recording keeps the loop
    /// sampling: then nothing is taken here (a second sampler would put an off-beat row into the recording) and the loop is asked to show its
    /// NEXT sample to the window, which is delivered here; the window stays paused and the samples after it are not shown. Before
    /// <see cref="Start"/> there is nothing to refresh.
    /// </summary>
    public async Task TickAsync()
    {
        if (!_started || _disposed || _cancel.IsCancellationRequested)
        {
            return;
        }

        if (_settings.Paused)
        {
            await RefreshWhilePausedAsync().ConfigureAwait(true);
            return;
        }

        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiters.Add(waiter);
        _loop.RequestSampleNow();
        try
        {
            await waiter.Task.WaitAsync(TickTimeout, _cancel.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // The next beat delivers it; a refresh that finds the sampler stuck must not hang the window.
        }
        finally
        {
            _waiters.Remove(waiter);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _started = false;
        _loop.Sampled -= OnLoopSampled;
        _loop.Failed -= OnLoopFailed;
        if (_powerHooked)
        {
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _powerHooked = false;
        }

        _cancel.Cancel();
        CompleteWaiters();
        _ui.Dispose();
        _cancel.Dispose();
    }

    /// <summary>
    /// F5 on a paused window. While a recording keeps the loop sampling (1 s, for the recorder) the loop is asked to show its next sample here and
    /// that one is awaited: a second sample taken on this thread would shorten the loop's deltas and put an off-beat row into the recording.
    /// With no recording nobody samples, so the one sample is taken here, under the loop's own gate (a lease taken at this moment makes the loop wait
    /// for it, and a lease already held makes this ask the loop instead). The two are decided by the loop, never by a flag read here.
    /// </summary>
    private async Task RefreshWhilePausedAsync()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(waiter);
            try
            {
                if (_loop.TryRequestShowWhilePaused())
                {
                    await waiter.Task.WaitAsync(TickTimeout, _cancel.Token).ConfigureAwait(true);
                    return;
                }
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                return; // the recording ended before its next sample, or the sampler is stuck: the window just stays as it is
            }
            finally
            {
                _ = _waiters.Remove(waiter);
            }

            if (await SampleWhilePausedAsync().ConfigureAwait(true))
            {
                return;
            }

            // A lease was taken between the two questions: the loop is sampling now, ask it.
        }
    }

    /// <summary>One sample here for a paused window nobody else samples for. False when a recording lease turned up first (nothing was sampled).</summary>
    private async Task<bool> SampleWhilePausedAsync()
    {
        try
        {
            if (await _loop.TrySampleWhilePausedAsync(_cancel.Token).ConfigureAwait(true) is not { } snapshot)
            {
                return false;
            }

            Deliver(snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Failed?.Invoke(ex);
        }

        return true;
    }

    // Pool thread. Only the newest snapshot waits for the UI thread.
    private void OnLoopSampled(Snapshot snapshot)
    {
        if (Interlocked.Exchange(ref _pending, snapshot) is null)
        {
            Post(DeliverPending);
        }
    }

    private void OnLoopFailed(Exception exception) =>
        Post(() =>
        {
            if (_started)
            {
                Failed?.Invoke(exception);
            }

            CompleteWaiters();
        });

    private void DeliverPending()
    {
        if (Interlocked.Exchange(ref _pending, null) is { } snapshot && _started)
        {
            Deliver(snapshot);
        }
    }

    private void Deliver(Snapshot snapshot)
    {
        Latest = snapshot;
        _history.Add(snapshot);
        if (_history.Count > HistoryLength)
        {
            _history.RemoveAt(0);
        }

        Sampled?.Invoke(snapshot);
        CompleteWaiters();
    }

    private void CompleteWaiters()
    {
        foreach (var waiter in _waiters.ToArray())
        {
            waiter.TrySetResult();
        }
    }

    private void Post(Action action)
    {
        try
        {
            if (!_disposed && _ui.IsHandleCreated && !_ui.IsDisposed)
            {
                _ = _ui.BeginInvoke(action);
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
            // The window handle went away while the loop was still delivering: shutdown.
        }
    }

    private void HookPower()
    {
        if (_powerHooked)
        {
            return;
        }

        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _powerHooked = true;
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume && _started)
        {
            // SystemEvents' thread. The reset only raises a flag the next sample reads, so any thread may do it.
            _source.ResetBaseline();
        }
    }
}
