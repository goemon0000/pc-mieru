using System.Diagnostics;
using System.Text;
using PcMieru.Update.Feed;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;
using PcMieru.Wire.Gate;

namespace PcMieru.Update.Tests;

/// <summary>
/// The managed doubles of tests/PcMieru.TxChild and tests/PcMieru.Swap.TestBuild as the FILES of an install: the child as <c>PCMieru.exe</c> (it speaks the verify protocol with the product's own admission and
/// session, and says which generation it is), the test build of the swapper as <c>PCMieru.Swap.exe</c> and as <c>I\update\recover.exe</c> (the real runner, in a real process).
/// </summary>
internal static class ManagedChild
{
    private static readonly string[] ChildFiles = ["PCMieru.TxChild.dll", "PCMieru.TxChild.runtimeconfig.json", "PCMieru.TxChild.deps.json", "PcMieru.Update.dll", "PcMieru.Wire.dll"];
    private static readonly string[] RunnerFiles = ["PCMieru.Swap.TestBuild.dll", "PCMieru.Swap.TestBuild.runtimeconfig.json", "PCMieru.Swap.TestBuild.deps.json", "PcMieru.Update.dll", "PcMieru.Wire.dll"];

    public static string ChildFolder() => Path.Combine(RepoFiles.Root(), "tests", "PcMieru.TxChild", "bin", RepoFiles.Configuration(), "net10.0-windows");

    public static string SwapFolder() => Environment.GetEnvironmentVariable("PCM_SWAP_FOLDER") is { Length: > 0 } published ? published : Path.Combine(RepoFiles.Root(), "tests", "PcMieru.Swap.TestBuild", "bin", RepoFiles.Configuration(), "net10.0-windows");

    public static string ChildExe() => Path.Combine(ChildFolder(), "PCMieru.TxChild.exe");

    /// <summary>The generation's <c>PCMieru.exe</c> is the child double (with the files it needs), and says which generation it is and how it behaves when it is asked to verify.</summary>
    public static void AsProgram(SyntheticSet set, string generation, string mode = "good")
    {
        set.Files["PCMieru.exe"] = File.ReadAllBytes(ChildExe());
        foreach (var name in ChildFiles)
        {
            set.Files[name] = File.ReadAllBytes(Path.Combine(ChildFolder(), name));
        }

        set.Files["generation.txt"] = Encoding.UTF8.GetBytes(generation + "\n");
        set.Files["txchild-mode.txt"] = Encoding.UTF8.GetBytes(mode + "\n");
    }

    /// <summary>The generation's <c>PCMieru.Swap.exe</c> is the test build of the swapper (so that a recover.exe made from it is the recorded one).</summary>
    public static void AsSwapper(SyntheticSet set) => set.Files["PCMieru.Swap.exe"] = File.ReadAllBytes(Path.Combine(SwapFolder(), "PCMieru.Swap.TestBuild.exe"));

    /// <summary>Both generations are the doubles: the old one is "0.5.0" and always good; the new one is "0.5.1" and behaves as <paramref name="newMode"/> when it is asked to verify.</summary>
    public static Action<SyntheticSet, SyntheticSet> Shape(string newMode = "good") => (old, next) =>
    {
        AsProgram(old, "0.5.0");
        AsProgram(next, "0.5.1", newMode);
        AsSwapper(old);
        AsSwapper(next);
    };

    /// <summary>Puts the real runner (a process of the swapper's test build) where it belongs: <c>I\update\recover.exe</c> and what a managed program needs beside it.</summary>
    public static void PlaceRunner(string install)
    {
        var update = Path.Combine(install, "update");
        Directory.CreateDirectory(update);
        File.Copy(Path.Combine(SwapFolder(), "PCMieru.Swap.TestBuild.exe"), Path.Combine(update, "recover.exe"), overwrite: true);
        foreach (var name in RunnerFiles)
        {
            var source = Path.Combine(SwapFolder(), name);
            if (!File.Exists(source))
            {
                // Only a NativeAOT test build (PCM_SWAP_FOLDER) has no managed files beside it; the ordinary test build must have all of them, or a missing file would pass silently.
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PCM_SWAP_FOLDER")))
                {
                    throw new FileNotFoundException("The test build of the swapper is missing a file the runner needs: " + name, source);
                }

                continue;
            }

            File.Copy(source, Path.Combine(update, name), overwrite: true);
        }
    }

    /// <summary>
    /// Whether the child that wrote <paramref name="report"/> has ended. Windows gives the id of an ended process to a new one, so an id alone says nothing: a process that started after the child wrote its report is another one.
    /// </summary>
    public static bool IsGone(int pid, string report)
    {
        var reported = File.GetCreationTimeUtc(report);
        var until = Environment.TickCount64 + 30_000; // a safety net: the loop ends the moment the process is gone
        while (Environment.TickCount64 < until)
        {
            if (!IsRunning(pid, reported))
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return false;
    }

    /// <summary>Whether the process with this id runs and was already there at <paramref name="seen"/> (UTC).</summary>
    public static bool IsRunning(int pid, DateTime seen)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.StartTime.ToUniversalTime() <= seen;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false; // no such process, or it ended between the two questions
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // not ours to open: the child runs as this user, so this is another process with its old id
        }
    }
}

