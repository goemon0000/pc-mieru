using System.Text.Json;
using PcMieru.Core;

namespace PcMieru.I18nExport.Tests;

/// <summary>
/// What the Opus review of the translation tooling left over before the 0.9.0 translations start: an export that must not land on a translation (M1, L5), invisible characters (M2),
/// the way <c>_lang</c> is compared (L1), the option values of the command line help (L2), the guard on the English plural keys (A1), the English a form is hashed against (A2) and
/// the key that is never exported (A5). Each test is pinned by a mutation (the check removed makes it red).
/// </summary>
public class ReviewRound2Tests
{
    private const string Plain = "zz.i18ntool.r2.plain";
    private const string Globals = "zz.i18ntool.r2.globals";
    private const string GlobalsEn = "Global: --lang ja|en  display language   -h/--help  help";

    private static readonly SourceCatalog Own = new(
    [
        new StringEntry(Plain, "こんにちは", "Hello"),
        new StringEntry(Globals, "共通: --lang ja|en  表示言語   -h/--help  ヘルプ", GlobalsEn),
    ]);

    private static IReadOnlyList<Finding> Eval(string key, string text, Language language = Language.De) =>
        EntryCheck.Evaluate(Own, language, key, text, TranslationOverlay.SourceHash(Own.EnglishOf(key) ?? "?"), strict: false);

    // ---- M1: --out must not land on a translation --------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Export_will_not_write_over_the_translation_file_of_another_language_in_the_folder()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        dir.Write("fr", Fixture.File("fr", (Fixture.Hello, "Bonjour")));
        var before = File.ReadAllBytes(dir.FileOf("fr"));

