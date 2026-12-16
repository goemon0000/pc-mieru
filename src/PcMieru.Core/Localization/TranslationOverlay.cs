using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PcMieru.Core;

/// <summary>
/// The translations of the languages that are not written into the C# table (everything except Ja and En), read from one UTF-8 JSON file per language:
/// <code>
/// { "_lang": "de", "_srcVersion": "0.8.0",
///   "entries": { "gui.proc.kill": { "t": "Beenden", "src": "9f1c2a40b7d3e611" },
///                "gui.proc.ended#one": { "t": "{count} Prozess beendet", "src": "..." } } }
/// </code>
/// <c>t</c> is the translation; <c>src</c> is <see cref="SourceHash"/> of the English text it was made from. A translation is used only while the English still hashes to <c>src</c>, so when a
/// developer rewords the English the old translation drops out (the screen shows English) instead of showing a text that says something else. <c>key#one</c>-style entries are the plural forms
/// (<see cref="PluralRules"/>); their <c>src</c> hashes the English that <see cref="Strings.EnglishOfForm"/> gives, in this order: (1) the English of the form's own key (<c>key#few</c>), else (2) the English of
/// <c>key#other</c>, else (3) the English of the bare key (<c>key</c>). The plural lookup of the app (<see cref="Strings.GetPlural(string, decimal, Language?)"/>) and the translation tooling (tools/i18n-export:
/// the strings an export hands to a translator, the hash it records, and what validate and import compare against) all call that one function, so the hash a translator is given is the hash the app checks.
/// Reading is lazy (a language is read the first time it is asked for) and cannot throw: a missing file, broken JSON, a file made for another language or a damaged entry is dropped, the
/// caller gets English, and the reason is kept in <see cref="Diagnostics"/>. The shipped files are embedded resources named <c>PcMieru.Core.i18n.&lt;tag&gt;.json</c>.
/// </summary>
public sealed class TranslationOverlay
{
    /// <summary>The cap on one file (a language is about 250 KB); a larger file is treated as broken rather than read into memory.</summary>
    private const int MaxFileBytes = 16 * 1024 * 1024;

    private const int MaxDiagnostics = 200;

    private readonly Func<Language, Stream?> _open;
    private readonly ConcurrentDictionary<Language, Lazy<Dictionary<string, Entry>>> _files = new();
    // The key includes whether the caller asked for a plural form: a plain key and a form are judged by different rules (a form may leave a placeholder out), so the answer for one is not the answer for the other.
    private readonly ConcurrentDictionary<(Language, string, bool), (string English, string? Result)> _resolved = new();
    private readonly List<string> _diagnostics = [];
    private readonly HashSet<string> _diagnosticSet = new(StringComparer.Ordinal);

    private readonly record struct Entry(string Text, string Source);

    /// <param name="open">Gives the translation file of a language (the caller disposes nothing; the stream is read once and disposed here), or null when there is none.</param>
    public TranslationOverlay(Func<Language, Stream?> open)
    {
        _open = open;
    }

    /// <summary>The overlay <see cref="Strings"/> uses: the files embedded in this assembly.</summary>
    public static TranslationOverlay Default { get; } = new(OpenEmbedded);

    /// <summary>An overlay over a folder of <c>&lt;tag&gt;.json</c> files (tests, and tooling that checks a translation before it is embedded).</summary>
    public static TranslationOverlay FromDirectory(string directory) => new(language =>
    {
        var tag = LanguageTags.TagOrNull(language);
        var path = tag is null ? null : Path.Combine(directory, tag + ".json");
        return path is not null && File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
    });

    /// <summary>The embedded resource name of a language's file, or null for a number that is not a <see cref="Language"/>.</summary>
    public static string? ResourceName(Language language) => LanguageTags.TagOrNull(language) is { } tag ? "PcMieru.Core.i18n." + tag + ".json" : null;

    private static Stream? OpenEmbedded(Language language) =>
        ResourceName(language) is { } name ? typeof(TranslationOverlay).Assembly.GetManifestResourceStream(name) : null;

