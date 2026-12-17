using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using PcMieru.Update.Feed;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;
using PcMieru.Wire.Gate;

namespace PcMieru.Gui;

/// <summary>What the helper <c>PCMieru.exe --update-now &lt;pid&gt;</c> came to: the runner took the update (end with 0, start nothing), the window that asked is still open (end with 0, start nothing), or the update did not happen (carry on as a normal start).</summary>
internal enum UpdateNowOutcome { Accepted, ParentStillOpen, StartNormally }

/// <summary>The steps the helper's small window can say.</summary>
internal enum UpdateNowStep { Waiting, Checking, Downloading, Verifying, Applying, ParentOpen }

/// <summary>The helper's small window (a fake in a test). Every member may be called from any thread.</summary>
internal interface IUpdateNowView
{
    /// <summary>Set when the person pressed cancel. Never set once <see cref="NoMoreCancel"/> was called.</summary>
    CancellationToken Cancelled { get; }

    /// <summary>The step, with the version it is about and (while downloading) how much has arrived.</summary>
    void Say(UpdateNowStep step, string? version = null, long bytes = 0, long total = 0, StageSource source = StageSource.Full, bool fellBack = false);

    /// <summary>The hand-off to the runner starts: from here on it cannot be taken back, so cancel is off.</summary>
    void NoMoreCancel();
}

/// <summary>Whether the window that asked for the update has ended. <see cref="OtherProgram"/>: the number belongs to a live process that is not this program (it was never the window that asked): nothing is waited for and nothing is updated.</summary>
internal enum ParentWaitResult { Gone, StillRunning, OtherProgram }

internal interface IParentWait
{
    /// <summary>Waits until the process <paramref name="pid"/> (a PC Mieru window) has ended, for at most <paramref name="limit"/>, and stops early when <paramref name="cancel"/> is set. Blocks: call it on a worker.</summary>
    ParentWaitResult Wait(int pid, TimeSpan limit, CancellationToken cancel);
}

/// <summary>Everything the helper takes from outside; a test gives its own.</summary>
internal sealed class UpdateNowSeams
{
    public required IParentWait Parent { get; init; }

    public required Func<bool> IsElevated { get; init; }

    /// <summary>The mode gui.ini says now (the window that asked has ended, so it has saved what it had).</summary>
    public required Func<UpdateMode> Mode { get; init; }

    public required IUpdateService Service { get; init; }

    public required Func<GateHolders> Holders { get; init; }

    /// <summary>The hand-off of a pressed update (<see cref="GuiHandOff.Run"/> with <c>userPressed: true</c>).</summary>
    public required Func<StagedUpdate, string?, ApplyHandOffResult> HandOffPressed { get; init; }

    public required IUpdateNowView View { get; init; }

    public Action<string>? Log { get; init; }

    /// <summary>How long the window that asked may take to end.</summary>
    public TimeSpan ParentLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long the sentence "the window did not close" stays on the small window before it ends or the start goes on. A test gives <see cref="Pause"/> that returns at once.</summary>
    public TimeSpan ParentOpenShown { get; init; } = TimeSpan.FromSeconds(5);

    public Func<TimeSpan, Task> Pause { get; init; } = static span => Task.Delay(span);

    /// <summary>
    /// Hands a reason (an <see cref="UpdateNowRefusal"/> name) to the window this process opens next, in memory only: nothing is written under L for it. Used when this process is elevated and so records nothing.
    /// </summary>
    public Action<string>? Carry { get; init; }
}

