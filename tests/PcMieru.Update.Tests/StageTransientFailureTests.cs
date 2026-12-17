// New (audit of the Update area, 12-17, finding 2): a failure of THIS PC while the stage reads or checks a candidate (a read that fails part-way, a signature check that cannot finish) must never be remembered against the release.
// UpdateRefusal.BundleInvalid and SignatureInvalid are remembered by tag and zip hash and refuse the release at every later check; StageFailed is not, and the next check tries again.
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;
using PcMieru.Update.Staging;

namespace PcMieru.Update.Tests;

[Collection(FeedCollection.Name)]
public sealed class StageTransientFailureTests : IDisposable
{
    private readonly StageRig _r = new();

    public void Dispose() => _r.Dispose();

    private static Func<Exception> Failure(string kind) => kind switch
    {
        "io" => () => new IOException("the disk went away"),
        _ => () => new UnauthorizedAccessException("another program holds the file"),
    };

    // ---------------------------------------------------------------------------------------------------------------- a read that fails part-way

    [Theory]
    [InlineData("io")]
    [InlineData("unauthorized")]
    public async Task A_read_of_the_zip_that_fails_at_any_point_is_a_failure_of_this_PC_never_remembered_against_the_release(string kind)
    {
        var (_, check) = await _r.Found();
        var reached = 0;
        for (var failOn = 1; failOn <= 5_000; failOn++)
        {
            FailingReadStream? wrapped = null;
            _r.Feed.ZipWrapper = s => wrapped = new FailingReadStream(s, failOn, Failure(kind));

            var result = await _r.Stage(check);

            if (wrapped is null || !wrapped.Triggered)
            {
                Assert.Equal(UpdateStageKind.Staged, result.Kind); // fewer reads than failOn: the sweep is over, and an untouched read stages
                Assert.True(reached > 20, $"only {reached} reads were swept");
                return;
            }

            reached++;
            var where = $"read {failOn} ({kind})";
            Assert.Equal(UpdateStageKind.Refused, result.Kind);
            Assert.True(result.Reason == UpdateRefusal.StageFailed, $"{where}: {result.Reason}");
            Assert.False(UpdateService.IsRemembered(result.Reason), where);
            var state = _r.Feed.State();
            Assert.True(state.StageRefusedTag is null, $"{where}: the release was remembered as bad: {state.StageRefusedTag}");
            Assert.Null(state.StageRefusedZipSha256);
            Assert.Null(state.Staged);
            Assert.Empty(_r.CacheFolders());
        }

        Assert.Fail("the sweep never ended");
    }

    [Theory]
    [InlineData("io")]
    [InlineData("unauthorized")]
    public void A_read_error_of_the_zip_is_ReadFailed_at_every_point_and_never_NotZip(string kind)
    {
        // BundleZip itself: the same sweep as the stage's, on the validator. NotZip is for a zip that IS wrong; a read that failed says nothing about the zip.
        var bundle = new TestBundle();
        var zip = bundle.Zip();
        var reached = 0;
        for (var failOn = 1; failOn <= 20_000; failOn++)
        {
            using var stream = new FailingReadStream(new MemoryStream(zip), failOn, Failure(kind));
            var result = BundleZip.Validate(stream, bundle.Version, bundle.Outer(), Limits.Default, BundleFloor.ForThisBuild);
            if (!stream.Triggered)
            {
                Assert.True(result.Ok, result.ToString());
                Assert.True(reached > 20, $"only {reached} reads were swept");
                return;
            }

            reached++;
            Assert.True(result.Fault == BundleFault.ReadFailed, $"read {failOn} ({kind}): {result}");
            Assert.True(result.IoFailure, $"read {failOn} ({kind}): the stage must know it was the reading that failed: {result}");
        }

        Assert.Fail("the sweep never ended");
    }

    [Fact]
    public void A_zip_that_ends_too_early_is_still_not_a_zip_whatever_the_stream_does()
    {
        // EndOfStreamException is an IOException: it must stay NotZip (the zip is cut short), not become ReadFailed.
        var bundle = new TestBundle();
        var zip = bundle.Zip();
        foreach (var length in new[] { 0, 10, 21, zip.Length / 2, zip.Length - 10 })
        {
            var result = BundleZip.Validate(new MemoryStream(zip[..length]), bundle.Version, bundle.Outer(), Limits.Default, BundleFloor.ForThisBuild);
            Assert.Equal(BundleFault.NotZip, result.Fault);
        }
    }

