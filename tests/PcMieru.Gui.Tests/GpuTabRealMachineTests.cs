using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using PcMieru.Checks;
using PcMieru.Core;
using Xunit.Abstractions;

namespace PcMieru.Gui.Tests;

/// <summary>
/// DESIGN-D 7-7 through the window, on this machine's card: the GPU kind is picked in the real <see cref="ChecksPage"/>, the card is the live one
/// (<see cref="GpuPickerSources.Live"/>), a 30 second load runs on it for real, and the history reads it back. The shipped exe has no data-folder
/// switch, so it would write under <c>%LOCALAPPDATA%\PCMieru</c>; this test builds the product's own composition (<see cref="CheckComposition.Create"/>
/// with <c>fake: false</c>, the product gate and the live picker both left as they are) over a temporary data root. The runner is the real
/// <c>CheckRunner</c> with the GPU procedure; only the folder it saves under is the test's. The page's own sensor view is the fakes' (it is not under test).
/// It loads the card: run on purpose (<c>--filter FullyQualifiedName~GpuTabRealMachineTests</c>), never in the normal run (<c>Category!=RealMachine</c>).
/// Whether a game is running is NOT checked here: the host checks <c>game-running.sh</c> before it runs this, and takes the lease.
/// With <c>PCMIERU_GPU_GUI_SHOTS</c> set to a folder it also saves four pictures per case (picker, running, after the end, history); unset, it takes none.
/// What it prints is masked: the card's name, counts, verdicts and times, never an adapter id.
/// </summary>
[Trait("Category", "RealMachine")]
public sealed class GpuTabRealMachineTests(ITestOutputHelper output)
{
    // A test switch, named in this project only. The product has none.
    private const string ShotsFolderVariable = "PCMIERU_GPU_GUI_SHOTS";

    private static readonly Regex GpuFile = new(@"^gpu-[0-9]{8}T[0-9]{9}Z-[0-9a-f]{32}\.json$", RegexOptions.CultureInvariant);

    [Fact]
    public void English_stop_case_picks_the_card_loads_for_three_seconds_stops_and_reads_the_stopped_run_back()
        => Case(Language.En, "en-stop", stop: true);

    [Fact]
    public void Japanese_full_case_loads_thirty_seconds_to_the_end_and_reads_the_completed_run_back()
        => Case(Language.Ja, "ja-full", stop: false);

    private static string OwnerChecksFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCMieru", "checks");

