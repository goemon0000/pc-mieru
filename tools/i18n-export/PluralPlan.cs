using PcMieru.Core;

namespace PcMieru.I18nExport;

/// <summary>
/// Which plural forms a translation of a language has to have. The categories come from <see cref="PluralRules"/> itself (it is asked about a spread of counts, so the table here cannot
/// drift from the rules the app applies); the table in docs/i18n/PLURALS.md is pinned to this by a test.
/// </summary>
public static class PluralPlan
{
    /// <summary>Counts that between them reach every category of every language of the product (0, 1, 1.5, 2..4, 5, 11..14, 21, 22, a whole million ...).</summary>
    private static readonly decimal[] Probe =
    [
        0m, 1m, 1.5m, 2m, 3m, 4m, 5m, 6m, 9m, 10m, 11m, 12m, 14m, 15m, 20m, 21m, 22m, 25m, 100m, 101m, 111m, 112m, 1_000_000m, 2_000_000m,
    ];

    /// <summary>Every category the language gives to some count, in the order one, few, many, other.</summary>
    public static IReadOnlyList<PluralCategory> Used(Language language) =>
        Probe.Select(count => PluralRules.Category(language, count)).Distinct().OrderBy(Rank).ToArray();

    /// <summary>
    /// The categories a translation has to write. <see cref="Used"/> without "many" in es, fr and pt-BR: there it only means a whole number of millions ("1 million of files"), a count
    /// this product never shows, and a missing form falls back to "other". Writing it is allowed.
    /// </summary>
    public static IReadOnlyList<PluralCategory> Required(Language language) =>
        Used(language).Where(category => !(category == PluralCategory.Many && language is Language.Es or Language.Fr or Language.PtBr)).ToArray();

    /// <summary>The languages translations are made for: every real language except the two that are written in C# (Ja and En).</summary>
    public static IReadOnlyList<Language> TranslationLanguages { get; } = LanguageTags.Real.Where(language => language is not (Language.Ja or Language.En)).ToArray();

    public static string Name(PluralCategory category) => PluralRules.Suffix(category)[1..];

    private static int Rank(PluralCategory category) => category switch
    {
        PluralCategory.One => 0,
        PluralCategory.Few => 1,
        PluralCategory.Many => 2,
        _ => 3,
    };
}
