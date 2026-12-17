using System.Net;
using System.Net.Http.Headers;
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;
using PcMieru.Update.Staging;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Tests;

/// <summary>
/// WP5 5g, the stage side: <see cref="UpdateStager.RunDeltaAsync"/> (design 3.2 steps 1 to 9) and its use by <see cref="UpdateService.StageAsync"/>. Every test publishes a real small release with a real delta zip
/// against a real install folder and a fake GitHub (nothing real is asked), turns the switch on, and looks at what is staged, what is left on disk, what the state remembers and what was asked for. The names S11, S13,
/// S18, S23 and S24 are those of the design's tests (§4).
/// </summary>
[Collection(FeedCollection.Name)]
public sealed class StageDeltaTests : IDisposable
{
    private readonly DeltaRig _r = new();

    public void Dispose() => _r.Dispose();

    private static byte[] Flipped(byte[] bytes)
    {
        var copy = (byte[])bytes.Clone();
        copy[copy.Length / 2] ^= 0x01;
        return copy;
    }

    private static string Hex(byte[] bytes) => FakeRelease.Hex(bytes);

    private List<RawEntry> CarriedEntries() =>
        _r.Release.Bundle.Entries().Where(e => DeltaRig.Carried.Contains(e.Name[(_r.Release.Bundle.Root.Length + 1)..])).ToList();

    // ------------------------------------------------------------------------------------------------------------------------ the good case

