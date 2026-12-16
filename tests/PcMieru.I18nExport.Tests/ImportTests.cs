using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PcMieru.Core;

namespace PcMieru.I18nExport.Tests;

public class ImportTests
{
    /// <summary>What an AI translator would send back: the export, with a translation (the English in guillemets, so that it is never the English itself and keeps its placeholders) on each entry.</summary>
    private static string Translated(string export, Func<string, string>? text = null)
    {
        var root = JsonNode.Parse(export)!.AsObject();
        foreach (var entry in root["entries"]!.AsArray())
        {
            var obj = entry!.AsObject();
            obj["t"] = (text ?? (en => "«" + en + "»"))(obj["en"]!.GetValue<string>());
        }

        return root.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static (int Exit, string Out) Import(TempDir dir, string tag, string json, params string[] more)
    {
        var result = Fixture.Run(["import", tag, dir.Incoming(json), "--dir", dir.Path, .. more]);
        return (result.Exit, result.Out + result.Err);
    }

    [Fact]
    public void Export_Import_Validate_Round_Trip_Leaves_The_File_Unchanged_On_A_Second_Import()
    {
        using var dir = new TempDir();
        var export = Fixture.Run("export", "ru", "--dir", dir.Path).Out;
        var received = Translated(export);

        var first = Import(dir, "ru", received);
        Assert.Equal(0, first.Exit);
        Assert.Contains("ru: 7 written, 0 refused.", first.Out);
        var bytes = File.ReadAllBytes(dir.FileOf("ru"));

        // Importing the same answer again changes nothing, byte for byte.
        Assert.Equal(0, Import(dir, "ru", received).Exit);
        Assert.Equal(bytes, File.ReadAllBytes(dir.FileOf("ru")));

        // The file is in the one canonical form: reading it and writing it back is the identity.
        var text = Encoding.UTF8.GetString(bytes);
        Assert.False(text.StartsWith('﻿'));
        Assert.DoesNotContain('\r', text);
        var parsed = TranslationFile.Parse(bytes);
        Assert.Equal(text, TranslationFile.Render("ru", parsed.SrcVersion, parsed.Entries.Select(e => KeyValuePair.Create(e.Key, (e.Text!, e.Source!)))));

        // validate is clean, and the export now says everything is translated, with what was sent.
        var validated = Fixture.Run("validate", "ru", "--dir", dir.Path, "--strict", "--complete");
        Assert.Equal(0, validated.Exit);
        Assert.DoesNotContain("warn  [", validated.Out);
        Assert.Contains("7/7 translated", validated.Out);
        using var after = Fixture.Parse(Fixture.Run("export", "ru", "--dir", dir.Path).Out);
        foreach (var entry in after.RootElement.GetProperty("entries").EnumerateArray())
        {
            Assert.Equal("translated", entry.GetProperty("status").GetString());
            Assert.Equal("«" + entry.GetProperty("en").GetString() + "»", entry.GetProperty("existing").GetProperty("t").GetString());
            Assert.Equal(entry.GetProperty("src").GetString(), entry.GetProperty("existing").GetProperty("src").GetString());
        }

        // And the app shows it: the overlay the app uses accepts every entry (none is stale or refused).
        var overlay = TranslationOverlay.FromDirectory(dir.Path);
        Assert.Equal("«Hello»", Strings.Get(Fixture.Hello, Language.Ru, overlay));
        Assert.Equal("«Kill {name}»", Strings.Get(Fixture.Kill, Language.Ru, overlay));
        Assert.Empty(overlay.Diagnostics);
    }

    [Fact]
    public void Import_Records_The_Current_English_Not_The_Hash_The_Export_Carried()
    {
        using var dir = new TempDir();
        // The translator answers for an older wording: its src is not the hash of the English now.
        var json = """{"entries":[{"key":"zz.i18ntool.hello","t":"Hallo","src":"deadbeefdeadbeef"}]}""";
        var (exit, output) = Import(dir, "de", json);
        Assert.Equal(0, exit);
        Assert.Contains("[english-changed] de zz.i18ntool.hello", output);

        var entry = TranslationFile.Read(dir.FileOf("de")).Index()[Fixture.Hello];
        Assert.Equal(Fixture.Hash(Fixture.Hello), entry.Source);
        Assert.NotEqual("deadbeefdeadbeef", entry.Source);
        Assert.Equal("Hallo", Strings.Get(Fixture.Hello, Language.De, TranslationOverlay.FromDirectory(dir.Path)));
    }

    [Fact]
    public void One_refused_entry_stops_the_whole_import_unless_partial()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        var before = File.ReadAllBytes(dir.FileOf("de"));
        var json = """
            {"entries":[{"key":"zz.i18ntool.kill","t":"Beenden"},
                        {"key":"zz.i18ntool.items","t":"{count} Elemente"},
                        {"key":"zz.i18ntool.gone","t":"Weg"},
                        {"key":"zz.i18ntool.hello","t":""}]}
            """;
        var (exit, output) = Import(dir, "de", json);
        Assert.Equal(1, exit);
        Assert.Contains("[placeholders] de zz.i18ntool.kill", output);
        Assert.Contains("[orphan] de zz.i18ntool.gone", output);
        Assert.Contains("[empty] de zz.i18ntool.hello", output);
        Assert.Contains("nothing written", output);
        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("de")));

        var partial = Import(dir, "de", json, "--partial");
        Assert.Equal(1, partial.Exit);
        Assert.Contains("1 written, 3 refused", partial.Out);
        var file = TranslationFile.Read(dir.FileOf("de")).Index();
        Assert.Equal("{count} Elemente", file[Fixture.Items].Text);
        Assert.Equal("Hallo", file[Fixture.Hello].Text);
        Assert.False(file.ContainsKey(Fixture.Kill));
    }

    [Fact]
    public void The_file_is_written_with_its_keys_in_ordinal_order_whatever_order_they_came_in()
    {
        using var dir = new TempDir();
        var (exit, _) = Import(dir, "de", """{"zz.i18ntool.items":"{count} Elemente","zz.i18ntool.kill":"{name} beenden","zz.i18ntool.hello":"Hallo","zz.i18ntool.files#other":"{count} Dateien","zz.i18ntool.files#one":"{count} Datei"}""");
        Assert.Equal(0, exit);
        using var written = Fixture.Parse(File.ReadAllText(dir.FileOf("de")));
        var keys = written.RootElement.GetProperty("entries").EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(5, keys.Length);
        Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
    }

    [Fact]
    public void Dry_run_changes_nothing()
    {
        using var dir = new TempDir();
        var (exit, output) = Import(dir, "de", """{"zz.i18ntool.hello":"Hallo"}""", "--dry-run");
        Assert.Equal(0, exit);
        Assert.Contains("dry run", output);
        Assert.False(File.Exists(dir.FileOf("de")));
    }

    [Fact]
    public void The_not_available_message_is_never_imported()
    {
        using var dir = new TempDir();
        var (exit, output) = Import(dir, "de", """{"core.lang.notavailable":"Nicht verfügbar"}""");
        Assert.Equal(1, exit);
        Assert.Contains("[excluded]", output);
        Assert.False(File.Exists(dir.FileOf("de")));
    }

    [Fact]
    public void Import_Keeps_The_Entries_It_Was_Not_Given_Even_Stale_Ones_And_Takes_Three_Shapes()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.FileWithSource("de", (Fixture.Hello, "Hallo", "0123456789abcdef"), (Fixture.Kill, "{name} beenden", Fixture.Hash(Fixture.Kill))));
        Assert.Equal(0, Import(dir, "de", """{"zz.i18ntool.items":"{count} Elemente"}""").Exit);
        Assert.Equal(0, Import(dir, "de", """{"entries":{"zz.i18ntool.files#one":{"t":"{count} Datei"}}}""").Exit);
        Assert.Equal(0, Import(dir, "de", """[{"key":"zz.i18ntool.files#other","text":"{count} Dateien"}]""").Exit);

        var file = TranslationFile.Read(dir.FileOf("de")).Index();
        Assert.Equal(5, file.Count);
        Assert.Equal("0123456789abcdef", file[Fixture.Hello].Source);
        Assert.Equal("{count} Datei", file[Fixture.Files + "#one"].Text);
        Assert.Equal("{count} Dateien", file[Fixture.Files + "#other"].Text);
        Assert.Equal(Fixture.Hash(Fixture.Files + "#other"), file[Fixture.Files + "#other"].Source);
    }

    [Fact]
    public void Unreadable_input_is_exit_2_and_an_unreadable_target_is_not_overwritten()
    {
        using var dir = new TempDir();
        Assert.Equal(2, Import(dir, "de", "{ not json").Exit);
        Assert.Equal(2, Fixture.Run("import", "de", Path.Combine(dir.Path, "missing.json"), "--dir", dir.Path).Exit);
        Assert.Equal(2, Fixture.Run("import", "de", "x", "--dir", Path.Combine(dir.Path, "no-such-folder")).Exit);

        dir.Write("de", "{ \"entries\": { ");
        var broken = File.ReadAllBytes(dir.FileOf("de"));
        Assert.Equal(1, Import(dir, "de", """{"zz.i18ntool.hello":"Hallo"}""").Exit);
        Assert.Equal(broken, File.ReadAllBytes(dir.FileOf("de")));
    }

    [Fact]
    public void An_import_file_that_is_not_valid_utf8_is_refused_by_name_and_nothing_is_written()
    {
        using var dir = new TempDir();
        var good = Translated(Fixture.Run("export", "de", "--dir", dir.Path).Out);
        // one stray byte (0xFF is never UTF-8) inside a translation: a lenient reader would turn it into U+FFFD and import it
        var bytes = new UTF8Encoding(false).GetBytes(good.Replace("«Hello»", "«Hel_lo»", StringComparison.Ordinal));
        var at = Array.IndexOf(bytes, (byte)'_');
        Assert.True(at > 0);
        bytes[at] = 0xFF;
        var file = Path.Combine(dir.Path, "latin1.json");
        File.WriteAllBytes(file, bytes);

        var result = Fixture.Run("import", "de", file, "--dir", dir.Path);
        Assert.Equal(2, result.Exit);
        Assert.Equal(string.Empty, result.Out);
        var line = Assert.Single(result.Err.TrimEnd().Split('\n'));
        Assert.Contains(file, line, StringComparison.Ordinal);
        Assert.Contains("not valid UTF-8", line, StringComparison.Ordinal);
        Assert.False(File.Exists(dir.FileOf("de")));

        // the same bytes without the stray one are fine, with or without a byte order mark
        File.WriteAllBytes(file, [.. new UTF8Encoding(true).GetPreamble(), .. new UTF8Encoding(false).GetBytes(good)]);
        Assert.Equal(0, Fixture.Run("import", "de", file, "--dir", dir.Path).Exit);
    }

    [Fact]
    public void An_import_file_with_a_utf16_byte_order_mark_is_refused_and_the_target_is_unchanged()
    {
        using var dir = new TempDir();
        var good = Translated(Fixture.Run("export", "de", "--dir", dir.Path).Out);
        Assert.Equal(0, Fixture.Run("import", "de", WriteUtf8(dir, good), "--dir", dir.Path).Exit);
        var before = File.ReadAllBytes(dir.FileOf("de"));

        // ReadAllText would honour the mark and decode this; a different answer than the one on disk shows whether it was imported
        var file = Path.Combine(dir.Path, "utf16.json");
        File.WriteAllBytes(file, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(good.Replace("«Hello»", "«Hallo»", StringComparison.Ordinal))]);

        var result = Fixture.Run("import", "de", file, "--dir", dir.Path);
        Assert.Equal(2, result.Exit);
        Assert.Equal(string.Empty, result.Out);
        var line = Assert.Single(result.Err.TrimEnd().Split('\n'));
        Assert.Contains("not valid UTF-8", line, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("de")));
    }

    private static string WriteUtf8(TempDir dir, string text)
    {
        var path = Path.Combine(dir.Path, "utf8.json");
        File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text));
        return path;
    }
}