/// <summary>
/// The update of an elevated window (DESIGN 3, option 1), the helper's side. The elevated window asked explorer to start <c>PCMieru.exe --update-now &lt;pid&gt;</c>, which runs with normal rights: it waits for that
/// window to end, then does what a press of the update button does in a normal window (check when nothing is staged, stage with <see cref="StageIntent.UserPressed"/>, the gate holders, the attempt record, the
/// hand-off to the runner with <c>user</c>). The helper is the GUI of the hand-off: on <c>accepted</c> it ends and the runner swaps once it has gone. Every way it can stop leaves a remembered sentence for the update
/// page (<see cref="IUpdateService.RecordUserUpdateRefusal"/>) and a normal start of the program.
///
/// <b>An elevated helper does nothing</b>: if the shell that started it was itself elevated, this process finds out that it is, records nothing (an elevated process writes nothing under L), checks nothing and
/// starts a normal window, after the window that asked has ended (the usual wait; not waited out, it starts anyway). It does say so: <see cref="UpdateNowRefusal.ElevatedNoShell"/> is handed to that window in memory (<see cref="UpdateNowSeams.Carry"/>), and its update page shows the sentence. No update is
/// ever swapped in by an elevated process, so the runner's own refusal (<see cref="ApplyRefusal.Elevated"/>) is never the only guard.
///
/// <b>The window that asked</b> is waited for up to a minute. If it is still open then, the small window says so (<c>parentopen</c>) for a few seconds, and then: gone by now, start normally; still open, record the
/// reason for the update page and end (the window that asked is the one left). A cancel while waiting gives up the update, not the window: the helper still waits for the window to end and then starts normally.
/// The number it was given is only a number: another program under it (a live process whose image is not this one) is not waited for and nothing is updated.
/// </summary>
internal static class UpdateNowEntry
{
    /// <summary>The switch. It is never combined with another argument: <see cref="TryParse"/> takes the whole command line.</summary>
    internal const string Flag = "--update-now";

