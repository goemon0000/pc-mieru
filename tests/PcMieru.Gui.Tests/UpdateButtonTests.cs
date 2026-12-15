using PcMieru.Update.Feed;
using PcMieru.Update.Transaction;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The update button's side of the controller (WP2): Downloading is said BEFORE the stage is awaited, progress is coalesced and never lays the page out again, a cancel (in either of its two forms) is a sentence and
/// not a failure, a press stages in Notify with the person's consent and a background tick still does not. Nothing waits on a clock: the service is held by a gate and the UI is a queue the test pumps.
/// </summary>
public sealed class UpdateButtonTests
{
    private const long Megabyte = 1048576;

    private sealed class Rig
    {
        public Rig(string mode = "notify")
        {
            Settings = UpdateKit.Impatient(UpdateKit.Settings(null, mode));
            Controller = new UpdateController(Fake, Settings, new ManualTimers(), () => Fake.Placement, UpdateKit.Running);
            Candidate = Fake.Candidate();
            Fake.Answer = (_, _) => Candidate;
            var version = Candidate.Version!.Value;
            Staged = new StagedUpdate
            {
                Folder = "stage", Version = version.ToString(), BuildId = Candidate.Manifest!.BuildId, Tag = version.Tag, ManifestSha256 = new string('b', 64),
            };
            Controller.Changed += () =>
            {
                Changes++;
                PhaseAtChange.Add((Controller.Progress.Phase, Fake.StageCalls));
            };
            Controller.ProgressChanged += () => ProgressChanges++;
            Controller.Start();
        }

        public FakeUpdateService Fake { get; } = new(UpdateKit.Running);

        public GuiSettings Settings { get; }

        public UpdateController Controller { get; }

        public UpdateCheck Candidate { get; }

        public StagedUpdate Staged { get; }

        public int Changes { get; private set; }

        public int ProgressChanges { get; private set; }

        /// <summary>The run's phase at each <c>Changed</c>, with how many times the service had been asked to stage by then.</summary>
        public List<(UpdatePhase Phase, int StageCalls)> PhaseAtChange { get; } = [];

        public int Handed { get; set; }

        /// <summary>The controller finds a version (as a press of 今すぐ確認 does) and the stage is held by <paramref name="hold"/>.</summary>
        public void Found(QueueContext ui)
        {
            var found = Controller.CheckNowAsync();
            Assert.True(ui.Until(() => found.IsCompleted));
            Controller.HandOffNow = () =>
            {
                Handed++;
                return Task.FromResult(UpdateNowResult.Done);
            };
        }
    }

    private static TaskCompletionSource<UpdateStageResult> Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public void The_page_is_in_Downloading_before_the_service_is_even_asked_to_stage()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            var release = Gate();
            rig.Fake.StageRun = (_, _, _) => release.Task;
            rig.PhaseAtChange.Clear();

            var press = rig.Controller.ApplyNowAsync();

            // Nothing has been pumped and the worker may not even have started: the controller said Downloading by itself, with the service never asked yet.
            Assert.Equal(UpdatePhase.Downloading, rig.Controller.Progress.Phase);
            Assert.Contains((UpdatePhase.Downloading, 0), rig.PhaseAtChange);
            Assert.Equal(rig.Candidate.Version, rig.Controller.Progress.Version);
            Assert.Equal(0, rig.Controller.Progress.Bytes);

