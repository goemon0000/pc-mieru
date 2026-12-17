using System.Diagnostics;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;
using PcMieru.Wire.Gate;

namespace PcMieru.Gui.Tests;

public sealed class VerifyUpdateEntryTests
{
    private const string Tx = "0123456789ab";

    // PCM_VERIFY_FOLDER (a folder of a published build, e.g. the unzipped release) is used instead of the build output.
    private static string BuildFolder => Environment.GetEnvironmentVariable("PCM_VERIFY_FOLDER") is { Length: > 0 } published ? published : Path.Combine(Harness.GuiSource, "bin",
#if DEBUG
        "Debug",
#else
        "Release",
#endif
        "net10.0-windows");

    [Fact]
    public void Numeric_handles_without_inheritance_are_refused_before_a_window_opens()
    {
        var info = new ProcessStartInfo(Path.Combine(BuildFolder, "PCMieru.exe"), $"--verify-update {Tx} 4000000000 4000000004")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(info);
        Assert.NotNull(process);
        try
        {
            var timer = Stopwatch.StartNew();
            while (!process.WaitForExit(20) && timer.Elapsed < TimeSpan.FromSeconds(60))
            {
                process.Refresh();
                Assert.Equal(0, process.MainWindowHandle);
            }

            Assert.True(process.HasExited, "PCMieru.exe did not refuse the invalid handles within 60 s (a hang guard: the start of a window program on a busy machine takes seconds).");
            Assert.Equal(VerifyExit.PipeInvalid, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                BoundedProcess.Kill(process);
            }
        }
    }

    [Fact]
    public void The_product_window_draws_answers_pings_and_exits_with_the_inherited_gate()
    {
        var (verdict, why) = VerifyCopyOfBuild(damage: null);
        Assert.True(verdict == LaunchVerdict.Ok, $"Product verify window did not complete the draw/ping/done exchange ({verdict}: {why}).");
    }

    // The negative control of the test above, which is the check CI runs on the published folder (PCM_VERIFY_FOLDER): a copy that lacks one of its files must NOT pass, so a folder that cannot start is what
    // makes the check fail and the check is known to look at the folder it is given (0.8.3 was rolled back on a person's PC after its three launch attempts; no test had launched the shipped folder).
    [Fact]
    public void A_copy_that_lacks_a_file_of_the_program_does_not_pass_the_check_and_says_how_it_ended()
    {
        var (verdict, why) = VerifyCopyOfBuild(damage: install => File.Delete(Path.Combine(install, "PcMieru.Core.dll")));
        Assert.Equal(LaunchVerdict.Failed, verdict);
        Assert.Contains("it ended (code ", why, StringComparison.Ordinal);
    }


    private static (LaunchVerdict Verdict, string? Why) VerifyCopyOfBuild(Action<string>? damage)
    {
        using var folder = new UpdateTestFolder();
        var paths = folder.Paths;

        // The whole folder, subfolders included (the satellite assemblies such as ja\ and the runtime's own folders): a copy that drops them is not the folder that was shipped.
        foreach (var file in Directory.EnumerateFiles(BuildFolder, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(paths.Install, Path.GetRelativePath(BuildFolder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        damage?.Invoke(paths.Install);
        var exe = Path.Combine(paths.Install, "PCMieru.exe");
        File.WriteAllBytes(paths.Gate, GateFile.Bytes());
        using var gate = InstallGate.EnterExclusive(exe);
        Assert.True(gate.IsOpen, gate.Outcome.ToString());
        var files = new[] { new InstalledFile(GateFile.FileName, GateFile.Bytes().Length, GateFile.Sha256Hex) };
        var before = new InstalledRecord("1.2.3", UpdateResultNoteTests.Before, files);
        var after = new InstalledRecord("1.2.4", UpdateResultNoteTests.After, files);
        var journal = new TxJournal(Tx, before, before.Sha256, after, after.Sha256, []) { Phase = TxPhase.VerifyPending, LaunchAttempts = 1 };
        var bytes = journal.ToUtf8Bytes();
        Assert.True(TxJournal.TryParse(bytes, out _, out var error), error);
        File.WriteAllBytes(paths.Journal, bytes);

        // A shipped folder that was just unzipped is started for the first time on this PC (the first-start scan of the antivirus is the very thing under test), so it gets the product's own budgets.
        // The build output, and a copy that must fail (it ends at once, so no budget is reached), keep short ones.
        var shipped = damage is null && Environment.GetEnvironmentVariable("PCM_VERIFY_FOLDER") is { Length: > 0 };
        var verifier = new ProductionLaunchVerifier(gate, shipped ? new VerifyTimings() : new VerifyTimings { DrawnBudget = TimeSpan.FromSeconds(12) });
        var verdict = verifier.LaunchAndVerify(new LaunchRequest(paths.Install, Tx, 1, 3, after.Version, after.BuildId,
            TimeSpan.FromSeconds(1), shipped ? TxLimits.LaunchTotal : TimeSpan.FromSeconds(20)));
        Assert.Equal(bytes, File.ReadAllBytes(paths.Journal));
        return (verdict, verifier.LastFailure);
    }
}
