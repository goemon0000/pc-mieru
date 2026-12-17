using PcMieru.Update.Feed;

namespace PcMieru.Gui;

/// <summary>Where the update of this window stands (DESIGN 2.1): one phase at a time, each with its own sentence. <see cref="Staged"/> is a state, not a run: the update is on this PC and waits for the hand-off.</summary>
internal enum UpdatePhase { Idle, Checking, Downloading, Verifying, Staged, Applying }

/// <summary>The progress the page draws: the phase, the bytes that have arrived and the size the release declares (0 until the first report), and the version it is about.</summary>
internal readonly record struct UpdateProgress(UpdatePhase Phase, long Bytes, long Total, AppVersion? Version);

/// <summary>
/// The update check of this window (DESIGN-B 3.1, 4): owns the two timers, the one check that may run at a time, and what the settings page and the status
/// bar say about it. Owned by <see cref="GuiContext"/>, like the check run: the page comes and goes while a check runs.
///
/// **What runs depends on the mode, and in Ask and Off nothing does.** No timer is made, the service is never called, no HTTP client exists. Only Notify and
/// Automatic start the timers. A choice that could not be written
/// to gui.ini is Ask (<see cref="GuiSettings.TrySaveUpdateMode"/> leaves the mode unchanged), and a choice of "off" that could not be written still stops
/// the network for the rest of this run.
///
/// What a running Notify costs while nothing is due: one 60 s timer (once) and one hourly timer; every hour a small local read of state.json by the
/// service decides that it is not time yet. A check that is due (once per 24 h) makes one HTTP client, three small requests at most, and disposes it.
///
/// **The check never runs on the UI thread** (<see cref="RunAsync"/>): the service is started with Task.Run, so its lock, its state file, its HTTP handler and the
/// proxy lookup all stay off it, and the result comes back on the UI thread. **A tick that finds nothing due says nothing**: <see cref="Changed"/> is raised only when
/// a check really ran, was asked for by the owner or changed what the page shows. The write probe of the install folder (<see cref="RefreshPlacement"/>) is
/// run by the page when it is activated, off the UI thread, and is remembered.
/// </summary>
internal sealed class UpdateController : IDisposable
{
    private readonly IUpdateService _service;
    private readonly GuiSettings _settings;
    private readonly IUpdateTimers _timers;
    private readonly Func<Placement> _placement;
    private readonly AppVersion _running;
    private readonly TimeProvider _clock;
    private readonly HashSet<AppVersion> _announced = [];
    private IDisposable? _first;
    private IDisposable? _poll;
    private CancellationTokenSource? _checking;
    private UpdateCheck? _last;
    private bool _started;
    private bool _blocked;
    private bool _disposed;
    private Placement? _placementSeen;
    private Task? _probing;

    // The run that is on: what it is doing now (Checking until the stage starts), how far the download is, and what the person did to it.
    private UpdatePhase _runPhase;
    private long _bytes;
    private long _total;
    private AppVersion? _runVersion;

    // Which way the files of this run come (WP5 3.4): the source of the last report, and whether the delta was seen in this run and the stage then went on from the full package. Both are only what the
    // stage reported; with the delta path off every report is Full and nothing here changes a sentence.
    private StageSource _source;
    private bool _fellBack;
    private bool _sawDelta;
    private bool _userCancel;
    private bool _applying;
    private bool _pressing;

    /// <param name="service">What asks the feed. The real one, a fake of the smoke run, or one that only refuses (this PC cannot say who it is).</param>
    /// <param name="settings">Holds the mode. Its <see cref="GuiSettings.UpdateMode"/> is the only place the choice lives.</param>
    /// <param name="timers">The 60 s and hourly timers. A test gives its own and fires them by hand.</param>
    /// <param name="placement">Whether an update could be put in place here (DESIGN-B 5); asked afresh every time, never remembered.</param>
    /// <param name="running">The version of this program: a candidate must be newer than it.</param>
    public UpdateController(IUpdateService service, GuiSettings settings, IUpdateTimers timers, Func<Placement> placement, AppVersion running, TimeProvider? clock = null)
    {
        _service = service;
        _settings = settings;
        _timers = timers;
        _placement = placement;
        _running = running;
        _clock = clock ?? TimeProvider.System;

        // A save that took another window's choice from disk (M2) changes what runs here: timers on or off, as for a choice made in this window.
        _settings.UpdateModeAdopted += OnModeAdopted;
    }