    private static Folder Look(string path) => Directory.Exists(path)
        ? new Folder(true, [.. Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(path, f) + (File.Exists(f) ? " " + new FileInfo(f).Length.ToString(CultureInfo.InvariantCulture) : "/"))
            .Order(StringComparer.Ordinal)])
        : new Folder(false, []);

    /// <summary>What a user's stop of a GPU load leaves in the result (GpuJudge): stopped, the safety line unavailable and partial with no evidence code, no wrong value found.</summary>
    private static bool IsUserStop(CheckResult result)
    {
        var safety = result.Items.FirstOrDefault(static i => i.Id == "gpu.safety");
        var errors = result.Items.FirstOrDefault(static i => i.Id == "gpu.compute_errors");
        return result.Outcome == CheckOutcome.Stopped
            && safety is { Verdict: ItemVerdict.Unavailable, Reason: CheckReason.Partial, Evidence: null or { Code: null } }
            && errors?.Verdict != ItemVerdict.Check;
    }

    private void Step(string tag, string text) =>
        output.WriteLine(DateTimeOffset.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " [" + tag + "] " + text);

    private void Shot(QueueContext ui, Rig rig, string? folder, string tag, int number, string what)
    {
        if (folder is null)
        {
            return;
        }

        var path = Path.Combine(folder, "gpu-gui-" + tag + "-" + number.ToString(CultureInfo.InvariantCulture) + "-" + what + ".png");
        GpuTabTests.Shoot(ui, rig.Host, rig.Page, path);
        Step(tag, "picture " + Path.GetFileName(path));
    }

    private void Case(Language language, string tag, bool stop)
    {
        var shots = Environment.GetEnvironmentVariable(ShotsFolderVariable) is { Length: > 0 } folder ? folder : null;
        if (shots is not null)
        {
            Directory.CreateDirectory(shots);
        }

        var owner = OwnerChecksFolder();
        var ownerBefore = Look(owner);
        Step(tag, "owner checks folder before: exists=" + ownerBefore.Exists + ", entries=" + ownerBefore.Files.Length.ToString(CultureInfo.InvariantCulture) + " [" + string.Join("; ", ownerBefore.Files) + "]");

        using var temp = new Ui.TempRoot();
        Step(tag, "temporary data root made (not under the owner's folders)");
        Ui.Run(ui =>
        {
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });

            // The product's own composition: fake false (the real runner, whatever the services are), the gate and the card list left to the product.
            using var controller = CheckComposition.Create(services, dataRoot: temp.Path, fake: false);
            Assert.NotNull(controller.Gpu); // the product's gate is open since 0.7.0
            var historyBefore = Task.Run(() => controller.History.ListAsync(new CheckHistoryQuery(null, null), CancellationToken.None)).GetAwaiter().GetResult().Entries.Count;
            Step(tag, "history entries before: " + historyBefore.ToString(CultureInfo.InvariantCulture));
            using var rig = new Rig(services, controller, language);

            // 1. The GPU kind is picked and the live picker lists the machine's cards: exactly one, the RTX 5070 (a single card is shown as a line, not as buttons).
            rig.Load.PressKind(CheckKind.Gpu);
            var part = rig.Load.GpuPart ?? throw new InvalidOperationException("The GPU control is missing: the gate is not open.");
            Assert.True(Ui.PumpUntil(() => part.Listed, 30_000), "The list of cards did not come back.");
            Assert.Equal(CheckKind.Gpu, rig.Load.SelectedKind);
            var cards = string.Join(" | ", part.Cards.Select(static c => c.Text));
            Step(tag, "picker: buttons=" + part.Cards.Count.ToString(CultureInfo.InvariantCulture) + " [" + cards + "], single line=[" + part.SingleText + "], note=[" + part.NoteText + "]");
            Assert.True(
                part.Cards.Count == 0 && part.SingleText.Contains("RTX 5070", StringComparison.Ordinal),
                "Expected exactly one card, an RTX 5070. Buttons: [" + cards + "], single line: [" + part.SingleText + "].");
            Assert.NotNull(part.Chosen);

            // 2. The card is chosen (the one card is chosen for the person, choosing it again changes nothing) and 30 seconds.
            part.Choose(part.Chosen!);
            rig.Load.Duration.SelectedIndex = 0;
            Assert.Equal(30, rig.Load.Seconds);
            Step(tag, "chosen: " + part.SingleText + ", seconds=" + rig.Load.Seconds.ToString(CultureInfo.InvariantCulture));
            Shot(ui, rig, shots, tag, 1, "picker");

            // 3. Start. Wait until the load is going and three seconds of it have passed.
            rig.Load.PressStart();
            Assert.True(Ui.PumpUntil(() => rig.Checks.Active == CheckKind.Gpu, 10_000), "The start was refused: no GPU check is active.");
            Step(tag, "start pressed");
            var started = Stopwatch.StartNew();
            Assert.True(Ui.PumpUntil(() => rig.Checks.Progress is { Stage: CheckStage.Loading }, 60_000), "The load never began (no Loading stage within 60 s).");
            var loading = Stopwatch.StartNew();
            Step(tag, "loading began after " + started.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s");
            Assert.True(Ui.PumpUntil(() => loading.Elapsed.TotalSeconds >= 3, 10_000));
            Assert.True(rig.Checks.IsBusy, "The run ended before three seconds of load had passed.");
            Assert.True(rig.Load.ProgressShown);
            Step(tag, "running " + loading.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s: elapsed=[" + rig.Load.ElapsedLabel.Text + "], rate=[" + rig.Load.RateLabel.Text + "], state=[" + rig.Load.StateLabel.Text + "]");
            Shot(ui, rig, shots, tag, 2, "running");

            // 4/5. Stop (the stop case) or wait for the end (the full case).
            var ended = false;
            if (stop)
            {
                var stopWatch = Stopwatch.StartNew();
                rig.Load.PressStop();
                Step(tag, "stop pressed");
                ended = Ui.PumpUntil(() => rig.Checks.RunEnded(), 5_000);
                stopWatch.Stop();
                Step(tag, "run ended after the stop: " + ended + " in " + stopWatch.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture) + " s");
                Assert.True(ended, "The run did not end within 5 s of the stop.");
            }
            else
            {
                var wait = Stopwatch.StartNew();
                ended = Ui.PumpUntil(() => rig.Checks.RunEnded(), 150_000);
                Step(tag, "run ended on its own: " + ended + " after a further " + wait.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s (" + started.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s since the start)");
                Assert.True(ended, "The 30 s run did not end within 150 s.");
            }

            var gpu = rig.Checks.StateOf(CheckKind.Gpu);
            Assert.True(Ui.PumpUntil(() => rig.Load.StateLabel.Text == CheckFormat.StateText(gpu), 5_000), "The state line does not say what the controller says.");
            var run = gpu.Run ?? throw new InvalidOperationException("The run ended without a result.");
            var result = run.Result;
            Step(
                tag,
                "result: state=" + gpu.State + ", outcome=" + result.Outcome + ", verdict=" + result.Verdict + ", saved=" + run.IsSaved + ", failure=" + (run.FailureCode ?? "none")
                + ", items=[" + string.Join(", ", result.Items.Select(static i => i.Id + "=" + i.Verdict)) + "], line=[" + rig.Load.HintLabel.Text + "]");
            Assert.Null(run.FailureCode);
            Assert.True(run.IsSaved, "The result was not saved: " + run.Save.FailureCode);
            Assert.False(rig.Checks.IsBusy);
            Assert.True(rig.Load.StartButton.Enabled);
            if (stop)
            {
                Assert.Equal(CheckRunState.Stopped, gpu.State);
                Assert.True(IsUserStop(result), "The end is not a user's stop: outcome " + result.Outcome + ", items [" + string.Join(", ", result.Items.Select(static i => i.Id + "=" + i.Verdict + "/" + i.Reason + "/" + i.Evidence?.Code)) + "].");
            }
            else
            {
                Assert.Equal(CheckRunState.Completed, gpu.State);
                Assert.Equal(CheckOutcome.Completed, result.Outcome);
                Assert.False(CheckFormat.IsRefusedStart(result), "The start was refused (the card was too hot or could not be used), so no load ran.");
                Assert.True(Enum.IsDefined(result.Verdict));
                Assert.True((result.EndedAtUtc - result.StartedAtUtc).TotalSeconds >= 29, "The run was shorter than the 30 s asked for.");
            }

            Shot(ui, rig, shots, tag, 3, stop ? "stopped" : "completed");

            // The history tab reads the run back: one new gpu entry, the outcome the run had, and the verdict in its own column.
            rig.Page.SelectTab("history");
            var history = rig.History;
            Assert.True(Ui.PumpUntil(() => history.View is HistoryView.List or HistoryView.Empty or HistoryView.Failed, 20_000), "The history never finished loading.");
            Assert.Equal(HistoryView.List, history.View);
            Assert.Equal(historyBefore + 1, history.Entries.Count);
            var entry = Assert.Single(history.Entries, static e => e.Kind == CheckKind.Gpu);
            Assert.Equal(result.RunId, entry.RunId);
            Assert.Equal(stop ? CheckOutcome.Stopped : CheckOutcome.Completed, entry.Outcome);
            Assert.Equal(result.Verdict, entry.Verdict);
            var row = Enumerable.Range(0, 4).Select(c => history.ListText(0, c)).ToArray();
            Step(tag, "history: entries=" + history.Entries.Count.ToString(CultureInfo.InvariantCulture) + ", row 0 = [" + string.Join(" | ", row) + "]");
            Assert.All(row, static text => Assert.False(string.IsNullOrWhiteSpace(text)));

            // The row is selected for the picture; the picture does not depend on the selection taking in a window that was never shown to the user.
            history.SelectEntry(0);
            var detail = Ui.PumpUntil(() => history.SelectedRunId == entry.RunId && history.DetailTask.IsCompleted, 5_000);
            Step(tag, "history row selected, detail read: " + detail);
            Shot(ui, rig, shots, tag, 4, "history");

            // The saved file is in the temporary root, and only there.
            var checksFolder = Path.Combine(temp.Path, "checks");
            Assert.True(Directory.Exists(checksFolder), "No checks folder under the temporary root.");
            var files = Directory.GetFiles(checksFolder, "*", SearchOption.AllDirectories);
            Step(tag, "temporary root holds: [" + string.Join("; ", temp.Entries().Select(e => Path.GetRelativePath(temp.Path, e))) + "]");
            Assert.All(files, static f => Assert.Matches(GpuFile, Path.GetFileName(f)));
            var saved = Assert.Single(files);
            Assert.EndsWith(entry.RunId.ToString("N") + ".json", saved, StringComparison.Ordinal);
            Assert.Contains("pcm-check/1", File.ReadAllText(saved), StringComparison.Ordinal);
        });

        var ownerAfter = Look(owner);
        Step(tag, "owner checks folder after: exists=" + ownerAfter.Exists + ", entries=" + ownerAfter.Files.Length.ToString(CultureInfo.InvariantCulture) + " [" + string.Join("; ", ownerAfter.Files) + "]");
        Assert.Equal(ownerBefore.Exists, ownerAfter.Exists);
        Assert.Equal(ownerBefore.Files, ownerAfter.Files);
        Step(tag, "done");
    }

    private sealed record Folder(bool Exists, string[] Files);

    /// <summary>A window hosting the real checks page over the given controller (as the GPU tab tests have one), which stops a load that is still going when it is disposed.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly IDisposable _locale;
        private readonly ThemeService _theme = new(ThemeMode.Light);

        public Rig(PcMieruServices services, CheckController checks, Language language)
        {
            _locale = Harness.Locale(language);
            Pump = new SnapshotPump(services);
            Checks = checks.Watched();
            Context = new GuiContext(services, Pump, _theme, new GuiSettings(), checks: Checks);
            Page = new ChecksPage(Context);
            Host = new Form { ShowInTaskbar = false, ClientSize = new Size(1000, 700) };
            Host.Controls.Add(Page);
            _theme.Apply(Host); // what the real window does: without it the list has no palette and draws no cell but the first.
            Page.OnActivated();
            Page.SelectTab("load");
        }

        public SnapshotPump Pump { get; }

        public CheckController Checks { get; }

        public GuiContext Context { get; }

        public ChecksPage Page { get; }

        public Form Host { get; }

        public LoadCheckTab Load => (LoadCheckTab)Page.TabOf("load");

        public CheckHistoryTab History => (CheckHistoryTab)Page.TabOf("history");

        public void Dispose()
        {
            // A step that failed while the card was under load must not leave it there: stop the run and let it end before the window goes.
            if (Checks.IsBusy)
            {
                Checks.Stop();
                Ui.PumpUntil(() => Checks.RunEnded(), 30_000);
            }

            Host.Dispose();
            Checks.Dispose();
            Pump.Dispose();
            _locale.Dispose();
        }
    }
}
