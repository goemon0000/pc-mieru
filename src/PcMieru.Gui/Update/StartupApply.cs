using System.Diagnostics;
using PcMieru.Update.Feed;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;
using PcMieru.Wire.Gate;

namespace PcMieru.Gui;

/// <summary>What kind of start this is, as far as the start-up apply cares (the options of the command line, before anything is read).</summary>
internal readonly record struct StartupKind(bool Smoke, bool Measure, bool Fakes, bool FromTaskManager, bool HelperFellThrough);

/// <summary>Whether the start-up apply ran, and what it came to.</summary>
internal enum StartupApplyOutcome
{
    /// <summary>It did not apply anything (it was not its kind of start, nothing was staged, the files are in use, it was refused, it failed): carry on as a normal start.</summary>
    StartNormally,

    /// <summary>The runner took the update: end this process (with 0) now, so the runner can swap.</summary>
    Accepted,
}

/// <summary>Everything the start-up apply takes from outside; a test gives its own. The members are read lazily, cheapest first, and only when the ones before them said yes.</summary>
internal sealed class StartupApplySeams
{
    public required Func<bool> IsElevated { get; init; }

    public required Func<UpdateMode> Mode { get; init; }

    public required IUpdateService Service { get; init; }

    public required AppVersion Running { get; init; }

    public required Func<GateHolders> Holders { get; init; }

    public required Func<StagedUpdate, string?, ApplyHandOffResult> HandOff { get; init; }

    /// <summary>Shows the small window "switching to version X" while <paramref name="work"/> runs (on another thread), and returns what it returned. A test just runs it.</summary>
    public required Func<string, Func<ApplyHandOffResult>, ApplyHandOffResult> WhileShowing { get; init; }

    public Action<string>? Log { get; init; }
}

/// <summary>
/// An update that is on this PC and that Automatic mode would apply, applied BEFORE the main window opens (DESIGN 2.5 (a)). It runs in the process that is just starting, ahead of
/// <see cref="AdminRelaunch"/>, so the hand-off is made by a process with normal rights even on a PC that always starts as administrator.
///
/// <b>When.</b> A real start (not smoke, measure, fakes, or the task-manager route), not elevated, update mode Automatic, a staged update newer than this one, the attempt record says go (it keeps its waits: 1 h,
/// then 6 h, then never), and nothing else holds a file of this install. A process that is already elevated never applies (it would only be refused by the runner). Only state.json, gui.ini and the holders of the
/// gate file are read to find that out, and the window is made only after all of it said yes: a start that has nothing to apply does the same work as before.
///
/// <b>Then</b> it is the GUI of the hand-off, like the idle timer's (no <c>user</c> field: the person did not press anything, so Notify and Ask never get here). On <c>accepted</c> the process ends and the runner
/// swaps. A refusal, a slow runner or an exception is remembered for the update page (<see cref="IUpdateService.RecordUserUpdateRefusal"/>) and the start carries on as a normal one: a broken apply never keeps
/// PC Mieru from opening.
/// </summary>
internal static class StartupApply
{
    /// <summary>The static part of the decision: whether this kind of start may apply at all. The rest (mode, stage, holders) is read afterwards, cheapest first.</summary>
    internal static bool MayTry(StartupKind kind) => kind is { Smoke: false, Measure: false, Fakes: false, FromTaskManager: false, HelperFellThrough: false };