    /// <summary>The state of the check changed (started, finished, a mode was chosen). The settings page shows itself again.</summary>
    public event Action? Changed;

    /// <summary>A candidate that has not been announced in this run (once per version): the version and its Release page. The status bar says it quietly.</summary>
    public event Action<AppVersion, string?>? CandidateFound;

    /// <summary>A check ended with an exception the service did not turn into an answer. The status bar says it.</summary>
    public event Action<Exception>? Failed;

    public UpdateMode Mode => _settings.UpdateMode;

    /// <summary>This program's version.</summary>
    public AppVersion Running => _running;

    /// <summary>True when a check may go out in this run: the mode is Notify or Automatic and nothing said "off" for this run.</summary>
    public bool Allowed => !_blocked && !_disposed && UpdateModes.MayUseNetwork(Mode);

    /// <summary>A run is on: checking, downloading or checking the download (the same as <see cref="Phase"/> being one of the three). The hand-off and 今すぐ確認 read it.</summary>
    public bool Checking => _checking is not null;

    /// <summary>Where the update stands. Staged is read from state.json (a local read), so a stage that an earlier run left shows from the start.</summary>
    public UpdatePhase Phase => PhaseOf(Status());

    private UpdatePhase PhaseOf(UpdateStatus status) =>
        _applying ? UpdatePhase.Applying
        : _checking is not null ? _runPhase
        : Allowed && status.Staged is not null ? UpdatePhase.Staged
        : UpdatePhase.Idle;

    /// <summary>The progress of the download as of the last report; the page's bar and status line draw from it.</summary>
    public UpdateProgress Progress => new(_applying ? UpdatePhase.Applying : _checking is not null ? _runPhase : UpdatePhase.Idle, _bytes, _total, _runVersion);

    /// <summary>What the status line needs while a download is on: from the fields of the run only (no file is read, it is drawn at most five times a second).</summary>
    internal UpdateView ProgressView() => new(Progress.Phase, _bytes, _total, _runVersion, Source: _source, FellBack: _fellBack);

    /// <summary>
    /// The download moved (a report arrived, at most one per few hundred milliseconds and never more than one waiting): only the bar and the status line change, so the page does not lay itself out
    /// again. A change of phase raises <see cref="Changed"/> instead.
    /// </summary>
    public event Action? ProgressChanged;

    /// <summary>The person cancelled a download and has not done anything since: the page says so (no failure, the version stays on offer).</summary>
    public bool StageCancelled { get; private set; }

    /// <summary>Why the last press of the update button did not hand over; null when it did, or none was made.</summary>
    internal UpdateNowRefusal? NowRefusal { get; private set; }

    /// <summary>
    /// What the press hands over with (the window sets it: <see cref="UpdateHandOff.TryNowAsync"/>). Null in a window that cannot hand over (a smoke run without the runner, a test): the press then says
    /// <see cref="UpdateNowRefusal.NotReady"/>.
    /// </summary>
    internal Func<Task<UpdateNowResult>>? HandOffNow { get; set; }

    /// <summary>Whether this window is open as administrator (the window sets it): such a window never stages or swaps by itself, and its stage sentence says so.</summary>
    internal Func<bool> IsElevated { get; set; } = static () => false;