    [Fact]
    public async Task A_zip_that_is_wrong_is_still_remembered_after_a_clean_read()
    {
        // The control of the test above: a judgement of the zip (the contents are not the manifest's) stays BundleInvalid and is remembered, so the change did not turn every refusal into StageFailed.
        var (_, check) = await _r.Found(edit: r => r.ZipBytes = r.Bundle.Zip(e => e.First(x => x.Name.EndsWith("/NOTICE.txt", StringComparison.Ordinal)).Data = System.Text.Encoding.ASCII.GetBytes("a different notice")));

        var result = await _r.Stage(check);

        Assert.Equal(UpdateRefusal.BundleInvalid, result.Reason);
        Assert.Equal("v0.5.0", _r.Feed.State().StageRefusedTag);
    }

    /// <summary>The zip with the first bytes of the deflate stream of one entry replaced by a block type that does not exist (the stream is broken; the zip is the same size and the hashes of the manifests are untouched).</summary>
    private static byte[] WithABrokenDeflateStream(byte[] zip, string nameEnd)
    {
        Assert.True(ZipDirectory.TryRead(new MemoryStream(zip), 100, out var central, out _, out _, out _));
        var entry = central.First(e => e.Method == 8 && e.CompressedSize >= 4 && e.Name.EndsWith(nameEnd, StringComparison.Ordinal));
        var header = (int)entry.LocalHeaderOffset;
        var data = header + 30 + BitConverter.ToUInt16(zip, header + 26) + BitConverter.ToUInt16(zip, header + 28);
        var broken = (byte[])zip.Clone();
        for (var i = 0; i < 4; i++)
        {
            broken[data + i] = 0xFF;
        }

        return broken;
    }

    [Fact]
    public void A_deflate_stream_that_is_broken_is_ReadFailed_as_before_but_not_an_I_O_failure()
    {
        // What the CLI shows is unchanged (FAIL ReadFailed), but it is a judgement of the zip, not a failure of this PC: IoFailure is what tells the stage.
        var bundle = new TestBundle();
        var result = bundle.Validate(WithABrokenDeflateStream(bundle.Zip(), "/NOTICE.txt"));

        Assert.Equal(BundleFault.ReadFailed, result.Fault);
        Assert.False(result.IoFailure, result.ToString());
    }

