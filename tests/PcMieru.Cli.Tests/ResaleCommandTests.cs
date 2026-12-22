using System.Text;
using PcMieru.Checks;
using PcMieru.Core.Resale;

namespace PcMieru.Cli.Tests;

public class ResaleCommandTests
{
    private static string Fixture()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "PcMieru.slnx")))
        {
            directory = directory.Parent!;
        }

        return Path.Combine(directory.FullName, "tests", "Shared", "condition", "usb-desktop-warnings.json");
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
