using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace PcMieru.Core;

/// <summary>
/// The UI languages. <b>The first two values (Ja = 0, En = 1) are load-bearing</b>: a settings combo box and older code use them as indexes, so new languages are only ever appended.
/// Ja and En are the source languages (the <see cref="StringEntry"/> table); the next eight are overlay languages whose translations live in the embedded i18n/&lt;tag&gt;.json
/// files (<see cref="TranslationOverlay"/>); <see cref="Qps"/> is the pseudo-locale made from En by <see cref="PseudoLocale"/>. BCP-47 tags: <see cref="LanguageTags"/>.
/// </summary>
public enum Language
{
    Ja = 0,
    En = 1,
    ZhHans = 2,
    ZhHant = 3,
    Ko = 4,
    Es = 5,
    PtBr = 6,
    De = 7,
    Fr = 8,
    Ru = 9,
    Qps = 10,
}

/// <summary>
/// One UI/CLI string. Key is "&lt;area&gt;.&lt;name&gt;" and the prefix says who owns it:
/// core. (integration), collection. (A), gui. (B), hw. (C), mgmt. (D), cli. report. obs. mcp. (E).
/// Placeholders are {name}; ja and en must use the same set (a test checks).
/// </summary>
public readonly record struct StringEntry(string Key, string Ja, string En);

/// <summary>
/// Process-wide string table. Each area keeps its entries in its own file (XxxStrings.cs) and registers them
/// from its Module.Register, so two areas never edit the same table. Registering the same key with the same
/// text twice is fine; a different text under an existing key throws.
/// Ja and En are the table itself. The other languages are an overlay: <see cref="Get(string, Language)"/> asks the language's translation file first and falls back to En.
/// </summary>
public static class Strings
{
    private static readonly ConcurrentDictionary<string, StringEntry> Table = new(StringComparer.Ordinal);

    /// <summary>Pseudo-locale results by the English text they were made from (a registered text never changes, so this cannot go stale).</summary>
    private static readonly ConcurrentDictionary<string, string> PseudoCache = new(StringComparer.Ordinal);

    /// <summary>
    /// The languages that really have their text. Only these may become the DEFAULT language from the OS language (<see cref="DefaultFromCulture()"/>), so a machine set to German keeps
    /// getting English until German is translated. Add a language here in the same change that ships its translations, and in no other.
    /// </summary>
    private static readonly Language[] ProvidedSet = [Language.Ja, Language.En, Language.ZhHans, Language.ZhHant, Language.Ko, Language.Es, Language.PtBr, Language.De, Language.Fr, Language.Ru];

    /// <summary>The set a test installed for its own flow of execution (<see cref="UseProvided"/>), null in the product. Declared before <see cref="Current"/>, whose initializer reads it.</summary>
    private static readonly AsyncLocal<IReadOnlyList<Language>?> ScopedProvided = new();

    static Strings()
    {
        Register(CoreStrings.All);
        Register(UnitStrings.All);
    }

    public static Language Current { get; set; } = DefaultFromCulture();

    /// <summary>The overlay a test installed for its own flow of execution (<see cref="UseOverlay"/>), null in the product. Ja, En and Qps never read it (the overloads take a null overlay and read this only for another language).</summary>
    private static readonly AsyncLocal<TranslationOverlay?> Scoped = new();

    private static TranslationOverlay ActiveOverlay => Scoped.Value ?? TranslationOverlay.Default;

    /// <summary>
    /// Makes <see cref="Get(string, Language)"/> and the plural lookups read <paramref name="overlay"/> instead of the embedded files until the result is disposed, for the calling flow of
    /// execution only. A test uses it to show a language with the text a test chooses (whatever the shipped file holds: a draft, or a skeleton for a language still being drafted) without writing a file or touching what other tests see.
    /// </summary>
    internal static IDisposable UseOverlay(TranslationOverlay overlay)
    {
        var previous = Scoped.Value;
        Scoped.Value = overlay;
        return new ScopeEnd(previous);
    }

    private sealed class ScopeEnd(TranslationOverlay? previous) : IDisposable
    {
        public void Dispose() => Scoped.Value = previous;
    }

    public static IReadOnlyCollection<StringEntry> All => Table.Values.ToArray();

    /// <summary>The languages that have their text (today Ja and En). See <see cref="IsProvided"/>.</summary>
    public static IReadOnlyList<Language> ProvidedLanguages => Provided;