    [Fact]
    public async Task A_zip_whose_deflate_stream_is_broken_is_a_bad_zip_and_is_remembered_by_tag_and_hash()
    {
        // The other side of the line of the sweep above: the same bytes every time, so downloading it again can only give the same answer.
        var (release, check) = await _r.Found(edit: r => r.ZipBytes = WithABrokenDeflateStream(r.Bundle.Zip(), "/NOTICE.txt"));

        var result = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Refused, result.Kind);
        Assert.Equal(UpdateRefusal.BundleInvalid, result.Reason);
        Assert.Equal("v0.5.0", _r.Feed.State().StageRefusedTag);
        Assert.NotNull(_r.Feed.State().StageRefusedZipSha256);
        Assert.Equal(1, _r.ZipRequests(release));
    }

    // ---------------------------------------------------------------------------------------------------------------- a signature check that cannot finish

    [Fact]
    public async Task A_signature_check_that_could_not_finish_stops_the_candidate_and_is_not_remembered_and_the_next_stage_tries_again()
    {
        var (release, check) = await _r.Found();
        _r.Inspector.Answer = name => name == "System.Runtime.dll" ? new SignatureInfo(SignatureKind.Unverifiable, null) : SignatureInfo.Unsigned;

        var failed = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Refused, failed.Kind);
        Assert.Equal(UpdateRefusal.StageFailed, failed.Reason);
        Assert.Null(_r.Feed.State().StageRefusedTag);
        Assert.Null(_r.Feed.State().Staged);
        Assert.Empty(_r.CacheFolders());
        Assert.Equal(1, _r.ZipRequests(release));

        _r.Inspector.Answer = _ => SignatureInfo.Unsigned;
        var staged = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, staged.Kind);
        Assert.NotNull(_r.Feed.State().Staged);
        Assert.Equal(2, _r.ZipRequests(release));
    }

    [Fact]
    public void The_policy_refuses_what_it_could_not_check_and_says_so()
    {
        var unverifiable = new SignatureInfo(SignatureKind.Unverifiable, null);

        Assert.NotNull(SignaturePolicy.Check("a.dll", unverifiable));
        Assert.True(SignaturePolicy.IsUnverifiable(unverifiable));
        Assert.False(SignaturePolicy.IsUnverifiable(new SignatureInfo(SignatureKind.Invalid, null)));
        Assert.False(SignaturePolicy.IsUnverifiable(SignatureInfo.Unsigned));
        Assert.False(SignaturePolicy.IsUnverifiable(new SignatureInfo(SignatureKind.Valid, "CN=x")));
    }

    // ---------------------------------------------------------------------------------------------------------------- the table of WinVerifyTrust results

    [Theory]
    [InlineData(0x80092013u, "CRYPT_E_REVOCATION_OFFLINE")]
    [InlineData(0x800B010Eu, "CERT_E_REVOCATION_FAILURE")]
    [InlineData(0x80092003u, "CRYPT_E_FILE_ERROR")]
    [InlineData(0x80096001u, "TRUST_E_SYSTEM_ERROR")]
    [InlineData(0x80070020u, "HRESULT_FROM_WIN32(ERROR_SHARING_VIOLATION)")]
    [InlineData(32u, "ERROR_SHARING_VIOLATION, bare")]
    [InlineData(33u, "ERROR_LOCK_VIOLATION, bare")]
    [InlineData(0x80070005u, "HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED)")]
    [InlineData(0x8007000Eu, "HRESULT_FROM_WIN32(ERROR_OUTOFMEMORY)")]
    [InlineData(8u, "ERROR_NOT_ENOUGH_MEMORY, bare")]
    [InlineData(0x800705AAu, "HRESULT_FROM_WIN32(ERROR_NO_SYSTEM_RESOURCES)")]
    public void A_result_that_says_this_PC_could_not_finish_the_check_is_Unverifiable(uint code, string name)
    {
        var info = TrustVerdict.Classify(unchecked((int)code), subject: null);

        Assert.True(info.Kind == SignatureKind.Unverifiable, $"{name}: {info.Kind}");
        Assert.Null(info.Subject);
    }

    [Theory]
    [InlineData(0x80096010u, "TRUST_E_BAD_DIGEST (the file was changed)")]
    [InlineData(0x800B0101u, "CERT_E_EXPIRED")]
    [InlineData(0x800B0109u, "CERT_E_UNTRUSTEDROOT")]
    [InlineData(0x800B010Cu, "CERT_E_REVOKED")]
    [InlineData(0x800B0111u, "TRUST_E_EXPLICIT_DISTRUST")]
    [InlineData(0x800B0004u, "TRUST_E_SUBJECT_NOT_TRUSTED")]
    [InlineData(0x80096004u, "TRUST_E_CERT_SIGNATURE")]
    [InlineData(0x80096005u, "TRUST_E_TIME_STAMP")]
    [InlineData(0x800B010Au, "CERT_E_CHAINING (the documented safe side)")]
    [InlineData(0x80092026u, "CRYPT_E_SECURITY_SETTINGS")]
    public void A_result_that_says_the_signature_is_bad_is_Invalid(uint code, string name)
    {
        var info = TrustVerdict.Classify(unchecked((int)code), subject: "CN=Whoever");

        Assert.True(info.Kind == SignatureKind.Invalid, $"{name}: {info.Kind}");
        Assert.Null(info.Subject);
    }

    [Theory]
    [InlineData(0x80004005u)] // E_FAIL
    [InlineData(0xDEADBEEFu)]
    [InlineData(1u)]
    [InlineData(0x800B0001u)] // TRUST_E_PROVIDER_UNKNOWN
    [InlineData(0x80070002u)] // file not found: not in the table, and a missing file is not a good one
    public void A_result_that_is_not_in_the_table_is_Invalid_never_the_benefit_of_the_doubt(uint code)
    {
        Assert.Equal(SignatureKind.Invalid, TrustVerdict.Classify(unchecked((int)code), subject: "CN=Whoever").Kind);
        Assert.Equal(SignatureKind.Invalid, TrustVerdict.Classify(unchecked((int)code), subject: null).Kind);
    }

    [Fact]
    public void Zero_is_Valid_only_with_a_signer_and_no_signature_is_Unsigned()
    {
        Assert.Equal(new SignatureInfo(SignatureKind.Valid, "CN=Microsoft Corporation"), TrustVerdict.Classify(0, "CN=Microsoft Corporation"));
        Assert.Equal(SignatureKind.Invalid, TrustVerdict.Classify(0, null).Kind);
        Assert.Equal(SignatureKind.Invalid, TrustVerdict.Classify(0, string.Empty).Kind);
        Assert.Equal(SignatureInfo.Unsigned, TrustVerdict.Classify(unchecked((int)0x800B0100), null));
    }
}
