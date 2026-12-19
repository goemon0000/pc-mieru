namespace PcMieru.Core;

/// <summary>
/// BCP-47 tags of the <see cref="Language"/> values (what gui.ini, <c>--lang</c> and the translation files call a language) and the mapping from the language of the OS.
/// The tags are <c>ja en zh-Hans zh-Hant ko es pt-BR de fr ru qps-ploc</c>; ja and en are what older versions already wrote, so they never change.
/// </summary>
public static class LanguageTags
{
    private static readonly (Language Language, string Tag)[] Table =
    [
        (Language.Ja, "ja"),
        (Language.En, "en"),
        (Language.ZhHans, "zh-Hans"),
        (Language.ZhHant, "zh-Hant"),
        (Language.Ko, "ko"),
        (Language.Es, "es"),
        (Language.PtBr, "pt-BR"),
        (Language.De, "de"),
        (Language.Fr, "fr"),
        (Language.Ru, "ru"),
        (Language.Qps, "qps-ploc"),
    ];

    /// <summary>Every language, the real ones first and <see cref="Language.Qps"/> last.</summary>
    public static IReadOnlyList<Language> All { get; } = Table.Select(row => row.Language).ToArray();

    /// <summary>The real languages: <see cref="All"/> without the pseudo-locale.</summary>
    public static IReadOnlyList<Language> Real { get; } = Table.Where(row => row.Language != Language.Qps).Select(row => row.Language).ToArray();

    /// <summary>
    /// What a language calls itself, the text the language box of the settings page shows (an endonym: it is the same in every UI language, so a person who cannot read the current one still finds theirs).
    /// One entry per real language; <see cref="Language.Qps"/> has none (it is a developer's tool and never in the list).
    /// The hard-coded-text guard only looks at Japanese, Chinese, Korean and Cyrillic text, so only those rows carry the marker (a marker that excuses nothing fails it).
    /// </summary>
    private static readonly (Language Language, string Name)[] Endonyms =
    [
        (Language.Ja, "日本語"), // i18n-ok: endonym
        (Language.En, "English"),
        (Language.ZhHans, "简体中文"), // i18n-ok: endonym
        (Language.ZhHant, "繁體中文"), // i18n-ok: endonym
        (Language.Ko, "한국어"), // i18n-ok: endonym
        (Language.Es, "Español"),
        (Language.PtBr, "Português (Brasil)"),
        (Language.De, "Deutsch"),
        (Language.Fr, "Français"),
        (Language.Ru, "Русский"), // i18n-ok: endonym
    ];

    /// <summary>The endonym of a language, or null for one that has none (<see cref="Language.Qps"/>, a number that is not a <see cref="Language"/>).</summary>
    public static string? EndonymOrNull(Language language)
    {
        foreach (var row in Endonyms)
        {
            if (row.Language == language)
            {
                return row.Name;
            }
        }

        return null;
    }

    /// <summary>
    /// The entries of the language box, in the order of <paramref name="provided"/> (the settings page passes <see cref="Strings.ProvidedLanguages"/>, so the list follows what is switched on and
    /// nothing else decides it). A language without an endonym is left out: the box lists real languages only.
    /// </summary>
    public static IReadOnlyList<(Language Language, string Name)> PickerEntries(IEnumerable<Language> provided) =>
        [.. provided.Select(language => (Language: language, Name: EndonymOrNull(language))).Where(entry => entry.Name is not null).Select(entry => (entry.Language, entry.Name!))];

    /// <summary>The tag of a language. Throws for a number that is not a <see cref="Language"/>.</summary>
    public static string ToTag(Language language) =>
        TagOrNull(language) ?? throw new ArgumentOutOfRangeException(nameof(language), language, "not a known language");

    /// <summary>The tag, or null for a number that is not a <see cref="Language"/> (for callers that must never throw).</summary>
    public static string? TagOrNull(Language language)
    {
        foreach (var row in Table)
        {
            if (row.Language == language)
            {
                return row.Tag;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads a tag. Case does not matter, surrounding spaces and '_' for '-' are tolerated ("zh_hans"), and "qps" is taken for "qps-ploc". Anything else (an OS culture such as "ja-JP",
    /// a number, a word nobody knows) is not a language here and returns false; gui.ini and the command lines then ignore or refuse it as they did before.
    /// </summary>
    public static bool TryParse(string? text, out Language language)
    {
        language = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var tag = text.Trim().Replace('_', '-');
        if (tag.Equals("qps", StringComparison.OrdinalIgnoreCase))
        {
            language = Language.Qps;
            return true;
        }

        foreach (var row in Table)
        {
            if (row.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase))
            {
                language = row.Language;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The language of an OS UI culture name (what <c>CultureInfo.CurrentUICulture.Name</c> says), WITHOUT looking at which languages are provided (that is <see cref="Strings.DefaultFromCulture()"/>).
    /// zh-TW, zh-HK, zh-MO, zh-Hant(-*) and zh-CHT are Traditional; zh-CN, zh-SG, zh-Hans(-*), zh-CHS and a bare zh are Simplified (a script subtag wins over the region, so zh-Hans-HK is Simplified).
    /// Every pt-* is pt-BR. ja, en, ko, es, de, fr and ru follow their first subtag. Anything else, and an empty (invariant) name, is En.
    /// </summary>
    public static Language FromCultureName(string? cultureName)
    {
        if (string.IsNullOrWhiteSpace(cultureName))
        {
            return Language.En;
        }

        var parts = cultureName.Trim().Split('-', '_');
        switch (parts[0].ToLowerInvariant())
        {
            case "ja":
                return Language.Ja;
            case "ko":
                return Language.Ko;
            case "es":
                return Language.Es;
            case "pt":
                return Language.PtBr;
            case "de":
                return Language.De;
            case "fr":
                return Language.Fr;
            case "ru":
                return Language.Ru;
            case "zh":
                return ChineseFrom(parts);
            default:
                return Language.En;
        }
    }

    private static Language ChineseFrom(string[] parts)
    {
        var rest = parts.Skip(1).Select(p => p.ToLowerInvariant()).ToArray();
        if (rest.Contains("hans") || rest.Contains("chs"))
        {
            return Language.ZhHans;
        }

        if (rest.Contains("hant") || rest.Contains("cht") || rest.Contains("tw") || rest.Contains("hk") || rest.Contains("mo"))
        {
            return Language.ZhHant;
        }

        return Language.ZhHans;
    }
}
