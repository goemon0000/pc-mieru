using PcMieru.Checks;
using PcMieru.Core;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The GPU part of the load tab (DESIGN-D 4.1, 5a). The product's gate is open (0.7.0): <see cref="CheckController.Gpu"/> is a <see cref="GpuOffer"/>
/// there. The closed tab, which has no GPU control, is reached only through <c>gpuOffered: false</c> of <see cref="CheckComposition.Create"/> (an internal
/// parameter of this assembly's reach); there is no switch in the product. The runs here are the fake runner's: nothing here opens a device or starts a
/// real GPU load.
/// </summary>
public sealed class GpuTabTests
{
    private const string ShotsFolderVariable = "PCMIERU_C48_SHOTS";

    // A second switch for the same pictures, named in this project only: a re-shoot after a change of the texts goes to a folder of its own and the first set stays.
    private const string ShotsFolderVariableSecond = "PCMIERU_C51_SHOTS";

    private sealed class Rig : IDisposable
    {
        private readonly IDisposable _locale;
        private readonly ThemeService _theme = new(ThemeMode.Light);

        public Rig(CheckController checks, Language language = Language.En)
        {
            _locale = Harness.Locale(language);
            Services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            Pump = new SnapshotPump(Services);
            Checks = checks.Watched();
            Context = new GuiContext(Services, Pump, _theme, new GuiSettings(), checks: Checks);
            Page = new ChecksPage(Context);
            Host = new Form { ShowInTaskbar = false, ClientSize = new Size(1000, 700) };
            Host.Controls.Add(Page);
            _theme.Apply(Host); // what the real window does: without it the list has no palette and draws no cell but the first.
            Page.OnActivated();
            Page.SelectTab("load");
        }

        public PcMieruServices Services { get; }

        public SnapshotPump Pump { get; }

        public CheckController Checks { get; }

        public GuiContext Context { get; }

        public ChecksPage Page { get; }

        public Form Host { get; }

        public LoadCheckTab Load => (LoadCheckTab)Page.TabOf("load");

        public CheckHistoryTab History => (CheckHistoryTab)Page.TabOf("history");

        public void Dispose()
        {
            Host.Dispose();
            Checks.Dispose();
            Pump.Dispose();
            Services.Dispose();
            _locale.Dispose();
        }
    }

    private static CheckController Open(Func<ICheckRunner> runner, IReadOnlyCheckHistory history, IGpuPickerSource devices) =>
        new(runner, history) { Gpu = new GpuOffer(() => devices) };

    /// <summary>A listing of cards whose first call does not return until the test lets it (NVML or DXGI stuck inside the picker's list).</summary>
    private sealed class HungGpuPicker(ManualResetEventSlim gate) : IGpuPickerSource
    {
        private int _lists;
        private int _returned;

        public int Lists => Volatile.Read(ref _lists);

        public bool Returned => Volatile.Read(ref _returned) != 0;

        public GpuDeviceListing List()
        {
            if (Interlocked.Increment(ref _lists) == 1)
            {
                gate.Wait();
                Volatile.Write(ref _returned, 1);
            }

            return new GpuDeviceListing([new GpuDeviceChoice(FakeGpuDevices.CardA, FakeGpuDevices.NameA)], null);
        }
    }