/// <summary>
/// The launch check with REAL processes: <see cref="ProductionLaunchVerifier"/> starts the child double as the new generation's <c>PCMieru.exe --verify-update</c> (limited inheritance, a job object) from inside the
/// swap transaction, the double admits itself with the product's own <see cref="VerifyAdmission"/> from the gate handle it was handed, and every way the check can go wrong ends the swap as a rollback with the child dead.
/// </summary>
public sealed class LaunchProcessTests
{
    // 259 is what Windows answers for a program that has not ended: it must never be said as an exit code, and a crash status is said in the form it is looked up by.
    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(259, "259")]
    [InlineData(unchecked((int)0xC0000005), "0xC0000005")]
    [InlineData(unchecked((int)0xE0434352), "0xE0434352")]
    public void Exit_codes_are_said_in_decimal_unless_they_are_a_status(int code, string expected) =>
        Assert.Equal(expected, ProductionLaunchVerifier.Code(code));

    // Only the ping phase is shortened. The attempt's own Total stays the product's (TxLimits.LaunchTotal, 120 s): no mode below can reach it, so what ends a failing attempt is a short deadline and never that time.
    private sealed class ShorterCheck(ILaunchVerifier inner) : ILaunchVerifier, ILaunchDiagnostics
    {
        public List<LaunchRequest> Requests { get; } = [];

        public string? LastFailure => (inner as ILaunchDiagnostics)?.LastFailure;

        public LaunchVerdict LaunchAndVerify(LaunchRequest request)
        {
            Requests.Add(request);
            return inner.LaunchAndVerify(request with { UiCheck = TimeSpan.FromSeconds(2) });
        }
    }

    private sealed record Attempt(int Number, nint Gate, nint Pipe, string Report)
    {
        public int Pid => int.Parse(Lines.First(l => l.StartsWith("pid ", StringComparison.Ordinal))[4..], System.Globalization.CultureInfo.InvariantCulture);

        public string[] Lines => File.ReadAllLines(Report);

        public string Inherited => Lines.First(l => l.StartsWith("inherited ", StringComparison.Ordinal))[10..];
    }

    private sealed record Run(TxResult Result, Rig Rig, ShorterCheck Check, List<Attempt> Attempts, TimeSpan Took);

    private static Run SwapWith(string mode, Rig rig, bool inspectInheritance = false)
    {
        var attempts = new List<Attempt>();
        using var gate = rig.Enter();
        Assert.True(gate.IsOpen, "the gate must be enterable: " + gate.Reason);

        // A good child gets generous times (the attempt's 120 s is the product's TxLimits.LaunchTotal; 60 s to draw and 30 s per pong are the test's own), so a slow runner cannot fail it: what it is verified for is not a
        // speed. The ways to fail keep the short ones (4 s to draw, the product's 2 s per pong): their outcome is the deadline, and a slow machine only makes the deadline come sooner for them.
        var good = mode == "good";
        var timings = good
            ? new VerifyTimings { DrawnBudget = TimeSpan.FromSeconds(60), PongDeadline = TimeSpan.FromSeconds(30), RetryPause = TimeSpan.Zero }
            : new VerifyTimings { DrawnBudget = TimeSpan.FromSeconds(4), RetryPause = TimeSpan.Zero };
        var verifier = new ProductionLaunchVerifier(gate, timings)
        {
            ArgumentsOf = (tx, g, p) =>
            {
                var report = Path.Combine(rig.Root, $"report-{attempts.Count + 1}.txt");
                attempts.Add(new Attempt(attempts.Count + 1, g, p, report));
                var arguments = VerifyAdmission.ArgumentsFor(tx, g, p) + " " + mode + " " + LaunchNative.Quote(report);
                return inspectInheritance ? FormattableString.Invariant($"{arguments} {Environment.ProcessId}") : arguments;
            },
        };
        var check = new ShorterCheck(verifier);
        var clock = Stopwatch.StartNew();
        var result = SwapTransaction.Run(gate, new SwapRequest(rig.Staged), Rig.Seams(launcher: check));
        return new Run(result, rig, check, attempts, clock.Elapsed);
    }

    [Fact]
    public void A_good_child_is_verified_for_the_check_time_and_the_swap_is_committed()
    {
        using var rig = Rig.Create("lp-good", recorded: true, ManagedChild.Shape());
        var run = SwapWith("good", rig);
        Assert.Equal(TxOutcome.Committed, run.Result.Outcome);
        Assert.Single(run.Attempts);
        Assert.True(run.Took.TotalSeconds >= 2, $"the check took {run.Took}"); // at least the two seconds of good answers, then done (no upper bound: a verdict of Failed past its own time is what the outcome above says)
        Assert.True(ManagedChild.IsGone(run.Attempts[0].Pid, run.Attempts[0].Report), "the verified child must have ended after done");
        rig.AssertTree(Generation.New, "after a verified swap");
        using var again = rig.Enter();
        Assert.True(again.IsOpen, "the gate must be free once the runner is done: " + again.Reason);
    }

    [Fact]
    public void The_child_gets_exactly_the_gate_and_the_pipe_and_nothing_else()
    {
        using var rig = Rig.Create("lp-handles", recorded: true, ManagedChild.Shape());
        Assert.True(LaunchNative.TryCreatePipe(out var extraServer, out var extraInheritableClient));
        using var server = extraServer;
        using var client = extraInheritableClient;
        var run = SwapWith("good", rig, inspectInheritance: true);
        Assert.Equal(TxOutcome.Committed, run.Result.Outcome);
        var attempt = run.Attempts.Single();
        var values = attempt.Inherited.Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(((ulong)attempt.Gate).ToString(System.Globalization.CultureInfo.InvariantCulture), values);
        Assert.Contains(((ulong)attempt.Pipe).ToString(System.Globalization.CultureInfo.InvariantCulture), values);
        // EVERY inheritable handle of the child, as (value, kind). The baseline is what the same child has of its own when it is started with bInheritHandles = FALSE (nothing of this process reaches it): the handles
        // its runtime makes for itself. What the launcher hands over must be exactly baseline + the gate (a file, by its value) + the pipe (a pipe, by its value): a second file or pipe, a mutex, a process...
        // is a handle the launcher let through. The extra pipe the test holds (inheritable) must not be among them.
        var baseline = KindsOf(RunBaselineChild());
        var inherited = HandlesOf(attempt.Lines).ToList();
        Assert.True(inherited.Remove(((ulong)attempt.Gate, "file")), "the gate (by value and kind) is not among the inherited handles: " + Describe(inherited));
        Assert.True(inherited.Remove(((ulong)attempt.Pipe, "pipe")), "the pipe (by value and kind) is not among the inherited handles: " + Describe(inherited));
        Assert.Equal(string.Join(',', baseline.Order(StringComparer.Ordinal)), string.Join(',', inherited.Select(h => h.Kind).Order(StringComparer.Ordinal)));
        Assert.DoesNotContain(inherited, h => h.Value == (ulong)extraInheritableClient.DangerousGetHandle());
    }

    // The one handle a managed child has of its own before Main, as the child itself reports it: the kernel type, the object name ("unnamed" = none) and the kind of event.
    private const string OwnEvent = "other-Event(unnamed,notification)";

    [Fact]
    public void The_handles_a_child_has_of_its_own_are_what_the_handle_check_expects_as_its_baseline()
    {
        // A managed child has one inheritable event of its own before Main (seen with bInheritHandles = FALSE, so no parent made it; a native child started the same way has none, so it is the .NET runtime's, not
        // Windows'). It is pinned to its kind, not only its type: an Event, with NO name (NtQueryObject ObjectNameInformation gives an empty name, so no other process can open it by name) and a notification
        // (manual-reset) one (NtQueryEvent EventBasicInformation). Which part of the runtime owns it cannot be told from these queries; the diagnostics, event-pipe, GC and tiering switches do not remove it. The handle
        // check below allows exactly this (by comparison with this baseline and with the fixed form), so a runtime that adds a named event, a mutex or a second one is seen, and if the runtime stops making it the
        // allowance has nothing to stand on and the check must go back to "the gate and the pipe and nothing else".
        var baseline = KindsOf(RunBaselineChild());
        Assert.Equal([OwnEvent], baseline);
    }

    [Fact]
    public void The_child_reports_a_leaked_handle_even_when_the_parent_has_already_closed_its_copy()
    {
        // The product's launcher hands over exactly two handles, so a leak cannot be made through it. This makes the leak by hand, with the product's own starter and ONE handle in its list (the extra pipe end), closed by
        // the parent right after the start, like the runner closes its launch copies. The child's report must still name it (it used to be found only while the parent held a handle of that value). Nothing else of this
        // process is inherited (the list is exact), so other tests running at the same time cannot change what the child has: it is the baseline plus that one pipe end.
        var baseline = KindsOf(RunBaselineChild());
        Assert.True(LaunchNative.TryCreatePipe(out var extraServer, out var extraInheritableClient));
        using var server = extraServer;
        var leaked = (ulong)extraInheritableClient.DangerousGetHandle();
        var lines = RunReportingChild(exe => commandLine =>
        {
            var child = LaunchNative.TryStart(new LaunchNative.StartRequest(exe, commandLine, Path.GetDirectoryName(exe)!, [(nint)leaked], NoWindow: true, InJob: false), out var error);
            Assert.True(child is not null, "the child did not start: " + error);
            extraInheritableClient.Dispose();
            return () =>
            {
                using (child)
                {
                    return child.WaitForExit(TimeSpan.FromSeconds(60));
                }
            };
        });
        extraInheritableClient.Dispose();
        var inherited = HandlesOf(lines).ToList();
        Assert.Contains((leaked, "pipe"), inherited);
        Assert.True(inherited.Remove((leaked, "pipe")));
        Assert.Equal(string.Join(',', baseline.Order(StringComparer.Ordinal)), string.Join(',', inherited.Select(h => h.Kind).Order(StringComparer.Ordinal)));
    }

    /// <summary>The (value, kind) of the child's inheritable handles ("file", "pipe", "other-Event", ...), from its "inheritedkinds" line (items separated by '|': a kind such as "other-Event(unnamed,notification)" has commas in it).</summary>
    private static IEnumerable<(ulong Value, string Kind)> HandlesOf(string[] lines) => lines.First(l => l.StartsWith("inheritedkinds ", StringComparison.Ordinal))[15..]
        .Split('|', StringSplitOptions.RemoveEmptyEntries).Select(item =>
        {
            var colon = item.IndexOf(':', StringComparison.Ordinal);
            return (ulong.Parse(item[..colon], System.Globalization.CultureInfo.InvariantCulture), item[(colon + 1)..]);
        });

    private static string[] KindsOf(string[] lines) => HandlesOf(lines).Select(h => h.Kind).ToArray();

    private static string Describe(IEnumerable<(ulong Value, string Kind)> handles) => string.Join(',', handles.Select(h => FormattableString.Invariant($"{h.Value}:{h.Kind}")));

    /// <summary>
    /// The test child in its verify mode, started with bInheritHandles = FALSE: nothing of this process reaches it, so what it reports is what its own runtime made inheritable (the baseline). The result does not
    /// depend on what any other test does at the same time.
    /// </summary>
    private static string[] RunBaselineChild() => RunReportingChild(exe => commandLine =>
    {
        var process = NoInheritance.Start(exe, commandLine);
        Assert.True(process != 0, "the child did not start: " + System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
        return () =>
        {
            try
            {
                return LaunchNative.WaitForProcessHandle(process, TimeSpan.FromSeconds(60));
            }
            finally
            {
                LaunchNative.CloseHandle(process);
            }
        };
    });

    /// <summary>
    /// Starts the test child in its verify mode with the starter it is given (exe, then command line, which returns a wait for the end of the child) and returns the child's report.
    /// </summary>
    private static string[] RunReportingChild(Func<string, Func<string, Func<bool>>> starter)
    {
        var folder = Path.Combine(Path.GetTempPath(), "pcm-leak-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var report = Path.Combine(folder, "report.txt");
            var exe = ManagedChild.ChildExe();
            var arguments = new[] { VerifyAdmission.Option, "0123456789ab", "0", "0", "good", LaunchNative.Quote(report), Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            var wait = starter(exe)(LaunchNative.Quote(exe) + " " + string.Join(' ', arguments));
            Assert.True(wait(), "the child did not end");
            return File.ReadAllLines(report);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>CreateProcessW with bInheritHandles = FALSE (and no window): the child gets nothing of this process.</summary>
    private static class NoInheritance
    {
        private const uint CreateNoWindow = 0x08000000;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public uint Size;
            public nint Reserved, Desktop, Title;
            public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            public ushort ShowWindow, Reserved2Size;
            public nint Reserved2, StdInput, StdOutput, StdError;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public nint Process, Thread;
            public uint ProcessId, ThreadId;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string application, StringBuilder commandLine, nint processAttributes, nint threadAttributes, bool inherit, uint flags, nint environment, string? directory, ref StartupInfo startup, out ProcessInfo information);

        /// <summary>The process handle of the started program (the caller closes it), or 0.</summary>
        public static nint Start(string exe, string commandLine)
        {
            var startup = default(StartupInfo);
            startup.Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<StartupInfo>();
            if (!CreateProcess(exe, new StringBuilder(commandLine), 0, 0, inherit: false, CreateNoWindow, 0, Path.GetDirectoryName(exe), ref startup, out var information))
            {
                return 0;
            }

            LaunchNative.CloseHandle(information.Thread);
            return information.Process;
        }
    }

    [Fact]
    public void A_process_that_started_after_the_child_was_seen_is_not_the_child()
    {
        using var self = Process.GetCurrentProcess();
        var started = self.StartTime.ToUniversalTime();
        Assert.True(ManagedChild.IsRunning(self.Id, started.AddSeconds(1)), "a process that was there when it was seen is running");
        Assert.False(ManagedChild.IsRunning(self.Id, started.AddSeconds(-1)), "the id was given to a later process");
    }

    [Theory]
    [InlineData("hang")]
    [InlineData("nopong")]
    [InlineData("die")]
    [InlineData("dielate")]
    [InlineData("nodrawn")]
    public void Every_way_the_check_can_fail_ends_as_a_rollback_with_the_child_dead_and_the_build_blocked(string mode)
    {
        using var rig = Rig.Create("lp-fail-" + mode, recorded: true, ManagedChild.Shape());
        var run = SwapWith(mode, rig);
        Assert.Equal(TxOutcome.RolledBack, run.Result.Outcome);
        Assert.Equal(TxReason.LaunchFailed, run.Result.Reason);
        Assert.Equal(TxLimits.MaxLaunchAttempts, run.Attempts.Count);

        // The reason of every attempt is in the detail (what last-result.json keeps): a launch check that fails on a person's PC must say how it failed.
        Assert.Contains("did not start in 3 attempts (1: ", run.Result.Detail, StringComparison.Ordinal);
        Assert.Contains("; 2: ", run.Result.Detail, StringComparison.Ordinal);
        Assert.Contains("; 3: ", run.Result.Detail, StringComparison.Ordinal);
        Assert.Contains(" s", run.Result.Detail, StringComparison.Ordinal);
        Assert.All(run.Attempts, attempt => Assert.True(ManagedChild.IsGone(attempt.Pid, attempt.Report), $"attempt {attempt.Number} ({mode}): the child must be killed"));
        rig.AssertTree(Generation.Old, "after a failed launch check (" + mode + ")");
        var blocked = BlockedTags.Read(rig.Paths.Blocked);
        Assert.Contains(blocked, tag => tag.BuildId == rig.New.BuildId);

        // Each attempt ends by its short deadline (4 s to draw, 2 s per pong), so all of them together end before one whole-attempt time (120 s) could have run out. If a short deadline stopped firing, every attempt
        // would run to that 120 s and this would fail on any machine: the bound is a proof of the deadlines, not a speed.
        Assert.True(run.Took < TxLimits.LaunchTotal, $"the swap took {run.Took}");
    }

    [Fact]
    public void A_closed_pipe_of_a_program_that_still_runs_says_so_with_the_time_of_the_failure_not_of_the_wait_for_its_exit_code()
    {
        using var rig = Rig.Create("lp-closepipe", recorded: true, ManagedChild.Shape());
        var run = SwapWith("closepipe", rig);
        Assert.Equal(TxOutcome.RolledBack, run.Result.Outcome);
        Assert.Equal(TxReason.LaunchFailed, run.Result.Reason);
        Assert.Contains("the pipe closed while it was still running", run.Result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("code 259", run.Result.Detail, StringComparison.Ordinal);

        // Naming the state takes up to 2 s of waiting for an exit code that never comes (it still runs). The seconds in the text must not include that wait: they add up to the swap's time minus (about) 2 s per attempt.
        var told = System.Text.RegularExpressions.Regex.Matches(run.Result.Detail, @"after (\d+(?:\.\d)?) s")
            .Sum(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(told <= run.Took.TotalSeconds - 1.9 * TxLimits.MaxLaunchAttempts, $"the attempts say {told} s in all but the swap took {run.Took.TotalSeconds:0.0} s");
    }

    [Fact]
    public void A_failed_attempt_is_followed_by_a_pause_that_grows_before_the_next_one()
    {
        using var rig = Rig.Create("lp-pause", recorded: true, ManagedChild.Shape());
        using var gate = rig.Enter();
        Assert.True(gate.IsOpen, gate.Reason);
        var timings = new VerifyTimings { DrawnBudget = TimeSpan.FromSeconds(4), RetryPause = TimeSpan.FromSeconds(1) };
        var verifier = new ProductionLaunchVerifier(gate, timings) { Executable = Path.Combine(rig.Root, "no-such-program.exe") };
        var first = Stopwatch.StartNew();
        verifier.LaunchAndVerify(new LaunchRequest(rig.Paths.Install, "000000000000", 1, 3, rig.New.Version, rig.New.BuildId, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)));
        var firstTook = first.Elapsed;
        var third = Stopwatch.StartNew();
        verifier.LaunchAndVerify(new LaunchRequest(rig.Paths.Install, "000000000000", 3, 3, rig.New.Version, rig.New.BuildId, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)));
        Assert.True(firstTook < TimeSpan.FromSeconds(1), $"attempt 1 must not wait: {firstTook}");
        Assert.True(third.Elapsed >= TimeSpan.FromSeconds(2), $"attempt 3 waits twice the step: {third.Elapsed}");
        Assert.StartsWith("the program could not be started", verifier.LastFailure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12abc")]
    [InlineData("zzzzzzzzzzzz 4000000000 4000000004")]
    public void A_hand_typed_verify_command_with_bad_arguments_is_refused_before_anything_starts(string tail)
    {
        using var rig = Rig.Create("lp-hand-bad", recorded: true, ManagedChild.Shape());
        var info = new ProcessStartInfo(rig.ExePath, VerifyAdmission.Option + " " + tail) { WorkingDirectory = rig.Install };
        var ran = BoundedProcess.Run(info, TimeSpan.FromSeconds(60));
        Assert.Equal(VerifyExit.BadArguments, ran.ExitCode);
        Assert.False(File.Exists(Path.Combine(rig.Root, "started.log")));
    }

    [Fact]
    public void A_hand_typed_verify_command_with_numbers_that_are_not_handles_is_refused_and_changes_nothing()
    {
        using var rig = Rig.Create("lp-hand-numbers", recorded: true, ManagedChild.Shape());
        var before = Rig.Snapshot(rig.Install, includeUpdate: true);
        var info = new ProcessStartInfo(rig.ExePath, VerifyAdmission.Option + " 12abc0123456 4000000000 4000000004") { WorkingDirectory = rig.Install };
        var ran = BoundedProcess.Run(info, TimeSpan.FromSeconds(60));
        Assert.NotEqual(0, ran.ExitCode);
        Assert.Equal(VerifyExit.PipeInvalid, ran.ExitCode);
        Assert.False(File.Exists(Path.Combine(rig.Root, "started.log")));
        rig.AssertUnchanged(before, "a hand-typed verify command", includeUpdate: true);
    }
}

/// <summary>
/// <see cref="VerifyAdmission.Admit"/> with REAL handles in this process: the gate this test holds exclusively (and a duplicate of it, as the runner hands down), pipes, files, other installs, and a journal that does
/// or does not wait for the check. Nothing is believed from the command line alone.
/// </summary>
public sealed class VerifyAdmissionHandleTests
{
    private const string Option = VerifyAdmission.Option;

    private static string[] Args(string tx, nint gate, nint pipe) =>
        [Option, tx, ((ulong)gate).ToString(System.Globalization.CultureInfo.InvariantCulture), ((ulong)pipe).ToString(System.Globalization.CultureInfo.InvariantCulture)];

    private static (Microsoft.Win32.SafeHandles.SafeFileHandle Server, Microsoft.Win32.SafeHandles.SafeFileHandle Client) Pipe()
    {
        Assert.True(LaunchNative.TryCreatePipe(out var server, out var client));
        return (server, client);
    }

    /// <summary>Runs the swap with a launcher that looks at the world while the journal is VerifyPending (the only time admission can say yes).</summary>
    private static void WhileVerifyPending(Rig rig, Action<GateEntry, string> look)
    {
        using var gate = rig.Enter();
        Assert.True(gate.IsOpen);
        var launcher = new FakeLauncher(LaunchVerdict.Ok) { OnCall = request => look(gate, request.Tx) };
        var result = SwapTransaction.Run(gate, new SwapRequest(rig.Staged), Rig.Seams(launcher: launcher));
        Assert.Equal(TxOutcome.Committed, result.Outcome);
    }

    [Fact]
    public void The_exclusive_gate_the_runner_duplicates_and_a_pipe_are_admitted_while_the_journal_waits_for_this_check()
    {
        using var rig = Rig.Create("va-good", recorded: true);
        var admitted = false;
        WhileVerifyPending(rig, (gate, tx) =>
        {
            var (server, client) = Pipe();
            using var serverChannel = new PipeChannel(server);
            var clientValue = client.DangerousGetHandle();
            client.SetHandleAsInvalid(); // the admission owns this value now
            var copy = gate.DuplicateForChild();
            Assert.NotEqual(0, copy);
            using var entry = VerifyAdmission.Admit(Args(tx, copy, clientValue), rig.ExePath, out var code);
            Assert.NotNull(entry);
            Assert.Equal(VerifyExit.Done, code);
            Assert.Equal(tx, entry.Tx);
            Assert.True(entry.Gate.IsOpen);
            Assert.True(entry.Channel.Send("hello"));
            Assert.True(serverChannel.TryReceive(TimeSpan.FromSeconds(30), out var line));
            Assert.Equal("hello", line);
            admitted = true;
        });
        Assert.True(admitted, "the launcher was never asked");
    }

    [Fact]
    public void Another_transactions_id_is_refused_because_the_journal_is_not_waiting_for_it()
    {
        using var rig = Rig.Create("va-tx", recorded: true);
        var seen = false;
        WhileVerifyPending(rig, (gate, tx) =>
        {
            var (server, client) = Pipe();
            using var serverChannel = new PipeChannel(server);
            using (client)
            {
                var copy = gate.DuplicateForChild();
                var other = tx[0] == 'a' ? "b" + tx[1..] : "a" + tx[1..];
                using var entry = VerifyAdmission.Admit(Args(other, copy, client.DangerousGetHandle()), rig.ExePath, out var code);
                Assert.Null(entry);
                Assert.Equal(VerifyExit.NotWaitingForVerification, code);
                Assert.True(LaunchNative.IsPipe(client.DangerousGetHandle()), "a refused pipe handle is still the caller's");
                seen = true;
            }
        });
        Assert.True(seen);
    }

    [Fact]
    public void A_handle_that_is_not_a_pipe_is_refused_first()
    {
        using var rig = Rig.Create("va-notpipe", recorded: true);
        using var gate = rig.Enter();
        var copy = gate.DuplicateForChild();
        using var plain = File.OpenHandle(Path.Combine(rig.Root, "plain.bin"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var entry = VerifyAdmission.Admit(Args("0123456789ab", copy, plain.DangerousGetHandle()), rig.ExePath, out var code);
        Assert.Null(entry);
        Assert.Equal(VerifyExit.PipeInvalid, code);
        LaunchNative.CloseHandle(copy);
    }

    [Fact]
    public void A_file_that_is_not_the_gate_is_refused_even_with_a_good_pipe()
    {
        using var rig = Rig.Create("va-notgate", recorded: true);
        var (server, client) = Pipe();
        using var serverChannel = new PipeChannel(server);
        using (client)
        using (var plain = File.OpenHandle(Path.Combine(rig.Root, "plain.bin"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            using var entry = VerifyAdmission.Admit(Args("0123456789ab", plain.DangerousGetHandle(), client.DangerousGetHandle()), rig.ExePath, out var code);
            Assert.Null(entry);
            Assert.Equal(VerifyExit.GateNotInherited, code);
        }
    }

    [Fact]
    public void The_exclusive_gate_of_another_install_is_refused()
    {
        using var mine = Rig.Create("va-mine", recorded: true);
        using var theirs = Rig.Create("va-theirs", recorded: true);
        using var theirGate = theirs.Enter();
        var copy = theirGate.DuplicateForChild();
        var (server, client) = Pipe();
        using var serverChannel = new PipeChannel(server);
        using (client)
        {
            using var entry = VerifyAdmission.Admit(Args("0123456789ab", copy, client.DangerousGetHandle()), mine.ExePath, out var code);
            Assert.Null(entry);
            Assert.Equal(VerifyExit.GateNotInherited, code);
        }

        LaunchNative.CloseHandle(copy);
    }

    [Fact]
    public void A_gate_that_is_held_shared_like_every_ordinary_program_does_is_not_what_the_runner_gives()
    {
        using var rig = Rig.Create("va-shared", recorded: true);
        using var shared = InstallGate.EnterStartup(rig.ExePath);
        Assert.True(shared.IsOpen, shared.Reason);
        var copy = shared.DuplicateForChild();
        var (server, client) = Pipe();
        using var serverChannel = new PipeChannel(server);
        using (client)
        {
            using var entry = VerifyAdmission.Admit(Args("0123456789ab", copy, client.DangerousGetHandle()), rig.ExePath, out var code);
            Assert.Null(entry);
            Assert.Equal(VerifyExit.GateNotInherited, code);
        }

        LaunchNative.CloseHandle(copy);
    }

    [Fact]
    public void A_real_exclusive_gate_without_a_journal_that_waits_is_refused()
    {
        using var rig = Rig.Create("va-nojournal", recorded: true);
        using var gate = rig.Enter();
        var copy = gate.DuplicateForChild();
        var (server, client) = Pipe();
        using var serverChannel = new PipeChannel(server);
        using (client)
        {
            using var entry = VerifyAdmission.Admit(Args("0123456789ab", copy, client.DangerousGetHandle()), rig.ExePath, out var code);
            Assert.Null(entry);
            Assert.Equal(VerifyExit.NotWaitingForVerification, code);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Shapes_that_are_not_a_verify_command_are_refused_with_the_bad_arguments_code(int shape)
    {
        using var rig = Rig.Create("va-shape" + shape, recorded: true);
        string[] args = shape switch
        {
            0 => [Option],
            1 => [Option, "0123456789ab", "5", "5"], // the same value twice
            2 => [Option, "0123456789ab", "0", "7"], // not a handle
            _ => [Option, "0123456789AB", "9", "7"], // upper case is not a transaction id
        };
        using var entry = VerifyAdmission.Admit(args, rig.ExePath, out var code);
        Assert.Null(entry);
        Assert.Equal(VerifyExit.BadArguments, code);
    }
}

/// <summary>
/// The hand-off with a real chain of processes: the GUI double (<c>tests/PcMieru.TxChild handoff</c>, the product's own <see cref="GuiHandOff"/>) starts the real runner (<c>I\update\recover.exe</c> is a copy of the
/// swapper's test build), sends the one message over the pipe and, once the runner says "accepted", ends like the GUI does; the runner waits for that process's handle, enters the gate exclusively, re-checks from the
/// disk, swaps, starts the new generation's <c>PCMieru.exe --verify-update</c> (the child double) and, at the end, starts the generation that is left (a line in started.log).
/// </summary>
public sealed class HandOffProcessTests
{
    private sealed record Chain(int GuiExit, string GuiOutput);

    private static Chain RunGuiDouble(ApplyRig rig, StagedUpdate? staged = null)
    {
        staged ??= rig.Staged;
        var info = new ProcessStartInfo(ManagedChild.ChildExe())
        {
            WorkingDirectory = rig.Rig.Root,
        };
        foreach (var argument in new[] { "handoff", InstallGate.InstallFolderOf(rig.Rig.ExePath)!, staged.Folder, staged.ManifestSha256, staged.Version, staged.BuildId, staged.Tag })
        {
            info.ArgumentList.Add(argument);
        }

        Runner(info, rig);
        var ran = BoundedProcess.Run(info, TimeSpan.FromSeconds(120));
        return new Chain(ran.ExitCode, ran.Output);
    }

    /// <summary>The environment of the test build of the swapper (it works on this one install, with this L): passed down by the GUI double to the runner it starts.</summary>
    private static void Runner(ProcessStartInfo info, ApplyRig rig)
    {
        info.Environment[PcMieru.Swap.TestBuild.TestEntry.Variable] = InstallGate.InstallFolderOf(rig.Rig.ExePath);
        info.Environment[PcMieru.Swap.TestBuild.TestEntry.LocalVariable] = rig.Local;
        info.Environment[PcMieru.Swap.TestBuild.TestEntry.NotElevatedVariable] = "1"; // the machine's token is not what these tests are about (an elevated CI runner would refuse every run)
    }

    private static string StartedLog(ApplyRig rig) => Path.Combine(rig.Rig.Root, "started.log");

    /// <summary>The runner is a process of its own that outlives the GUI double: waits for what it was supposed to do (a line in started.log) and for the runner to be gone.</summary>
    private static string[] WaitForStarted(ApplyRig rig, int lines)
    {
        var until = Environment.TickCount64 + 120_000;
        while (Environment.TickCount64 < until)
        {
            try
            {
                var seen = File.Exists(StartedLog(rig)) ? File.ReadAllLines(StartedLog(rig)) : [];
                if (seen.Length >= lines && RunnerGone(rig))
                {
                    return seen;
                }
            }
            catch (IOException)
            {
                // being appended to
            }

            Thread.Sleep(100);
        }

        Assert.Fail("the runner did not finish what it was asked to do. last-result: " + (rig.LastResultOnDisk()?.ToString() ?? "none"));
        return [];
    }

    private static bool RunnerGone(ApplyRig rig)
    {
        var path = rig.Rig.Paths.Recover;
        foreach (var process in Process.GetProcessesByName("recover"))
        {
            try
            {
                if (string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase) && !process.HasExited)
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // gone or not ours
            }
            finally
            {
                process.Dispose();
            }
        }

        return true;
    }

    private static void AssertUserFilesInLocalUnchanged(ApplyRig rig)
    {
        foreach (var name in ApplyRig.UserFilesInLocal)
        {
            Assert.Equal(SyntheticSet.Bytes(name, 777), File.ReadAllBytes(Path.Combine(rig.Local, name.Replace('/', Path.DirectorySeparatorChar))));
        }
    }

    [Fact]
    public void A_good_new_generation_is_swapped_in_verified_and_started_and_the_users_files_are_untouched()
    {
        using var rig = new ApplyRig("hp-good", shape: ManagedChild.Shape());
        ManagedChild.PlaceRunner(rig.Rig.Install);
        var guiOutput = RunGuiDouble(rig);
        Assert.Equal(0, guiOutput.GuiExit);
        Assert.Contains("handoff accepted", guiOutput.GuiOutput);

        var started = WaitForStarted(rig, 1);
        Assert.Single(started);
        Assert.StartsWith("started 0.5.1 ", started[0], StringComparison.Ordinal);
        Assert.Equal(("committed", "none"), rig.LastResultOnDisk());
        rig.Rig.AssertTree(Generation.New, "after the chain, committed");
        AssertUserFilesInLocalUnchanged(rig);
    }

    [Fact]
    public void A_new_generation_that_cannot_be_verified_is_rolled_back_the_old_one_starts_and_the_tag_is_blocked()
    {
        using var rig = new ApplyRig("hp-back", shape: ManagedChild.Shape("die"));
        ManagedChild.PlaceRunner(rig.Rig.Install);
        var gui = RunGuiDouble(rig);
        Assert.Equal(0, gui.GuiExit);

        var started = WaitForStarted(rig, 1);
        Assert.Single(started);
        Assert.StartsWith("started 0.5.0 ", started[0], StringComparison.Ordinal);
        Assert.Equal(("rolledBack", "launchFailed"), rig.LastResultOnDisk());
        Assert.Contains(BlockedTags.Read(rig.Rig.Paths.Blocked), tag => tag.BuildId == rig.Rig.New.BuildId);
        rig.Rig.AssertTree(Generation.Old, "after the chain, rolled back");
        AssertUserFilesInLocalUnchanged(rig);
    }

    [Fact]
    public void A_runner_that_refuses_leaves_the_gui_open_and_changes_nothing()
    {
        using var rig = new ApplyRig("hp-refuse", shape: ManagedChild.Shape());
        ManagedChild.PlaceRunner(rig.Rig.Install);
        File.WriteAllText(rig.GuiIni, "update.mode=notify\n");
        var before = rig.Snapshot();
        var gui = RunGuiDouble(rig);
        Assert.Equal(ChildModes5, gui.GuiExit);
        Assert.Contains("handoff refused NotAutomatic", gui.GuiOutput);
        Assert.True(RunnerGone(rig) || SpinUntilGone(rig));
        Assert.False(File.Exists(StartedLog(rig)), "a refusal starts nothing (the GUI is still the one that is open)");
        rig.AssertUnchanged(before, "a refused hand-off");
    }

    private const int ChildModes5 = 5;

    private static bool SpinUntilGone(ApplyRig rig)
    {
        var until = Environment.TickCount64 + 30_000;
        while (Environment.TickCount64 < until && !RunnerGone(rig))
        {
            Thread.Sleep(100);
        }

        return RunnerGone(rig);
    }

    [Fact]
    public void A_stage_whose_manifest_hash_is_not_the_one_sent_is_refused_and_changes_nothing()
    {
        using var rig = new ApplyRig("hp-hash", shape: ManagedChild.Shape());
        ManagedChild.PlaceRunner(rig.Rig.Install);
        var before = rig.Snapshot();
        var wrong = rig.Staged with { ManifestSha256 = new string('0', 64) };
        var gui = RunGuiDouble(rig, wrong);
        Assert.Equal(ChildModes5, gui.GuiExit);
        Assert.Contains("handoff refused StageChanged", gui.GuiOutput);
        Assert.True(SpinUntilGone(rig));
        rig.AssertUnchanged(before, "a stage that is not the one that was sent");
    }

    [Fact]
    public void Recover_exe_started_by_hand_with_apply_and_no_message_exits_with_a_code_and_changes_nothing()
    {
        using var rig = new ApplyRig("hp-hand", shape: ManagedChild.Shape());
        ManagedChild.PlaceRunner(rig.Rig.Install);
        var before = rig.Snapshot();
        var info = new ProcessStartInfo(rig.Rig.Paths.Recover, "--apply 4000000000 4000000004") { WorkingDirectory = rig.Rig.Install };
        Runner(info, rig);
        var ran = BoundedProcess.Run(info, TimeSpan.FromSeconds(60));
        Assert.Equal(SwapExit.BadCommandLine, ran.ExitCode);
        Assert.False(File.Exists(StartedLog(rig)));
        rig.AssertUnchanged(before, "recover.exe --apply with nothing to apply");
    }
}
