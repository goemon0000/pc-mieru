using PcMieru.Wire;

namespace PcMieru.Cli.Tests.Management;

/// <summary>
/// One CLI run with the recording doubles in place of the process control, Helper and launcher. The Helper result files go to
/// a temp folder that is removed afterwards, so nothing is left in the real <c>%LOCALAPPDATA%</c>.
/// </summary>
internal sealed class Rig : IDisposable
{
    public Rig()
    {
        HelperDirectory = Fx.TempDirectory();
    }

    public string HelperDirectory { get; }

    public RecordingControl Control { get; private set; } = null!;

    public RecordingHelper Helper { get; } = new();

    public RecordingLauncher Launcher { get; } = new();

    /// <summary>Answer of the change calls (terminate, tree, priority, eco) instead of the Fake's, for the refusal paths.</summary>
    public OperationResult? Forced { get; set; }

    /// <summary>The answer for one process (or the root of one tree) of several; null leaves it to <see cref="Forced"/> or the Fake.</summary>
    public Func<ProcessKey, OperationResult?>? TerminateAnswer { get; set; }

    public TerminatePlan? PlanOverride { get; set; }

    /// <summary>The plan for one root of several; null leaves it to <see cref="PlanOverride"/> or the Fake.</summary>
    public Func<ProcessKey, TerminatePlan?>? PlanAnswer { get; set; }

    /// <summary>Changes the process list the command sees.</summary>
    public Func<ProcessInfo, ProcessInfo>? EditProcess { get; set; }

    /// <summary>Processes that end between the list and the check, as the real policy reports them.</summary>
    public HashSet<uint> Ended { get; } = [];

    public ScriptedServices? Services { get; set; }

    public ScriptedStartup? Startup { get; set; }

    public Task<CliResult> RunAsync(params string[] args) => RunWithAsync(Language.En, args);

    public Task<CliResult> RunWithAsync(Language language, params string[] args) =>
        CliRun.RunAsync(
            args,
            language: language,
            configure: registry =>
            {
                Control = new RecordingControl(registry.Get<IProcessControl>()) { Forced = Forced, TerminateAnswer = TerminateAnswer, PlanOverride = PlanOverride, PlanAnswer = PlanAnswer };
                registry.Set<IProcessControl>(Control);
                if (Ended.Count > 0)
                {
                    registry.Set<IProtectionPolicy>(new EndedPolicy(registry.Get<IProtectionPolicy>(), Ended));
                }

                registry.Set<IHelperClient>(Helper);
                registry.Set<ITaskLauncher>(Launcher);
                if (EditProcess is not null)
                {
                    registry.Set<ISnapshotSource>(new EditedSnapshots(registry.Get<ISnapshotSource>(), EditProcess));
                }

                if (Services is not null)
                {
                    registry.Set<IServiceManager>(Services);
                }

                if (Startup is not null)
                {
                    registry.Set<IStartupManager>(Startup);
                }
            },
            helperDirectory: HelperDirectory);

    private sealed class EndedPolicy(IProtectionPolicy inner, HashSet<uint> ended) : IProtectionPolicy, PcMieru.Core.IFakeImplementation
    {
        public ProtectionVerdict Evaluate(ProcessKey key) => ended.Contains(key.Pid)
            ? new ProtectionVerdict(ProtectionKind.Unknown, "ended") { Ended = true }
            : inner.Evaluate(key);
    }

    /// <summary>No file may be left behind in the Helper folder once a command has ended.</summary>
    public string[] LeftoverFiles() => Directory.Exists(HelperDirectory) ? Directory.GetFiles(HelperDirectory) : [];

    public void Dispose()
    {
        try
        {
            Directory.Delete(HelperDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