        foreach (var target in new[] { dir.FileOf("fr"), Path.Combine(dir.Path, "sub", "..", "FR.JSON"), Path.Combine(dir.Path, "pt-BR.json") })
        {
            var result = Fixture.Run("export", "de", "--dir", dir.Path, "--out", target);
            Assert.Equal(2, result.Exit);
            Assert.Contains("another language", result.Err, StringComparison.Ordinal);
            Assert.Contains("別の言語", result.Err, StringComparison.Ordinal);
        }

        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("fr")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "pt-BR.json")));
    }

    [Fact]
    public void Export_will_not_write_over_any_existing_file_that_holds_translations_but_may_replace_its_own_earlier_output()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        var elsewhere = Path.Combine(Path.GetTempPath(), "pcm-i18n-r2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(elsewhere);
        try
        {
            // a translation file kept outside the folder, and an answer waiting to be imported ({ "entries": { key: text } })
            var kept = Path.Combine(elsewhere, "fr-copy.json");
            File.WriteAllText(kept, Fixture.File("fr", (Fixture.Hello, "Bonjour")));
            var answer = Path.Combine(elsewhere, "answer.json");
            File.WriteAllText(answer, "{ \"entries\": { \"" + Fixture.Hello + "\": \"Hallo\" } }");
            foreach (var path in new[] { kept, answer })
            {
                var before = File.ReadAllBytes(path);
                var result = Fixture.Run("export", "de", "--dir", dir.Path, "--out", path);
                Assert.Equal(2, result.Exit);
                Assert.Contains("entries", result.Err, StringComparison.Ordinal);
                Assert.Equal(before, File.ReadAllBytes(path));
            }

            // the work order has "entries" as a list: running the export again over its own output is fine, and so is a file that is not JSON at all
            var order = Path.Combine(elsewhere, "todo.json");
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", order).Exit);
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", order).Exit);
            var notes = Path.Combine(elsewhere, "notes.json");
            File.WriteAllText(notes, "not json at all");
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", notes).Exit);
            Assert.Equal(Fixture.Run("export", "de", "--dir", dir.Path).Out, File.ReadAllText(notes));

            // a <tag>.json OUTSIDE the i18n folder that is no translation is not the folder's file
            var outside = Path.Combine(elsewhere, "fr.json");
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", outside).Exit);
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    // ---- L5: reserved device names ------------------------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("NUL")]
    [InlineData("con")]
    [InlineData("COM1")]
    [InlineData("lpt3.json")]
    [InlineData("Aux.txt")]
    public void A_reserved_windows_device_name_is_refused_as_an_output_with_a_clear_message(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDir();
        var result = Fixture.Run("export", "de", "--dir", dir.Path, "--out", name);
        Assert.Equal(2, result.Exit);
        Assert.Contains("reserved Windows device name", result.Err, StringComparison.Ordinal);
        Assert.Contains("予約済み", result.Err, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.Out);

        // a name that only starts like one is a file name
        Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(dir.Path, "console.json")).Exit);
        Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(dir.Path, "com10.json")).Exit);
    }

    // ---- M2: invisible characters -------------------------------------------------------------------------------------------------------------------------------------------

    public static TheoryData<int> MoreHidden() =>
    [
        0x061C, 0x007F, 0x0080, 0x0085, 0x008D, 0x009F, 0x2028, 0x2029, 0xFEFF,
    ];

    [Theory]
    [MemberData(nameof(MoreHidden))]
    public void An_arabic_letter_mark_del_a_c1_control_a_line_separator_and_a_byte_order_mark_are_errors(int code)
    {
        var finding = Assert.Single(Eval(Plain, "Hallo" + (char)code + "Welt"));
        Assert.Equal((Severity.Error, "control"), (finding.Severity, finding.Code));
        Assert.Contains("U+" + code.ToString("X4"), finding.Message, StringComparison.Ordinal);
        Assert.True(EntryCheck.IsHidden((char)code));
    }

    [Theory]
    [InlineData(0x200D)]   // zero width joiner
    [InlineData(0x200C)]   // zero width non-joiner
    [InlineData(0x00A0)]   // no-break space
    [InlineData(0x3000)]   // ideographic space
    [InlineData(0x00AD)]   // soft hyphen
    [InlineData(0x0020)]
    [InlineData(0x00A1)]   // the first character after the C1 block
    public void The_joiners_and_the_visible_spaces_stay_allowed(int code)
    {
        Assert.Empty(Eval(Plain, "Hallo" + (char)code + "Welt"));
        Assert.False(EntryCheck.IsHidden((char)code));
    }

    [Fact]
    public void A_hidden_character_the_english_itself_has_is_still_allowed_and_one_in_a_key_is_an_error()
    {
        var catalog = new SourceCatalog([new StringEntry("zz.i18ntool.r2.bom", "あ", "A" + (char)0xFEFF + "B")]);
        var english = "A" + (char)0xFEFF + "B";
        Assert.Empty(EntryCheck.Evaluate(catalog, Language.De, "zz.i18ntool.r2.bom", "C" + (char)0xFEFF + "D", TranslationOverlay.SourceHash(english), strict: false));
        Assert.Equal("control", Assert.Single(EntryCheck.Evaluate(Own, Language.De, Plain + (char)0x061C, "Hallo", "x", strict: false)).Code);
    }

    // ---- L1: _lang is compared the way the app reads it ----------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("de", "DE")]
    [InlineData("de", " de ")]
    [InlineData("pt-BR", "pt_br")]
    [InlineData("zh-Hans", "ZH-HANS")]
    public void A_lang_the_app_reads_as_this_language_is_not_a_finding(string tag, string written)
    {
        using var dir = new TempDir();
        var content = Fixture.File(tag, (Fixture.Hello, "Hallo")).Replace("\"_lang\": \"" + tag + "\"", "\"_lang\": \"" + written + "\"", StringComparison.Ordinal);
        Assert.Contains("\"" + written + "\"", content, StringComparison.Ordinal);
        dir.Write(tag, content);

        var validate = Fixture.Run("validate", tag, "--dir", dir.Path);
        Assert.DoesNotContain("[lang]", validate.Out, StringComparison.Ordinal);

        // and the import writes into it (the app shows this file, so it is the file of this language)
        var incoming = dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Fixture.Kill] = "{name} beenden" } }));
        var import = Fixture.Run("import", tag, incoming, "--dir", dir.Path);
        Assert.DoesNotContain("[lang]", import.Out, StringComparison.Ordinal);
        Assert.Equal(0, import.Exit);
        Assert.Contains("\"_lang\": \"" + tag + "\"", dir.Read(tag), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("")]
    [InlineData("german")]
    public void A_lang_the_app_reads_as_another_language_or_not_at_all_is_an_error(string written)
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")).Replace("\"_lang\": \"de\"", "\"_lang\": \"" + written + "\"", StringComparison.Ordinal));
        var validate = Fixture.Run("validate", "de", "--dir", dir.Path);
        Assert.Equal(1, validate.Exit);
        Assert.Contains("[lang] de", validate.Out, StringComparison.Ordinal);

        var before = File.ReadAllBytes(dir.FileOf("de"));
        var import = Fixture.Run("import", "de", dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Fixture.Kill] = "{name} beenden" } })), "--dir", dir.Path);
        Assert.Equal(1, import.Exit);
        Assert.Contains("[lang]", import.Out, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("de")));
    }

    // ---- L2: the values an option takes ------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_translation_may_not_change_the_values_the_help_lists_for_an_option()
    {
        Assert.Empty(Eval(Globals, "Global: --lang ja|en  Anzeigesprache   -h/--help  Hilfe"));

        foreach (var changed in new[] { "Global: --lang de|fr  Anzeigesprache   -h/--help  Hilfe", "Global: --lang ja | en  Anzeigesprache   -h/--help  Hilfe", "Global: --Sprache ja|en  Anzeigesprache   -h/--help  Hilfe" })
        {
            var finding = Assert.Single(Eval(Globals, changed));
            Assert.Equal((Severity.Error, "literal"), (finding.Severity, finding.Code));
            Assert.Contains("--lang ja|en", finding.Message, StringComparison.Ordinal);
        }

        // one more value is a changed list too (caught by the '|' count of the structure rule before the literal is looked at)
        var more = Assert.Single(Eval(Globals, "Global: --lang ja|en|de  Anzeigesprache   -h/--help  Hilfe"));
        Assert.Equal((Severity.Error, "structure"), (more.Severity, more.Code));

        // it is an error at import and at validate, not only a function of the tool
        using var dir = new TempDir();
        var bad = new StringWriter();
        var exit = I18nCli.Run(["import", "de", dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Globals] = "Global: --lang de|fr  Anzeigesprache   -h/--help  Hilfe" } })), "--dir", dir.Path], bad, new StringWriter(), Own);
        Assert.Equal(1, exit);
        Assert.Contains($"[literal] de {Globals}", bad.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(dir.FileOf("de")));

        dir.Write("de", TranslationFile.Render("de", "0.8.0", [KeyValuePair.Create(Globals, ("Global: --lang de|fr  Anzeigesprache   -h/--help  Hilfe", TranslationOverlay.SourceHash(GlobalsEn)))]));
        var validate = new StringWriter();
        Assert.Equal(1, I18nCli.Run(["validate", "de", "--dir", dir.Path], validate, new StringWriter(), Own));
        Assert.Contains($"[literal] de {Globals}", validate.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Global: --lang ja|en  display", "--lang ja|en")]
    [InlineData("Use --theme system|light|dark or --lang=ja|en.", "--theme system|light|dark,--lang=ja|en")]
    [InlineData("--dry-run and --yes", "")]                          // an option with no list of values is not a literal (option names are covered by the guide)
    [InlineData("Choose a|b", "")]
    [InlineData("JSON (*.json)|*.json|All|*.*", "")]               // a file filter has its own rule
    public void The_protected_pieces_are_an_option_followed_by_its_list_of_values(string english, string expected)
    {
        Assert.Equal(expected.Length == 0 ? [] : expected.Split(','), EntryCheck.ProtectedLiterals(english));
    }

    [Fact]
    public void The_real_command_line_help_is_covered_and_a_changed_value_list_is_refused()
    {
        var real = SourceCatalog.Discover();
        var english = real.EnglishOf("cli.help.globals")!;
        Assert.Contains("--lang ja|en", EntryCheck.ProtectedLiterals(english));

        var changed = english.Replace("--lang ja|en", "--lang de|fr", StringComparison.Ordinal);
        var finding = Assert.Single(EntryCheck.Evaluate(real, Language.De, "cli.help.globals", changed, TranslationOverlay.SourceHash(english), strict: false), f => f.Severity == Severity.Error);
        Assert.Equal("literal", finding.Code);
        Assert.DoesNotContain(EntryCheck.Evaluate(real, Language.De, "cli.help.globals", english.Replace("display language", "Anzeigesprache", StringComparison.Ordinal), TranslationOverlay.SourceHash(english), strict: false),
            f => f.Severity == Severity.Error);
    }

    // ---- A1: the English plural keys must carry {count} by that very name ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("{n} files")]
    [InlineData("{count:N0} files")]
    [InlineData("{ count } files")]
    [InlineData("{Count} files")]
    public void A_plural_form_whose_english_counts_under_another_name_is_a_fault_of_the_table_and_validate_says_so(string other)
    {
        var key = "zz.i18ntool.r2.a1." + (other.GetHashCode() & 0xFFFF).ToString("X4");
        var catalog = new SourceCatalog(
        [
            new StringEntry(key + "#one", "1", "{count} file"),
            new StringEntry(key + "#other", "多", other),
        ]);
        Assert.Contains(catalog.Problems, p => p.Contains(key + "#other", StringComparison.Ordinal) && p.Contains("{count}", StringComparison.Ordinal));

        using var dir = new TempDir();
        dir.Write("de", TranslationFile.Render("de", "0.8.0", []));
        var output = new StringWriter();
        Assert.Equal(1, I18nCli.Run(["validate", "de", "--dir", dir.Path], output, new StringWriter(), catalog));
        Assert.Contains("[source]", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_colon_in_a_placeholder_name_is_a_fault_of_the_table_in_a_plain_key_and_in_a_plural_form()
    {
        var plain = new SourceCatalog([new StringEntry("zz.i18ntool.r2.a1.colon", "{x:N0}", "{x:N0} items")]);
        Assert.Contains(plain.Problems, p => p.Contains("':'", StringComparison.Ordinal));
        var form = new SourceCatalog([new StringEntry("zz.i18ntool.r2.a1.colon2#other", "多", "{count:N0} items")]);
        Assert.Equal(2, form.Problems.Count);      // no {count} by that name, and the colon
    }

    [Fact]
    public void Every_plural_form_of_the_real_english_table_says_count_and_no_placeholder_name_has_a_colon()
    {
        var real = SourceCatalog.Discover();
        foreach (var entry in real.Entries)
        {
            foreach (var name in Strings.Placeholders(entry.En).Concat(Strings.Placeholders(entry.Ja)))
            {
                Assert.DoesNotContain(':', name);
            }

            if (entry.Key.Contains('#', StringComparison.Ordinal))
            {
                Assert.Contains("count", Strings.Placeholders(entry.En));
            }
        }
    }

    // ---- A2: the English a form is hashed against: own form, then #other, then the bare key -------------------------------------------------------------------------------------

    [Fact]
    public void The_export_gives_each_slot_the_english_the_app_hashes_it_against_in_the_order_own_other_bare()
    {
        const string withOther = "zz.i18ntool.r2.a2.other";
        const string bareOnly = "zz.i18ntool.r2.a2.bare";
        var catalog = new SourceCatalog(
        [
            new StringEntry(withOther + "#one", "1 件", "{count} thing"),
            new StringEntry(withOther + "#other", "多件", "{count} things"),
            new StringEntry(bareOnly, "件", "{count} items here"),
            new StringEntry(bareOnly + "#one", "1 件", "{count} item here"),
        ]);
        using var dir = new TempDir();
        var output = new StringWriter();
        Assert.Equal(0, I18nCli.Run(["export", "ru", "--dir", dir.Path], output, new StringWriter(), catalog));
        using var json = Fixture.Parse(output.ToString());

        foreach (var entry in json.RootElement.GetProperty("entries").EnumerateArray())
        {
            var key = entry.GetProperty("key").GetString()!;
            var group = key.Contains('#', StringComparison.Ordinal) ? key[..key.LastIndexOf('#')] : key;
            var english = Strings.EnglishOfForm(group, key)!;
            Assert.Equal(english, entry.GetProperty("en").GetString());
            Assert.Equal(TranslationOverlay.SourceHash(english), entry.GetProperty("src").GetString());
        }

        Assert.Equal("{count} thing", Fixture.EntryOf(json, withOther + "#one").GetProperty("en").GetString());
        Assert.Equal("{count} things", Fixture.EntryOf(json, withOther + "#few").GetProperty("en").GetString());      // no own English: that of #other
        Assert.Equal("{count} items here", Fixture.EntryOf(json, bareOnly + "#few").GetProperty("en").GetString());    // no #other either: the bare key
        Assert.Equal("{count} item here", Fixture.EntryOf(json, bareOnly + "#one").GetProperty("en").GetString());
        Assert.Equal("件", Fixture.EntryOf(json, bareOnly + "#few").GetProperty("ja").GetString());
        Assert.Equal("多件", Fixture.EntryOf(json, withOther + "#many").GetProperty("ja").GetString());
    }

    // ---- A5: core.lang.notavailable is never a slot ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_refusal_text_of_an_unavailable_language_is_not_exported_in_any_language_and_a_translation_of_it_is_an_error()
    {
        var notAvailable = Strings.All.Single(e => e.Key == "core.lang.notavailable");
        var catalog = new SourceCatalog([notAvailable, new StringEntry(Plain, "こんにちは", "Hello")]);
        foreach (var language in PluralPlan.TranslationLanguages)
        {
            Assert.Equal([Plain], catalog.Slots(language).Select(s => s.Key));
            var output = new StringWriter();
            var error = new StringWriter();
            using var dir = new TempDir();
            var exit = I18nCli.Run(["export", LanguageTags.ToTag(language), "--dir", dir.Path], output, error, catalog);
            Assert.True(exit == 0, LanguageTags.ToTag(language) + ": " + error);
            Assert.DoesNotContain("core.lang.notavailable", output.ToString(), StringComparison.Ordinal);
        }

        var finding = Assert.Single(EntryCheck.Evaluate(catalog, Language.De, "core.lang.notavailable", "x", "y", strict: false));
        Assert.Equal((Severity.Error, "excluded"), (finding.Severity, finding.Code));
    }
}
