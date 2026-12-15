// New for 0.8.1: progress, cancel and the press of the update button, on the service and the stager (nothing real is asked; no real wait: the clocks are fakes and every wait is for a signal).
using System.Net;
using System.Text;
using PcMieru.Update.Feed;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Tests;

/// <summary>Progress of a stage, a cancel by the person, and a stage that the person asked for (<see cref="StageIntent.UserPressed"/>).</summary>
[Collection(FeedCollection.Name)]
public sealed class StageProgressTests : IDisposable
{
    private readonly StageRig _r = new();

    public void Dispose() => _r.Dispose();

    // ---------------------------------------------------------------------------------------------------------------- progress

    [Fact]
    public async Task A_stage_reports_the_download_from_zero_to_the_whole_zip_and_then_the_verifying()
    {
        var (release, check) = await _r.Found();
        var progress = new RecordingProgress<StageProgress>();

        var result = await _r.Stage(check, UpdateMode.Automatic, StageIntent.Automatic, progress);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        var seen = progress.Seen;
        var total = release.ZipBytes.Length;
        Assert.True(seen.Count >= 3, "expected at least the start, the end of the download and the verifying");
        Assert.Equal(new StageProgress(StagePhase.Downloading, 0, total), seen[0]);
        Assert.Equal(new StageProgress(StagePhase.Verifying, total, total), seen[^1]);
        var downloading = seen.Where(p => p.Phase == StagePhase.Downloading).ToArray();
        Assert.Equal(total, downloading[^1].Bytes);
        Assert.Equal(downloading.Select(p => p.Bytes).Order(), downloading.Select(p => p.Bytes)); // never down
        Assert.All(seen, p => Assert.Equal(total, p.Total));
        Assert.Equal(StagePhase.Verifying, seen.SkipWhile(p => p.Phase == StagePhase.Downloading).First().Phase);
        Assert.DoesNotContain(seen.SkipWhile(p => p.Phase == StagePhase.Downloading), p => p.Phase == StagePhase.Downloading); // downloading is over before verifying starts
    }

    [Fact]
    public async Task A_zip_that_is_not_the_one_SHA256_names_is_still_refused_when_progress_was_asked_for()
    {
        var (release, check) = await _r.Found();
        _r.Gh.Bytes(_r.ZipUrl(release), release.Bundle.Zip(e => e[0].Data = Encoding.ASCII.GetBytes("another file entirely")));
        var progress = new RecordingProgress<StageProgress>();

        var refused = await _r.Stage(check, UpdateMode.Automatic, StageIntent.UserPressed, progress);

        Assert.Equal(UpdateStageKind.Refused, refused.Kind);
        Assert.Equal(UpdateRefusal.ZipHashMismatch, refused.Reason);
        Assert.Empty(_r.CacheFolders());
        Assert.Null(_r.Feed.State().Staged);
        Assert.NotEmpty(progress.Seen);
    }

    [Fact]
    public async Task A_stage_that_reuses_a_stage_already_here_reports_nothing()
    {
        var (_, check) = await _r.Found();
        Assert.Equal(UpdateStageKind.Staged, (await _r.Stage(check)).Kind);
        var progress = new RecordingProgress<StageProgress>();

        var again = await _r.Stage(check, UpdateMode.Automatic, StageIntent.Automatic, progress);

        Assert.True(again.Reused);
        Assert.Empty(progress.Seen);
    }

    // ---------------------------------------------------------------------------------------------------------------- cancel

