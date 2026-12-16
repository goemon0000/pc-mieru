using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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
    }

    // The date and time patterns each language file carries (the keys of core.fmt.* whose English is a .NET pattern), pinned per language: only the order and the separators may differ from English.
    // The shipped German file is the documented example (docs/i18n/INSTRUCTIONS.md: de dd.MM.yyyy HH:mm:ss); the rest are what the files hold, each also passing the token check below.
    private static readonly Dictionary<Language, string> ExpectedDateTime = new()
    {
        [Language.Ja] = "yyyy/MM/dd HH:mm:ss",
        [Language.En] = "yyyy-MM-dd HH:mm:ss",
        [Language.Qps] = "yyyy-MM-dd HH:mm:ss",
        [Language.ZhHans] = "yyyy/MM/dd HH:mm:ss",
        [Language.ZhHant] = "yyyy/MM/dd HH:mm:ss",
        [Language.Ko] = "yyyy-MM-dd HH:mm:ss",
        [Language.De] = "dd.MM.yyyy HH:mm:ss",
        [Language.Fr] = "dd/MM/yyyy HH:mm:ss",
        [Language.Ru] = "dd.MM.yyyy HH:mm:ss",
        [Language.Es] = "dd/MM/yyyy HH:mm:ss",
        [Language.PtBr] = "dd/MM/yyyy HH:mm:ss",
    };

    // TODO: empty this when area/i18n-090-es and -pt-BR are merged: until then those two shipped files are skeletons and show the English pattern.
    private static readonly Language[] PatternPendingMerge = [Language.Es, Language.PtBr];

    private static readonly string[] DateTokens = ["yyyy", "MM", "dd"];
    private static readonly string[] TimeTokens = ["HH", "mm", "ss"];

    private static List<string> LetterRuns(string pattern) =>
        Regex.Matches(Regex.Replace(pattern, @"'[^']*'|""[^""]*""", string.Empty), @"([A-Za-z])\1*").Select(m => m.Value).ToList();

    // The pseudo-locale shows the English pattern (a pattern is machinery): ask UnitText for it, the table would give pseudo text.
    private static string PatternOf(string key, Language language) => language == Language.Qps ? Strings.Get(key, Language.En) : Strings.Get(key, language);

    [Fact]
    public void Every_date_pattern_of_every_language_has_each_field_once_in_its_own_place_and_formats_the_fixed_moment()
    {
        var keys = Strings.All
            .Where(e => e.Key.StartsWith("core.fmt.", StringComparison.Ordinal) && DateTokens.Concat(TimeTokens).Any(t => e.En.Contains(t, StringComparison.Ordinal)))
            .Select(e => e.Key).ToList();
        Assert.Contains("core.fmt.dateTime", keys);

        Assert.Equal(ExpectedDateTime.Keys.Order().ToArray(), Enum.GetValues<Language>().Order().ToArray());
        var moment = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        var values = new Dictionary<string, string> { ["yyyy"] = "2026", ["MM"] = "03", ["dd"] = "04", ["HH"] = "05", ["mm"] = "06", ["ss"] = "07" };

        foreach (var key in keys)
        {
            var englishRuns = LetterRuns(Strings.Get(key, Language.En));
            foreach (var language in Enum.GetValues<Language>())
            {
                var where = $"{key} in {language}";
                var pattern = PatternOf(key, language);
                var runs = LetterRuns(pattern);

                // Each field of the English pattern appears exactly once, case-sensitively (mm is the minute, MM the month), and nothing else is a letter outside quotes.
                Assert.True(englishRuns.Order(StringComparer.Ordinal).SequenceEqual(runs.Order(StringComparer.Ordinal), StringComparer.Ordinal), $"{where}: the fields of '{pattern}' are not those of the English pattern");
                foreach (var token in englishRuns)
                {
                    Assert.True(runs.Count(r => r == token) == 1, $"{where}: '{token}' is not once in '{pattern}'");
                }

                // The date fields come first (in any order), then the time as HH, mm, ss: the swap of month and minute is a different time and has the same letters.
                Assert.True(runs.Take(DateTokens.Length).Order(StringComparer.Ordinal).SequenceEqual(DateTokens.Order(StringComparer.Ordinal), StringComparer.Ordinal), $"{where}: the date fields of '{pattern}' are not yyyy, MM and dd");
                Assert.True(runs.Skip(DateTokens.Length).SequenceEqual(TimeTokens, StringComparer.Ordinal), $"{where}: the time of '{pattern}' is not HH, mm, ss");

                // The language's own pattern is the one the formatter uses (not a silent fall back to English), and the fixed moment comes out with the fields in the order the pattern says.
                if (key == "core.fmt.dateTime")
                {
                    Assert.Equal(pattern, UnitText.DateTimePattern(language));
                }

                var text = moment.ToString(pattern, CultureInfo.InvariantCulture);
                var expectedDigits = string.Concat(runs.Select(r => values[r]));
                Assert.True(string.Concat(text.Where(char.IsDigit)) == expectedDigits, $"{where}: '{pattern}' formats the moment as '{text}', not the fields {string.Join(",", runs)}");
                foreach (var value in values.Values)
                {
                    Assert.Contains(value, text, StringComparison.Ordinal);
                }
            }
        }

        // The pins: the pattern of core.fmt.dateTime of each language. A language that is a skeleton until its branch is merged may still show the English one.
        foreach (var (language, expected) in ExpectedDateTime)
        {
            var actual = PatternOf("core.fmt.dateTime", language);
            var allowed = PatternPendingMerge.Contains(language) ? new[] { expected, "yyyy-MM-dd HH:mm:ss" } : [expected];
            Assert.True(allowed.Contains(actual, StringComparer.Ordinal), $"{language}: '{actual}' is not the pinned '{expected}'");
        }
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