    /// <summary>
    /// The hand-off is about to start the runner (checks passed): the page says "applying". The hand-off calls it; a refusal after it puts the page back (<see cref="ApplyNowAsync"/>).
    /// </summary>
    internal void BeginApplying()
    {
        if (!_disposed && !_applying)
        {
            _applying = true;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The update button is on offer: a candidate or a stage exists, nothing is running, and this install can take a swap (a place that is known to be read-only, on a removable or a network drive, or not NTFS
    /// does not offer it; an elevated window does, and says why it cannot yet). The probe has not ended: on offer.
    /// </summary>
    public bool ApplyAvailable => ApplyAvailableFor(Status());

    internal bool ApplyAvailableFor(UpdateStatus status) =>
        Allowed && Mode is UpdateMode.Notify or UpdateMode.Automatic && !_pressing && PhaseOf(status) is UpdatePhase.Idle or UpdatePhase.Staged
        && PlacementSeen is not { Kind: PlacementKind.ReadOnly or PlacementKind.NotFixedDrive or PlacementKind.NotNtfs }
        && (status.Staged is not null || Candidate() is not null);

    /// <summary>What the status line needs besides the check: see <see cref="UpdateView"/>.</summary>
    internal UpdateView View(UpdateStatus status)
    {
        var phase = PhaseOf(status);
        var elevated = IsElevated();
        var version = phase == UpdatePhase.Staged && AppVersion.TryParse(status.Staged!.Version, out var staged) ? staged : _runVersion;
        return new UpdateView(phase, _bytes, _total, version, ApplyAvailableFor(status), StageCancelled, Mode == UpdateMode.Automatic && !elevated, elevated, _source, _fellBack);
    }

    internal UpdateDeferral? Deferral { get; private set; }

    internal UpdateRefusal? StageRefusal { get; private set; }

    internal IUpdateService HandOffService => _service;

    internal HandOffDecision HandOffFailure { get; private set; }

    internal void SetHandOffFailure(HandOffDecision decision)
    {
        if (_disposed || HandOffFailure == decision
            || (HandOffFailure.Failure == UpdateAttemptFailure.Permanent && decision.Failure is null))
        {
            return;
        }

        HandOffFailure = decision;
        Changed?.Invoke();
    }

    internal void SetDeferral(UpdateDeferral? deferral)
    {
        if (Deferral != deferral)
        {
            Deferral = deferral;
            Changed?.Invoke();
        }
    }

    /// <summary>The timers exist (Notify or Automatic, started). A test checks that Ask and Off never have them.</summary>
    public bool TimersRunning => _first is not null || _poll is not null;

    /// <summary>What the last check of this run found; null before one ended.</summary>
    public UpdateCheck? Last => _last;

    /// <summary>The newest check or timer task, for a test to await. Never awaited by the window.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    public DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>What state.json says (last check, the wait after a rate limit, the last candidate). A local read; asks nobody.</summary>
    public UpdateStatus Status()
    {
        try
        {
            var status = _service.ReadStatus();
            return status.LastUserUpdateRefusal is null && Carry.Peek() is { } carried
                ? status with { LastUserUpdateRefusal = new UserUpdateRefusal(carried, null, _clock.GetUtcNow()) }
                : status;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return UpdateStatus.Empty;
        }
    }

    /// <summary>What the process that started this one left in memory for this window (the elevated helper that could not update says why); shown like a remembered refusal, gone with the next press of Update.</summary>
    internal UpdateNowCarry Carry { get; set; } = UpdateNowCarry.Process;

    /// <summary>
    /// Whether an update could be put in place here, as the last probe saw it; null before the first probe ended. The probe writes a file, so it is not made on the UI
    /// thread and not on every refresh: see <see cref="RefreshPlacement"/>.
    /// </summary>
    public Placement? PlacementSeen => _placementSeen;

    /// <summary>The probe that runs or ran last (a completed task before any). A test waits for the one a page started instead of asking for another: <see cref="RefreshPlacement"/> starts a new probe when the last one already ended.</summary>
    internal Task PlacementProbe => _probing ?? Task.CompletedTask;

    /// <summary>
    /// Probes the install folder (a small file is written and removed) on a worker thread, once at a time, and remembers what it saw; <see cref="Changed"/> is raised
    /// when it is known. The settings page asks when it is activated and when the mode is changed; nothing else does. Returns the running probe if there is one.
    /// </summary>
    public Task RefreshPlacement()
    {
        if (_probing is { IsCompleted: false } running)
        {
            return running;
        }

        return _probing = ProbeAsync();
    }

    private async Task ProbeAsync()
    {
        Placement seen;
        try
        {
            seen = await Task.Run(_placement).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            seen = new Placement(PlacementKind.ReadOnly, ex.GetType().Name);
        }

        if (_disposed)
        {
            return;
        }

        var changed = _placementSeen is not { } before || before.Kind != seen.Kind || before.Detail != seen.Detail;
        _placementSeen = seen;
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>The newest version this PC knows of that is newer than the running one: this run's answer, else the one in state.json. Null: none.</summary>
    public (AppVersion Version, string? PageUrl)? Candidate()
    {
        // Where nothing may be asked (Ask, Off) nothing is offered either: the stored candidate is not read (and the service not even made, see DeferredUpdateService).
        if (!Allowed)
        {
            return null;
        }

        var status = Status();
        if (_last is { Kind: UpdateCheckKind.Candidate, Version: { } found } check && found > _running
            && !(status.LastRefusal == UpdateRefusal.BlockedTag && status.RefusedVersion == found))
        {
            return (found, check.PageUrl);
        }

        return status.CandidateVersion is { } stored && stored > _running ? (stored, status.CandidatePageUrl) : null;
    }

    /// <summary>
    /// The window is up and the choice (if any) is settled: the timers are made when the mode allows the network. In Ask and Off this makes nothing. A
    /// candidate that an earlier run left in state.json is announced once (a local read, no request).
    /// </summary>
    public void Start()
    {
        _started = true;
        if (Apply())
        {
            AnnouncePersisted();
        }
    }

    /// <summary>
    /// The owner chose a mode. The choice is written to gui.ini first (<see cref="GuiSettings.TrySaveUpdateMode"/>); only then are the timers made or
    /// dropped. Returns false when it could not be written: the mode is then what it was (Ask on a first run), no timer is made, and a choice of "off"
    /// still stops the network for the rest of this run. Choosing Off cancels a check that is running.
    /// </summary>
    public bool ChooseMode(UpdateMode mode)
    {
        var saved = _settings.TrySaveUpdateMode(mode);
        if (saved)
        {
            _blocked = false;
        }
        else if (!UpdateModes.MayUseNetwork(mode))
        {
            _blocked = true;
        }

        Apply();
        Changed?.Invoke();
        return saved;
    }

    /// <summary>The hourly look: asks the service, which decides from state.json whether 24 hours have passed. Null when nothing was asked.</summary>
    public Task<UpdateCheck?> TickAsync() => RunAsync(manual: false);

    /// <summary>"Check now": skips the 24 hour rule, never a wait that GitHub asked for. Null when nothing was asked (Ask, Off, a check already running).</summary>
    public Task<UpdateCheck?> CheckNowAsync()
    {
        var task = RunAsync(manual: true);
        Pending = task;
        return task;
    }

    /// <summary>
    /// The person pressed 取り消し while the zip is being downloaded or checked: the run ends, the half-made stage is removed (the library does that), the candidate stays on offer and the page says that the
    /// download was cancelled (no failure). Does nothing in any other phase.
    /// </summary>
    public void CancelStage()
    {
        if (_checking is { } source && _runPhase is UpdatePhase.Downloading or UpdatePhase.Verifying && !_userCancel)
        {
            _userCancel = true;
            source.Cancel();
        }
    }

    /// <summary>
    /// The update button (DESIGN 2.3): checks first when nothing is known yet, stages with <see cref="StageIntent.UserPressed"/> (progress, cancel), then hands over through <see cref="HandOffNow"/>, which skips the
    /// idle minute but not the facts that make a swap unsafe. Every way it can stop leaves a sentence on the page: a refusal of the hand-off (<see cref="NowRefusal"/> or <see cref="Deferral"/>), a stage that
    /// failed (<see cref="StageRefusal"/>), a cancel (<see cref="StageCancelled"/>) or what the check said. A press while something runs does nothing (the button is off then).
    /// </summary>
    public Task ApplyNowAsync()
    {
        var task = ApplyNowCoreAsync();
        Pending = task;
        return task;
    }

    private async Task ApplyNowCoreAsync()
    {
        if (_disposed || !Allowed || _applying || _pressing || _checking is not null)
        {
            return;
        }

        _pressing = true;
        try
        {
            StageCancelled = false;
            NowRefusal = null;
            ForgetRememberedRefusal();
            if (!IsElevated() && Status().Staged is null)
            {
                // Nothing on this PC yet: what this run found earlier is staged without asking GitHub again; otherwise one check first. Either way it is ONE run, so the page goes
                // straight from "checking" (or nothing) to "downloading".
                var known = _last is { Kind: UpdateCheckKind.Candidate, Version: { } version } found && version > _running ? found : null;
                var result = await RunAsync(manual: true, pressed: true, known).ConfigureAwait(true);
                if (result is not { Kind: UpdateCheckKind.Candidate } || Status().Staged is null)
                {
                    // A check that found nothing, a refusal, a cancel or a stage that failed: the page already says which.
                    return;
                }
            }

            await HandOffAsync().ConfigureAwait(true);
        }
        finally
        {
            _pressing = false;
            if (!_disposed)
            {
                Changed?.Invoke();
            }
        }
    }

    /// <summary>
    /// A new press replaces the sentence that the start-up apply or the helper left (<see cref="UserUpdateRefusal"/>): this press says its own. An elevated window writes nothing under L, so it leaves it
    /// (the helper it starts overwrites or clears it itself).
    /// </summary>
    private void ForgetRememberedRefusal()
    {
        try
        {
            Carry.Clear();
            if (!IsElevated() && Status().LastUserUpdateRefusal is not null)
            {
                _service.RecordUserUpdateRefusal(null, null);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Failed?.Invoke(ex);
        }
    }

    private async Task HandOffAsync()
    {
        var hand = HandOffNow;
        UpdateNowResult result;
        if (hand is null)
        {
            result = UpdateNowResult.Refuse(UpdateNowRefusal.NotReady);
        }
        else
        {
            try
            {
                result = await hand().ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Failed?.Invoke(ex);
                result = UpdateNowResult.Refuse(UpdateNowRefusal.NotReady);
            }
        }

        if (result.Started)
        {
            // The runner has the update and the window is closing: stay on "applying".
            _applying = true;
            return;
        }

        _applying = false;
        NowRefusal = result.Refusal;
    }

    public void Dispose()
    {
        _disposed = true;
        _settings.UpdateModeAdopted -= OnModeAdopted;
        StopTimers();
        CancelChecking();
    }

    /// <summary>Makes the timers or drops them, as the mode says. True when the network is allowed.</summary>
    private bool Apply()
    {
        if (Mode != UpdateMode.Automatic || !Allowed)
        {
            Deferral = null;
            StageRefusal = null;
        }

        if (!Allowed)
        {
            StageCancelled = false;
            NowRefusal = null;
            _applying = false;
        }

        if (!Allowed)
        {
            StopTimers();
            CancelChecking();
            return false;
        }

        if (_started && !TimersRunning)
        {
            _first = _timers.Once(UpdateSchedule.FirstDelay, () => Pending = RunSafeAsync(manual: false));
            _poll = _timers.Every(UpdateSchedule.Poll, () => Pending = RunSafeAsync(manual: false));
        }

        return true;
    }

    private void StopTimers()
    {
        var first = _first;
        var poll = _poll;
        _first = null;
        _poll = null;
        first?.Dispose();
        poll?.Dispose();
    }

    private void CancelChecking()
    {
        var current = _checking;
        _checking = null;
        current?.Cancel();
    }

    private void OnModeAdopted(UpdateMode mode)
    {
        if (_disposed)
        {
            return;
        }

        _blocked = false;
        Apply();
        Changed?.Invoke();
    }

    /// <param name="manual">The owner asked for it (skips "not due yet"; the page says "checking").</param>
    /// <param name="pressed">The update button: a candidate is also staged in Notify, with <see cref="StageIntent.UserPressed"/>.</param>
    /// <param name="known">A candidate this run already has (staged without asking GitHub again).</param>
    private async Task<UpdateCheck?> RunAsync(bool manual, bool pressed = false, UpdateCheck? known = null)
    {
        if (!Allowed || _checking is not null || _applying || (_pressing && !pressed))
        {
            return null;
        }

        var mode = Mode;
        var source = new CancellationTokenSource();
        _checking = source;
        _runPhase = UpdatePhase.Checking;
        _runVersion = null;
        _bytes = 0;
        _total = 0;
        ResetSource();
        _userCancel = false;
        if (manual || pressed)
        {
            StageCancelled = false;
        }

        // The page says "checking" only for a check the owner asked for. A tick that finds nothing due must not make the page flash.
        if ((manual || pressed) && known is null)
        {
            Changed?.Invoke();
        }

        UpdateCheck? result = null;
        UpdateStageResult? stage = null;
        var cancelled = false;
        var byPerson = false;
        try
        {
            // Off the UI thread: the lock, state.json, the handler and the proxy lookup of the service all run on a worker. ConfigureAwait(true): back on the UI thread
            // (the caller's context) for what follows, which touches the controls.
            result = known ?? await Task.Run(() => _service.CheckAsync(mode, manual, source.Token), source.Token).ConfigureAwait(true);
            var intent = pressed ? StageIntent.UserPressed : StageIntent.Automatic;
            if (result.Kind == UpdateCheckKind.Candidate && Allowed && Mode == mode && !source.IsCancellationRequested && UpdateService.StageAllowed(mode, intent))
            {
                stage = await StageUnderAsync(source, mode, result, intent).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            // A cancel comes back two ways: after the stager started as a result of kind Cancelled, before it (entry, lock, the check of an old stage) as an OperationCanceledException. Both are a cancel.
            cancelled |= source.IsCancellationRequested || stage?.Kind == UpdateStageKind.Cancelled;
            byPerson = _userCancel;
            _userCancel = false;
            if (ReferenceEquals(_checking, source))
            {
                _checking = null;
            }

            source.Dispose();
        }

        // The person cancelled the download: nothing failed. The version stays on offer and the page says that the download was cancelled.
        if (byPerson && result is not null && Allowed && Mode == mode)
        {
            StageCancelled = true;
            StageRefusal = null;
            if (IsShown(result, manual))
            {
                _last = result;
            }

            Changed?.Invoke();
            return result;
        }

        // Off (or another choice) came while the check ran: what it found is not shown.
        if (cancelled || result is null || !Allowed || Mode != mode)
        {
            if (manual || pressed)
            {
                Changed?.Invoke();
            }

            return null;
        }

        var shown = manual || pressed;
        if (stage is not null)
        {
            StageRefusal = stage.Kind == UpdateStageKind.Refused ? stage.Reason : null;
            if (pressed && stage.Kind == UpdateStageKind.NotAttempted)
            {
                NowRefusal = UpdateNowRefusal.NotReady;
            }

            shown = true;
        }
        else if (result.Kind != UpdateCheckKind.Candidate && IsShown(result, manual))
        {
            // A check that judged something other than a candidate leaves nothing to stage: an earlier refusal to stage no longer applies.
            StageRefusal = null;
        }

        if (IsShown(result, manual))
        {
            // A check that really asked GitHub always changes what is shown; an answer that asked nobody (a wait still in force) only when it differs from the last.
            shown |= result.Fetched || !SameAnswer(_last, result);
            _last = result;
        }

        if (result is { Kind: UpdateCheckKind.Candidate, Version: { } version })
        {
            Announce(version, result.PageUrl);
        }

        if (shown)
        {
            Changed?.Invoke();
        }

        return result;
    }

    /// <summary>
    /// The stage of a candidate. The page is put into "downloading" (or "verifying", for a stage that is already on disk) and told so BEFORE the stage is awaited, so it never shows "checking" while
    /// bytes move. The service reports through a <see cref="StageReporter"/>: it never touches a control, it hands the latest value to this thread.
    /// </summary>
    private async Task<UpdateStageResult> StageUnderAsync(CancellationTokenSource source, UpdateMode mode, UpdateCheck candidate, StageIntent intent)
    {
        var status = Status();
        var tag = candidate.Version is { } version ? "v" + version : null;

        // The background check does not download a release the person cancelled less than a day ago: the service answers at once, so the page does not flash "downloading". Should it download anyway,
        // the first report flips the phase (OnStageProgress).
        var held = intent == StageIntent.Automatic && tag is not null && status.UserCancelled is { } cancelledBefore && cancelledBefore.Tag == tag;
        if (!held)
        {
            _runVersion = candidate.Version;
            _bytes = 0;
            _total = 0;
            ResetSource();
            _runPhase = tag is not null && status.Staged is { } staged && staged.Tag == tag ? UpdatePhase.Verifying : UpdatePhase.Downloading;
            Changed?.Invoke();
        }

        var reporter = new StageReporter(this, source);
        try
        {
            return await Task.Run(() => _service.StageAsync(mode, candidate, source.Token, reporter, intent), source.Token).ConfigureAwait(true);
        }
        finally
        {
            reporter.Close();
        }
    }

    private void OnStageProgress(CancellationTokenSource source, StageProgress report, bool sawDelta)
    {
        if (_disposed || !ReferenceEquals(_checking, source))
        {
            return;
        }

        var phase = report.Phase == StagePhase.Verifying ? UpdatePhase.Verifying : UpdatePhase.Downloading;

        // A run that has reported the delta and then reports the full package has fallen back: the stage starts over from the full zip (WP5 3.4). A fallback stays said until the run ends. The reporter saw every
        // report, also the ones it replaced before this thread was free, so a delta that was never delivered still counts (sawDelta).
        _sawDelta |= sawDelta;
        var fellBack = _sawDelta && report.Source == StageSource.Full;
        var sentenceChanges = phase != _runPhase || report.Source != _source || fellBack != _fellBack;
        _runPhase = phase;
        _bytes = report.Bytes;
        _total = report.Total;
        _source = report.Source;
        _fellBack = fellBack;
        if (sentenceChanges)
        {
            Changed?.Invoke();
        }
        else
        {
            ProgressChanged?.Invoke();
        }
    }

    private void ResetSource()
    {
        _source = StageSource.Full;
        _fellBack = false;
        _sawDelta = false;
    }

    /// <summary>
    /// What the service reports into. A report comes from the worker that downloads: it is kept (the latest only), and ONE call to this thread is queued at a time, so a fast download makes no queue of
    /// repaints. Without a context (a test with none) it is delivered at once. A report after the stage ended is dropped. Nothing here touches a control.
    /// </summary>
    private sealed class StageReporter(UpdateController owner, CancellationTokenSource source) : IProgress<StageProgress>
    {
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;
        private readonly object _gate = new();
        private StageProgress _latest;
        private bool _sawDelta; // a delta report came in, whether or not it was the one delivered (the next report replaces it before this thread may have seen it)
        private int _queued;
        private bool _closed;

        public void Report(StageProgress value)
        {
            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                _latest = value;
                _sawDelta |= value.Source == StageSource.Delta;
            }

            if (_context is null)
            {
                Deliver();
                return;
            }

            if (Interlocked.Exchange(ref _queued, 1) == 0)
            {
                _context.Post(static state => ((StageReporter)state!).Deliver(), this);
            }
        }

        public void Close()
        {
            lock (_gate)
            {
                _closed = true;
            }
        }

        private void Deliver()
        {
            StageProgress value;
            bool sawDelta;
            lock (_gate)
            {
                Interlocked.Exchange(ref _queued, 0);
                if (_closed)
                {
                    return;
                }

                value = _latest;
                sawDelta = _sawDelta;
            }

            owner.OnStageProgress(source, value, sawDelta);
        }
    }

    /// <summary>
    /// Whether an answer replaces what the page shows. "Not due yet" asked nobody and found nothing: it must not wipe what the last real check found. "Another check is
    /// running" from a TIMER is the same kind of nothing (the other one will say); asked for by the owner it is shown, as "waiting for the other check".
    /// </summary>
    private static bool IsShown(UpdateCheck result, bool manual) => result switch
    {
        { Kind: UpdateCheckKind.NoCandidate, Fetched: false } => false,
        { Kind: UpdateCheckKind.Refused, Refusal: UpdateRefusal.AnotherCheckRunning } => manual,
        _ => true,
    };

    private static bool SameAnswer(UpdateCheck? a, UpdateCheck b) =>
        a is not null && a.Kind == b.Kind && a.Refusal == b.Refusal && a.WaitUntil == b.WaitUntil && a.Version == b.Version;

    /// <summary>The timer's tick: an exception must not leave the timer callback (it would end the window), it is said on the status bar.</summary>
    private async Task RunSafeAsync(bool manual)
    {
        try
        {
            await RunAsync(manual).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Failed?.Invoke(ex);
        }
    }

    private void AnnouncePersisted()
    {
        var status = Status();
        if (status.CandidateVersion is { } stored && stored > _running)
        {
            Announce(stored, status.CandidatePageUrl);
        }
    }

    private void Announce(AppVersion version, string? pageUrl)
    {
        if (_announced.Add(version))
        {
            CandidateFound?.Invoke(version, pageUrl);
        }
    }
}
