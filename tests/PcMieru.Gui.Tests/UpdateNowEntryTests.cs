using PcMieru.Update.Feed;
using PcMieru.Update.Launch;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The helper of an elevated window (<c>PCMieru.exe --update-now &lt;pid&gt;</c>, <see cref="UpdateNowEntry"/>): the command line it accepts, and every way it can come to an end, each with the sentence it leaves behind. Every
/// outside thing (the wait for the window that asked, the settings, the service, the holders, the runner, the small window) is a fake here: no process is started, nothing is elevated, nothing waits for time to pass.
/// </summary>
public sealed class UpdateNowEntryTests
{
    private static readonly StagedUpdate Stage = new()
    {
        Folder = "stage", Version = "1.2.3", BuildId = "build", ManifestSha256 = "sha", Tag = "v1.2.3",
    };

    [Theory]
    [InlineData("--update-now", "1234", true, 1234)]
    [InlineData("--update-now", "1", true, 1)]
    [InlineData("--update-now", "0", false, 0)]
    [InlineData("--update-now", "-5", false, 0)]
    [InlineData("--update-now", "+5", false, 0)]
    [InlineData("--update-now", " 5", false, 0)]
    [InlineData("--update-now", "5 ", false, 0)]
    [InlineData("--update-now", "0x10", false, 0)]
    [InlineData("--update-now", "", false, 0)]
    [InlineData("--update-now", "99999999999", false, 0)]
    [InlineData("--update-now", "4294967296", false, 0)]
    [InlineData("--UPDATE-NOW", "1234", false, 0)]
    [InlineData("--update-now=1234", "1234", false, 0)]
    [InlineData("--update", "1234", false, 0)]
    public void Only_the_exact_switch_with_a_plain_positive_number_is_the_helper(string flag, string number, bool expected, int pid)
    {
        Assert.Equal(expected, UpdateNowEntry.TryParse([flag, number], out var found));
        Assert.Equal(pid, found);
    }

    [Fact]
    public void Any_other_command_line_is_not_the_helper()
    {
        Assert.False(UpdateNowEntry.TryParse([], out _));
        Assert.False(UpdateNowEntry.TryParse(["--update-now"], out _));
        Assert.False(UpdateNowEntry.TryParse(["--update-now", "12", "--smoke"], out _));
        Assert.False(UpdateNowEntry.TryParse(["--smoke", "--update-now", "12"], out _));
        Assert.False(UpdateNowEntry.TryParse(["12", "--update-now"], out _));
    }

