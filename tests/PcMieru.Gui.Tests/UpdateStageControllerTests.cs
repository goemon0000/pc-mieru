using PcMieru.Update.Feed;

namespace PcMieru.Gui.Tests;

/// <summary>What the window does with a stage: only Automatic asks for one, a refusal is shown until a check judges something else, a hand-off reason comes and goes.</summary>
public sealed class UpdateStageControllerTests
{
    private static (UpdateController Controller, FakeUpdateService Fake, List<int> Changes) Make(string mode)
    {
        var fake = new FakeUpdateService(UpdateKit.Running);
        var settings = UpdateKit.Impatient(UpdateKit.Settings(null, mode));
        var controller = new UpdateController(fake, settings, new ManualTimers(), () => fake.Placement, UpdateKit.Running);
        var changes = new List<int>();
        controller.Changed += () => changes.Add(changes.Count);
        controller.Start();
        return (controller, fake, changes);
    }

    [Theory]
    [InlineData("notify")]
    [InlineData("off")]
    [InlineData(null)]
    public async Task Only_Automatic_asks_for_a_stage(string? mode)
    {
        var (controller, fake, _) = Make(mode!);
        fake.Answer = (_, _) => fake.Candidate();
        fake.StageAnswer = () => throw new InvalidOperationException("staged outside Automatic");

        await controller.CheckNowAsync();
        Assert.Equal(0, fake.StageCalls);
        Assert.Null(controller.StageRefusal);
    }

    [Fact]
    public async Task A_refused_stage_is_kept_until_a_check_judges_no_candidate()
    {
        var (controller, fake, changes) = Make("auto");
        fake.Answer = (_, _) => fake.Candidate();
        fake.StageAnswer = () => UpdateStageResult.Refuse(UpdateRefusal.ZipHashMismatch, "bad zip");

        await controller.CheckNowAsync();
        Assert.Equal(1, fake.StageCalls);
        Assert.Equal(UpdateRefusal.ZipHashMismatch, controller.StageRefusal);
        Assert.NotEmpty(changes);

        fake.Answer = (_, _) => UpdateCheck.NoCandidate(fetched: true);
        await controller.CheckNowAsync();
        Assert.Null(controller.StageRefusal);
        Assert.Equal(1, fake.StageCalls);
    }

    [Fact]
    public async Task A_stage_that_was_not_attempted_shows_no_refusal()
    {
        var (controller, fake, _) = Make("auto");
        fake.Answer = (_, _) => fake.Candidate();

        await controller.CheckNowAsync();
        Assert.Equal(1, fake.StageCalls);
        Assert.Null(controller.StageRefusal);
    }

    // ---- WP5 5h: which sentence the status line says while the stage reports, by the source the stage reports ----

    private const long Mb = 1048576;

    private static StageProgress Report(StagePhase phase, long bytes, long total, StageSource? source = null) =>
        source is { } s ? new StageProgress(phase, bytes, total, s) : new StageProgress(phase, bytes, total);

    /// <summary>What one report did: the line the page says after it, and how often the section was laid out again (Changed) and only the bar and line redrawn (ProgressChanged).</summary>
    private readonly record struct Step(string Line, int Layouts, int Redraws);

