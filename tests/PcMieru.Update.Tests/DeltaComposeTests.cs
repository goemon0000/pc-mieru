using System.Diagnostics;
using System.Text;
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;
using PcMieru.Update.Staging;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Tests;

/// <summary>
/// The library part of the delta stage (WP5 design 3.2 steps 1, 5, 6, 7 and the classification of I9): <see cref="DeltaCompose"/>. The tests that need a release use a
/// <see cref="TestBundle"/> as the release and a changed copy of it as the installed base on a real folder; the copy-forward tests use a small folder of their own.
/// </summary>
public class DeltaComposeTests
{
    /// <summary>What the delta carries in the fixture (the rest is copied forward). The inner manifest always differs between two builds.</summary>
    private static readonly string[] Carried = ["NOTICE.txt", BundleFormat.InnerManifestName, "System.Runtime.dll", "ja/PcMieru.Core.resources.dll"];

    // --------------------------------------------------------------------------------------------------------------------- fixtures

    private static string NewFolder(string kind)
    {
        var path = Path.Combine(Path.GetTempPath(), "pcmieru-update-tests-" + kind + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A scratch folder in the temp folder: a leftover is harmless.
        }
    }

    private static void Put(string root, string name, byte[] data)
    {
        var full = TxPaths.Under(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, data);
    }

    private static byte[] Read(string root, string name) => File.ReadAllBytes(TxPaths.Under(root, name));

