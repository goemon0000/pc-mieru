using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PcMieru.Core;

namespace PcMieru.I18nExport;

/// <summary>One entry of a translation file as written: <c>"key": { "t": "...", "src": "..." }</c>. <paramref name="Damaged"/> is an entry the app would skip (not an object, or no string <c>t</c> or <c>src</c>).</summary>
public sealed record FileEntry(string Key, string? Text, string? Source, bool Damaged);

/// <summary>
/// An <c>i18n/&lt;tag&gt;.json</c> read as raw data (the app's reader hides stale and damaged entries; the tooling has to see them) and written in one fixed form: sorted by key,
/// one entry per line, UTF-8 without a byte order mark, LF, and not a character more escaped than JSON demands. Reading the same file and writing it again gives the same bytes
/// (that is what makes <c>import</c> a no-op for a file it wrote and a diff of a translation reviewable).
/// </summary>
public sealed class TranslationFile
{
    private static readonly JsonDocumentOptions Strict = new();
    private static readonly JsonDocumentOptions Tolerant = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly JsonSerializerOptions Escaping = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>False when there was no file at all (a new language).</summary>
    public bool Exists { get; init; }

    public string? Lang { get; init; }

    /// <summary>
    /// True when the file's <c>_lang</c> names <paramref name="language"/> the way the app reads it (<see cref="LanguageTags.TryParse"/>: case, surrounding spaces and "pt_BR" are all fine). A raw string
    /// compare would call "DE" or "pt_br" a file of another language while the app shows it, and would pass a value the app does not understand if it happened to be spelled like the tag.
    /// </summary>
    public static bool NamesLanguage(string? declared, Language language) => LanguageTags.TryParse(declared, out var parsed) && parsed == language;

    public string? SrcVersion { get; init; }

    /// <summary>Every entry in file order, a repeated key included (the app keeps the last one).</summary>
    public IReadOnlyList<FileEntry> Entries { get; init; } = [];

    /// <summary>Faults of the file as a whole (syntax, shape). IsError false means the app still reads it (comments, trailing commas).</summary>
    public IReadOnlyList<(bool IsError, string Message)> Problems { get; init; } = [];

    public static TranslationFile Missing() => new();

    public static TranslationFile Read(string path) => File.Exists(path) ? Parse(File.ReadAllBytes(path)) : Missing();

    public static TranslationFile Parse(byte[] bytes)
    {
        var data = bytes.AsMemory();
        if (data.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            data = data[3..];
        }

        var problems = new List<(bool, string)>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data, Strict);
        }
        catch (JsonException)
        {
            try
            {
                document = JsonDocument.Parse(data, Tolerant);
                problems.Add((false, "the file has comments or trailing commas: the app reads it, the next import writes plain JSON"));
            }
            catch (JsonException e)
            {
                return new TranslationFile { Exists = true, Problems = [(true, "not valid JSON: " + e.Message)] };
            }
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new TranslationFile { Exists = true, Problems = [(true, "the file is not a JSON object")] };
            }

            var lang = root.TryGetProperty("_lang", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
            var version = root.TryGetProperty("_srcVersion", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var entries = new List<FileEntry>();
            if (!root.TryGetProperty("entries", out var table) || table.ValueKind != JsonValueKind.Object)
            {
                problems.Add((true, "the file has no 'entries' object"));
            }
            else
            {
                foreach (var property in table.EnumerateObject())
                {
                    var value = property.Value;
                    var text = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                    var source = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("src", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                    entries.Add(new FileEntry(property.Name, text, source, text is null || source is null));
                }
            }

            return new TranslationFile { Exists = true, Lang = lang, SrcVersion = version, Entries = entries, Problems = problems };
        }
    }

    /// <summary>The entries by key; for a repeated key the last wins, as in the app.</summary>
    public Dictionary<string, FileEntry> Index()
    {
        var index = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
        foreach (var entry in Entries)
        {
            index[entry.Key] = entry;
        }

        return index;
    }

    /// <summary>The text of a file with these entries (the order of the dictionary does not matter; keys are sorted ordinally).</summary>
    public static string Render(string tag, string? srcVersion, IEnumerable<KeyValuePair<string, (string Text, string Source)>> entries)
    {
        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append("  \"_lang\": ").Append(Quote(tag)).Append(",\n");
        if (srcVersion is not null)
        {
            sb.Append("  \"_srcVersion\": ").Append(Quote(srcVersion)).Append(",\n");
        }

        var sorted = entries.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        if (sorted.Length == 0)
        {
            sb.Append("  \"entries\": {}\n");
        }
        else
        {
            sb.Append("  \"entries\": {\n");
            for (var i = 0; i < sorted.Length; i++)
            {
                sb.Append("    ").Append(Quote(sorted[i].Key)).Append(": { \"t\": ").Append(Quote(sorted[i].Value.Text))
                    .Append(", \"src\": ").Append(Quote(sorted[i].Value.Source)).Append(" }").Append(i + 1 < sorted.Length ? ",\n" : "\n");
            }

            sb.Append("  }\n");
        }

        sb.Append("}\n");
        return sb.ToString();
    }

    public static string Quote(string text) => JsonSerializer.Serialize(text, Escaping);

    /// <summary>Writes UTF-8 without a byte order mark, through a temporary file so that a failure leaves the old file whole.</summary>
    public static void WriteAtomic(string path, string text)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, new UTF8Encoding(false).GetBytes(text));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
