using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Core.Resale;

namespace PcMieru.Core.Tests.Resale;

/// <summary>What a buyer typed from a listing, next to the measurement (docs/SPEC-RESALE.md §7.1). A wrong "different" is the worst fault here.</summary>
public class ListingClaimsTests
{
    private const long Gib = 1073741824;
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static ConditionDocument Document(Action<JsonNode>? edit = null, string name = "windows-laptop")
    {
        var json = JsonNode.Parse(File.ReadAllBytes(Path.Combine(ConditionTests.Root(), "tests", "Shared", "condition", name + ".json")))!;
        edit?.Invoke(json);
        return ConditionImporter.Import(Encoding.UTF8.GetBytes(json.ToJsonString()), Now);
    }

    private static JsonNode Modules(JsonNode json) => json["memory"]!["modules"]!["value"]!;
    private static JsonObject Unread() => new() { ["status"] = "denied", ["source"] = "test" };

    private static ClaimCheck Memory(string claimed, Action<JsonNode>? edit = null) => new ListingClaims(Memory: claimed).CheckMemory(Document(edit).Memory);

    private static string Text(ListingClaims claims, ConditionDocument document, Language language = Language.En) =>
        ConditionRenderer.RenderClaims(claims, document, language, TimeZoneInfo.Utc);

    /// <summary>The heading and the lines of one part.</summary>
    private static string[] Part(string text, string key) => text.Split('\n')
        .SkipWhile(l => !l.StartsWith("■ " + Strings.Get("report.resale." + key, Language.En), StringComparison.Ordinal)).TakeWhile(l => l.Length > 0).ToArray();

    private static string Word(string key) => Strings.Get("report.resale.claims." + key, Language.En);

    private static void HalfInstalled(JsonNode json)
    {
        Modules(json).AsArray().RemoveAt(1);
        json["memory"]!["totalBytes"]!["value"] = 8 * Gib;
    }

    [Theory]
    [InlineData("16")]
    [InlineData("16GB")]
    [InlineData(" 16 gb ")]
    [InlineData("１６ＧＢ")]
    [InlineData("１６　ｇｂ")]
    public void Memory_is_read_in_the_usual_spellings(string claimed)
    {
        Assert.Equal(ClaimCheck.Same, Memory(claimed));
        Assert.Equal(ClaimCheck.Different, Memory(claimed, HalfInstalled));
    }

    [Theory]
    [InlineData("8GB x 2")]
    [InlineData("8GB×2")]
    [InlineData("8+8")]
    [InlineData("16GiB")]
    [InlineData("16G")]
    [InlineData("16.0 GB")]
    [InlineData("15.7GB")]
    [InlineData("16¹ GB")]
    [InlineData("①⑥GB")]
    [InlineData("16GB DDR4")]
    [InlineData("16GB（最大32GB）")]
    [InlineData("16,0")]
    [InlineData("16384MB")]
    [InlineData("-16")]
    [InlineData("0")]
    [InlineData("不明")]
    public void Another_spelling_is_left_to_the_reader(string claimed)
    {
        Assert.Equal(ClaimCheck.ByEye, Memory(claimed));
        Assert.Equal(ClaimCheck.ByEye, Memory(claimed, HalfInstalled));
    }

    [Fact]
    public void Memory_is_judged_only_when_the_installed_size_is_known()
    {
        // The total alone may be what the system can use: 15.7 of 16 GB is not a difference.
        void Usable(JsonNode json) => json["memory"]!["totalBytes"]!["value"] = 15 * Gib + 700_000_000;
        Assert.Equal(ClaimCheck.ByEye, Memory("16", Usable));
        Assert.Equal(ClaimCheck.ByEye, Memory("16", json => { Usable(json); json["memory"]!["modules"] = Unread(); }));
        // One module that was not read, or modules that add up to less than the total: the list is not complete.
        Assert.Equal(ClaimCheck.ByEye, Memory("16", json => Modules(json)[1]!["capacityBytes"] = Unread()));
        Assert.Equal(ClaimCheck.ByEye, Memory("16", json => Modules(json).AsArray().RemoveAt(1)));
        Assert.Equal(ClaimCheck.NotMeasured, Memory("16", json =>
        {
            json["memory"]!["modules"] = Unread();
            json["memory"]!["totalBytes"] = Unread();
        }));
        Assert.Equal(ClaimCheck.NotStated, Memory("  "));
    }

