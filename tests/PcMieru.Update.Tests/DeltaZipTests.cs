using System.Buffers.Binary;
using System.Text;
using PcMieru.Update.Bundle;

namespace PcMieru.Update.Tests;

/// <summary>
/// The delta zip (<c>PCMieru-X.Y.Z-win-x64.app.zip</c>, WP5 design 3.2 step 5): <see cref="BundleZip.ExtractSubset"/> and <see cref="BundleChecker.CheckSubset"/>. The zip is the
/// same container as the full one, so every attack of <see cref="BundleZipTests"/> is tried again against a subset made of a few files of a <see cref="TestBundle"/> (and the
/// central directory ones through <see cref="ZipSurgery"/>), and then the rules that are the subset's own (S5): the entries are the descriptor's list, exactly, and the list is
/// a real subset of the outer manifest. A refusal must leave nothing written.
/// </summary>
public class DeltaZipTests
{
    /// <summary>What the delta carries unless a test says otherwise (the inner manifest is always in it). Fewer than the files of the release, and none of the floor.</summary>
    private static readonly string[] Wanted = ["NOTICE.txt", BundleFormat.InnerManifestName, "System.Runtime.dll", "ja/PcMieru.Core.resources.dll"];

    private static RawEntry Named(TestBundle bundle, string name, byte[]? data = null) =>
        new(name.Replace("{root}", bundle.Root), data ?? new byte[] { 1 });

    private static RawEntry Find(List<RawEntry> entries, string endsWith) => entries.Single(e => e.Name.EndsWith(endsWith, StringComparison.Ordinal));

    private static List<RawEntry> Entries(TestBundle bundle, IEnumerable<string>? names = null)
    {
        var set = new HashSet<string>(names ?? Wanted, StringComparer.Ordinal);
        return bundle.Entries().Where(e => set.Contains(e.Name[(bundle.Root.Length + 1)..])).ToList();
    }

    private static byte[] DeltaZip(TestBundle bundle, Action<List<RawEntry>>? edit = null, IEnumerable<string>? names = null)
    {
        var entries = Entries(bundle, names);
        edit?.Invoke(entries);
        return TestBundle.Write(entries);
    }

    /// <summary>The files a caller was handed, by name, and the order they were asked for.</summary>
    private sealed class Sink
    {
        public List<string> Created { get; } = [];

        public Dictionary<string, byte[]> Written { get; } = new(StringComparer.Ordinal);

        public Action<string>? OnCreate { get; set; }

        public Stream Create(string name)
        {
            Created.Add(name);
            OnCreate?.Invoke(name);
            return new Capture(name, this);
        }

        private sealed class Capture(string name, Sink sink) : MemoryStream
        {
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    sink.Written[name] = ToArray();
                }

