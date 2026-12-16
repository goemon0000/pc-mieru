using System.Text;
using PcMieru.Update.Bundle;

namespace PcMieru.Update.Tests;

/// <summary>The pcm-delta/1 descriptor (WP5 design 2.1): the strict reader (each rejection), the stable writer, and the check against the outer manifest of a release.</summary>
public class DeltaDescriptorTests
{
    private static readonly string Sha = new('b', 64);
    private const string Guid1 = "0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d";
    private const string Guid2 = "1a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4e";
    private const string Guid3 = "2a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4f";

    private static string Base(string version = "0.5.0", string buildId = Guid2) =>
        $"{{ \"version\": \"{version}\", \"buildId\": \"{buildId}\" }}";

    /// <summary>A descriptor as JSON text. A parameter is the raw JSON of the value; null leaves the key out.</summary>
    private static string Json(
        string? format = "\"pcm-delta/1\"",
        string? version = "\"0.5.1\"",
        string? buildId = "\"" + Guid1 + "\"",
        string? manifestSha256 = null,
        string? bases = null,
        string? files = "[ \"PCMieru.bundle.json\", \"pcmi.exe\" ]",
        string extra = "")
    {
        manifestSha256 ??= "\"" + Sha + "\"";
        bases ??= "[ " + Base() + " ]";
        var parts = new List<string>();
        if (format is not null) parts.Add($"\"format\": {format}");
        if (version is not null) parts.Add($"\"version\": {version}");
        if (buildId is not null) parts.Add($"\"buildId\": {buildId}");
        parts.Add($"\"manifestSha256\": {manifestSha256}");
        parts.Add($"\"bases\": {bases}");
        if (files is not null) parts.Add($"\"files\": {files}");
        if (extra.Length > 0) parts.Add(extra);
        return "{ " + string.Join(", ", parts) + " }";
    }

    private static BundleVerdict Read(string json, Limits? limits = null) => Read(Encoding.UTF8.GetBytes(json), limits);

    private static BundleVerdict Read(byte[] bytes, Limits? limits = null)
    {
        var ok = DeltaDescriptor.TryParse(bytes, limits ?? Limits.Default, out var descriptor, out var verdict);
        Assert.Equal(verdict.Ok, ok);
        Assert.Equal(ok, descriptor is not null);
        return verdict;
    }

    private static void Refused(string json, BundleFault expected, Limits? limits = null)
    {
        var verdict = Read(json, limits);
        Assert.False(verdict.Ok, "the descriptor should be refused: " + json);
        Assert.Equal(expected, verdict.Fault);
    }

    // ------------------------------------------------------------------------------------------------------------------------- reading

    [Fact]
    public void Reads_a_valid_descriptor_with_two_bases()
    {
        var json = Json(
            bases: "[ " + Base("0.5.0", Guid2) + ", " + Base("0.4.9", Guid3) + " ]",
            files: "[ \"PCMieru.bundle.json\", \"ja/x.resources.dll\", \"pcmi.exe\" ]");
        Assert.True(DeltaDescriptor.TryParse(Encoding.UTF8.GetBytes(json), Limits.Default, out var descriptor, out var verdict), verdict.ToString());
        Assert.Equal("pcm-delta/1", descriptor!.Format);
        Assert.Equal("0.5.1", descriptor.Version);
        Assert.Equal(Guid1, descriptor.BuildId);
        Assert.Equal(Sha, descriptor.ManifestSha256);
        Assert.Equal([new DeltaBase("0.5.0", Guid2), new DeltaBase("0.4.9", Guid3)], descriptor.Bases);
        Assert.Equal(["PCMieru.bundle.json", "ja/x.resources.dll", "pcmi.exe"], descriptor.Files);
    }

    [Fact]
    public void Reads_one_base_and_any_key_order()
    {
        var json = "{ \"files\": [ \"PCMieru.bundle.json\" ], \"bases\": [ " + Base() + " ], \"manifestSha256\": \"" + Sha
            + "\", \"buildId\": \"" + Guid1 + "\", \"version\": \"0.5.1\", \"format\": \"pcm-delta/1\" }";
        Assert.True(DeltaDescriptor.TryParse(Encoding.UTF8.GetBytes(json), Limits.Default, out var descriptor, out var verdict), verdict.ToString());
        Assert.Single(descriptor!.Bases);
        Assert.Equal(["PCMieru.bundle.json"], descriptor.Files);
    }

