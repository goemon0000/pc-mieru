using System.Buffers.Binary;
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;
using PcMieru.Update.Staging;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Tests;

/// <summary>
/// WP5 5g, after the review of the stage side: what the file system did while the local delta zip was read is not the delta's fault (I9), a corrupt deflate body of bytes whose hash was right is, an
/// Internal failure leaves a line in state.json, the guards of the stager cannot throw out of an attempt, a cancel after a failed delta is a cancel, and the checks the first tests left unmutated.
/// </summary>
[Collection(FeedCollection.Name)]
public sealed class StageDeltaReviewTests : IDisposable
{
    private readonly DeltaRig _r = new();

    public void Dispose() => _r.Dispose();

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private async Task<(DeltaRun Run, string Tx)> RunDelta(UpdateCheck check, ValidatedRelease? release = null, string? tx = null, CancellationToken ct = default, string? install = null)
    {
        tx ??= TxPaths.NewTx();
        using var http = new UpdateHttp("0.4.0", _r.Gh, clock: _r.Feed.Clock);
        var stager = new UpdateStager(http, _r.S.Inspector, Limits.Default, _r.S.Disk, _r.Feed.DeltaSeams);
        var record = RunnerHandOff.CurrentRecord(new TxPaths(_r.Install));
        var run = await stager.RunDeltaAsync(release ?? check.Validated!, _r.Feed.StateFolder, _r.Feed.StateFolder, install ?? _r.Install, record, tx, ct);
        return (run, tx);
    }

    /// <summary>The release as the check made it, with what a test changes.</summary>
    private static ValidatedRelease Copy(ValidatedRelease r, ValidatedDelta? delta = null, AppVersion? version = null, byte[]? hashList = null, byte[]? manifest = null) => new()
    {
        Tag = r.Tag,
        Version = version ?? r.Version,
        ZipUrl = r.ZipUrl,
        ZipSha256 = r.ZipSha256,
        ZipDeclaredBytes = r.ZipDeclaredBytes,
        ZipApiDigest = r.ZipApiDigest,
        HashListBytes = hashList ?? r.HashListBytes,
        HashListSha256 = r.HashListSha256,
        ManifestBytes = manifest ?? r.ManifestBytes,
        ManifestSha256 = r.ManifestSha256,
        Manifest = r.Manifest,
        Delta = delta ?? r.Delta,
        DeltaSkip = r.DeltaSkip,
    };

    // ------------------------------------------------------------------------------------------------------------------ I9: the disk, not the delta

    private (Func<long, bool> Fails, int Partial) Place(string where)
    {
        var body = ZipSurgery.Split(_r.DeltaZip).Body.Length;
        return where == "directory" ? (pos => pos >= body, 0) : (pos => pos < body, 10);
    }

    [Theory]
    [InlineData("directory", "io")]
    [InlineData("directory", "denied")]
    [InlineData("header", "io")]
    [InlineData("header", "denied")]
    public async Task A_failure_of_the_file_system_while_the_local_zip_is_read_is_Transient_whatever_the_bundle_code_makes_of_it(string where, string kind)
    {
        // The bundle code turns an IOException from the central directory or a local header into a fault of the zip (NotZip); the stager must not believe it.
        var check = await _r.Found();
        var (fails, partial) = Place(where);
        Func<Exception> failure = kind == "io" ? () => new IOException("the disk failed") : () => new UnauthorizedAccessException("denied");
        var stream = (FaultStream?)null;
        _r.Seams(openZip: path => stream = new FaultStream(OpenRead(path), fails, failure, partial));

        var (run, _) = await RunDelta(check);

        Assert.Equal(DeltaReason.Transient, run.Reason);
        Assert.Contains("after an I/O failure", run.Detail);
        Assert.NotNull(stream);
        Assert.Empty(_r.S.CacheFolders());
        Assert.Empty(_r.LogLines);

        // and what the service remembers of it is nothing
        var result = await _r.Stage(check);
        _r.AssertFellBack(result, "Transient", remembered: false);
        Assert.Null(_r.State().LastDeltaSkipDetail);
    }

    [Fact]
    public async Task The_same_zip_read_without_a_failure_is_staged_so_the_two_tests_above_fail_only_for_the_failure()
    {
        var check = await _r.Found();
        _r.Seams(openZip: path => new FaultStream(OpenRead(path), _ => false));

        var (run, _) = await RunDelta(check);

        Assert.Equal(DeltaReason.None, run.Reason);
        Assert.NotNull(run.Staged);
    }

