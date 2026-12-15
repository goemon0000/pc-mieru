using System.Text.Json.Serialization;
using PcMieru.Wire;

namespace PcMieru.Core;

/// <summary>CLDR plural categories this product's languages use (zero and two exist in CLDR but none of the ten languages has them).</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<PluralCategory>))]
public enum PluralCategory
{
    Other = 0,
    One = 1,
    Few = 2,
    Many = 3,
}

/// <summary>
/// Which plural form a count takes, per language: the CLDR cardinal rules for the languages of <see cref="Language"/>.
/// Source: https://www.unicode.org/cldr/charts/latest/supplemental/language_plural_rules.html (rules as of CLDR 44+; the same table is in
/// https://unicode.org/reports/tr35/tr35-numbers.html#Language_Plural_Rules). Operands: n = the absolute value, i = its integer digits, v = the number of visible fraction digits
/// (1.50m has v = 2), e = 0 (no compact notation here).
/// <code>
/// ja, zh, ko          other
/// en, de              one: i = 1 and v = 0                            other
/// es                  one: n = 1                                       many: i != 0 and i % 1000000 = 0 and v = 0     other
/// fr                  one: i = 0,1                                     many: i != 0 and i % 1000000 = 0 and v = 0     other
/// pt (pt-BR)          one: i = 0..1                                    many: i != 0 and i % 1000000 = 0 and v = 0     other
/// ru                  one: v = 0 and i % 10 = 1 and i % 100 != 11
///                     few: v = 0 and i % 10 = 2..4 and i % 100 != 12..14
///                     many: v = 0 and (i % 10 = 0 or i % 10 = 5..9 or i % 100 = 11..14)      other (every number with a fraction)
/// </code>
/// The pseudo-locale uses English's rule. A negative count is judged by its absolute value.
/// </summary>
public static class PluralRules
{
    public static PluralCategory Category(Language language, decimal count)
    {
        var n = Math.Abs(count);
        var i = decimal.Truncate(n);
        var v = (decimal.GetBits(n)[3] >> 16) & 0xFF;
        switch (language)
        {
            case Language.En:
            case Language.De:
            case Language.Qps:
                return i == 1 && v == 0 ? PluralCategory.One : PluralCategory.Other;
            case Language.Es:
                if (n == 1)
                {
                    return PluralCategory.One;
                }

                return Millions(i, v);
            case Language.Fr:
                return i is 0 or 1 ? PluralCategory.One : Millions(i, v);
            case Language.PtBr:
                return i is 0 or 1 ? PluralCategory.One : Millions(i, v);
            case Language.Ru:
                return Russian(i, v);
            default:
                // ja, zh-Hans, zh-Hant, ko (and a number that is not a Language): "other" only.
                return PluralCategory.Other;
        }
    }

    /// <summary>es, fr, pt: a whole number of millions takes "many" (the form used in "1 million of ...").</summary>
    private static PluralCategory Millions(decimal i, int v) =>
        v == 0 && i != 0 && i % 1_000_000m == 0 ? PluralCategory.Many : PluralCategory.Other;

    private static PluralCategory Russian(decimal i, int v)
    {
        if (v != 0)
        {
            return PluralCategory.Other;
        }

        var mod10 = i % 10;
        var mod100 = i % 100;
        if (mod10 == 1 && mod100 != 11)
        {
            return PluralCategory.One;
        }

        if (mod10 is >= 2 and <= 4 && mod100 is not (>= 12 and <= 14))
        {
            return PluralCategory.Few;
        }

        return PluralCategory.Many;
    }

    /// <summary>The suffix of a variant key: <c>key#one</c>, <c>key#few</c>, <c>key#many</c>, <c>key#other</c>.</summary>
    public static string Suffix(PluralCategory category) => category switch
    {
        PluralCategory.One => "#one",
        PluralCategory.Few => "#few",
        PluralCategory.Many => "#many",
        _ => "#other",
    };

    /// <summary>The category a plural-form key names by its suffix (<c>files#few</c> is Few), or null for a key that is not a form.</summary>
    public static PluralCategory? OfFormKey(string key)
    {
        var hash = key.LastIndexOf('#');
        if (hash < 0)
        {
            return null;
        }

        return key.AsSpan(hash) switch
        {
            "#one" => PluralCategory.One,
            "#few" => PluralCategory.Few,
            "#many" => PluralCategory.Many,
            "#other" => PluralCategory.Other,
            _ => null,
        };
    }

    /// <summary>
    /// True when the category stands for the whole number 1 and nothing else in this language (en, de, es: <c>one</c>), so a text for it may say "one file" without the count.
    /// ru one also covers 21 and 101, fr and pt-BR one also cover 0 and 1.5, and every other category covers many numbers: those texts must show the count.
    /// </summary>
    public static bool IsExactlyOne(Language language, PluralCategory category) =>
        category == PluralCategory.One && language is Language.En or Language.De or Language.Es or Language.Qps;

    /// <summary>The keys to try for a count, best first: <c>key#&lt;category&gt;</c>, <c>key#other</c>, then the plain key (no duplicates).</summary>
    public static IReadOnlyList<string> Candidates(string key, PluralCategory category) =>
        category == PluralCategory.Other
            ? [key + "#other", key]
            : [key + Suffix(category), key + "#other", key];
}
