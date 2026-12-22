using System.Text;
using PcMieru.Checks;
using PcMieru.Core.Resale;

namespace PcMieru.Cli.Tests;

public class ResaleCommandTests
{
    private static string Fixture(string name = "usb-desktop-warnings")
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "PcMieru.slnx")))
        {
            directory = directory.Parent!;
        }

        return Path.Combine(directory.FullName, "tests", "Shared", "condition", name + ".json");
    }

    [Fact]
    public async Task Import_uses_no_live_services_and_json_does_not_mix_seller_notes()
    {
        using var temp = new TempFolder(create: true);
        var notes = Path.Combine(temp.Path, "listing.json");
        File.WriteAllText(notes, """{"format":"pcm-listing/1","defects":"Seller-only note"}""");
        var result = await CliRun.RunAsync(["resale", "--from", Fixture(), "--notes", notes, "--json"],
            configure: _ => throw new InvalidOperationException("Live services must not be used for an import."));
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Err);
        var document = ConditionImporter.Import(Encoding.UTF8.GetBytes(result.Out));
        Assert.Equal("PCMieruUsb", document.Producer.App);
        Assert.False(document.ClockTrusted);
        Assert.DoesNotContain("Seller-only note", result.Out);
        var text = await CliRun.RunAsync(["resale", "--from", Fixture(), "--notes", notes]);
        Assert.Equal(0, text.ExitCode);
        Assert.Contains("Seller-only note", text.Out);
    }

    [Fact]
    public async Task Output_requires_force_and_uses_utf8_without_bom()
    {
        using var temp = new TempFolder(create: true);
        var output = Path.Combine(temp.Path, "out.json");
        File.WriteAllText(output, "keep");
        var args = new[] { "resale", "--from", Fixture(), "--json", "-o", output };
        var refused = await CliRun.RunAsync(args);
        Assert.Equal(1, refused.ExitCode);
        Assert.Equal("keep", File.ReadAllText(output));
        var written = await CliRun.RunAsync([.. args, "--force"]);
        Assert.Equal(0, written.ExitCode);
        Assert.Empty(written.Out);
        Assert.Equal(ConditionDocument.FormatId, ConditionImporter.Import(File.ReadAllBytes(output)).Format);
    }

    [Fact]
    public async Task Invalid_import_writes_localized_reason_and_no_output()
    {
        using var temp = new TempFolder(create: true);
        var input = Path.Combine(temp.Path, "invalid.json");
        File.WriteAllText(input, """{"format":"pcm-condition/2"}""");
        var result = await CliRun.RunAsync(["resale", "--from", input], language: Language.Ja);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Out);
        Assert.Contains("FutureFormat", result.Err);
        Assert.Contains("新しい版", result.Err);
    }

    [Fact]
    public async Task Live_collection_reads_history_without_quarantining_bad_files()
    {
        using var temp = new TempFolder();
        var folder = Path.Combine(temp.Path, "checks");
        var ended = CheckTime.TruncateToMilliseconds(DateTimeOffset.UtcNow);
        var result = CheckSamples.SystemOk() with
        {
            App = "PCMieru 0.8.1", StartedAtUtc = ended.AddMinutes(-10), EndedAtUtc = ended
        };
        await CheckSamples.SeedAsync(folder, result);
        var broken = Path.Combine(folder, "system-" + ended.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'") +
            "-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(broken, "{ broken");
        var filesBefore = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        var cli = await CliRun.RunAsync(["resale", "--json"], checks: new CliChecks(temp.Path));
        Assert.Equal(0, cli.ExitCode);
        var doc = ConditionImporter.Import(Encoding.UTF8.GetBytes(cli.Out));
        var check = Assert.Single(doc.Checks);
        Assert.Equal("0.8.1", check.AppVersion);
        Assert.Equal(600, check.DurationSec);
        Assert.Equal(filesBefore.Order(), Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order());
        // The text says that a record could not be read: the seller sees it before publishing.
        var text = await CliRun.RunAsync(["resale"], checks: new CliChecks(temp.Path));
        Assert.Equal(0, text.ExitCode);
        Assert.Contains(Strings.Get("report.resale.historyUnread", Language.En), text.Out);
        File.Delete(broken);
        var readable = await CliRun.RunAsync(["resale"], checks: new CliChecks(temp.Path));
        Assert.DoesNotContain(Strings.Get("report.resale.historyUnread", Language.En), readable.Out);
    }

    private static Task<CliResult> CompareAsync(Language language, params string[] args) =>
        CliRun.RunAsync(["resale", "--compare", .. args], language: language,
            configure: _ => throw new InvalidOperationException("Live services must not be used for two files."));

    [Fact]
    public async Task Comparing_two_files_uses_no_live_services_and_differences_are_not_a_failure()
    {
        var result = await CompareAsync(Language.Ja, Fixture("windows-laptop"), "--from", Fixture());
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Err);
        Assert.Contains("【違う値】", result.Out);
        Assert.Contains("Example Core 7 1000U", result.Out);
        Assert.Contains("Example Ryzen 5 9999", result.Out);
        Assert.Contains(Strings.Get("report.resale.disclaimer", Language.Ja), result.Out);
        var same = await CompareAsync(Language.En, Fixture(), "--from", Fixture());
        Assert.Equal(0, same.ExitCode);
        Assert.Contains(Strings.Get("report.resale.compare.noDifference", Language.En), same.Out);
    }

    [Fact]
    public async Task Without_from_the_seller_is_compared_with_this_pc()
    {
        var result = await CliRun.RunAsync(["resale", "--compare", Fixture("windows-laptop")]);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(Strings.Get("report.resale.compare.title", Language.En), result.Out);
        Assert.Contains("Example Core 7 1000U", result.Out);
    }

    [Fact]
    public async Task A_comparison_refuses_a_bad_file_on_either_side()
    {
        using var temp = new TempFolder(create: true);
        var bad = Path.Combine(temp.Path, "bad.json");
        File.WriteAllText(bad, File.ReadAllText(Fixture("windows-laptop")).Replace("EXAMPLE", "EX\\u202eAMPLE"));
        var output = Path.Combine(temp.Path, "out.txt");
        foreach (var args in new[] { new[] { bad, "--from", Fixture() }, [Fixture(), "--from", bad], [bad], [Path.Combine(temp.Path, "none.json"), "--from", Fixture()] })
        {
            var result = await CompareAsync(Language.En, [.. args, "-o", output]);
            Assert.Equal(1, result.ExitCode);
            Assert.Empty(result.Out);
            Assert.NotEmpty(result.Err);
            Assert.DoesNotContain("\u202e", result.Err, StringComparison.Ordinal);
            Assert.False(File.Exists(output));
        }
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--short")]
    [InlineData("--notes")]
    public async Task A_comparison_does_not_take_the_options_of_the_listing(string option)
    {
        string[] rest = option == "--notes" ? [option, Fixture()] : [option];
        var result = await CompareAsync(Language.En, [Fixture(), "--from", Fixture(), .. rest]);
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Out);
        Assert.Contains(option, result.Err);
        Assert.Contains("--compare <seller.json>", result.Err);
        Assert.Equal(2, (await CompareAsync(Language.En)).ExitCode);
    }

    [Fact]
    public async Task A_comparison_is_saved_without_bom_and_replaces_a_file_only_with_force()
    {
        using var temp = new TempFolder(create: true);
        var output = Path.Combine(temp.Path, "out.txt");
        File.WriteAllText(output, "keep");
        string[] args = [Fixture("windows-laptop"), "--from", Fixture(), "-o", output];
        Assert.Equal(1, (await CompareAsync(Language.Ja, args)).ExitCode);
        Assert.Equal("keep", File.ReadAllText(output));
        var written = await CompareAsync(Language.Ja, [.. args, "--force"]);
        Assert.Equal(0, written.ExitCode);
        Assert.Empty(written.Out);
        var bytes = File.ReadAllBytes(output);
        Assert.NotEqual(0xef, bytes[0]);
        Assert.Contains(Strings.Get("report.resale.compare.title", Language.Ja), Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void Every_check_value_has_a_label()
    {
        var values = Enum.GetNames<CheckKind>().Concat(Enum.GetNames<CheckOutcome>()).Concat(Enum.GetNames<CheckVerdict>());
        foreach (var value in values)
        {
            var key = "report.resale.enum." + value.ToLowerInvariant();
            Assert.DoesNotContain(key, Strings.Get(key, Language.Ja));
        }
    }
}
