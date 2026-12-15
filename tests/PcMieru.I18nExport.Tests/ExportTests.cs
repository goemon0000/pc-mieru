using System.Text;
using System.Text.Json;
using PcMieru.Core;

namespace PcMieru.I18nExport.Tests;

public class ExportTests
{
    [Fact]
    public void Export_Gives_English_Japanese_Placeholders_And_The_Hash_Of_The_Current_English()
    {
        using var dir = new TempDir();
        var (exit, output, _) = Fixture.Run("export", "de", "--dir", dir.Path);
        Assert.Equal(0, exit);

        using var json = Fixture.Parse(output);
        Assert.Equal("de", json.RootElement.GetProperty("lang").GetString());
        var kill = Fixture.EntryOf(json, Fixture.Kill);
        Assert.Equal("Kill {name}", kill.GetProperty("en").GetString());
        Assert.Equal("{name} を終了", kill.GetProperty("ja").GetString());
        Assert.Equal(["name"], kill.GetProperty("placeholders").EnumerateArray().Select(p => p.GetString()!).ToArray());
        Assert.False(kill.GetProperty("plural").GetBoolean());
        Assert.Equal("missing", kill.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, kill.GetProperty("existing").ValueKind);
        Assert.Equal(TranslationOverlay.SourceHash("Kill {name}"), kill.GetProperty("src").GetString());
    }

    [Fact]
    public void A_plural_group_is_exported_with_one_slot_per_category_of_the_language()
    {
        using var dir = new TempDir();
        using var ru = Fixture.Parse(Fixture.Run("export", "ru", "--dir", dir.Path).Out);
        using var de = Fixture.Parse(Fixture.Run("export", "de", "--dir", dir.Path).Out);
        using var zh = Fixture.Parse(Fixture.Run("export", "zh-Hans", "--dir", dir.Path).Out);

        string[] Forms(JsonDocument d) => d.RootElement.GetProperty("entries").EnumerateArray()
            .Select(e => e.GetProperty("key").GetString()!).Where(k => k.StartsWith(Fixture.Files + "#", StringComparison.Ordinal)).ToArray();

        Assert.Equal(["zz.i18ntool.files#few", "zz.i18ntool.files#many", "zz.i18ntool.files#one", "zz.i18ntool.files#other"], Forms(ru));
        Assert.Equal(["zz.i18ntool.files#one", "zz.i18ntool.files#other"], Forms(de));
        Assert.Equal(["zz.i18ntool.files#other"], Forms(zh));

        var few = Fixture.EntryOf(ru, Fixture.Files + "#few");
        Assert.True(few.GetProperty("plural").GetBoolean());
        Assert.Equal("few", few.GetProperty("category").GetString());
        Assert.Equal(["one", "few", "many", "other"], few.GetProperty("categories").EnumerateArray().Select(c => c.GetString()!).ToArray());

        // A form with no English of its own is made from "other" and hashed against that, exactly as the app looks it up.
        Assert.Equal("{count} files", few.GetProperty("en").GetString());
        Assert.Equal("other", few.GetProperty("englishFrom").GetString());
        Assert.Equal(TranslationOverlay.SourceHash("{count} files"), few.GetProperty("src").GetString());
        Assert.Equal("{count} file", Fixture.EntryOf(ru, Fixture.Files + "#one").GetProperty("en").GetString());
        Assert.Equal("own", Fixture.EntryOf(ru, Fixture.Files + "#one").GetProperty("englishFrom").GetString());
    }

