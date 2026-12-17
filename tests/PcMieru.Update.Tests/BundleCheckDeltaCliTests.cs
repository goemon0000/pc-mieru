using System.IO.Compression;
using System.Text;
using PcMieru.BundleCheck;
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;

namespace PcMieru.Update.Tests;

/// <summary>
/// tools/BundleCheck as the release of WP5 calls it for a delta (design S9 and S19): the relaxed --sha256 of the zip check (two names, or four with the delta's two files and the two
/// options that name them), the base check (an empty floor on purpose), the delta check and the compose. The base and compose steps are the proof of a release in report mode, so each
/// refusal here has a trial that the check can say no (a flipped byte, a missing file, a base the descriptor does not name).
/// </summary>
public sealed class BundleCheckDeltaCliTests : IDisposable
{
    /// <summary>What the delta carries: the files that differ between the two builds, and the inner manifest (it always does).</summary>
    private static readonly string[] Carried = ["NOTICE.txt", BundleFormat.InnerManifestName, "System.Runtime.dll", "ja/PcMieru.Core.resources.dll"];

    private const string BaseVersion = "0.4.0";
    private const string BaseBuildId = "11111111-2222-4333-8444-555555555555";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pcmieru-update-tests-deltacli-" + Guid.NewGuid().ToString("N"));
    private readonly TestBundle _release = new("0.5.0");
    private readonly TestBundle _base = new(BaseVersion) { BuildId = BaseBuildId };