            Assert.True(ui.Until(() => rig.Fake.StageCalls == 1));
            Assert.Equal(StageIntent.UserPressed, rig.Fake.LastStageIntent);
            Assert.Equal(UpdatePhase.Downloading, rig.Controller.Progress.Phase);
            release.SetResult(UpdateStageResult.Done(rig.Staged, reused: false));
            Assert.True(ui.Until(() => press.IsCompleted));
            Assert.Equal(1, rig.Handed);
        });
    }

    [Fact]
    public void A_press_with_a_stage_already_on_disk_hands_over_without_downloading_again()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            rig.Fake.SetStatus(rig.Fake.ReadStatus() with { Staged = rig.Staged });
            rig.Fake.StageAnswer = () => throw new InvalidOperationException("downloaded again");

            // A stage is on disk, so the press hands over without asking again: nothing downloads.
            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => press.IsCompleted));
            Assert.Equal(0, rig.Fake.StageCalls);
            Assert.Equal(1, rig.Handed);
        });
    }

    [Fact]
    public void A_new_press_clears_the_sentence_that_the_start_up_apply_or_the_helper_left()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            rig.Fake.SetStatus(rig.Fake.ReadStatus() with { Staged = rig.Staged });
            rig.Fake.RecordUserUpdateRefusal("Busy", rig.Staged.Version);
            Assert.NotNull(rig.Fake.ReadStatus().LastUserUpdateRefusal);

            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => press.IsCompleted));

            Assert.Null(rig.Fake.ReadStatus().LastUserUpdateRefusal);
        });
    }

    [Fact]
    public void A_reason_the_elevated_helper_left_in_memory_shows_like_a_remembered_sentence_and_goes_with_the_next_press_even_when_elevated()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            var carry = new UpdateNowCarry();
            rig.Controller.Carry = carry;
            carry.Set(nameof(UpdateNowRefusal.ElevatedNoShell));

            var shown = rig.Controller.Status().LastUserUpdateRefusal;

            Assert.Equal(nameof(UpdateNowRefusal.ElevatedNoShell), shown?.Reason);
            Assert.Null(shown?.Version);
            Assert.Null(rig.Fake.ReadStatus().LastUserUpdateRefusal);

            rig.Controller.IsElevated = () => true;
            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => press.IsCompleted));

            Assert.Null(carry.Peek());
            Assert.Null(rig.Controller.Status().LastUserUpdateRefusal);
        });
    }

    [Fact]
    public void A_sentence_on_disk_wins_over_the_one_in_memory_and_nothing_in_memory_changes_the_status()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            var carry = new UpdateNowCarry();
            rig.Controller.Carry = carry;
            Assert.Null(rig.Controller.Status().LastUserUpdateRefusal);

            carry.Set(nameof(UpdateNowRefusal.ElevatedNoShell));
            rig.Fake.RecordUserUpdateRefusal("Busy", null);

            Assert.Equal("Busy", rig.Controller.Status().LastUserUpdateRefusal?.Reason);
        });
    }

    [Fact]
    public void Reports_from_the_worker_make_one_waiting_call_at_most_and_never_a_layout()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            var release = Gate();
            var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Fake.StageRun = (progress, _, _) =>
            {
                for (var i = 0; i <= 50; i++)
                {
                    progress!.Report(new StageProgress(StagePhase.Downloading, i * Megabyte / 10, 10 * Megabyte));
                }

                reported.SetResult();
                return release.Task;
            };
            var press = rig.Controller.ApplyNowAsync();
            // Not pumped: the queue is looked at as the worker left it.
            UpdateKit.WaitFor(() => reported.Task.IsCompleted);
            var changes = rig.Changes;

            // Fifty-one reports are one call waiting for the UI, which then shows the latest of them and raises ProgressChanged, not Changed (a Changed lays the whole section out).
            Assert.Equal(1, ui.Queued);
            ui.Pump();
            Assert.Equal(1, rig.ProgressChanges);
            Assert.Equal(changes, rig.Changes);
            Assert.Equal(5 * Megabyte, rig.Controller.Progress.Bytes);
            Assert.Equal(10 * Megabyte, rig.Controller.Progress.Total);
            Assert.Equal(UpdatePhase.Downloading, rig.Controller.Progress.Phase);

            release.SetResult(UpdateStageResult.Done(rig.Staged, reused: false));
            Assert.True(ui.Until(() => press.IsCompleted));
        });
    }

    [Fact]
    public void Verifying_is_a_change_of_phase_and_a_report_after_the_run_is_dropped()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            var release = Gate();
            IProgress<StageProgress>? sink = null;
            rig.Fake.StageRun = (progress, _, _) =>
            {
                sink = progress;
                progress!.Report(new StageProgress(StagePhase.Verifying, 10 * Megabyte, 10 * Megabyte));
                return release.Task;
            };
            var changes = rig.Changes;
            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => rig.Controller.Progress.Phase == UpdatePhase.Verifying));
            Assert.True(rig.Changes > changes);
            Assert.Equal(0, rig.ProgressChanges);

            release.SetResult(UpdateStageResult.Done(rig.Staged, reused: false));
            Assert.True(ui.Until(() => press.IsCompleted));
            var after = (rig.Changes, rig.ProgressChanges);

            // The download is over and the page has moved on: a late report (the service's worker is not stopped by the page) changes nothing.
            sink!.Report(new StageProgress(StagePhase.Downloading, 1, 10 * Megabyte));
            ui.Pump();
            Assert.Equal(after, (rig.Changes, rig.ProgressChanges));
            Assert.NotEqual(UpdatePhase.Downloading, rig.Controller.Progress.Phase);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_cancel_in_either_of_its_forms_goes_back_to_the_offer_with_a_sentence_and_hands_nothing_over(bool resultOfKindCancelled)
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            var release = Gate();
            rig.Fake.StageRun = (_, _, ct) =>
            {
                // Cancelled after the stager started comes back as a result; cancelled before it (the lock, the reuse check) as an exception.
                ct.Register(() =>
                {
                    if (resultOfKindCancelled)
                    {
                        release.TrySetResult(UpdateStageResult.Cancelled("the person cancelled"));
                    }
                    else
                    {
                        release.TrySetException(new OperationCanceledException(ct));
                    }
                });
                return release.Task;
            };
            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => rig.Fake.StageCalls == 1));

            rig.Controller.CancelStage();
            Assert.True(ui.Until(() => press.IsCompleted));

            Assert.True(rig.Controller.StageCancelled);
            Assert.Null(rig.Controller.StageRefusal);
            Assert.Null(rig.Controller.NowRefusal);
            Assert.Equal(0, rig.Handed);
            Assert.False(rig.Controller.Checking);
            Assert.Equal(UpdateCheckKind.Candidate, rig.Controller.Last?.Kind);
            using var _ = Harness.Locale(Language.Ja);
            var status = rig.Controller.Status();
            var line = UpdateText.Describe(rig.Controller.Mode, true, false, rig.Controller.Last, status, UpdateKit.Running, rig.Controller.Now, rig.Controller.View(status));
            Assert.Equal(Strings.Get("gui.update.state.cancelled"), line.Text);
            Assert.NotEqual(CellTone.Warning, line.Tone);
        });
    }

    [Fact]
    public void A_cancel_when_nothing_is_downloading_does_nothing()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);

            rig.Controller.CancelStage();

            Assert.False(rig.Controller.StageCancelled);
        });
    }

    [Fact]
    public void A_press_asks_for_a_stage_in_Notify_with_the_users_consent_and_a_background_tick_does_not()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig("notify");
            rig.Fake.StageAnswer = () => throw new InvalidOperationException("a background tick staged in Notify");

            var tick = rig.Controller.TickAsync();
            Assert.True(ui.Until(() => tick.IsCompleted));
            Assert.Equal(0, rig.Fake.StageCalls);

            rig.Fake.StageAnswer = null;
            rig.Fake.StageRun = (_, _, _) => Task.FromResult(UpdateStageResult.Done(rig.Staged, reused: false));
            rig.Found(ui);
            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => press.IsCompleted));
            Assert.Equal(1, rig.Fake.StageCalls);
            Assert.Equal(StageIntent.UserPressed, rig.Fake.LastStageIntent);
            Assert.Equal(1, rig.Handed);
            Assert.Equal(UpdatePhase.Applying, rig.Controller.Phase);
        });
    }

    [Fact]
    public void A_press_the_hand_off_refused_leaves_its_sentence_and_the_page_on_the_stage()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            rig.Fake.StageRun = (_, _, _) => Task.FromResult(UpdateStageResult.Done(rig.Staged, reused: false));
            rig.Controller.HandOffNow = () => Task.FromResult(UpdateNowResult.Refuse(UpdateNowRefusal.Recording));

            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => press.IsCompleted));

            Assert.Equal(UpdateNowRefusal.Recording, rig.Controller.NowRefusal);
            Assert.Equal(UpdatePhase.Staged, rig.Controller.Phase);

            // The next press starts clean: the old sentence goes at once, whatever the new answer is.
            rig.Controller.HandOffNow = () => Task.FromResult(UpdateNowResult.Done);
            var again = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => again.IsCompleted));
            Assert.Null(rig.Controller.NowRefusal);
            Assert.Equal(UpdatePhase.Applying, rig.Controller.Phase);
        });
    }

    [Fact]
    public void A_window_that_cannot_hand_over_says_not_ready_instead_of_staying_silent()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            rig.Fake.StageRun = (_, _, _) => Task.FromResult(UpdateStageResult.Done(rig.Staged, reused: false));
            rig.Controller.HandOffNow = null;

            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => press.IsCompleted));

            Assert.Equal(UpdateNowRefusal.NotReady, rig.Controller.NowRefusal);
        });
    }

    [Fact]
    public void A_refused_stage_is_said_as_a_refusal_and_is_not_handed_over()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            rig.Fake.StageRun = (_, _, _) => Task.FromResult(UpdateStageResult.Refuse(UpdateRefusal.ZipHashMismatch, "bad zip"));

            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => press.IsCompleted));

            Assert.Equal(UpdateRefusal.ZipHashMismatch, rig.Controller.StageRefusal);
            Assert.Equal(0, rig.Handed);
            Assert.False(rig.Controller.StageCancelled);
        });
    }

    [Fact]
    public void An_elevated_window_hands_over_without_staging()
    {
        Ui.Run(ui =>
        {
            var rig = new Rig();
            rig.Found(ui);
            rig.Controller.IsElevated = () => true;
            rig.Fake.StageAnswer = () => throw new InvalidOperationException("an elevated window staged");

            var press = rig.Controller.ApplyNowAsync();
            Assert.True(ui.Until(() => press.IsCompleted));

            Assert.Equal(0, rig.Fake.StageCalls);
            Assert.Equal(1, rig.Handed);
        });
    }

    // ---- the real wrapper the window builds: it must pass the pressed stage and the pressed hand-off on to the service ----

    private sealed class Spy : IUpdateService
    {
        public List<(UpdateMode Mode, StageIntent Intent, bool Progress)> Stages { get; } = [];

        public List<bool> Inspected { get; } = [];

        public List<bool> Begun { get; } = [];

        public Task<UpdateCheck> CheckAsync(UpdateMode mode, bool manual, CancellationToken ct) => Task.FromResult(UpdateCheck.NoCandidate(fetched: true));

        public UpdateStatus ReadStatus() => UpdateStatus.Empty;

        public Task<UpdateStageResult> StageAsync(UpdateMode mode, UpdateCheck candidate, CancellationToken ct, IProgress<StageProgress>? progress, StageIntent intent = StageIntent.Automatic)
        {
            Stages.Add((mode, intent, progress is not null));
            return Task.FromResult(UpdateStageResult.NotAttempted("spy"));
        }

        public HandOffDecision InspectHandOff(bool userPressed)
        {
            Inspected.Add(userPressed);
            return new HandOffDecision(true);
        }

        public UpdateAttemptLease? BeginHandOff(StagedUpdate stage, bool userPressed)
        {
            Begun.Add(userPressed);
            return null;
        }
    }

    [Fact]
    public async Task The_deferred_service_passes_the_pressed_stage_and_the_pressed_hand_off_on_and_keeps_every_other_mode_out()
    {
        var spy = new Spy();
        var deferred = new DeferredUpdateService(() => spy);
        var candidate = new FakeUpdateService(UpdateKit.Running).Candidate();
        var progress = new Progress<StageProgress>();
        var stage = new StagedUpdate { Folder = "stage", Version = "1.2.3", BuildId = "build", ManifestSha256 = "sha", Tag = "v1.2.3" };

        // The person's consent lets Notify stage; the background check does not; Ask and Off never do, pressed or not.
        await deferred.StageAsync(UpdateMode.Notify, candidate, CancellationToken.None, progress, StageIntent.UserPressed);
        await deferred.StageAsync(UpdateMode.Automatic, candidate, CancellationToken.None, progress, StageIntent.Automatic);
        var notify = await deferred.StageAsync(UpdateMode.Notify, candidate, CancellationToken.None, progress, StageIntent.Automatic);
        var ask = await deferred.StageAsync(UpdateMode.Ask, candidate, CancellationToken.None, progress, StageIntent.UserPressed);
        var off = await deferred.StageAsync(UpdateMode.Off, candidate, CancellationToken.None, progress, StageIntent.UserPressed);

        Assert.Equal([(UpdateMode.Notify, StageIntent.UserPressed, true), (UpdateMode.Automatic, StageIntent.Automatic, true)], spy.Stages);
        Assert.All([notify, ask, off], result => Assert.Equal(UpdateStageKind.NotAttempted, result.Kind));

        deferred.InspectHandOff(userPressed: true);
        deferred.BeginHandOff(stage, userPressed: true);
        Assert.Equal([true], spy.Inspected);
        Assert.Equal([true], spy.Begun);
    }
}
