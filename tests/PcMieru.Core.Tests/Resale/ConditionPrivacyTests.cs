using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;
using PcMieru.Core.Resale;

namespace PcMieru.Core.Tests.Resale;

/// <summary>A text that identifies a person or a PC never reaches the file or the listing, whichever field it was written into.</summary>
public class ConditionPrivacyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static JsonNode Fixture(string name) =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(ConditionTests.Root(), "tests", "Shared", "condition", name + ".json")))!;

    private static ConditionDocument Import(JsonNode json) => ConditionImporter.Import(Encoding.UTF8.GetBytes(json.ToJsonString()), Now);

    /// <summary>The path of every text in the file, so that a field added later is covered without a change here.</summary>
    private static IEnumerable<string[]> Texts(JsonNode? node, params string[] path) => node switch
    {
        JsonObject o => o.SelectMany(p => Texts(p.Value, [.. path, p.Key])),
        JsonArray a => a.SelectMany((item, i) => Texts(item, [.. path, i.ToString()])),
        JsonValue v when v.TryGetValue<string>(out _) => [path],
        _ => [],
    };

    private static JsonNode Parent(JsonNode json, string[] path) =>
        path[..^1].Aggregate(json, (node, key) => node is JsonArray array ? array[int.Parse(key)]! : node[key]!);

    [Theory]
    [InlineData("windows-laptop", "seller@example.com")]
    [InlineData("windows-laptop", @"C:\Users\alice\pc")]
    [InlineData("windows-laptop", "02-00-5E-10-20-30")]
    [InlineData("usb-desktop-warnings", "seller@example.com")]
    public void Every_text_of_an_opened_file_is_refused_or_becomes_not_measured(string fixture, string marker)
    {
        var cleaned = new List<string>();
        foreach (var path in Texts(Fixture(fixture)))
        {
            var where = string.Join('.', path);
            var json = Fixture(fixture);
            Parent(json, path)[path[^1]] = marker;
            ConditionDocument document;
            try
            {
                document = Import(json);
            }
            catch (ResaleImportException)
            {
                continue; // a date, a number or a word from a list: any other text is refused with the whole file
            }

            var exported = ConditionImporter.Export(document);
            Assert.False(Encoding.UTF8.GetString(exported).Contains(JsonValue.Create(marker)!.ToJsonString().Trim('"'), StringComparison.Ordinal), where);
            Assert.False(ConditionRenderer.Render(document, null, Language.En).Text.Contains(marker, StringComparison.Ordinal), where);
            if (path[^1] == "value")
            {
                var field = Parent(JsonNode.Parse(exported)!, path).AsObject();
                Assert.Equal("error", (string?)field["status"]);
                Assert.False(field.ContainsKey("value"), where);
                cleaned.Add(where);
            }
        }

        // The walk itself must see the fields: an empty loop would pass everything above.
        Assert.Contains("cpu.name.value", cleaned);
        Assert.Contains("system.boardProduct.value", cleaned);
        Assert.Contains("system.biosVersion.value", cleaned);
        Assert.Contains("storage.value.0.model.value", cleaned);
        Assert.Contains("storage.value.0.firmware.value", cleaned);
        Assert.Contains("gpus.value.0.name.value", cleaned);
    }

    [Fact]
    public void Four_numbers_are_an_address_in_a_name_and_a_version_in_a_version_field()
    {
        var json = Fixture("windows-laptop");
        json["cpu"]!["name"]!["value"] = "CPU 192.0.2.77";
        json["system"]!["biosVersion"]!["value"] = "10.0.2.77";
        var document = Import(json);
        Assert.Equal(ValueStatus.Error, document.Cpu.Name.Status);
        Assert.Equal("10.0.2.77", document.System.BiosVersion.Data);
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i7-4770 CPU @ 3.40GHz", false)]
    [InlineData("i7-4770@3.40GHz", false)]
    [InlineData("Board seller@example.com", true)]
    public void A_clock_speed_is_not_a_mail_address(string text, bool identifies) =>
        Assert.Equal(identifies, ConditionPrivacy.AnyPc.Identifies(text));

    [Fact]
    public void Names_of_this_pc_are_taken_out_where_the_document_is_made()
    {
        var h = FakeHardwareData.Create(Now.UtcDateTime);
        h = h with
        {
            Board = Value.Ok(h.Board.Data! with { Product = Value.Ok("Board of QUILLFEATHER", "fake"), BiosVersion = Value.Ok("F10", "fake") }, "fake"),
            Cpu = Value.Ok(h.Cpu.Data! with { Name = Value.Ok("CPU of marigoldson", "fake") }, "fake"),
        };
        var document = ConditionBuilder.Build(h, [], [], "1.0.0", new RedactionContext("marigoldson", "QUILLFEATHER", @"C:\Users\marigoldson"));
        Assert.Equal(ValueStatus.Error, document.Cpu.Name.Status);
        Assert.Equal(ValueStatus.Error, document.System.BoardProduct.Status);
        Assert.Equal("F10", document.System.BiosVersion.Data);
        var other = ConditionBuilder.Build(h, [], [], "1.0.0", new RedactionContext("someone", "ANOTHER-PC", @"C:\Users\someone"));
        Assert.Equal("CPU of marigoldson", other.Cpu.Name.Data);
    }
}
