using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace PcMieru.Core.Tests;

public class UnitTextTests
{
    [Fact]
    public void A_unit_template_takes_the_number_the_caller_wrote()
    {
        Assert.Equal("2610 MHz", UnitText.With("core.unit.mhz", "2610", Language.En));
        Assert.Equal("2610 MHz", UnitText.With("core.unit.mhz", "2610", Language.Ja));
        Assert.Equal("1,5 KB", UnitText.With("core.unit.size.kb", "1,5", Language.En));
        Assert.Equal("3 fps", UnitText.Generic("3", "fps", Language.En));
        Assert.Equal("1.0 KB/s", UnitText.PerSecond("1.0 KB", Language.Ja));
        Assert.Equal("<0.01", UnitText.LessThan("0.01", Language.En));
        Assert.Equal("a - b", UnitText.WithDetail("a", "b", Language.En));
        Assert.Equal(" (Denied)", UnitText.StatusAfter("Denied", null, Language.En));
        Assert.Equal(" (Denied)", UnitText.StatusAfter("Denied", "  ", Language.En));
        Assert.Equal(" (Denied: why)", UnitText.StatusAfter("Denied", "why", Language.Ja));
    }

    [Fact]
    public void The_pseudo_locale_runs_the_unit_through_the_pseudo_text_and_leaves_the_number_alone()
    {
        var text = UnitText.With("core.unit.mhz", "2610", Language.Qps);
        Assert.NotEqual("2610 MHz", text);
        Assert.Contains("2610", text, StringComparison.Ordinal);
        Assert.StartsWith("[", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_date_pattern_is_the_language_s_and_survives_the_pseudo_locale()
    {
        Assert.Equal("yyyy/MM/dd HH:mm:ss", UnitText.DateTimePattern(Language.Ja));
        Assert.Equal("yyyy-MM-dd HH:mm:ss", UnitText.DateTimePattern(Language.En));
        Assert.Equal("yyyy-MM-dd HH:mm:ss", UnitText.DateTimePattern(Language.Qps));

        // A language without a usable text shows the English pattern; one with a text shows its own (the shipped German file may be a skeleton or a draft, so the shipped answer is only checked to be a pattern).
        using (Strings.UseOverlay(new TranslationOverlay(_ => null)))
        {
            Assert.Equal("yyyy-MM-dd HH:mm:ss", UnitText.DateTimePattern(Language.De));
        }

        using (Strings.UseOverlay(German("core.fmt.dateTime", "dd.MM.yyyy HH:mm:ss")))
        {
            Assert.Equal("dd.MM.yyyy HH:mm:ss", UnitText.DateTimePattern(Language.De));
        }

        Assert.Equal("02.01.2000 03:04:05".Length, new DateTime(2000, 1, 2, 3, 4, 5, DateTimeKind.Utc).ToString(UnitText.DateTimePattern(Language.De), CultureInfo.InvariantCulture).Length);
    }

    [Fact]
    public void A_scoped_overlay_is_seen_only_inside_its_scope()
    {
        var overlay = German("core.unit.mhz", "{value} Megahertz");
        Assert.Equal("1 MHz", UnitText.With("core.unit.mhz", "1", Language.De));
        using (Strings.UseOverlay(overlay))
        {
            Assert.Equal("1 Megahertz", UnitText.With("core.unit.mhz", "1", Language.De));
            Assert.Equal("1 MHz", UnitText.With("core.unit.mhz", "1", Language.En));
            Assert.Equal("1 Megahertz", UnitText.With("core.unit.mhz", "1", Language.De));
        }

        Assert.Equal("1 MHz", UnitText.With("core.unit.mhz", "1", Language.De));
    }

    [Fact]
    public void A_translation_that_loses_the_number_is_not_used()
    {
        using var scope = Strings.UseOverlay(German("core.unit.mhz", "Megahertz"));
        Assert.Equal("1 MHz", UnitText.With("core.unit.mhz", "1", Language.De));
    }

    [Fact]
    public void Every_unit_key_is_registered_with_a_number_and_matches_in_ja_and_en()
    {
        var keys = Strings.All.Where(e => e.Key.StartsWith("core.unit.", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(keys);
        foreach (var entry in keys)
        {
            Assert.Equal(["value"], Strings.Placeholders(entry.En));
            Assert.Equal(["value"], Strings.Placeholders(entry.Ja));
        }
    }

    private static TranslationOverlay German(string key, string text)
    {
        var json = new JsonObject
        {
            ["_lang"] = "de",
            ["entries"] = new JsonObject { [key] = new JsonObject { ["t"] = text, ["src"] = TranslationOverlay.SourceHash(Strings.Get(key, Language.En)) } },
        }.ToJsonString();
        return new TranslationOverlay(l => l == Language.De ? new MemoryStream(Encoding.UTF8.GetBytes(json)) : null);
    }
}