    public BundleCheckDeltaCliTests()
    {
        Directory.CreateDirectory(_dir);
        foreach (var (name, data) in _release.Files)
        {
            if (!Carried.Contains(name))
            {
                _base.Files[name] = data;
            }
        }

        _base.Files["System.Runtime.dll"] = Encoding.ASCII.GetBytes(new string('q', 3000));
        _base.Files["NOTICE.txt"] = Encoding.ASCII.GetBytes("old notice");
        _base.Files["ja/PcMieru.Core.resources.dll"] = Encoding.ASCII.GetBytes("old ja satellite");

        File.WriteAllBytes(ReleaseZip, _release.Zip());
        File.WriteAllBytes(Manifest, _release.Outer().ToUtf8Bytes());
        var set = new HashSet<string>(Carried, StringComparer.Ordinal);
        File.WriteAllBytes(AppZip, TestBundle.Write(_release.Entries().Where(e => set.Contains(e.Name[(_release.Root.Length + 1)..])).ToList()));
        File.WriteAllBytes(AppJson, Descriptor(_release, [new DeltaBase(BaseVersion, BaseBuildId)]).ToUtf8Bytes());
        WriteFolder(BaseFolder, _base);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A scratch folder in the temp folder: a leftover is harmless.
        }
    }

    private string ReleaseZip => Path.Combine(_dir, BundleFormat.ZipName("0.5.0"));

    private string Manifest => Path.Combine(_dir, BundleFormat.OuterManifestName("0.5.0"));

    private string AppZip => Path.Combine(_dir, BundleFormat.DeltaZipName("0.5.0"));

    private string AppJson => Path.Combine(_dir, BundleFormat.DeltaDescriptorName("0.5.0"));

    private string BaseFolder => Path.Combine(_dir, "base-folder");

    private string Out => Path.Combine(_dir, "composed");

    private sealed record Ran(int Exit, string Output, string Error);

    private static Ran Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = Cli.Run(args, output, error);
        return new Ran(exit, output.ToString(), error.ToString());
    }

    private static DeltaDescriptor Descriptor(TestBundle release, IEnumerable<DeltaBase> bases) =>
        new(release.Version, release.BuildId, TestBundle.Sha(release.Outer().ToUtf8Bytes()), bases, Carried.Order(StringComparer.Ordinal));

    private static void WriteFolder(string folder, TestBundle bundle)
    {
        foreach (var (name, data) in bundle.Files)
        {
            var path = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, data);
        }

        File.WriteAllBytes(Path.Combine(folder, BundleFormat.InnerManifestName), bundle.InnerBytes());
    }

    /// <summary>A SHA256.txt of the given files, in the order given (the shape publish.ps1 writes: 64 hex digits, two spaces, the name, LF).</summary>
    private string List(params (string Name, string Path)[] lines)
    {
        var path = Path.Combine(_dir, "SHA256-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, string.Concat(lines.Select(l => Sha256List.HashFile(l.Path) + "  " + l.Name + "\n")), new UTF8Encoding(false));
        return path;
    }

    private string TwoLines() => List((BundleFormat.ZipName("0.5.0"), ReleaseZip), (BundleFormat.OuterManifestName("0.5.0"), Manifest));

    private string FourLines() => List(
        (BundleFormat.ZipName("0.5.0"), ReleaseZip),
        (BundleFormat.OuterManifestName("0.5.0"), Manifest),
        (BundleFormat.DeltaZipName("0.5.0"), AppZip),
        (BundleFormat.DeltaDescriptorName("0.5.0"), AppJson));

    private Ran ZipCheck(string list, params string[] more) =>
        Run(["zip", ReleaseZip, Manifest, "0.5.0", "--floor", "this-build", "--sha256", list, .. more]);

    // ------------------------------------------------------------------------------------------------------------------- zip --sha256 (S9)

    [Fact]
    public void The_zip_check_takes_the_two_name_list_of_today()
    {
        var ran = ZipCheck(TwoLines());
        Assert.Equal(0, ran.Exit);
        Assert.StartsWith("OK: ", ran.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_zip_check_takes_the_four_name_list_when_the_two_delta_files_are_named_and_are_the_real_ones()
    {
        var ran = ZipCheck(FourLines(), "--delta-zip", AppZip, "--delta-json", AppJson);
        Assert.Equal(0, ran.Exit);
        Assert.StartsWith("OK: ", ran.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_four_name_list_without_the_two_options_is_refused_and_says_what_is_missing()
    {
        var ran = ZipCheck(FourLines());
        Assert.Equal(1, ran.Exit);
        Assert.Contains("FAIL HashMismatch", ran.Error);
        Assert.Contains("--delta-zip", ran.Error);
    }

    [Fact]
    public void A_list_of_one_three_or_five_names_is_refused_with_the_options_and_without()
    {
        var one = List((BundleFormat.ZipName("0.5.0"), ReleaseZip));
        var three = List((BundleFormat.ZipName("0.5.0"), ReleaseZip), (BundleFormat.OuterManifestName("0.5.0"), Manifest), (BundleFormat.DeltaZipName("0.5.0"), AppZip));
        var five = List(
            (BundleFormat.ZipName("0.5.0"), ReleaseZip),
            (BundleFormat.OuterManifestName("0.5.0"), Manifest),
            (BundleFormat.DeltaZipName("0.5.0"), AppZip),
            (BundleFormat.DeltaDescriptorName("0.5.0"), AppJson),
            ("stray.txt", AppJson));
        foreach (var list in new[] { one, three, five })
        {
            Assert.Equal(1, ZipCheck(list).Exit);
            Assert.Equal(1, ZipCheck(list, "--delta-zip", AppZip, "--delta-json", AppJson).Exit);
        }
    }

    [Fact]
    public void A_stray_name_in_the_place_of_one_of_the_four_is_refused()
    {
        var list = List(
            (BundleFormat.ZipName("0.5.0"), ReleaseZip),
            (BundleFormat.OuterManifestName("0.5.0"), Manifest),
            (BundleFormat.DeltaZipName("0.5.0"), AppZip),
            ("stray.txt", AppJson));
        var ran = ZipCheck(list, "--delta-zip", AppZip, "--delta-json", AppJson);
        Assert.Equal(1, ran.Exit);
        Assert.Contains("FAIL HashMismatch", ran.Error);
    }

    [Fact]
    public void The_two_delta_options_go_together_and_need_the_list()
    {
        Assert.Equal(2, ZipCheck(FourLines(), "--delta-zip", AppZip).Exit);
        Assert.Equal(2, ZipCheck(FourLines(), "--delta-json", AppJson).Exit);
        Assert.Equal(2, Run("zip", ReleaseZip, Manifest, "0.5.0", "--floor", "this-build", "--delta-zip", AppZip, "--delta-json", AppJson).Exit);
    }

    [Fact]
    public void The_delta_options_with_a_two_name_list_are_refused_because_the_list_has_no_line_for_them()
    {
        var ran = ZipCheck(TwoLines(), "--delta-zip", AppZip, "--delta-json", AppJson);
        Assert.Equal(1, ran.Exit);
        Assert.Contains("HashMismatch", ran.Error);
    }

    [Fact]
    public void A_delta_file_that_is_not_the_one_the_list_has_is_refused_the_zip_and_the_json_each()
    {
        var list = FourLines();
        var changedZip = Path.Combine(_dir, "other.app.zip");
        File.WriteAllBytes(changedZip, [.. File.ReadAllBytes(AppZip), 0]);
        var changedJson = Path.Combine(_dir, "other.app.json");
        File.WriteAllBytes(changedJson, [.. File.ReadAllBytes(AppJson), (byte)'\n']);
        var first = ZipCheck(list, "--delta-zip", changedZip, "--delta-json", AppJson);
        Assert.Equal(1, first.Exit);
        Assert.Contains("not the real one", first.Error);
        var second = ZipCheck(list, "--delta-zip", AppZip, "--delta-json", changedJson);
        Assert.Equal(1, second.Exit);
        Assert.Contains("not the real one", second.Error);
    }

    // ------------------------------------------------------------------------------------------------------------------- base (S19)

    private (string Zip, string Manifest) BaseFiles(Action<TestBundle>? edit = null)
    {
        edit?.Invoke(_base);
        var zip = Path.Combine(_dir, "base-" + BundleFormat.ZipName(BaseVersion));
        var manifest = Path.Combine(_dir, "base-" + BundleFormat.OuterManifestName(BaseVersion));
        File.WriteAllBytes(zip, _base.Zip());
        File.WriteAllBytes(manifest, _base.Outer().ToUtf8Bytes());
        return (zip, manifest);
    }

    private static string BaseList(string dir, string zip, string manifest, params (string Name, string Path)[] more)
    {
        var path = Path.Combine(dir, "base-SHA256-" + Guid.NewGuid().ToString("N") + ".txt");
        var lines = new List<(string Name, string Path)> { (BundleFormat.ZipName(BaseVersion), zip), (BundleFormat.OuterManifestName(BaseVersion), manifest) };
        lines.AddRange(more);
        File.WriteAllText(path, string.Concat(lines.Select(l => Sha256List.HashFile(l.Path) + "  " + l.Name + "\n")), new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void A_base_with_a_two_name_list_passes_and_a_four_name_list_with_the_delta_names_passes_too()
    {
        var (zip, manifest) = BaseFiles();
        var two = Run("base", zip, manifest, BaseVersion, "--sha256", BaseList(_dir, zip, manifest));
        Assert.Equal(0, two.Exit);
        Assert.StartsWith("OK: ", two.Output, StringComparison.Ordinal);

        // The earlier release's own delta files are not downloaded and not checked here: the names only have to be the ones its list would have.
        var four = Run("base", zip, manifest, BaseVersion, "--sha256", BaseList(_dir, zip, manifest, (BundleFormat.DeltaZipName(BaseVersion), AppZip), (BundleFormat.DeltaDescriptorName(BaseVersion), AppJson)));
        Assert.Equal(0, four.Exit);
    }

    [Fact]
    public void A_base_takes_no_floor_and_its_floor_is_empty()
    {
        var (zip, manifest) = BaseFiles(b => b.Files.Remove("PCMieru.Swap.exe"));
        var list = BaseList(_dir, zip, manifest);

        // An old release from before the swapper was shipped is a base all the same (a deliberate trust decision of the design): the empty floor.
        Assert.Equal(0, Run("base", zip, manifest, BaseVersion, "--sha256", list).Exit);

        foreach (var floor in new[] { "full", "this-build", "partial" })
        {
            Assert.Equal(2, Run("base", zip, manifest, BaseVersion, "--sha256", list, "--floor", floor).Exit);
        }

        // The same zip against the full floor of the zip check does fail, so the trial above is not an accident of the fixture.
        var checkedWithFloor = Run("zip", zip, manifest, BaseVersion, "--floor", "full");
        Assert.Equal(1, checkedWithFloor.Exit);
        Assert.Contains("FloorMissing", checkedWithFloor.Error);
    }

    [Fact]
    public void A_base_without_the_list_is_a_mistake_of_the_command_line()
    {
        var (zip, manifest) = BaseFiles();
        Assert.Equal(2, Run("base", zip, manifest, BaseVersion).Exit);
    }

    [Fact]
    public void A_base_whose_list_has_three_names_a_stray_name_or_the_wrong_hash_is_refused()
    {
        var (zip, manifest) = BaseFiles();
        var three = BaseList(_dir, zip, manifest, (BundleFormat.DeltaZipName(BaseVersion), AppZip));
        Assert.Equal(1, Run("base", zip, manifest, BaseVersion, "--sha256", three).Exit);

        var stray = BaseList(_dir, zip, manifest, ("stray.txt", AppZip));
        Assert.Equal(1, Run("base", zip, manifest, BaseVersion, "--sha256", stray).Exit);

        var wrong = Path.Combine(_dir, "wrong.txt");
        File.WriteAllText(wrong, new string('0', 64) + "  " + BundleFormat.ZipName(BaseVersion) + "\n" + Sha256List.HashFile(manifest) + "  " + BundleFormat.OuterManifestName(BaseVersion) + "\n");
        var ran = Run("base", zip, manifest, BaseVersion, "--sha256", wrong);
        Assert.Equal(1, ran.Exit);
        Assert.Contains("not the real one", ran.Error);
    }

    [Fact]
    public void A_base_zip_that_does_not_match_its_manifest_is_refused()
    {
        var (zip, manifest) = BaseFiles();
        var damaged = File.ReadAllBytes(zip);
        // A flipped byte in the middle of the stored data of an entry: the list is made after the damage, so it is the manifest that says no.
        damaged[damaged.Length / 3] ^= 0xFF;
        File.WriteAllBytes(zip, damaged);
        var ran = Run("base", zip, manifest, BaseVersion, "--sha256", BaseList(_dir, zip, manifest));
        Assert.Equal(1, ran.Exit);
        Assert.StartsWith("FAIL ", ran.Error, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------- delta

    [Fact]
    public void The_delta_check_passes_a_delta_of_this_release()
    {
        var ran = Run("delta", AppZip, AppJson, Manifest, "0.5.0");
        Assert.Equal(0, ran.Exit);
        Assert.StartsWith("OK: ", ran.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_delta_check_refuses_a_descriptor_made_for_another_manifest()
    {
        var other = _release.Outer().ToUtf8Bytes().Concat("\n"u8.ToArray()).ToArray();
        var otherManifest = Path.Combine(_dir, "other.manifest.json");
        File.WriteAllBytes(otherManifest, other);
        var ran = Run("delta", AppZip, AppJson, otherManifest, "0.5.0");
        Assert.Equal(1, ran.Exit);
        Assert.StartsWith("FAIL ", ran.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void The_delta_check_refuses_a_delta_zip_that_lacks_a_file_the_descriptor_names_or_has_one_it_does_not()
    {
        var lacking = Path.Combine(_dir, "lacking.app.zip");
        File.WriteAllBytes(lacking, TestBundle.Write(_release.Entries().Where(e => e.Name.EndsWith("NOTICE.txt", StringComparison.Ordinal) || e.Name.EndsWith(BundleFormat.InnerManifestName, StringComparison.Ordinal)).ToList()));
        Assert.Equal(1, Run("delta", lacking, AppJson, Manifest, "0.5.0").Exit);

        var extra = Path.Combine(_dir, "extra.app.zip");
        var set = new HashSet<string>([.. Carried, "LICENSE"], StringComparer.Ordinal);
        File.WriteAllBytes(extra, TestBundle.Write(_release.Entries().Where(e => set.Contains(e.Name[(_release.Root.Length + 1)..])).ToList()));
        Assert.Equal(1, Run("delta", extra, AppJson, Manifest, "0.5.0").Exit);
    }

    [Fact]
    public void The_delta_check_refuses_a_descriptor_with_a_base_that_is_not_older()
    {
        var descriptor = Path.Combine(_dir, "same.app.json");
        File.WriteAllBytes(descriptor, Descriptor(_release, [new DeltaBase("0.5.0", BaseBuildId)]).ToUtf8Bytes());
        Assert.Equal(1, Run("delta", AppZip, descriptor, Manifest, "0.5.0").Exit);
    }

    [Fact]
    public void The_delta_check_is_a_mistake_of_the_command_line_with_the_wrong_number_of_arguments()
    {
        Assert.Equal(2, Run("delta", AppZip, AppJson, Manifest).Exit);
    }

    // ------------------------------------------------------------------------------------------------------------------- compose

    private Ran Compose(string? baseFolder = null, string? list = null, string? app = null, string? json = null, string? manifest = null, string? outFolder = null) =>
        Run("compose", "--base", baseFolder ?? BaseFolder, "--delta", app ?? AppZip, "--descriptor", json ?? AppJson, "--manifest", manifest ?? Manifest, "--sha256", list ?? FourLines(), "--out", outFolder ?? Out);

    private static Dictionary<string, byte[]> TreeBytes(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllBytes, StringComparer.Ordinal);

    [Fact]
    public void A_compose_of_the_base_and_the_delta_is_the_full_release_byte_for_byte()
    {
        var ran = Compose();
        Assert.True(ran.Exit == 0, ran.Error);
        Assert.StartsWith("OK: ", ran.Output, StringComparison.Ordinal);

        var expanded = Path.Combine(_dir, "expanded");
        ZipFile.ExtractToDirectory(ReleaseZip, expanded);
        var full = TreeBytes(Path.Combine(expanded, _release.Root));
        var composed = TreeBytes(Out);
        Assert.Equal(full.Keys.Order(StringComparer.Ordinal), composed.Keys.Order(StringComparer.Ordinal));
        Assert.True(full.Count >= 10, "the fixture has files");
        foreach (var (name, data) in full)
        {
            Assert.True(data.AsSpan().SequenceEqual(composed[name]), name);
        }
    }

    [Fact]
    public void A_compose_needs_all_six_options_and_takes_each_once()
    {
        Assert.Equal(2, Run("compose").Exit);
        Assert.Equal(2, Run("compose", "--base", BaseFolder, "--delta", AppZip, "--descriptor", AppJson, "--manifest", Manifest, "--sha256", FourLines()).Exit);
        Assert.Equal(2, Run("compose", "--base", BaseFolder, "--base", BaseFolder, "--delta", AppZip, "--descriptor", AppJson, "--manifest", Manifest, "--sha256", FourLines(), "--out", Out).Exit);
        Assert.Equal(2, Run("compose", "--base", BaseFolder, "--delta", AppZip, "--descriptor", AppJson, "--manifest", Manifest, "--sha256", FourLines(), "--out", Out, "--floor", "full").Exit);
        Assert.False(Directory.Exists(Out));
    }

    [Fact]
    public void A_compose_into_a_folder_that_is_not_empty_is_a_mistake_of_the_command_line()
    {
        Directory.CreateDirectory(Out);
        File.WriteAllBytes(Path.Combine(Out, "left.txt"), [1]);
        var ran = Compose();
        Assert.Equal(2, ran.Exit);
        Assert.Contains("--out", ran.Error);
    }

    [Fact]
    public void A_compose_into_an_empty_folder_is_fine()
    {
        Directory.CreateDirectory(Out);
        Assert.Equal(0, Compose().Exit);
    }

    [Fact]
    public void A_compose_with_a_flipped_byte_in_a_file_that_is_copied_forward_says_no()
    {
        // The trial of the proof: if this passed, the proof of a release could not tell a damaged base from a good one.
        Assert.DoesNotContain("LICENSE", Carried);
        var copied = Path.Combine(BaseFolder, "LICENSE");
        var data = File.ReadAllBytes(copied);
        data[0] ^= 1;
        File.WriteAllBytes(copied, data);

        var ran = Compose();
        Assert.Equal(1, ran.Exit);
        Assert.StartsWith("FAIL NotApplicable", ran.Error, StringComparison.Ordinal);
        Assert.Contains("LICENSE", ran.Error);
    }

    [Fact]
    public void A_compose_with_a_file_missing_that_is_copied_forward_says_no()
    {
        File.Delete(Path.Combine(BaseFolder, "LICENSE"));
        var ran = Compose();
        Assert.Equal(1, ran.Exit);
        Assert.StartsWith("FAIL NotApplicable", ran.Error, StringComparison.Ordinal);
        Assert.Contains("LICENSE", ran.Error);
    }

    [Fact]
    public void A_compose_on_a_base_the_descriptor_does_not_name_says_no()
    {
        var other = new TestBundle("0.3.0") { BuildId = "99999999-2222-4333-8444-555555555555" };
        var folder = Path.Combine(_dir, "other-base");
        WriteFolder(folder, other);
        var ran = Compose(baseFolder: folder);
        Assert.Equal(1, ran.Exit);
        Assert.StartsWith("FAIL DeltaReleaseMismatch", ran.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_compose_with_a_base_folder_that_has_no_inner_manifest_says_no()
    {
        File.Delete(Path.Combine(BaseFolder, BundleFormat.InnerManifestName));
        var ran = Compose();
        Assert.Equal(1, ran.Exit);
        Assert.Contains("FAIL ", ran.Error);
    }

    [Fact]
    public void A_compose_refuses_a_delta_file_that_the_list_does_not_vouch_for()
    {
        var damaged = Path.Combine(_dir, "damaged.app.zip");
        var bytes = File.ReadAllBytes(AppZip);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(damaged, bytes);
        var list = FourLines();
        var ran = Compose(app: damaged, list: list);
        Assert.Equal(1, ran.Exit);
        Assert.StartsWith("FAIL HashMismatch", ran.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Out) && Directory.EnumerateFileSystemEntries(Out).Any());
    }

    [Fact]
    public void A_compose_needs_the_list_to_name_the_zip_too_but_does_not_open_it()
    {
        var withoutZip = List(
            (BundleFormat.OuterManifestName("0.5.0"), Manifest),
            (BundleFormat.DeltaZipName("0.5.0"), AppZip),
            (BundleFormat.DeltaDescriptorName("0.5.0"), AppJson));
        Assert.Equal(1, Compose(list: withoutZip).Exit);

        // The zip line is a line of the list and nothing more: the zip is not an input of the compose.
        File.Delete(ReleaseZip);
        Assert.Equal(1, Compose(list: withoutZip).Exit);
    }

    [Fact]
    public void A_compose_uses_the_descriptors_files_and_not_the_ones_the_zip_happens_to_carry()
    {
        var withExtra = Path.Combine(_dir, "extra.app.zip");
        var set = new HashSet<string>([.. Carried, "LICENSE"], StringComparer.Ordinal);
        File.WriteAllBytes(withExtra, TestBundle.Write(_release.Entries().Where(e => set.Contains(e.Name[(_release.Root.Length + 1)..])).ToList()));
        var list = List(
            (BundleFormat.ZipName("0.5.0"), ReleaseZip),
            (BundleFormat.OuterManifestName("0.5.0"), Manifest),
            (BundleFormat.DeltaZipName("0.5.0"), withExtra),
            (BundleFormat.DeltaDescriptorName("0.5.0"), AppJson));
        var ran = Compose(app: withExtra, list: list);
        Assert.Equal(1, ran.Exit);
        Assert.StartsWith("FAIL ", ran.Error, StringComparison.Ordinal);
    }
}