                base.Dispose(disposing);
            }
        }
    }

    private static BundleResult Extract(
        TestBundle bundle,
        byte[] zip,
        Sink? sink = null,
        IReadOnlyCollection<string>? wanted = null,
        BundleManifest? outer = null,
        Limits? limits = null,
        string? version = null)
    {
        using var stream = new MemoryStream(zip);
        return BundleZip.ExtractSubset(stream, version ?? bundle.Version, outer ?? bundle.Outer(), wanted ?? Wanted, limits ?? Limits.Default, (sink ?? new Sink()).Create);
    }

    private static BundleResult Refused(
        TestBundle bundle,
        byte[] zip,
        BundleFault expected,
        IReadOnlyCollection<string>? wanted = null,
        BundleManifest? outer = null,
        Limits? limits = null)
    {
        var sink = new Sink();
        var result = Extract(bundle, zip, sink, wanted, outer, limits);
        Assert.False(result.Ok, "the zip should be refused");
        Assert.Equal(expected, result.Fault);
        Assert.False(string.IsNullOrEmpty(result.Detail));
        Assert.Empty(sink.Created); // judged in full first: a refused zip writes nothing
        return result;
    }

    // ----------------------------------------------------------------------------------------------------------------------------- good

    [Fact]
    public void A_good_delta_passes_says_what_it_read_and_writes_the_files_of_the_release()
    {
        var bundle = new TestBundle();
        var sink = new Sink();
        var result = Extract(bundle, DeltaZip(bundle), sink);
        Assert.True(result.Ok, result.ToString());
        Assert.Equal(Wanted.Length, result.FileCount);
        Assert.Equal(Wanted.Sum(n => (long)(n == BundleFormat.InnerManifestName ? bundle.InnerBytes().Length : bundle.Files[n].Length)), result.TotalBytes);

        Assert.Equal(Wanted.Order(StringComparer.Ordinal), sink.Created); // in ordinal order
        foreach (var name in Wanted)
        {
            Assert.Equal(name == BundleFormat.InnerManifestName ? bundle.InnerBytes() : bundle.Files[name], sink.Written[name]);
        }
    }

    [Fact]
    public void The_floor_is_not_asked_of_a_subset_and_the_zip_is_smaller_than_the_release()
    {
        // The floor is checked on the composed tree (DeltaCompose), not here: this zip lacks most of it.
        var bundle = new TestBundle();
        var delta = DeltaZip(bundle);
        Assert.True(Extract(bundle, delta).Ok);
        Assert.False(bundle.Validate(delta).Ok); // as a bundle it is not one
        Assert.True(Wanted.Length < bundle.Outer().Files.Count);
    }

    [Fact]
    public void The_order_of_the_entries_does_not_matter()
    {
        var bundle = new TestBundle();
        Assert.True(Extract(bundle, DeltaZip(bundle, e => e.Reverse())).Ok);
        Assert.True(Extract(bundle, DeltaZip(bundle), wanted: Wanted.Reverse().ToArray()).Ok);
    }

    [Fact]
    public void Entries_that_are_stored_and_not_deflated_are_read_too()
    {
        var bundle = new TestBundle();
        var result = Extract(bundle, TestBundle.WriteStored(Entries(bundle)));
        Assert.True(result.Ok, result.ToString());
        Assert.Equal(Wanted.Length, result.FileCount);
    }

    [Fact]
    public void The_root_folder_and_the_satellite_folder_may_have_entries_of_their_own()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle, e => e.InsertRange(0, [Named(bundle, "{root}/", []), Named(bundle, "{root}/ja/", [])]));
        var result = Extract(bundle, zip);
        Assert.True(result.Ok, result.ToString());
        Assert.Equal(Wanted.Length, result.FileCount);
    }

    // ----------------------------------------------------------------------------------------------------------------- entry names (T6)

    [Theory]
    [InlineData("{root}/a\\b.dll", BundleFault.Backslash)]
    [InlineData("{root}\\x.dll", BundleFault.Backslash)]
    [InlineData("/{root}/x.dll", BundleFault.LeadingSlash)]
    [InlineData("C:/x.dll", BundleFault.DriveName)]
    [InlineData("{root}/c:x.dll", BundleFault.Colon)]
    [InlineData("{root}/x.dll:stream", BundleFault.Colon)]
    [InlineData("{root}/x.dll::$DATA", BundleFault.Colon)]
    [InlineData("{root}/../x.dll", BundleFault.DotSegment)]
    [InlineData("{root}/./x.dll", BundleFault.DotSegment)]
    [InlineData("../x.dll", BundleFault.DotSegment)]
    [InlineData("{root}//x.dll", BundleFault.EmptySegment)]
    [InlineData("{root}/x\u0001.dll", BundleFault.ControlCharacter)]
    [InlineData("{root}/x.dll.", BundleFault.TrailingDotOrSpace)]
    [InlineData("{root}/x.dll ", BundleFault.TrailingDotOrSpace)]
    [InlineData("{root}/NUL.dll", BundleFault.DeviceName)]
    [InlineData("{root}/con.txt", BundleFault.DeviceName)]
    [InlineData("{root}/ja/COM1.resources.dll", BundleFault.DeviceName)]
    [InlineData("{root}/x.bin", BundleFault.NotAllowed)]
    [InlineData("{root}/x.exe", BundleFault.NotAllowed)]
    [InlineData("{root}/sub/x.dll", BundleFault.NotAllowed)]
    [InlineData("{root}/fr/x.resources.dll", BundleFault.NotAllowed)]
    [InlineData("{root}/ja/x.dll", BundleFault.NotAllowed)]
    [InlineData("{root}/\u00e9.dll", BundleFault.NotAllowed)]
    public void An_entry_name_that_breaks_a_rule_is_refused_with_that_rule(string name, BundleFault expected)
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => e.Add(Named(bundle, name))), expected);
    }

    [Fact]
    public void An_attack_name_is_refused_even_when_the_descriptor_lists_it()
    {
        // The list says "../x.dll"; the zip has it. The container rules come first, whatever the list says.
        var bundle = new TestBundle();
        var names = Wanted.Append("../x.dll").ToArray();
        Refused(bundle, DeltaZip(bundle, e => e.Add(Named(bundle, "{root}/../x.dll"))), BundleFault.DotSegment, wanted: names);
    }

    [Fact]
    public void The_zip_that_net_framework_made_is_refused_for_its_backslashes()
    {
        var bundle = new TestBundle();
        var zip = TestBundle.Write(Entries(bundle).Select(e => new RawEntry(e.Name.Replace('/', '\\'), e.Data)).ToList());
        Refused(bundle, zip, BundleFault.Backslash);
    }

    [Fact]
    public void A_file_at_the_top_of_the_zip_is_outside_the_root()
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => e.Add(new RawEntry("x.dll", [1]))), BundleFault.OutsideRoot);
    }

    [Theory]
    [InlineData("PCMieru-0.4.0-win-x64/pcmi.exe")]
    [InlineData("PCMieru-0.5.0-win-x64-extra/x.dll")]
    [InlineData("pcmieru-0.5.0-win-x64/x.dll")]
    [InlineData("other/x.dll")]
    public void An_entry_in_another_folder_is_not_in_the_root_folder(string name)
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => e.Add(new RawEntry(name, [1]))), BundleFault.WrongRoot);
    }

    [Fact]
    public void A_delta_of_another_version_is_not_the_zip_asked_for()
    {
        var bundle = new TestBundle("0.5.1");
        var result = Extract(bundle, DeltaZip(bundle), version: "0.5.0", outer: bundle.Outer());
        Assert.Equal(BundleFault.WrongRoot, result.Fault);
    }

    [Theory]
    [InlineData("v0.5.0")]
    [InlineData("0.5")]
    [InlineData("0.5.0-beta")]
    [InlineData("05.0.0")]
    [InlineData("")]
    [InlineData("0.5.0 ")]
    public void The_version_asked_for_must_be_a_plain_x_y_z(string version)
    {
        var bundle = new TestBundle();
        Assert.Equal(BundleFault.BadVersion, Extract(bundle, DeltaZip(bundle), version: version).Fault);
    }

    [Fact]
    public void The_outer_manifest_must_be_for_the_version_asked_for()
    {
        var bundle = new TestBundle();
        var other = new BundleManifest("0.5.1", bundle.BuildId, bundle.Outer().Files);
        Refused(bundle, DeltaZip(bundle), BundleFault.VersionMismatch, outer: other);
    }

    [Theory]
    [InlineData("{root}/fr/")]
    [InlineData("{root}/sub/")]
    [InlineData("{root}/ja/x/")]
    [InlineData("{root}/x.dll/")]
    public void A_directory_entry_other_than_the_root_ja_and_en_is_refused(string name)
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => e.Insert(0, Named(bundle, name, []))), BundleFault.DirectoryNotAllowed);
    }

    [Theory]
    [InlineData("{root}/")]
    [InlineData("{root}/ja/")]
    public void A_directory_entry_that_carries_data_is_refused(string name)
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => e.Insert(0, Named(bundle, name, [1, 2]))), BundleFault.DirectoryNotAllowed);
    }

    [Fact]
    public void A_satellite_folder_entry_with_no_files_under_it_is_refused()
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => e.Insert(0, Named(bundle, "{root}/en/", []))), BundleFault.EmptyDirectory);
    }

    [Fact]
    public void A_file_and_a_directory_with_one_name_collide()
    {
        var bundle = new TestBundle();
        var first = DeltaZip(bundle, e =>
        {
            e.Insert(0, Named(bundle, "{root}/ja/", []));
            e.Add(Named(bundle, "{root}/ja"));
        });
        Refused(bundle, first, BundleFault.FileDirectoryCollision);

        Refused(bundle, DeltaZip(bundle, e => e.Add(Named(bundle, "{root}/JA"))), BundleFault.FileDirectoryCollision);
    }

    [Theory]
    [InlineData("{root}/NOTICE.txt")]
    [InlineData("{root}/notice.TXT")]
    [InlineData("{root}/system.runtime.dll")]
    [InlineData("{root}/ja/PCMIERU.Core.resources.dll")]
    public void A_name_twice_is_refused_ignoring_case(string name)
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => e.Add(Named(bundle, name))), BundleFault.DuplicateName);
    }

    // ------------------------------------------------------------------------------------------------------------------------- links

    [Theory]
    [InlineData((ushort)0x031E, 0xA1FF0000u)] // Unix: a symbolic link
    [InlineData((ushort)0x031E, 0x11A40000u)] // a pipe
    [InlineData((ushort)0x031E, 0x21A40000u)] // a character device
    [InlineData((ushort)0x031E, 0x61A40000u)] // a block device
    [InlineData((ushort)0x031E, 0xC1A40000u)] // a socket
    [InlineData((ushort)0x031E, 0x41ED0010u)] // a directory mode on a file name
    [InlineData((ushort)0x0014, 0x00000400u)] // Windows: a reparse point
    [InlineData((ushort)0x0014, 0x00000040u)] // a device
    [InlineData((ushort)0x0014, 0x00000010u)] // the directory bit on a file name
    [InlineData((ushort)0x0014, 0xA1FF0000u)] // host 0: a symbolic link in the Unix mode
    [InlineData((ushort)0x0A14, 0xA1FF0000u)] // host 10 (NTFS): a symbolic link in the Unix mode
    [InlineData((ushort)0x0A14, 0x00000400u)] // host 10: a reparse point
    [InlineData((ushort)0x0714, 0xA1FF0000u)] // some other host
    [InlineData((ushort)0x031E, 0x00000400u)] // host 3: a reparse point in the DOS bits
    [InlineData((ushort)0x031E, 0x81A40400u)] // host 3: a regular file mode and a reparse point
    public void A_link_or_a_special_file_is_refused(ushort madeBy, uint attributes)
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle, e =>
        {
            var entry = Find(e, "/NOTICE.txt");
            entry.VersionMadeBy = madeBy;
            entry.ExternalAttributes = attributes;
        });
        Refused(bundle, zip, BundleFault.Link);
    }

    [Theory]
    [InlineData((ushort)0x0014, 0x00000000u)]
    [InlineData((ushort)0x0014, 0x00000020u)]
    [InlineData((ushort)0x0A14, 0x81A40020u)]
    [InlineData((ushort)0x031E, 0x81ED0000u)]
    public void A_plain_file_is_not_refused_whatever_host_made_the_zip(ushort madeBy, uint attributes)
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle, e =>
        {
            var entry = Find(e, "/NOTICE.txt");
            entry.VersionMadeBy = madeBy;
            entry.ExternalAttributes = attributes;
        });
        var result = Extract(bundle, zip);
        Assert.True(result.Ok, result.ToString());
    }

    [Fact]
    public void A_regular_file_mode_on_a_directory_name_is_refused()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle, e => e.Insert(0, new RawEntry(bundle.Root + "/ja/", []) { VersionMadeBy = 0x031E, ExternalAttributes = 0x81A4u << 16 }));
        Refused(bundle, zip, BundleFault.Link);
    }

    [Theory]
    [InlineData((ushort)0x0001)]
    [InlineData((ushort)0x0041)]
    [InlineData((ushort)0x2000)]
    public void An_encrypted_entry_is_refused(ushort flags)
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/NOTICE.txt").Flags = flags), BundleFault.Encrypted);
    }

    [Theory]
    [InlineData((ushort)1)]
    [InlineData((ushort)9)] // deflate64
    [InlineData((ushort)12)] // bzip2
    [InlineData((ushort)14)] // lzma
    [InlineData((ushort)93)] // zstd
    [InlineData((ushort)99)] // aes
    public void A_compression_method_that_is_not_stored_or_deflate_is_refused(ushort method)
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/NOTICE.txt").Method = method), BundleFault.UnsupportedMethod);
    }

    // ------------------------------------------------------------------------------------------------------ not a zip, zip64, the directory

    [Fact]
    public void Something_that_is_not_a_zip_is_refused()
    {
        var bundle = new TestBundle();
        Refused(bundle, [], BundleFault.NotZip);
        Refused(bundle, new byte[100], BundleFault.NotZip);
        Refused(bundle, Encoding.ASCII.GetBytes(new string('x', 200)), BundleFault.NotZip);

        var zip = DeltaZip(bundle);
        Refused(bundle, zip[..^10], BundleFault.NotZip);
        Refused(bundle, zip.Concat(new byte[5]).ToArray(), BundleFault.NotZip);
        Refused(bundle, zip[..(zip.Length / 2)], BundleFault.NotZip);
    }

    [Fact]
    public void A_damaged_central_directory_is_refused()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle);
        var end = zip.Length - 22;
        var directoryAt = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(end + 16));

        var badSignature = (byte[])zip.Clone();
        badSignature[directoryAt] ^= 0xFF;
        Refused(bundle, badSignature, BundleFault.NotZip);

        var count = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(end + 10));
        var tooMany = (byte[])zip.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(tooMany.AsSpan(end + 8), (ushort)(count + 1));
        BinaryPrimitives.WriteUInt16LittleEndian(tooMany.AsSpan(end + 10), (ushort)(count + 1));
        Refused(bundle, tooMany, BundleFault.NotZip);

        var tooFew = (byte[])zip.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(tooFew.AsSpan(end + 8), (ushort)(count - 1));
        BinaryPrimitives.WriteUInt16LittleEndian(tooFew.AsSpan(end + 10), (ushort)(count - 1));
        Refused(bundle, tooFew, BundleFault.NotZip);
    }

    [Fact]
    public void A_stream_that_cannot_seek_is_refused_and_not_read()
    {
        var bundle = new TestBundle();
        using var stream = new NonSeekableStream(new MemoryStream(DeltaZip(bundle)));
        var sink = new Sink();
        var result = BundleZip.ExtractSubset(stream, bundle.Version, bundle.Outer(), Wanted, Limits.Default, sink.Create);
        Assert.Equal(BundleFault.NotZip, result.Fault);
        Assert.Empty(sink.Created);
    }

    [Fact]
    public void A_zip64_zip_is_refused()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle);
        var end = zip.Length - 22;

        var entries = (byte[])zip.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(entries.AsSpan(end + 8), ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(entries.AsSpan(end + 10), ushort.MaxValue);
        Refused(bundle, entries, BundleFault.Zip64);

        var size = (byte[])zip.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(size.AsSpan(end + 12), uint.MaxValue);
        Refused(bundle, size, BundleFault.Zip64);

        var locator = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(locator, 0x07064B50);
        Refused(bundle, zip[..end].Concat(locator).Concat(zip[end..]).ToArray(), BundleFault.Zip64);

        Refused(bundle, DeltaZip(bundle, e => Find(e, "/NOTICE.txt").UncompressedSize = uint.MaxValue), BundleFault.Zip64);
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/NOTICE.txt").CompressedSize = uint.MaxValue), BundleFault.Zip64);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_zip64_extra_field_in_a_central_record_is_refused(int position)
    {
        var bundle = new TestBundle();
        var (body, records) = ZipSurgery.Split(DeltaZip(bundle));
        byte[] extra = position == 0
            ? ZipSurgery.ExtraBlock(0x0001, 0)
            : [.. ZipSurgery.ExtraBlock(0xCAFE, 4), .. ZipSurgery.ExtraBlock(0x0001, 8)];
        records[1] = ZipSurgery.WithExtra(records[1], extra);
        Refused(bundle, ZipSurgery.Join(body, records), BundleFault.Zip64);
    }

    /// <summary>A delta whose NOTICE.txt the real directory calls a symbolic link, and the records of the same delta as it is without that (the fake directory).</summary>
    private static (byte[] RealWithLink, List<byte[]> CleanRecords) LinkInTheRealDirectoryOnly(TestBundle bundle)
    {
        var real = DeltaZip(bundle, e =>
        {
            var entry = Find(e, "/NOTICE.txt");
            entry.VersionMadeBy = 0x031E;
            entry.ExternalAttributes = 0xA1FF0000u;
        });
        var (_, clean) = ZipSurgery.Split(DeltaZip(bundle));
        return (real, clean);
    }

    [Fact]
    public void A_second_end_record_planted_in_the_comment_is_refused()
    {
        var bundle = new TestBundle();
        var (real, clean) = LinkInTheRealDirectoryOnly(bundle);
        var planted = ZipSurgery.WithPlantedEnd(real, clean, fakeCommentLengthField: 0);
        var result = Refused(bundle, planted, BundleFault.ZipAmbiguous);
        Assert.Contains("end", result.Detail);
    }

    [Fact]
    public void A_fake_end_record_that_lies_about_its_comment_is_refused()
    {
        var bundle = new TestBundle();
        var (withLink, _) = LinkInTheRealDirectoryOnly(bundle);
        var (_, linked) = ZipSurgery.Split(withLink);
        Refused(bundle, ZipSurgery.WithPlantedEnd(DeltaZip(bundle), linked, fakeCommentLengthField: 7), BundleFault.NotZip);
    }

    [Fact]
    public void A_central_record_with_a_comment_is_refused()
    {
        var bundle = new TestBundle();
        var (body, records) = ZipSurgery.Split(DeltaZip(bundle));
        records[1] = ZipSurgery.WithComment(records[1], Encoding.ASCII.GetBytes("x"));
        var result = Refused(bundle, ZipSurgery.Join(body, records), BundleFault.NotZip);
        Assert.Contains("comment", result.Detail);
    }

    [Fact]
    public void An_extra_field_of_a_kilobyte_is_read_and_one_byte_more_is_refused()
    {
        var bundle = new TestBundle();
        var (body, records) = ZipSurgery.Split(DeltaZip(bundle));

        var edge = records.ToList();
        edge[1] = ZipSurgery.WithExtra(edge[1], ZipSurgery.ExtraBlock(0xCAFE, 1020));
        Assert.True(Extract(bundle, ZipSurgery.Join(body, edge)).Ok);

        var over = records.ToList();
        over[1] = ZipSurgery.WithExtra(over[1], ZipSurgery.ExtraBlock(0xCAFE, 1021));
        Refused(bundle, ZipSurgery.Join(body, over), BundleFault.NotZip);
    }

    [Fact]
    public void A_central_record_that_points_at_no_local_header_is_refused()
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/NOTICE.txt").LocalHeaderOffset = 7), BundleFault.NotZip);

        var (body, records) = ZipSurgery.Split(DeltaZip(bundle));
        ZipSurgery.SetLocalOffset(records[1], (uint)body.Length);
        Refused(bundle, ZipSurgery.Join(body, records), BundleFault.NotZip);
    }

    [Fact]
    public void A_central_record_whose_local_header_belongs_to_another_file_is_refused()
    {
        var bundle = new TestBundle();
        bundle.Files["a.dll"] = Encoding.ASCII.GetBytes("the same bytes");
        bundle.Files["b.dll"] = Encoding.ASCII.GetBytes("the same bytes");
        string[] names = [.. Wanted, "a.dll", "b.dll"];
        var (body, records) = ZipSurgery.Split(DeltaZip(bundle, names: names));
        var a = records.Single(r => ZipSurgery.NameOf(r).EndsWith("/a.dll", StringComparison.Ordinal));
        var b = records.Single(r => ZipSurgery.NameOf(r).EndsWith("/b.dll", StringComparison.Ordinal));
        var offsetOfA = ZipSurgery.LocalOffsetOf(a);
        ZipSurgery.SetLocalOffset(a, ZipSurgery.LocalOffsetOf(b));
        ZipSurgery.SetLocalOffset(b, offsetOfA);

        var result = Refused(bundle, ZipSurgery.Join(body, records), BundleFault.ZipAmbiguous, wanted: names);
        Assert.Contains("local header", result.Detail);
    }

    [Fact]
    public void The_unchanged_pieces_put_together_again_are_the_good_zip()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle);
        var (body, records) = ZipSurgery.Split(zip);
        Assert.Equal(zip, ZipSurgery.Join(body, records));
        Assert.True(Extract(bundle, ZipSurgery.Join(body, records)).Ok);
    }

    // ------------------------------------------------------------------------------------------------- the subset rules (S5)

    [Fact]
    public void An_entry_that_the_list_does_not_have_is_refused()
    {
        var bundle = new TestBundle();
        var result = Refused(bundle, DeltaZip(bundle, names: [.. Wanted, "LICENSE"]), BundleFault.FileSetMismatch);
        Assert.Contains("LICENSE", result.Detail);
    }

    [Fact]
    public void An_entry_that_the_list_has_and_the_zip_lacks_is_refused()
    {
        var bundle = new TestBundle();
        var result = Refused(bundle, DeltaZip(bundle, names: Wanted.Where(n => n != "NOTICE.txt")), BundleFault.FileSetMismatch);
        Assert.Contains("NOTICE.txt", result.Detail);
    }

    [Fact]
    public void An_entry_spelled_with_other_letters_than_the_list_is_refused()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle, e => Find(e, "/System.Runtime.dll").Name = bundle.Root + "/system.runtime.dll");
        var result = Refused(bundle, zip, BundleFault.FileSetMismatch);
        Assert.Contains("spelled", result.Detail);
    }

    [Fact]
    public void A_name_the_outer_manifest_does_not_list_is_refused_even_when_zip_and_list_agree()
    {
        var bundle = new TestBundle();
        string[] names = [.. Wanted, "zzz.dll"];
        var zip = DeltaZip(bundle, e => e.Add(Named(bundle, "{root}/zzz.dll")), names);
        var result = Refused(bundle, zip, BundleFault.DeltaReleaseMismatch, wanted: names);
        Assert.Contains("zzz.dll", result.Detail);
    }

    [Fact]
    public void A_list_spelled_in_other_letters_than_the_outer_manifest_is_refused()
    {
        var bundle = new TestBundle();
        string[] names = [.. Wanted.Where(n => n != "NOTICE.txt"), "notice.txt"];
        var zip = DeltaZip(bundle, e => Find(e, "/NOTICE.txt").Name = bundle.Root + "/notice.txt");
        var result = Refused(bundle, zip, BundleFault.DeltaReleaseMismatch, wanted: names);
        Assert.Contains("spelled", result.Detail);
    }

    [Fact]
    public void An_empty_list_is_refused_and_two_empty_sets_are_not_a_match()
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle), BundleFault.DeltaBadFiles, wanted: []);

        // A zip with no files at all, and a list with none: the sets are equal and empty, and it is still not a delta.
        var empty = TestBundle.Write([Named(bundle, "{root}/", [])]);
        var sink = new Sink();
        var result = Extract(bundle, empty, sink, wanted: []);
        Assert.False(result.Ok, result.ToString());
        Assert.Empty(sink.Created);
    }

    [Fact]
    public void A_list_of_every_file_of_the_release_is_refused()
    {
        var bundle = new TestBundle();
        var all = bundle.Outer().Files.Select(f => f.Path).ToArray();
        Refused(bundle, bundle.Zip(), BundleFault.DeltaBadFiles, wanted: all);

        // one fewer than all passes
        var almost = all.Where(n => n != "LICENSE").ToArray();
        Assert.True(Extract(bundle, DeltaZip(bundle, names: almost), wanted: almost).Ok);
    }

    [Fact]
    public void A_list_without_the_inner_manifest_is_refused()
    {
        var bundle = new TestBundle();
        string[] names = Wanted.Where(n => n != BundleFormat.InnerManifestName).ToArray();
        Refused(bundle, DeltaZip(bundle, names: names), BundleFault.DeltaBadFiles, wanted: names);
    }

    [Fact]
    public void A_name_twice_in_the_list_is_refused()
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle), BundleFault.DeltaBadFiles, wanted: [.. Wanted, "NOTICE.txt"]);
    }

    [Fact]
    public void The_outer_manifest_must_list_the_inner_manifest()
    {
        var bundle = new TestBundle();
        var outer = new BundleManifest(bundle.Version, bundle.BuildId, bundle.Outer().Files.Where(f => f.Path != BundleFormat.InnerManifestName));
        Refused(bundle, DeltaZip(bundle), BundleFault.DeltaReleaseMismatch, outer: outer);
    }

    // ----------------------------------------------------------------------------------------------------------------- manifest and files

    [Fact]
    public void A_file_with_other_content_of_the_same_length_is_refused_on_its_hash()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle, e =>
        {
            var entry = Find(e, "/System.Runtime.dll");
            entry.Data = (byte[])entry.Data.Clone();
            entry.Data[100] ^= 0x01;
        });
        var result = Refused(bundle, zip, BundleFault.HashMismatch);
        Assert.Contains("System.Runtime.dll", result.Detail);
    }

    [Fact]
    public void A_file_of_another_length_is_refused_on_its_length()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle, e =>
        {
            var entry = Find(e, "/System.Runtime.dll");
            entry.Data = entry.Data[..^1];
        });
        var result = Refused(bundle, zip, BundleFault.LengthMismatch);
        Assert.Contains("System.Runtime.dll", result.Detail);
    }

    [Fact]
    public void A_header_that_says_another_length_than_the_manifest_is_refused()
    {
        var bundle = new TestBundle();
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/System.Runtime.dll").UncompressedSize = 10), BundleFault.LengthMismatch);
    }

    [Fact]
    public void An_entry_whose_deflate_stream_inflates_past_the_headers_and_the_manifest_is_refused_on_its_length()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle, e =>
        {
            var entry = Find(e, "/System.Runtime.dll");
            entry.Data = Encoding.ASCII.GetBytes(new string('r', 6000));
            entry.UncompressedSize = 3000;
        });
        var result = Refused(bundle, zip, BundleFault.LengthMismatch);
        Assert.Contains("System.Runtime.dll", result.Detail);
    }

    [Fact]
    public void An_entry_that_is_shorter_than_its_headers_and_the_manifest_say_is_refused()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle, e =>
        {
            var entry = Find(e, "/System.Runtime.dll");
            entry.Data = Encoding.ASCII.GetBytes(new string('r', 2000));
            entry.UncompressedSize = 3000;
        });
        var sink = new Sink();
        var result = Extract(bundle, zip, sink);
        Assert.False(result.Ok);
        Assert.True(result.Fault is BundleFault.LengthMismatch or BundleFault.NotZip or BundleFault.ReadFailed, result.ToString());
        Assert.Empty(sink.Created);
    }

    [Fact]
    public void The_inner_manifest_must_be_the_one_the_outer_manifest_hashes()
    {
        var bundle = new TestBundle();
        var other = (byte[])bundle.InnerBytes().Clone();
        other[^3] ^= 0x01;
        var result = Refused(bundle, DeltaZip(bundle), BundleFault.HashMismatch, outer: bundle.Outer(other));
        Assert.Contains(BundleFormat.InnerManifestName, result.Detail);
    }

    [Fact]
    public void The_outer_and_the_inner_manifest_must_say_the_same_build_and_version()
    {
        var bundle = new TestBundle();
        var files = bundle.Files.Select(f => TestBundle.Line(f.Key, f.Value));

        var otherBuild = new BundleManifest(bundle.Version, "ffffffff-ffff-4fff-8fff-ffffffffffff", files).ToUtf8Bytes();
        var result = Refused(bundle, DeltaZip(bundle, e => Find(e, "/" + BundleFormat.InnerManifestName).Data = otherBuild), BundleFault.OuterInnerMismatch, outer: bundle.Outer(otherBuild));
        Assert.Contains("build id", result.Detail);

        var otherVersion = new BundleManifest("0.5.1", bundle.BuildId, files).ToUtf8Bytes();
        result = Refused(bundle, DeltaZip(bundle, e => Find(e, "/" + BundleFormat.InnerManifestName).Data = otherVersion), BundleFault.OuterInnerMismatch, outer: bundle.Outer(otherVersion));
        Assert.Contains("0.5.1", result.Detail);
    }

    [Fact]
    public void The_inner_manifest_must_list_what_the_outer_one_lists_without_itself()
    {
        var bundle = new TestBundle();

        var fewer = new BundleManifest(bundle.Version, bundle.BuildId, bundle.Files.Where(f => f.Key != "LICENSE").Select(f => TestBundle.Line(f.Key, f.Value))).ToUtf8Bytes();
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/" + BundleFormat.InnerManifestName).Data = fewer), BundleFault.InnerFilesMismatch, outer: bundle.Outer(fewer));

        var otherHash = new BundleManifest(
            bundle.Version,
            bundle.BuildId,
            bundle.Files.Select(f => f.Key == "LICENSE" ? new BundleFile(f.Key, f.Value.Length, new string('0', 64)) : TestBundle.Line(f.Key, f.Value))).ToUtf8Bytes();
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/" + BundleFormat.InnerManifestName).Data = otherHash), BundleFault.InnerFilesMismatch, outer: bundle.Outer(otherHash));

        var itself = new BundleManifest(
            bundle.Version,
            bundle.BuildId,
            bundle.Files.Select(f => TestBundle.Line(f.Key, f.Value)).Append(new BundleFile(BundleFormat.InnerManifestName, 1, new string('0', 64)))).ToUtf8Bytes();
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/" + BundleFormat.InnerManifestName).Data = itself), BundleFault.InnerFilesMismatch, outer: bundle.Outer(itself));
    }

    [Fact]
    public void An_inner_manifest_the_strict_reader_refuses_is_refused_with_the_readers_reason()
    {
        var bundle = new TestBundle();

        var bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble().Concat(bundle.InnerBytes()).ToArray();
        var result = Refused(bundle, DeltaZip(bundle, e => Find(e, "/" + BundleFormat.InnerManifestName).Data = bom), BundleFault.ManifestBom, outer: bundle.Outer(bom));
        Assert.Contains(BundleFormat.InnerManifestName, result.Detail);

        var garbage = Encoding.ASCII.GetBytes("this is not json");
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/" + BundleFormat.InnerManifestName).Data = garbage), BundleFault.ManifestSyntax, outer: bundle.Outer(garbage));

        var duplicate = Encoding.ASCII.GetBytes("{ \"format\": \"pcm-bundle/1\", \"format\": \"pcm-bundle/1\" }");
        Refused(bundle, DeltaZip(bundle, e => Find(e, "/" + BundleFormat.InnerManifestName).Data = duplicate), BundleFault.DuplicateKey, outer: bundle.Outer(duplicate));
    }

    [Fact]
    public void The_gate_file_must_have_the_bytes_fixed_in_this_program_should_a_list_carry_it()
    {
        var bundle = new TestBundle();
        bundle.Files[BundleFormat.GateFileName] = Encoding.ASCII.GetBytes("another gate");
        string[] names = [.. Wanted, BundleFormat.GateFileName];
        var result = Refused(bundle, DeltaZip(bundle, names: names), BundleFault.GateFileChanged, wanted: names);
        Assert.Contains(BundleFormat.GateFileName, result.Detail);
    }

    [Fact]
    public void A_refusal_does_not_print_a_control_character()
    {
        var bundle = new TestBundle();
        var result = Extract(bundle, DeltaZip(bundle, e => e.Add(Named(bundle, "{root}/x\u0001\u001b[2J.dll"))));
        Assert.False(result.Ok);
        Assert.DoesNotContain(result.Detail, c => char.IsControl(c));
    }

    // ------------------------------------------------------------------------------------------------------------------------- limits

    [Fact]
    public void The_zip_size_limit_is_checked_at_its_edge()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle);
        Assert.True(Extract(bundle, zip, limits: new Limits { ZipBytes = zip.Length }).Ok);
        Refused(bundle, zip, BundleFault.ZipTooLarge, limits: new Limits { ZipBytes = zip.Length - 1 });
    }

    [Fact]
    public void The_file_count_limit_is_checked_at_its_edge()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle);
        Assert.True(Extract(bundle, zip, limits: new Limits { Files = Wanted.Length }).Ok);
        Refused(bundle, zip, BundleFault.TooManyFiles, limits: new Limits { Files = Wanted.Length - 1 });
    }

    [Fact]
    public void The_total_size_limit_is_checked_at_its_edge()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle);
        var total = Wanted.Sum(n => (long)(n == BundleFormat.InnerManifestName ? bundle.InnerBytes().Length : bundle.Files[n].Length));
        Assert.True(Extract(bundle, zip, limits: new Limits { TotalBytes = total }).Ok);
        Refused(bundle, zip, BundleFault.TotalTooLarge, limits: new Limits { TotalBytes = total - 1 });
    }

    [Fact]
    public void The_manifest_size_limit_is_checked_at_its_edge()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle);
        var length = bundle.InnerBytes().Length;
        Assert.True(Extract(bundle, zip, limits: new Limits { ManifestBytes = length }).Ok);
        Refused(bundle, zip, BundleFault.ManifestTooLarge, limits: new Limits { ManifestBytes = length - 1 });
    }

    // ------------------------------------------------------------------------------------------------- a stream that fails, the destination

    [Theory]
    [InlineData("io")]
    [InlineData("not supported")]
    [InlineData("disposed")]
    [InlineData("unauthorized")]
    public void A_stream_that_fails_on_any_read_gives_a_refusal_and_never_an_exception(string kind)
    {
        Func<Exception> failure = kind switch
        {
            "io" => () => new IOException("the disk went away"),
            "not supported" => () => new NotSupportedException("no"),
            "disposed" => () => new ObjectDisposedException("zip"),
            _ => () => new UnauthorizedAccessException("denied"),
        };

        var bundle = new TestBundle();
        var zip = DeltaZip(bundle);
        var reached = 0;
        for (var failOn = 1; failOn <= 20_000; failOn++)
        {
            using var stream = new FailingReadStream(new MemoryStream(zip), failOn, failure);
            var sink = new Sink();
            BundleResult result;
            try
            {
                result = BundleZip.ExtractSubset(stream, bundle.Version, bundle.Outer(), Wanted, Limits.Default, sink.Create);
            }
            catch (Exception ex) when (sink.Created.Count > 0 && ex is IOException or UnauthorizedAccessException)
            {
                // While writing, an IO error cannot be told from one of the destination, and (as in Extract) it is the caller's, who maps it to "could not stage" (Transient, I9).
                // The judging pass before it, which does no writing, must still never throw.
                reached++;
                continue;
            }
            catch (Exception ex)
            {
                Assert.Fail($"the failure of read {failOn} ({kind}) escaped as {ex.GetType().Name}: {ex.Message}");
                return;
            }

            if (!stream.Triggered)
            {
                Assert.True(result.Ok, result.ToString());
                Assert.True(reached > 20, $"only {reached} reads were swept");
                return;
            }

            reached++;
            Assert.False(result.Ok, $"the failure of read {failOn} ({kind}) was swallowed");
            Assert.True(result.Fault is BundleFault.NotZip or BundleFault.ReadFailed, $"read {failOn} ({kind}): {result}");
        }

        Assert.Fail("the sweep never ended");
    }

    [Fact]
    public void An_error_of_the_destination_is_the_callers_and_is_not_caught()
    {
        var bundle = new TestBundle();
        var zip = DeltaZip(bundle);
        using var stream = new MemoryStream(zip);
        Assert.Throws<IOException>(() => BundleZip.ExtractSubset(stream, bundle.Version, bundle.Outer(), Wanted, Limits.Default, _ => throw new IOException("disk full")));

        // a verdict of the caller's own (the delta path's containment check) comes through as itself, not as a read error
        stream.Position = 0;
        Assert.Throws<ContainmentStandIn>(() => BundleZip.ExtractSubset(stream, bundle.Version, bundle.Outer(), Wanted, Limits.Default, _ => throw new ContainmentStandIn()));
    }

    private sealed class ContainmentStandIn : Exception;

    [Fact]
    public void The_bytes_that_are_written_are_the_ones_that_are_checked_again()
    {
        // The zip is judged in full, then read again to be written: if its bytes change in between, the second reading is the one that counts.
        var bundle = new TestBundle();
        var zip = TestBundle.WriteStored(Entries(bundle));
        var data = Encoding.ASCII.GetBytes(new string('r', 3000));
        var at = zip.AsSpan().IndexOf(data);
        Assert.True(at > 0);

        var sink = new Sink { OnCreate = _ => zip[at + 100] ^= 0x01 };
        using var stream = new MemoryStream(zip);
        var result = BundleZip.ExtractSubset(stream, bundle.Version, bundle.Outer(), Wanted, Limits.Default, sink.Create);
        Assert.Equal(BundleFault.HashMismatch, result.Fault);
        Assert.Contains("System.Runtime.dll", result.Detail);
    }

    [Fact]
    public void A_file_that_comes_out_shorter_than_the_manifest_says_on_the_second_reading_is_a_length_mismatch_and_not_a_hash_one()
    {
        // The same TOCTOU as above, with the zip cut short instead of changed: the judging pass reads the whole zip, the writing pass finds System.Runtime.dll ending after 100 of
        // its 3000 bytes. The length check comes before the hash check, so the refusal must be LengthMismatch and must say how many bytes were read.
        var bundle = new TestBundle();
        var zip = TestBundle.WriteStored(Entries(bundle));
        var at = zip.AsSpan().IndexOf(Encoding.ASCII.GetBytes(new string('r', 3000)));
        Assert.True(at > 0);

        using var stream = new ShortenedAfterStream(new MemoryStream(zip));
        var sink = new Sink { OnCreate = name => stream.CutAt = name == "System.Runtime.dll" ? at + 100 : null };
        var result = BundleZip.ExtractSubset(stream, bundle.Version, bundle.Outer(), Wanted, Limits.Default, sink.Create);
        Assert.False(result.Ok);
        Assert.Equal(BundleFault.LengthMismatch, result.Fault);
        Assert.Contains("System.Runtime.dll", result.Detail, StringComparison.Ordinal);
        Assert.Contains("100 bytes were read", result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("ja/PcMieru.Core.resources.dll", sink.Created); // it stopped at the first file that was wrong
    }

    // ------------------------------------------------------------------------------------------------------------------------- misuse

    [Fact]
    public void The_arguments_are_checked()
    {
        var bundle = new TestBundle();
        using var stream = new MemoryStream(DeltaZip(bundle));
        var sink = new Sink();
        Assert.Throws<ArgumentNullException>(() => BundleZip.ExtractSubset(null!, "0.5.0", bundle.Outer(), Wanted, Limits.Default, sink.Create));
        Assert.Throws<ArgumentNullException>(() => BundleZip.ExtractSubset(stream, "0.5.0", null!, Wanted, Limits.Default, sink.Create));
        Assert.Throws<ArgumentNullException>(() => BundleZip.ExtractSubset(stream, "0.5.0", bundle.Outer(), null!, Limits.Default, sink.Create));
        Assert.Throws<ArgumentNullException>(() => BundleZip.ExtractSubset(stream, "0.5.0", bundle.Outer(), Wanted, null!, sink.Create));
        Assert.Throws<ArgumentNullException>(() => BundleZip.ExtractSubset(stream, "0.5.0", bundle.Outer(), Wanted, Limits.Default, null!));
    }
}