    public static StartupApplyOutcome Run(StartupKind kind, StartupApplySeams seams)
    {
        if (!MayTry(kind))
        {
            return StartupApplyOutcome.StartNormally;
        }

        string? version = null;
        try
        {
            if (seams.IsElevated() || seams.Mode() != UpdateMode.Automatic)
            {
                return StartupApplyOutcome.StartNormally;
            }

            var service = seams.Service;
            if (service.ReadStatus().Staged is not { } stage || !AppVersion.TryParse(stage.Version, out var staged) || staged <= seams.Running)
            {
                return StartupApplyOutcome.StartNormally;
            }

            version = stage.Version;
            if (!service.InspectHandOff().MayStart || seams.Holders() != GateHolders.Clear)
            {
                // The waits and the holders are what the update page already says (its status line); nothing is remembered for them.
                return StartupApplyOutcome.StartNormally;
            }

            ApplyHandOffResult reply;
            using (var attempt = service.BeginHandOff(stage))
            {
                if (attempt is null)
                {
                    return StartupApplyOutcome.StartNormally;
                }

                reply = seams.WhileShowing(version, () => seams.HandOff(stage, attempt.Id));
                if (!reply.Accepted)
                {
                    attempt.Refused(reply.Refusal);
                }
            }

            if (reply.Accepted)
            {
                service.RecordUserUpdateRefusal(null, null);
                return StartupApplyOutcome.Accepted;
            }

            service.RecordUserUpdateRefusal(reply.Refusal.ToString(), version);
            return StartupApplyOutcome.StartNormally;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            seams.Log?.Invoke("start-up apply failed: " + ex.GetType().Name + " " + ex.Message);
            try
            {
                seams.Service.RecordUserUpdateRefusal(UpdateNowReasons.Failed, version);
            }
            catch (Exception inner) when (inner is not OutOfMemoryException)
            {
                seams.Log?.Invoke("start-up apply: the failure could not be remembered: " + inner.GetType().Name + " " + inner.Message);
            }

            return StartupApplyOutcome.StartNormally;
        }
    }

    /// <summary>The holders of the gate file as the hand-off sees them (this process excluded). A place that cannot take a swap is <see cref="GateHolders.ReadOnly"/>.</summary>
    internal static GateHolders ReadHolders(string install, string gateFile)
    {
        if (!InstallPlacement.Check(install).CanSwap)
        {
            return GateHolders.ReadOnly;
        }

        return RestartManager.Classify(RestartManager.ReadHolders(gateFile), new HashSet<int> { Environment.ProcessId });
    }

    /// <summary>The real start-up apply, called from <c>Program.Main</c> with the kind of start. Never throws; <see cref="StartupApplyOutcome.Accepted"/> only after the runner took the update.</summary>
    internal static StartupApplyOutcome RunReal(StartupKind kind)
    {
        try
        {
            if (!MayTry(kind) || Environment.ProcessPath is not { } program || ProcessElevation.IsElevated())
            {
                return StartupApplyOutcome.StartNormally;
            }

            var settingsPath = GuiSettings.DefaultPath;
            if (GuiSettings.Load(settingsPath).UpdateMode != UpdateMode.Automatic)
            {
                return StartupApplyOutcome.StartNormally;
            }

            var service = UpdateComposition.CreateService(AppInfo.Version, Path.GetDirectoryName(settingsPath) ?? string.Empty, program);
            if (service is null || !AppVersion.TryParse(AppInfo.Version, out var running))
            {
                return StartupApplyOutcome.StartNormally;
            }

            var install = InstallGate.InstallFolderOf(program);
            var gateFile = Path.Combine(install, GateFile.FileName);
            return Run(kind, new StartupApplySeams
            {
                IsElevated = ProcessElevation.IsElevated,
                Mode = () => GuiSettings.Load(settingsPath).UpdateMode,
                Service = service,
                Running = running,
                Holders = () => ReadHolders(install, gateFile),
                HandOff = (stage, id) => GuiHandOff.Run(install, stage, attemptId: id),
                WhileShowing = (version, work) => ShowWhile(GuiSettings.Load(settingsPath).Language, version, work),
                Log = static line => Trace.TraceWarning(line),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning("start-up apply failed: " + ex.GetType().Name + " " + ex.Message);
            return StartupApplyOutcome.StartNormally;
        }
    }

    private static ApplyHandOffResult ShowWhile(Language language, string version, Func<ApplyHandOffResult> work)
    {
        UiBootstrap.Prepare(language);
        using var form = new UpdateNowForm();
        var reply = ApplyHandOffResult.No(ApplyRefusal.NoAnswer, "the window did not run the hand-off");
        form.Shown += async (_, _) =>
        {
            try
            {
                form.Say(UpdateNowStep.Applying, version);
                reply = await Task.Run(work).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning("start-up apply failed: " + ex.GetType().Name + " " + ex.Message);
                reply = ApplyHandOffResult.No(ApplyRefusal.NoAnswer, ex.GetType().Name);
            }
            finally
            {
                form.Finish();
            }
        };
        Application.Run(form);
        return reply;
    }
}