    private static IReadOnlyList<Language> Provided => ScopedProvided.Value ?? ProvidedSet;

    /// <summary>
    /// Makes <see cref="ProvidedLanguages"/>, <see cref="IsProvided"/>, <see cref="CheckSelectable"/> and the default language read <paramref name="provided"/> instead of the switched-on set until the result is disposed,
    /// for the calling flow of execution only. A test uses it to see what the language box and the command lines do once more languages are switched on, without switching them on for the product
    /// (that is one line of <c>ProvidedSet</c> and has its own gate test).
    /// </summary>
    internal static IDisposable UseProvided(IReadOnlyList<Language> provided)
    {
        var previous = ScopedProvided.Value;
        ScopedProvided.Value = provided;
        return new ProvidedScopeEnd(previous);
    }

    private sealed class ProvidedScopeEnd(IReadOnlyList<Language>? previous) : IDisposable
    {
        public void Dispose() => ScopedProvided.Value = previous;
    }

    /// <summary>True when the language has its text and may be chosen by a person or taken from the OS language.</summary>
    public static bool IsProvided(Language language) => Provided.Contains(language);

    /// <summary>
    /// True when a language may be named explicitly on a command line (<c>--lang</c>, MCP): the provided ones, and the pseudo-locale <see cref="Language.Qps"/> that only developers and
    /// the smoke run use. A language that is neither is known (<see cref="LanguageTags.TryParse"/>) but not shipped yet.
    /// </summary>
    public static bool CanSelect(Language language) => IsProvided(language) || language == Language.Qps;

    /// <summary>The default language for the language of the OS (<see cref="CultureInfo.CurrentUICulture"/>), limited to <see cref="ProvidedLanguages"/>: anything else is En.</summary>
    public static Language DefaultFromCulture() => DefaultFromCulture(CultureInfo.CurrentUICulture);

    /// <summary>The same for a given culture (tests, and callers that hold their own).</summary>
    public static Language DefaultFromCulture(CultureInfo culture) => DefaultFromCulture(culture, Provided);

    /// <summary>
    /// The same against a given set of available languages: the language <see cref="LanguageTags.FromCultureName"/> makes of the culture when the set has it, otherwise En (the default before
    /// any translation shipped). A language is never taken from a near neighbour (zh-TW without zh-Hant is En, not zh-Hans). Used for the default only, so a saved choice is never looked at here.
    /// </summary>
    internal static Language DefaultFromCulture(CultureInfo culture, IReadOnlyCollection<Language> available)
    {
        var language = LanguageTags.FromCultureName(culture.Name.Length > 0 ? culture.Name : culture.TwoLetterISOLanguageName);
        return available.Contains(language) ? language : Language.En;
    }

    /// <summary>
    /// Checks a language a person typed (<c>--lang</c>, an MCP argument): returns null and the language when it may be used, otherwise a short reason to put after the option name.
    /// An unknown word gives "must be ja or en" (the provided tags); so does qps where <paramref name="allowPseudo"/> is false; a language that exists but is not provided yet gives
    /// "not available yet" (the text of <c>core.lang.notavailable</c>, which carries both languages). Spelling is tolerant: the tag is trimmed and case does not matter (" JA" is ja;
    /// before 0.8.0 only exactly "ja" and "en" were accepted, so this is a change). <paramref name="allowPseudo"/> lets qps through (the command lines of the app, not the MCP tool). The reason never repeats the typed text.
    /// </summary>
    public static string? CheckSelectable(string? text, bool allowPseudo, out Language language)
    {
        var provided = string.Join(" or ", Provided.Select(LanguageTags.ToTag));
        // The pseudo-locale is a developer's tool: where it is not allowed (the MCP tool) it is no more a language than any unknown word, and is refused the same way.
        if (!LanguageTags.TryParse(text, out language) || (language == Language.Qps && !allowPseudo))
        {
            return "must be " + provided;
        }

        if (IsProvided(language) || (allowPseudo && language == Language.Qps))
        {
            return null;
        }

        return Format("core.lang.notavailable", new Dictionary<string, string> { ["tag"] = LanguageTags.ToTag(language), ["provided"] = provided }, Language.En);
    }