    private async Task<(FakeRelease Release, UpdateCheck Check, UpdateStageResult Result)> CancelledInTheMiddle(StageIntent intent = StageIntent.Automatic, UpdateMode mode = UpdateMode.Automatic)
    {
        var (release, check) = await _r.Found(UpdateMode.Automatic);
        using var cts = new CancellationTokenSource();
        var clock = new ManualTimeProvider();
        var stream = new PiecesStream(clock, TimeSpan.Zero, pieces: 3, pieceSize: 100, hang: true);
        _r.Gh.Respond(_r.ZipUrl(release), () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        var progress = new RecordingProgress<StageProgress>();
        var task = _r.Stage(check, mode, intent, progress, cts.Token);
        await stream.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(30)); // the stream gave everything it has and now waits: the stage is in the middle of the download

        await cts.CancelAsync();
        return (release, check, await task.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_cancel_in_the_middle_of_the_download_leaves_no_stage_no_refusal_and_no_wait()
    {
        var (_, _, result) = await CancelledInTheMiddle();

        Assert.Equal(UpdateStageKind.Cancelled, result.Kind);
        Assert.Empty(_r.CacheFolders());
        var state = _r.Feed.State();
        Assert.Null(state.Staged);
        Assert.Null(state.StageRefusedTag);
        Assert.Null(state.StageRefusedReason);
        Assert.Null(state.LastRefusal);
        Assert.Null(state.RefusedVersion);
        Assert.Null(state.BackoffUntilUtc); // not a failure: nothing is waited for
        Assert.Equal("v0.5.0", state.UserCancelled?.Tag);
        Assert.Equal(_r.Feed.Clock.Now, state.UserCancelled?.Utc);
    }

    [Fact]
    public async Task A_cancel_does_not_make_the_next_check_wait_or_refuse()
    {
        await CancelledInTheMiddle();

        var next = await _r.Feed.Check(UpdateMode.Automatic, manual: true);

        Assert.Equal(UpdateCheckKind.Candidate, next.Kind);
        Assert.Equal(UpdateRefusal.None, _r.Feed.Service().ReadStatus().LastRefusal);
    }

    [Fact]
    public async Task The_background_stage_leaves_a_cancelled_release_alone_for_a_day_but_a_press_or_a_manual_check_does_not()
    {
        var (release, check, _) = await CancelledInTheMiddle();
        _r.Gh.Bytes(_r.ZipUrl(release), release.ZipBytes);
        var status = _r.Feed.Service().ReadStatus();
        Assert.Equal("v0.5.0", status.UserCancelled?.Tag);

        // the background check: not again within the day
        var requests = _r.Gh.Count;
        var held = await _r.Stage(check);
        Assert.Equal(UpdateStageKind.NotAttempted, held.Kind);
        Assert.Equal(requests, _r.Gh.Count);

        // a day less a second later: still held
        _r.Feed.Clock.Advance(UpdateService.CancelHold - TimeSpan.FromSeconds(1));
        Assert.Equal(UpdateStageKind.NotAttempted, (await _r.Stage(check)).Kind);

        // a day later: asked again
        _r.Feed.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(UpdateStageKind.Staged, (await _r.Stage(check)).Kind);
    }

    [Fact]
    public async Task A_clock_set_back_does_not_stretch_the_hold_of_a_cancel()
    {
        var (release, check, _) = await CancelledInTheMiddle();
        Assert.Equal(UpdateStageKind.NotAttempted, (await _r.Stage(check)).Kind);

        // the clock was put back an hour since the cancel: the cancel is "in the future", which is not a reason to hold the release for a day and an hour
        _r.Gh.Bytes(_r.ZipUrl(release), release.ZipBytes);
        var state = _r.Feed.State();
        state.UserCancelled = new CancelledStage("v0.5.0", _r.Feed.Clock.Now + TimeSpan.FromHours(1));
        Assert.True(_r.Feed.Store.TryWrite(state));

        Assert.Equal(UpdateStageKind.Staged, (await _r.Stage(check)).Kind);
    }

    [Fact]
    public async Task A_listener_that_throws_does_not_take_the_stage_down()
    {
        var (_, check) = await _r.Found();

        var result = await _r.Stage(check, UpdateMode.Automatic, StageIntent.Automatic, new ThrowingProgress());

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
    }

    private sealed class ThrowingProgress : IProgress<StageProgress>
    {
        public void Report(StageProgress value) => throw new InvalidOperationException("a screen part touched from the wrong thread");
    }

    [Fact]
    public async Task A_press_stages_a_release_the_person_cancelled_and_forgets_the_cancel()
    {
        var (release, check, _) = await CancelledInTheMiddle();
        _r.Gh.Bytes(_r.ZipUrl(release), release.ZipBytes);

        var pressed = await _r.Stage(check, UpdateMode.Notify, StageIntent.UserPressed);

        Assert.Equal(UpdateStageKind.Staged, pressed.Kind);
        Assert.Null(_r.Feed.State().UserCancelled);
    }

    [Fact]
    public async Task A_manual_check_forgets_the_cancel_and_the_background_stage_may_go_again()
    {
        var (release, _, _) = await CancelledInTheMiddle();
        _r.Gh.Bytes(_r.ZipUrl(release), release.ZipBytes);
        var check = await _r.Feed.Check(UpdateMode.Automatic, manual: true);
        Assert.Null(_r.Feed.State().UserCancelled);

        Assert.Equal(UpdateStageKind.Staged, (await _r.Stage(check)).Kind);
    }

    [Fact]
    public async Task A_cancel_of_another_release_does_not_hold_this_one()
    {
        var (release, check, _) = await CancelledInTheMiddle();
        _r.Gh.Bytes(_r.ZipUrl(release), release.ZipBytes);
        var state = _r.Feed.State();
        state.UserCancelled = new CancelledStage("v0.4.9", _r.Feed.Clock.Now);
        Assert.True(_r.Feed.Store.TryWrite(state));

        Assert.Equal(UpdateStageKind.Staged, (await _r.Stage(check)).Kind);
    }

    [Fact]
    public async Task A_token_that_was_cancelled_before_anything_started_still_throws()
    {
        var (_, check) = await _r.Found();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _r.Stage(check, ct: cts.Token));
        Assert.Null(_r.Feed.State().UserCancelled);
    }

    // ---------------------------------------------------------------------------------------------------------------- the press of the button

    [Fact]
    public async Task A_press_stages_in_Notify_where_the_background_stage_does_not()
    {
        var (_, check) = await _r.Found(UpdateMode.Notify);
        var requests = _r.Gh.Count;

        var automatic = await _r.Stage(check, UpdateMode.Notify, StageIntent.Automatic);
        Assert.Equal(UpdateStageKind.NotAttempted, automatic.Kind);
        Assert.Equal(requests, _r.Gh.Count);

        var pressed = await _r.Stage(check, UpdateMode.Notify, StageIntent.UserPressed);

        Assert.Equal(UpdateStageKind.Staged, pressed.Kind);
        Assert.NotNull(_r.Feed.State().Staged);
    }

    [Theory]
    [InlineData(UpdateMode.Ask)]
    [InlineData(UpdateMode.Off)]
    public async Task A_press_does_not_stage_in_Ask_or_Off(UpdateMode mode)
    {
        var (_, check) = await _r.Found(UpdateMode.Notify);
        var requests = _r.Gh.Count;
        var clients = _r.Feed.ClientsMade;

        var result = await _r.Stage(check, mode, StageIntent.UserPressed);

        Assert.Equal(UpdateStageKind.NotAttempted, result.Kind);
        Assert.Equal(requests, _r.Gh.Count);
        Assert.Equal(clients, _r.Feed.ClientsMade);
        Assert.Empty(_r.CacheFolders());
    }

    [Fact]
    public async Task The_background_stage_in_Automatic_is_what_it_was()
    {
        var (_, check) = await _r.Found();

        var result = await _r.Stage(check, UpdateMode.Automatic, StageIntent.Automatic);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
    }

    [Theory]
    [InlineData(PlacementKind.ReadOnly)]
    [InlineData(PlacementKind.Elevated)]
    [InlineData(PlacementKind.NotFixedDrive)]
    [InlineData(PlacementKind.NotNtfs)]
    public async Task A_press_does_not_stage_on_an_install_that_cannot_take_a_swap(PlacementKind kind)
    {
        var (_, check) = await _r.Found(UpdateMode.Notify);
        _r.Feed.PlacementOf = _ => new Placement(kind, "test");

        var result = await _r.Stage(check, UpdateMode.Notify, StageIntent.UserPressed);

        Assert.Equal(UpdateStageKind.NotAttempted, result.Kind);
        Assert.False(_r.Gh.AskedForAZip);
    }

    [Fact]
    public async Task A_press_still_refuses_a_blocked_version_and_a_zip_that_fails_a_check()
    {
        var (release, check) = await _r.Found(UpdateMode.Notify);
        _r.Feed.Blocked = ["v0.5.0"];
        Assert.Equal(UpdateRefusal.BlockedTag, (await _r.Stage(check, UpdateMode.Notify, StageIntent.UserPressed)).Reason);
        Assert.False(_r.Gh.AskedForAZip);

        _r.Feed.Blocked = [];
        _r.Gh.Bytes(_r.ZipUrl(release), release.Bundle.Zip(e => e[0].Data = Encoding.ASCII.GetBytes("another file entirely")));
        Assert.Equal(UpdateRefusal.ZipHashMismatch, (await _r.Stage(check, UpdateMode.Notify, StageIntent.UserPressed)).Reason);
    }

    [Fact]
    public async Task A_service_that_only_knows_the_three_argument_stage_is_never_asked_for_a_pressed_one()
    {
        IUpdateService old = new ThreeArgumentOnly();

        var pressed = await old.StageAsync(UpdateMode.Notify, UpdateCheck.NotAllowed(UpdateMode.Notify), CancellationToken.None, null, StageIntent.UserPressed);
        var background = await old.StageAsync(UpdateMode.Automatic, UpdateCheck.NotAllowed(UpdateMode.Automatic), CancellationToken.None, null, StageIntent.Automatic);

        Assert.Equal(UpdateStageKind.NotAttempted, pressed.Kind);
        Assert.Equal(1, ((ThreeArgumentOnly)old).Calls);
        Assert.Equal(UpdateStageKind.Refused, background.Kind); // went to the three-argument form, which is the old wrapper's own answer
    }

    private sealed class ThreeArgumentOnly : IUpdateService
    {
        public int Calls { get; private set; }

        public Task<UpdateCheck> CheckAsync(UpdateMode mode, bool manual, CancellationToken ct) => throw new NotSupportedException();

        public UpdateStatus ReadStatus() => UpdateStatus.Empty;

        public Task<UpdateStageResult> StageAsync(UpdateMode mode, UpdateCheck candidate, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(UpdateStageResult.Refuse(UpdateRefusal.StageFailed, "three arguments"));
        }
    }
}

/// <summary>What a press of the update button changes in the retry rules of the hand-off (<see cref="IUpdateService.InspectHandOff(bool)"/>): the two waits, and nothing that rejects a build.</summary>
[Collection(FeedCollection.Name)]
public sealed class PressedHandOffTests : IDisposable
{
    private readonly FeedRig _feed = new();
    private readonly StagedUpdate _staged;
    private readonly string _install;
    private readonly UpdateService _service;