    [Fact]
    public async Task A_delta_stage_is_the_tree_a_full_stage_makes_from_the_delta_and_the_install_and_nothing_else()
    {
        var check = await _r.Found();
        var installBefore = _r.InstallSnapshot();

        var result = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.False(result.Reused);
        var staged = result.Staged!;
        Assert.Equal(check.Validated!.Version.ToString(), staged.Version);
        Assert.Equal(check.Validated.Manifest.BuildId, staged.BuildId);
        Assert.Equal(check.Validated.Tag, staged.Tag);
        Assert.Equal(check.Validated.ManifestSha256, staged.ManifestSha256);
        Assert.StartsWith(_r.S.Cache, staged.Folder, StringComparison.OrdinalIgnoreCase);

        // asked for the descriptor and the delta zip, once each, and never for the full zip
        Assert.Equal(1, _r.Requests(_r.JsonUrl));
        Assert.Equal(1, _r.Requests(_r.DeltaZipUrl));
        Assert.Equal(0, _r.Requests(_r.FullZipUrl));

        // what is in the stage folder: the two small files and files\ (no zip, no .part), the same as the full stage leaves
        Assert.Equal(
            new[] { StageLayout.FilesFolderName, StageLayout.HashListFileName, StageLayout.ManifestFileName }.Order(StringComparer.Ordinal),
            Directory.GetFileSystemEntries(staged.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(check.Validated.HashListBytes, File.ReadAllBytes(Path.Combine(staged.Folder, StageLayout.HashListFileName)));
        Assert.Equal(check.Validated.ManifestBytes, File.ReadAllBytes(Path.Combine(staged.Folder, StageLayout.ManifestFileName)));
        var deltaTree = DeltaRig.Tree(_r.FilesOf(staged));
        Assert.Equal(_r.ExpectedTree(), deltaTree);

        // I7: nothing in the install was written (names, lengths, hashes and write times are what they were)
        Assert.Equal(installBefore, _r.InstallSnapshot());

        var state = _r.State();
        Assert.Equal(staged, state.Staged);
        Assert.Equal("delta", state.LastStageSource);
        Assert.Equal(_r.DeltaZip.Length, state.LastStageDeltaBytes); // the size the page says it downloaded (5h)
        Assert.Null(state.LastDeltaSkip);
        Assert.Null(state.DeltaBrokenTag);
        Assert.Null(state.StageRefusedTag);
        Assert.Empty(_r.LogLines);

        // the full stage of the same release: the same tree, the same small files, the same StagedUpdate but for the folder
        _r.Feed.DeltaEnabled = false;
        _r.Feed.Service().DiscardStage();
        var full = await _r.Stage(check);
        Assert.Equal(UpdateStageKind.Staged, full.Kind);
        Assert.Equal(deltaTree, DeltaRig.Tree(_r.FilesOf(full.Staged!)));
        Assert.Equal(staged with { Folder = full.Staged!.Folder }, full.Staged);
        Assert.Equal(1, _r.Requests(_r.FullZipUrl));
    }

    [Fact]
    public async Task A_stage_that_is_already_here_and_whole_is_reused_and_nothing_more_is_asked_for()
    {
        var check = await _r.Found();
        var first = await _r.Stage(check);
        Assert.Equal(UpdateStageKind.Staged, first.Kind);
        var asked = _r.Gh.Count;

        var second = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, second.Kind);
        Assert.True(second.Reused);
        Assert.Equal(first.Staged, second.Staged);
        Assert.Equal(asked, _r.Gh.Count);
        Assert.Equal("delta", _r.State().LastStageSource);
        Assert.Equal(_r.DeltaZip.Length, _r.State().LastStageDeltaBytes);
    }

    [Fact]
    public async Task The_delta_reports_its_own_progress_as_the_delta_and_the_copy_of_the_unchanged_files_as_verifying()
    {
        var check = await _r.Found();
        var progress = new RecordingProgress<StageProgress>();

        await _r.Stage(check, progress);

        var seen = progress.Seen;
        var zip = _r.DeltaZip.Length;
        Assert.All(seen, p => Assert.Equal(StageSource.Delta, p.Source));
        Assert.Equal(new StageProgress(StagePhase.Downloading, 0, zip, StageSource.Delta), seen[0]);
        var firstVerifying = seen.ToList().FindIndex(p => p.Phase == StagePhase.Verifying);
        Assert.True(firstVerifying > 0);
        Assert.All(seen.Take(firstVerifying), p => Assert.Equal(StagePhase.Downloading, p.Phase));
        Assert.All(seen.Skip(firstVerifying), p => Assert.Equal(StagePhase.Verifying, p.Phase));
        Assert.Equal(seen.Take(firstVerifying).Select(p => p.Bytes).Order(), seen.Take(firstVerifying).Select(p => p.Bytes));
        Assert.Equal(zip, seen[firstVerifying - 1].Bytes);
        Assert.Equal(new StageProgress(StagePhase.Verifying, zip, zip, StageSource.Delta), seen[firstVerifying]);

        // then the copy: from 0 to the bytes of the files that are not in the delta, never down
        Assert.NotEqual(zip, _r.CopyTotal);
        var copy = seen.Skip(firstVerifying + 1).ToList();
        Assert.Equal(new StageProgress(StagePhase.Verifying, 0, _r.CopyTotal, StageSource.Delta), copy[0]);
        Assert.Equal(new StageProgress(StagePhase.Verifying, _r.CopyTotal, _r.CopyTotal, StageSource.Delta), copy[^1]);
        Assert.Equal(copy.Select(p => p.Bytes).Order(), copy.Select(p => p.Bytes));
    }

    [Fact]
    public async Task After_a_fallback_the_progress_of_the_full_zip_starts_again_from_zero_and_says_Full()
    {
        var check = await _r.Found();
        _r.Gh.Bytes(_r.DeltaZipUrl, Flipped(_r.DeltaZip));
        var progress = new RecordingProgress<StageProgress>();

        var result = await _r.Stage(check, progress);

        _r.AssertFellBack(result, "Broken", remembered: true);
        var seen = progress.Seen;
        var firstFull = seen.ToList().FindIndex(p => p.Source == StageSource.Full);
        Assert.True(firstFull > 0);
        Assert.All(seen.Take(firstFull), p => Assert.Equal(StageSource.Delta, p.Source));
        Assert.All(seen.Skip(firstFull), p => Assert.Equal(StageSource.Full, p.Source));
        Assert.Equal(new StageProgress(StagePhase.Downloading, 0, check.Validated!.ZipDeclaredBytes), seen[firstFull]);
        Assert.Equal(StagePhase.Verifying, seen[^1].Phase);
    }

    // ----------------------------------------------------------------------------------------------------------------------------------- S11

    [Theory]
    [InlineData("descriptor-404", "Transient", false)]
    [InlineData("nothing-installed", "NotApplicable", false)]
    [InlineData("descriptor-not-the-named", "Broken", true)]
    [InlineData("plan-the-install-differs", "NotApplicable", false)]
    [InlineData("zip-500", "Transient", false)]
    [InlineData("zip-bad-hash", "Broken", true)]
    [InlineData("zip-container", "Broken", true)]
    [InlineData("copy-io", "Transient", false)]
    [InlineData("copy-source-differs", "NotApplicable", false)]
    [InlineData("composed-tree", "Internal", false)]
    public async Task S11_a_delta_that_fails_in_any_step_refuses_nothing_and_the_full_stage_runs_and_succeeds(string step, string skip, bool remembered)
    {
        IProgress<StageProgress>? progress = null;
        switch (step)
        {
            case "zip-container":
                var (body, records) = ZipSurgery.Split(_r.DeltaZip);
                records[1] = ZipSurgery.WithComment(records[1], [(byte)'x']);
                _r.DeltaZip = ZipSurgery.Join(body, records);
                break;
            case "nothing-installed":
                File.Delete(_r.PathOf(BundleFormat.InnerManifestName));
                break;
            case "plan-the-install-differs":
                _r.Base.Files["LICENSE"] = System.Text.Encoding.ASCII.GetBytes("another license");
                _r.Put(BundleFormat.InnerManifestName, _r.Base.InnerBytes());
                break;
        }

        var check = await _r.Found();
        switch (step)
        {
            case "descriptor-404":
                _r.Gh.Status(_r.JsonUrl, HttpStatusCode.NotFound);
                break;
            case "descriptor-not-the-named":
                _r.Gh.Bytes(_r.JsonUrl, Flipped(_r.Descriptor));
                break;
            case "zip-500":
                _r.Gh.Status(_r.DeltaZipUrl, HttpStatusCode.InternalServerError);
                break;
            case "zip-bad-hash":
                _r.Gh.Bytes(_r.DeltaZipUrl, Flipped(_r.DeltaZip));
                break;
            case "copy-io":
                _r.Seams(open: _ => throw new IOException("the share went away"));
                break;
            case "copy-source-differs":
                _r.Put("LICENSE", System.Text.Encoding.ASCII.GetBytes(new string('x', _r.Base.Files["LICENSE"].Length)));
                break;
            case "composed-tree":
                progress = new ProgressHook(
                    p => p.Source == StageSource.Delta && p.Phase == StagePhase.Verifying && p.Bytes == 0 && p.Total == _r.CopyTotal,
                    () => File.WriteAllText(Path.Combine(_r.S.CacheFolders().Single(), StageLayout.FilesFolderName, "extra.txt"), "not in the release"));
                break;
        }

        var result = await _r.Stage(check, progress);

        _r.AssertFellBack(result, skip, remembered);
        Assert.Equal(step == "composed-tree" ? 1 : 0, _r.LogLines.Count); // only our own failure is logged
        if (remembered)
        {
            Assert.Equal(check.Validated!.Tag, _r.State().DeltaBrokenTag);
            Assert.Equal(check.Validated.Delta!.ZipSha256, _r.State().DeltaBrokenSha);
        }
    }

    [Fact]
    public async Task S11_a_delta_judged_broken_is_remembered_even_when_the_full_stage_then_ends_with_an_unexpected_exception()
    {
        var check = await _r.Found();
        _r.Gh.Bytes(_r.DeltaZipUrl, Flipped(_r.DeltaZip));
        _r.S.Inspector.Answer = _ => _r.Requests(_r.FullZipUrl) > 0 ? throw new InvalidOperationException("the signature checker broke") : SignatureInfo.Unsigned;

        var thrown = await Record.ExceptionAsync(() => _r.Stage(check));

        Assert.IsType<InvalidOperationException>(thrown); // nobody catches it: that is the case, and it is not turned into a refusal
        var state = _r.State();
        Assert.Equal(check.Validated!.Tag, state.DeltaBrokenTag);
        Assert.Equal(check.Validated.Delta!.ZipSha256, state.DeltaBrokenSha);
        Assert.Null(state.Staged);
        Assert.Empty(_r.S.CacheFolders());
    }

    [Fact]
    public async Task S11_not_enough_room_for_the_delta_is_NoSpace_and_neither_zip_is_asked_for()
    {
        var check = await _r.Found();
        _r.Feed.Disk = new FakeDisk(1024);

        var result = await _r.Stage(check);

        // the full path needs more room than the delta: it is refused for the same reason, and that is not held against the release
        Assert.Equal(UpdateStageKind.Refused, result.Kind);
        Assert.Equal(UpdateRefusal.StageFailed, result.Reason);
        var state = _r.State();
        Assert.Null(state.LastDeltaSkip); // a stage that did not succeed leaves the record of the last one as it was (nothing was recorded before)
        Assert.Null(state.DeltaBrokenTag);
        Assert.Null(state.StageRefusedTag);
        Assert.Equal(1, _r.Requests(_r.JsonUrl));
        Assert.Equal(0, _r.Requests(_r.DeltaZipUrl));
        Assert.Equal(0, _r.Requests(_r.FullZipUrl));
        Assert.Empty(_r.S.CacheFolders());
    }

    [Fact]
    public async Task S11_a_signature_the_full_path_refuses_too_is_the_full_paths_refusal_and_not_the_deltas()
    {
        var check = await _r.Found();
        _r.S.Inspector.Answer = name => name == "System.Runtime.dll" ? new SignatureInfo(SignatureKind.Invalid, null) : SignatureInfo.Unsigned;

        var result = await _r.Stage(check);

        // the delta does not judge (I6): it says Internal (a tree that is the release's byte for byte was refused), the full zip is downloaded and is the judge
        Assert.Equal(UpdateStageKind.Refused, result.Kind);
        Assert.Equal(UpdateRefusal.SignatureInvalid, result.Reason);
        var state = _r.State();
        Assert.Null(state.LastDeltaSkip); // as above: the reason of a stage that was refused is not the record of how files got on disk
        Assert.Null(state.DeltaBrokenTag);
        Assert.Equal(1, _r.Requests(_r.FullZipUrl));
        Assert.Single(_r.LogLines);
        Assert.Contains("signature", _r.LogLines[0]);
        Assert.Empty(_r.S.CacheFolders());
    }

    // ----------------------------------------------------------------------------------------------------------------------------------- S13

    [Theory]
    [InlineData("descriptor")]
    [InlineData("space")]
    [InlineData("download")]
    [InlineData("extract")]
    [InlineData("copy-start")]
    [InlineData("copy-end")]
    [InlineData("signatures")]
    public async Task S13_a_cancel_in_any_step_is_Cancelled_and_there_is_no_second_run(string step)
    {
        using var cts = new CancellationTokenSource();
        var check = await _r.Found();
        Assert.NotEqual(_r.DeltaZip.Length, _r.CopyTotal); // the two Verifying reports below are told apart by their totals
        IProgress<StageProgress>? progress = null;
        switch (step)
        {
            case "descriptor":
                _r.Gh.Handle(_r.JsonUrl, async ct =>
                {
                    cts.Cancel();
                    await Task.Delay(Timeout.Infinite, ct);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                });
                break;
            case "space":
                _r.Feed.Disk = new HookDisk(cts.Cancel);
                break;
            case "download":
                var body = new PiecesStream(new ManualTimeProvider(), TimeSpan.Zero, pieces: 1, pieceSize: 50, hang: true);
                _r.Gh.Respond(_r.DeltaZipUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
                _ = body.Stalled.Task.ContinueWith(_ => cts.Cancel(), TaskScheduler.Default);
                break;
            case "extract":
                progress = new ProgressHook(p => p.Source == StageSource.Delta && p.Phase == StagePhase.Verifying && p.Bytes == p.Total && p.Total == _r.DeltaZip.Length, cts.Cancel);
                break;
            case "copy-start":
                progress = new ProgressHook(p => p.Source == StageSource.Delta && p.Phase == StagePhase.Verifying && p.Bytes == 0 && p.Total == _r.CopyTotal, cts.Cancel);
                break;
            case "copy-end":
                progress = new ProgressHook(p => p.Source == StageSource.Delta && p.Phase == StagePhase.Verifying && p.Bytes == p.Total && p.Total == _r.CopyTotal, cts.Cancel);
                break;
            case "signatures":
                _r.S.Inspector.Answer = _ =>
                {
                    cts.Cancel();
                    return SignatureInfo.Unsigned;
                };
                break;
        }

        var result = await _r.Stage(check, progress, cts.Token);

        Assert.Equal(UpdateStageKind.Cancelled, result.Kind);
        Assert.Equal(0, _r.Requests(_r.FullZipUrl)); // no second run: the person said stop
        Assert.True(_r.Requests(_r.JsonUrl) <= 1 && _r.Requests(_r.DeltaZipUrl) <= 1);
        Assert.Empty(_r.S.CacheFolders());
        var state = _r.State();
        Assert.Null(state.Staged);
        Assert.Equal(check.Validated!.Tag, state.UserCancelled?.Tag);
        Assert.Null(state.StageRefusedTag);
        Assert.Null(state.DeltaBrokenTag);
        Assert.Null(state.LastDeltaSkip); // a cancel is not a reason the delta was skipped
        Assert.Empty(_r.LogLines);
    }

    [Theory]
    [InlineData("descriptor")]
    [InlineData("zip")]
    public async Task A_rate_limit_on_the_delta_ends_the_stage_as_it_does_on_the_full_zip_with_no_second_download(string which)
    {
        var check = await _r.Found();
        _r.Gh.Status(which == "zip" ? _r.DeltaZipUrl : _r.JsonUrl, HttpStatusCode.TooManyRequests, r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(2)));

        var result = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Refused, result.Kind);
        Assert.Equal(UpdateRefusal.HttpError, result.Reason);
        Assert.Equal(0, _r.Requests(_r.FullZipUrl));
        Assert.Empty(_r.S.CacheFolders());
        var state = _r.State();
        Assert.NotNull(state.BackoffUntilUtc);
        Assert.Null(state.StageRefusedTag);
        Assert.Null(state.DeltaBrokenTag);
        Assert.Null(state.LastDeltaSkip);
    }