    [Fact]
    public void Reads_from_a_stream_and_refuses_one_over_the_limit()
    {
        var bytes = Encoding.UTF8.GetBytes(Json());
        Assert.True(DeltaDescriptor.TryRead(new MemoryStream(bytes), Limits.Default, out var descriptor, out var verdict), verdict.ToString());
        Assert.NotNull(descriptor);

        var small = new Limits { DeltaDescriptorBytes = bytes.Length - 1 };
        Assert.False(DeltaDescriptor.TryRead(new MemoryStream(bytes), small, out _, out verdict));
        Assert.Equal(BundleFault.ManifestTooLarge, verdict.Fault);
        Assert.Equal(BundleFault.ManifestTooLarge, Read(bytes, small).Fault);

        // exactly the limit passes
        Assert.True(Read(bytes, new Limits { DeltaDescriptorBytes = bytes.Length }).Ok);
    }

    [Fact]
    public void The_default_limit_is_64_KiB()
    {
        Assert.Equal(64 * 1024, Limits.Default.DeltaDescriptorBytes);
    }

    [Fact]
    public void Refuses_a_byte_order_mark()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Json())).ToArray();
        Assert.Equal(BundleFault.ManifestBom, Read(bytes).Fault);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("{ \"format\": \"pcm-delta/1\", }")]
    [InlineData("{ /* c */ }")]
    public void Refuses_what_is_not_a_json_object(string json)
    {
        Assert.Equal(BundleFault.ManifestSyntax, Read(json).Fault);
    }

    [Fact]
    public void Refuses_a_lone_surrogate_as_a_syntax_fault()
    {
        // "\ud800" parses as JSON and throws only when it is read as a string.
        Refused(Json(files: "[ \"PCMieru.bundle.json\", \"a\\ud800.dll\" ]"), BundleFault.ManifestSyntax);
        Refused(Json(buildId: "\"\\ud800\""), BundleFault.ManifestSyntax);
    }

    [Fact]
    public void Refuses_a_duplicate_key_at_the_top_and_in_a_base()
    {
        Refused(Json(extra: "\"version\": \"0.5.2\""), BundleFault.DuplicateKey);
        Refused(Json(bases: "[ { \"version\": \"0.5.0\", \"version\": \"0.4.0\", \"buildId\": \"" + Guid2 + "\" } ]"), BundleFault.DuplicateKey);
    }

    [Fact]
    public void Refuses_an_unknown_key_at_the_top_and_in_a_base()
    {
        Refused(Json(extra: "\"note\": 1"), BundleFault.DeltaUnknownKey);
        Refused(Json(bases: "[ { \"version\": \"0.5.0\", \"buildId\": \"" + Guid2 + "\", \"sha256\": \"x\" } ]"), BundleFault.DeltaUnknownKey);
    }

    [Theory]
    [InlineData("format")]
    [InlineData("version")]
    [InlineData("buildId")]
    [InlineData("files")]
    public void Refuses_a_missing_key(string key)
    {
        var json = key switch
        {
            "format" => Json(format: null),
            "version" => Json(version: null),
            "buildId" => Json(buildId: null),
            _ => Json(files: null),
        };
        Refused(json, BundleFault.ManifestMissingField);
    }

    [Fact]
    public void Refuses_a_missing_hash_or_bases_key()
    {
        Refused("{ \"format\": \"pcm-delta/1\", \"version\": \"0.5.1\", \"buildId\": \"" + Guid1 + "\", \"bases\": [ " + Base() + " ], \"files\": [ \"PCMieru.bundle.json\" ] }",
            BundleFault.ManifestMissingField);
        Refused("{ \"format\": \"pcm-delta/1\", \"version\": \"0.5.1\", \"buildId\": \"" + Guid1 + "\", \"manifestSha256\": \"" + Sha + "\", \"files\": [ \"PCMieru.bundle.json\" ] }",
            BundleFault.ManifestMissingField);
    }

    [Theory]
    [InlineData("\"pcm-delta/2\"")]
    [InlineData("\"pcm-bundle/1\"")]
    [InlineData("\"PCM-DELTA/1\"")]
    [InlineData("1")]
    [InlineData("null")]
    public void Refuses_another_format(string format)
    {
        Refused(Json(format: format), BundleFault.UnknownFormat);
    }

    [Theory]
    [InlineData("\"v0.5.1\"")]
    [InlineData("\"0.5\"")]
    [InlineData("\"0.5.01\"")]
    [InlineData("\"0.5.1-beta\"")]
    [InlineData("5")]
    [InlineData("null")]
    public void Refuses_a_version_that_is_not_plain(string version)
    {
        Refused(Json(version: version), BundleFault.BadVersion);
    }

    [Theory]
    [InlineData("\"0A1B2C3D-4E5F-4A6B-8C7D-9E0F1A2B3C4D\"")]
    [InlineData("\"0a1b2c3d4e5f4a6b8c7d9e0f1a2b3c4d\"")]
    [InlineData("\"{0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d}\"")]
    [InlineData("\"\"")]
    [InlineData("1")]
    public void Refuses_a_build_id_that_is_not_a_lower_case_guid(string buildId)
    {
        Refused(Json(buildId: buildId), BundleFault.BadBuildId);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789\"")]
    [InlineData("\"bbbb\"")]
    [InlineData("12")]
    [InlineData("null")]
    public void Refuses_a_manifest_hash_that_is_not_64_lower_case_hex(string sha)
    {
        Refused(Json(manifestSha256: sha), BundleFault.BadHash);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("\"0.5.0\"")]
    [InlineData("[ 1 ]")]
    [InlineData("[ { \"version\": \"0.5.0\" } ]")]
    [InlineData("[ { \"buildId\": \"" + Guid2 + "\" } ]")]
    [InlineData("[ { \"version\": \"v0.5.0\", \"buildId\": \"" + Guid2 + "\" } ]")]
    [InlineData("[ { \"version\": \"0.5.0\", \"buildId\": \"0A1B2C3D-4E5F-4A6B-8C7D-9E0F1A2B3C4D\" } ]")]
    [InlineData("[ { \"version\": 5, \"buildId\": \"" + Guid2 + "\" } ]")]
    public void Refuses_malformed_bases(string bases)
    {
        Refused(Json(bases: bases), BundleFault.DeltaBadBases);
    }

    [Fact]
    public void Refuses_three_bases_a_repeated_base_and_a_base_that_is_not_older()
    {
        Refused(Json(bases: "[ " + Base("0.5.0") + ", " + Base("0.4.9", Guid3) + ", " + Base("0.4.8", Guid3) + " ]"), BundleFault.DeltaBadBases);
        Refused(Json(bases: "[ " + Base("0.5.0") + ", " + Base("0.5.0", Guid3) + " ]"), BundleFault.DeltaBadBases);
        Refused(Json(bases: "[ " + Base("0.5.1") + " ]"), BundleFault.DeltaBadBases);
        Refused(Json(bases: "[ " + Base("0.6.0") + " ]"), BundleFault.DeltaBadBases);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("\"pcmi.exe\"")]
    public void Refuses_files_that_is_not_an_array(string files)
    {
        Refused(Json(files: files), BundleFault.ManifestSyntax);
    }

    [Theory]
    [InlineData("[ 1 ]")]
    [InlineData("[ null ]")]
    [InlineData("[ { \"path\": \"pcmi.exe\" } ]")]
    public void Refuses_a_file_entry_that_is_not_a_string(string files)
    {
        Refused(Json(files: files), BundleFault.BadFileEntry);
    }

    [Theory]
    [InlineData("a\\\\b.dll", BundleFault.Backslash)]
    [InlineData("/pcmi.exe", BundleFault.LeadingSlash)]
    [InlineData("C:x.dll", BundleFault.DriveName)]
    [InlineData("a//b.dll", BundleFault.EmptySegment)]
    [InlineData("../pcmi.exe", BundleFault.DotSegment)]
    [InlineData("ja/../pcmi.exe", BundleFault.DotSegment)]
    [InlineData("a.dll ", BundleFault.TrailingDotOrSpace)]
    [InlineData("NUL.txt", BundleFault.DeviceName)]
    [InlineData("sub/x.dll", BundleFault.NotAllowed)]
    [InlineData("evil.bat", BundleFault.NotAllowed)]
    [InlineData("ja/x.dll", BundleFault.NotAllowed)]
    public void Refuses_a_name_the_bundle_rules_refuse(string name, BundleFault expected)
    {
        Refused(Json(files: "[ \"PCMieru.bundle.json\", \"" + name + "\" ]"), expected);
    }

    [Fact]
    public void Refuses_a_name_listed_twice_in_any_case()
    {
        Refused(Json(files: "[ \"PCMieru.bundle.json\", \"pcmi.exe\", \"pcmi.exe\" ]"), BundleFault.DuplicatePath);
        Refused(Json(files: "[ \"PCMieru.bundle.json\", \"X.dll\", \"x.dll\" ]"), BundleFault.DuplicatePath);
    }

    [Fact]
    public void Refuses_files_out_of_ordinal_order()
    {
        Refused(Json(files: "[ \"pcmi.exe\", \"PCMieru.bundle.json\" ]"), BundleFault.DeltaNotSorted);
        // ordinal, not culture or case-insensitive: "PCMieru.exe" < "ja/x.resources.dll" < "pcmi.exe", and the reverse of the last pair is refused
        Refused(Json(files: "[ \"PCMieru.bundle.json\", \"pcmi.exe\", \"ja/x.resources.dll\" ]"), BundleFault.DeltaNotSorted);
        Assert.True(Read(Json(files: "[ \"PCMieru.bundle.json\", \"PCMieru.exe\", \"ja/x.resources.dll\", \"pcmi.exe\" ]")).Ok);
    }

    [Fact]
    public void Refuses_an_empty_list_a_list_without_the_inner_manifest_and_a_list_with_the_gate_file()
    {
        Refused(Json(files: "[]"), BundleFault.DeltaBadFiles);
        Refused(Json(files: "[ \"pcmi.exe\" ]"), BundleFault.DeltaBadFiles);
        Refused(Json(files: "[ \"PCMieru.bundle.json\", \"" + BundleFormat.GateFileName + "\" ]"), BundleFault.DeltaBadFiles);
    }

    [Fact]
    public void Refuses_more_files_than_the_limit()
    {
        Refused(Json(files: "[ \"PCMieru.bundle.json\", \"a.dll\", \"b.dll\" ]"), BundleFault.TooManyFiles, new Limits { Files = 2 });
        Assert.True(Read(Json(files: "[ \"PCMieru.bundle.json\", \"a.dll\" ]"), new Limits { Files = 2 }).Ok);
    }

    [Fact]
    public void Refuses_trailing_data_and_deep_nesting()
    {
        Refused(Json() + " x", BundleFault.ManifestSyntax);
        Refused(Json(extra: "\"deep\": [[[[[[[[[[1]]]]]]]]]]"), BundleFault.ManifestSyntax);
    }

    // ------------------------------------------------------------------------------------------------------------------------- writing

    [Fact]
    public void The_writer_produces_these_exact_bytes()
    {
        // The same text tools/publish.ps1 writes by hand (WP 5d); if this changes, that script and its check change with it.
        var descriptor = new DeltaDescriptor(
            "0.5.1",
            Guid1,
            Sha,
            [new DeltaBase("0.5.0", Guid2), new DeltaBase("0.4.9", Guid3)],
            ["pcmi.exe", "PCMieru.bundle.json", "ja/x.resources.dll"]);
        var expected =
            "{\n"
            + "  \"format\": \"pcm-delta/1\",\n"
            + "  \"version\": \"0.5.1\",\n"
            + "  \"buildId\": \"" + Guid1 + "\",\n"
            + "  \"manifestSha256\": \"" + Sha + "\",\n"
            + "  \"bases\": [\n"
            + "    { \"version\": \"0.5.0\", \"buildId\": \"" + Guid2 + "\" },\n"
            + "    { \"version\": \"0.4.9\", \"buildId\": \"" + Guid3 + "\" }\n"
            + "  ],\n"
            + "  \"files\": [\n"
            + "    \"PCMieru.bundle.json\",\n"
            + "    \"ja/x.resources.dll\",\n"
            + "    \"pcmi.exe\"\n"
            + "  ]\n"
            + "}\n";
        var bytes = descriptor.ToUtf8Bytes();
        Assert.Equal(expected, Encoding.UTF8.GetString(bytes));
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.DoesNotContain((byte)'\r', bytes);
    }

    [Fact]
    public void What_the_writer_writes_the_reader_reads_back_and_rewrites_identically()
    {
        var descriptor = new DeltaDescriptor(
            "10.20.30",
            Guid1,
            Sha,
            [new DeltaBase("10.20.29", Guid2)],
            ["pcmi.exe", "PCMieru.bundle.json"]);
        var bytes = descriptor.ToUtf8Bytes();
        Assert.True(DeltaDescriptor.TryParse(bytes, Limits.Default, out var back, out var verdict), verdict.ToString());
        Assert.Equal(["PCMieru.bundle.json", "pcmi.exe"], back!.Files);
        Assert.Equal(bytes, back.ToUtf8Bytes());
    }

    [Fact]
    public void The_writer_escapes_quotes_backslashes_and_control_characters()
    {
        var descriptor = new DeltaDescriptor("0.5.1", Guid1, Sha, [new DeltaBase("0.5.0", Guid2)], ["a\"b\\c\u0001.dll"]);
        var text = Encoding.UTF8.GetString(descriptor.ToUtf8Bytes());
        Assert.Contains("\"a\\\"b\\\\c\\u0001.dll\"", text);
    }

    // ------------------------------------------------------------------------------------------------------------------------ validate

    private static BundleManifest Outer(string version = "0.5.1", string buildId = Guid1, params string[] paths) =>
        new(version, buildId, (paths.Length == 0 ? ["PCMieru.exe", "pcmi.exe"] : paths).Select(p => new BundleFile(p, 1, Sha)));

    private static DeltaDescriptor Descriptor(string version = "0.5.1", string buildId = Guid1, string sha = "", params string[] files) =>
        new(version, buildId, sha.Length == 0 ? Sha : sha, [new DeltaBase("0.5.0", Guid2)], files.Length == 0 ? ["PCMieru.bundle.json"] : files);

    [Fact]
    public void Validate_accepts_the_descriptor_of_that_release()
    {
        var outer = Outer(paths: ["PCMieru.bundle.json", "PCMieru.exe", "pcmi.exe"]);
        Assert.True(Descriptor(files: ["PCMieru.bundle.json", "pcmi.exe"]).Validate(outer, Sha).Ok);
    }

    [Fact]
    public void Validate_refuses_another_version_build_id_or_manifest_hash()
    {
        var outer = Outer(paths: ["PCMieru.bundle.json", "PCMieru.exe", "pcmi.exe"]);
        Assert.Equal(BundleFault.DeltaReleaseMismatch, Descriptor(version: "0.5.2").Validate(outer, Sha).Fault);
        Assert.Equal(BundleFault.DeltaReleaseMismatch, Descriptor(buildId: Guid3).Validate(outer, Sha).Fault);
        Assert.Equal(BundleFault.DeltaReleaseMismatch, Descriptor().Validate(outer, new string('c', 64)).Fault);
    }

    [Fact]
    public void Validate_refuses_a_file_the_outer_manifest_does_not_list_or_spells_differently()
    {
        var outer = Outer(paths: ["PCMieru.bundle.json", "PCMieru.exe", "pcmi.exe"]);
        var absent = Descriptor(files: ["PCMieru.bundle.json", "zzz.dll"]).Validate(outer, Sha);
        Assert.Equal(BundleFault.DeltaReleaseMismatch, absent.Fault);

        // the same name in another case is not the same name (the plan compares ordinally)
        var cased = Descriptor(files: ["PCMieru.bundle.json", "PCMIERU.exe"]).Validate(outer, Sha);
        Assert.Equal(BundleFault.DeltaReleaseMismatch, cased.Fault);
        Assert.Contains("PCMieru.exe", cased.Detail);
    }

    [Fact]
    public void Validate_refuses_a_delta_of_every_file()
    {
        var outer = Outer(paths: ["PCMieru.bundle.json", "pcmi.exe"]);
        var all = Descriptor(files: ["PCMieru.bundle.json", "pcmi.exe"]).Validate(outer, Sha);
        Assert.Equal(BundleFault.DeltaBadFiles, all.Fault);
        Assert.True(Descriptor(files: ["PCMieru.bundle.json"]).Validate(outer, Sha).Ok);
    }
}
