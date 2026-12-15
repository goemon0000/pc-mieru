using PcMieru.Core;

namespace PcMieru.I18nExport;

public enum Severity
{
    Warning,
    Error,
}

/// <summary>One thing wrong (or suspicious) about an entry or a file. <paramref name="Code"/> is a short fixed word a script can match; <paramref name="Key"/> is empty for the file as a whole.</summary>
public readonly record struct Finding(Severity Severity, string Code, string Key, string Message);

/// <summary>
/// The judgement of one translation, shared by <c>validate</c> (what is in the file) and <c>import</c> (what is about to be written), so a text import takes is a text validate passes.
/// Whether a text may be SHOWN is decided by <see cref="TranslationOverlay.Check"/>, the function the app itself calls; this class adds only what the app cannot know
/// (empty text, an English copy, a text that is much longer than the English, a form the language does not use).
/// </summary>
public static class EntryCheck
{
    /// <summary>A translation longer than this many times the English is a warning (the screens are laid out for the English; German and Russian run long, twice as long is a mistake or a line that needs shortening).</summary>
    public const int LengthFactor = 2;

    /// <summary>Texts shorter than this many characters over the limit are not reported (a three-letter label becoming a seven-letter word is not a layout problem).</summary>
    public const int LengthSlack = 4;

    /// <param name="strict">An orphan and a stale entry are errors instead of warnings (what <c>validate --strict</c> and <c>import</c> want).</param>
    public static IReadOnlyList<Finding> Evaluate(SourceCatalog catalog, Language language, string key, string text, string source, bool strict)
    {
        var findings = new List<Finding>();
        var loose = strict ? Severity.Error : Severity.Warning;
        if (SourceCatalog.Excluded.Contains(SourceCatalog.BaseOf(key) ?? key))
        {
            findings.Add(new Finding(Severity.Error, "excluded", key, "this key is never translated (it is shown before a language is chosen); remove the entry."));
            return findings;
        }

        var kind = catalog.Classify(key);
        if (kind == KeyKind.Orphan)
        {
            findings.Add(new Finding(loose, "orphan", key, "the English table has no such key (removed or renamed); the entry is never used, remove it."));
            return findings;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            findings.Add(new Finding(Severity.Error, "empty", key, "the translation is empty."));
            return findings;
        }

        var english = catalog.EnglishOf(key)!;
        var isVariant = kind == KeyKind.Form;
        switch (TranslationOverlay.Check(language, key, english, text, source, isVariant))
        {
            case TranslationProblem.Stale:
                findings.Add(new Finding(loose, "stale", key, "made from an older English text (src does not match the current English); English is shown until it is translated again."));
                return findings;
            case TranslationProblem.PlaceholdersDiffer:
                findings.Add(new Finding(Severity.Error, "placeholders", key, DescribePlaceholders(english, text, isVariant)));
                return findings;
            case TranslationProblem.CountLeftOut:
                findings.Add(new Finding(Severity.Error, "count", key,
                    "this form is also used for numbers other than 1 in this language, so it must contain {count} (only a form that means exactly one may leave it out)."));
                return findings;
        }

        if (text.Length > english.Length * LengthFactor && text.Length - english.Length * LengthFactor > LengthSlack)
        {
            findings.Add(new Finding(Severity.Warning, "length", key, $"{text.Length} characters against {english.Length} in English (more than +{(LengthFactor - 1) * 100}%); shorten it if the screen is tight."));
        }

        if (IsEnglishCopy(english, text))
        {
            findings.Add(new Finding(Severity.Warning, "english-copy", key, "the translation is the English text unchanged (fine for a name or an acronym, otherwise it is not translated)."));
        }

        // Line breaks and "|" are structure, not words: a file dialog filter ("Text (*.txt)|*.txt|All|*.*") breaks when a "|" is lost, a two-line label when its break is.
        if (Count(english, (char)10) != Count(text, (char)10) || Count(english, (char)124) != Count(text, (char)124))
        {
            findings.Add(new Finding(Severity.Warning, "structure", key, "the number of line breaks or of '|' differs from the English (a '|' separates the parts of a file filter; a line break splits a label)."));
        }

        if (isVariant && PluralRules.OfFormKey(key) is { } category && !PluralPlan.Used(language).Contains(category))
        {
            findings.Add(new Finding(Severity.Warning, "unused-form", key, $"this language never uses the '{PluralPlan.Name(category)}' form; the entry is never shown."));
        }

        return findings;
    }

    /// <summary>The text is the English, apart from case and surrounding spaces, and the English is a real word or sentence (not an acronym or a symbol: "GPU", "{n}%").</summary>
    public static bool IsEnglishCopy(string english, string text)
    {
        if (!string.Equals(english.Trim(), text.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stripped = english.Trim();
        return stripped.Length >= 4 && stripped.Any(char.IsLower);
    }

    private static int Count(string text, char c) => text.Count(ch => ch == c);

    private static string DescribePlaceholders(string english, string text, bool isVariant)
    {
        var wanted = Strings.Placeholders(english);
        var found = Strings.Placeholders(text);
        var missing = wanted.Where(name => !found.Contains(name)).ToArray();
        var added = found.Where(name => !wanted.Contains(name)).ToArray();
        var parts = new List<string>();
        if (missing.Length > 0 && !isVariant)
        {
            parts.Add("missing " + string.Join(", ", missing.Select(name => "{" + name + "}")));
        }

        if (added.Length > 0)
        {
            parts.Add("added " + string.Join(", ", added.Select(name => "{" + name + "}")));
        }

        return "the placeholders differ from the English: " + string.Join("; ", parts) + " (English: " + (wanted.Count == 0 ? "none" : string.Join(", ", wanted.Select(name => "{" + name + "}"))) + ").";
    }
}
