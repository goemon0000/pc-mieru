using System.Text.RegularExpressions;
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
        if (HiddenCharacters(key, string.Empty) is { Length: > 0 } inKey)
        {
            findings.Add(new Finding(Severity.Error, "control", key, "the key contains " + inKey + "; a key is plain text. Remove the entry."));
            return findings;
        }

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
                findings.Add(new Finding(Severity.Error, "placeholders", key, DescribePlaceholders(key, english, text, isVariant)));
                return findings;
            case TranslationProblem.CountLeftOut:
                findings.Add(new Finding(Severity.Error, "count", key,
                    "this form is also used for numbers other than 1 in this language, so it must contain {count} (only a form that means exactly one may leave it out)."));
                return findings;
        }

        if (HiddenCharacters(text, english) is { Length: > 0 } hidden)
        {
            findings.Add(new Finding(Severity.Error, "control", key, "the translation contains " + hidden + " that the English does not have; control characters and invisible direction marks change how the text is laid out or compared. Remove them."));
            return findings;
        }

        if (!IsBalanced(text) && IsBalanced(english))
        {
            findings.Add(new Finding(Severity.Error, "structure", key, "the braces do not pair up ('{' and '}' must come in matched {name} pairs, as in the English)."));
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

        // Line breaks and "|" are structure, not words. Where the English has a "|" the text must have as many: a file dialog filter ("Text (*.txt)|*.txt|All|*.*") stops working when one is lost, and
        // the command line help ("--lang ja|en") loses the choice it lists. That is an error. A lost line break, or a "|" the English never had, is only suspicious.
        var pipes = Count(english, (char)124);
        if (pipes > 0 && Count(text, (char)124) != pipes)
        {
            findings.Add(new Finding(Severity.Error, "structure", key, $"the English has {pipes} '|' and the translation has {Count(text, (char)124)}; the '|' separates the parts of a list or a file filter and every one must stay."));
            return findings;
        }

        // "--lang ja|en" lists the values the option really takes; a translation that writes "--lang de|fr" would tell the user to type something the program refuses.
        if (ProtectedLiterals(english).FirstOrDefault(literal => !text.Contains(literal, StringComparison.Ordinal)) is { } lost)
        {
            findings.Add(new Finding(Severity.Error, "literal", key, $"the command line text '{lost}' must stay exactly as in the English (an option and the values it takes are not translated)."));
            return findings;
        }

        if (IsFileFilter(english) && FilterProblem(english, text) is { } filter)
        {
            findings.Add(new Finding(Severity.Error, "structure", key, filter));
            return findings;
        }

        if (Count(english, (char)10) != Count(text, (char)10) || Count(english, (char)124) != Count(text, (char)124))
        {
            findings.Add(new Finding(Severity.Warning, "structure", key, "the number of line breaks or of '|' differs from the English (a line break splits a label)."));
        }

        if (isVariant && PluralRules.OfFormKey(key) is { } category && !PluralPlan.Used(language).Contains(category))
        {
            findings.Add(new Finding(Severity.Warning, "unused-form", key, $"this language never uses the '{PluralPlan.Name(category)}' form; the entry is never shown."));
        }

        return findings;
    }

    private static readonly Regex OptionChoices = new(@"--[A-Za-z][A-Za-z0-9-]*[ =][A-Za-z0-9_-]+(?:\|[A-Za-z0-9_-]+)+", RegexOptions.CultureInvariant);

    /// <summary>
    /// The pieces of an English text that a translation must carry unchanged: an option together with the list of values it takes ("--lang ja|en"). Recognised by shape (a "--name" followed by
    /// words joined with '|'), so one added later is covered without a list of keys.
    /// </summary>
    public static IReadOnlyList<string> ProtectedLiterals(string english) =>
        OptionChoices.Matches(english).Select(m => m.Value).Distinct(StringComparer.Ordinal).ToArray();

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

    /// <summary>
    /// A file dialog filter: an even number of parts split by '|', alternately a description and a pattern ("JSON (*.json)|*.json|All files (*.*)|*.*"); every pattern starts with '*' and has no space.
    /// Recognised by its shape, so a filter added later is covered without a list of keys (the real ones are gui.diag.filter.*).
    /// </summary>
    public static bool IsFileFilter(string english)
    {
        var parts = english.Split((char)124);
        if (parts.Length < 2 || parts.Length % 2 != 0)
        {
            return false;
        }

        for (var i = 1; i < parts.Length; i += 2)
        {
            if (!parts[i].StartsWith((char)42) || parts[i].Any(char.IsWhiteSpace))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The description of what is wrong with a translated file filter, or null: the parts must come in pairs and every pattern (the odd parts) must be the English one, only the descriptions are translated.</summary>
    public static string? FilterProblem(string english, string text)
    {
        var wanted = english.Split((char)124);
        var found = text.Split((char)124);
        if (found.Length % 2 != 0)
        {
            return "a file filter is pairs of 'description|pattern'; the translation has an odd number of parts.";
        }

        for (var i = 1; i < wanted.Length && i < found.Length; i += 2)
        {
            if (!string.Equals(wanted[i], found[i], StringComparison.Ordinal))
            {
                return $"the pattern '{wanted[i]}' of the file filter was changed to '{found[i]}'; patterns are not translated, only the descriptions in front of them.";
            }
        }

        return null;
    }

    /// <summary>True when every '{' is closed by a '}' before the next '{', and no '}' is left over.</summary>
    public static bool IsBalanced(string text)
    {
        var open = false;
        foreach (var c in text)
        {
            if (c == (char)123)
            {
                if (open)
                {
                    return false;
                }

                open = true;
            }
            else if (c == (char)125)
            {
                if (!open)
                {
                    return false;
                }

                open = false;
            }
        }

        return !open;
    }

    /// <summary>
    /// The characters of <paramref name="text"/> a translation must not bring in, as "U+000D, U+200F", or "" when there are none (<see cref="IsHidden"/>): the control characters other than the line break (a carriage return,
    /// a tab or a NUL does not belong in a label), DEL and the C1 controls, and the invisible marks (direction marks and embeddings, U+061C, U+2028/2029, U+FEFF: they reorder what is shown, split a line or make two
    /// equal-looking texts differ), except those the English itself has.
    /// </summary>
    public static string HiddenCharacters(string text, string english)
    {
        var bad = new SortedSet<int>();
        foreach (var c in text)
        {
            if (IsHidden(c) && !english.Contains(c))
            {
                bad.Add(c);
            }
        }

        return string.Join(", ", bad.Select(c => "U+" + c.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// True for a character a translation must not bring in: the C0 controls except the line break, DEL and the C1 controls (U+007F-009F), the Arabic letter mark U+061C, the line and paragraph
    /// separators U+2028/2029, the byte order mark / zero width no-break space U+FEFF, and the direction marks and embeddings (U+200E/200F, U+202A-202E, U+2066-2069).
    /// Deliberately NOT hidden: the zero width joiner and non-joiner (U+200D, U+200C: Persian, Indic and emoji text needs them), the no-break space U+00A0, the ideographic space U+3000 and the soft hyphen U+00AD.
    /// </summary>
    public static bool IsHidden(char c) =>
        (c < 0x20 && c != 0x0A) || (c >= 0x7F && c <= 0x9F) || c == 0x061C || c == 0x200E || c == 0x200F || c == 0x2028 || c == 0x2029
        || (c >= 0x202A && c <= 0x202E) || (c >= 0x2066 && c <= 0x2069) || c == 0xFEFF;

    private static int Count(string text, char c) => text.Count(ch => ch == c);

    private static string DescribePlaceholders(string key, string english, string text, bool isVariant)
    {
        var wanted = new HashSet<string>(Strings.Placeholders(english), StringComparer.Ordinal);
        if (isVariant && SourceCatalog.BaseOf(key) is { } group && Strings.EnglishOfForm(group, group + "#other") is { } other)
        {
            wanted.UnionWith(Strings.Placeholders(other));
        }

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
