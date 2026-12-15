using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PcMieru.Core;

namespace PcMieru.I18nExport;

/// <summary>
/// <c>export</c>: every thing a translator of one language has to write, as JSON for an AI translator. One entry per slot (a plain key, or one plural form of a plural group),
/// each with the English, the Japanese, the placeholders to keep, the hash the translation will be recorded against, and what the file has for it now.
/// </summary>
public static class Exporter
{
    public static string Export(SourceCatalog catalog, Language language, TranslationFile file, bool onlyTodo)
    {
        var tag = LanguageTags.ToTag(language);
        var existing = file.Index();
        var slots = catalog.Slots(language);
        var categories = PluralPlan.Required(language).Select(PluralPlan.Name).ToArray();

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("lang", tag);
            w.WriteString("format", "pc-mieru-i18n-export/1");
            w.WriteStartArray("pluralCategories");
            foreach (var name in categories)
            {
                w.WriteStringValue(name);
            }

            w.WriteEndArray();
            w.WriteStartArray("entries");
            foreach (var slot in slots)
            {
                var status = StatusOf(language, existing, slot, out var current);
                if (onlyTodo && status is "translated")
                {
                    continue;
                }

                var hash = TranslationOverlay.SourceHash(slot.English);
                w.WriteStartObject();
                w.WriteString("key", slot.Key);
                w.WriteString("en", slot.English);
                w.WriteString("ja", slot.Japanese);
                w.WriteStartArray("placeholders");
                foreach (var name in Strings.Placeholders(slot.English))
                {
                    w.WriteStringValue(name);
                }

                w.WriteEndArray();
                w.WriteBoolean("plural", slot.Group is not null);
                if (slot.Group is not null)
                {
                    w.WriteString("group", slot.Group);
                    w.WriteString("category", PluralPlan.Name(slot.Category!.Value));
                    w.WriteStartArray("categories");
                    foreach (var name in categories)
                    {
                        w.WriteStringValue(name);
                    }

                    w.WriteEndArray();
                    w.WriteString("englishFrom", slot.Origin);
                }

                w.WriteString("src", hash);
                w.WriteString("status", status);
                w.WriteBoolean("stale", status is "stale");
                if (current is { } entry && !entry.Damaged)
                {
                    w.WriteStartObject("existing");
                    w.WriteString("t", entry.Text);
                    w.WriteString("src", entry.Source);
                    w.WriteEndObject();
                }
                else
                {
                    w.WriteNull("existing");
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return new UTF8Encoding(false).GetString(stream.ToArray()) + "\n";
    }

    /// <summary>"missing" (no entry), "translated" (an entry the app would show), "stale" (made from other English), "damaged", or "invalid" (placeholders, empty: the app would not show it).</summary>
    private static string StatusOf(Language language, Dictionary<string, FileEntry> existing, Slot slot, out FileEntry? entry)
    {
        if (!existing.TryGetValue(slot.Key, out var found))
        {
            entry = null;
            return "missing";
        }

        entry = found;
        if (found.Damaged)
        {
            return "damaged";
        }

        if (string.IsNullOrWhiteSpace(found.Text))
        {
            return "invalid";
        }

        return TranslationOverlay.Check(language, slot.Key, slot.English, found.Text!, found.Source!, slot.Group is not null) switch
        {
            TranslationProblem.None => "translated",
            TranslationProblem.Stale => "stale",
            _ => "invalid",
        };
    }
}
