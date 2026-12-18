using PcMieru.Update.Feed;
using PcMieru.Update.Staging;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Tests;

/// <summary>
/// WP5 5g, what the delta stage leaves in state.json (I9: only a delta that is proven bad is remembered), that the new fields are additive, and that the switch ships OFF and, off, changes nothing.
/// </summary>
[Collection(FeedCollection.Name)]
public sealed class StageDeltaStateTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private UpdateStateStore Store() => new(_temp.Sub("update-state"));

    [Fact]
    public void The_delta_ships_on_from_0_8_6_and_a_service_made_without_a_word_about_it_is_on()
    {
        Assert.True(UpdateService.DeltaEnabledByDefault);
        Assert.True(new UpdateServiceOptions { Running = new AppVersion(0, 4, 0), StateFolder = _temp.Sub("s") }.DeltaEnabled);
    }

    [Fact]
    public void A_state_file_from_before_the_delta_still_loads_and_has_nothing_remembered()
    {
        var store = Store();
        Directory.CreateDirectory(store.Folder);
        File.WriteAllText(store.StatePath, """{"LatestVersion":"0.5.0","LastRefusal":"AssetMissing","StageRefusedTag":"v0.5.0"}""");

        var state = store.Read();

        Assert.Equal("0.5.0", state.LatestVersion);
        Assert.Equal("AssetMissing", state.LastRefusal);
        Assert.Equal("v0.5.0", state.StageRefusedTag);
        Assert.Null(state.DeltaBrokenTag);
        Assert.Null(state.DeltaBrokenSha);
        Assert.Null(state.LastStageSource);
        Assert.Null(state.LastDeltaSkip);
        Assert.Null(state.LastDeltaSkipDetail);
        Assert.False(state.DeltaBroken("v0.5.0", new string('a', 64)));
    }

    [Fact]
    public void The_new_fields_round_trip()
    {
        var store = Store();
        Assert.True(store.TryWrite(new UpdateState
        {
            DeltaBrokenTag = "v0.5.0",
            DeltaBrokenSha = new string('a', 64),
            LastStageSource = "full",
            LastDeltaSkip = "Internal",
            LastDeltaSkipDetail = "an internal line",
        }));

        var read = store.Read();

        Assert.Equal("v0.5.0", read.DeltaBrokenTag);
        Assert.Equal(new string('a', 64), read.DeltaBrokenSha);
        Assert.Equal("full", read.LastStageSource);
        Assert.Equal("Internal", read.LastDeltaSkip);
        Assert.Equal("an internal line", read.LastDeltaSkipDetail);
    }

    [Fact]
    public void A_detail_line_is_cut_to_200_characters_never_in_the_middle_of_a_pair_and_a_null_line_is_not_written()
    {
        Assert.Equal(200, UpdateState.DetailLimit);
        Assert.Equal(new string('x', 200), UpdateState.CutDetail(new string('x', 200)));
        Assert.Equal(new string('x', 200), UpdateState.CutDetail(new string('x', 201)));
        Assert.Equal("short", UpdateState.CutDetail("short"));
        Assert.Equal(string.Empty, UpdateState.CutDetail(null));

        var pair = new string('x', 199) + "\U0001F600" + "tail"; // the pair starts at 199: cutting at 200 would split it
        var cut = UpdateState.CutDetail(pair);
        Assert.Equal(new string('x', 199), cut);

        var store = Store();
        Assert.True(store.TryWrite(new UpdateState { LastDeltaSkip = "Transient" }));
        Assert.DoesNotContain("LastDeltaSkipDetail", File.ReadAllText(store.StatePath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("v0.5.0", "v0.5.0", 'a', 'a', true)]
    [InlineData("v0.5.0", "v0.5.0", 'a', 'b', false)] // the same release with another delta zip (uploaded again) is tried again
    [InlineData("v0.5.0", "v0.5.1", 'a', 'a', false)] // another release is tried
    [InlineData("v0.5.0", "V0.5.0", 'a', 'a', false)] // ordinal, as the tag is
    public void A_delta_is_remembered_as_bad_only_for_the_same_tag_and_the_same_zip(string rememberedTag, string tag, char rememberedSha, char sha, bool expected)
    {
        var state = new UpdateState { DeltaBrokenTag = rememberedTag, DeltaBrokenSha = new string(rememberedSha, 64) };

        Assert.Equal(expected, state.DeltaBroken(tag, new string(sha, 64)));
    }

    [Fact]
    public void Half_a_memory_is_no_memory()
    {
        Assert.False(new UpdateState { DeltaBrokenTag = "v0.5.0" }.DeltaBroken("v0.5.0", new string('a', 64)));
        Assert.False(new UpdateState { DeltaBrokenSha = new string('a', 64) }.DeltaBroken("v0.5.0", new string('a', 64)));
    }

    [Fact]
    public void Tidy_forgets_a_delta_that_was_bad_once_the_install_has_caught_up_and_keeps_it_while_the_release_is_still_ahead()
    {
        using var rig = new StageRig();
        Assert.True(rig.Feed.Store.TryWrite(new UpdateState { DeltaBrokenTag = "v0.5.0", DeltaBrokenSha = new string('a', 64), LastDeltaSkip = "Broken" }));

        rig.Feed.Service().Tidy(new AppVersion(0, 4, 0));

        Assert.Equal("v0.5.0", rig.Feed.State().DeltaBrokenTag);
        Assert.Equal(new string('a', 64), rig.Feed.State().DeltaBrokenSha);

        rig.Feed.Service().Tidy(new AppVersion(0, 5, 0));

        Assert.Null(rig.Feed.State().DeltaBrokenTag);
        Assert.Null(rig.Feed.State().DeltaBrokenSha);
        Assert.Equal("Broken", rig.Feed.State().LastDeltaSkip); // diagnostics are left as they were

        Assert.True(rig.Feed.Store.TryWrite(new UpdateState { DeltaBrokenTag = "not a tag", DeltaBrokenSha = new string('a', 64) }));
        rig.Feed.Service().Tidy(new AppVersion(0, 1, 0));
        Assert.Null(rig.Feed.State().DeltaBrokenTag); // what is not a version is not kept (the file can be edited by hand)
    }

    [Fact]
    public async Task With_the_switch_off_a_release_that_has_a_delta_is_staged_in_full_and_no_new_field_is_written()
    {
        using var r = new DeltaRig();
        r.Feed.DeltaEnabled = false;
        var check = await r.Found();

        var result = await r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Equal(0, r.Requests(r.JsonUrl));
        Assert.Equal(0, r.Requests(r.DeltaZipUrl));
        Assert.Equal(1, r.Requests(r.FullZipUrl));
        var state = r.State();
        Assert.Null(state.LastStageSource);
        Assert.Null(state.LastDeltaSkip);
        Assert.Null(state.DeltaBrokenTag);
        Assert.Null(state.DeltaBrokenSha);
        Assert.Equal(r.ExpectedTree(), DeltaRig.Tree(r.FilesOf(result.Staged!)));
    }

    [Fact]
    public async Task With_the_switch_off_a_delta_that_the_state_remembers_as_bad_changes_nothing_either()
    {
        using var r = new DeltaRig();
        r.Feed.DeltaEnabled = false;
        var check = await r.Found();
        Assert.True(r.Feed.Store.TryWrite(new UpdateState { DeltaBrokenTag = check.Validated!.Tag, DeltaBrokenSha = check.Validated.Delta!.ZipSha256 }));

        var result = await r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Null(r.State().LastDeltaSkip);
        Assert.Null(r.State().LastStageSource);
    }

    [Fact]
    public async Task With_the_switch_on_a_release_without_a_delta_says_None_and_stages_in_full()
    {
        using var rig = new StageRig();
        rig.Feed.DeltaEnabled = true;
        var (release, check) = await rig.Found();
        Assert.Null(check.Validated!.Delta);

        var result = await rig.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Equal(1, rig.ZipRequests(release));
        var state = rig.Feed.State();
        Assert.Equal("None", state.LastDeltaSkip);
        Assert.Equal("full", state.LastStageSource);
        Assert.Null(state.DeltaBrokenTag);
    }

    [Fact]
    public async Task A_release_without_a_delta_clears_an_old_detail_line()
    {
        using var rig = new StageRig();
        rig.Feed.DeltaEnabled = true;
        var (_, check) = await rig.Found();
        var before = rig.Feed.State();
        before.LastDeltaSkip = "Internal";
        before.LastDeltaSkipDetail = "an old line";
        Assert.True(rig.Feed.Store.TryWrite(before));

        var result = await rig.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Equal("None", rig.Feed.State().LastDeltaSkip);
        Assert.Null(rig.Feed.State().LastDeltaSkipDetail);
    }

    [Fact]
    public async Task A_delta_that_is_remembered_as_bad_is_not_asked_for_and_the_full_zip_is_the_stage()
    {
        using var r = new DeltaRig();
        var check = await r.Found();
        Assert.True(r.Feed.Store.TryWrite(new UpdateState { DeltaBrokenTag = check.Validated!.Tag, DeltaBrokenSha = check.Validated.Delta!.ZipSha256 }));

        var result = await r.Stage(check);

        r.AssertFellBack(result, "Broken", remembered: true);
        Assert.Equal(0, r.Requests(r.JsonUrl));
        Assert.Equal(0, r.Requests(r.DeltaZipUrl));
    }

    [Fact]
    public async Task A_stage_by_the_delta_after_one_that_fell_back_clears_the_skip_and_the_memory_of_nothing_else()
    {
        using var r = new DeltaRig();
        var check = await r.Found();
        r.Seams(open: _ => throw new IOException("the share went away"));
        r.AssertFellBack(await r.Stage(check), "Transient", remembered: false);
        r.Seams();
        r.Feed.Service().DiscardStage();

        var result = await r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Null(r.State().LastDeltaSkip);
        Assert.Equal("delta", r.State().LastStageSource);
        Assert.Equal(r.DeltaZip.Length, r.State().LastStageDeltaBytes);
    }

    [Theory]
    [InlineData("HttpError")]
    [InlineData("Cancelled")]
    [InlineData("RateLimited")]
    public async Task A_stage_that_does_not_succeed_leaves_the_last_record_of_how_a_stage_got_its_files_as_it_was(string ending)
    {
        // The last stage that WORKED was a full one because the release had no delta ("None"). This one meets a delta that cannot be used (Transient) and then its full zip fails, is cancelled or is told to wait:
        // the reason of the delta of THIS stage is not the reason the page may show for the files that are on disk.
        using var r = new DeltaRig();
        var check = await r.Found();
        var before = r.State();
        before.LastStageSource = "full";
        before.LastDeltaSkip = "None";
        before.LastDeltaSkipDetail = null;
        before.LastStageDeltaBytes = null;
        Assert.True(r.Feed.Store.TryWrite(before));
        r.Seams(open: _ => throw new IOException("the share went away"));
        using var cts = new CancellationTokenSource();
        switch (ending)
        {
            case "HttpError":
                r.Gh.Status(r.FullZipUrl, System.Net.HttpStatusCode.InternalServerError);
                break;
            case "Cancelled":
                r.Gh.OnRequest = seen =>
                {
                    if (seen.Url == r.FullZipUrl)
                    {
                        cts.Cancel();
                    }
                };
                break;
            default:
                r.Gh.Status(r.FullZipUrl, System.Net.HttpStatusCode.TooManyRequests);
                break;
        }

        var result = await r.Stage(check, ct: cts.Token);

        Assert.NotEqual(UpdateStageKind.Staged, result.Kind);
        var state = r.State();
        Assert.Equal("None", state.LastDeltaSkip);
        Assert.Equal("full", state.LastStageSource);
        Assert.Null(state.LastDeltaSkipDetail);
        Assert.Null(state.LastStageDeltaBytes);
    }

    [Fact]
    public async Task A_stage_that_succeeds_writes_the_source_the_size_and_the_reason_together()
    {
        using var r = new DeltaRig();
        var check = await r.Found();
        var before = r.State();
        before.LastStageSource = "full";
        before.LastDeltaSkip = "None";
        Assert.True(r.Feed.Store.TryWrite(before));
        r.Seams(open: _ => throw new IOException("the share went away"));

        var result = await r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Equal("Transient", r.State().LastDeltaSkip); // the new stage's reason replaces the old one
        Assert.Equal("full", r.State().LastStageSource);
    }

    [Fact]
    public async Task With_the_switch_off_a_record_left_by_a_stage_with_it_on_is_cleared_when_a_stage_succeeds()
    {
        using var r = new DeltaRig();
        r.Feed.DeltaEnabled = false;
        var check = await r.Found();
        var before = r.State();
        before.LastStageSource = "delta";
        before.LastStageDeltaBytes = 4096;
        before.LastDeltaSkip = "Internal";
        before.LastDeltaSkipDetail = "x";
        Assert.True(r.Feed.Store.TryWrite(before));

        var result = await r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        var state = r.State();
        Assert.Null(state.LastDeltaSkipDetail);
        Assert.Null(state.LastStageSource);
        Assert.Null(state.LastStageDeltaBytes);
        Assert.Null(state.LastDeltaSkip);
        var text = File.ReadAllText(r.Feed.Store.StatePath);
        Assert.DoesNotContain("LastStageSource", text, StringComparison.Ordinal);
        Assert.DoesNotContain("LastDeltaSkip", text, StringComparison.Ordinal); // also covers LastDeltaSkipDetail (same prefix)
        Assert.DoesNotContain("LastDeltaSkipDetail", text, StringComparison.Ordinal);
        Assert.DoesNotContain("LastStageDeltaBytes", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_switch_off_a_detail_left_alone_is_cleared_too()
    {
        // The condition must look at the detail on its own (the other three being null), not only ride along with the reason.
        using var r = new DeltaRig();
        r.Feed.DeltaEnabled = false;
        var check = await r.Found();
        var before = r.State();
        before.LastDeltaSkipDetail = "x";
        Assert.True(r.Feed.Store.TryWrite(before));

        var result = await r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Null(r.State().LastDeltaSkipDetail);
        Assert.DoesNotContain("LastDeltaSkipDetail", File.ReadAllText(r.Feed.Store.StatePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_switch_off_and_nothing_ever_recorded_the_state_file_gets_none_of_the_new_fields()
    {
        using var r = new DeltaRig();
        r.Feed.DeltaEnabled = false;
        var check = await r.Found();

        var result = await r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        var text = File.ReadAllText(r.Feed.Store.StatePath);
        Assert.DoesNotContain("LastStage", text, StringComparison.Ordinal);
        Assert.DoesNotContain("LastDeltaSkip", text, StringComparison.Ordinal);
        Assert.DoesNotContain("DeltaBroken", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_delta_stage_whose_state_cannot_be_written_afterwards_leaves_no_folder_and_no_record_of_the_stage()
    {
        // The first state has no stage, so no write is made in the middle of the stage: the first write is the one after it, and it fails (the temporary file of the write is held open).
        using var r = new DeltaRig();
        var check = await r.Found();
        var tmp = Path.Combine(r.Feed.StateFolder, UpdateStateStore.StateFileName + ".tmp");
        UpdateStageResult result;
        using (File.Create(tmp))
        {
            result = await r.Stage(check);
        }

        Assert.Equal(UpdateStageKind.Refused, result.Kind);
        Assert.Equal(UpdateRefusal.StateUnavailable, result.Reason);
        Assert.Equal(1, r.Requests(r.DeltaZipUrl)); // the delta path ran
        Assert.Equal(0, r.Requests(r.FullZipUrl));
        Assert.Null(r.State().Staged);
        Assert.Null(r.State().LastStageSource);
        Assert.Empty(r.S.CacheFolders());
    }

    // ---- 5h: what the update page may read of the stage diagnostics (UpdateState.ToStatus) ----

    [Fact]
    public void The_skip_reasons_the_page_knows_are_the_reasons_the_stage_can_write()
    {
        // UpdateService.StageAsync writes every DeltaReason as LastDeltaSkip except the two that end the stage before anything is written (the person's cancel and the rate limit).
        var written = Enum.GetNames<DeltaReason>().Where(n => n is not (nameof(DeltaReason.Cancelled) or nameof(DeltaReason.RateLimited)));

        Assert.Equal(written.Order(StringComparer.Ordinal), StageDiagnostics.SkipReasons.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_well_formed_delta_stage_and_a_well_formed_fallback_are_read()
    {
        var delta = new UpdateState { LastStageSource = "delta", LastStageDeltaBytes = 123456 }.ToStatus();
        Assert.Equal("delta", delta.LastStageSource);
        Assert.Equal(123456, delta.LastStageDeltaBytes);
        Assert.Null(delta.LastDeltaSkip);

        foreach (var reason in StageDiagnostics.SkipReasons)
        {
            var full = new UpdateState { LastStageSource = "full", LastDeltaSkip = reason, LastDeltaSkipDetail = "a line for the log" }.ToStatus();
            Assert.Equal("full", full.LastStageSource);
            Assert.Equal(reason, full.LastDeltaSkip);
            Assert.Null(full.LastStageDeltaBytes);
        }
    }

    [Theory]
    [InlineData("Cancelled")]
    [InlineData("RateLimited")]
    [InlineData("none")]
    [InlineData("Bogus")]
    [InlineData("")]
    public void A_skip_that_is_not_one_of_ours_is_not_passed_on(string reason)
    {
        var status = new UpdateState { LastStageSource = "full", LastDeltaSkip = reason }.ToStatus();

        Assert.Null(status.LastDeltaSkip);
    }

    [Theory]
    [InlineData("Delta")]
    [InlineData("zip")]
    [InlineData("")]
    public void A_source_that_is_not_one_of_ours_is_not_passed_on_and_takes_its_size_with_it(string source)
    {
        var status = new UpdateState { LastStageSource = source, LastStageDeltaBytes = 99 }.ToStatus();

        Assert.Null(status.LastStageSource);
        Assert.Null(status.LastStageDeltaBytes);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-5L)]
    public void A_size_that_is_not_a_size_is_not_passed_on(long bytes)
    {
        Assert.Null(new UpdateState { LastStageSource = "delta", LastStageDeltaBytes = bytes }.ToStatus().LastStageDeltaBytes);
    }

    [Fact]
    public void A_size_beside_a_full_stage_is_not_passed_on_and_the_log_detail_is_never_part_of_the_status()
    {
        Assert.Null(new UpdateState { LastStageSource = "full", LastStageDeltaBytes = 1000 }.ToStatus().LastStageDeltaBytes);
        Assert.DoesNotContain(typeof(UpdateStatus).GetProperties(), p => p.Name == nameof(UpdateState.LastDeltaSkipDetail));
    }

    [Fact]
    public void The_new_size_round_trips_and_a_state_from_before_has_none()
    {
        var store = Store();
        Assert.True(store.TryWrite(new UpdateState { LastStageSource = "delta", LastStageDeltaBytes = 4096 }));
        Assert.Equal(4096, store.Read().LastStageDeltaBytes);

        File.WriteAllText(store.StatePath, """{"LastStageSource":"delta"}""");
        Assert.Null(store.Read().LastStageDeltaBytes);
    }
}