public class PluralBehaviourTests
{
    private static string[] RussianForms => ["one", "few", "many", "other"];

    private static void ImportRussian(TempDir dir, params string[] categories)
    {
        var items = categories.Select(c => $"{{\"key\":\"{Fixture.Files}#{c}\",\"t\":\"{{count}} файл:{c}\"}}");
        var json = "{\"entries\":[" + string.Join(",", items) + "]}";
        var result = Fixture.Run("import", "ru", dir.Incoming(json), "--dir", dir.Path);
        Assert.True(result.Exit == 0, result.Out + result.Err);
    }

    [Theory]
    [InlineData(1, "one")]
    [InlineData(21, "one")]
    [InlineData(101, "one")]
    [InlineData(2, "few")]
    [InlineData(3, "few")]
    [InlineData(4, "few")]
    [InlineData(22, "few")]
    [InlineData(24, "few")]
    [InlineData(5, "many")]
    [InlineData(11, "many")]
    [InlineData(12, "many")]
    [InlineData(14, "many")]
    [InlineData(20, "many")]
    [InlineData(25, "many")]
    [InlineData(0, "many")]
    public void Russian_forms_written_through_import_are_the_ones_the_app_picks_for_the_count(int count, string category)
    {
        using var dir = new TempDir();
        ImportRussian(dir, RussianForms);
        var overlay = TranslationOverlay.FromDirectory(dir.Path);
        Assert.Equal("{count} файл:" + category, Strings.GetPlural(Fixture.Files, count, Language.Ru, overlay));
        Assert.Empty(overlay.Diagnostics);
    }