    /// <summary>The zip with the deflate body of an entry replaced by a block that is not valid (BTYPE 3): the entry's bytes cannot be read, the zip's directory and headers are all right.</summary>
    private static byte[] CorruptDeflate(byte[] zip, string nameEnd)
    {
        var (_, records) = ZipSurgery.Split(zip);
        foreach (var record in records)
        {
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(28));
            var name = System.Text.Encoding.ASCII.GetString(record, 46, nameLength);
            if (!name.EndsWith(nameEnd, StringComparison.Ordinal))
            {
                continue;
            }

            Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(10))); // deflate
            var local = (int)BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(42));
            var at = local + 30 + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(local + 26)) + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(local + 28));
            var copy = (byte[])zip.Clone();
            copy[at] = 0x07; // BFINAL=1, BTYPE=11: reserved, the inflater refuses it
            return copy;
        }

        throw new InvalidOperationException("no such entry");
    }

    [Fact]
    public async Task A_corrupt_deflate_body_of_bytes_whose_hash_is_right_is_Broken_and_remembered_it_is_the_delta_and_not_the_disk()
    {
        _r.DeltaZip = CorruptDeflate(_r.DeltaZip, "/System.Runtime.dll");
        var check = await _r.Found(); // SHA256.txt and the API name these exact bytes: the hash is right, the container is not

        var (run, _) = await RunDelta(check);

        Assert.Equal(DeltaReason.Broken, run.Reason);
        Assert.Contains("ReadFailed", run.Detail); // the fault is the one the bundle code raised from the unreadable body, and it is not the disk
        Assert.DoesNotContain("I/O failure", run.Detail);
        Assert.Empty(_r.S.CacheFolders());

        var result = await _r.Stage(check);
        _r.AssertFellBack(result, "Broken", remembered: true);
        Assert.Equal(check.Validated!.Delta!.ZipSha256, _r.State().DeltaBrokenSha);
    }

    [Fact]
    public async Task A_zip_that_is_no_longer_the_downloaded_bytes_when_it_is_read_is_Transient_not_Broken()
    {
        // Something changed the file between the download and the read (no I/O failure is raised: the bytes are simply not a zip any more): the hash of the file is asked before Broken is said.
        var check = await _r.Found();
        _r.Seams(openZip: path =>
        {
            File.WriteAllBytes(path, new byte[_r.DeltaZip.Length]);
            return OpenRead(path);
        });

        var (run, _) = await RunDelta(check);

        Assert.Equal(DeltaReason.Transient, run.Reason);
        Assert.Contains("no longer the downloaded bytes", run.Detail);

        var result = await _r.Stage(check);
        _r.AssertFellBack(result, "Transient", remembered: false);
    }

    // ------------------------------------------------------------------------------------------------------------------ lengths that are not the declared ones

    [Fact]
    public async Task A_delta_zip_longer_than_declared_is_Transient_not_Broken()
    {
        var check = await _r.Found();
        _r.Gh.Bytes(_r.DeltaZipUrl, [.. _r.DeltaZip, 0]);

        var (run, _) = await RunDelta(check);

        Assert.Equal(DeltaReason.Transient, run.Reason);
        Assert.Contains("the release says", run.Detail);
        Assert.Empty(_r.S.CacheFolders());

        var result = await _r.Stage(check);
        _r.AssertFellBack(result, "Transient", remembered: false);
    }

    [Fact]
    public async Task A_descriptor_longer_than_declared_is_Transient_not_Broken()
    {
        var check = await _r.Found();
        _r.Gh.Bytes(_r.JsonUrl, [.. _r.Descriptor, (byte)' ']);

        var (run, _) = await RunDelta(check);

        Assert.Equal(DeltaReason.Transient, run.Reason);
        Assert.Contains("the release says", run.Detail);
        Assert.Equal(0, _r.Requests(_r.DeltaZipUrl));

        var result = await _r.Stage(check);
        _r.AssertFellBack(result, "Transient", remembered: false);
    }

    // ------------------------------------------------------------------------------------------------------------------ the digest of the API alone

    [Theory]
    [InlineData("zip")]
    [InlineData("descriptor")]
    public async Task A_complete_body_that_SHA256txt_names_but_the_API_digest_does_not_is_Broken(string which)
    {
        // The check refuses a release whose digest disagrees, so the stager is handed one that does (a release that was checked, and the API's digest changed): the list line is right, the digest is not.
        var check = await _r.Found();
        var other = "sha256:" + new string('0', 64);
        var delta = which == "zip" ? check.Validated!.Delta! with { ZipApiDigest = other } : check.Validated!.Delta! with { DescriptorApiDigest = other };

        var (run, _) = await RunDelta(check, Copy(check.Validated!, delta: delta));

        Assert.Equal(DeltaReason.Broken, run.Reason);
        Assert.Contains("digest", run.Detail);
        Assert.Empty(_r.S.CacheFolders());
        Assert.Equal(which == "zip" ? 1 : 0, _r.Requests(_r.DeltaZipUrl));

        // and with the digest that agrees, the same release is staged (the digest is the only difference)
        var (good, _) = await RunDelta(check, Copy(check.Validated!, delta: check.Validated!.Delta));
        Assert.Equal(DeltaReason.None, good.Reason);
    }

    // ------------------------------------------------------------------------------------------------------------------ the integrity guard

    [Theory]
    [InlineData("hash-list")]
    [InlineData("manifest")]
    [InlineData("version")]
    public async Task Small_files_or_a_version_that_are_not_what_the_check_validated_are_Internal_and_logged(string what)
    {
        var check = await _r.Found();
        var v = check.Validated!;
        var flipped = (byte[] b) => { var c = (byte[])b.Clone(); c[0] ^= 1; return c; };
        var release = what switch
        {
            "hash-list" => Copy(v, hashList: flipped(v.HashListBytes)),
            "manifest" => Copy(v, manifest: flipped(v.ManifestBytes)),
            _ => Copy(v, version: new AppVersion(0, 5, 1)),
        };

        var (run, _) = await RunDelta(check, release);

        Assert.Equal(DeltaReason.Internal, run.Reason);
        Assert.Contains("not what the check validated", run.Detail);
        Assert.Single(_r.LogLines);
        Assert.Equal(0, _r.Requests(_r.JsonUrl)); // nothing was asked for
        Assert.Empty(_r.S.CacheFolders());
    }

    // ------------------------------------------------------------------------------------------------------------------ the guards of the stager are inside the try

    [Fact]
    public async Task A_guard_that_fails_is_Internal_and_logged_not_a_throw_out_of_an_attempt_that_is_only_an_optimisation()
    {
        var check = await _r.Found();

        var (badTx, _) = await RunDelta(check, tx: "not-a-tx");
        Assert.Equal(DeltaReason.Internal, badTx.Reason);
        Assert.Contains("ArgumentException", badTx.Detail);

        var (noInstall, _) = await RunDelta(check, install: "");
        Assert.Equal(DeltaReason.Internal, noInstall.Reason);

        using var http = new UpdateHttp("0.4.0", _r.Gh, clock: _r.Feed.Clock);
        var stager = new UpdateStager(http, _r.S.Inspector, Limits.Default, _r.S.Disk, _r.Feed.DeltaSeams);
        var noRelease = await stager.RunDeltaAsync(null!, _r.Feed.StateFolder, _r.Feed.StateFolder, _r.Install, null, TxPaths.NewTx(), CancellationToken.None);
        Assert.Equal(DeltaReason.Internal, noRelease.Reason);

        Assert.Equal(3, _r.LogLines.Count);
        Assert.Equal(0, _r.Requests(_r.JsonUrl));
        Assert.Empty(_r.S.CacheFolders());
    }

    // ------------------------------------------------------------------------------------------------------------------ a cancel

    [Fact]
    public async Task A_cancel_that_races_a_StageContainmentException_is_Cancelled_not_Broken()
    {
        // The exception is the type the classifier calls Broken, and it must not be remembered when the person had already said stop.
        var check = await _r.Found();
        using var cts = new CancellationTokenSource();
        _r.Seams(extract: _ =>
        {
            cts.Cancel();
            throw new StageContainmentException("raised after the cancel");
        });

        var (run, _) = await RunDelta(check, ct: cts.Token);

        Assert.Equal(DeltaReason.Cancelled, run.Reason);
        Assert.Empty(_r.S.CacheFolders());
        Assert.Empty(_r.LogLines);
    }

    [Fact]
    public async Task A_delta_that_ended_in_a_failure_that_is_not_a_cancellation_while_the_token_is_cancelled_is_a_cancel_and_the_full_zip_is_not_asked_for()
    {
        // CopyForward does not throw for a destination outside the stage (Internal is returned), so nothing in the stager turns this into Cancelled: the service must.
        var check = await _r.Found();
        using var cts = new CancellationTokenSource();
        _r.Seams(destination: name =>
        {
            cts.Cancel();
            return Path.Combine(_r.Feed.Temp, "outside", name);
        });

        var result = await _r.Stage(check, ct: cts.Token);

        Assert.Equal(UpdateStageKind.Cancelled, result.Kind);
        Assert.Equal(0, _r.Requests(_r.FullZipUrl));
        Assert.Empty(_r.S.CacheFolders());
        var state = _r.State();
        Assert.Null(state.Staged);
        Assert.Equal(check.Validated!.Tag, state.UserCancelled?.Tag);
        Assert.Null(state.LastDeltaSkip); // a cancel is not a reason the delta was skipped
        Assert.Null(state.LastDeltaSkipDetail);
        Assert.Null(state.DeltaBrokenTag);
        Assert.Null(state.StageRefusedTag);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_real_Broken_zip_is_remembered_and_the_same_zip_met_by_a_cancel_remembers_nothing(bool cancel)
    {
        // The zip's bytes are a corrupt deflate body whose hash is right (a verdict that is Broken by itself, see the test of that above): without a cancel it is remembered, with one it is not.
        _r.DeltaZip = CorruptDeflate(_r.DeltaZip, "/System.Runtime.dll");
        var check = await _r.Found();
        using var cts = new CancellationTokenSource();
        _r.Seams(openZip: path =>
        {
            if (cancel)
            {
                cts.Cancel();
            }

            return OpenRead(path);
        });

        var result = await _r.Stage(check, ct: cts.Token);

        if (cancel)
        {
            Assert.Equal(UpdateStageKind.Cancelled, result.Kind);
            Assert.Equal(0, _r.Requests(_r.FullZipUrl));
            Assert.Null(_r.State().DeltaBrokenTag);
            Assert.Null(_r.State().DeltaBrokenSha);
            Assert.Null(_r.State().LastDeltaSkip);
            Assert.Null(_r.State().Staged);
            Assert.Empty(_r.S.CacheFolders());
        }
        else
        {
            _r.AssertFellBack(result, "Broken", remembered: true);
            Assert.Equal(check.Validated!.Delta!.ZipSha256, _r.State().DeltaBrokenSha);
        }
    }

    [Fact]
    public async Task A_cancel_that_races_a_rate_limit_of_the_delta_is_a_cancel_and_the_backoff_is_not_set()
    {
        var check = await _r.Found();
        using var cts = new CancellationTokenSource();
        _r.Gh.Status(_r.DeltaZipUrl, System.Net.HttpStatusCode.TooManyRequests);
        _r.Gh.OnRequest = seen =>
        {
            if (seen.Url == _r.DeltaZipUrl)
            {
                cts.Cancel();
            }
        };

        var result = await _r.Stage(check, ct: cts.Token);

        Assert.Equal(UpdateStageKind.Cancelled, result.Kind);
        Assert.Equal(0, _r.Requests(_r.FullZipUrl));
        Assert.Null(_r.State().BackoffUntilUtc);
        Assert.Null(_r.State().LastDeltaSkip);
    }

    [Fact]
    public async Task The_same_rate_limit_without_a_cancel_sets_the_backoff_and_asks_for_nothing_more()
    {
        var check = await _r.Found();
        _r.Gh.Status(_r.DeltaZipUrl, System.Net.HttpStatusCode.TooManyRequests);

        var result = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Refused, result.Kind);
        Assert.NotNull(_r.State().BackoffUntilUtc);
        Assert.Equal(0, _r.Requests(_r.FullZipUrl));
    }

    // ------------------------------------------------------------------------------------------------------------------ the re-hash that is asked before Broken is said

    private sealed class Held : IDisposable
    {
        private readonly List<IDisposable> _holds = [];

        public void Add(IDisposable hold) => _holds.Add(hold);

        public void Dispose()
        {
            foreach (var hold in _holds)
            {
                hold.Dispose();
            }
        }
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("a-folder")]
    public async Task A_Broken_verdict_whose_re_hash_cannot_open_the_file_is_Transient_and_nothing_is_remembered(string how)
    {
        // The bytes are a corrupt deflate body (Broken by themselves), but the file cannot be read again to prove they are the download: IOException (another handle holds it) or UnauthorizedAccess (a folder is where it was).
        _r.DeltaZip = CorruptDeflate(_r.DeltaZip, "/System.Runtime.dll");
        var check = await _r.Found();
        using var held = new Held();
        _r.Seams(openZip: path => new FaultStream(OpenRead(path), _ => false, afterClose: () =>
        {
            if (how == "locked")
            {
                held.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None));
            }
            else
            {
                File.Delete(path);
                Directory.CreateDirectory(path);
            }
        }));

        var (run, _) = await RunDelta(check);

        Assert.Equal(DeltaReason.Transient, run.Reason);
        Assert.Contains("no longer the downloaded bytes", run.Detail);
        Assert.Empty(_r.LogLines);
    }

    [Fact]
    public async Task A_Broken_verdict_whose_re_hash_cannot_open_the_file_is_not_remembered_by_the_service()
    {
        _r.DeltaZip = CorruptDeflate(_r.DeltaZip, "/System.Runtime.dll");
        var check = await _r.Found();
        using var held = new Held();
        _r.Seams(openZip: path => new FaultStream(OpenRead(path), _ => false, afterClose: () => held.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))));

        var result = await _r.Stage(check);

        // The delta's download folder cannot be removed while the other handle holds its file: it stays beside the one the full zip staged.
        _r.AssertFellBack(result, "Transient", remembered: false, cacheFolders: 2);
        Assert.Null(_r.State().DeltaBrokenTag);
    }

    // ------------------------------------------------------------------------------------------------------------------ LastDeltaSkipDetail

    [Fact]
    public async Task An_Internal_failure_leaves_a_line_in_state_and_the_full_stage_runs()
    {
        var check = await _r.Found();
        _r.Seams(destination: name => Path.Combine(_r.Feed.Temp, "outside", name));

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Internal", remembered: false);
        var detail = _r.State().LastDeltaSkipDetail;
        Assert.NotNull(detail);
        Assert.Contains("outside the stage", detail);
        Assert.True(detail.Length <= 200);
    }

    [Fact]
    public async Task The_line_is_cut_to_200_characters()
    {
        var check = await _r.Found();
        _r.Seams(open: _ => throw new NotSupportedException(new string('m', 500)));

        var result = await _r.Stage(check);

        _r.AssertFellBack(result, "Internal", remembered: false);
        var detail = _r.State().LastDeltaSkipDetail;
        Assert.NotNull(detail);
        Assert.Equal(200, detail.Length);
        Assert.StartsWith("NotSupportedException: mmm", detail);
    }

    [Theory]
    [InlineData("zip-500", "Transient")]
    [InlineData("zip-bad-hash", "Broken")]
    [InlineData("success", null)]
    public async Task Every_other_outcome_clears_an_old_line(string step, string? skip)
    {
        var check = await _r.Found();
        switch (step)
        {
            case "zip-500":
                _r.Gh.Status(_r.DeltaZipUrl, System.Net.HttpStatusCode.InternalServerError);
                break;
            case "zip-bad-hash":
                _r.Gh.Bytes(_r.DeltaZipUrl, [.. _r.DeltaZip[..^1], (byte)(_r.DeltaZip[^1] ^ 1)]);
                break;
        }

        var before = _r.State();
        before.LastDeltaSkip = "Internal";
        before.LastDeltaSkipDetail = "an old line";
        Assert.True(_r.Feed.Store.TryWrite(before));

        var result = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Equal(skip, _r.State().LastDeltaSkip);
        Assert.Null(_r.State().LastDeltaSkipDetail);
    }

    [Fact]
    public async Task A_remembered_bad_delta_clears_an_old_line_too()
    {
        var check = await _r.Found();
        var state = _r.State();
        state.DeltaBrokenTag = check.Validated!.Tag;
        state.DeltaBrokenSha = check.Validated.Delta!.ZipSha256;
        state.LastDeltaSkipDetail = "an old line";
        Assert.True(_r.Feed.Store.TryWrite(state));

        var result = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Equal("Broken", _r.State().LastDeltaSkip);
        Assert.Null(_r.State().LastDeltaSkipDetail);
        Assert.Equal(0, _r.Requests(_r.DeltaZipUrl));
    }

    [Fact]
    public async Task With_the_switch_off_the_line_is_not_written()
    {
        var check = await _r.Found();
        _r.Feed.DeltaEnabled = false;
        _r.Seams(destination: name => Path.Combine(_r.Feed.Temp, "outside", name));

        var result = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Null(_r.State().LastDeltaSkip);
        Assert.Null(_r.State().LastDeltaSkipDetail);
    }
}