    public static void Register(IEnumerable<StringEntry> entries)
    {
        foreach (var entry in entries)
        {
            var existing = Table.GetOrAdd(entry.Key, entry);
            if (existing != entry)
            {
                throw new InvalidOperationException($"String key '{entry.Key}' is already registered with different text.");
            }
        }
    }

    public static string Get(string key) => Get(key, Current);

    /// <summary>
    /// The text of a key in a language. Ja and En come straight from the table. Qps is En run through <see cref="PseudoLocale"/>. Any other language is looked up in its translation
    /// file and falls back to En when the file has no usable text for the key (missing, stale or malformed); a key nobody registered shows as <c>[key]</c>.
    /// </summary>
    public static string Get(string key, Language language) => Get(key, language, null);

    internal static string Get(string key, Language language, TranslationOverlay? overlay)
    {
        if (!Table.TryGetValue(key, out var entry))
        {
            return "[" + key + "]";
        }

        return Resolve(entry, language, overlay);
    }

    /// <summary>
    /// The text of an entry that is not in the table (a side table loaded with its page, <c>StaticHardwareStrings</c>) in a language, by the same rule as <see cref="Get(string, Language)"/>:
    /// Ja and En from the entry, Qps from En, any other language from its translation file with En as the fall-back.
    /// </summary>
    public static string GetEntry(StringEntry entry, Language? language = null) => Resolve(entry, language ?? Current, null);

    private static string Resolve(StringEntry entry, Language language, TranslationOverlay? overlay) => language switch
    {
        Language.Ja => entry.Ja,
        Language.En => entry.En,
        Language.Qps => Pseudo(entry.En),
        _ => (overlay ?? ActiveOverlay).TryGet(language, entry.Key, entry.En, isVariant: false, out var translated) ? translated : entry.En,
    };

    private static string Pseudo(string english) => PseudoCache.GetOrAdd(english, PseudoLocale.Convert);

    /// <summary>
    /// The text for a count: the key's text for the plural category the language gives the count (<see cref="PluralRules"/>), looked up as <c>key#one</c>, <c>key#few</c>, <c>key#many</c> or
    /// <c>key#other</c>, then <c>key#other</c>, then the plain <c>key</c>. A key with no <c>#</c> variants (every key today) just answers with its one text, as
    /// <see cref="Get(string, Language)"/> does, so existing ja/en wording does not change. A language whose translation file has nothing usable answers with the English chain under the English rule.
    /// </summary>
    public static string GetPlural(string key, decimal count, Language? language = null) =>
        GetPlural(key, count, language ?? Current, null);

    /// <summary>
    /// <see cref="GetPlural(string, decimal, Language?)"/> with the placeholders filled. <c>{count}</c> is filled with the number (invariant text) unless the caller passes its own <c>count</c>.
    /// </summary>
    public static string FormatPlural(string key, decimal count, IReadOnlyDictionary<string, string>? args = null, Language? language = null) =>
        FormatPlural(key, count, args, language ?? Current, null);

    internal static string FormatPlural(string key, decimal count, IReadOnlyDictionary<string, string>? args, Language language, TranslationOverlay? overlay)
    {
        var text = GetPlural(key, count, language, overlay);
        if (text.IndexOf('{') < 0)
        {
            return text;
        }

        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        if (args is not null)
        {
            foreach (var pair in args)
            {
                merged[pair.Key] = pair.Value;
            }
        }

        merged.TryAdd("count", count.ToString(CultureInfo.InvariantCulture));
        return Substitute(text, merged);
    }

    internal static string GetPlural(string key, decimal count, Language language, TranslationOverlay? overlay)
    {
        switch (language)
        {
            case Language.Ja:
                return TryPluralFromTable(key, PluralRules.Category(Language.Ja, count), Language.Ja, out var ja) ? ja : "[" + key + "]";
            case Language.En:
                return TryPluralFromTable(key, PluralRules.Category(Language.En, count), Language.En, out var en) ? en : "[" + key + "]";
            case Language.Qps:
                return TryPluralFromTable(key, PluralRules.Category(Language.En, count), Language.En, out var source) ? Pseudo(source) : "[" + key + "]";
        }

        var category = PluralRules.Category(language, count);
        overlay ??= ActiveOverlay;
        foreach (var candidate in PluralRules.Candidates(key, category))
        {
            var english = EnglishOfForm(key, candidate);
            if (english is not null && overlay.TryGet(language, candidate, english, isVariant: candidate != key, out var translated))
            {
                return translated;
            }
        }

        return TryPluralFromTable(key, PluralRules.Category(Language.En, count), Language.En, out var fallback) ? fallback : "[" + key + "]";
    }