    [Fact]
    public async Task A_press_with_the_stage_in_place_goes_to_the_runner_as_pressed_and_clears_the_remembered_sentence()
    {
        var rig = new Rig();

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.Accepted, outcome);
        Assert.Equal(["wait 4321", "mode", "status", "inspect pressed", "holders", "begin pressed", "runner lease-1"], rig.Order);
        Assert.Equal([(null, null)], rig.Service.Recorded);
        Assert.Equal(0, rig.Service.Checks);
        Assert.Equal(0, rig.Service.Stages);
        Assert.True(rig.View.CancelOff);
        Assert.True(rig.Service.LeaseDisposed);
        Assert.Equal(UpdateNowStep.Applying, rig.View.Steps[^1]);
    }

    [Fact]
    public async Task The_wait_is_for_the_pid_it_was_given_with_a_limit_and_the_cancel_of_the_window()
    {
        var rig = new Rig();

        await rig.RunAsync(pid: 77);

        Assert.Equal(77, rig.Parent.Pid);
        Assert.Equal(rig.Seams.ParentLimit, rig.Parent.Limit);
        Assert.Equal(rig.View.Cancelled, rig.Parent.Cancel);
        Assert.True(rig.Seams.ParentLimit > TimeSpan.Zero);
    }

    [Fact]
    public async Task A_helper_that_is_itself_elevated_does_nothing_and_writes_nothing()
    {
        var rig = new Rig { Elevated = true };

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal(["wait 4321"], rig.Order);
        Assert.Empty(rig.Service.Recorded);
        Assert.Equal(0, rig.Service.Checks);
        Assert.Equal(0, rig.Service.Stages);
        Assert.Equal(0, rig.Runner.Calls);
        Assert.Contains(rig.Logged, line => line.Contains("elevated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_helper_that_is_itself_elevated_waits_for_the_window_that_asked_before_it_starts_normally()
    {
        var rig = new Rig { Elevated = true };

        await rig.RunAsync();

        Assert.Equal(4321, rig.Parent.Pid);
        Assert.Equal(rig.Seams.ParentLimit, rig.Parent.Limit);
        Assert.False(rig.Parent.Cancel.CanBeCanceled);
        Assert.Equal([UpdateNowStep.Waiting], rig.View.Steps);
        Assert.True(rig.View.CancelOff);
    }

    [Theory]
    [InlineData("StillRunning")]
    [InlineData("OtherProgram")]
    public async Task A_helper_that_is_itself_elevated_starts_normally_as_before_when_the_wait_is_not_over(string answer)
    {
        var rig = new Rig { Elevated = true, Parent = { Result = Enum.Parse<ParentWaitResult>(answer) } };

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal([nameof(UpdateNowRefusal.ElevatedNoShell)], rig.Carried);
        Assert.Empty(rig.Service.Recorded);
        Assert.Empty(rig.Paused);
    }

    [Fact]
    public async Task A_helper_that_is_itself_elevated_hands_the_no_shell_refusal_to_the_next_window_in_memory_only()
    {
        var rig = new Rig { Elevated = true };

        await rig.RunAsync();

        Assert.Equal([nameof(UpdateNowRefusal.ElevatedNoShell)], rig.Carried);
        Assert.Empty(rig.Service.Recorded);
    }

    [Fact]
    public async Task A_helper_that_is_not_elevated_hands_nothing_to_the_next_window()
    {
        var rig = new Rig();

        await rig.RunAsync();

        Assert.Empty(rig.Carried);
    }

    [Fact]
    public async Task A_window_that_is_still_open_after_the_limit_is_said_on_the_small_window_then_recorded_and_the_helper_ends_without_a_second_window()
    {
        var rig = new Rig { Parent = { Result = ParentWaitResult.StillRunning } };

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.ParentStillOpen, outcome);
        Assert.Equal(["wait 4321", "pause", "wait 4321"], rig.Order);
        Assert.Equal(UpdateNowStep.ParentOpen, rig.View.Steps[^1]);
        Assert.True(rig.View.CancelOff);
        Assert.Equal([(UpdateNowReasons.ParentOpen, (string?)null)], rig.Service.Recorded);
        Assert.Equal(0, rig.Service.Checks);
        Assert.Equal(0, rig.Runner.Calls);
    }

    [Fact]
    public async Task The_sentence_stays_for_the_time_the_seam_says_and_the_second_look_does_not_wait()
    {
        var rig = new Rig { Parent = { Result = ParentWaitResult.StillRunning } };

        await rig.RunAsync();

        Assert.Equal([rig.Seams.ParentOpenShown], rig.Paused);
        Assert.True(rig.Seams.ParentOpenShown > TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, rig.Parent.Calls[^1].Limit);
    }

    [Fact]
    public async Task A_window_that_closes_while_the_sentence_is_shown_lets_the_start_go_on_normally_with_no_record()
    {
        var rig = new Rig();
        rig.Parent.Script.Enqueue(ParentWaitResult.StillRunning);
        rig.Parent.Script.Enqueue(ParentWaitResult.Gone);

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal(UpdateNowStep.ParentOpen, rig.View.Steps[^1]);
        Assert.Empty(rig.Service.Recorded);
        Assert.Equal(0, rig.Runner.Calls);
        Assert.Equal(0, rig.Service.Checks);
    }

    [Fact]
    public async Task A_cancel_while_waiting_for_the_window_starts_normally_and_records_nothing()
    {
        var rig = new Rig();
        rig.Parent.OnWait = rig.View.PressCancel;

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Empty(rig.Service.Recorded);
        Assert.Equal(0, rig.Runner.Calls);
    }

    [Fact]
    public async Task A_cancel_while_the_window_is_still_open_waits_on_for_it_without_the_cancel_and_then_starts_normally()
    {
        var rig = new Rig();
        rig.Parent.Script.Enqueue(ParentWaitResult.StillRunning); // what the real wait answers when the cancel ended it early
        rig.Parent.Script.Enqueue(ParentWaitResult.Gone);
        rig.Parent.OnWait = () =>
        {
            if (rig.Parent.Calls.Count == 1)
            {
                rig.View.PressCancel();
            }
        };

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal(2, rig.Parent.Calls.Count);
        Assert.False(rig.Parent.Calls[1].Cancel.CanBeCanceled);
        Assert.Equal(rig.Seams.ParentLimit, rig.Parent.Calls[1].Limit);
        Assert.True(rig.View.CancelOff);
        Assert.Empty(rig.Service.Recorded);
        Assert.Equal(0, rig.Runner.Calls);
        Assert.Equal(0, rig.Service.Checks);
        Assert.Empty(rig.Paused);
    }

    [Fact]
    public async Task A_cancel_does_not_end_the_helper_while_the_window_is_open_it_says_the_window_did_not_close_and_records_it()
    {
        var rig = new Rig { Parent = { Result = ParentWaitResult.StillRunning } };
        rig.Parent.OnWait = () => rig.View.PressCancel();

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.ParentStillOpen, outcome);
        Assert.Equal(3, rig.Parent.Calls.Count);
        Assert.Equal(UpdateNowStep.ParentOpen, rig.View.Steps[^1]);
        Assert.Equal([(UpdateNowReasons.ParentOpen, (string?)null)], rig.Service.Recorded);
    }

    [Fact]
    public async Task A_live_process_of_another_program_under_the_number_is_not_waited_for_and_nothing_is_updated()
    {
        var rig = new Rig { Parent = { Result = ParentWaitResult.OtherProgram } };

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal(["wait 4321"], rig.Order);
        Assert.Equal([(UpdateNowReasons.NotParent, (string?)null)], rig.Service.Recorded);
        Assert.Equal(0, rig.Service.Checks);
        Assert.Equal(0, rig.Service.Stages);
        Assert.Equal(0, rig.Runner.Calls);
        Assert.Empty(rig.Paused);
    }

    [Fact]
    public void The_window_did_not_close_sentence_exists_in_both_languages_and_is_not_the_general_failure()
    {
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            using var _ = Harness.Locale(language);
            var text = UpdateText.UserRefusalText(UpdateNowReasons.ParentOpen);

            Assert.False(SmokeText.IsPlaceholder(text));
            Assert.NotEqual(UpdateText.UserRefusalText(UpdateNowReasons.Failed), text);
            Assert.Equal(text, Strings.Get("gui.update.helper.parentopen"));
        }

        using var ja = Harness.Locale(Language.Ja);
        Assert.Contains("閉じきらなかった", UpdateText.UserRefusalText(UpdateNowReasons.ParentOpen), StringComparison.Ordinal);
        Assert.Equal(UpdateText.UserRefusalText(UpdateNowReasons.Failed), UpdateText.UserRefusalText(UpdateNowReasons.NotParent));
    }

    [Fact]
    public void The_real_wait_says_other_program_for_a_live_process_of_another_image_and_gone_for_a_number_that_is_no_process()
    {
        var own = Environment.ProcessId;
        var elsewhere = new ProcessParentWait("C:\\Fake\\Elsewhere\\PCMieru.exe");
        var mine = new ProcessParentWait(Environment.ProcessPath!);

        Assert.Equal(ParentWaitResult.OtherProgram, elsewhere.Wait(own, TimeSpan.FromSeconds(30), CancellationToken.None));
        Assert.Equal(ParentWaitResult.StillRunning, mine.Wait(own, TimeSpan.Zero, CancellationToken.None));
        Assert.Equal(ParentWaitResult.Gone, elsewhere.Wait(int.MaxValue, TimeSpan.FromSeconds(30), CancellationToken.None));
    }

    [Theory]
    [InlineData(UpdateMode.Ask)]
    [InlineData(UpdateMode.Off)]
    public async Task Ask_and_Off_never_check_stage_or_swap_and_say_so(UpdateMode mode)
    {
        var rig = new Rig { Mode = mode };

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal([(UpdateNowReasons.Mode, (string?)null)], rig.Service.Recorded);
        Assert.Equal(0, rig.Service.Checks);
        Assert.Equal(0, rig.Service.Stages);
        Assert.Equal(0, rig.Runner.Calls);
    }

    [Theory]
    [InlineData(UpdateMode.Notify)]
    [InlineData(UpdateMode.Automatic)]
    public async Task Notify_and_Automatic_both_go_through(UpdateMode mode)
    {
        var rig = new Rig { Mode = mode };

        Assert.Equal(UpdateNowOutcome.Accepted, await rig.RunAsync());
    }

    [Fact]
    public async Task Without_a_stage_it_checks_by_hand_then_stages_as_pressed_then_hands_over()
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty;
        rig.Service.Check = new FakeUpdateService(UpdateKit.Running).Candidate();
        rig.Service.StageAnswer = UpdateStageResult.Done(Stage, reused: false);

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.Accepted, outcome);
        Assert.Equal(1, rig.Service.Checks);
        Assert.True(rig.Service.CheckManual);
        Assert.Equal(1, rig.Service.Stages);
        Assert.Equal(StageIntent.UserPressed, rig.Service.StageIntentSeen);
        Assert.Equal(1, rig.Runner.Calls);
        Assert.Equal([UpdateNowStep.Waiting, UpdateNowStep.Checking, UpdateNowStep.Downloading, UpdateNowStep.Applying], rig.View.Steps.Distinct().ToArray());
        Assert.Equal([(null, null)], rig.Service.Recorded);
    }

    [Fact]
    public async Task The_progress_of_the_stage_reaches_the_small_window()
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty;
        rig.Service.Check = new FakeUpdateService(UpdateKit.Running).Candidate();
        rig.Service.StageAnswer = UpdateStageResult.Done(Stage, reused: false);
        rig.Service.OnStage = progress =>
        {
            progress?.Report(new StageProgress(StagePhase.Downloading, 10, 100));
            progress?.Report(new StageProgress(StagePhase.Verifying, 100, 100));
        };

        await rig.RunAsync();

        Assert.Contains((UpdateNowStep.Downloading, 10L, 100L), rig.View.Reports);
        Assert.Contains((UpdateNowStep.Verifying, 100L, 100L), rig.View.Reports);
    }

    [Fact]
    public async Task The_source_of_the_stage_and_a_fallback_reach_the_small_window_with_the_progress()
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty;
        rig.Service.Check = new FakeUpdateService(UpdateKit.Running).Candidate();
        rig.Service.StageAnswer = UpdateStageResult.Done(Stage, reused: false);
        rig.Service.OnStage = progress =>
        {
            progress?.Report(new StageProgress(StagePhase.Downloading, 10, 100, StageSource.Delta));
            progress?.Report(new StageProgress(StagePhase.Verifying, 0, 50, StageSource.Delta));
            progress?.Report(new StageProgress(StagePhase.Downloading, 0, 300, StageSource.Full));
            progress?.Report(new StageProgress(StagePhase.Verifying, 300, 300, StageSource.Full));
        };

        await rig.RunAsync();

        Assert.Contains((UpdateNowStep.Downloading, StageSource.Delta, false), rig.View.Sources);
        Assert.Contains((UpdateNowStep.Verifying, StageSource.Delta, false), rig.View.Sources);
        Assert.Contains((UpdateNowStep.Downloading, StageSource.Full, true), rig.View.Sources); // the full zip after the delta is the fallback
        Assert.Contains((UpdateNowStep.Verifying, StageSource.Full, true), rig.View.Sources);
    }

    [Fact]
    public async Task A_check_with_nothing_new_is_remembered_and_nothing_is_staged()
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty;
        rig.Service.Check = UpdateCheck.NoCandidate(fetched: true);

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal([(UpdateNowReasons.NoCandidate, (string?)null)], rig.Service.Recorded);
        Assert.Equal(0, rig.Service.Stages);
        Assert.Equal(0, rig.Runner.Calls);
    }

    [Fact]
    public async Task A_stage_that_was_refused_is_remembered_with_the_version_and_never_reaches_the_runner()
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty;
        rig.Service.Check = new FakeUpdateService(UpdateKit.Running).Candidate();
        rig.Service.StageAnswer = UpdateStageResult.Refuse(UpdateRefusal.AssetMissing, "gone");

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        var (reason, version) = Assert.Single(rig.Service.Recorded);
        Assert.Equal(UpdateNowReasons.StageFailed, reason);
        Assert.Equal(rig.Service.Check.Version!.ToString(), version);
        Assert.Equal(0, rig.Runner.Calls);
    }

    [Fact]
    public async Task A_stage_that_was_not_attempted_counts_as_a_stage_that_failed()
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty;
        rig.Service.Check = new FakeUpdateService(UpdateKit.Running).Candidate();
        rig.Service.StageAnswer = UpdateStageResult.NotAttempted("no");

        Assert.Equal(UpdateNowOutcome.StartNormally, await rig.RunAsync());
        Assert.Equal(UpdateNowReasons.StageFailed, Assert.Single(rig.Service.Recorded).Reason);
    }

    [Fact]
    public async Task A_cancelled_stage_starts_normally_and_leaves_no_sentence()
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty;
        rig.Service.Check = new FakeUpdateService(UpdateKit.Running).Candidate();
        rig.Service.StageAnswer = UpdateStageResult.Cancelled("cancelled");

        Assert.Equal(UpdateNowOutcome.StartNormally, await rig.RunAsync());
        Assert.Empty(rig.Service.Recorded);
        Assert.Equal(0, rig.Runner.Calls);
    }

    [Fact]
    public async Task A_cancel_that_throws_out_of_the_check_starts_normally_and_leaves_no_sentence()
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty;
        rig.Service.CheckThrows = new OperationCanceledException();

        Assert.Equal(UpdateNowOutcome.StartNormally, await rig.RunAsync());
        Assert.Empty(rig.Service.Recorded);
    }

    [Fact]
    public async Task A_waiting_decision_is_remembered_as_waiting_and_a_permanent_one_as_permanent()
    {
        var waiting = new Rig();
        waiting.Service.Decision = new HandOffDecision(false);
        Assert.Equal(UpdateNowOutcome.StartNormally, await waiting.RunAsync());
        Assert.Equal(nameof(UpdateNowRefusal.Waiting), Assert.Single(waiting.Service.Recorded).Reason);
        Assert.Equal("1.2.3", waiting.Service.Recorded[0].Version);

        var permanent = new Rig();
        permanent.Service.Decision = new HandOffDecision(false, Failure: UpdateAttemptFailure.Permanent);
        Assert.Equal(UpdateNowOutcome.StartNormally, await permanent.RunAsync());
        Assert.Equal(nameof(UpdateNowRefusal.Permanent), Assert.Single(permanent.Service.Recorded).Reason);

        var named = new Rig();
        named.Service.Decision = new HandOffDecision(false, ApplyRefusal.Elevated);
        Assert.Equal(UpdateNowOutcome.StartNormally, await named.RunAsync());
        Assert.Equal(nameof(ApplyRefusal.Elevated), Assert.Single(named.Service.Recorded).Reason);

        Assert.Equal(0, waiting.Runner.Calls + permanent.Runner.Calls + named.Runner.Calls);
    }

    [Theory]
    [InlineData("Pcmi", nameof(UpdateNowRefusal.Pcmi))]
    [InlineData("Other", nameof(UpdateNowRefusal.Other))]
    [InlineData("Unknown", nameof(UpdateNowRefusal.Unknown))]
    [InlineData("ReadOnly", nameof(UpdateNowRefusal.ReadOnly))]
    public async Task A_holder_of_the_gate_file_stops_it_before_the_attempt_is_counted(string holders, string reason)
    {
        var rig = new Rig { Holders = Enum.Parse<GateHolders>(holders) };

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal([(reason, (string?)"1.2.3")], rig.Service.Recorded);
        Assert.DoesNotContain(rig.Order, line => line.StartsWith("begin", StringComparison.Ordinal));
        Assert.Equal(0, rig.Runner.Calls);
    }

    [Fact]
    public async Task No_attempt_record_means_waiting_and_the_runner_is_not_asked()
    {
        var rig = new Rig();
        rig.Service.GiveLease = false;

        Assert.Equal(UpdateNowOutcome.StartNormally, await rig.RunAsync());
        Assert.Equal(nameof(UpdateNowRefusal.Waiting), Assert.Single(rig.Service.Recorded).Reason);
        Assert.Equal(0, rig.Runner.Calls);
    }

    [Theory]
    [InlineData(ApplyRefusal.Elevated)]
    [InlineData(ApplyRefusal.NoAnswer)]
    [InlineData(ApplyRefusal.BadMessage)]
    public async Task A_refusal_of_the_runner_is_told_to_the_attempt_record_then_remembered_after_the_lease_is_let_go(ApplyRefusal refusal)
    {
        var rig = new Rig();
        rig.Runner.Answer = ApplyHandOffResult.No(refusal, "no");

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal([refusal], rig.Service.LeaseRefusals);
        Assert.Equal([(refusal.ToString(), (string?)"1.2.3")], rig.Service.Recorded);
        Assert.True(rig.Service.LeaseDisposedWhenRecorded, "the sentence needs the check lock, which the lease holds");
    }

    [Fact]
    public async Task The_runner_is_only_asked_with_the_pressed_flag_and_the_attempt_id()
    {
        var rig = new Rig();

        await rig.RunAsync();

        Assert.Equal([("lease-1", Stage)], rig.Runner.Seen);
        Assert.True(rig.Service.BeginPressed);
        Assert.True(rig.Service.InspectPressed);
    }

    [Fact]
    public async Task An_exception_anywhere_is_logged_and_remembered_and_the_program_starts_normally()
    {
        var rig = new Rig();
        rig.Runner.Throws = new InvalidOperationException("boom");

        var outcome = await rig.RunAsync();

        Assert.Equal(UpdateNowOutcome.StartNormally, outcome);
        Assert.Equal([(UpdateNowReasons.Failed, (string?)"1.2.3")], rig.Service.Recorded);
        Assert.Contains(rig.Logged, line => line.Contains("boom", StringComparison.Ordinal));
        Assert.True(rig.Service.LeaseDisposed);
    }

    [Fact]
    public async Task An_exception_from_the_service_before_the_stage_is_known_is_remembered_without_a_version()
    {
        var rig = new Rig();
        rig.Service.StatusThrows = new IOException("disk");

        Assert.Equal(UpdateNowOutcome.StartNormally, await rig.RunAsync());
        Assert.Equal([(UpdateNowReasons.Failed, (string?)null)], rig.Service.Recorded);
    }

    [Fact]
    public async Task A_cancel_after_the_check_and_before_the_hand_off_starts_normally_and_the_runner_is_never_asked()
    {
        var rig = new Rig();
        rig.Service.OnHolders = rig.View.PressCancel;

        Assert.Equal(UpdateNowOutcome.StartNormally, await rig.RunAsync());
        Assert.Equal(0, rig.Runner.Calls);
        Assert.Empty(rig.Service.Recorded);
        Assert.False(rig.View.CancelOff);
    }

    [Fact]
    public void Every_word_the_helper_remembers_has_a_sentence_in_both_languages()
    {
        var words = new List<string>(Enum.GetNames<UpdateNowRefusal>());
        words.AddRange(Enum.GetNames<ApplyRefusal>());
        words.AddRange([UpdateNowReasons.Mode, UpdateNowReasons.NoCandidate, UpdateNowReasons.StageFailed, UpdateNowReasons.Failed, "something nobody knows"]);
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            using var _ = Harness.Locale(language);
            foreach (var word in words)
            {
                var text = UpdateText.UserRefusalText(word);
                Assert.False(SmokeText.IsPlaceholder(text), word + " has no text in " + language);
                Assert.NotEmpty(text);
            }
        }
    }

    [Fact]
    public void A_word_nobody_knows_says_the_general_failure_and_the_known_ones_say_their_own()
    {
        using var _ = Harness.Locale(Language.En);

        Assert.Equal(UpdateText.UserRefusalText(UpdateNowReasons.Failed), UpdateText.UserRefusalText("nothing like it"));
        Assert.Equal(UpdateText.NowRefusalText(UpdateNowRefusal.Busy), UpdateText.UserRefusalText(nameof(UpdateNowRefusal.Busy)));
        Assert.NotEqual(UpdateText.UserRefusalText(UpdateNowReasons.Mode), UpdateText.UserRefusalText(UpdateNowReasons.NoCandidate));
        Assert.NotEqual(UpdateText.UserRefusalText(UpdateNowReasons.StageFailed), UpdateText.UserRefusalText(UpdateNowReasons.Failed));
    }

    private sealed class Rig
    {
        public Rig()
        {
            Parent = new FakeParent(this);
            View = new FakeView();
            Service = new RecordingService(this);
            Runner = new FakeRunner(this);
        }

        public bool Elevated { get; set; }

        public UpdateMode Mode { get; set; } = UpdateMode.Notify;

        public GateHolders Holders { get; set; } = GateHolders.Clear;

        public List<string> Order { get; } = [];

        public List<string> Logged { get; } = [];

        public List<string> Carried { get; } = [];

        public List<TimeSpan> Paused { get; } = [];

        public FakeParent Parent { get; }

        public FakeView View { get; }

        public RecordingService Service { get; }

        public FakeRunner Runner { get; }

        public UpdateNowSeams Seams => new()
        {
            Parent = Parent,
            IsElevated = () => Elevated,
            Mode = () =>
            {
                Order.Add("mode");
                return Mode;
            },
            Service = Service,
            Holders = () =>
            {
                Order.Add("holders");
                Service.OnHolders?.Invoke();
                return Holders;
            },
            HandOffPressed = Runner.Run,
            View = View,
            Log = Logged.Add,
            Carry = Carried.Add,
            Pause = span =>
            {
                Order.Add("pause");
                Paused.Add(span);
                return Task.CompletedTask;
            },
        };

        public Task<UpdateNowOutcome> RunAsync(int pid = 4321) => UpdateNowEntry.RunAsync(pid, Seams);
    }

    private sealed class FakeParent(Rig rig) : IParentWait
    {
        public ParentWaitResult Result { get; set; } = ParentWaitResult.Gone;

        /// <summary>Answers given first, one per call; when it is empty <see cref="Result"/> answers.</summary>
        public Queue<ParentWaitResult> Script { get; } = new();

        public Action? OnWait { get; set; }

        public int Pid { get; private set; }

        public TimeSpan Limit { get; private set; }

        public CancellationToken Cancel { get; private set; }

        public List<(int Pid, TimeSpan Limit, CancellationToken Cancel)> Calls { get; } = [];

        public ParentWaitResult Wait(int pid, TimeSpan limit, CancellationToken cancel)
        {
            rig.Order.Add("wait " + pid);
            Pid = pid;
            Limit = limit;
            Cancel = cancel;
            Calls.Add((pid, limit, cancel));
            OnWait?.Invoke();
            return Script.Count > 0 ? Script.Dequeue() : Result;
        }
    }

    private sealed class FakeView : IUpdateNowView
    {
        private readonly CancellationTokenSource _cancel = new();

        public CancellationToken Cancelled => _cancel.Token;

        public bool CancelOff { get; private set; }

        public List<UpdateNowStep> Steps { get; } = [];

        public List<(UpdateNowStep Step, long Bytes, long Total)> Reports { get; } = [];

        public List<(UpdateNowStep Step, StageSource Source, bool FellBack)> Sources { get; } = [];

        public void PressCancel() => _cancel.Cancel();

        public void NoMoreCancel() => CancelOff = true;

        public void Say(UpdateNowStep step, string? version = null, long bytes = 0, long total = 0, StageSource source = StageSource.Full, bool fellBack = false)
        {
            lock (Steps)
            {
                Steps.Add(step);
                Reports.Add((step, bytes, total));
                Sources.Add((step, source, fellBack));
            }
        }
    }

    private sealed class FakeRunner(Rig rig)
    {
        public ApplyHandOffResult Answer { get; set; } = ApplyHandOffResult.Yes;

        public Exception? Throws { get; set; }

        public int Calls { get; private set; }

        public List<(string? Id, StagedUpdate Stage)> Seen { get; } = [];

        public ApplyHandOffResult Run(StagedUpdate stage, string? id)
        {
            Calls++;
            Seen.Add((id, stage));
            rig.Order.Add("runner " + id);
            if (Throws is not null)
            {
                throw Throws;
            }

            return Answer;
        }
    }

    private sealed class RecordingService(Rig rig) : IUpdateService
    {
        private bool _leaseOpen;

        public UpdateStatus Status { get; set; } = UpdateStatus.Empty with { Staged = Stage };

        public Exception? StatusThrows { get; set; }

        public UpdateCheck Check { get; set; } = UpdateCheck.NoCandidate(fetched: true);

        public Exception? CheckThrows { get; set; }

        public UpdateStageResult StageAnswer { get; set; } = UpdateStageResult.NotAttempted("unset");

        public Action<IProgress<StageProgress>?>? OnStage { get; set; }

        public Action? OnHolders { get; set; }

        public HandOffDecision Decision { get; set; } = new(true);

        public bool GiveLease { get; set; } = true;

        public int Checks { get; private set; }

        public bool CheckManual { get; private set; }

        public int Stages { get; private set; }

        public StageIntent StageIntentSeen { get; private set; }

        public bool InspectPressed { get; private set; }

        public bool BeginPressed { get; private set; }

        public bool LeaseDisposed { get; private set; }

        public bool LeaseDisposedWhenRecorded { get; private set; }

        public List<ApplyRefusal> LeaseRefusals { get; } = [];

        public List<(string? Reason, string? Version)> Recorded { get; } = [];

        public Task<UpdateCheck> CheckAsync(UpdateMode mode, bool manual, CancellationToken ct)
        {
            Checks++;
            CheckManual = manual;
            if (CheckThrows is not null)
            {
                throw CheckThrows;
            }

            return Task.FromResult(Check);
        }

        public UpdateStatus ReadStatus()
        {
            rig.Order.Add("status");
            return StatusThrows is null ? Status : throw StatusThrows;
        }

        public Task<UpdateStageResult> StageAsync(UpdateMode mode, UpdateCheck candidate, CancellationToken ct, IProgress<StageProgress>? progress, StageIntent intent = StageIntent.Automatic)
        {
            Stages++;
            StageIntentSeen = intent;
            OnStage?.Invoke(progress);
            return Task.FromResult(StageAnswer);
        }

        public HandOffDecision InspectHandOff(bool userPressed)
        {
            rig.Order.Add(userPressed ? "inspect pressed" : "inspect");
            InspectPressed = userPressed;
            return Decision;
        }

        public UpdateAttemptLease? BeginHandOff(StagedUpdate stage, bool userPressed)
        {
            rig.Order.Add(userPressed ? "begin pressed" : "begin");
            BeginPressed = userPressed;
            if (!GiveLease)
            {
                return null;
            }

            _leaseOpen = true;
            return new UpdateAttemptLease("lease-1", new Release(this), LeaseRefusals.Add);
        }

        public void RecordUserUpdateRefusal(string? reason, string? version)
        {
            LeaseDisposedWhenRecorded = !_leaseOpen && LeaseDisposed;
            Recorded.Add((reason, version));
        }

        private sealed class Release(RecordingService owner) : IDisposable
        {
            public void Dispose()
            {
                owner._leaseOpen = false;
                owner.LeaseDisposed = true;
            }
        }
    }
}