    /// <summary>The whole command line is exactly <c>--update-now &lt;pid&gt;</c>, the pid a plain positive number. Anything else is not this helper (and the usual argument check says what it is).</summary>
    internal static bool TryParse(string[] args, out int pid)
    {
        pid = 0;
        return args.Length == 2 && string.Equals(args[0], Flag, StringComparison.Ordinal) && IsPlainNumber(args[1])
            && int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out pid) && pid > 0;
    }

    private static bool IsPlainNumber(string text) => text.Length is > 0 and <= 10 && text.All(static c => c is >= '0' and <= '9');

    public static async Task<UpdateNowOutcome> RunAsync(int pid, UpdateNowSeams seams)
    {
        var view = seams.View;
        var service = seams.Service;
        string? version = null;
        try
        {
            if (seams.IsElevated())
            {
                seams.Log?.Invoke("update helper: this process is elevated, so it does nothing");
                seams.Carry?.Invoke(nameof(UpdateNowRefusal.ElevatedNoShell));

                // The window that asked is waited for (up to the usual limit) before this process opens its own, so two windows are not open at once; not waited out, it starts as it did before. Nothing is checked or written.
                view.Say(UpdateNowStep.Waiting);
                view.NoMoreCancel();
                await Task.Run(() => seams.Parent.Wait(pid, seams.ParentLimit, CancellationToken.None)).ConfigureAwait(true);
                return UpdateNowOutcome.StartNormally;
            }

            view.Say(UpdateNowStep.Waiting);
            var parent = await Task.Run(() => seams.Parent.Wait(pid, seams.ParentLimit, view.Cancelled)).ConfigureAwait(true);
            if (parent == ParentWaitResult.StillRunning && view.Cancelled.IsCancellationRequested)
            {
                // The person gave up the update, not the window that asked: it is still waited for (without the cancel), so the program is not left closed.
                view.NoMoreCancel();
                parent = await Task.Run(() => seams.Parent.Wait(pid, seams.ParentLimit, CancellationToken.None)).ConfigureAwait(true);
            }

            if (parent == ParentWaitResult.OtherProgram)
            {
                seams.Log?.Invoke("update helper: the number given belongs to another program");
                Record(service, UpdateNowReasons.NotParent, null);
                return UpdateNowOutcome.StartNormally;
            }

            if (parent == ParentWaitResult.StillRunning)
            {
                return await ParentStillOpenAsync(pid, seams).ConfigureAwait(true);
            }

            if (view.Cancelled.IsCancellationRequested)
            {
                return UpdateNowOutcome.StartNormally;
            }

            var mode = seams.Mode();
            if (!UpdateModes.MayUseNetwork(mode))
            {
                Record(service, UpdateNowReasons.Mode, null);
                return UpdateNowOutcome.StartNormally;
            }

            var staged = await Task.Run(() => service.ReadStatus().Staged).ConfigureAwait(true);
            if (staged is null)
            {
                view.Say(UpdateNowStep.Checking);
                var found = await Task.Run(() => service.CheckAsync(mode, manual: true, view.Cancelled), view.Cancelled).ConfigureAwait(true);
                if (found is not { Kind: UpdateCheckKind.Candidate })
                {
                    Record(service, UpdateNowReasons.NoCandidate, null);
                    return UpdateNowOutcome.StartNormally;
                }

                version = found.Version?.ToString();
                view.Say(UpdateNowStep.Downloading, version);
                var progress = new ViewProgress(view, version);
                var stage = await Task.Run(() => service.StageAsync(mode, found, view.Cancelled, progress, StageIntent.UserPressed), view.Cancelled).ConfigureAwait(true);
                if (stage.Kind == UpdateStageKind.Cancelled)
                {
                    return UpdateNowOutcome.StartNormally;
                }

                if (stage.Kind != UpdateStageKind.Staged || stage.Staged is null)
                {
                    Record(service, UpdateNowReasons.StageFailed, version);
                    return UpdateNowOutcome.StartNormally;
                }

                staged = stage.Staged;
            }

            version = staged.Version;
            var decision = await Task.Run(() => service.InspectHandOff(userPressed: true)).ConfigureAwait(true);
            if (!decision.MayStart)
            {
                Record(service, decision.Failure == UpdateAttemptFailure.Permanent ? nameof(UpdateNowRefusal.Permanent)
                    : decision.Refusal is { } why ? why.ToString() : nameof(UpdateNowRefusal.Waiting), version);
                return UpdateNowOutcome.StartNormally;
            }

            var held = await Task.Run(seams.Holders).ConfigureAwait(true);
            if (held != GateHolders.Clear)
            {
                Record(service, HoldersReason(held), version);
                return UpdateNowOutcome.StartNormally;
            }

            if (view.Cancelled.IsCancellationRequested)
            {
                return UpdateNowOutcome.StartNormally;
            }

            view.Say(UpdateNowStep.Applying, version);
            view.NoMoreCancel();
            var reply = await Task.Run(() => HandOff(seams, staged)).ConfigureAwait(true);
            if (reply.Lease is null)
            {
                Record(service, nameof(UpdateNowRefusal.Waiting), version);
                return UpdateNowOutcome.StartNormally;
            }

            if (reply.Result is { Accepted: true })
            {
                Record(service, null, null);
                return UpdateNowOutcome.Accepted;
            }

            Record(service, (reply.Result?.Refusal ?? ApplyRefusal.BadMessage).ToString(), version);
            return UpdateNowOutcome.StartNormally;
        }
        catch (OperationCanceledException)
        {
            return UpdateNowOutcome.StartNormally;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            seams.Log?.Invoke("update helper failed: " + ex.GetType().Name + " " + ex.Message);
            Record(service, UpdateNowReasons.Failed, version);
            return UpdateNowOutcome.StartNormally;
        }
    }

    /// <summary>The window that asked did not end in time: say so on the small window for a moment, then look once more. Ended by now: the start goes on normally. Still open: the reason is recorded and the helper ends.</summary>
    private static async Task<UpdateNowOutcome> ParentStillOpenAsync(int pid, UpdateNowSeams seams)
    {
        seams.Log?.Invoke("update helper: the window that asked is still open");
        seams.View.NoMoreCancel();
        seams.View.Say(UpdateNowStep.ParentOpen);
        await seams.Pause(seams.ParentOpenShown).ConfigureAwait(true);
        var again = await Task.Run(() => seams.Parent.Wait(pid, TimeSpan.Zero, CancellationToken.None)).ConfigureAwait(true);
        if (again == ParentWaitResult.StillRunning)
        {
            Record(seams.Service, UpdateNowReasons.ParentOpen, null);
            return UpdateNowOutcome.ParentStillOpen;
        }

        return UpdateNowOutcome.StartNormally;
    }

    /// <summary>The attempt record, the hand-off, and (on a refusal) the record of why, all under the one lease; the lease is let go before this returns, so the sentence can be written after it.</summary>
    private static (UpdateAttemptLease? Lease, ApplyHandOffResult? Result) HandOff(UpdateNowSeams seams, StagedUpdate staged)
    {
        using var lease = seams.Service.BeginHandOff(staged, userPressed: true);
        if (lease is null)
        {
            return (null, null);
        }

        var result = seams.HandOffPressed(staged, lease.Id);
        if (!result.Accepted)
        {
            lease.Refused(result.Refusal);
        }

        return (lease, result);
    }

    internal static string HoldersReason(GateHolders held) => held switch
    {
        GateHolders.Pcmi => nameof(UpdateNowRefusal.Pcmi),
        GateHolders.Other => nameof(UpdateNowRefusal.Other),
        GateHolders.ReadOnly => nameof(UpdateNowRefusal.ReadOnly),
        _ => nameof(UpdateNowRefusal.Unknown),
    };

    private static void Record(IUpdateService service, string? reason, string? version) => service.RecordUserUpdateRefusal(reason, version);

    /// <summary>The service's reports go to the small window as they come.</summary>
    private sealed class ViewProgress(IUpdateNowView view, string? version) : IProgress<StageProgress>
    {
        private bool _sawDelta; // reports come one after the other from the one stage: a Full one after a Delta one is the fallback

        public void Report(StageProgress value)
        {
            _sawDelta |= value.Source == StageSource.Delta;
            view.Say(
                value.Phase == StagePhase.Verifying ? UpdateNowStep.Verifying : UpdateNowStep.Downloading,
                version,
                value.Bytes,
                value.Total,
                value.Source,
                fellBack: _sawDelta && value.Source == StageSource.Full);
        }
    }

    /// <summary>The real helper: the real settings file, token, shell state and runner. Returns what the entry came to; never throws.</summary>
    internal static UpdateNowOutcome RunReal(int pid)
    {
        try
        {
            var program = Environment.ProcessPath;
            var settingsPath = GuiSettings.DefaultPath;
            if (string.IsNullOrEmpty(program) || !AppVersion.TryParse(AppInfo.Version, out _))
            {
                Trace.TraceWarning("update helper: the program or its version is not known");
                return UpdateNowOutcome.StartNormally;
            }

            var settings = GuiSettings.Load(settingsPath);
            UiBootstrap.Prepare(settings.Language);
            var install = InstallGate.InstallFolderOf(program);
            var gateFile = Path.Combine(install, GateFile.FileName);
            var service = UpdateComposition.CreateService(AppInfo.Version, Path.GetDirectoryName(settingsPath) ?? string.Empty, program);
            if (service is null)
            {
                Trace.TraceWarning("update helper: no update service for this install");
                return UpdateNowOutcome.StartNormally;
            }

            using var form = new UpdateNowForm(withCancel: true);
            var outcome = UpdateNowOutcome.StartNormally;
            var seams = new UpdateNowSeams
            {
                Parent = new ProcessParentWait(program),
                IsElevated = ProcessElevation.IsElevated,
                Mode = () => GuiSettings.Load(settingsPath).UpdateMode,
                Service = service,
                Holders = () => StartupApply.ReadHolders(install, gateFile),
                HandOffPressed = (stage, id) => GuiHandOff.Run(install, stage, attemptId: id, userPressed: true),
                View = form,
                Log = static line => Trace.TraceWarning(line),
                Carry = UpdateNowCarry.Process.Set,
            };
            form.Shown += async (_, _) =>
            {
                try
                {
                    outcome = await RunAsync(pid, seams).ConfigureAwait(true);
                }
                finally
                {
                    form.Finish();
                }
            };
            Application.Run(form);
            return outcome;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning("update helper failed: " + ex.GetType().Name + " " + ex.Message);
            return UpdateNowOutcome.StartNormally;
        }
    }
}