    /// <summary>
    /// The hash a translation records as <c>src</c>: the first 8 bytes of SHA-256 of the English text in UTF-8, as 16 lower-case hex digits. Long enough that two different texts do not
    /// collide by accident (the translation tooling is the only writer), short enough to read in a diff.
    /// </summary>
    public static string SourceHash(string english) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(english)), 0, 8).ToLowerInvariant();

    /// <summary>Problems met while reading the files, oldest first, at most 200, each once. Empty when everything read was fine (an empty stub file is fine).</summary>
    public IReadOnlyList<string> Diagnostics
    {
        get
        {
            lock (_diagnostics)
            {
                return _diagnostics.ToArray();
            }
        }
    }

    /// <summary>How many usable-looking entries the file of a language holds (not checked against the English yet). 0 for a missing or broken file. Reads the file if it was not read.</summary>
    public int EntryCount(Language language) => Entries(language).Count;

    /// <summary>
    /// The translation of a key, or false when the caller should show English: no file, no entry, an entry whose <c>src</c> is not the hash of <paramref name="english"/> (stale), or a
    /// translation that lost or invented a placeholder. A plural variant (<paramref name="isVariant"/>, a <c>#</c> key) may leave a placeholder out, never add one; it may leave {count} out ("one process") only
    /// where its form means the number 1 alone (<see cref="PluralRules.IsExactlyOne"/>), otherwise the text would be shown for numbers it does not describe.
    /// <paramref name="english"/> is the English of <see cref="Strings.EnglishOfForm"/> (own form, else <c>#other</c>, else the bare key). The answer is remembered per (language, key, isVariant): a plain ask and a plural ask of the same key are judged by different rules and never share an answer.
    /// </summary>
    public bool TryGet(Language language, string key, string english, bool isVariant, out string text)
    {
        text = string.Empty;
        if (!Entries(language).TryGetValue(key, out var entry))
        {
            return false;
        }

        // Cached per (language, key, isVariant): a registered English text never changes, so the hash is not recomputed on every Get. A caller that asks again with another English text gets a fresh answer.
        var slot = (language, key, isVariant);
        var cached = _resolved.GetOrAdd(slot, _ => (english, Resolve(language, key, entry, english, isVariant)));
        if (!string.Equals(cached.English, english, StringComparison.Ordinal))
        {
            cached = (english, Resolve(language, key, entry, english, isVariant));
            _resolved[slot] = cached;
        }

        text = cached.Result ?? string.Empty;
        return cached.Result is not null;
    }

    private string? Resolve(Language language, string key, Entry entry, string english, bool isVariant)
    {
        switch (Check(language, key, english, entry.Text, entry.Source, isVariant))
        {
            case TranslationProblem.Stale:
                Note($"{Tag(language)}: '{key}' was translated from an older English text; English is shown until it is translated again.");
                return null;
            case TranslationProblem.CountLeftOut:
                Note($"{Tag(language)}: '{key}' leaves out {{count}} but this form is also used for other numbers; English is shown.");
                return null;
            case TranslationProblem.PlaceholdersDiffer:
                Note($"{Tag(language)}: '{key}' does not use the same placeholders as the English; English is shown.");
                return null;
            default:
                return entry.Text;
        }
    }

    /// <summary>
    /// The one judgement of "may this translation be shown": the runtime (<see cref="TryGet"/>) and the translation tooling (tools/i18n-export validate and import) both call it, so they cannot disagree.
    /// <paramref name="source"/> is the <c>src</c> the file records for <paramref name="text"/>; <paramref name="english"/> is the English it must still hash to.
    /// </summary>
    public static TranslationProblem Check(Language language, string key, string english, string text, string source, bool isVariant)
    {
        if (!string.Equals(source, SourceHash(english), StringComparison.Ordinal))
        {
            return TranslationProblem.Stale;
        }

        var wanted = new HashSet<string>(Strings.Placeholders(english), StringComparer.Ordinal);
        if (isVariant && PluralRules.OfFormKey(key) is not null)
        {
            // A form of a group that counts is judged against the whole group: if the group's "other" English has {count}, every form may carry it and every form that stands for more than the
            // number 1 must (the English of the one form may say "one file" while the Russian one, which is also used for 21, has to say "{count} файл").
            var other = Strings.EnglishOfForm(key[..key.LastIndexOf('#')], key[..key.LastIndexOf('#')] + "#other");
            if (other is not null)
            {
                wanted.UnionWith(Strings.Placeholders(other));
            }
        }

        var found = Strings.Placeholders(text);
        var same = isVariant ? found.All(wanted.Contains) : wanted.Count == found.Count && wanted.All(found.Contains);
        if (same && isVariant && wanted.Contains("count") && !found.Contains("count")
            && !PluralRules.IsExactlyOne(language, PluralRules.OfFormKey(key) ?? PluralCategory.Other))
        {
            return TranslationProblem.CountLeftOut;
        }

        return same ? TranslationProblem.None : TranslationProblem.PlaceholdersDiffer;
    }

    private Dictionary<string, Entry> Entries(Language language) => _files.GetOrAdd(language, l => new Lazy<Dictionary<string, Entry>>(() => Load(l))).Value;

    private static string Tag(Language language) => LanguageTags.TagOrNull(language) ?? ((int)language).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private Dictionary<string, Entry> Load(Language language)
    {
        var table = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var tag = Tag(language);
        if (language is Language.Ja or Language.En or Language.Qps || LanguageTags.TagOrNull(language) is null)
        {
            return table;
        }

        try
        {
            using var stream = _open(language);
            if (stream is null)
            {
                Note($"{tag}: no translation file.");
                return table;
            }

            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > MaxFileBytes)
                {
                    Note($"{tag}: the translation file is larger than {MaxFileBytes / (1024 * 1024)} MB; ignored.");
                    return table;
                }

                buffer.Write(chunk, 0, read);
            }

            var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
            // A UTF-8 byte order mark (what PowerShell and some editors put first) is not JSON; skip it.
            var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
            if (bytes.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            {
                bytes = bytes[3..];
            }

            using var document = JsonDocument.Parse(bytes, options);
            Fill(language, tag, document.RootElement, table);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException or ThreadAbortException))
        {
            // Any other failure of the opener or the reader (a file system or a stream of any kind) is the same story: a Lazy would keep the exception and throw it at every Get.
            table.Clear();
            Note($"{tag}: the translation file is not valid ({e.GetType().Name}); English is shown.");
        }

        return table;
    }

    private void Fill(Language language, string tag, JsonElement root, Dictionary<string, Entry> table)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            Note($"{tag}: the translation file is not a JSON object; English is shown.");
            return;
        }

        if (root.TryGetProperty("_lang", out var lang) && lang.ValueKind == JsonValueKind.String
            && !(LanguageTags.TryParse(lang.GetString(), out var declared) && declared == language))
        {
            Note($"{tag}: the translation file says it is for '{lang.GetString()}'; ignored.");
            return;
        }

        if (!root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Object)
        {
            Note($"{tag}: the translation file has no 'entries' object; English is shown.");
            return;
        }

        var damaged = 0;
        foreach (var property in entries.EnumerateObject())
        {
            var value = property.Value;
            if (value.ValueKind == JsonValueKind.Object
                && value.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } text
                && value.TryGetProperty("src", out var src) && src.ValueKind == JsonValueKind.String && src.GetString() is { Length: > 0 } hash)
            {
                table[property.Name] = new Entry(text, hash);
            }
            else
            {
                damaged++;
            }
        }

        if (damaged > 0)
        {
            Note($"{tag}: {damaged} entries lack a text or a source hash and were skipped.");
        }
    }

    private void Note(string message)
    {
        lock (_diagnostics)
        {
            if (_diagnostics.Count < MaxDiagnostics && _diagnosticSet.Add(message))
            {
                _diagnostics.Add(message);
            }
        }
    }
}

/// <summary>Why a translation may not be shown (<see cref="TranslationOverlay.Check"/>).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(PcMieru.Wire.CamelCaseEnumConverter<TranslationProblem>))]
public enum TranslationProblem
{
    None = 0,

    /// <summary>The English changed since the translation was made (its <c>src</c> no longer hashes the English).</summary>
    Stale = 1,

    /// <summary>It lost a placeholder the English has, or (a plural form) added one the English does not have.</summary>
    PlaceholdersDiffer = 2,

    /// <summary>A plural form for more than the number 1 leaves out {count}.</summary>
    CountLeftOut = 3,
}
