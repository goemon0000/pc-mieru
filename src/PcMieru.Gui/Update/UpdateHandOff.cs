using System.Runtime.InteropServices;
using PcMieru.Update.Feed;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;

namespace PcMieru.Gui;

internal enum RecordingActivity { Idle, Preparing, Recording, Stopping }

internal readonly record struct UpdateIdleFacts(
    uint? LastInput, bool Dialog, bool Menu, bool Drag, bool Check, RecordingActivity Recording, bool PendingUac, bool Elevated);

internal enum GateHolders { Clear, Pcmi, Other, Unknown, ReadOnly }

internal readonly record struct UpdateDeferral(GateHolders Holders, ApplyRefusal? Refusal = null)
{
    public string Text => Refusal is { } refusal
        ? Strings.Current == Language.Ja ? ApplyAnswer.Ja(refusal) : ApplyAnswer.En(refusal)
        : Strings.Get("gui.update.defer." + Holders.ToString().ToLowerInvariant());
}

/// <summary>Why a press of the update button did not hand over (one sentence each, <c>gui.update.now.&lt;name&gt;</c>; <see cref="Permanent"/> is the hand-off's own sentence). Never a silent wait.</summary>
internal enum UpdateNowRefusal
{
    Recording,
    Uac,
    Busy,
    Pcmi,
    Other,
    Unknown,
    ReadOnly,
    ElevatedNoShell,
    CloseFailed,
    Waiting,
    NotReady,
    Permanent,
}

/// <summary>
/// What a press of the update button came to: <see cref="Started"/> (the runner took the update and the window is closing), a <see cref="Refusal"/> (a sentence of its own), or neither (the runner or the
/// attempt record refused: <see cref="UpdateDeferral"/> was set with the reason, and the status line says it).
/// </summary>
internal readonly record struct UpdateNowResult(bool Started, UpdateNowRefusal? Refusal = null)
{
    public static UpdateNowResult Done => new(true);

    public static UpdateNowResult Said => new(false);

    public static UpdateNowResult Refuse(UpdateNowRefusal why) => new(false, why);
}

/// <summary>
/// How a window that is open as administrator updates (DESIGN 3): a non-elevated helper must do it, never this process. <b>Not built yet</b>: the default (<see cref="RefusingElevatedUpdateStarter"/>) says so
/// in a sentence of its own. The press calls it instead of the runner whenever <see cref="UpdateIdleFacts.Elevated"/> is true, with the stage this window knows (null when none exists yet). Returning
/// <see cref="UpdateNowResult.Done"/> means the helper took over and the window must close.
/// </summary>
internal interface IElevatedUpdateStarter
{
    Task<UpdateNowResult> StartAsync(StagedUpdate? stage);
}

/// <summary>The default: an elevated window does not start an update (the sentence says to reopen it with normal rights).</summary>
internal sealed class RefusingElevatedUpdateStarter : IElevatedUpdateStarter
{
    public static RefusingElevatedUpdateStarter Instance { get; } = new();

    public Task<UpdateNowResult> StartAsync(StagedUpdate? stage) => Task.FromResult(UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell));
}

