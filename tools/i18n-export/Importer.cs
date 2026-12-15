using System.Text.Json;
using PcMieru.Core;

namespace PcMieru.I18nExport;

/// <summary>One translation as received from the translator. <paramref name="Source"/> is the <c>src</c> the export gave (null when the translator did not send it); it is only compared, never written.</summary>
public sealed record Incoming(string Key, string? Text, string? Source);

public sealed record ImportResult(IReadOnlyList<Finding> Findings, int Accepted, int Rejected, string? Content);

public static class Importer
{
    /// <summary>
    /// Reads what a translator sends back. Accepted shapes: the export's own (<c>{"entries":[{"key":"..","t":".."}]}</c>, the text may also be called <c>text</c> or <c>translation</c>),
    /// <c>{"entries":{"key":"text"}}</c> with the text as a string or as <c>{"t":".."}</c>, and a bare <c>{"key":"text"}</c>.
    /// </summary>
    public static bool TryParse(string json, out List<Incoming> items, out string error)
    {
        items = [];
        error = string.Empty;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException e)
        {
            error = "the file to import is not valid JSON: " + e.Message;
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            JsonElement table;
            if (root.ValueKind == JsonValueKind.Array)
            {
                table = root;
            }
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("entries", out var entries))
            {
                table = entries;
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                table = root;
            }
            else
            {
                error = "the file to import must be a JSON object or array.";
                return false;
            }

            if (table.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in table.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String)
                    {
                        error = "an item of the list has no string 'key'.";
                        return false;
                    }

                    items.Add(new Incoming(key.GetString()!, TextOf(element), StringOf(element, "src")));
                }
            }
            else if (table.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in table.EnumerateObject())
                {
                    if (property.Name.StartsWith('_') && property.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    items.Add(property.Value.ValueKind switch
                    {
                        JsonValueKind.String => new Incoming(property.Name, property.Value.GetString(), null),
                        JsonValueKind.Object => new Incoming(property.Name, TextOf(property.Value), StringOf(property.Value, "src")),
                        _ => new Incoming(property.Name, null, null),
                    });
                }
            }
            else
            {
                error = "'entries' must be a list or an object.";
                return false;
            }
        }

        return true;
    }

    private static string? TextOf(JsonElement element) => StringOf(element, "t") ?? StringOf(element, "text") ?? StringOf(element, "translation");

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// Merges the received translations into the file of the language. Each one is recorded against the CURRENT English (its <c>src</c> is computed here, never taken from the export), and
    /// is accepted only if it passes the checks the app applies (placeholders, {count} of a form) and is not empty; an orphan key is rejected. If the export's <c>src</c> differs from
    /// the current hash the English changed in between: the text is still written against the current English, with a warning. With <paramref name="partial"/> false (the default) one
    /// rejected item stops everything and nothing is written (<see cref="ImportResult.Content"/> is null); with true the accepted ones are written.
    /// </summary>
    public static ImportResult Merge(SourceCatalog catalog, Language language, TranslationFile current, IReadOnlyList<Incoming> incoming, bool partial, string? srcVersion)
    {
        var tag = LanguageTags.ToTag(language);
        var findings = new List<Finding>();
        var merged = new Dictionary<string, (string Text, string Source)>(StringComparer.Ordinal);
        foreach (var entry in current.Index().Values)
        {
            if (entry.Damaged)
            {
                findings.Add(new Finding(Severity.Warning, "damaged", entry.Key, "the existing entry was damaged (no string 't' or 'src') and is dropped."));
                continue;
            }

            merged[entry.Key] = (entry.Text!, entry.Source!);
        }

        if (current.Exists && current.Problems.Any(p => p.IsError))
        {
            findings.Add(new Finding(Severity.Error, "json", string.Empty, $"{tag}.json is not readable ({current.Problems.First(p => p.IsError).Message}); fix or remove it first."));
            return new ImportResult(findings, 0, incoming.Count, null);
        }

        if (current.Exists && current.Lang is not null && !string.Equals(current.Lang, tag, StringComparison.Ordinal))
        {
            findings.Add(new Finding(Severity.Error, "lang", string.Empty, $"{tag}.json says _lang is '{current.Lang}': it is the file of another language, so the app ignores it whole and writing into it would hide the mistake. Fix or remove it first."));
            return new ImportResult(findings, 0, incoming.Count, null);
        }

        var accepted = 0;
        var rejected = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var changes = new Dictionary<string, (string Text, string Source)>(StringComparer.Ordinal);
        foreach (var item in incoming)
        {
            if (!seen.Add(item.Key))
            {
                findings.Add(new Finding(Severity.Error, "duplicate", item.Key, "the key is in the file to import more than once."));
                rejected++;
                continue;
            }

            if (item.Text is null)
            {
                findings.Add(new Finding(Severity.Error, "empty", item.Key, "no translation text (no string 't')."));
                rejected++;
                continue;
            }

            var english = catalog.EnglishOf(item.Key);
            var source = english is null ? string.Empty : TranslationOverlay.SourceHash(english);
            var itemFindings = EntryCheck.Evaluate(catalog, language, item.Key, item.Text, source, strict: true);
            findings.AddRange(itemFindings);
            if (itemFindings.Any(f => f.Severity == Severity.Error))
            {
                rejected++;
                continue;
            }

            if (item.Source is not null && !string.Equals(item.Source, source, StringComparison.Ordinal))
            {
                findings.Add(new Finding(Severity.Warning, "english-changed", item.Key,
                    "the English changed after the export (the translator saw another wording); recorded against the current English, check that the translation still fits it."));
            }

            changes[item.Key] = (item.Text, source);
            accepted++;
        }

        if (rejected > 0 && !partial)
        {
            return new ImportResult(findings, 0, rejected, null);
        }

        if (accepted == 0)
        {
            // --partial with every item refused (or nothing to import): there is nothing to record, and an untouched file stays byte for byte as it was (a missing one is not created empty).
            return new ImportResult(findings, 0, rejected, null);
        }

        foreach (var pair in changes)
        {
            merged[pair.Key] = pair.Value;
        }

        // What the caller names wins over what the file says: --src-version is the version the English was taken from, and silently keeping the old one would make the option do nothing.
        var text = TranslationFile.Render(tag, srcVersion ?? current.SrcVersion, merged);
        return new ImportResult(findings, accepted, rejected, text);
    }
}