    [Fact]
    public void Modules_that_the_total_does_not_confirm_are_never_a_difference()
    {
        // No total to compare with.
        Assert.Equal(ClaimCheck.NotMeasured, Memory("32", json => json["memory"]!["totalBytes"] = Unread()));
        // A module listed twice: 24 GB in the list, 16 GB in the PC.
        Assert.Equal(ClaimCheck.ByEye, Memory("16", json => Modules(json)[1]!["capacityBytes"]!["value"] = 16 * Gib));
        // Shown as "16 GB", but not 16 GB.
        Assert.Equal(ClaimCheck.ByEye, Memory("16", json =>
        {
            Modules(json)[1]!["capacityBytes"]!["value"] = 8 * Gib - 1048576;
            json["memory"]!["totalBytes"]!["value"] = 16 * Gib - 1048576;
        }));
        // The USB edition adds up the same list, so soldered memory that is not listed would look like a difference.
        void Usb(JsonNode json) => json["memory"]!["totalBytes"]!["source"] = "smbios";
        Assert.Equal(ClaimCheck.Same, Memory("16", Usb));
        Assert.Equal(ClaimCheck.ByEye, Memory("16", json => { HalfInstalled(json); Usb(json); }));
        // So would the size that Windows can use, which stands in when the installed total cannot be read.
        Assert.Equal(ClaimCheck.ByEye, Memory("16", json => { HalfInstalled(json); json["memory"]!["totalBytes"]!["source"] = "os"; }));
    }

    [Fact]
    public void The_cpu_is_never_called_the_same_or_different()
    {
        foreach (var claimed in new[] { "Example Core 7 1000U", "Example Core 7 1000H", "i5-8250U" })
        {
            var part = Part(Text(new(Cpu: claimed), Document()), "cpu");
            Assert.EndsWith(": " + Word("byEye"), part[0]);
            Assert.Contains(part, l => l.EndsWith(": " + claimed, StringComparison.Ordinal));
            Assert.Contains(part, l => l.EndsWith(": Example Core 7 1000U", StringComparison.Ordinal));
        }
        Assert.EndsWith(": " + Word("notMeasured"), Part(Text(new(Cpu: "i5"), Document(json => json["cpu"]!["name"] = Unread())), "cpu")[0]);
    }

    [Fact]
    public void Drives_are_shown_one_by_one_without_a_judgement()
    {
        var document = Document(json =>
        {
            var drives = json["storage"]!["value"]!.AsArray();
            drives[0]!["capacityBytes"]!["value"] = 512110190592;
            var second = drives[0]!.DeepClone();
            second["capacityBytes"]!["value"] = 1000204886016;
            second["model"]!["value"] = "Example HDD";
            second["mediaType"] = Unread();
            drives.Add(second);
        });
        var part = Part(Text(new(Storage: "SSD 512 GB"), document), "storage");
        Assert.EndsWith(": " + Word("byEye"), part[0]);
        Assert.Equal(4, part.Length);
        Assert.Contains("SSD / 512.11 GB", part[2]);
        Assert.Contains("Example HDD", part[3]);
        // A drive whose kind was not read is not called an SSD.
        Assert.DoesNotContain("SSD", part[3]);
        Assert.DoesNotContain("1.5", string.Join('\n', part));
        Assert.EndsWith(": " + Word("notMeasured"), Part(Text(new(Storage: "SSD"), Document(json => json["storage"] = Unread())), "storage")[0]);
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    [InlineData(Language.De)]
    public void The_text_always_ends_with_the_limits_of_the_check(Language language)
    {
        foreach (var name in new[] { "windows-laptop", "usb-desktop-warnings" })
        {
            var text = Text(new("a", "16", "b"), Document(name: name), language);
            Assert.DoesNotContain("[report.", text);
            Assert.Contains(Strings.Get("report.resale.claims.note", language), text);
            Assert.EndsWith(Strings.Get("report.resale.disclaimer", language), text);
        }
        var empty = Text(new(), Document(), Language.En);
        Assert.Equal(3, empty.Split('\n').Count(l => l.EndsWith(": " + Word("notStated"), StringComparison.Ordinal)));
        Assert.DoesNotContain(": " + Word("same"), empty);
    }
}