/// <summary>
/// One reason (an <see cref="UpdateNowRefusal"/> name) that a process hands to the window it opens itself, in memory only (nothing is written anywhere). The elevated helper that fell through to a normal start uses it,
/// because an elevated process writes nothing under L: the update page of the window it opens shows the sentence until the next press of Update. The process-wide one is <see cref="Process"/>; a test makes its own.
/// </summary>
internal sealed class UpdateNowCarry
{
    private volatile string? _reason;

    public static UpdateNowCarry Process { get; } = new();

    public void Set(string reason) => _reason = reason;

    public string? Peek() => _reason;

    public void Clear() => _reason = null;
}

/// <summary>The words the helper and the start-up apply remember when the update did not happen for a reason that is not an <see cref="UpdateNowRefusal"/> or an <see cref="ApplyRefusal"/>.</summary>
internal static class UpdateNowReasons
{
    public const string Mode = "Mode";
    public const string NoCandidate = "NoCandidate";
    public const string StageFailed = "StageFailed";
    public const string Failed = "Failed";

    /// <summary>The window that asked was still open after the wait (the helper ended; that window is the one left).</summary>
    public const string ParentOpen = "ParentOpen";

    /// <summary>The number the helper was given is a live process of another program: nothing was waited for or updated. Said as the general failure.</summary>
    public const string NotParent = "NotParent";
}

