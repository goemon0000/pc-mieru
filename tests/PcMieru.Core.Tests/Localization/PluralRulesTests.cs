using System.Globalization;

namespace PcMieru.Core.Tests.Localization;

/// <summary>
/// CLDR cardinal plural categories (https://www.unicode.org/cldr/charts/latest/supplemental/language_plural_rules.html). The counts are strings because an attribute cannot hold a
/// decimal, and because "1.0" and "1" are different counts (the number of visible fraction digits decides).
/// </summary>
public class PluralRulesTests
{
    private static decimal Count(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    [Theory]
    // ja, zh, ko: everything is "other" (they have no plural)
    [InlineData(Language.Ja, "0", PluralCategory.Other)]
    [InlineData(Language.Ja, "1", PluralCategory.Other)]
    [InlineData(Language.Ja, "1.5", PluralCategory.Other)]
    [InlineData(Language.Ja, "1000000", PluralCategory.Other)]
    [InlineData(Language.ZhHans, "1", PluralCategory.Other)]
    [InlineData(Language.ZhHans, "2", PluralCategory.Other)]
    [InlineData(Language.ZhHant, "1", PluralCategory.Other)]
    [InlineData(Language.ZhHant, "0", PluralCategory.Other)]
    [InlineData(Language.Ko, "1", PluralCategory.Other)]
    [InlineData(Language.Ko, "21", PluralCategory.Other)]
    // en: one is exactly the integer 1 with no fraction digits
    [InlineData(Language.En, "0", PluralCategory.Other)]
    [InlineData(Language.En, "1", PluralCategory.One)]
    [InlineData(Language.En, "-1", PluralCategory.One)]
    [InlineData(Language.En, "1.0", PluralCategory.Other)]
    [InlineData(Language.En, "1.5", PluralCategory.Other)]
    [InlineData(Language.En, "2", PluralCategory.Other)]
    [InlineData(Language.En, "5", PluralCategory.Other)]
    [InlineData(Language.En, "11", PluralCategory.Other)]
    [InlineData(Language.En, "21", PluralCategory.Other)]
    [InlineData(Language.En, "101", PluralCategory.Other)]
    [InlineData(Language.En, "1000000", PluralCategory.Other)]
    [InlineData(Language.De, "1", PluralCategory.One)]
    [InlineData(Language.De, "1.0", PluralCategory.Other)]
    [InlineData(Language.De, "0", PluralCategory.Other)]
    [InlineData(Language.De, "2", PluralCategory.Other)]
    [InlineData(Language.De, "21", PluralCategory.Other)]
    // the pseudo-locale follows English
    [InlineData(Language.Qps, "1", PluralCategory.One)]
    [InlineData(Language.Qps, "2", PluralCategory.Other)]
    [InlineData(Language.Qps, "0", PluralCategory.Other)]
    // es: n = 1 (so 1.0 too); millions are "many"
    [InlineData(Language.Es, "0", PluralCategory.Other)]
    [InlineData(Language.Es, "1", PluralCategory.One)]
    [InlineData(Language.Es, "1.0", PluralCategory.One)]
    [InlineData(Language.Es, "1.5", PluralCategory.Other)]
    [InlineData(Language.Es, "2", PluralCategory.Other)]
    [InlineData(Language.Es, "999999", PluralCategory.Other)]
    [InlineData(Language.Es, "1000000", PluralCategory.Many)]
    [InlineData(Language.Es, "2000000", PluralCategory.Many)]
    [InlineData(Language.Es, "1000001", PluralCategory.Other)]
    [InlineData(Language.Es, "1000000.5", PluralCategory.Other)]
    // fr: 0 and 1 and everything below 2 is one
    [InlineData(Language.Fr, "0", PluralCategory.One)]
    [InlineData(Language.Fr, "1", PluralCategory.One)]
    [InlineData(Language.Fr, "1.5", PluralCategory.One)]
    [InlineData(Language.Fr, "0.5", PluralCategory.One)]
    [InlineData(Language.Fr, "1.99", PluralCategory.One)]
    [InlineData(Language.Fr, "2", PluralCategory.Other)]
    [InlineData(Language.Fr, "2.5", PluralCategory.Other)]
    [InlineData(Language.Fr, "1000000", PluralCategory.Many)]
    [InlineData(Language.Fr, "3000000", PluralCategory.Many)]
    // pt-BR: the same cut as French
    [InlineData(Language.PtBr, "0", PluralCategory.One)]
    [InlineData(Language.PtBr, "1", PluralCategory.One)]
    [InlineData(Language.PtBr, "1.5", PluralCategory.One)]
    [InlineData(Language.PtBr, "2", PluralCategory.Other)]
    [InlineData(Language.PtBr, "1000000", PluralCategory.Many)]
    [InlineData(Language.PtBr, "1000001", PluralCategory.Other)]
    // ru: one 1 21 31 ... 101 (not 11 111); few 2-4 22-24 ... (not 12-14); many 0 5-20 25-30 ...; any fraction is other
    [InlineData(Language.Ru, "0", PluralCategory.Many)]
    [InlineData(Language.Ru, "1", PluralCategory.One)]
    [InlineData(Language.Ru, "2", PluralCategory.Few)]
    [InlineData(Language.Ru, "3", PluralCategory.Few)]
    [InlineData(Language.Ru, "4", PluralCategory.Few)]
    [InlineData(Language.Ru, "5", PluralCategory.Many)]
    [InlineData(Language.Ru, "9", PluralCategory.Many)]
    [InlineData(Language.Ru, "10", PluralCategory.Many)]
    [InlineData(Language.Ru, "11", PluralCategory.Many)]
    [InlineData(Language.Ru, "12", PluralCategory.Many)]
    [InlineData(Language.Ru, "13", PluralCategory.Many)]
    [InlineData(Language.Ru, "14", PluralCategory.Many)]
    [InlineData(Language.Ru, "15", PluralCategory.Many)]
    [InlineData(Language.Ru, "20", PluralCategory.Many)]
    [InlineData(Language.Ru, "21", PluralCategory.One)]
    [InlineData(Language.Ru, "22", PluralCategory.Few)]
    [InlineData(Language.Ru, "24", PluralCategory.Few)]
    [InlineData(Language.Ru, "25", PluralCategory.Many)]
    [InlineData(Language.Ru, "100", PluralCategory.Many)]
    [InlineData(Language.Ru, "101", PluralCategory.One)]
    [InlineData(Language.Ru, "102", PluralCategory.Few)]
    [InlineData(Language.Ru, "111", PluralCategory.Many)]
    [InlineData(Language.Ru, "112", PluralCategory.Many)]
    [InlineData(Language.Ru, "121", PluralCategory.One)]
    [InlineData(Language.Ru, "1000000", PluralCategory.Many)]
    [InlineData(Language.Ru, "1.5", PluralCategory.Other)]
    [InlineData(Language.Ru, "1.0", PluralCategory.Other)]
    [InlineData(Language.Ru, "2.0", PluralCategory.Other)]
    [InlineData(Language.Ru, "0.5", PluralCategory.Other)]
    [InlineData(Language.Ru, "21.5", PluralCategory.Other)]
    public void The_category_of_a_count_follows_cldr(Language language, string count, PluralCategory expected)
    {
        Assert.Equal(expected, PluralRules.Category(language, Count(count)));
    }

    [Fact]
    public void A_language_without_a_rule_and_a_number_that_is_no_language_get_other()
    {
        Assert.Equal(PluralCategory.Other, PluralRules.Category((Language)99, 1m));
    }

    [Fact]
    public void Only_the_categories_a_language_has_are_ever_returned()
    {
        // ja zh ko: other. en de: one/other. es fr pt: one/many/other. ru: one/few/many/other. (zero and two exist in CLDR but none of these ten languages has them.)
        var allowed = new Dictionary<Language, PluralCategory[]>
        {
            [Language.Ja] = [PluralCategory.Other],
            [Language.ZhHans] = [PluralCategory.Other],
            [Language.ZhHant] = [PluralCategory.Other],
            [Language.Ko] = [PluralCategory.Other],
            [Language.En] = [PluralCategory.One, PluralCategory.Other],
            [Language.De] = [PluralCategory.One, PluralCategory.Other],
            [Language.Qps] = [PluralCategory.One, PluralCategory.Other],
            [Language.Es] = [PluralCategory.One, PluralCategory.Many, PluralCategory.Other],
            [Language.Fr] = [PluralCategory.One, PluralCategory.Many, PluralCategory.Other],
            [Language.PtBr] = [PluralCategory.One, PluralCategory.Many, PluralCategory.Other],
            [Language.Ru] = [PluralCategory.One, PluralCategory.Few, PluralCategory.Many, PluralCategory.Other],
        };
        Assert.Equal(LanguageTags.All.Count, allowed.Count);
        foreach (var (language, categories) in allowed)
        {
            for (var n = 0; n <= 300; n++)
            {
                Assert.Contains(PluralRules.Category(language, n), categories);
                Assert.Contains(PluralRules.Category(language, n + 0.5m), categories);
            }
        }
    }

    [Fact]
    public void Russian_cycles_through_the_hundreds_the_way_the_rule_says()
    {
        for (var n = 0; n < 1000; n++)
        {
            var mod10 = n % 10;
            var mod100 = n % 100;
            var expected = mod10 == 1 && mod100 != 11 ? PluralCategory.One
                : (mod10 is >= 2 and <= 4) && (mod100 is < 12 or > 14) ? PluralCategory.Few
                : PluralCategory.Many;
            Assert.Equal(expected, PluralRules.Category(Language.Ru, n));
        }
    }

    [Fact]
    public void The_key_of_a_variant_and_the_order_the_keys_are_tried_in()
    {
        Assert.Equal("#one", PluralRules.Suffix(PluralCategory.One));
        Assert.Equal("#few", PluralRules.Suffix(PluralCategory.Few));
        Assert.Equal("#many", PluralRules.Suffix(PluralCategory.Many));
        Assert.Equal("#other", PluralRules.Suffix(PluralCategory.Other));
        Assert.Equal(["k#one", "k#other", "k"], PluralRules.Candidates("k", PluralCategory.One));
        Assert.Equal(["k#few", "k#other", "k"], PluralRules.Candidates("k", PluralCategory.Few));
        Assert.Equal(["k#many", "k#other", "k"], PluralRules.Candidates("k", PluralCategory.Many));
        Assert.Equal(["k#other", "k"], PluralRules.Candidates("k", PluralCategory.Other));
    }
}