    /// <summary>
    /// Runs one stage per entry of <paramref name="runs"/> in Automatic mode on a service that holds the stage while the test reports into it, one report at a time: each is delivered to the UI queue and
    /// pumped before the next (the reporter keeps only the latest, so the test, not the clock, decides what the page saw). Returns the step of every report, and the version the stage was for.
    /// </summary>
    private static (List<Step>[] Runs, string Version) Walk(params StageProgress[][] runs)
    {
        var result = runs.Select(_ => new List<Step>()).ToArray();
        var version = string.Empty;
        Ui.Run(ui =>
        {
            var (controller, fake, changes) = Make("auto");
            var redraws = 0;
            controller.ProgressChanged += () => redraws++;
            fake.Answer = (_, _) => fake.Candidate();
            IProgress<StageProgress>? sink = null;
            TaskCompletionSource<UpdateStageResult>? gate = null;
            fake.StageRun = (progress, _, _) =>
            {
                gate = new TaskCompletionSource<UpdateStageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref sink, progress);
                return gate.Task;
            };

            for (var run = 0; run < runs.Length; run++)
            {
                Volatile.Write(ref sink, null);
                var check = controller.CheckNowAsync();
                Assert.True(ui.Until(() => Volatile.Read(ref sink) is not null));
                version = controller.Progress.Version!.Value.ToString();
                foreach (var report in runs[run])
                {
                    var (layoutsBefore, redrawsBefore) = (changes.Count, redraws);
                    Volatile.Read(ref sink)!.Report(report);
                    ui.Pump();
                    var line = UpdateText.Describe(UpdateMode.Automatic, true, true, null, UpdateStatus.Empty, UpdateKit.Running, DateTimeOffset.UtcNow, controller.ProgressView()).Text;
                    result[run].Add(new Step(line, changes.Count - layoutsBefore, redraws - redrawsBefore));
                }

                gate!.SetResult(UpdateStageResult.NotAttempted("the test ends the stage"));
                Assert.True(ui.Until(() => check.IsCompleted));
            }
        });
        return (result, version);
    }

    private static string Say(string key, params (string Name, string Value)[] with) =>
        Strings.Format(key, with.ToDictionary(p => p.Name, p => p.Value));

    private static string Words(Language language, string ja, string en) => language == Language.Ja ? ja : en;

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void A_delta_download_says_it_is_only_the_changed_files_with_the_size_of_the_delta_and_the_bar_goes_on_moving(Language language)
    {
        using var locale = Harness.Locale(language);
        var (runs, _) = Walk(
            [Report(StagePhase.Downloading, 0, 4 * Mb, StageSource.Delta), Report(StagePhase.Downloading, 2 * Mb, 4 * Mb, StageSource.Delta)]);

        var said = Words(language, "更新で変わったファイルだけ（約 4.0 MB）をダウンロードしています…", "Downloading only the files this update changes (about 4.0 MB)…");
        Assert.Equal(said, runs[0][0].Line);
        Assert.Equal(said, runs[0][1].Line); // no done/percent in the sentence: the bar shows how far
        Assert.Equal((1, 0), (runs[0][0].Layouts, runs[0][0].Redraws)); // the sentence changed: the section is laid out again
        Assert.Equal((0, 1), (runs[0][1].Layouts, runs[0][1].Redraws)); // only the bar moved
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void The_delta_copy_and_check_is_said_for_the_whole_verifying_of_the_delta_and_names_no_version_or_size(Language language)
    {
        using var locale = Harness.Locale(language);
        var (runs, _) = Walk(
            [
                Report(StagePhase.Downloading, 4 * Mb, 4 * Mb, StageSource.Delta),
                Report(StagePhase.Verifying, 4 * Mb, 4 * Mb, StageSource.Delta),
                Report(StagePhase.Verifying, 0, 20 * Mb, StageSource.Delta),
                Report(StagePhase.Verifying, 20 * Mb, 20 * Mb, StageSource.Delta),
            ]);

        var copying = Words(language, "差分を確かめ、変わっていないファイルを今の版から写しています…", "Checking the changes-only download and copying the unchanged files from the installed version…");
        Assert.All(runs[0].Skip(1), s => Assert.Equal(copying, s.Line));
        Assert.Equal(1, runs[0][1].Layouts); // a change of phase is a layout
        Assert.All(runs[0].Skip(2), s => Assert.Equal((0, 1), (s.Layouts, s.Redraws)));
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void A_fallback_says_the_whole_package_with_its_size_until_the_run_ends_and_then_checks_in_the_usual_words(Language language)
    {
        using var locale = Harness.Locale(language);
        var (runs, version) = Walk(
            [
                Report(StagePhase.Downloading, 0, 4 * Mb, StageSource.Delta),
                Report(StagePhase.Verifying, 0, 20 * Mb, StageSource.Delta),
                Report(StagePhase.Downloading, 0, 30 * Mb, StageSource.Full), // the stage starts over from the full zip
                Report(StagePhase.Downloading, 10 * Mb, 30 * Mb, StageSource.Full),
                Report(StagePhase.Verifying, 30 * Mb, 30 * Mb, StageSource.Full),
            ]);

        var fallback = Words(language, "差分の更新が使えなかったため、全体（約 30.0 MB）をダウンロードしています。", "The changes-only update could not be used, so the full package (about 30.0 MB) is being downloaded.");
        Assert.Equal(fallback, runs[0][2].Line);
        Assert.Equal(fallback, runs[0][3].Line);
        Assert.Equal(1, runs[0][2].Layouts); // delta to full is a change of sentence even though the phase is the same as two reports ago
        Assert.Equal((0, 1), (runs[0][3].Layouts, runs[0][3].Redraws));
        Assert.Equal(Say("gui.update.state.verifying", ("version", version)), runs[0][4].Line); // the full zip's own check: no more "copying"
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void With_the_delta_off_every_report_is_the_full_zip_and_the_sentences_are_the_ones_there_always_were(Language language)
    {
        using var locale = Harness.Locale(language);
        var (runs, version) = Walk(
            [
                Report(StagePhase.Downloading, 1 * Mb, 4 * Mb),
                Report(StagePhase.Downloading, 2 * Mb, 4 * Mb, StageSource.Full),
                Report(StagePhase.Verifying, 4 * Mb, 4 * Mb),
            ]);

        Assert.Equal(Say("gui.update.state.downloading", ("version", version), ("done", "1.0"), ("total", "4.0"), ("percent", "25")), runs[0][0].Line);
        Assert.Equal(Say("gui.update.state.downloading", ("version", version), ("done", "2.0"), ("total", "4.0"), ("percent", "50")), runs[0][1].Line);
        Assert.Equal(Say("gui.update.state.verifying", ("version", version)), runs[0][2].Line);

        // the same counts of layouts and redraws as before 5h: nothing but a change of phase lays the section out again
        Assert.Equal([(0, 1), (0, 1), (1, 0)], runs[0].Select(s => (s.Layouts, s.Redraws)).ToArray());
        Assert.DoesNotContain(runs[0], s => s.Line.Contains("(about", StringComparison.Ordinal) || s.Line.Contains("（約", StringComparison.Ordinal));
    }

    [Fact]
    public void A_fallback_is_forgotten_when_the_next_run_starts()
    {
        using var locale = Harness.Locale(Language.En);
        var (runs, version) = Walk(
            [Report(StagePhase.Downloading, 0, 4 * Mb, StageSource.Delta), Report(StagePhase.Downloading, 0, 30 * Mb, StageSource.Full)],
            [Report(StagePhase.Downloading, 5 * Mb, 10 * Mb)]);

        Assert.StartsWith("The changes-only update could not be used", runs[0][1].Line, StringComparison.Ordinal);
        Assert.Equal(Say("gui.update.state.downloading", ("version", version), ("done", "5.0"), ("total", "10.0"), ("percent", "50")), runs[1][0].Line);
    }

    [Fact]
    public void A_fallback_straight_after_the_delta_is_said_even_when_the_delta_report_was_replaced_before_the_page_saw_it()
    {
        using var locale = Harness.Locale(Language.En);
        string line = string.Empty;
        var layouts = 0;
        Ui.Run(ui =>
        {
            var (controller, fake, changes) = Make("auto");
            fake.Answer = (_, _) => fake.Candidate();
            IProgress<StageProgress>? sink = null;
            TaskCompletionSource<UpdateStageResult>? gate = null;
            fake.StageRun = (progress, _, _) =>
            {
                gate = new TaskCompletionSource<UpdateStageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref sink, progress);
                return gate.Task;
            };
            var check = controller.CheckNowAsync();
            Assert.True(ui.Until(() => Volatile.Read(ref sink) is not null));
            var before = changes.Count;

            // both reports come before the UI thread is free: it is handed the latest, the Full one
            Volatile.Read(ref sink)!.Report(Report(StagePhase.Downloading, 0, 4 * Mb, StageSource.Delta));
            Volatile.Read(ref sink)!.Report(Report(StagePhase.Downloading, 0, 30 * Mb, StageSource.Full));
            ui.Pump();

            line = UpdateText.Describe(UpdateMode.Automatic, true, true, null, UpdateStatus.Empty, UpdateKit.Running, DateTimeOffset.UtcNow, controller.ProgressView()).Text;
            layouts = changes.Count - before;
            gate!.SetResult(UpdateStageResult.NotAttempted("the test ends the stage"));
            Assert.True(ui.Until(() => check.IsCompleted));
        });

        Assert.Equal("The changes-only update could not be used, so the full package (about 30.0 MB) is being downloaded.", line);
        Assert.Equal(1, layouts);
    }

    [Fact]
    public void A_change_of_the_source_alone_lays_the_section_out_again()
    {
        using var locale = Harness.Locale(Language.En);

        // Delta to Full in the same phase (the fallback), and Full to Delta in the same phase: the sentence changed each time, the phase did not.
        var (runs, _) = Walk(
            [
                Report(StagePhase.Downloading, 1 * Mb, 4 * Mb, StageSource.Delta),
                Report(StagePhase.Downloading, 0, 30 * Mb, StageSource.Full),
            ],
            [
                Report(StagePhase.Downloading, 1 * Mb, 4 * Mb, StageSource.Full),
                Report(StagePhase.Downloading, 1 * Mb, 4 * Mb, StageSource.Delta),
            ]);

        Assert.Equal(1, runs[0][1].Layouts);
        Assert.Equal(1, runs[1][1].Layouts);
    }

    [Theory]
    [InlineData(1L, "Downloading only the files this update changes (about <0.1 MB)…")]
    [InlineData(104857L, "Downloading only the files this update changes (about <0.1 MB)…")]
    [InlineData(104858L, "Downloading only the files this update changes (about 0.1 MB)…")]
    public void A_delta_too_small_to_show_in_tenths_of_a_megabyte_says_so_instead_of_zero(long total, string expected)
    {
        using var _ = Harness.Locale(Language.En);
        var view = new UpdateView(UpdatePhase.Downloading, 0, total, UpdateKit.Running, Source: StageSource.Delta);

        Assert.Equal(expected, UpdateText.Downloading(view));
    }

    [Fact]
    public void Before_the_first_report_names_a_size_a_delta_run_says_the_plain_downloading_line()
    {
        using var _ = Harness.Locale(Language.En);
        var view = new UpdateView(UpdatePhase.Downloading, 0, 0, UpdateKit.Running, Source: StageSource.Delta);

        Assert.Equal(Say("gui.update.state.downloadingnosize", ("version", UpdateKit.Running.ToString())), UpdateText.Downloading(view));
    }

    [Fact]
    public void A_deferral_is_announced_once_and_goes_when_the_mode_is_no_longer_Automatic()
    {
        var (controller, _, changes) = Make("auto");
        var before = changes.Count;

        controller.SetDeferral(new UpdateDeferral(GateHolders.Pcmi));
        controller.SetDeferral(new UpdateDeferral(GateHolders.Pcmi));
        Assert.Equal(before + 1, changes.Count);
        Assert.Equal(GateHolders.Pcmi, controller.Deferral?.Holders);

        Assert.True(controller.ChooseMode(UpdateMode.Notify));
        Assert.Null(controller.Deferral);
    }
}
