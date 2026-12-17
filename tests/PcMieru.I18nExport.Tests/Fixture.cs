using System.Text;
using System.Text.Json;
using PcMieru.Core;

namespace PcMieru.I18nExport.Tests;

/// <summary>A small English table of our own (keys under "zz.i18ntool." so they cannot meet a real key in the process-wide table) and the helpers every test uses.</summary>
internal static class Fixture
{
    public const string Hello = "zz.i18ntool.hello";
    public const string Kill = "zz.i18ntool.kill";
    public const string Items = "zz.i18ntool.items";
    public const string Files = "zz.i18ntool.files";

    public static readonly SourceCatalog Catalog = new(
    [
        new StringEntry(Hello, "こんにちは", "Hello"),
        new StringEntry(Kill, "{name} を終了", "Kill {name}"),
        new StringEntry(Items, "{count} 件", "{count} items"),
        new StringEntry(Files + "#one", "{count} 個のファイル", "{count} file"),
        new StringEntry(Files + "#other", "{count} 個のファイル", "{count} files"),
    ]);

    /// <summary>The English a key is hashed against (what the tool must use), written out here so that a test does not rely on the tool's own lookup.</summary>
    public static string English(string key) => key switch
    {
        Hello => "Hello",
        Kill => "Kill {name}",
        Items => "{count} items",
        Files + "#one" => "{count} file",
        _ when key.StartsWith(Files + "#", StringComparison.Ordinal) => "{count} files",
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    public static string Hash(string key) => TranslationOverlay.SourceHash(English(key));

    /// <summary>A translation file as the tool writes it, with <c>src</c> computed from <see cref="English"/> unless the pair gives its own.</summary>
    public static string File(string tag, params (string Key, string Text)[] entries) =>
        TranslationFile.Render(tag, "0.8.0", entries.Select(e => KeyValuePair.Create(e.Key, (e.Text, Hash(e.Key)))));

    public static string FileWithSource(string tag, params (string Key, string Text, string Source)[] entries) =>
        TranslationFile.Render(tag, "0.8.0", entries.Select(e => KeyValuePair.Create(e.Key, (e.Text, e.Source))));

    public static (int Exit, string Out, string Err) Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = I18nCli.Run(args, output, error, Catalog);
        return (exit, output.ToString(), error.ToString());
    }

    public static JsonDocument Parse(string json) => JsonDocument.Parse(json);

    public static JsonElement EntryOf(JsonDocument export, string key) =>
        export.RootElement.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("key").GetString() == key);
}

/// <summary>A folder of translation files, deleted afterwards.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pcm-i18n-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string FileOf(string tag) => System.IO.Path.Combine(Path, tag + ".json");

    public void Write(string tag, string content) => System.IO.File.WriteAllBytes(FileOf(tag), new UTF8Encoding(false).GetBytes(content));

    public string Read(string tag) => System.IO.File.ReadAllText(FileOf(tag), Encoding.UTF8);

    public string Incoming(string json)
    {
        var file = System.IO.Path.Combine(Path, "incoming-" + Guid.NewGuid().ToString("N") + ".txt");
        System.IO.File.WriteAllText(file, json, new UTF8Encoding(false));
        return file;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A scanner holding a file for a moment: the folder is in the temp folder, the next cleanup gets it.
        }
        catch (UnauthorizedAccessException)
        {
            // The same, when the hold shows as "access denied" (a file just made read-only, or being deleted): not a failure of the test.
        }
    }
}