    private static IEnumerable<Control> All(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var inner in All(child))
            {
                yield return inner;
            }
        }
    }

    private static void PickGpu(QueueContext ui, Rig rig)
    {
        rig.Load.PressKind(CheckKind.Gpu);
        Assert.True(ui.Until(() => rig.Load.GpuPart!.Listed));
        ui.Pump();
    }

    [Fact]
    public void The_closed_tab_has_no_gpu_control_and_never_asks_for_a_device()
    {
        var asked = 0;
        var root = Path.Combine(Path.GetTempPath(), "pcmi-gpu-closed-" + Guid.NewGuid().ToString("N"));
        Ui.Run(ui =>
        {
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            // The closed gate (the product's is open since 0.7.0, so it is given), the real runner (fake: false) and a counting factory for the machine's cards.
            using var controller = CheckComposition.Create(services, dataRoot: root, fake: false, gpuOffered: false, realDevices: () =>
            {
                asked++;
                return new FakeGpuDeviceSource();
            });
            Assert.Null(controller.Gpu);
            using var rig = new Rig(controller);
            ui.Pump();
            Assert.Null(rig.Load.GpuPart);
            Assert.DoesNotContain(All(rig.Load), static c => c.Name.StartsWith("checksLoadGpu", StringComparison.Ordinal));
            Assert.DoesNotContain(All(rig.Load), static c => c is ButtonBase or Label && c.Text.Contains("GPU", StringComparison.Ordinal));
            rig.Load.PressKind(CheckKind.Gpu);
            Assert.Equal(CheckKind.Cpu, rig.Load.SelectedKind);
            Assert.Equal(0, asked);
        });
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void Two_cards_show_a_picker_and_the_start_waits_for_a_choice_then_names_the_card()
    {
        Ui.Run(ui =>
        {
            var runner = new ScriptedRunner { Hold = false };
            using var rig = new Rig(Open(() => runner, new InMemoryCheckHistory([]), new FakeGpuDeviceSource(2)));
            var part = rig.Load.GpuPart!;
            Assert.True(part.Button.Enabled);
            PickGpu(ui, rig);

            Assert.Equal(2, part.Cards.Count);
            Assert.Contains(FakeGpuDevices.NameA, part.Cards[0].Text, StringComparison.Ordinal);
            Assert.Contains("PCI", part.Cards[1].Text, StringComparison.Ordinal);
            Assert.Null(part.Chosen);
            Assert.False(rig.Load.StartButton.Enabled);
            Assert.Equal("Choose a GPU to enable Start load.", part.NoteText);
            Assert.Equal(CellTone.Accent, part.NoteTone);
            Assert.All(part.Cards, static card => Assert.False(card.Checked));
            rig.Load.PressStart(); // Nothing is chosen: no card is picked for the person, so nothing starts.
            Assert.Empty(runner.Requests);

            part.Choose(FakeGpuDevices.CardB);
            ui.Pump();
            Assert.True(part.Cards[1].Checked);
            Assert.False(part.Cards[0].Checked);
            Assert.Equal(string.Empty, part.NoteText);
            Assert.True(rig.Load.StartButton.Enabled);

            // The cards are made after the window took its theme, so they take it themselves: the chosen card looks like the chosen kind (selection colours),
            // the other like an unchosen one.
            var palette = rig.Context.Theme.Palette;
            Assert.NotEqual(palette.Selection, palette.Surface);
            Assert.Equal(palette.Selection, part.Cards[1].BackColor);
            Assert.Equal(palette.Surface, part.Cards[0].BackColor);
            Assert.Equal(palette.Selection, part.Button.BackColor);
            Assert.Equal(palette.Surface, rig.Load.CpuButton.BackColor);

            rig.Load.PressStart();
            Assert.True(ui.Until(() => runner.Started.IsCompleted && rig.Checks.RunEnded()));
            var request = Assert.Single(runner.Requests);
            Assert.Equal(CheckKind.Gpu, request.Kind);
            Assert.Equal(FakeGpuDevices.CardB, request.GpuAdapter);
            Assert.Equal(TimeSpan.FromSeconds(30), request.Duration);
            Assert.Equal(new[] { 30, 120, 300 }, LoadCheckTab.DurationSeconds);
        });
    }

    [Fact]
    public void One_card_is_chosen_and_shown_as_a_label()
    {
        Ui.Run(ui =>
        {
            var runner = new ScriptedRunner { Hold = false };
            using var rig = new Rig(Open(() => runner, new InMemoryCheckHistory([]), new FakeGpuDeviceSource(1)));
            PickGpu(ui, rig);
            var part = rig.Load.GpuPart!;
            Assert.Empty(part.Cards);
            Assert.Equal(FakeGpuDevices.NameA, part.SingleText);
            Assert.Equal(FakeGpuDevices.CardA, part.Chosen);
            Assert.True(rig.Load.StartButton.Enabled);
            rig.Load.PressStart();
            Assert.True(ui.Until(() => rig.Checks.RunEnded()));
            Assert.Equal(FakeGpuDevices.CardA, Assert.Single(runner.Requests).GpuAdapter);
        });
    }

    [Theory]
    [InlineData(0, null, "No suitable GPU was found, so no load was applied. Make sure the GPU and its driver are enabled, then try again.")]
    [InlineData(2, CheckEvidenceCode.GpuTargetMismatch, "The GPU could not be identified with certainty, so no load was applied. Choose the GPU again and try once more.")]
    public void No_card_or_a_refusal_leaves_the_button_and_refuses_the_start_with_the_reason(int cards, CheckEvidenceCode? refusal, string reason)
    {
        Ui.Run(ui =>
        {
            var queue = new RunnerQueue();
            using var rig = new Rig(Open(queue.Make, new InMemoryCheckHistory([]), new FakeGpuDeviceSource(cards, refusal)));
            PickGpu(ui, rig);
            var part = rig.Load.GpuPart!;
            Assert.True(part.Button.Enabled);
            Assert.True(rig.Load.StartButton.Enabled);
            Assert.Equal(reason, part.NoteText);
            Assert.Equal(CellTone.Dim, part.NoteTone);

            rig.Load.PressStart();
            ui.Pump();
            Assert.Equal(reason, part.NoteText);
            Assert.Equal(CellTone.Accent, part.NoteTone);
            Assert.False(rig.Checks.IsBusy);
            Assert.Equal(0, queue.Made);
        });
    }

    [Fact]
    public void Progress_reads_then_shows_the_rate_and_a_stop_says_stopping_while_everything_is_locked()
    {
        Ui.Run(ui =>
        {
            var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runner = new ScriptedRunner { SaveGate = saving };
            using var rig = new Rig(Open(() => runner, new InMemoryCheckHistory([]), new FakeGpuDeviceSource(2)));
            var part = rig.Load.GpuPart!;
            PickGpu(ui, rig);
            part.Choose(FakeGpuDevices.CardA);
            rig.Load.Duration.SelectedIndex = 1;
            rig.Load.PressStart();
            Assert.True(ui.Until(() => runner.Started.IsCompleted));
            ui.Pump();
            Assert.True(rig.Load.ProgressShown);
            Assert.Equal("Reading", rig.Load.ElapsedLabel.Text);
            Assert.Equal(string.Empty, rig.Load.RateLabel.Text);

            runner.Reporter!.Report(new CheckProgress(runner.RunId, CheckStage.Collecting, 0, 120));
            ui.Pump();
            Assert.Equal("Reading", rig.Load.ElapsedLabel.Text);

            // The calibration: loading, but no rate yet. The rate is left blank, not zero.
            runner.Reporter!.Report(new CheckProgress(runner.RunId, CheckStage.Loading, 3, 120));
            ui.Pump();
            Assert.Equal("0:03 / 2:00", rig.Load.ElapsedLabel.Text);
            Assert.Equal(string.Empty, rig.Load.RateLabel.Text);

            runner.Reporter!.Report(new CheckProgress(runner.RunId, CheckStage.Loading, 12, 120, 1.84, "Giter/s"));
            ui.Pump();
            Assert.Equal("Rate 1.8 Giter/s (1 Giter/s = one billion iterations per second)", rig.Load.RateLabel.Text);

            // Kind, card and length are locked while it runs.
            Assert.False(rig.Load.CpuButton.Enabled);
            Assert.False(rig.Load.MemoryButton.Enabled);
            Assert.False(part.Button.Enabled);
            Assert.All(part.Cards, static c => Assert.False(c.Enabled));
            Assert.False(rig.Load.Duration.Enabled);
            rig.Load.PressKind(CheckKind.Cpu);
            Assert.Equal(CheckKind.Gpu, rig.Load.SelectedKind);

            rig.Load.PressStop();
            ui.Pump();
            Assert.Equal("Stopping", rig.Load.ElapsedLabel.Text);
            Assert.Equal(string.Empty, rig.Load.RateLabel.Text);
            saving.SetResult();
            Assert.True(ui.UntilRunEnded(rig.Checks));
            ui.Pump();
            Assert.Equal("Stopped", rig.Load.StateLabel.Text);
            Assert.True(runner.WasStopped);
            Assert.True(part.Button.Enabled);
            Assert.True(rig.Load.Duration.Enabled);
            Assert.Equal(CheckOutcome.Stopped, rig.Checks.StateOf(CheckKind.Gpu).Run!.Result.Outcome);
        });
    }

    [Fact]
    public void Closing_the_window_during_a_gpu_run_stops_it_and_the_stopped_result_is_kept()
    {
        Ui.Run(ui =>
        {
            var history = new InMemoryCheckHistory([]);
            var kept = new List<CheckResult>();
            using var rig = new Rig(Open(() => new FakeCheckRunner(TimeSpan.FromMilliseconds(40), r =>
            {
                history.Add(r);
                lock (kept)
                {
                    kept.Add(r);
                }
            }), history, new FakeGpuDeviceSource(1)));
            PickGpu(ui, rig);
            rig.Load.PressStart();
            Assert.True(ui.Until(() => rig.Checks.Active == CheckKind.Gpu));
            // The runner has begun (its first report): a stop before that ends with no run at all, by design (CheckController.ExecuteAsync).
            Assert.True(ui.Until(() => rig.Checks.Progress is not null));

            // What the window's close does: stop, and wait for the stop and the save (the close itself waits for at most CheckCloseGuard.StopWait).
            var closing = rig.Checks.StopAndWaitAsync();
            Assert.True(ui.Until(() => closing.IsCompleted));
            Assert.True(ui.UntilRunEnded(rig.Checks));
            Assert.Equal(TimeSpan.FromSeconds(15), CheckCloseGuard.StopWait);
            var run = rig.Checks.StateOf(CheckKind.Gpu).Run;
            Assert.NotNull(run);
            Assert.Equal(CheckOutcome.Stopped, run.Result.Outcome);
            Assert.Equal(CheckSaveStatus.Saved, run.Save.Status);
            lock (kept)
            {
                Assert.Contains(kept, static e => e.Kind == CheckKind.Gpu && e.Outcome == CheckOutcome.Stopped);
            }
        });
    }

    [Fact]
    public void A_gpu_result_that_could_not_be_saved_is_shown_like_the_cpu_one_and_a_saved_run_makes_a_history_row()
    {
        Ui.Run(ui =>
        {
            var cpu = new ScriptedRunner { Hold = false, Save = CheckSaveState.Failed(CheckSaveFailureCodes.DiskFull) };
            var gpu = new ScriptedRunner { Hold = false, Save = CheckSaveState.Failed(CheckSaveFailureCodes.DiskFull) };
            using var rig = new Rig(Open(new RunnerQueue(cpu, gpu).Make, new InMemoryCheckHistory([]), new FakeGpuDeviceSource(1)));
            rig.Load.PressStart();
            Assert.True(ui.Until(() => rig.Checks.RunEnded()));
            ui.Pump();
            var cpuText = rig.Load.StateLabel.Text;
            Assert.NotEqual("Completed", cpuText);

            PickGpu(ui, rig);
            rig.Load.PressStart();
            Assert.True(ui.Until(() => rig.Checks.RunEnded(2)));
            ui.Pump();
            Assert.True(rig.Checks.StateOf(CheckKind.Gpu).SaveFailed);
            Assert.Equal(cpuText, rig.Load.StateLabel.Text);
        });

        Ui.Run(ui =>
        {
            var history = new InMemoryCheckHistory([]);
            using var rig = new Rig(Open(() => new FakeCheckRunner(TimeSpan.Zero, history.Add, gpu: FakeGpuScenario.ThermalStop), history, new FakeGpuDeviceSource(1)));
            PickGpu(ui, rig);
            rig.Load.PressStart();
            Assert.True(ui.UntilRunEnded(rig.Checks));
            ui.Pump();
            rig.Page.SelectTab("history");
            Assert.True(ui.Until(() => rig.History.Entries.Any(static e => e.Kind == CheckKind.Gpu)));
            ui.Pump();
            Assert.Contains(CheckFormat.KindName(CheckKind.Gpu), Enumerable.Range(0, 4).Select(c => rig.History.ListText(0, c)));
        });
    }

    [Fact]
    public void The_open_product_tab_has_the_gpu_control_and_asks_for_the_cards_only_when_gpu_is_picked()
    {
        // The normal path: no gate argument, the real runner (fake: false) and a counting factory for the machine's cards. Nothing is started: a start
        // here would be a real GPU load, so this test only looks, picks the kind and reads the list of cards its factory gave.
        var asked = 0;
        var root = Path.Combine(Path.GetTempPath(), "pcmi-gpu-open-" + Guid.NewGuid().ToString("N"));
        Ui.Run(ui =>
        {
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var controller = CheckComposition.Create(services, dataRoot: root, fake: false, realDevices: () =>
            {
                asked++;
                return new FakeGpuDeviceSource();
            });
            Assert.NotNull(controller.Gpu);
            using var rig = new Rig(controller);
            ui.Pump();
            Assert.Equal(0, asked);
            PickGpu(ui, rig);
            Assert.Equal(CheckKind.Gpu, rig.Load.SelectedKind);
            Assert.Equal(2, rig.Load.GpuPart!.Cards.Count);
            Assert.True(asked > 0);
            Assert.False(rig.Checks.IsBusy);
        });
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void The_fake_smoke_composition_offers_fake_cards_and_never_calls_the_real_device_factory()
    {
        var real = 0;
        Ui.Run(ui =>
        {
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            var controller = CheckComposition.Create(services, fake: true, gpuOffered: true, realDevices: () =>
            {
                real++;
                throw new InvalidOperationException("the real GPU must not be asked");
            });
            using var rig = new Rig(controller);
            PickGpu(ui, rig);
            Assert.Equal(2, rig.Load.GpuPart!.Cards.Count);
            rig.Load.GpuPart.Choose(FakeGpuDevices.CardA);
            rig.Load.PressStart();
            Assert.True(ui.UntilRunEnded(rig.Checks));
            Assert.Equal(CheckOutcome.Completed, rig.Checks.StateOf(CheckKind.Gpu).Run!.Result.Outcome);
        });
        Assert.Equal(0, real);
    }

    [Fact]
    public void The_gpu_result_rows_show_verdict_value_and_evidence_in_the_table()
    {
        Ui.Run(ui =>
        {
            var history = new InMemoryCheckHistory([]);
            using var rig = new Rig(Open(() => new FakeCheckRunner(TimeSpan.Zero, history.Add, gpu: FakeGpuScenario.ThermalStop), history, new FakeGpuDeviceSource(1)));
            PickGpu(ui, rig);
            rig.Load.PressStart();
            Assert.True(ui.UntilRunEnded(rig.Checks));
            var grid = rig.Load.Grid;
            Assert.NotNull(grid.Result);
            var seen = 0;
            for (var row = 0; row < grid.RowCount; row++)
            {
                if (grid.ItemAt(row) is not { } item)
                {
                    continue;
                }

                seen++;
                Assert.False(string.IsNullOrEmpty(grid.TextAt(row, 0)), item.Id);
                Assert.False(string.IsNullOrEmpty(grid.TextAt(row, 1)), item.Id + " verdict");
                if (item.Id != "gpu.safety")
                {
                    Assert.False(string.IsNullOrEmpty(grid.TextAt(row, 2)), item.Id + " value");
                }
            }

            Assert.Equal(grid.Result!.Items.Count, seen);
            var peak = Enumerable.Range(0, grid.RowCount).Single(r => grid.ItemAt(r)?.Id == "gpu.peak_temperature");
            Assert.Contains("83", grid.TextAt(peak, 2), StringComparison.Ordinal);
            var safety = Enumerable.Range(0, grid.RowCount).Single(r => grid.ItemAt(r)?.Id == "gpu.safety");
            Assert.Contains(CheckFormat.EvidenceCodeText(CheckEvidenceCode.GpuThermalStop), grid.TextAt(safety, 3), StringComparison.Ordinal);
        });
    }

    private static int RowOf(CheckResultGrid grid, string id) => Enumerable.Range(0, grid.RowCount).Single(r => grid.ItemAt(r)?.Id == id);

    private static void RunGpu(QueueContext ui, Rig rig)
    {
        PickGpu(ui, rig);
        rig.Load.GpuPart!.Choose(FakeGpuDevices.CardA);
        rig.Load.PressStart();
        Assert.True(ui.UntilRunEnded(rig.Checks));
        ui.Pump();
    }

    [Fact]
    public void A_temperature_stop_reads_as_a_safety_stop_and_a_partial_count_or_score_does_not_read_as_clean()
    {
        Ui.Run(ui =>
        {
            var history = new InMemoryCheckHistory([]);
            using var rig = new Rig(Open(() => new FakeCheckRunner(TimeSpan.Zero, history.Add, gpu: FakeGpuScenario.ThermalStop), history, new FakeGpuDeviceSource(2)));
            RunGpu(ui, rig);
            var grid = rig.Load.Grid;

            // Item 1: the safety row says what the limit is and the status line says it is not a verdict on the card (the verdict word stays the shared one).
            Assert.Contains($"Stopped at the temperature limit (83{CheckStrings.Celsius})", grid.TextAt(RowOf(grid, "gpu.safety"), 3), StringComparison.Ordinal);
            Assert.StartsWith("Stopped", rig.Load.StateLabel.Text, StringComparison.Ordinal);
            Assert.Contains("This does not necessarily mean the GPU is faulty. Check its cooling and try again once it has cooled down.", rig.Load.StateLabel.Text, StringComparison.Ordinal);

            // Item 3: a count and a score that a stopped run left on an unavailable row say so; a row judged on its own is left as it was.
            Assert.Equal("0 (checked only until the stop)", grid.TextAt(RowOf(grid, "gpu.compute_errors"), 2));
            var steadiness = grid.TextAt(RowOf(grid, "gpu.steadiness"), 2);
            Assert.StartsWith("94", steadiness, StringComparison.Ordinal);
            Assert.EndsWith("(not judged: the run stopped early)", steadiness, StringComparison.Ordinal);
            Assert.DoesNotContain("not judged", grid.TextAt(RowOf(grid, "gpu.peak_temperature"), 2), StringComparison.Ordinal);

            // Item 7: the unit is explained once, on the row that carries it.
            Assert.Contains("1 Giter/s = one billion iterations per second", grid.TextAt(RowOf(grid, "gpu.throughput"), 3), StringComparison.Ordinal);
            Assert.Equal(1, Enumerable.Range(0, grid.RowCount).Count(r => grid.TextAt(r, 3).Contains("billion iterations", StringComparison.Ordinal)));

            // Item 6: the card of this session is named with its place on the result screen.
            Assert.Equal(FakeGpuDevices.NameA + " (PCI 01:00.0)", grid.TextAt(RowOf(grid, "gpu.adapter"), 2));
        });
    }

    [Fact]
    public void The_history_shows_the_card_by_its_name_only()
    {
        Ui.Run(ui =>
        {
            var history = new InMemoryCheckHistory([]);
            using var rig = new Rig(Open(() => new FakeCheckRunner(TimeSpan.Zero, history.Add, gpu: FakeGpuScenario.ThermalStop), history, new FakeGpuDeviceSource(2)));
            RunGpu(ui, rig);
            Assert.Contains("PCI", rig.Load.Grid.TextAt(RowOf(rig.Load.Grid, "gpu.adapter"), 2), StringComparison.Ordinal);

            // The list takes a selection only with a window handle: the window is shown far outside every screen and fully transparent (as for the pictures).
            rig.Host.StartPosition = FormStartPosition.Manual;
            rig.Host.Location = new Point(-20000, -20000);
            rig.Host.Opacity = 0;
            rig.Host.Show();
            rig.Page.SelectTab("history");
            Assert.True(ui.Until(() => rig.History.Entries.Any(static e => e.Kind == CheckKind.Gpu)));
            ui.Pump();
            var row = Enumerable.Range(0, rig.History.Entries.Count).First(i => rig.History.Entries[i].Kind == CheckKind.Gpu);
            rig.History.SelectEntry(row);
            Assert.True(ui.Until(() => rig.History.SelectedRunId == rig.History.Entries[row].RunId));
            var opening = rig.History.DetailTask;
            Assert.True(ui.Until(() => opening.IsCompleted));
            var detail = rig.History.Detail;
            Assert.Equal(CheckKind.Gpu, detail.Result!.Kind);
            Assert.Equal(FakeGpuDevices.NameA, detail.TextAt(RowOf(detail, "gpu.adapter"), 2));
        });
    }

    [Fact]
    public void Every_refused_start_says_not_started_with_its_own_advice_and_a_finished_run_still_says_completed()
    {
        Ui.Run(ui =>
        {
            var history = new InMemoryCheckHistory([]);
            using var rig = new Rig(Open(() => new FakeCheckRunner(TimeSpan.Zero, history.Add, gpu: FakeGpuScenario.StartHot), history, new FakeGpuDeviceSource(2)));
            RunGpu(ui, rig);
            Assert.Equal("Not started", rig.Load.StateLabel.Text);
            var grid = rig.Load.Grid;
            Assert.Equal(
                $"The GPU was at 78{CheckStrings.Celsius} or more before the start, so no load was applied. Try again once it has cooled down.",
                grid.TextAt(RowOf(grid, "gpu.safety"), 3));
        });

        Ui.Run(ui =>
        {
            var history = new InMemoryCheckHistory([]);
            using var rig = new Rig(Open(() => new FakeCheckRunner(TimeSpan.Zero, history.Add), history, new FakeGpuDeviceSource(2)));
            RunGpu(ui, rig);
            Assert.Equal("Completed", rig.Load.StateLabel.Text);
        });

        // The other refusals, as the judge writes them: no target, an ambiguous target, no temperature before the start. A run that lost the temperature
        // while it ran is a stop, not a refusal.
        var started = DateTimeOffset.UtcNow;
        CheckResult Make(CheckOutcome outcome, CheckValue? safety, ItemVerdict verdict, CheckEvidenceCode code) => CheckResult.Create(
            FakeCheckData.App, Guid.NewGuid(), CheckKind.Gpu, started, started.AddSeconds(1), outcome,
            [CheckItem.Create("gpu.safety", safety, verdict, CheckSource.Load, evidence: CheckEvidence.OfCode(code))]);

        using var locale = Harness.Locale(Language.En);
        foreach (var (code, advice) in new[]
        {
            (CheckEvidenceCode.GpuTargetUnavailable, "then try again."),
            (CheckEvidenceCode.GpuTargetMismatch, "try once more."),
            (CheckEvidenceCode.GpuTemperatureUnavailable, "Check the graphics driver and try again."),
        })
        {
            var refused = Make(CheckOutcome.Completed, null, ItemVerdict.Unavailable, code);
            Assert.True(CheckFormat.IsRefusedStart(refused), code.ToString());
            var text = CheckFormat.EvidenceText(refused.Items[0], withChange: false);
            Assert.Contains("so no load was applied", text, StringComparison.Ordinal);
            Assert.EndsWith(advice, text, StringComparison.Ordinal);
        }

        var lost = Make(CheckOutcome.Stopped, CheckValue.Bool(false), ItemVerdict.Caution, CheckEvidenceCode.GpuTemperatureUnavailable);
        Assert.False(CheckFormat.IsRefusedStart(lost));
        Assert.Contains("so the load was stopped for safety", CheckFormat.EvidenceText(lost.Items[0], withChange: false), StringComparison.Ordinal);
    }

    [Fact]
    public void The_intro_names_the_temperature_limits_in_gpu_mode_only()
    {
        Ui.Run(ui =>
        {
            using var rig = new Rig(Open(() => new ScriptedRunner(), new InMemoryCheckHistory([]), new FakeGpuDeviceSource(2)));
            var limits = $"It does not start at 78{CheckStrings.Celsius} or above, and stops if the GPU reaches 83{CheckStrings.Celsius}.";
            Assert.DoesNotContain(limits, rig.Load.IntroLabel.Text, StringComparison.Ordinal);
            PickGpu(ui, rig);
            Assert.EndsWith(limits, rig.Load.IntroLabel.Text, StringComparison.Ordinal);
            rig.Load.PressKind(CheckKind.Cpu);
            Assert.DoesNotContain(limits, rig.Load.IntroLabel.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_gpu_intro_puts_the_limits_on_a_line_of_their_own_that_fits_the_narrowest_window()
    {
        // GDI breaks a Label's text between "°" and "C" and nothing in the text can stop it (see CheckStrings.Celsius), so the sentence with the temperatures
        // must never need a wrap: it is a line of its own, and each line is shorter than the room of the narrowest window (MainForm.MinimumSize is 760 wide).
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            Ui.Run(ui =>
            {
                using var rig = new Rig(Open(() => new ScriptedRunner(), new InMemoryCheckHistory([]), new FakeGpuDeviceSource(2)), language);
                PickGpu(ui, rig);
                var label = rig.Load.IntroLabel;
                var lines = label.Text.Split('\n');
                Assert.Equal(2, lines.Length);
                var limits = language == Language.Ja
                    ? $"開始時に 78{CheckStrings.Celsius} 以上なら始めず、実行中に 83{CheckStrings.Celsius} に達したら止めます。"
                    : $"It does not start at 78{CheckStrings.Celsius} or above, and stops if the GPU reaches 83{CheckStrings.Celsius}.";
                // The whole sentence as it is written: no space is hidden before "止めます" (the gap there in the picture is the glyph's own side space).
                Assert.Equal(limits, lines[1]);

                var room = (760 - 16 - (2 * 12)) * label.DeviceDpi / 96; // the window less its frame, and the 12 px padding of the label on each side
                foreach (var line in lines)
                {
                    var width = TextRenderer.MeasureText(line, label.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                    Assert.True(width <= room, $"{language}: \"{line}\" is {width} px wide, the narrowest window leaves {room} px.");
                }
            });
        }
    }

    [Fact]
    public void The_cpu_and_memory_results_are_shown_as_before()
    {
        // The count and the score of a stopped CPU run keep their plain text (the "checked only until the stop" words are the GPU's), and the memory rate its line.
        var started = DateTimeOffset.UtcNow;
        var cpu = CheckResult.Create(FakeCheckData.App, Guid.NewGuid(), CheckKind.Cpu, started, started.AddSeconds(1), CheckOutcome.Stopped,
        [
            CheckItem.Create("cpu.compute_errors", CheckValue.Int(0), ItemVerdict.Unavailable, CheckSource.Load, CheckReason.Partial),
            CheckItem.Create("cpu.steadiness", CheckValue.Number(94), ItemVerdict.Unavailable, CheckSource.Load, CheckReason.Partial),
        ]);
        using var locale = Harness.Locale(Language.En);
        Assert.Equal("0", CheckFormat.ValueText(cpu.Items[0]));
        Assert.DoesNotContain("stop", CheckFormat.ValueText(cpu.Items[1]), StringComparison.Ordinal);
        Assert.Equal("Current rate: 5,300 MiB/s", CheckFormat.RateText(new CheckProgress(Guid.NewGuid(), CheckStage.Loading, 5, 30, 5300, "MiB/s")));
    }

    // This is a picture-taking tool, not a check: with the test switch unset it did nothing and was counted as a pass. There is no run-time skip in this suite, so it is kept out
    // of the normal run (CI and the release filter Category!=RealMachine) the way the other on-purpose runs are, and is run by name with the switch set.
    [Fact]
    [Trait("Category", "RealMachine")]
    public void Writes_the_off_screen_pictures_only_when_the_test_switch_is_set()
    {
        var folder = Environment.GetEnvironmentVariable(ShotsFolderVariableSecond) is { Length: > 0 } second ? second : Environment.GetEnvironmentVariable(ShotsFolderVariable);
        if (string.IsNullOrWhiteSpace(folder))
        {
            Assert.Fail($"set {ShotsFolderVariable} (or {ShotsFolderVariableSecond}) to a folder to take the pictures; this test is not part of the normal run"); // A test switch, named in this project only. The product has none.
        }

        Directory.CreateDirectory(folder);
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            var tag = language == Language.Ja ? "ja" : "en";
            Ui.Run(ui =>
            {
                // The CPU check for comparison: a finished (stopped) result of the existing fake, pictured the same way.
                var history = new InMemoryCheckHistory([]);
                using var rig = new Rig(Open(() => new FakeCheckRunner(TimeSpan.FromMilliseconds(30), history.Add), history, new FakeGpuDeviceSource(2)), language);
                rig.Load.PressStart();
                Assert.True(ui.Until(() => rig.Checks.Progress?.Stage == CheckStage.Loading));
                rig.Load.PressStop();
                Assert.True(ui.UntilRunEnded(rig.Checks));
                Shoot(ui, rig, Path.Combine(folder, $"cpu-{tag}-stopped.png"));
            });
            Ui.Run(ui =>
            {
                using var rig = new Rig(Open(() => new ScriptedRunner(), new InMemoryCheckHistory([]), new FakeGpuDeviceSource(2)), language);
                PickGpu(ui, rig);
                Shoot(ui, rig, Path.Combine(folder, $"gpu-{tag}-idle-nothing-chosen.png"));
                rig.Load.GpuPart!.Choose(FakeGpuDevices.CardA);
                Shoot(ui, rig, Path.Combine(folder, $"gpu-{tag}-idle.png"));
            });
            Ui.Run(ui =>
            {
                var runner = new ScriptedRunner();
                using var rig = new Rig(Open(() => runner, new InMemoryCheckHistory([]), new FakeGpuDeviceSource(2)), language);
                PickGpu(ui, rig);
                rig.Load.GpuPart!.Choose(FakeGpuDevices.CardA);
                rig.Load.PressStart();
                Assert.True(ui.Until(() => runner.Started.IsCompleted));
                runner.Reporter!.Report(new CheckProgress(runner.RunId, CheckStage.Loading, 12, 30, 1.84, "Giter/s"));
                Shoot(ui, rig, Path.Combine(folder, $"gpu-{tag}-running.png"));
            });
            foreach (var (scenario, name) in new[] { (FakeGpuScenario.ThermalStop, "stopped-83c"), (FakeGpuScenario.StartHot, "refused-hot") })
            {
                Ui.Run(ui =>
                {
                    var history = new InMemoryCheckHistory([]);
                    using var rig = new Rig(Open(() => new FakeCheckRunner(TimeSpan.Zero, history.Add, gpu: scenario), history, new FakeGpuDeviceSource(2)), language);
                    PickGpu(ui, rig);
                    rig.Load.GpuPart!.Choose(FakeGpuDevices.CardA);
                    rig.Load.PressStart();
                    Assert.True(ui.UntilRunEnded(rig.Checks));
                    Shoot(ui, rig, Path.Combine(folder, $"gpu-{tag}-{name}.png"));
                });
            }
        }
    }

    private static void Shoot(QueueContext ui, Rig rig, string path) => Shoot(ui, rig.Host, rig.Page, path);

    /// <summary>The picture of a window hosting a page, taken off-screen. Shared with <c>GpuTabRealMachineTests</c>, which has a rig of its own.</summary>
    internal static void Shoot(QueueContext ui, Form host, Control page, string path)
    {
        ui.Pump();
        if (!host.Visible)
        {
            // Shown far outside every screen and fully transparent: the controls are laid out and painted for the picture, and nothing appears on the desktop.
            host.StartPosition = FormStartPosition.Manual;
            host.Location = new Point(-20000, -20000);
            host.Opacity = 0;
            host.Show();
        }

        host.PerformLayout();
        page.PerformLayout();
        ui.Pump();
        // PrintWindow with PW_RENDERFULLCONTENT asks the window (and the native list inside it) to paint everything it shows; DrawToBitmap leaves the
        // cells of a virtual list empty.
        // An off-screen window paints lazily: the native list draws its cells on the take after the first. The take is repeated, with the real message
        // queue run in between, until two in a row agree (the smoke run does the same).
        using var bitmap = new Bitmap(host.Width, host.Height);
        byte[]? before = null;
        for (var take = 0; take < 6; take++)
        {
            Application.DoEvents();
            Thread.Sleep(120);
            page.Invalidate(true);
            page.Update();
            using var g = Graphics.FromImage(bitmap);
            var hdc = g.GetHdc();
            try
            {
                Assert.True(PrintWindow(host.Handle, hdc, 2));
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }

            var now = Bytes(bitmap);
            if (before is not null && before.AsSpan().SequenceEqual(now))
            {
                break;
            }

            before = now;
        }

        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static byte[] Bytes(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Bmp);
        return stream.ToArray();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [Fact]
    public void A_list_of_cards_that_never_comes_back_is_given_up_and_the_next_press_asks_again()
    {
        Ui.Run(ui =>
        {
            using var gate = new ManualResetEventSlim(false);
            var devices = new HungGpuPicker(gate);
            var checks = new CheckController(() => new ScriptedRunner { Hold = false }, new InMemoryCheckHistory([])) { Gpu = new GpuOffer(() => devices) { AskBound = TimeSpan.FromMilliseconds(100) } };
            using var rig = new Rig(checks);
            try
            {
                rig.Load.PressKind(CheckKind.Gpu);
                var part = rig.Load.GpuPart!;
                Assert.True(part.Asking);
                Assert.True(ui.Until(() => !part.Asking), "the window is not left asking for good");
                Assert.False(part.Listed);

                // The answer that comes late is dropped: it does not change the window.
                gate.Set();
                Assert.True(ui.Until(() => devices.Returned));
                ui.Pump();
                Assert.False(part.Listed);
                Assert.False(part.Asking);

                // The next press asks again, and that answer is taken.
                part.AskIfNew();
                Assert.True(ui.Until(() => part.Listed));
                Assert.Equal(2, devices.Lists);
            }
            finally
            {
                gate.Set();
            }
        });
    }

    [Fact]
    public void An_answer_with_no_synchronization_context_is_applied_through_the_control_on_the_window_thread()
    {
        Ui.Run(ui =>
        {
            var runner = new ScriptedRunner { Hold = false };
            using var rig = new Rig(Open(() => runner, new InMemoryCheckHistory([]), new FakeGpuDeviceSource(1)));
            PickGpu(ui, rig);
            var part = rig.Load.GpuPart!;
            _ = part.Panel.Handle; // the control has its handle (creating one installs a context, so it is done before the context is taken away)
            var before = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                part.Ask();
                Assert.True(part.Asking);
                Assert.True(Ui.PumpUntil(() => part.Listed), "the answer is applied through the control: the window's messages are what delivers it");
                Assert.Equal(FakeGpuDevices.NameA, part.SingleText);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(before);
            }
        });
    }
}