    public PressedHandOffTests()
    {
        _feed.Running = new AppVersion(1, 2, 2);
        _install = Path.Combine(_feed.Temp, "install");
        Directory.CreateDirectory(Path.Combine(_install, "update"));
        _feed.InstallFolder = _install;
        _staged = new StagedUpdate
        {
            Version = "1.2.3",
            Tag = "v1.2.3",
            BuildId = Guid.NewGuid().ToString("D"),
            ManifestSha256 = new string('a', 64),
            Folder = Path.Combine(_feed.StateFolder, "cache", "0123456789ab"),
        };
        Directory.CreateDirectory(_staged.Folder);
        var state = _feed.Store.Read();
        state.Staged = _staged;
        state.LatestVersion = "1.2.3";
        state.CheckGeneration = "first check";
        Assert.True(_feed.Store.TryWrite(state));
        _service = _feed.Service();
    }

    public void Dispose() => _feed.Dispose();

    private string LastResultPath => new TxPaths(_install).LastResult;

    private void Attempt(bool userPressed, ApplyRefusal? refused = null)
    {
        using var lease = _service.BeginHandOff(_staged, userPressed);
        Assert.NotNull(lease);
        if (refused is { } why)
        {
            lease.Refused(why);
        }
    }

    [Fact]
    public void After_a_failed_attempt_the_timer_waits_an_hour_but_a_press_may_go_on()
    {
        Attempt(userPressed: false);

        var waiting = _service.InspectHandOff();
        Assert.False(waiting.MayStart);
        Assert.Equal(UpdateAttemptFailure.Waiting, waiting.Failure);

        var pressed = _service.InspectHandOff(userPressed: true);
        Assert.True(pressed.MayStart);
        Assert.Null(pressed.Failure);
        Assert.NotNull(_service.BeginHandOff(_staged, userPressed: true));
    }