    /// <summary>
    /// The English a translation of <paramref name="candidate"/> is made from and hashed against: the form's own English if it has one, else the English of <c>key#other</c> (a key whose English
    /// is written only as forms has no plain text), else the English of the plain key. Null when the key has no English at all.
    /// </summary>
    public static string? EnglishOfForm(string key, string candidate) =>
        Table.TryGetValue(candidate, out var own) ? own.En
        : Table.TryGetValue(key + "#other", out var other) ? other.En
        : Table.TryGetValue(key, out var plain) ? plain.En
        : null;

    private static bool TryPluralFromTable(string key, PluralCategory category, Language column, out string text)
    {
        foreach (var candidate in PluralRules.Candidates(key, category))
        {
            if (Table.TryGetValue(candidate, out var entry))
            {
                text = column == Language.Ja ? entry.Ja : entry.En;
                return true;
            }
        }

        text = string.Empty;
        return false;
    }

    /// <summary>What went wrong while reading the translation files (broken JSON, a file for another language, stale or damaged entries ...). Empty when all is well; reading never throws.</summary>
    public static IReadOnlyList<string> TranslationDiagnostics => TranslationOverlay.Default.Diagnostics;

    public static string Format(string key, IReadOnlyDictionary<string, string>? args, Language? language = null)
    {
        var text = Get(key, language ?? Current);
        if (args is null || args.Count == 0 || text.IndexOf('{') < 0)
        {
            return text;
        }

        return Substitute(text, args);
    }

    private static string Substitute(string text, IReadOnlyDictionary<string, string> args)
    {
        var sb = new StringBuilder(text.Length + 16);
        var i = 0;
        while (i < text.Length)
        {
            var open = text.IndexOf('{', i);
            if (open < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }

            var close = text.IndexOf('}', open + 1);
            if (close < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }

            sb.Append(text, i, open - i);
            var name = text.Substring(open + 1, close - open - 1);
            sb.Append(args.TryGetValue(name, out var value) ? value : text.Substring(open, close - open + 1));
            i = close + 1;
        }

        return sb.ToString();
    }

    /// <summary>Placeholder names used by a string, for the ja/en consistency test.</summary>
    public static IReadOnlyCollection<string> Placeholders(string text)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var i = 0;
        while ((i = text.IndexOf('{', i)) >= 0)
        {
            var close = text.IndexOf('}', i + 1);
            if (close < 0)
            {
                break;
            }

            names.Add(text.Substring(i + 1, close - i - 1));
            i = close + 1;
        }

        return names;
    }

    public static string Status(ValueStatus status, Language? language = null) => Get("core.status." + status switch
    {
        ValueStatus.NotCollected => "notCollected",
        ValueStatus.Ok => "ok",
        ValueStatus.Unsupported => "unsupported",
        ValueStatus.Denied => "denied",
        ValueStatus.Timeout => "timeout",
        ValueStatus.Error => "error",
        ValueStatus.Gone => "gone",
        _ => "error",
    }, language ?? Current);

    /// <summary>Renders an observation in the requested language from its key and arguments.</summary>
    public static string Render(Observation observation, Language? language = null) =>
        Format(observation.MessageKey, observation.Args, language);
}

internal static class CoreStrings
{
    public static readonly StringEntry[] All =
    [
        new("core.app.name", "PCミエル", "PC Mieru"),
        new("core.status.notCollected", "未取得", "Not collected"),
        new("core.status.ok", "取得済み", "OK"),
        new("core.status.unsupported", "非対応", "Unsupported"),
        new("core.status.denied", "権限なし", "Access denied"),
        new("core.status.timeout", "応答なし", "Timed out"),
        new("core.status.error", "取得に失敗", "Failed"),
        new("core.status.gone", "終了済み", "Gone"),
        new("core.fake.notice", "サンプルデータで動作中（実測値ではありません）", "Running on sample data (not real measurements)"),
        // A refused --lang / MCP language is reported before any language is chosen, so this one sentence is deliberately the same, in both languages, in both columns.
        new("core.lang.notavailable", "'{tag}' is not available yet (この言語はまだ提供されていません); use {provided}", "'{tag}' is not available yet (この言語はまだ提供されていません); use {provided}"),
    ];
}
