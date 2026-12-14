using System.Text.Json.Nodes;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The text copy of the hardware page puts the static details (board product, BIOS version, a memory part number) back after the tree was
/// redacted. Those details are not in the tree, so the echo match of the tree cannot reach them: the copy must apply it to its final text.
/// Synthetic data only: the serial is made up.
/// </summary>
public class HardwareCopyEchoTests
{
    private const string Serial = "ZQ7KMXPWRTV";

    [Theory]
    [InlineData("Board ZQ7KMXPWRTV", "board", "product")]
    [InlineData("rev-ZQ7-KMXP-WRTV", "board", "revision")]
    [InlineData("F.ZQ7KMXPWRTV", "board", "biosVersion")]
    [InlineData("KVR ZQ7KMXPWRTV-16G", "memory", "partNumber")]
    public void A_serial_copied_into_a_static_detail_is_not_in_the_text_copy(string copied, string category, string key)
    {
        using var locale = Harness.Locale(Language.En);
        var (root, shown, redactor) = Prepare(category, key, copied);

        var text = HardwarePage.BuildCopyText(root, shown, new StaticHardwareStrings(), redactor, json: false, redact: true);

        Assert.DoesNotContain("ZQ7", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("KMXP", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("WRTV", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(SimpleRedactor.Placeholder, text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_static_detail_that_is_not_a_serial_stays_in_the_text_copy()
    {
        using var locale = Harness.Locale(Language.En);
        var (root, shown, redactor) = Prepare("board", "product", "ROG STRIX B650-A GAMING WIFI");

        var text = HardwarePage.BuildCopyText(root, shown, new StaticHardwareStrings(), redactor, json: false, redact: true);

        Assert.Contains("ROG STRIX B650-A GAMING WIFI", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_redaction_the_text_copy_is_unchanged()
    {
        using var locale = Harness.Locale(Language.En);
        var (root, shown, redactor) = Prepare("board", "product", "Board ZQ7KMXPWRTV");

        var text = HardwarePage.BuildCopyText(root, shown, new StaticHardwareStrings(), redactor, json: false, redact: false);

        Assert.Contains("Board ZQ7KMXPWRTV", text, StringComparison.Ordinal);
    }

    private static (JsonObject Root, IReadOnlyList<PartsNode> Shown, SimpleRedactor Redactor) Prepare(string category, string key, string copied)
    {
        var info = FakeHardwareData.Create(DateTime.UtcNow);
        info = info with { Board = info.Board with { Data = info.Board.Data! with { SerialNumber = Value.Ok(Serial, "smbios:type2") } } };
        var root = Assert.IsType<JsonObject>(PcMieruJson.ToNode(info));
        var shown = PartsModel.Build(root);
        PartsModel.ApplyStaticDetails(Assert.Single(shown, n => n.Id == category), new StaticPartDetails(
            [new StaticPartField(key, Value.Ok(new StaticPartData(Text: copied), "smbios"))], []), new StaticHardwareStrings());
        return (root, shown, new SimpleRedactor(new("Alice", "SECRET-HOST", @"C:\Users\Alice"), true));
    }
}
