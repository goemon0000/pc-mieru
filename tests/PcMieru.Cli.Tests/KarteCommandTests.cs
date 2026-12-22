using PcMieru.Checks;
using PcMieru.Cli.Commands;
using PcMieru.Core.Karte;
using PcMieru.TestSupport;

namespace PcMieru.Cli.Tests;

/// <summary><c>pcmi karte</c>: the monthly table from a folder of made-up records. It writes nothing unless a record is asked for.</summary>
public class KarteCommandTests
{
    private static DateTimeOffset At(int month, int day) => new(2026, month, day, 3, 0, 0, TimeSpan.Zero);

    private static Task<CliResult> RunAsync(TempFolder data, Language language, params string[] args) =>
        CliRun.RunAsync(["karte", .. args], language: language, checks: new CliChecks(data.Path, LegacyDirectory: null));

    private static string Folder(TempFolder data) => Path.Combine(data.Path, "karte");

    private static async Task Fill(TempFolder data, params KarteDocument[] records)
    {
        var store = new KarteStore(Folder(data));
        foreach (var record in records)
        {
            Assert.Equal(CheckSaveStatus.Saved, (await store.SaveAsync(record)).Status);
        }
    }

    private static string[] Snapshot(TempFolder data) => !Directory.Exists(data.Path) ? []
        : [.. Directory.EnumerateFiles(data.Path, "*", SearchOption.AllDirectories).Select(f => $"{f} {File.GetLastWriteTimeUtc(f):O} {new FileInfo(f).Length}").Order(StringComparer.Ordinal)];

    [Fact]
    public async Task No_record_says_so_and_makes_no_folder()
    {
        using var data = new TempFolder();
        var result = await RunAsync(data, Language.Ja);
        Assert.Equal((0, ""), (result.ExitCode, result.Err));
        Assert.StartsWith("まだ記録がありません。\n", result.Out, StringComparison.Ordinal);
        Assert.Contains("CPU", result.Out, StringComparison.Ordinal); // which fans are not read
        Assert.False(Directory.Exists(data.Path));
    }

    [Fact]
    public async Task The_months_are_printed_per_part_with_the_gap_the_drop_and_the_notes()
    {
        using var data = new TempFolder();
        await Fill(data,
            KarteSamples.Record(At(5, 9), [KarteSamples.Drive("Sample SSD 1TB", 1200, 8200), KarteSamples.Drive("Sample HDD 4TB", 9000, 400)], [KarteSamples.Gpu("Sample GPU 12GB", 48, 0, 0)]),
            KarteSamples.Record(At(6, 10), [KarteSamples.Drive("Sample SSD 1TB", 1320, 8350), KarteSamples.Drive("Sample HDD 4TB", 9100, 420)], [KarteSamples.Gpu("Sample GPU 12GB", 51, 32, 1240)]),
            KarteSamples.Record(At(9, 11), [KarteSamples.Drive("Sample SSD 1TB", 40, 60, 3), KarteSamples.Unread("Sample HDD 4TB")], [KarteSamples.Gpu("Sample GPU 12GB", 47, null, null)]));
        var before = Snapshot(data);

        var result = await RunAsync(data, Language.En);
        Assert.Equal((0, ""), (result.ExitCode, result.Err));
        foreach (var part in new[] { "Sample SSD 1TB #1\n", "Sample SSD 1TB #2\n", "Sample HDD 4TB\n", "GPU: Sample GPU 12GB\n", "2026-07 – 2026-08", "no record", "not measured", "32% / 1240 rpm", "150 GB", "is not known" })
        {
            Assert.Contains(part, result.Out, StringComparison.Ordinal);
        }

        Assert.Equal(before, Snapshot(data));
        var japanese = await RunAsync(data, Language.Ja);
        Assert.Contains("測れず", japanese.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_damaged_file_is_counted_on_stderr_and_not_touched()
    {
        using var data = new TempFolder();
        await Fill(data, KarteSamples.Record(At(5, 9), KarteSamples.Drive("Sample A", 100)));
        await File.WriteAllTextAsync(Path.Combine(Folder(data), $"karte-20260601T000000000Z-{Guid.NewGuid():N}.json"), "{ broken");
        var before = Snapshot(data);
        var result = await RunAsync(data, Language.En);
        Assert.Equal((0, "Records that are damaged and could not be read: 1\n"), (result.ExitCode, result.Err));
        Assert.Contains("Sample A", result.Out, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(data));
    }

    [Fact]
    public async Task Sample_data_is_never_recorded()
    {
        using var data = new TempFolder();
        var result = await RunAsync(data, Language.En, "--record");
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.Out);
        Assert.EndsWith(KarteText.SampleRefused(Language.En) + "\n", result.Err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(data.Path));
    }

    [Fact]
    public async Task Saving_says_the_time_and_a_failure_says_why()
    {
        using var data = new TempFolder();
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        using var context = new CliContext(new CliEnvironment(new StringReader(""), output, error, o => CliRun.Services(o), 120, Language.En, null,
            new CliChecks(data.Path, LegacyDirectory: null)), Language.En, CancellationToken.None);
        var record = KarteSamples.Record(At(5, 9), KarteSamples.Drive("Sample A", 100));
        var store = new KarteStore(context.KarteFolder);
        Assert.Equal(Path.GetFullPath(Folder(data)), Path.GetFullPath(store.Root));

        Assert.Equal(ExitCode.Success, await KarteCommand.SaveAsync(context, store, record));
        Assert.Contains("2026-05-09", output.ToString(), StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(Folder(data)));
        Assert.Equal("", error.ToString());

        Assert.Equal(ExitCode.Failure, await KarteCommand.SaveAsync(context, store, record)); // the same record again
        Assert.NotEqual("", error.ToString());
        Assert.Single(Directory.GetFiles(Folder(data)));
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("--delete")]
    public async Task There_is_nothing_else_to_ask_for(string argument)
    {
        using var data = new TempFolder();
        Assert.Equal(2, (await RunAsync(data, Language.En, argument)).ExitCode);
    }
}