    [Fact]
    public void A_fraction_takes_the_other_form_in_russian()
    {
        using var dir = new TempDir();
        ImportRussian(dir, RussianForms);
        Assert.Equal("{count} файл:other", Strings.GetPlural(Fixture.Files, 1.5m, Language.Ru, TranslationOverlay.FromDirectory(dir.Path)));
    }

    [Fact]
    public void Without_a_few_form_two_and_twenty_two_fall_back_and_validate_says_so()
    {
        using var dir = new TempDir();
        ImportRussian(dir, "one", "many", "other");
        var overlay = TranslationOverlay.FromDirectory(dir.Path);
        Assert.Equal("{count} файл:other", Strings.GetPlural(Fixture.Files, 2, Language.Ru, overlay));
        Assert.Equal("{count} файл:other", Strings.GetPlural(Fixture.Files, 22, Language.Ru, overlay));
        Assert.Equal("{count} файл:many", Strings.GetPlural(Fixture.Files, 5, Language.Ru, overlay));

        var validated = Fixture.Run("validate", "ru", "--dir", dir.Path);
        Assert.Contains($"[missing-form] ru {Fixture.Files}#few", validated.Out);
    }

    [Fact]
    public void The_few_and_many_forms_are_slots_only_for_languages_that_have_them()
    {
        Assert.Equal(["one", "few", "many", "other"], PluralPlan.Required(Language.Ru).Select(PluralPlan.Name).ToArray());
        Assert.Equal(["one", "other"], PluralPlan.Required(Language.De).Select(PluralPlan.Name).ToArray());
        Assert.Equal(["one", "other"], PluralPlan.Required(Language.Fr).Select(PluralPlan.Name).ToArray());
        Assert.Equal(["one", "many", "other"], PluralPlan.Used(Language.Es).Select(PluralPlan.Name).ToArray());
        Assert.Equal(["other"], PluralPlan.Required(Language.ZhHans).Select(PluralPlan.Name).ToArray());
        Assert.Equal(["other"], PluralPlan.Required(Language.Ko).Select(PluralPlan.Name).ToArray());
    }
}