/// <summary>
/// Checks the gate on a worker, then checks the live facts again on the window's thread before handing over. <see cref="TryAsync"/> is the idle timer's way (it waits for a minute of quiet);
/// <see cref="TryNowAsync"/> is the button's: the person just clicked, so the quiet, the dialogs, the menus and the drag are not asked, but every fact that makes a swap unsafe still is.
/// </summary>
internal sealed class UpdateHandOff(
    Func<(UpdateMode Mode, StagedUpdate? Stage)> candidate,
    Func<UpdateIdleFacts> facts,
    Func<GateHolders> holders,
    Func<StagedUpdate, string?, ApplyHandOffResult> handOff,
    Action<UpdateDeferral?> defer,
    Action close,
    Func<uint>? tick = null,
    IUpdateService? attempts = null,
    Action<HandOffDecision>? failure = null,
    Func<StagedUpdate, string?, ApplyHandOffResult>? handOffPressed = null,
    IElevatedUpdateStarter? elevated = null,
    Func<bool>? closed = null,
    Action? applying = null)
{
    private bool _trying;

    public UpdateHandOff(Func<(UpdateMode, StagedUpdate?)> candidate, Func<UpdateIdleFacts> facts, Func<GateHolders> holders,
        Func<StagedUpdate, ApplyHandOffResult> handOff, Action<UpdateDeferral?> defer, Action close, Func<uint>? tick = null)
        : this(candidate, facts, holders, (stage, _) => handOff(stage), defer, close, tick)
    {
    }

    public async Task TryAsync(bool reconcileOnly = false)
    {
        if (_trying)
        {
            return;
        }

        _trying = true;
        try
        {
            var (mode, staged) = candidate();
            if (attempts is not null && UpdateModes.MayUseNetwork(mode))
            {
                var decision = await Task.Run(attempts.InspectHandOff).ConfigureAwait(true);
                failure?.Invoke(decision);
                if (!decision.MayStart)
                {
                    defer(decision.Refusal is { } why ? new UpdateDeferral(GateHolders.Clear, why) : null);
                    return;
                }

                (mode, staged) = candidate();
            }

            if (reconcileOnly || mode != UpdateMode.Automatic || staged is null)
            {
                defer(null);
                return;
            }

            if (!Idle())
            {
                return;
            }

            var held = await Task.Run(holders).ConfigureAwait(true);
            if (candidate() != (mode, staged) || !Idle())
            {
                return;
            }

            if (held != GateHolders.Clear)
            {
                defer(new UpdateDeferral(held));
                return;
            }

            using var attempt = attempts?.BeginHandOff(staged);
            if (attempts is not null && attempt is null)
            {
                return;
            }

            // The pipe may take seconds to answer. Once it accepts, the very next action on the window's thread is the close.
            var reply = await Task.Run(() => handOff(staged, attempt?.Id)).ConfigureAwait(true);
            if (reply.Accepted)
            {
                close();
                return;
            }

            attempt?.Refused(reply.Refusal);
            defer(new UpdateDeferral(GateHolders.Clear, reply.Refusal));
        }
        finally
        {
            _trying = false;
        }
    }

    /// <summary>
    /// A press of the update button. It does NOT wait for a minute without input and ignores a dialog, a menu and a drag (the person has just clicked a button on the page), and it skips the 1 h / 6 h wait
    /// after a failed attempt; it still refuses, with a sentence each: a recording that is not idle, a UAC prompt that is waiting, a running 点検 or 診断, and an app that holds a file of this install.
    /// An elevated window goes through <see cref="IElevatedUpdateStarter"/> instead. After the runner accepted, the window is closed; if it did not close, the answer is <see cref="UpdateNowRefusal.CloseFailed"/>.
    /// </summary>
    public async Task<UpdateNowResult> TryNowAsync()
    {
        if (_trying)
        {
            return UpdateNowResult.Refuse(UpdateNowRefusal.Waiting);
        }

        _trying = true;
        try
        {
            defer(null);
            var (mode, staged) = candidate();
            var state = facts();
            if (!UpdateModes.MayUseNetwork(mode) || (staged is null && !state.Elevated))
            {
                return UpdateNowResult.Refuse(UpdateNowRefusal.NotReady);
            }

            if (Unsafe(state) is { } now)
            {
                return UpdateNowResult.Refuse(now);
            }

            if (state.Elevated)
            {
                // Before this window is closed for the helper: a holder of the install that the helper would refuse anyway (another PC Mieru, another program, a read-only install, or holders that cannot be read, which
                // an elevated child of this one can be) is said here, and the window stays open. This window's own process and its own children are not holders (the same list as the idle timer's).
                var heldByOthers = await Task.Run(holders).ConfigureAwait(true);
                if (heldByOthers != GateHolders.Clear)
                {
                    return UpdateNowResult.Refuse(HoldersRefusal(heldByOthers));
                }

                var started = await (elevated ?? RefusingElevatedUpdateStarter.Instance).StartAsync(staged).ConfigureAwait(true);
                return started.Started ? Closed() : started;
            }

            if (attempts is not null)
            {
                var decision = await Task.Run(() => attempts.InspectHandOff(userPressed: true)).ConfigureAwait(true);
                failure?.Invoke(decision);
                if (!decision.MayStart)
                {
                    if (decision.Failure == UpdateAttemptFailure.Permanent)
                    {
                        return UpdateNowResult.Refuse(UpdateNowRefusal.Permanent);
                    }

                    if (decision.Refusal is { } why)
                    {
                        defer(new UpdateDeferral(GateHolders.Clear, why));
                        return UpdateNowResult.Said;
                    }

                    return UpdateNowResult.Refuse(UpdateNowRefusal.Waiting);
                }

                (mode, staged) = candidate();
            }

            if (staged is null || handOffPressed is null)
            {
                return UpdateNowResult.Refuse(UpdateNowRefusal.NotReady);
            }

            var held = await Task.Run(holders).ConfigureAwait(true);
            if (candidate() != (mode, staged))
            {
                return UpdateNowResult.Refuse(UpdateNowRefusal.NotReady);
            }

            if (Unsafe(facts()) is { } later)
            {
                return UpdateNowResult.Refuse(later);
            }

            if (held != GateHolders.Clear)
            {
                return UpdateNowResult.Refuse(HoldersRefusal(held));
            }

            using var attempt = attempts?.BeginHandOff(staged, userPressed: true);
            if (attempts is not null && attempt is null)
            {
                return UpdateNowResult.Refuse(UpdateNowRefusal.Waiting);
            }

            applying?.Invoke();
            var reply = await Task.Run(() => handOffPressed(staged, attempt?.Id)).ConfigureAwait(true);
            if (reply.Accepted)
            {
                return Closed();
            }

            attempt?.Refused(reply.Refusal);
            defer(new UpdateDeferral(GateHolders.Clear, reply.Refusal));
            return UpdateNowResult.Said;
        }
        finally
        {
            _trying = false;
        }
    }

    /// <summary>
    /// The window's reader of who holds the install, built once from the facts about this process. It is the one the real window gives <see cref="UpdateHandOff"/> (and a test builds with fakes for the three outside
    /// questions). A window that can swap asks <paramref name="placementOf"/> first (<see cref="InstallPlacement.Check(string)"/> writes a probe file into the install). An elevated window must NOT ask it: the answer is
    /// "elevated" whatever the folder is, which would read as <see cref="GateHolders.ReadOnly"/> and stop every press, and an elevated process must not create a file in the install anyway. It only reads the holders (Restart Manager).
    /// </summary>
    internal static Func<GateHolders> HoldersReader(string install, string gateFile, Func<HashSet<int>> ownPids, Func<bool> isElevated, Func<string, Placement> placementOf, Func<string, IReadOnlyList<RestartManager.Holder>?> readGate) => () =>
    {
        if (!isElevated() && !placementOf(install).CanSwap)
        {
            return GateHolders.ReadOnly;
        }

        var own = ownPids();
        own.Add(Environment.ProcessId);
        return RestartManager.Classify(readGate(gateFile), own);
    };

    /// <summary>The real reader: this process's token, the real placement probe (normal window only) and the real Restart Manager.</summary>
    internal static Func<GateHolders> RealHoldersReader(string install, string gateFile, Func<HashSet<int>> ownPids) =>
        HoldersReader(install, gateFile, ownPids, ProcessElevation.IsElevated, InstallPlacement.Check, RestartManager.ReadHolders);

    private static UpdateNowRefusal HoldersRefusal(GateHolders held) => held switch
    {
        GateHolders.Pcmi => UpdateNowRefusal.Pcmi,
        GateHolders.Other => UpdateNowRefusal.Other,
        GateHolders.ReadOnly => UpdateNowRefusal.ReadOnly,
        _ => UpdateNowRefusal.Unknown,
    };

    /// <summary>The runner (or the helper) accepted: close the window, and say so when it stayed open (the runner then waits for it up to its limit and starts nothing).</summary>
    private UpdateNowResult Closed()
    {
        close();
        return closed is not null && !closed() ? UpdateNowResult.Refuse(UpdateNowRefusal.CloseFailed) : UpdateNowResult.Done;
    }

    /// <summary>The facts that make a swap unsafe whoever asks: a recording that is not idle, a UAC prompt that is waiting, a 点検 or 診断 that is running.</summary>
    private static UpdateNowRefusal? Unsafe(UpdateIdleFacts state) =>
        state.Recording != RecordingActivity.Idle ? UpdateNowRefusal.Recording
        : state.PendingUac ? UpdateNowRefusal.Uac
        : state.Check ? UpdateNowRefusal.Busy
        : null;

    private bool Idle()
    {
        var state = facts();
        return state.LastInput is { } last && unchecked((tick?.Invoke() ?? (uint)Environment.TickCount) - last) >= 60_000
            && !state.Dialog && !state.Menu && !state.Drag && !state.Check
            && state.Recording == RecordingActivity.Idle && !state.PendingUac && !state.Elevated;
    }

    /// <summary>
    /// What the hand-off sees of the window's recording: only <see cref="RecordingPhase.Idle"/> is idle, and a phase this map does not know is never idle either
    /// (an update must not hand off while a recording is being prepared, running or being saved).
    /// </summary>
    public static RecordingActivity ActivityOf(RecordingPhase phase) => phase switch
    {
        RecordingPhase.Idle => RecordingActivity.Idle,
        RecordingPhase.Starting => RecordingActivity.Preparing,
        RecordingPhase.Stopping => RecordingActivity.Stopping,
        _ => RecordingActivity.Recording,
    };

    public static UpdateIdleFacts ReadFacts(Form form, bool menu, bool check, RecordingActivity recording, bool pendingUac, bool elevated)
    {
        var input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        var gui = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        var threadKnown = GetGUIThreadInfo(GetCurrentThreadId(), ref gui);
        return new UpdateIdleFacts(
            threadKnown && GetLastInputInfo(ref input) ? input.Tick : null,
            form.IsDisposed || !IsWindowEnabled(form.Handle) || Application.OpenForms.Cast<Form>().Any(window => window.Modal),
            menu || (gui.Flags & 0x1C) != 0, // menu mode, system menu, popup menu
            gui.Capture != 0 || (gui.Flags & 0x02) != 0, // mouse capture or a move/resize
            check, recording, pendingUac, elevated);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Tick;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rectangle CaretRect;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
