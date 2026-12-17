using System.Text;
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;

namespace PcMieru.Update.Tests;

/// <summary>
/// WP5 5f, the check side: a release that carries the delta assets (app.zip and app.json) gets a <see cref="ValidatedDelta"/> on its <see cref="ValidatedRelease"/>, and every way the
/// delta can be wrong only gives <c>Delta = null</c> with a reason, never a refusal (I6) and never a change to the full release. No request is made for the delta at check time.
/// </summary>
[Collection(FeedCollection.Name)]
public sealed class FeedDeltaSelectTests : IDisposable
{
    private const string Version = "0.5.0";

    private static readonly string ZipName = BundleFormat.DeltaZipName(Version);
    private static readonly string JsonName = BundleFormat.DeltaDescriptorName(Version);

    private static readonly byte[] DeltaZip = Encoding.ASCII.GetBytes(new string('Z', 300));
    private static readonly byte[] DeltaJson = Encoding.ASCII.GetBytes("{\"format\":\"pcm-delta/1\"}");

    private readonly FeedRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private static string Hex(byte[] bytes) => FakeRelease.Hex(bytes);

    private static string Flip(string hex) => (hex[0] == '0' ? '1' : '0') + hex[1..];

    private static string ZipLine => $"{Hex(DeltaZip)}  {ZipName}\n";

    private static string JsonLine => $"{Hex(DeltaJson)}  {JsonName}\n";

    private static FakeAsset ZipAsset(FakeRelease r) => new(ZipName, DeltaZip.Length, "uploaded", r.AssetUrl(ZipName), "sha256:" + Hex(DeltaZip));

    private static FakeAsset JsonAsset(FakeRelease r) => new(JsonName, DeltaJson.Length, "uploaded", r.AssetUrl(JsonName), "sha256:" + Hex(DeltaJson));

    /// <summary>
    /// The release of the good case: a 4-line SHA256.txt and both assets, with matching digests. A test passes what it wants changed: <paramref name="lines"/> replaces the two delta lines,
    /// <paramref name="assets"/> replaces the two delta assets (each is given the release and the standard asset to change or drop).
    /// </summary>
    private FakeRelease Publish(string? lines = null, Func<FakeRelease, List<FakeAsset>>? assets = null)
    {
        return _rig.Release(Version, r =>
        {
            r.ShaText = r.ShaFile() + (lines ?? ZipLine + JsonLine);
            r.EditAssets = list => list.AddRange(assets?.Invoke(r) ?? [ZipAsset(r), JsonAsset(r)]);
        });
    }

    private static ValidatedRelease Validated(UpdateCheck check)
    {
        Assert.Equal(UpdateCheckKind.Candidate, check.Kind);
        return check.Validated!;
    }

    /// <summary>The check is a candidate (never a refusal), the delta is null with that reason, and the full release is what it always was.</summary>
    private static void AssertNoDelta(UpdateCheck check, FakeRelease release, DeltaSkipReason reason)
    {
        var v = Validated(check);
        Assert.Equal(UpdateRefusal.None, check.Refusal);
        Assert.Null(v.Delta);
        Assert.Equal(reason, v.DeltaSkip);
        Assert.Equal(release.AssetUrl(release.ZipName), v.ZipUrl.AbsoluteUri);
        Assert.Equal(Hex(release.ZipBytes), v.ZipSha256);
        Assert.Equal(release.ZipBytes.Length, v.ZipDeclaredBytes);
        Assert.Equal(Hex(release.ManifestBytes), v.ManifestSha256);
    }

    [Fact]
    public async Task A_four_line_list_and_both_assets_select_the_delta()
    {
        var release = Publish();

        var v = Validated(await _rig.Check());

        var d = v.Delta!;
        Assert.NotNull(d);
        Assert.Equal(DeltaSkipReason.None, v.DeltaSkip);
        Assert.Equal(release.AssetUrl(ZipName), d.ZipUrl.AbsoluteUri);
        Assert.Equal(Hex(DeltaZip), d.ZipSha256);
        Assert.Equal(DeltaZip.Length, d.ZipDeclaredBytes);
        Assert.Equal("sha256:" + Hex(DeltaZip), d.ZipApiDigest);
        Assert.Equal(release.AssetUrl(JsonName), d.DescriptorUrl.AbsoluteUri);
        Assert.Equal(Hex(DeltaJson), d.DescriptorSha256);
        Assert.Equal(DeltaJson.Length, d.DescriptorDeclaredBytes);
        Assert.Equal("sha256:" + Hex(DeltaJson), d.DescriptorApiDigest);
    }

