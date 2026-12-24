using System.Text;

namespace PcMieru.Link.Tests;

public sealed class ListingFolderTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 24, 10, 15, 30);
    private static readonly byte[] Words = Encoding.UTF8.GetBytes("words");

    private readonly string _root = Directory.CreateTempSubdirectory("pcm-link-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static byte[] Condition() => File.ReadAllBytes(Path.Combine(Samples.Root, "tests", "Shared", "condition", "usb-desktop-warnings.json"));

    private static (string, byte[])[] Everything() =>
    [
        ("pcm-condition-20261224-101000.json", Condition()),
        ("pcm-checkup-20261224-101000.json", Words),
        ("pcm-listing-20261224-101100.txt", Words),
        ("pcm-card-20261224-101100.png", Samples.Png()),
        ("pcm-analysis-20261224-101100.txt", Words),
        ("pcm-screen-20261224-100000.png", Samples.Png()),
        ("pcm-screen-20261224-100100.png", Samples.Png()),
        ("pcm-erase-20261224-090000.json", Words),
        ("pcm-erase-20261224-090000.txt", Words),
    ];

    private static string[] Sorted(IEnumerable<string> paths) => [.. paths.Select(p => p.Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private Task<ListingResult> Save(string? model, IReadOnlyList<LinkFile> files, Func<LinkFile, byte[]> data, CancellationToken ct = default) =>
        ListingFolder.SaveAsync(_root, model, Now, files, (f, _) => Task.FromResult(data(f)), ct);

    private static LinkFile Named(string name) => new(name, 0, "");

    [Fact]
    public async Task One_PC_becomes_one_folder_with_its_files_in_their_places()
    {
        using var device = new FakeDevice();
        device.Files.AddRange(Everything());
        await using var pc = await device.ConnectAsync();
        var result = await pc.SaveListingAsync(_root);

        Assert.StartsWith(Path.Combine(_root, "Book 14 "), result.Folder, StringComparison.Ordinal);
        Assert.Empty(result.Missing);
        var files = Directory.EnumerateFiles(result.Folder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(result.Folder, p));
        Assert.Equal(
            Sorted(
            [
                "出品文.txt", "出品カード.png",
                "画面/pcm-screen-20261224-100000.png", "画面/pcm-screen-20261224-100100.png",
                "記録/pcm-condition-20261224-101000.json", "記録/pcm-checkup-20261224-101000.json", "記録/pcm-analysis-20261224-101100.txt",
                "記録/pcm-erase-20261224-090000.json", "記録/pcm-erase-20261224-090000.txt",
            ]),
            Sorted(files));
        Assert.Equal(Sorted(files), Sorted(result.Written));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(result.Folder, "外観写真")));
        Assert.True(result.HasText && result.HasCard);
        Assert.Equal(ListingCondition.Accepted, result.ConditionState);
        Assert.NotNull(result.Condition);
    }

    [Fact]
    public async Task A_condition_file_that_the_import_refuses_is_kept_but_is_not_a_result()
    {
        var result = await Save("x", [Named("pcm-condition-20261224-101000.json")], _ => Words);

        Assert.Equal(ListingCondition.Rejected, result.ConditionState);
        Assert.Null(result.Condition);
        Assert.NotNull(result.ConditionError);
        Assert.True(File.Exists(Path.Combine(result.Folder, "記録", "pcm-condition-20261224-101000.json")));
        Assert.False(result.HasText);
    }

    [Fact]
    public async Task The_newest_listing_gets_the_plain_name_and_the_other_is_kept_among_the_records()
    {
        var result = await Save(
            "x",
            [Named("pcm-listing-20261224-090000.txt"), Named("pcm-listing-20261224-101000.txt")],
            f => Encoding.UTF8.GetBytes(f.Name));

        Assert.Equal("pcm-listing-20261224-101000.txt", File.ReadAllText(Path.Combine(result.Folder, "出品文.txt")));
        Assert.True(File.Exists(Path.Combine(result.Folder, "記録", "pcm-listing-20261224-090000.txt")));
    }

    [Fact]
    public async Task What_is_already_there_is_never_written_over()
    {
        var taken = Path.Combine(_root, "x 20261224-101530");
        Directory.CreateDirectory(taken);
        File.WriteAllText(Path.Combine(taken, "出品文.txt"), "mine");
        File.WriteAllText(taken + " (2)", "a file with the name of the next folder");

        var first = await Save("x", [Named("pcm-listing-20261224-101000.txt")], _ => Words);
        var second = await Save("x", [Named("pcm-listing-20261224-101000.txt")], _ => Words);

        Assert.Equal((taken + " (3)", taken + " (4)"), (first.Folder, second.Folder));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(taken, "出品文.txt")));
        Assert.Single(Directory.EnumerateFiles(taken));
    }

    [Theory]
    [InlineData(null, "PC")]
    [InlineData("", "PC")]
    [InlineData(" . ", "PC")]
    [InlineData("Book 14. ", "Book 14")]
    [InlineData("a<b>c:d\"e/f\\g|h?i*j", "a_b_c_d_e_f_g_h_i_j")]
    [InlineData("..\\..\\Windows", "___Windows")]
    [InlineData("..", "PC")]
    [InlineData("a..b", "a_b")]
    [InlineData("tab\there\u202Egnp", "tabheregnp")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("Com1", "_Com1")]
    [InlineData("LPT¹", "_LPT¹")]
    [InlineData("AUX .x", "_AUX .x")]
    [InlineData("CONSOLE", "CONSOLE")]
    public void A_model_name_cannot_choose_a_place(string? model, string expected) => Assert.Equal(expected, ListingFolder.SafeModel(model));

    [Fact]
    public async Task A_long_name_is_cut_and_the_folder_stays_in_the_chosen_place()
    {
        Assert.Equal(60, ListingFolder.SafeModel(new string('a', 300)).Length);
        Assert.Equal(59, ListingFolder.SafeModel(new string('a', 59) + "😀").Length);
        foreach (var model in new[] { new string('a', 300), "..\\..\\x", "C:\\x", "\\\\server\\share" })
        {
            var result = await Save(model, [], _ => Words);
            Assert.Equal(_root, Path.GetDirectoryName(result.Folder));
        }
    }

    [Fact]
    public async Task A_place_that_cannot_be_written_makes_nothing_and_says_so()
    {
        var file = Path.Combine(_root, "a file");
        File.WriteAllText(file, "");
        foreach (var root in new[] { file, "relative", "" })
        {
            var e = await Assert.ThrowsAsync<LinkException>(
                () => ListingFolder.SaveAsync(root, "x", Now, [], (_, _) => Task.FromResult(Words), CancellationToken.None));
            Assert.Equal(LinkError.Folder, e.Error);
        }

        Assert.False(Directory.Exists("relative"));
    }

    [Fact]
    public async Task A_file_that_cannot_be_written_is_named_and_the_others_are_written()
    {
        var folder = Path.Combine(_root, "x 20261224-101530");
        var result = await Save(
            "x",
            [Named("pcm-listing-20261224-101000.txt"), Named("pcm-card-20261224-101000.png")],
            f =>
            {
                if (f.Name.StartsWith("pcm-card", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(Path.Combine(folder, "出品カード.png"));
                }

                return Words;
            });

        Assert.Equal([new ListingMissing("pcm-card-20261224-101000.png", ListingMissingReason.Write)], result.Missing);
        Assert.Equal(["出品文.txt"], result.Written);
        Assert.False(result.HasCard);
    }

    [Fact]
    public async Task A_connection_lost_half_way_returns_what_was_made_and_what_is_missing()
    {
        var files = 0;
        using var device = new FakeDevice { On = (op, _, _) => op == "file" && ++files > 2 ? Answer.Drop : null };
        device.Files.AddRange(Everything());
        await using var pc = await device.ConnectAsync();
        var result = await pc.SaveListingAsync(_root);

        Assert.Equal(2, result.Written.Count);
        Assert.Equal(Everything().Length - 2, result.Missing.Count);
        Assert.All(result.Missing, m => Assert.Equal(ListingMissingReason.Disconnected, m.Reason));
    }

    [Fact]
    public async Task A_refused_file_does_not_stop_the_rest()
    {
        using var device = new FakeDevice
        {
            On = (op, request, id) => op == "file" && ((string)request["name"]!).StartsWith("pcm-listing", StringComparison.Ordinal)
                ? FakeDevice.Refuse(id, "notFound")
                : null,
        };
        device.Files.AddRange(Everything());
        await using var pc = await device.ConnectAsync();
        var result = await pc.SaveListingAsync(_root);

        Assert.Equal([new ListingMissing("pcm-listing-20261224-101100.txt", ListingMissingReason.Refused)], result.Missing);
        Assert.Equal(Everything().Length - 1, result.Written.Count);
    }

    [Fact]
    public async Task Cancelling_keeps_what_was_made()
    {
        using var cancel = new CancellationTokenSource();
        var result = await Save(
            "x",
            [Named("pcm-listing-20261224-101000.txt"), Named("pcm-card-20261224-101000.png")],
            _ =>
            {
                cancel.Cancel();
                return Words;
            },
            cancel.Token);

        Assert.Single(result.Written);
        Assert.Equal(ListingMissingReason.Cancelled, Assert.Single(result.Missing).Reason);
    }

    [Fact]
    public void The_default_place_is_under_Documents_wherever_that_is() =>
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify), "PCMieru", "出品"),
            ListingFolder.DefaultRoot);
}