    [Fact]
    public void Export_Shows_The_Existing_Translation_And_Whether_It_Is_Stale()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.FileWithSource("de",
            (Fixture.Hello, "Hallo", Fixture.Hash(Fixture.Hello)),
            (Fixture.Kill, "Beende {name}", "0123456789abcdef")));
        using var json = Fixture.Parse(Fixture.Run("export", "de", "--dir", dir.Path).Out);

        var hello = Fixture.EntryOf(json, Fixture.Hello);
        Assert.Equal("translated", hello.GetProperty("status").GetString());
        Assert.Equal("Hallo", hello.GetProperty("existing").GetProperty("t").GetString());
        Assert.False(hello.GetProperty("stale").GetBoolean());

        var kill = Fixture.EntryOf(json, Fixture.Kill);
        Assert.Equal("stale", kill.GetProperty("status").GetString());
        Assert.True(kill.GetProperty("stale").GetBoolean());
        Assert.Equal("Beende {name}", kill.GetProperty("existing").GetProperty("t").GetString());
        Assert.Equal(Fixture.Hash(Fixture.Kill), kill.GetProperty("src").GetString());

        // --todo leaves out what is done.
        using var todo = Fixture.Parse(Fixture.Run("export", "de", "--todo", "--dir", dir.Path).Out);
        var keys = todo.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("key").GetString()).ToArray();
        Assert.DoesNotContain(Fixture.Hello, keys);
        Assert.Contains(Fixture.Kill, keys);
    }

    [Fact]
    public void The_refusal_of_an_unknown_language_is_exit_2()
    {
        using var dir = new TempDir();
        Assert.Equal(2, Fixture.Run("export", "ja", "--dir", dir.Path).Exit);
        Assert.Equal(2, Fixture.Run("export", "qps-ploc", "--dir", dir.Path).Exit);
        Assert.Equal(2, Fixture.Run("export", "klingon", "--dir", dir.Path).Exit);
        Assert.Equal(2, Fixture.Run("frobnicate").Exit);
        Assert.Equal(2, Fixture.Run().Exit);
    }

    [Fact]
    public void The_real_tables_are_exported_without_core_lang_notavailable()
    {
        var real = SourceCatalog.Discover();
        Assert.True(real.IsRegistered("core.lang.notavailable"), "the key the tool excludes is gone from the table: update SourceCatalog.Excluded");
        foreach (var language in PluralPlan.TranslationLanguages)
        {
            var keys = real.Slots(language).Select(s => s.Key).ToArray();
            Assert.DoesNotContain("core.lang.notavailable", keys);
            Assert.Equal(keys.Length, keys.Distinct().Count());
        }

        // One export through the command line, over the real tables.
        var output = new StringWriter();
        using var dir = new TempDir();
        Assert.Equal(0, I18nCli.Run(["export", "fr", "--dir", dir.Path], output, new StringWriter(), real));
        using var json = Fixture.Parse(output.ToString());
        var exported = json.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("key").GetString()!).ToArray();
        Assert.DoesNotContain("core.lang.notavailable", exported);
        Assert.True(exported.Length > 2000, "only " + exported.Length + " keys: a string table was not found");
        foreach (var prefix in new[] { "core.", "cli.", "gui.", "report.", "mgmt.", "collection.", "hw.", "obs." })
        {
            Assert.Contains(exported, k => k.StartsWith(prefix, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Every_exported_hash_is_the_sha256_of_the_english_the_table_holds_for_that_key()
    {
        // The expectation is worked out here, from the raw entries and with System.Security.Cryptography, not with the tool's or the app's own lookup: the form's own English, else the "#other" one, else the plain key.
        var real = SourceCatalog.Discover();
        var table = real.Entries.ToDictionary(e => e.Key, e => e.En, StringComparer.Ordinal);
        using var dir = new TempDir();
        var output = new StringWriter();
        Assert.Equal(0, I18nCli.Run(["export", "de", "--dir", dir.Path], output, new StringWriter(), real));
        using var json = Fixture.Parse(output.ToString());
        var seen = 0;
        foreach (var entry in json.RootElement.GetProperty("entries").EnumerateArray())
        {
            var key = entry.GetProperty("key").GetString()!;
            var hash = key.LastIndexOf('#');
            var group = hash < 0 ? key : key[..hash];
            var english = table.TryGetValue(key, out var own) ? own
                : table.TryGetValue(group + "#other", out var other) ? other
                : table[group];
            var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(english)))[..16].ToLowerInvariant();
            Assert.Equal(expected, entry.GetProperty("src").GetString());
            Assert.Equal(english, entry.GetProperty("en").GetString());
            Assert.Equal(Strings.Placeholders(english), entry.GetProperty("placeholders").EnumerateArray().Select(p => p.GetString()!).ToArray());
            seen++;
        }

        Assert.True(seen > 2000);
    }

    [Fact]
    public void A_plural_form_without_its_own_english_is_hashed_against_the_other_form_with_an_independent_expectation()
    {
        // zz.i18ntool.files#few has no English of its own: its hash is that of "{count} files" (the #other text), written out here as a literal digest computed with Python hashlib.
        using var dir = new TempDir();
        using var json = Fixture.Parse(Fixture.Run("export", "ru", "--dir", dir.Path).Out);
        Assert.Equal("{count} files", Fixture.EntryOf(json, Fixture.Files + "#few").GetProperty("en").GetString());
        Assert.Equal("63352fdc2cd6bbbf", Fixture.EntryOf(json, Fixture.Files + "#few").GetProperty("src").GetString());
        Assert.Equal("0358ab760b8ddcd6", Fixture.EntryOf(json, Fixture.Files + "#one").GetProperty("src").GetString());
    }
}