    // A guard against a future regression: it passes today whatever the selection does (the full path does not read the delta), so it does not prove the selection; the tests around it do.
    [Fact]
    public async Task Guard_Choosing_the_delta_asks_for_nothing_more_than_before()
    {
        var release = Publish();

        Validated(await _rig.Check());

        Assert.Equal([FakeRelease.Api, release.AssetUrl(BundleFormat.HashListName), release.AssetUrl(release.ManifestName)], _rig.Gh.Urls);
    }

    [Fact]
    public async Task Without_an_API_digest_the_list_alone_decides_and_the_delta_is_selected()
    {
        Publish(assets: r => [ZipAsset(r) with { Digest = null }, JsonAsset(r) with { Digest = null }]);

        var d = Validated(await _rig.Check()).Delta!;

        Assert.NotNull(d);
        Assert.Null(d.ZipApiDigest);
        Assert.Null(d.DescriptorApiDigest);
        Assert.Equal(Hex(DeltaZip), d.ZipSha256);
    }

    [Fact]
    public async Task A_two_line_list_with_no_delta_assets_has_no_delta_and_offers_the_full_release_as_before()
    {
        var release = _rig.Release();

        var check = await _rig.Check();

        AssertNoDelta(check, release, DeltaSkipReason.Missing);
        Assert.Equal(UpdateCheckKind.Candidate, check.Kind);
    }

    // A guard against a future regression: it passes today whatever the selection does (the full path does not read the delta), so it does not prove the selection; the tests around it do.
    [Fact]
    public async Task Guard_A_four_line_list_does_not_change_the_full_release()
    {
        // The same release published twice: once with two lines, once with four lines and the two assets.
        var release = new FakeRelease(Version);
        using var plain = new FeedRig();
        release.PublishTo(plain.Gh);
        var before = Validated(await plain.Check());

        release.ShaText = release.ShaFile() + ZipLine + JsonLine;
        release.EditAssets = list => list.AddRange([ZipAsset(release), JsonAsset(release)]);
        release.PublishTo(_rig.Gh);
        var after = Validated(await _rig.Check());

        Assert.Null(before.Delta);
        Assert.NotNull(after.Delta);
        Assert.Equal(before.Tag, after.Tag);
        Assert.Equal(before.ZipUrl, after.ZipUrl);
        Assert.Equal(before.ZipSha256, after.ZipSha256);
        Assert.Equal(before.ZipDeclaredBytes, after.ZipDeclaredBytes);
        Assert.Equal(before.ZipApiDigest, after.ZipApiDigest);
        Assert.Equal(before.ManifestSha256, after.ManifestSha256);
        Assert.Equal(before.ManifestBytes, after.ManifestBytes);
        Assert.Equal(before.Manifest.BuildId, after.Manifest.BuildId);
        Assert.NotEqual(before.HashListSha256, after.HashListSha256); // the list itself is the one that grew
    }

    // A guard against a future regression: it passes today whatever the selection does (the full path does not read the delta), so it does not prove the selection; the tests around it do.
    [Fact]
    public async Task Guard_A_four_line_list_stages_the_full_zip_exactly_as_before()
    {
        using var rig = new StageRig();
        var (release, check) = await rig.Found(edit: r =>
        {
            r.ShaText = r.ShaFile() + ZipLine + JsonLine;
            r.EditAssets = list => list.AddRange([ZipAsset(r), JsonAsset(r)]);
        });
        Assert.NotNull(check.Validated!.Delta);

        var result = await rig.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        Assert.Equal(1, rig.ZipRequests(release));
        Assert.DoesNotContain(rig.Gh.Urls, u => u == release.AssetUrl(ZipName) || u == release.AssetUrl(JsonName));
    }

    // ---------------------------------------------------------------------------------------------------------------- S14: one of the two