/// <summary>
/// Waits for the window that asked. The process is opened for waiting (and for its image name); a process that is not there (error 87: a fast, legitimate end looks the same as a number that was never a process) is
/// gone. A live process of another program under the number is <see cref="ParentWaitResult.OtherProgram"/>: the number is not that of the window that asked, so nothing is waited for and nothing is updated. When
/// the process cannot be opened at all (the access to an elevated process can be refused to a normal one), the list of processes is polled instead (it cannot say whose image it is).
/// </summary>
internal sealed class ProcessParentWait(string expectedProgram) : IParentWait
{
    private const uint Synchronize = 0x00100000;
    private const uint QueryLimited = 0x1000;
    private const int InvalidParameter = 87;
    private const uint Signaled = 0;
    private const int SliceMs = 250;

    public ParentWaitResult Wait(int pid, TimeSpan limit, CancellationToken cancel)
    {
        var deadline = Stopwatch.StartNew();
        var handle = OpenProcess(Synchronize | QueryLimited, false, (uint)pid);
        if (handle == 0)
        {
            return Marshal.GetLastWin32Error() == InvalidParameter ? ParentWaitResult.Gone : PollList(pid, limit, cancel, deadline);
        }

        try
        {
            if (!SameProgram(handle))
            {
                return ParentWaitResult.OtherProgram;
            }

            while (!cancel.IsCancellationRequested && deadline.Elapsed < limit)
            {
                if (WaitForSingleObject(handle, SliceMs) == Signaled)
                {
                    return ParentWaitResult.Gone;
                }
            }

            return WaitForSingleObject(handle, 0) == Signaled ? ParentWaitResult.Gone : ParentWaitResult.StillRunning;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private bool SameProgram(nint handle)
    {
        var name = new StringBuilder(1024);
        var size = name.Capacity;
        return !QueryFullProcessImageNameW(handle, 0, name, ref size)
            || string.Equals(Path.GetFullPath(name.ToString()), Path.GetFullPath(expectedProgram), StringComparison.OrdinalIgnoreCase);
    }

    private static ParentWaitResult PollList(int pid, TimeSpan limit, CancellationToken cancel, Stopwatch deadline)
    {
        while (Exists(pid))
        {
            if (cancel.IsCancellationRequested || deadline.Elapsed >= limit)
            {
                return ParentWaitResult.StillRunning;
            }

            cancel.WaitHandle.WaitOne(SliceMs);
        }

        return ParentWaitResult.Gone;
    }

    private static bool Exists(int pid)
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id == pid)
                {
                    return true;
                }
            }
        }

        return false;
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint handle, uint flags, StringBuilder name, ref int size);
}