    [Fact]
    public void The_timer_path_is_unchanged_one_hour_after_the_first_and_six_after_the_second()
    {
        Attempt(userPressed: false);
        _feed.Clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1));
        Assert.False(_service.InspectHandOff().MayStart);
        _feed.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(_service.InspectHandOff().MayStart);

        Attempt(userPressed: false);
        _feed.Clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1));
        Assert.False(_service.InspectHandOff().MayStart);
        _feed.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(_service.InspectHandOff().MayStart);
    }

    [Fact]
    public void A_press_is_still_an_attempt_that_is_counted_so_the_third_failure_rejects_the_build_for_good()
    {
        Attempt(userPressed: true);
        Attempt(userPressed: true);
        Assert.Equal(2, _feed.Store.Read().HandOffAttempts!.Single().Count);
        Assert.True(_service.InspectHandOff(userPressed: true).MayStart);

        Attempt(userPressed: true);
        Assert.Equal(3, _feed.Store.Read().HandOffAttempts!.Single().Count);

        var decision = _service.InspectHandOff(userPressed: true);
        Assert.False(decision.MayStart);
        Assert.Equal(UpdateAttemptFailure.Permanent, decision.Failure);
        Assert.Null(_service.BeginHandOff(_staged, userPressed: true));
        Assert.Null(_feed.Store.Read().Staged); // the stage is gone: the build is rejected
        Assert.True(_feed.Store.Read().HandOffAttempts!.Single().Permanent);
    }

    [Fact]
    public void A_press_does_not_un_reject_a_failure_that_is_not_transient()
    {
        string attempt;
        using (var lease = _service.BeginHandOff(_staged, userPressed: true))
        {
            attempt = lease!.Id;
        }

        File.WriteAllText(LastResultPath, $$"""
            { "format": "pcm-last-result/1", "tx": "{{attempt}}", "outcome": "aborted", "reason": "nameCollision",
              "to": { "version": "{{_staged.Version}}", "buildId": "{{_staged.BuildId}}" } }
            """);

        var decision = _service.InspectHandOff(userPressed: true);

        Assert.False(decision.MayStart);
        Assert.Equal(UpdateAttemptFailure.Permanent, decision.Failure);
    }

    [Fact]
    public void A_press_does_not_un_reject_a_blocked_build()
    {
        File.WriteAllBytes(new TxPaths(_install).Blocked, BlockedTags.Bytes([], new BlockedTag("1.2.3", _staged.BuildId, TxTag.LaunchFailed, "2026-11-22T01:02:03Z")));

        var decision = _service.InspectHandOff(userPressed: true);

        Assert.False(decision.MayStart);
        Assert.Null(_service.BeginHandOff(_staged, userPressed: true));
    }

    [Fact]
    public void A_press_skips_the_memory_of_a_refusal_for_the_mode_but_not_the_other_refusals()
    {
        Attempt(userPressed: false, refused: ApplyRefusal.NotAutomatic);
        Assert.Equal(ApplyRefusal.NotAutomatic, _service.InspectHandOff().Refusal);
        Assert.False(_service.InspectHandOff().MayStart);
        Assert.True(_service.InspectHandOff(userPressed: true).MayStart);

        Attempt(userPressed: true, refused: ApplyRefusal.StageChanged);
        var kept = _service.InspectHandOff(userPressed: true);
        Assert.False(kept.MayStart);
        Assert.Equal(ApplyRefusal.StageChanged, kept.Refusal);
    }

    [Fact]
    public void A_wrapper_that_does_not_know_the_pressed_overloads_falls_back_to_the_timer_rules()
    {
        IUpdateService old = new NoPressedOverloads(_service);
        Attempt(userPressed: false);

        Assert.False(old.InspectHandOff(userPressed: true).MayStart);
        Assert.Null(old.BeginHandOff(_staged, userPressed: true));
    }

    private sealed class NoPressedOverloads(UpdateService inner) : IUpdateService
    {
        public Task<UpdateCheck> CheckAsync(UpdateMode mode, bool manual, CancellationToken ct) => throw new NotSupportedException();

        public UpdateStatus ReadStatus() => UpdateStatus.Empty;

        public HandOffDecision InspectHandOff() => inner.InspectHandOff();

        public UpdateAttemptLease? BeginHandOff(StagedUpdate stage) => inner.BeginHandOff(stage);
    }
}
