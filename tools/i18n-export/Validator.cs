using PcMieru.Core;

namespace PcMieru.I18nExport;

/// <summary>What <c>validate</c> found in one language's file.</summary>
public sealed record ValidationReport(string Tag, bool FileExists, int Entries, int Translated, int Total, IReadOnlyList<Finding> Findings)
{
    public int Errors => Findings.Count(f => f.Severity == Severity.Error);

    public int Warnings => Findings.Count(f => f.Severity == Severity.Warning);
}

public static class Validator
{
    /// <param name="strict">Stale entries and orphans are errors.</param>
    /// <param name="complete">A slot with no translation is an error (the file has to be finished, not just correct).</param>
    public static ValidationReport Validate(SourceCatalog catalog, Language language, TranslationFile file, bool strict, bool complete)
    {
        var tag = LanguageTags.ToTag(language);
        var findings = new List<Finding>();
        var slots = catalog.Slots(language);
        if (!file.Exists)
        {
            if (complete)
            {
                findings.Add(new Finding(Severity.Error, "missing-file", string.Empty, $"there is no {tag}.json."));
            }

            return new ValidationReport(tag, false, 0, 0, slots.Count, findings);
        }

        foreach (var (isError, message) in file.Problems)
        {
            findings.Add(new Finding(isError ? Severity.Error : Severity.Warning, "json", string.Empty, message));
        }

        if (file.Lang is not null && !string.Equals(file.Lang, tag, StringComparison.Ordinal))
        {
            findings.Add(new Finding(Severity.Error, "lang", string.Empty, $"_lang is '{file.Lang}' but this is the file of '{tag}': the app ignores the whole file."));
        }
        else if (file.Lang is null && !file.Problems.Any(p => p.IsError))
        {
            findings.Add(new Finding(Severity.Warning, "lang", string.Empty, "the file has no _lang."));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var present = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
        foreach (var entry in file.Entries)
        {
            if (!seen.Add(entry.Key))
            {
                findings.Add(new Finding(Severity.Warning, "duplicate", entry.Key, "the key appears more than once; the app uses the last one."));
            }

            present[entry.Key] = entry;
        }

        foreach (var entry in present.Values.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            if (entry.Damaged)
            {
                findings.Add(new Finding(Severity.Error, "damaged", entry.Key, "the entry has no string 't' or no string 'src'; the app skips it."));
                continue;
            }

            findings.AddRange(EntryCheck.Evaluate(catalog, language, entry.Key, entry.Text!, entry.Source!, strict));
        }

        // Which slots have a usable translation, and which plural groups are half done.
        var translated = 0;
        var groupsWith = new HashSet<string>(StringComparer.Ordinal);
        var okKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            if (present.TryGetValue(slot.Key, out var entry) && !entry.Damaged && IsUsable(catalog, language, entry))
            {
                translated++;
                okKeys.Add(slot.Key);
                if (slot.Group is not null)
                {
                    groupsWith.Add(slot.Group);
                }
            }
            else if (complete)
            {
                findings.Add(new Finding(Severity.Error, "missing", slot.Key, "not translated yet."));
            }
        }

        foreach (var slot in slots)
        {
            if (slot.Group is not null && groupsWith.Contains(slot.Group) && !okKeys.Contains(slot.Key))
            {
                findings.Add(new Finding(Severity.Warning, "missing-form", slot.Key,
                    $"the other forms of '{slot.Group}' are translated but not this one; counts that fall in '{PluralPlan.Name(slot.Category!.Value)}' are shown with the 'other' text or in English."));
            }
        }

        foreach (var problem in catalog.Problems)
        {
            findings.Add(new Finding(Severity.Error, "source", string.Empty, problem));
        }

        return new ValidationReport(tag, true, present.Count, translated, slots.Count, findings);
    }

    private static bool IsUsable(SourceCatalog catalog, Language language, FileEntry entry) =>
        !string.IsNullOrWhiteSpace(entry.Text)
        && catalog.EnglishOf(entry.Key) is { } english
        && TranslationOverlay.Check(language, entry.Key, english, entry.Text!, entry.Source!, catalog.Classify(entry.Key) == KeyKind.Form) == TranslationProblem.None;
}