    [Fact]
    public async Task The_zip_without_the_descriptor_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.OnlyOne);
    }

    [Fact]
    public async Task The_descriptor_without_the_zip_is_no_delta()
    {
        var release = Publish(assets: r => [JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.OnlyOne);
    }

    // ---------------------------------------------------------------------------------------------------------------- the list

    [Fact]
    public async Task A_list_without_the_line_of_the_zip_is_no_delta()
    {
        var release = Publish(lines: JsonLine);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.NoListLine);
    }

    [Fact]
    public async Task A_list_without_the_line_of_the_descriptor_is_no_delta()
    {
        var release = Publish(lines: ZipLine);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.NoListLine);
    }

    [Fact]
    public async Task A_stale_pair_of_assets_with_the_two_line_list_is_no_delta()
    {
        var release = Publish(lines: string.Empty);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.NoListLine);
    }

    [Fact]
    public async Task A_name_listed_with_two_values_is_no_delta()
    {
        var release = Publish(lines: ZipLine + $"{Hex(DeltaJson)}  {ZipName}\n" + JsonLine);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.NoListLine);
    }

    [Fact]
    public async Task Lines_of_names_nobody_asked_about_are_ignored_as_they_always_were()
    {
        // The same rule as for the full path: SHA256.txt may name more files than the check reads.
        Publish(lines: ZipLine + JsonLine + $"{Hex(DeltaZip)}  notes.txt\n{new string('a', 64)}  PCMieru-0.5.0-win-x64.other.zip\n");

        var v = Validated(await _rig.Check());

        Assert.NotNull(v.Delta);
        Assert.Equal(DeltaSkipReason.None, v.DeltaSkip);
    }

    // ---------------------------------------------------------------------------------------------------------------- digests

    [Fact]
    public async Task A_digest_of_the_zip_that_differs_from_the_list_is_no_delta_and_the_full_release_is_still_valid()
    {
        var release = Publish(assets: r => [ZipAsset(r) with { Digest = "sha256:" + Flip(Hex(DeltaZip)) }, JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.DigestMismatch);
    }

    [Fact]
    public async Task A_digest_of_the_descriptor_that_differs_from_the_list_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r), JsonAsset(r) with { Digest = "sha256:" + Flip(Hex(DeltaJson)) }]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.DigestMismatch);
    }

    [Fact]
    public async Task A_line_of_the_list_that_differs_from_the_digest_is_no_delta()
    {
        var release = Publish(lines: $"{Flip(Hex(DeltaZip))}  {ZipName}\n" + JsonLine);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.DigestMismatch);
    }

    [Fact]
    public async Task A_digest_that_is_not_64_hex_digits_is_a_mismatch_and_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r), JsonAsset(r) with { Digest = "sha256:abc" }]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.DigestMismatch);
    }

    // ---------------------------------------------------------------------------------------------------------------- the assets themselves

    [Fact]
    public async Task A_zip_not_finished_uploading_is_no_delta_and_not_a_refusal()
    {
        var release = Publish(assets: r => [ZipAsset(r) with { State = "starter" }, JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.NotReady);
    }

    [Fact]
    public async Task A_descriptor_not_finished_uploading_is_no_delta_and_not_a_refusal()
    {
        var release = Publish(assets: r => [ZipAsset(r), JsonAsset(r) with { State = "open" }]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.NotReady);
    }

    [Fact]
    public async Task An_empty_delta_asset_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r) with { Size = 0 }, JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.NotReady);
    }

    [Fact]
    public async Task The_zip_twice_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r), ZipAsset(r), JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.Duplicate);
    }

    [Fact]
    public async Task The_descriptor_twice_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r), JsonAsset(r), JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.Duplicate);
    }

    [Fact]
    public async Task A_delta_asset_at_another_address_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r) with { Url = "https://example.com/" + ZipName }, JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.UrlMismatch);
    }

    [Fact]
    public async Task A_descriptor_over_64_KiB_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r), JsonAsset(r) with { Size = Limits.Default.DeltaDescriptorBytes + 1 }]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.TooBig);
    }

    [Fact]
    public async Task A_descriptor_of_exactly_64_KiB_still_counts()
    {
        Publish(assets: r => [ZipAsset(r), JsonAsset(r) with { Size = Limits.Default.DeltaDescriptorBytes }]);

        Assert.NotNull(Validated(await _rig.Check()).Delta);
    }

    [Fact]
    public async Task A_delta_zip_over_the_zip_limit_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r) with { Size = Limits.Default.ZipBytes + 1 }, JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.TooBig);
    }

    [Fact]
    public async Task Assets_with_the_names_of_another_version_are_not_the_delta()
    {
        var other = BundleFormat.DeltaZipName("0.4.0");
        var release = Publish(assets: r => [ZipAsset(r) with { Name = other, Url = r.AssetUrl(other) }, JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.OnlyOne);
    }

    // ---------------------------------------------------------------------------------------------------------------- the full path's own rules still refuse

    [Fact]
    public async Task A_good_delta_does_not_save_a_release_whose_full_zip_digest_is_wrong()
    {
        _rig.Release(Version, r =>
        {
            r.ShaText = r.ShaFile() + ZipLine + JsonLine;
            r.EditAssets = list =>
            {
                list.AddRange([ZipAsset(r), JsonAsset(r)]);
                var i = list.FindIndex(a => a.Name == r.ZipName);
                list[i] = list[i] with { Digest = "sha256:" + Flip(Hex(r.ZipBytes)) };
            };
        });

        var check = await _rig.Check();

        Assert.Equal(UpdateCheckKind.Refused, check.Kind);
        Assert.Equal(UpdateRefusal.DigestMismatch, check.Refusal);
    }

    // ---------------------------------------------------------------------------------------------------------------- spellings of digests and names

    [Fact]
    public async Task An_upper_case_API_digest_agrees_and_the_hashes_kept_are_lower_case()
    {
        Publish(assets: r => [
            ZipAsset(r) with { Digest = "SHA256:" + Hex(DeltaZip).ToUpperInvariant() },
            JsonAsset(r) with { Digest = "SHA256:" + Hex(DeltaJson).ToUpperInvariant() }]);

        var d = Validated(await _rig.Check()).Delta!;

        Assert.NotNull(d);
        Assert.Equal(Hex(DeltaZip), d.ZipSha256);
        Assert.Equal(Hex(DeltaJson), d.DescriptorSha256);
    }

    [Fact]
    public async Task A_digest_of_another_algorithm_is_not_read_and_the_delta_is_still_selected()
    {
        Publish(assets: r => [ZipAsset(r) with { Digest = "sha512:" + new string('a', 128) }, JsonAsset(r) with { Digest = "sha512:" + new string('b', 128) }]);

        var d = Validated(await _rig.Check()).Delta!;

        Assert.NotNull(d);
        Assert.Equal(Hex(DeltaZip), d.ZipSha256);
    }

    [Fact]
    public async Task An_upper_case_line_of_the_list_is_kept_as_lower_case_and_the_list_is_the_value_that_counts()
    {
        // The line is in upper case, the API's digest of the descriptor in lower case: they agree, and what is kept is the list's value, in lower case.
        Publish(lines: ZipLine + $"{Hex(DeltaJson).ToUpperInvariant()}  {JsonName}\n");

        var d = Validated(await _rig.Check()).Delta!;

        Assert.NotNull(d);
        Assert.Equal(Hex(DeltaJson), d.DescriptorSha256);
        Assert.Equal(Hex(DeltaZip), d.ZipSha256);
    }

    [Fact]
    public async Task A_line_whose_name_differs_in_case_is_not_the_line_of_the_asset()
    {
        var release = Publish(lines: $"{Hex(DeltaZip)}  {ZipName.Replace(".app.", ".APP.", StringComparison.Ordinal)}\n" + JsonLine);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.NoListLine);
    }

    [Fact]
    public async Task A_name_listed_twice_with_the_same_value_is_one_value_and_the_delta_is_selected()
    {
        // The rule of Sha256List, as for the full zip: only two different values for one name make it unusable.
        Publish(lines: ZipLine + ZipLine + JsonLine);

        Assert.NotNull(Validated(await _rig.Check()).Delta);
    }

    // ---------------------------------------------------------------------------------------------------------------- which reason wins

    [Fact]
    public async Task The_zip_twice_and_no_descriptor_is_only_one()
    {
        var release = Publish(assets: r => [ZipAsset(r), ZipAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.OnlyOne);
    }

    [Fact]
    public async Task The_descriptor_twice_and_no_zip_is_only_one()
    {
        var release = Publish(assets: r => [JsonAsset(r), JsonAsset(r)]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.OnlyOne);
    }

    [Fact]
    public async Task A_descriptor_at_another_address_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r), JsonAsset(r) with { Url = "https://example.com/" + JsonName }]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.UrlMismatch);
    }

    [Fact]
    public async Task An_empty_descriptor_is_no_delta()
    {
        var release = Publish(assets: r => [ZipAsset(r), JsonAsset(r) with { Size = 0 }]);

        AssertNoDelta(await _rig.Check(), release, DeltaSkipReason.NotReady);
    }

    // ---------------------------------------------------------------------------------------------------------------- the parser by itself

    // A guard against a future regression: it passes today whatever the selection does (the full path does not read the delta), so it does not prove the selection; the tests around it do.
    [Fact]
    public void Guard_The_parser_never_throws_on_a_release_with_no_assets_at_all()
    {
        var release = new ReleaseInfo(new AppVersion(0, 5, 0), UpdateEndpoints.ReleasePageUrl("v0.5.0"), []);

        var delta = ReleaseParser.TrySelectDelta(release, Sha256List.Parse(string.Empty), out var skip);

        Assert.Null(delta);
        Assert.Equal(DeltaSkipReason.Missing, skip);
    }
}