    private static List<string> TreeOf(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

    private static bool MakeJunction(string link, string target)
    {
        var info = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        return BoundedProcess.Run(info).ExitCode == 0;
    }

    /// <summary>A release (0.5.0), its installed base (0.4.0: the same bytes except the <see cref="Carried"/> files) on a real folder, an empty stage folder, and what is built from them.</summary>
    private sealed class Rig : IDisposable
    {
        public Rig()
        {
            Release = new TestBundle("0.5.0");
            Base = new TestBundle("0.4.0") { BuildId = "11111111-2222-4333-8444-555555555555" };
            foreach (var (name, data) in Release.Files)
            {
                if (!Carried.Contains(name))
                {
                    Base.Files[name] = data;
                }
            }

            Base.Files["System.Runtime.dll"] = Encoding.ASCII.GetBytes(new string('q', 3000));
            Base.Files["NOTICE.txt"] = Encoding.ASCII.GetBytes("old notice");
            Base.Files["ja/PcMieru.Core.resources.dll"] = Encoding.ASCII.GetBytes("old ja satellite");
            Outer = Release.Outer();
            Record = InstalledRecord.FromBundle(Base.Inner(), Base.InnerBytes());
            Descriptor = new DeltaDescriptor(Release.Version, Release.BuildId, TestBundle.Sha(Outer.ToUtf8Bytes()), [new DeltaBase(Base.Version, Base.BuildId)], Carried.Order(StringComparer.Ordinal));

            Installed = NewFolder("installed");
            Stage = NewFolder("stage");
            foreach (var (name, data) in Base.Files)
            {
                Put(Installed, name, data);
            }

            Put(Installed, BundleFormat.InnerManifestName, Base.InnerBytes());
        }

        public TestBundle Release { get; }

        public TestBundle Base { get; }

        public BundleManifest Outer { get; }

        public InstalledRecord Record { get; }

        public DeltaDescriptor Descriptor { get; }

        public string Installed { get; }

        public string Stage { get; }

        public DeltaPlan Plan() => DeltaCompose.Plan(Outer, Descriptor, Record);

        /// <summary>The delta zip of the release: the carried files only.</summary>
        public byte[] Zip()
        {
            var set = new HashSet<string>(Carried, StringComparer.Ordinal);
            return TestBundle.Write(Release.Entries().Where(e => set.Contains(e.Name[(Release.Root.Length + 1)..])).ToList());
        }

        public BundleResult Extract(byte[]? zip = null, CancellationToken ct = default)
        {
            using var stream = new MemoryStream(zip ?? Zip());
            return BundleZip.ExtractSubset(stream, Release.Version, Outer, Descriptor.Files, Limits.Default, DeltaCompose.CreateInto(Stage, ct));
        }

        public void Dispose()
        {
            Delete(Installed);
            Delete(Stage);
        }
    }

    /// <summary>A pair of small folders for the copy-forward tests, and the items for the files put into the installed one.</summary>
    private sealed class Mini : IDisposable
    {
        public Mini()
        {
            Installed = NewFolder("mini-installed");
            Stage = NewFolder("mini-stage");
        }

        public string Installed { get; }

        public string Stage { get; }

        public DeltaCopy Add(string name, byte[] data)
        {
            Put(Installed, name, data);
            return Item(name, data);
        }

        public static DeltaCopy Item(string name, byte[] data) => new(name, data.Length, TestBundle.Sha(data));

        public DeltaStep Copy(IReadOnlyList<DeltaCopy> items, CancellationToken ct = default, IProgress<long>? progress = null, Func<string, Stream>? open = null, Func<string, string>? destination = null) =>
            DeltaCompose.CopyForward(items, Installed, Stage, ct, progress, open, destination);

        public void Dispose()
        {
            Delete(Installed);
            Delete(Stage);
        }
    }

    private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] Pattern(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    // ------------------------------------------------------------------------------------------------------------------------- plan

    [Fact]
    public void A_plan_copies_forward_every_file_the_delta_does_not_carry_with_the_outer_manifests_bytes()
    {
        using var rig = new Rig();
        var plan = rig.Plan();
        Assert.True(plan.Verdict.Ok, plan.Verdict.Detail);
        Assert.Equal(rig.Outer.Files.Count - Carried.Length, plan.CopyForward.Count);
        Assert.All(plan.CopyForward, c => Assert.DoesNotContain(c.Path, Carried));
        foreach (var copy in plan.CopyForward)
        {
            var line = rig.Outer.Files.Single(f => f.Path == copy.Path);
            Assert.Equal(line.Bytes, copy.Bytes);
            Assert.Equal(line.Sha256, copy.Sha256);
        }

        Assert.Contains(plan.CopyForward, c => c.Path == BundleFormat.GateFileName);
    }

    [Fact]
    public void A_plan_without_a_record_is_not_applicable()
    {
        using var rig = new Rig();
        var plan = DeltaCompose.Plan(rig.Outer, rig.Descriptor, null);
        Assert.False(plan.Verdict.Ok);
        Assert.Equal(DeltaReason.NotApplicable, plan.Verdict.Reason);
        Assert.Empty(plan.CopyForward);
    }

    [Fact]
    public void A_file_the_record_lacks_or_has_with_other_bytes_makes_the_plan_not_applicable()
    {
        using var rig = new Rig();

        foreach (var name in new[] { "LICENSE", "pcmi.exe", BundleFormat.GateFileName })
        {
            var without = new InstalledRecord("0.4.0", rig.Base.BuildId, rig.Record.Files.Where(f => f.Path != name));
            var plan = DeltaCompose.Plan(rig.Outer, rig.Descriptor, without);
            Assert.Equal(DeltaReason.NotApplicable, plan.Verdict.Reason);
            Assert.Contains(name, plan.Verdict.Detail); // S7: the gate file missing from the install is refused before a byte is downloaded
        }

        var otherHash = new InstalledRecord("0.4.0", rig.Base.BuildId, rig.Record.Files.Select(f => f.Path == "LICENSE" ? f with { Sha256 = new string('0', 64) } : f));
        Assert.Equal(DeltaReason.NotApplicable, DeltaCompose.Plan(rig.Outer, rig.Descriptor, otherHash).Verdict.Reason);

        var otherLength = new InstalledRecord("0.4.0", rig.Base.BuildId, rig.Record.Files.Select(f => f.Path == "LICENSE" ? f with { Bytes = f.Bytes + 1 } : f));
        Assert.Equal(DeltaReason.NotApplicable, DeltaCompose.Plan(rig.Outer, rig.Descriptor, otherLength).Verdict.Reason);
    }

    [Fact]
    public void A_record_that_spells_a_name_in_other_letters_is_not_the_same_ordinal_path()
    {
        // InstalledRecord.TryGet ignores case (as the file system does); the plan must not: the manifest's spelling is what is copied to.
        using var rig = new Rig();
        var respelled = new InstalledRecord("0.4.0", rig.Base.BuildId, rig.Record.Files.Select(f => f.Path == "LICENSE" ? f with { Path = "license" } : f));
        Assert.True(respelled.TryGet("LICENSE", out _));
        var plan = DeltaCompose.Plan(rig.Outer, rig.Descriptor, respelled);
        Assert.Equal(DeltaReason.NotApplicable, plan.Verdict.Reason);
        Assert.Contains("LICENSE", plan.Verdict.Detail);
    }

    [Fact]
    public void A_descriptor_that_omits_a_file_that_changed_is_not_applicable_on_the_client()
    {
        // S3: the delta forgot NOTICE.txt (it changed). The installed one is the old one, so the copy would be the wrong file: the plan says so before the download.
        using var rig = new Rig();
        var forgetful = new DeltaDescriptor(rig.Descriptor.Version, rig.Descriptor.BuildId, rig.Descriptor.ManifestSha256, rig.Descriptor.Bases, rig.Descriptor.Files.Where(f => f != "NOTICE.txt"));
        var plan = DeltaCompose.Plan(rig.Outer, forgetful, rig.Record);
        Assert.Equal(DeltaReason.NotApplicable, plan.Verdict.Reason);
        Assert.Contains("NOTICE.txt", plan.Verdict.Detail);
    }

    [Fact]
    public void Extra_files_in_the_record_and_in_the_folder_do_not_matter_to_the_plan()
    {
        using var rig = new Rig();
        var more = new InstalledRecord("0.4.0", rig.Base.BuildId, rig.Record.Files.Append(new InstalledFile("OLD.dll", 3, new string('a', 64))));
        var plan = DeltaCompose.Plan(rig.Outer, rig.Descriptor, more);
        Assert.True(plan.Verdict.Ok, plan.Verdict.Detail);
        Assert.DoesNotContain(plan.CopyForward, c => c.Path == "OLD.dll");
    }

    [Fact]
    public void The_plan_asks_for_its_arguments()
    {
        using var rig = new Rig();
        Assert.Throws<ArgumentNullException>(() => DeltaCompose.Plan(null!, rig.Descriptor, rig.Record));
        Assert.Throws<ArgumentNullException>(() => DeltaCompose.Plan(rig.Outer, null!, rig.Record));
    }

    // ------------------------------------------------------------------------------------------------------------------ the whole compose

    [Fact]
    public void A_stage_of_the_extracted_subset_and_the_copied_forward_files_is_the_release()
    {
        using var rig = new Rig();
        var plan = rig.Plan();
        Assert.True(plan.Verdict.Ok);

        var extracted = rig.Extract();
        Assert.True(extracted.Ok, extracted.ToString());
        Assert.True(DeltaCompose.FromExtraction(extracted, ioFailureSeen: false).Ok);
        Assert.True(DeltaCompose.FromExtraction(extracted, ioFailureSeen: true).Ok); // a pass is a pass whatever the stream did

        var progress = new Counter();
        var copied = DeltaCompose.CopyForward(plan.CopyForward, rig.Installed, rig.Stage, CancellationToken.None, progress);
        Assert.True(copied.Ok, copied.Detail);
        Assert.Equal(plan.CopyForward.Sum(c => c.Bytes), progress.Total);

        var composed = DeltaCompose.CheckComposed(rig.Stage, rig.Release.Version, rig.Outer);
        Assert.True(composed.Ok, composed.Detail);

        Assert.Equal(rig.Outer.Files.Select(f => f.Path).Order(StringComparer.Ordinal), TreeOf(rig.Stage));
        foreach (var file in rig.Release.Files)
        {
            Assert.Equal(file.Value, Read(rig.Stage, file.Key));
        }

        Assert.Equal(rig.Release.InnerBytes(), Read(rig.Stage, BundleFormat.InnerManifestName));
    }

    private sealed class Counter : IProgress<long>
    {
        public long Total { get; private set; }

        public void Report(long value) => Total += value;
    }

    [Fact]
    public void A_broken_delta_is_broken_and_not_a_fault_of_the_install()
    {
        using var rig = new Rig();
        // NOTICE.txt is deflated in the usual zip, so flip a byte in the stored form: a stored zip of the same entries.
        var set = new HashSet<string>(Carried, StringComparer.Ordinal);
        var stored = TestBundle.WriteStored(rig.Release.Entries().Where(e => set.Contains(e.Name[(rig.Release.Root.Length + 1)..])).ToList());
        var at = stored.AsSpan().IndexOf(Bytes("notice"));
        Assert.True(at > 0);
        stored[at] ^= 0x01;

        var extracted = rig.Extract(stored);
        Assert.False(extracted.Ok);
        var step = DeltaCompose.FromExtraction(extracted, ioFailureSeen: false);
        Assert.Equal(DeltaReason.Broken, step.Reason);
        Assert.Contains("NOTICE.txt", step.Detail);
        Assert.Equal(DeltaReason.Transient, DeltaCompose.FromExtraction(extracted, ioFailureSeen: true).Reason); // the same refusal after an I/O failure is not the delta's
    }

    // -------------------------------------------------------------------------------------------------------------- the create callback

    [Fact]
    public void The_create_callback_writes_under_the_stage_and_makes_its_folders()
    {
        using var mini = new Mini();
        var create = DeltaCompose.CreateInto(mini.Stage, CancellationToken.None);
        using (var stream = create("ja/PcMieru.Core.resources.dll"))
        {
            stream.Write([1, 2, 3]);
        }

        Assert.Equal<byte[]>([1, 2, 3], Read(mini.Stage, "ja/PcMieru.Core.resources.dll"));
    }

    [Theory]
    [InlineData("../x.dll")]
    [InlineData("a/../../x.dll")]
    [InlineData("..\\x.dll")]
    [InlineData("C:/x.dll")]
    [InlineData("C:\\Windows\\x.dll")]
    [InlineData("//server/share/x.dll")]
    public void A_name_that_leaves_the_stage_throws_the_containment_exception_and_writes_nothing(string name)
    {
        // its own parent folder: the temp folder is shared with tests that run at the same time
        var outside = NewFolder("parent");
        try
        {
            var stage = Path.Combine(outside, "stage");
            Directory.CreateDirectory(stage);
            var create = DeltaCompose.CreateInto(stage, CancellationToken.None);
            Assert.Throws<StageContainmentException>(() => create(name));
            Assert.Empty(Directory.EnumerateFileSystemEntries(stage));
            Assert.Equal([stage], Directory.EnumerateFileSystemEntries(outside));
        }
        finally
        {
            Delete(outside);
        }
    }

    [Fact]
    public void A_name_that_is_the_stage_folder_itself_or_a_sibling_with_the_same_prefix_is_outside()
    {
        using var mini = new Mini();
        var sibling = mini.Stage + "-sibling";
        Directory.CreateDirectory(sibling);
        try
        {
            var create = DeltaCompose.CreateInto(mini.Stage, CancellationToken.None);
            Assert.Throws<StageContainmentException>(() => create("../" + Path.GetFileName(sibling) + "/x.dll"));
            Assert.Empty(Directory.EnumerateFileSystemEntries(sibling));
        }
        finally
        {
            Delete(sibling);
        }
    }

    [Theory]
    [InlineData("..\\x.dll")]
    [InlineData("a\\..\\..\\x.dll")]
    [InlineData("a/../../x.dll")]
    public void On_an_extended_length_stage_a_dot_dot_is_folded_before_the_text_is_compared_so_it_cannot_pass_as_inside(string name)
    {
        // A stage folder is an extended-length path (\\?\ ...), where the OS does not fold "..": a plain text comparison of the unfolded path would call "stage\..\x.dll" inside.
        var parent = NewFolder("parent");
        try
        {
            var stage = Path.Combine(parent, "stage");
            Directory.CreateDirectory(stage);
            var create = DeltaCompose.CreateInto(@"\\?\" + stage, CancellationToken.None);
            var raised = Assert.Throws<StageContainmentException>(() => create(name));
            Assert.Contains("outside the stage", raised.Message);
            Assert.Empty(Directory.EnumerateFileSystemEntries(stage));
            Assert.Equal([stage], Directory.EnumerateFileSystemEntries(parent));
        }
        finally
        {
            Delete(parent);
        }
    }

    [Theory]
    [InlineData("x.dll:stream")]
    [InlineData("x.")]
    [InlineData("x.dll.")]
    [InlineData("CON")]
    [InlineData("nul.dll")]
    [InlineData("a b.dll")]
    public void A_name_the_text_check_passes_but_a_bundle_may_not_have_is_refused_and_writes_nothing(string name)
    {
        using var mini = new Mini();
        var create = DeltaCompose.CreateInto(mini.Stage, CancellationToken.None);

        var raised = Assert.Throws<StageContainmentException>(() => create(name));

        Assert.Contains("is not a name a bundle may have", raised.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(mini.Stage));
        Assert.Equal(DeltaReason.Broken, DeltaCompose.Classify(raised, CancellationToken.None));
    }

    [Fact]
    public void A_drive_relative_name_is_refused_by_both_steps_whichever_check_sees_it_first()
    {
        // Path.GetFullPath reads "f:ads" as a drive-relative path, so the text comparison already calls it outside; the name check is behind it.
        using var mini = new Mini();
        var create = DeltaCompose.CreateInto(mini.Stage, CancellationToken.None);
        Assert.Throws<StageContainmentException>(() => create("f:ads"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(mini.Stage));

        var step = mini.Copy([new DeltaCopy("f:ads", 1, new string('0', 64))]);
        Assert.False(step.Ok);
        Assert.Empty(TreeOf(mini.Stage));
    }

    [Theory]
    [InlineData("x.dll:stream")]
    [InlineData("x.")]
    [InlineData("CON")]
    [InlineData("nul.dll")]
    public void A_copy_item_with_a_name_a_bundle_may_not_have_is_Internal_before_anything_is_opened(string name)
    {
        using var mini = new Mini();
        var good = mini.Add("ok.dll", Pattern(10, 8));
        var opened = new List<string>();

        var step = mini.Copy([good, new DeltaCopy(name, 1, new string('0', 64))], open: path =>
        {
            opened.Add(path);
            return new MemoryStream();
        });

        Assert.Equal(DeltaReason.Internal, step.Reason);
        Assert.Contains("is not a name a bundle may have", step.Detail);
        Assert.Empty(opened);
        Assert.Empty(TreeOf(mini.Stage));
    }

    [Theory]
    [InlineData("..\\x.dll")]
    [InlineData("a\\..\\..\\x.dll")]
    public void On_extended_length_roots_a_dot_dot_source_is_outside_the_installed_folder(string name)
    {
        using var mini = new Mini();
        var opened = new List<string>();

        var step = DeltaCompose.CopyForward([new DeltaCopy(name, 1, new string('0', 64))], @"\\?\" + mini.Installed, @"\\?\" + mini.Stage, CancellationToken.None, null, path =>
        {
            opened.Add(path);
            return new MemoryStream();
        });

        Assert.Equal(DeltaReason.NotApplicable, step.Reason);
        Assert.Contains("outside the installed folder", step.Detail);
        Assert.Empty(opened);
        Assert.Empty(TreeOf(mini.Stage));
    }

    [Fact]
    public void On_an_extended_length_stage_a_dot_dot_destination_is_outside_the_stage()
    {
        using var mini = new Mini();
        var item = mini.Add("a.dll", Pattern(10, 11));
        var stage = @"\\?\" + mini.Stage;
        var escaped = Path.Combine(Path.GetDirectoryName(mini.Stage)!, "pcmieru-update-tests-escaped-" + Guid.NewGuid().ToString("N"));
        var opened = new List<string>();

        var step = DeltaCompose.CopyForward([item], mini.Installed, stage, CancellationToken.None, null, path =>
        {
            opened.Add(path);
            return new MemoryStream(Read(mini.Installed, "a.dll"));
        }, _ => Path.Combine(stage, "..", Path.GetFileName(escaped), "a.dll"));

        Assert.Equal(DeltaReason.Internal, step.Reason);
        Assert.Contains("outside the stage", step.Detail);
        Assert.Empty(opened);
        Assert.False(Directory.Exists(escaped));
    }

    /// <summary>The folder as the extended-length UNC form of the same place (<c>\\?\UNC\localhost\C$\...</c>): the prefix the containment check strips is a different one.</summary>
    private static string ExtendedUnc(string folder) => @"\\?\UNC\localhost\" + folder[0] + "$" + folder[2..];

    [Theory]
    [InlineData("..\\x.dll")]
    [InlineData("a\\..\\..\\x.dll")]
    public void On_an_extended_length_UNC_stage_a_dot_dot_cannot_pass_as_inside_either(string name)
    {
        using var mini = new Mini();
        var create = DeltaCompose.CreateInto(ExtendedUnc(mini.Stage), CancellationToken.None);

        var raised = Assert.Throws<StageContainmentException>(() => create(name));

        Assert.Contains("outside the stage", raised.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(mini.Stage));
    }

    [Fact]
    public void On_extended_length_UNC_roots_a_dot_dot_source_and_a_dot_dot_destination_are_outside()
    {
        using var mini = new Mini();
        var item = mini.Add("a.dll", Pattern(10, 12));
        var opened = new List<string>();
        Func<string, Stream> open = path =>
        {
            opened.Add(path);
            return new MemoryStream();
        };

        var source = DeltaCompose.CopyForward([new DeltaCopy("..\\x.dll", 1, new string('0', 64))], ExtendedUnc(mini.Installed), ExtendedUnc(mini.Stage), CancellationToken.None, null, open);
        Assert.Equal(DeltaReason.NotApplicable, source.Reason);
        Assert.Contains("outside the installed folder", source.Detail);

        var stage = ExtendedUnc(mini.Stage);
        var destination = DeltaCompose.CopyForward([item], ExtendedUnc(mini.Installed), stage, CancellationToken.None, null, open, _ => Path.Combine(stage, "..", "escaped", "a.dll"));
        Assert.Equal(DeltaReason.Internal, destination.Reason);
        Assert.Contains("outside the stage", destination.Detail);

        Assert.Empty(opened);
        Assert.Empty(TreeOf(mini.Stage));
    }

    [Fact]
    public void A_name_with_a_NUL_is_a_containment_failure_of_the_zip_and_Broken_in_the_create_callback()
    {
        // Path.GetFullPath refuses a NUL with an ArgumentException: it must come out as the delta's own fault (the zip named it), not as a bug of ours.
        using var mini = new Mini();
        var create = DeltaCompose.CreateInto(mini.Stage, CancellationToken.None);

        var raised = Assert.Throws<StageContainmentException>(() => create("a\0b.dll"));

        Assert.Equal(DeltaReason.Broken, DeltaCompose.Classify(raised, CancellationToken.None));
        Assert.Empty(Directory.EnumerateFileSystemEntries(mini.Stage));
    }

    [Fact]
    public void A_copy_item_with_a_NUL_in_its_name_is_Internal_before_anything_is_opened()
    {
        using var mini = new Mini();
        var opened = new List<string>();

        var step = mini.Copy([new DeltaCopy("a\0b.dll", 1, new string('0', 64))], open: path =>
        {
            opened.Add(path);
            return new MemoryStream();
        });

        Assert.Equal(DeltaReason.Internal, step.Reason);
        Assert.Contains("is not a path", step.Detail);
        Assert.Empty(opened);
        Assert.Empty(TreeOf(mini.Stage));
    }

    [Fact]
    public void The_create_callback_refuses_a_file_that_exists_and_a_cancelled_token()
    {
        using var mini = new Mini();
        Put(mini.Stage, "x.dll", [9]);
        var create = DeltaCompose.CreateInto(mini.Stage, CancellationToken.None);
        Assert.Throws<IOException>(() => create("x.dll"));
        Assert.Equal<byte[]>([9], Read(mini.Stage, "x.dll"));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => DeltaCompose.CreateInto(mini.Stage, cts.Token)("y.dll"));
        Assert.False(File.Exists(Path.Combine(mini.Stage, "y.dll")));
    }

    [Fact]
    public void A_containment_violation_of_the_zips_own_names_comes_out_of_the_subset_extraction_as_itself()
    {
        // The callback is the delta path's own code: its verdict passes through ExtractSubset (which does not catch the destination's errors) and is not a read error.
        using var rig = new Rig();
        using var stream = new MemoryStream(rig.Zip());
        var sink = new List<string>();
        var raised = Assert.Throws<StageContainmentException>(() => BundleZip.ExtractSubset(stream, rig.Release.Version, rig.Outer, rig.Descriptor.Files, Limits.Default, name =>
        {
            sink.Add(name);
            throw new StageContainmentException("outside");
        }));
        Assert.Equal("outside", raised.Message);
        Assert.Single(sink);
        Assert.Equal(DeltaReason.Broken, DeltaCompose.Classify(raised, CancellationToken.None));
    }

    // -------------------------------------------------------------------------------------------------------------------- copy-forward

    [Fact]
    public void The_copy_is_the_installed_files_bytes_and_makes_the_folders()
    {
        using var mini = new Mini();
        var a = mini.Add("PCMieru.exe", Pattern(250_000, 1));
        var b = mini.Add("ja/PcMieru.Core.resources.dll", Pattern(10, 2));
        var empty = mini.Add("NOTICE.txt", []);
        var progress = new Counter();
        var step = mini.Copy([a, b, empty], progress: progress);
        Assert.True(step.Ok, step.Detail);
        Assert.Equal(a.Bytes + b.Bytes, progress.Total);
        Assert.Equal(Read(mini.Installed, "PCMieru.exe"), Read(mini.Stage, "PCMieru.exe"));
        Assert.Equal(Read(mini.Installed, "ja/PcMieru.Core.resources.dll"), Read(mini.Stage, "ja/PcMieru.Core.resources.dll"));
        Assert.Empty(Read(mini.Stage, "NOTICE.txt"));
    }

    [Fact]
    public void A_source_that_is_not_the_recorded_file_is_not_applicable_whatever_is_wrong_with_it()
    {
        // S6 in its plain forms: the same length with other bytes, a truncated file, a zero length file, a longer file, a missing file.
        using var mini = new Mini();
        var good = Pattern(100_000, 3);
        var item = Mini.Item("a.dll", good);

        var flipped = (byte[])good.Clone();
        flipped[99_999] ^= 1;
        Put(mini.Installed, "a.dll", flipped);
        Assert.Equal(DeltaReason.NotApplicable, mini.Copy([item]).Reason);

        // (a refused copy leaves its half-written file: the run removes the whole stage, so each case starts from an empty one)
        File.Delete(Path.Combine(mini.Stage, "a.dll"));
        Put(mini.Installed, "a.dll", good[..^1]);
        Assert.Equal(DeltaReason.NotApplicable, mini.Copy([item]).Reason);

        File.Delete(Path.Combine(mini.Stage, "a.dll"));
        Put(mini.Installed, "a.dll", []);
        Assert.Equal(DeltaReason.NotApplicable, mini.Copy([item]).Reason);

        File.Delete(Path.Combine(mini.Stage, "a.dll"));
        Put(mini.Installed, "a.dll", [.. good, 0]);
        Assert.Equal(DeltaReason.NotApplicable, mini.Copy([item]).Reason);

        File.Delete(Path.Combine(mini.Stage, "a.dll"));

        File.Delete(Path.Combine(mini.Installed, "a.dll"));
        var missing = mini.Copy([item]);
        Assert.Equal(DeltaReason.NotApplicable, missing.Reason);
        Assert.Contains("a.dll", missing.Detail);

        Assert.Equal(DeltaReason.NotApplicable, mini.Copy([Mini.Item("en/b.resources.dll", good)]).Reason);
    }

    [Fact]
    public void A_source_that_is_not_the_recorded_file_says_which_of_the_three_things_is_wrong_the_length_one_way_or_the_other_or_only_the_hash()
    {
        // The length check and the hash check both end in NotApplicable, so the reason alone cannot tell them apart (a length check that is gone would still be refused by the hash).
        // The detail is what says which one answered: a shorter or empty source is "N bytes, it should be M", a longer one is "longer than", and only a source of the right length is "hash differs".
        using var mini = new Mini();
        var good = Pattern(100_000, 6);
        var item = Mini.Item("a.dll", good);

        Put(mini.Installed, "a.dll", good[..^1]);
        var shorter = mini.Copy([item]);
        Assert.Equal(DeltaReason.NotApplicable, shorter.Reason);
        Assert.Contains("'a.dll' is 99999 bytes, it should be 100000", shorter.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("hash", shorter.Detail, StringComparison.Ordinal);

        File.Delete(Path.Combine(mini.Stage, "a.dll"));
        Put(mini.Installed, "a.dll", []);
        var empty = mini.Copy([item]);
        Assert.Equal(DeltaReason.NotApplicable, empty.Reason);
        Assert.Contains("'a.dll' is 0 bytes, it should be 100000", empty.Detail, StringComparison.Ordinal);

        File.Delete(Path.Combine(mini.Stage, "a.dll"));
        Put(mini.Installed, "a.dll", [.. good, 0]);
        var longer = mini.Copy([item]);
        Assert.Equal(DeltaReason.NotApplicable, longer.Reason);
        Assert.Contains("'a.dll' is longer than the 100000 bytes it should be", longer.Detail, StringComparison.Ordinal);

        File.Delete(Path.Combine(mini.Stage, "a.dll"));
        var flipped = (byte[])good.Clone();
        flipped[50_000] ^= 1;
        Put(mini.Installed, "a.dll", flipped);
        var same = mini.Copy([item]);
        Assert.Equal(DeltaReason.NotApplicable, same.Reason);
        Assert.Contains("its hash differs", same.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("bytes, it should be", same.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void The_bytes_that_are_hashed_are_the_bytes_that_are_written_not_the_bytes_of_a_look_before_the_copy()
    {
        // S6, the TOCTOU: the file on disk is exactly the recorded one (a hash of the file BEFORE the copy would pass), but the stream the copy reads answers with other bytes.
        using var mini = new Mini();
        var good = Pattern(200_000, 4);
        var item = mini.Add("a.dll", good);
        var tampered = (byte[])good.Clone();
        tampered[150_000] ^= 0xFF;

        var step = mini.Copy([item], open: _ => new MemoryStream(tampered));
        Assert.Equal(DeltaReason.NotApplicable, step.Reason);
        Assert.Contains("hash", step.Detail);
    }

    [Fact]
    public void A_source_stream_that_answers_with_more_than_the_recorded_length_is_cut_off_at_one_byte_past()
    {
        using var mini = new Mini();
        var item = mini.Add("a.dll", Pattern(1000, 5));
        var endless = new EndlessStream();
        var step = mini.Copy([item], open: _ => endless);
        Assert.Equal(DeltaReason.NotApplicable, step.Reason);
        Assert.True(endless.Served <= 1001 + 80 * 1024, $"{endless.Served} bytes were read from an endless source");
        Assert.True(new FileInfo(Path.Combine(mini.Stage, "a.dll")).Length <= 1000);
    }

    private sealed class EndlessStream : Stream
    {
        public long Served { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)7, offset, count);
            Served += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void A_source_that_is_a_link_or_under_one_is_not_applicable_and_is_not_followed()
    {
        using var mini = new Mini();
        using var elsewhere = new Mini();
        var good = Pattern(5000, 6);
        var item = elsewhere.Add("a.resources.dll", good); // the real bytes, so only the link can be the reason
        var folder = Path.Combine(mini.Installed, "ja");
        if (!MakeJunction(folder, elsewhere.Installed))
        {
            return; // no junction can be made here: nothing to test (xunit 2 cannot skip at run time)
        }

        try
        {
            var step = mini.Copy([new DeltaCopy("ja/a.resources.dll", item.Bytes, item.Sha256)]);
            Assert.Equal(DeltaReason.NotApplicable, step.Reason);
            Assert.Contains("link", step.Detail);
            Assert.Empty(TreeOf(mini.Stage));
        }
        finally
        {
            Directory.Delete(folder, recursive: false); // the junction itself first, so nothing is ever deleted through it
        }

        Assert.True(File.Exists(Path.Combine(elsewhere.Installed, "a.resources.dll")), "the real folder must be untouched");
    }

    [Fact]
    public void A_file_that_is_itself_a_symbolic_link_is_not_applicable()
    {
        using var mini = new Mini();
        var good = Pattern(5000, 7);
        Put(mini.Installed, "real.dll", good);
        try
        {
            File.CreateSymbolicLink(Path.Combine(mini.Installed, "a.dll"), Path.Combine(mini.Installed, "real.dll"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // no symbolic link can be made without the right: nothing to test
        }

        var step = mini.Copy([Mini.Item("a.dll", good)]);
        Assert.Equal(DeltaReason.NotApplicable, step.Reason);
        Assert.Empty(TreeOf(mini.Stage));
    }

    [Theory]
    [InlineData("../outside.dll")]
    [InlineData("a/../../outside.dll")]
    [InlineData("C:/outside.dll")]
    public void A_source_outside_the_install_folder_is_not_applicable_before_anything_is_opened(string name)
    {
        using var mini = new Mini();
        var good = mini.Add("ok.dll", Pattern(10, 8));
        var opened = new List<string>();
        var step = mini.Copy([good, new DeltaCopy(name, 1, new string('0', 64))], open: path =>
        {
            opened.Add(path);
            return new MemoryStream();
        });
        Assert.Equal(DeltaReason.NotApplicable, step.Reason);
        Assert.Empty(opened); // even the good item before it was not opened: every name is judged first
        Assert.Empty(TreeOf(mini.Stage));
    }

    [Fact]
    public void A_destination_outside_the_stage_is_internal_not_applicable_is_for_the_install_S24()
    {
        // With the same name applied to both roots a destination cannot be outside when the source is inside, so the check of the destination (our own bug if it ever fires) is reached through the seam.
        using var mini = new Mini();
        var item = mini.Add("a.dll", Pattern(10, 9));
        var outside = Path.Combine(Path.GetDirectoryName(mini.Stage)!, "pcmieru-update-tests-escaped-" + Guid.NewGuid().ToString("N"), "a.dll");
        var opened = new List<string>();
        var step = mini.Copy([item], destination: _ => outside, open: path =>
        {
            opened.Add(path);
            return new MemoryStream(Read(mini.Installed, "a.dll"));
        });
        Assert.Equal(DeltaReason.Internal, step.Reason);
        Assert.Empty(opened);
        Assert.False(File.Exists(outside));
        Assert.False(Directory.Exists(Path.GetDirectoryName(outside)!));

        // and the same names with a source violation stay NotApplicable, whatever the destination is
        Assert.Equal(DeltaReason.NotApplicable, mini.Copy([new DeltaCopy("../x.dll", 1, new string('0', 64))], destination: _ => outside).Reason);
    }

    [Fact]
    public void A_destination_that_is_a_sibling_with_the_same_prefix_is_outside_too()
    {
        using var mini = new Mini();
        var item = mini.Add("a.dll", Pattern(10, 10));
        var step = mini.Copy([item], destination: _ => Path.Combine(mini.Stage + "-sibling", "a.dll"));
        Assert.Equal(DeltaReason.Internal, step.Reason);
        Assert.False(Directory.Exists(mini.Stage + "-sibling"));
    }

    // ------------------------------------------------------------------------------------------------------------------------ S18, I9

    [Fact]
    public void An_io_error_of_the_file_system_is_transient_and_not_a_fault_of_the_files()
    {
        using var mini = new Mini();
        var item = mini.Add("a.dll", Pattern(1000, 11));

        Assert.Equal(DeltaReason.Transient, mini.Copy([item], open: _ => throw new IOException("the disk went away")).Reason);
        Assert.Equal(DeltaReason.Transient, mini.Copy([item], open: _ => throw new UnauthorizedAccessException("denied")).Reason);
    }

    [Fact]
    public void A_file_that_something_else_has_open_is_transient_for_real()
    {
        using var mini = new Mini();
        var item = mini.Add("a.dll", Pattern(1000, 12));
        using (new FileStream(Path.Combine(mini.Installed, "a.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var step = mini.Copy([item]);
            Assert.Equal(DeltaReason.Transient, step.Reason);
            Assert.Contains("a.dll", step.Detail);
        }

        // the source was opened before the destination was made, so the failed attempt left nothing; and the copy's own sharing mode lets other readers and a delete in
        Assert.Empty(TreeOf(mini.Stage));
        using (new FileStream(Path.Combine(mini.Installed, "a.dll"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            Assert.True(mini.Copy([item]).Ok);
        }
    }

    [Fact]
    public void A_destination_that_exists_is_transient_because_the_stage_is_removed_with_the_run()
    {
        using var mini = new Mini();
        var item = mini.Add("a.dll", Pattern(1000, 13));
        Put(mini.Stage, "a.dll", [1]);
        Assert.Equal(DeltaReason.Transient, mini.Copy([item]).Reason);
        Assert.Equal<byte[]>([1], Read(mini.Stage, "a.dll"));
    }

    [Fact]
    public void Neither_a_transient_nor_a_hash_mismatch_of_the_install_is_ever_broken()
    {
        // I9: the only remembered reason is Broken, and nothing the copy-forward says is it.
        using var mini = new Mini();
        var item = mini.Add("a.dll", Pattern(1000, 14));
        var seen = new List<DeltaReason>
        {
            mini.Copy([item], open: _ => throw new IOException("x")).Reason,
            mini.Copy([item], open: _ => new MemoryStream(Pattern(1000, 99))).Reason,
            mini.Copy([item], open: _ => new MemoryStream()).Reason,
            mini.Copy([Mini.Item("nowhere.dll", [1])]).Reason,
            mini.Copy([new DeltaCopy("../x.dll", 1, new string('0', 64))]).Reason,
            mini.Copy([item], destination: _ => Path.Combine(Path.GetTempPath(), "nowhere", "a.dll")).Reason,
        };
        Assert.DoesNotContain(DeltaReason.Broken, seen);
        Assert.DoesNotContain(DeltaReason.None, seen);
    }

    // ------------------------------------------------------------------------------------------------------------------- cancellation

    [Fact]
    public void A_cancelled_token_stops_the_copy_before_a_file_and_between_chunks()
    {
        using var mini = new Mini();
        var big = mini.Add("big.dll", Pattern(400_000, 15));
        var small = mini.Add("small.dll", Pattern(10, 16));

        using var before = new CancellationTokenSource();
        before.Cancel();
        Assert.Throws<OperationCanceledException>(() => mini.Copy([big, small], before.Token));
        Assert.Empty(TreeOf(mini.Stage));

        using var during = new CancellationTokenSource();
        var progress = new CancelAfterFirstChunk(during);
        Assert.Throws<OperationCanceledException>(() => mini.Copy([big, small], during.Token, progress));
        Assert.True(new FileInfo(Path.Combine(mini.Stage, "big.dll")).Length < big.Bytes, "it stopped within the file");
        Assert.False(File.Exists(Path.Combine(mini.Stage, "small.dll")));
    }

    private sealed class CancelAfterFirstChunk(CancellationTokenSource source) : IProgress<long>
    {
        public void Report(long value) => source.Cancel();
    }

    // ------------------------------------------------------------------------------------------------------------------- compose check

    private static Rig ComposedRig()
    {
        var rig = new Rig();
        Assert.True(rig.Extract().Ok);
        Assert.True(DeltaCompose.CopyForward(rig.Plan().CopyForward, rig.Installed, rig.Stage, CancellationToken.None).Ok);
        Assert.True(DeltaCompose.CheckComposed(rig.Stage, rig.Release.Version, rig.Outer).Ok);
        return rig;
    }

    [Fact]
    public void A_composed_tree_that_lacks_a_file_is_internal()
    {
        using var rig = ComposedRig();
        File.Delete(Path.Combine(rig.Stage, "LICENSE"));
        var step = DeltaCompose.CheckComposed(rig.Stage, rig.Release.Version, rig.Outer);
        Assert.Equal(DeltaReason.Internal, step.Reason);
        Assert.Contains("LICENSE", step.Detail);
    }

    [Fact]
    public void A_composed_tree_with_the_gate_file_missing_is_internal_S7()
    {
        using var rig = ComposedRig();
        File.Delete(Path.Combine(rig.Stage, BundleFormat.GateFileName));
        var step = DeltaCompose.CheckComposed(rig.Stage, rig.Release.Version, rig.Outer);
        Assert.Equal(DeltaReason.Internal, step.Reason);
        Assert.Contains(BundleFormat.GateFileName, step.Detail);
    }

    [Fact]
    public void A_composed_tree_with_a_file_that_the_release_does_not_list_is_internal()
    {
        using var rig = ComposedRig();
        Put(rig.Stage, "X.dll", [1]);
        Assert.Equal(DeltaReason.Internal, DeltaCompose.CheckComposed(rig.Stage, rig.Release.Version, rig.Outer).Reason);
    }

    [Fact]
    public void A_composed_tree_with_a_changed_file_is_internal()
    {
        using var rig = ComposedRig();
        var path = Path.Combine(rig.Stage, "LICENSE");
        var data = File.ReadAllBytes(path);
        data[0] ^= 1;
        File.WriteAllBytes(path, data);
        var step = DeltaCompose.CheckComposed(rig.Stage, rig.Release.Version, rig.Outer);
        Assert.Equal(DeltaReason.Internal, step.Reason);
        Assert.Contains("LICENSE", step.Detail);
    }

    [Fact]
    public void A_composed_tree_that_spells_a_name_in_other_letters_is_internal()
    {
        using var rig = ComposedRig();
        File.Move(Path.Combine(rig.Stage, "LICENSE"), Path.Combine(rig.Stage, "license.tmp"));
        File.Move(Path.Combine(rig.Stage, "license.tmp"), Path.Combine(rig.Stage, "license"));
        Assert.Contains("license", TreeOf(rig.Stage));
        Assert.Equal(DeltaReason.Internal, DeltaCompose.CheckComposed(rig.Stage, rig.Release.Version, rig.Outer).Reason);
    }

    [Fact]
    public void A_link_in_the_composed_tree_is_internal_and_is_not_followed()
    {
        using var rig = ComposedRig();
        using var elsewhere = new Mini();
        elsewhere.Add("a.dll", [1]);
        var link = Path.Combine(rig.Stage, "linked");
        if (!MakeJunction(link, elsewhere.Installed))
        {
            return; // no junction can be made here: nothing to test
        }

        try
        {
            var step = DeltaCompose.CheckComposed(rig.Stage, rig.Release.Version, rig.Outer);
            Assert.Equal(DeltaReason.Internal, step.Reason);
            Assert.Contains("link", step.Detail);
        }
        finally
        {
            Directory.Delete(link, recursive: false);
        }

        Assert.True(File.Exists(Path.Combine(elsewhere.Installed, "a.dll")));
    }

    [Fact]
    public void A_composed_tree_of_the_wrong_version_or_an_empty_stage_is_internal()
    {
        using var rig = ComposedRig();
        Assert.Equal(DeltaReason.Internal, DeltaCompose.CheckComposed(rig.Stage, "0.5.1", rig.Outer).Reason);

        using var empty = new Mini();
        Assert.Equal(DeltaReason.Internal, DeltaCompose.CheckComposed(empty.Stage, rig.Release.Version, rig.Outer).Reason);
    }

    [Fact]
    public void The_compose_check_asks_the_full_floor()
    {
        // A tree that is the outer manifest of a release without a floor file: Validate with Full refuses it even though every listed byte matches.
        using var rig = ComposedRig();
        var pcmi = rig.Outer.Files.Where(f => f.Path != "pcmi.exe");
        var lacking = new BundleManifest(rig.Release.Version, rig.Release.BuildId, pcmi);
        File.Delete(Path.Combine(rig.Stage, "pcmi.exe"));
        var step = DeltaCompose.CheckComposed(rig.Stage, rig.Release.Version, lacking);
        Assert.Equal(DeltaReason.Internal, step.Reason);
        Assert.Contains("pcmi.exe", step.Detail);
    }

    // ----------------------------------------------------------------------------------------------------------------- classification

    [Fact]
    public void The_exception_of_a_contained_name_is_not_an_io_exception_V21()
    {
        Assert.False(typeof(StageContainmentException).IsAssignableTo(typeof(IOException)));
        Assert.False(typeof(StageContainmentException).IsAssignableTo(typeof(OperationCanceledException)));
    }

    [Fact]
    public void The_reasons_follow_the_fixed_order_of_the_design()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var none = CancellationToken.None;

        Assert.Equal(DeltaReason.Cancelled, DeltaCompose.Classify(new OperationCanceledException(), cancelled.Token));
        Assert.Equal(DeltaReason.Cancelled, DeltaCompose.Classify(new TaskCanceledException(), cancelled.Token));
        Assert.Equal(DeltaReason.Transient, DeltaCompose.Classify(new OperationCanceledException(), none)); // a stall timer, not the person
        Assert.Equal(DeltaReason.Transient, DeltaCompose.Classify(new TaskCanceledException(), none));
        Assert.Equal(DeltaReason.Transient, DeltaCompose.Classify(new TimeoutException(), none));
        Assert.Equal(DeltaReason.Transient, DeltaCompose.Classify(new UpdateHttpException(UpdateRefusal.NetworkFailure, "no answer: reset"), none));
        Assert.Equal(DeltaReason.RateLimited, DeltaCompose.Classify(new RateLimitedException(TimeSpan.FromSeconds(30), null), none));
        Assert.Equal(DeltaReason.Transient, DeltaCompose.Classify(new IOException("locked"), none));
        Assert.Equal(DeltaReason.Transient, DeltaCompose.Classify(new FileNotFoundException("x"), none));
        Assert.Equal(DeltaReason.Transient, DeltaCompose.Classify(new UnauthorizedAccessException("x"), none));
        Assert.Equal(DeltaReason.Internal, DeltaCompose.Classify(new InvalidOperationException("x"), none));
        Assert.Equal(DeltaReason.Internal, DeltaCompose.Classify(new NullReferenceException(), none));
        Assert.Equal(DeltaReason.Internal, DeltaCompose.Classify(new Exception("x"), none));
    }

    [Fact]
    public void A_contained_name_is_broken_even_when_the_token_is_not_and_cancelled_wins_over_it()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Equal(DeltaReason.Broken, DeltaCompose.Classify(new StageContainmentException("x"), CancellationToken.None));
        Assert.Equal(DeltaReason.Broken, DeltaCompose.Classify(new StageContainmentException("x"), cancelled.Token)); // only an OperationCanceledException is the person's stop
    }

    [Fact]
    public void What_the_create_callback_throws_is_what_the_classifier_reads()
    {
        using var mini = new Mini();
        var create = DeltaCompose.CreateInto(mini.Stage, CancellationToken.None);
        var raised = Assert.ThrowsAny<Exception>(() => create("../x.dll"));
        Assert.Equal(DeltaReason.Broken, DeltaCompose.Classify(raised, CancellationToken.None));

        Put(mini.Stage, "y.dll", [1]);
        var io = Assert.ThrowsAny<Exception>(() => create("y.dll"));
        Assert.Equal(DeltaReason.Transient, DeltaCompose.Classify(io, CancellationToken.None));
    }

    [Fact]
    public void A_pass_of_the_subset_extraction_is_a_pass()
    {
        foreach (var ioFailureSeen in new[] { false, true })
        {
            var step = DeltaCompose.FromExtraction(BundleResult.Pass(3, 10), ioFailureSeen);
            Assert.True(step.Ok);
            Assert.Equal(DeltaReason.None, step.Reason);
        }
    }

    /// <summary>
    /// The decision for every fault the bundle code can raise when the stream the zip was read through raised no I/O failure (I9, design I9-2): everything is Broken, ReadFailed included (the bundle code raises it
    /// for a deflate body that does not inflate, a fault of the delta's own bytes). With an I/O failure seen, every fault is Transient (the next test). None is not a refusal. A new BundleFault value has no entry
    /// here, so the test below fails until someone decides.
    /// </summary>
    private static readonly Dictionary<BundleFault, DeltaReason> ExtractionDecision = new()
    {
        [BundleFault.ReadFailed] = DeltaReason.Broken,
        [BundleFault.EmptyName] = DeltaReason.Broken,
        [BundleFault.Backslash] = DeltaReason.Broken,
        [BundleFault.LeadingSlash] = DeltaReason.Broken,
        [BundleFault.DriveName] = DeltaReason.Broken,
        [BundleFault.Colon] = DeltaReason.Broken,
        [BundleFault.EmptySegment] = DeltaReason.Broken,
        [BundleFault.DotSegment] = DeltaReason.Broken,
        [BundleFault.ControlCharacter] = DeltaReason.Broken,
        [BundleFault.TrailingDotOrSpace] = DeltaReason.Broken,
        [BundleFault.DeviceName] = DeltaReason.Broken,
        [BundleFault.NotAllowed] = DeltaReason.Broken,
        [BundleFault.ManifestSyntax] = DeltaReason.Broken,
        [BundleFault.ManifestBom] = DeltaReason.Broken,
        [BundleFault.DuplicateKey] = DeltaReason.Broken,
        [BundleFault.ManifestMissingField] = DeltaReason.Broken,
        [BundleFault.UnknownFormat] = DeltaReason.Broken,
        [BundleFault.UnknownRid] = DeltaReason.Broken,
        [BundleFault.UnknownGateProtocol] = DeltaReason.Broken,
        [BundleFault.BadVersion] = DeltaReason.Broken,
        [BundleFault.BadBuildId] = DeltaReason.Broken,
        [BundleFault.BadFileEntry] = DeltaReason.Broken,
        [BundleFault.BadHash] = DeltaReason.Broken,
        [BundleFault.NegativeSize] = DeltaReason.Broken,
        [BundleFault.DuplicatePath] = DeltaReason.Broken,
        [BundleFault.NotZip] = DeltaReason.Broken,
        [BundleFault.Zip64] = DeltaReason.Broken,
        [BundleFault.ZipTooLarge] = DeltaReason.Broken,
        [BundleFault.TotalTooLarge] = DeltaReason.Broken,
        [BundleFault.TooManyFiles] = DeltaReason.Broken,
        [BundleFault.ManifestTooLarge] = DeltaReason.Broken,
        [BundleFault.OutsideRoot] = DeltaReason.Broken,
        [BundleFault.WrongRoot] = DeltaReason.Broken,
        [BundleFault.DirectoryNotAllowed] = DeltaReason.Broken,
        [BundleFault.EmptyDirectory] = DeltaReason.Broken,
        [BundleFault.Link] = DeltaReason.Broken,
        [BundleFault.Encrypted] = DeltaReason.Broken,
        [BundleFault.UnsupportedMethod] = DeltaReason.Broken,
        [BundleFault.DuplicateName] = DeltaReason.Broken,
        [BundleFault.FileDirectoryCollision] = DeltaReason.Broken,
        [BundleFault.ZipAmbiguous] = DeltaReason.Broken,
        [BundleFault.FloorMissing] = DeltaReason.Broken,
        [BundleFault.InnerManifestMissing] = DeltaReason.Broken,
        [BundleFault.FileSetMismatch] = DeltaReason.Broken,
        [BundleFault.VersionMismatch] = DeltaReason.Broken,
        [BundleFault.OuterInnerMismatch] = DeltaReason.Broken,
        [BundleFault.InnerFilesMismatch] = DeltaReason.Broken,
        [BundleFault.LengthMismatch] = DeltaReason.Broken,
        [BundleFault.HashMismatch] = DeltaReason.Broken,
        [BundleFault.GateFileChanged] = DeltaReason.Broken,
        [BundleFault.DeltaUnknownKey] = DeltaReason.Broken,
        [BundleFault.DeltaNotSorted] = DeltaReason.Broken,
        [BundleFault.DeltaBadBases] = DeltaReason.Broken,
        [BundleFault.DeltaBadFiles] = DeltaReason.Broken,
        [BundleFault.DeltaReleaseMismatch] = DeltaReason.Broken,
    };

    [Fact]
    public void Every_bundle_fault_has_a_decided_classification_for_a_refused_extraction()
    {
        var all = Enum.GetValues<BundleFault>().Where(f => f != BundleFault.None).ToList();
        Assert.Equal(all.OrderBy(f => f).ToList(), ExtractionDecision.Keys.OrderBy(f => f).ToList());
        foreach (var fault in all)
        {
            var step = DeltaCompose.FromExtraction(BundleResult.Refuse(fault, "why"), ioFailureSeen: false);
            Assert.False(step.Ok);
            Assert.True(ExtractionDecision[fault] == step.Reason, $"{fault}: expected {ExtractionDecision[fault]}, got {step.Reason}");
            Assert.Contains(fault.ToString(), step.Detail);
        }
    }

    [Fact]
    public void Every_refusal_that_came_with_an_io_failure_is_transient_whatever_its_fault_and_never_broken()
    {
        foreach (var fault in Enum.GetValues<BundleFault>().Where(f => f != BundleFault.None))
        {
            var step = DeltaCompose.FromExtraction(BundleResult.Refuse(fault, "why"), ioFailureSeen: true);
            Assert.False(step.Ok);
            Assert.True(step.Reason == DeltaReason.Transient, $"{fault}: expected Transient, got {step.Reason}");
            Assert.Contains(fault.ToString(), step.Detail);
            Assert.Contains("I/O failure", step.Detail);
        }
    }

    [Fact]
    public void A_read_failure_without_an_io_failure_is_the_deltas_own_bytes_and_with_one_it_is_the_disk()
    {
        var own = DeltaCompose.FromExtraction(BundleResult.Refuse(BundleFault.ReadFailed, "inflate"), ioFailureSeen: false);
        Assert.Equal(DeltaReason.Broken, own.Reason);
        var disk = DeltaCompose.FromExtraction(BundleResult.Refuse(BundleFault.ReadFailed, "disk"), ioFailureSeen: true);
        Assert.Equal(DeltaReason.Transient, disk.Reason);
    }

    [Fact]
    public void A_step_that_passes_says_none_and_the_copy_of_nothing_passes()
    {
        Assert.True(DeltaStep.Pass.Ok);
        Assert.Equal(DeltaReason.None, DeltaStep.Pass.Reason);
        using var mini = new Mini();
        Assert.True(mini.Copy([]).Ok);
        Assert.Empty(TreeOf(mini.Stage));
    }

    [Fact]
    public void The_arguments_are_checked()
    {
        using var mini = new Mini();
        Assert.Throws<ArgumentNullException>(() => DeltaCompose.CopyForward(null!, mini.Installed, mini.Stage, CancellationToken.None));
        Assert.Throws<ArgumentException>(() => DeltaCompose.CopyForward([], "", mini.Stage, CancellationToken.None));
        Assert.Throws<ArgumentException>(() => DeltaCompose.CopyForward([], mini.Installed, "", CancellationToken.None));
        Assert.Throws<ArgumentException>(() => DeltaCompose.CreateInto("", CancellationToken.None));
        Assert.Throws<ArgumentNullException>(() => DeltaCompose.Classify(null!, CancellationToken.None));
        Assert.Throws<ArgumentNullException>(() => DeltaCompose.CheckComposed(mini.Stage, "0.5.0", null!));
    }
}