    // ----------------------------------------------------------------------------------------------------------------------------------- S18

    [Fact]
    public async Task S18_an_IOException_in_the_copy_is_not_remembered_and_the_next_attempt_plans_again()
    {
        var check = await _r.Found();
        _r.Seams(open: _ => throw new IOException("the share went away"));

        var first = await _r.Stage(check);

        _r.AssertFellBack(first, "Transient", remembered: false);
        Assert.Equal(1, _r.Requests(_r.JsonUrl));

        _r.Seams();
        _r.Feed.Service().DiscardStage();
        var second = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, second.Kind);
        Assert.False(second.Reused);
        Assert.Equal(2, _r.Requests(_r.JsonUrl)); // it planned again: the descriptor was asked for again
        Assert.Equal(2, _r.Requests(_r.DeltaZipUrl));
        Assert.Equal(1, _r.Requests(_r.FullZipUrl));
        var state = _r.State();
        Assert.Equal("delta", state.LastStageSource);
        Assert.Null(state.LastDeltaSkip);
        Assert.Null(state.DeltaBrokenTag);
        Assert.Equal(_r.ExpectedTree(), DeltaRig.Tree(_r.FilesOf(second.Staged!)));
    }

    [Fact]
    public async Task S18_an_installed_file_that_is_not_the_recorded_one_is_not_remembered_and_the_next_attempt_plans_again()
    {
        var check = await _r.Found();
        var license = _r.Base.Files["LICENSE"];
        _r.Put("LICENSE", System.Text.Encoding.ASCII.GetBytes(new string('x', license.Length))); // the same length, another hash

        var first = await _r.Stage(check);

        _r.AssertFellBack(first, "NotApplicable", remembered: false);

        _r.Put("LICENSE", license);
        _r.Feed.Service().DiscardStage();
        var second = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, second.Kind);
        Assert.Equal(2, _r.Requests(_r.JsonUrl));
        var state = _r.State();
        Assert.Equal("delta", state.LastStageSource);
        Assert.Null(state.DeltaBrokenTag);
        Assert.Equal(_r.ExpectedTree(), DeltaRig.Tree(_r.FilesOf(second.Staged!)));
    }

    // ----------------------------------------------------------------------------------------------------------------------------------- S23

    [Fact]
    public async Task S23a_a_delta_download_that_gets_no_byte_for_sixty_seconds_is_Transient()
    {
        var clock = new ManualTimeProvider();
        _r.Feed.TransportClock = clock;
        var check = await _r.Found();
        var body = new PiecesStream(clock, TimeSpan.Zero, pieces: 1, pieceSize: 50, hang: true);
        _r.Gh.Respond(_r.DeltaZipUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });

        var task = _r.Stage(check);
        await body.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(task.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(2));
        var result = await task.WaitAsync(TimeSpan.FromSeconds(30));

        _r.AssertFellBack(result, "Transient", remembered: false);
    }

    [Fact]
    public async Task S23b_a_connection_dropped_in_the_middle_of_the_delta_zip_is_Transient()
    {
        var check = await _r.Found();
        _r.Gh.Respond(_r.DeltaZipUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new DropStream(_r.DeltaZip, _r.DeltaZip.Length / 2)) });

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Transient", remembered: false);
    }

    [Fact]
    public async Task S23c_a_delta_zip_that_is_shorter_than_declared_and_is_the_right_beginning_is_Transient_not_Broken()
    {
        var check = await _r.Found();
        _r.Gh.Bytes(_r.DeltaZipUrl, _r.DeltaZip[..^5]);

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Transient", remembered: false);
    }

    [Fact]
    public async Task S23d_a_delta_zip_of_the_declared_length_with_one_byte_changed_is_Broken_and_the_next_attempt_goes_straight_to_full()
    {
        var check = await _r.Found();
        var good = _r.DeltaZip;
        _r.Gh.Bytes(_r.DeltaZipUrl, Flipped(good));

        var first = await _r.Stage(check);

        _r.AssertFellBack(first, "Broken", remembered: true);
        var state = _r.State();
        Assert.Equal(check.Validated!.Tag, state.DeltaBrokenTag);
        Assert.Equal(Hex(good), state.DeltaBrokenSha);
        Assert.Equal(1, _r.Requests(_r.JsonUrl));
        Assert.Equal(1, _r.Requests(_r.DeltaZipUrl));

        // the route is fine now, but the delta of this release is remembered as bad: no request for it, the full zip at once
        _r.Gh.Bytes(_r.DeltaZipUrl, good);
        _r.Feed.Service().DiscardStage();
        var second = await _r.Stage(check);

        _r.AssertFellBack(second, "Broken", remembered: true, fullRequests: 2);
        Assert.Equal(1, _r.Requests(_r.JsonUrl));
        Assert.Equal(1, _r.Requests(_r.DeltaZipUrl));

        // another delta zip under the same tag (another SHA256.txt) is not the one that was bad: it is tried
        _r.DeltaZip = TestBundle.WriteStored(CarriedEntries());
        Assert.NotEqual(Hex(good), Hex(_r.DeltaZip));
        var again = await _r.Found();
        _r.Feed.Service().DiscardStage();
        var third = await _r.Stage(again);

        Assert.Equal(UpdateStageKind.Staged, third.Kind);
        Assert.Equal("delta", _r.State().LastStageSource);
        Assert.Equal(2, _r.Requests(_r.JsonUrl));
        Assert.Equal(_r.ExpectedTree(), DeltaRig.Tree(_r.FilesOf(third.Staged!)));
    }

    // The two tests below are the hash checks on their own. A flipped byte is also caught later (the entry hashes, the descriptor's judgement), so what only the hash can tell is a file that is whole, parses and
    // unpacks, and is not the one that was named. The control of each is the same bytes, named: the delta is used.
    private static byte[] WithTime(byte[] zip, byte low)
    {
        var copy = (byte[])zip.Clone();
        copy[10] = low; // the modification time of the first local header: no entry hash, no length, no name is affected
        return copy;
    }

    [Fact]
    public async Task A_delta_zip_that_differs_only_in_a_modification_time_unpacks_when_it_is_the_named_one()
    {
        _r.DeltaZip = WithTime(_r.DeltaZip, (byte)(_r.DeltaZip[10] ^ 0x01));
        var check = await _r.Found();

        var result = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Equal("delta", _r.State().LastStageSource);
        Assert.Equal(_r.ExpectedTree(), DeltaRig.Tree(_r.FilesOf(result.Staged!)));
    }

    [Fact]
    public async Task S23d_a_delta_zip_that_would_unpack_whole_but_is_not_the_one_SHA256_txt_names_is_Broken_by_its_hash_alone()
    {
        var check = await _r.Found();
        _r.Gh.Bytes(_r.DeltaZipUrl, WithTime(_r.DeltaZip, (byte)(_r.DeltaZip[10] ^ 0x01)));

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Broken", remembered: true);
        Assert.Equal(Hex(_r.DeltaZip), _r.State().DeltaBrokenSha);
    }

    [Fact]
    public async Task A_descriptor_that_differs_only_in_trailing_white_space_is_used_when_it_is_the_named_one()
    {
        _r.Descriptor = [.. _r.Descriptor, (byte)' '];
        var check = await _r.Found();

        var result = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Equal("delta", _r.State().LastStageSource);
    }

    [Fact]
    public async Task S23d_a_descriptor_that_would_parse_but_is_not_the_one_SHA256_txt_names_is_Broken_by_its_hash_alone()
    {
        _r.Descriptor = [.. _r.Descriptor, (byte)'\n'];
        var check = await _r.Found();
        _r.Gh.Bytes(_r.JsonUrl, [.. _r.Descriptor[..^1], (byte)' ']);

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Broken", remembered: true);
        Assert.Equal(0, _r.Requests(_r.DeltaZipUrl)); // refused before the zip is asked for
    }

    [Fact]
    public async Task S23e_a_descriptor_that_is_cut_short_is_Transient_not_Broken()
    {
        var check = await _r.Found();
        _r.Gh.Bytes(_r.JsonUrl, _r.Descriptor[..^4]);

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Transient", remembered: false);
        Assert.Equal(0, _r.Requests(_r.DeltaZipUrl)); // nothing large was downloaded
    }

    [Theory]
    [InlineData("container")]
    [InlineData("subset-lacks-an-entry")]
    [InlineData("subset-has-another-entry")]
    [InlineData("entry-hash")]
    [InlineData("descriptor-is-not-the-releases")]
    public async Task S23f_a_delta_that_is_proven_bad_in_its_own_bytes_is_Broken_and_remembered(string fault)
    {
        switch (fault)
        {
            case "container":
                var (body, records) = ZipSurgery.Split(_r.DeltaZip);
                records[1] = ZipSurgery.WithComment(records[1], [(byte)'x']);
                _r.DeltaZip = ZipSurgery.Join(body, records);
                break;
            case "subset-lacks-an-entry":
                _r.DeltaZip = _r.ZipOf(DeltaRig.Carried.Where(n => n != "NOTICE.txt"));
                break;
            case "subset-has-another-entry":
                _r.DeltaZip = _r.ZipOf([.. DeltaRig.Carried, "LICENSE"]);
                break;
            case "entry-hash":
                var entries = CarriedEntries();
                var entry = entries.First(e => e.Name.EndsWith("/System.Runtime.dll", StringComparison.Ordinal));
                entry.Data = Flipped(entry.Data);
                _r.DeltaZip = TestBundle.Write(entries);
                break;
            case "descriptor-is-not-the-releases":
                _r.Descriptor = _r.DescriptorOf(DeltaRig.Carried, new string('1', 64));
                break;
        }

        var check = await _r.Found();

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Broken", remembered: true);
        Assert.Equal(check.Validated!.Delta!.ZipSha256, _r.State().DeltaBrokenSha);
    }

    // ---------------------------------------------------------------------------------------------------------- S23 g and h, on the stager itself

    private async Task<(DeltaRun Run, string Tx)> RunDelta(UpdateCheck check, string? tx = null, IDiskSpace? disk = null, bool installed = true)
    {
        tx ??= TxPaths.NewTx();
        using var http = new UpdateHttp("0.4.0", _r.Gh, clock: _r.Feed.Clock);
        var stager = new UpdateStager(http, _r.S.Inspector, Limits.Default, disk ?? _r.S.Disk, _r.Feed.DeltaSeams);
        var record = installed ? RunnerHandOff.CurrentRecord(new TxPaths(_r.Install)) : null;
        Assert.Equal(installed, record is not null);
        var run = await stager.RunDeltaAsync(check.Validated!, _r.Feed.StateFolder, _r.Feed.StateFolder, _r.Install, record, tx, CancellationToken.None);
        return (run, tx);
    }

    [Fact]
    public async Task S23g_a_zip_entry_whose_target_leaves_files_is_a_containment_failure_and_is_Broken_not_Transient()
    {
        var check = await _r.Found();
        var outside = Path.Combine(_r.Feed.Temp, "outside");
        // a rooted name is the way out that reaches the containment check: Path.Combine takes it as it is, the stage's root is not its prefix. (A ".." name would not do here: the stage root is an extended-length path, where the OS does not fold "..")
        _r.Seams(extract: name => Path.Combine(outside, name));

        var (run, _) = await RunDelta(check);

        Assert.Equal(DeltaReason.Broken, run.Reason);
        Assert.Null(run.Staged);
        Assert.Contains("outside the stage", run.Detail);
        Assert.False(Directory.Exists(outside));
        Assert.Empty(_r.S.CacheFolders());
        Assert.Empty(_r.LogLines);
    }

    [Fact]
    public async Task S23g_an_IOException_from_CreateNew_on_a_file_that_is_there_is_Transient_not_Broken()
    {
        var check = await _r.Found();
        var tx = TxPaths.NewTx();
        var files = Path.Combine(_r.S.Cache, tx, StageLayout.FilesFolderName);
        Directory.CreateDirectory(files);
        File.WriteAllText(Path.Combine(files, "NOTICE.txt"), "in the way of CreateNew");

        var (run, _) = await RunDelta(check, tx);

        Assert.Equal(DeltaReason.Transient, run.Reason);
        Assert.Contains("IOException", run.Detail);
        Assert.Equal(1, _r.Requests(_r.DeltaZipUrl));
        Assert.Empty(_r.S.CacheFolders()); // the whole folder of the failed run is gone
    }

    [Fact]
    public async Task S23h_the_two_are_told_apart_by_the_type_and_not_by_the_wording_of_a_message()
    {
        var check = await _r.Found();

        // the same stage, two failures that are told apart by what was thrown (a StageContainmentException, an IOException from CreateNew), not by the words of a message
        _r.Seams(extract: name => Path.Combine(_r.Feed.Temp, "outside", name));
        Assert.Equal(DeltaReason.Broken, (await RunDelta(check)).Run.Reason);

        var tx = TxPaths.NewTx();
        _r.Seams();
        Directory.CreateDirectory(Path.Combine(_r.S.Cache, tx, StageLayout.FilesFolderName));
        File.WriteAllText(Path.Combine(_r.S.Cache, tx, StageLayout.FilesFolderName, "NOTICE.txt"), "in the way");
        Assert.Equal(DeltaReason.Transient, (await RunDelta(check, tx)).Run.Reason);
    }

    [Fact]
    public async Task A_file_that_is_in_the_way_of_the_small_files_is_Transient_and_the_zip_is_not_asked_for()
    {
        var check = await _r.Found();
        var tx = TxPaths.NewTx();
        Directory.CreateDirectory(Path.Combine(_r.S.Cache, tx));
        File.WriteAllText(Path.Combine(_r.S.Cache, tx, StageLayout.HashListFileName), "in the way");

        var (run, _) = await RunDelta(check, tx);

        Assert.Equal(DeltaReason.Transient, run.Reason);
        Assert.Equal(0, _r.Requests(_r.DeltaZipUrl));
        Assert.Empty(_r.S.CacheFolders());
    }

    [Fact]
    public async Task Nothing_installed_is_NotApplicable_before_anything_is_asked_for()
    {
        var check = await _r.Found();
        var asked = _r.Gh.Count;

        var (run, _) = await RunDelta(check, installed: false);

        Assert.Equal(DeltaReason.NotApplicable, run.Reason);
        Assert.Equal(asked, _r.Gh.Count);
        Assert.Empty(_r.S.CacheFolders());
    }

    [Fact]
    public async Task Not_enough_room_is_NoSpace_before_the_zip_is_asked_for_and_leaves_nothing()
    {
        var check = await _r.Found();

        var (run, _) = await RunDelta(check, disk: new FakeDisk(1024));

        Assert.Equal(DeltaReason.NoSpace, run.Reason);
        Assert.Equal(1, _r.Requests(_r.JsonUrl));
        Assert.Equal(0, _r.Requests(_r.DeltaZipUrl));
        Assert.Empty(_r.S.CacheFolders());
        Assert.Empty(_r.LogLines);
    }

    [Fact]
    public async Task Room_for_the_delta_alone_is_not_enough_it_needs_the_whole_unpacked_release_and_the_margin()
    {
        var check = await _r.Found();
        var release = check.Validated!;
        var need = release.Delta!.ZipDeclaredBytes + release.Manifest.Files.Sum(f => f.Bytes) + UpdateStager.SpaceMargin;

        Assert.Equal(DeltaReason.NoSpace, (await RunDelta(check, disk: new FakeDisk(need - 1))).Run.Reason);
        var (run, _) = await RunDelta(check, disk: new FakeDisk(need));

        Assert.Equal(DeltaReason.None, run.Reason);
        Assert.NotNull(run.Staged);
    }

    // ----------------------------------------------------------------------------------------------------------------------------------- S24

    [Fact]
    public async Task S24_a_copy_destination_outside_the_stage_is_Internal_is_logged_and_the_full_stage_runs()
    {
        var check = await _r.Found();
        var outside = Path.Combine(_r.Feed.Temp, "outside");
        _r.Seams(destination: name => Path.Combine(outside, name));

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Internal", remembered: false);
        Assert.False(Directory.Exists(outside)); // nothing was written there
        Assert.Single(_r.LogLines);
        Assert.Contains("internal problem", _r.LogLines[0]);
        Assert.Contains("outside the stage", _r.LogLines[0]);
    }

    [Fact]
    public async Task S24_the_stager_names_the_reason_Internal_and_not_Broken_for_the_destination()
    {
        var check = await _r.Found();
        _r.Seams(destination: name => Path.Combine(_r.Feed.Temp, "outside", name));

        var (run, _) = await RunDelta(check);

        Assert.Equal(DeltaReason.Internal, run.Reason);
        Assert.Empty(_r.S.CacheFolders());
    }

    [Fact]
    public async Task A_log_that_throws_does_not_change_the_answer()
    {
        var check = await _r.Found();
        _r.Feed.DeltaSeams = new DeltaSeams
        {
            Log = _ => throw new IOException("no log"),
            DestinationOf = name => Path.Combine(_r.Feed.Temp, "outside", name),
        };

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Internal", remembered: false);
    }
}
