using System.Text.Json.Nodes;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The GUI text copy against the shared table (tests/Shared/RedactionCases.cs, read by the Cli tests for the report and the MCP detail too).
/// The copy must hide what the report hides: the static details it puts back after redacting the tree (the board product) used to get only
/// the echo cut, so a serial of letters only that was the whole product stayed. Here the copy is checked against the table and against the
/// report JSON that the same Redactor makes from the same tree. Synthetic values only.
/// </summary>
public class HardwareCopyRouteParityTests
{
    private static SimpleRedactor Redactor() => new(new RedactionContext("Alice", "SECRET-HOST", @"C:\Users\Alice"), true);

    public static IEnumerable<object[]> Names => RedactionCases.Names;

    private static HardwareInfo Machine(RedactionCase c, string? value) =>
        RedactionCases.Apply(FakeHardwareData.Create(new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc)), c, value);

    /// <summary>The text copy of the machine, with the field's value also set as a static detail when the field is the board product (as the page does).</summary>
    private static string Copy(RedactionCase c, string? value, bool redact)
    {
        using var locale = Harness.Locale(Language.En);
        var info = Machine(c, value);
        var root = Assert.IsType<JsonObject>(PcMieruJson.ToNode(info));
        var shown = PartsModel.Build(root);
        if (c.Field == RedactionCases.BoardProduct)
        {
            PartsModel.ApplyStaticDetails(Assert.Single(shown, n => n.Id == "board"), new StaticPartDetails(
                [new StaticPartField("product", Value.Ok(new StaticPartData(Text: value ?? c.Value), "smbios"))], []), new StaticHardwareStrings());
        }

        return HardwarePage.BuildCopyText(root, shown, new StaticHardwareStrings(), Redactor(), json: false, redact: redact);
    }

    private static string ReportJson(RedactionCase c, string? value, bool redact)
    {
        var root = Assert.IsType<JsonObject>(PcMieruJson.ToNode(Machine(c, value)));
        return (redact ? Redactor().RedactJson(root) : root)!.ToJsonString();
    }

    private static RedactionVerdict GuiVerdict(RedactionCase c) =>
        RedactionCases.Verdict(c.Probe, Copy(c, null, false), Copy(c, null, true),
            Copy(c, RedactionCases.NeutralValue, false), Copy(c, RedactionCases.NeutralValue, true));

    private static RedactionVerdict JsonVerdict(RedactionCase c) =>
        RedactionCases.Verdict(c.Probe, ReportJson(c, null, false), ReportJson(c, null, true),
            ReportJson(c, RedactionCases.NeutralValue, false), ReportJson(c, RedactionCases.NeutralValue, true));

    [Theory]
    [MemberData(nameof(Names))]
    public void The_GUI_copy_does_what_the_table_says(string name)
    {
        var c = RedactionCases.Get(name);
        Assert.Equal(c.Gui, GuiVerdict(c));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void The_GUI_copy_and_the_report_JSON_agree_except_where_the_table_names_an_exception(string name)
    {
        var c = RedactionCases.Get(name);
        var gui = GuiVerdict(c);
        var json = JsonVerdict(c);
        Assert.Equal(c.Json, json); // the report side of the table is the same one the Cli tests read
        // the report JSON prints every field the copy prints; the copy may print fewer rows but never decide otherwise
        Assert.True(gui == json, name + ": copy " + gui + ", report JSON " + json);
    }

    [Fact]
    public void A_letters_only_serial_that_is_the_whole_board_product_is_not_in_the_text_copy_and_a_model_name_is()
    {
        var c = RedactionCases.Get("letters-only serial as the whole product, system owner");
        var copy = Copy(c, null, true);
        Assert.DoesNotContain("ZQKMXPWRTV", copy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ZQKMXPWRTV", Copy(c, null, false), StringComparison.Ordinal);

        var model = RedactionCases.Get("model name with another machine's serial");
        Assert.Contains("ROG STRIX X670E-F", Copy(model, null, true), StringComparison.Ordinal);
    }
}
