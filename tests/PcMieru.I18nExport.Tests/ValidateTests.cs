using PcMieru.Core;

namespace PcMieru.I18nExport.Tests;

public class ValidateTests
{
    private static (int Exit, string Out) Validate(TempDir dir, string tag, params string[] more)
    {
        var result = Fixture.Run(["validate", tag, "--dir", dir.Path, .. more]);
        return (result.Exit, result.Out);
    }

    [Fact]
    public void A_correct_file_passes_with_no_findings()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de",
            (Fixture.Hello, "Hallo"), (Fixture.Kill, "{name} beenden"), (Fixture.Items, "{count} Elemente"),
            (Fixture.Files + "#one", "{count} Datei"), (Fixture.Files + "#other", "{count} Dateien")));
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(0, exit);
        Assert.DoesNotContain("ERROR", output);
        Assert.DoesNotContain("warn  [", output);
        Assert.Contains("5/5 translated", output);
    }

    [Fact]
    public void A_missing_placeholder_and_an_added_one_are_errors()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Kill, "Beenden"), (Fixture.Items, "{count} Elemente {extra}")));
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(1, exit);
        Assert.Contains($"[placeholders] de {Fixture.Kill}: the placeholders differ from the English: missing {{name}}", output);
        Assert.Contains($"[placeholders] de {Fixture.Items}: the placeholders differ from the English: added {{extra}}", output);

        // A plain text may not drop {count} either.
        dir.Write("de", Fixture.File("de", (Fixture.Items, "Elemente")));
        Assert.Equal(1, Validate(dir, "de").Exit);
    }

    [Fact]
    public void A_plural_form_may_leave_a_placeholder_out_but_never_add_one()
    {
        using var dir = new TempDir();
        // One file, no number: fine in de (its "one" is exactly 1).
        dir.Write("de", Fixture.File("de", (Fixture.Files + "#one", "Eine Datei"), (Fixture.Files + "#other", "{count} Dateien")));
        Assert.Equal(0, Validate(dir, "de").Exit);

        dir.Write("de", Fixture.File("de", (Fixture.Files + "#one", "Eine Datei {name}"), (Fixture.Files + "#other", "{count} Dateien")));
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(1, exit);
        Assert.Contains("added {name}", output);
    }

    [Theory]
    [InlineData("de", "one", true)]
    [InlineData("es", "one", true)]
    [InlineData("fr", "one", false)]
    [InlineData("pt-BR", "one", false)]
    [InlineData("ru", "one", false)]
    [InlineData("ru", "few", false)]
    [InlineData("ru", "many", false)]
    [InlineData("de", "other", false)]
    [InlineData("zh-Hans", "other", false)]
    public void A_form_without_count_is_allowed_only_where_it_means_exactly_one(string tag, string category, bool allowed)
    {
        using var dir = new TempDir();
        var key = Fixture.Files + "#" + category;
        dir.Write(tag, Fixture.File(tag, (key, "Text ohne Zahl")));
        var (exit, output) = Validate(dir, tag);
        if (allowed)
        {
            Assert.Equal(0, exit);
        }
        else
        {
            Assert.Equal(1, exit);
            Assert.Contains($"[count] {tag} {key}", output);
        }
    }

    [Fact]
    public void An_orphan_is_a_warning_and_an_error_with_strict()
    {
        using var dir = new TempDir();
        dir.Write("de", TranslationFile.Render("de", "0.8.0", [KeyValuePair.Create("zz.i18ntool.removed", ("Weg", "0123456789abcdef"))]));
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(0, exit);
        Assert.Contains("[orphan] de zz.i18ntool.removed", output);
        Assert.Equal(1, Validate(dir, "de", "--strict").Exit);

        // "files" is not a key of its own, but it is the group of files#one: its forms are not orphans, and a plural suffix of nothing is.
        dir.Write("de", Fixture.File("de", (Fixture.Files + "#few", "{count} Dateien")));
        Assert.DoesNotContain("orphan", Validate(dir, "de").Out);
        dir.Write("de", TranslationFile.Render("de", "0.8.0", [KeyValuePair.Create("zz.i18ntool.nothing#one", ("x", "0123456789abcdef"))]));
        Assert.Contains("[orphan]", Validate(dir, "de").Out);
    }

    [Fact]
    public void A_stale_entry_is_a_warning_and_an_error_with_strict()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.FileWithSource("de", (Fixture.Hello, "Hallo", TranslationOverlay.SourceHash("Hi there"))));
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(0, exit);
        Assert.Contains($"[stale] de {Fixture.Hello}", output);
        Assert.Contains("0/5 translated", output);
        Assert.Equal(1, Validate(dir, "de", "--strict").Exit);
    }

    [Fact]
    public void Empty_text_is_an_error()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "   ")));
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(1, exit);
        Assert.Contains($"[empty] de {Fixture.Hello}", output);
    }

    [Fact]
    public void Length_and_english_copies_are_warnings_that_do_not_fail()
    {
        using var dir = new TempDir();
        // "Hello" is 5 characters: 22 is more than twice, and not a small label.
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo Hallo Hallo Welt"), (Fixture.Items, "{count} items"), (Fixture.Kill, "Kill {name}")));
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(0, exit);
        Assert.Contains($"[length] de {Fixture.Hello}", output);
        Assert.Contains($"[english-copy] de {Fixture.Items}", output);
        Assert.Contains($"[english-copy] de {Fixture.Kill}", output);

        // At exactly +100% (and for a short label that grows a few letters) there is nothing to say.
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo Hall")));
        Assert.DoesNotContain("[length]", Validate(dir, "de").Out);
    }

    [Fact]
    public void A_lost_pipe_is_an_error_and_a_lost_line_break_a_warning()
    {
        const string nl = "\n";
        var english = "Files|*.txt" + nl + "Second line";
        var own = new SourceCatalog([new StringEntry("zz.i18ntool.struct", "ファイル|*.txt" + nl + "二行目", english)]);
        var hash = TranslationOverlay.SourceHash(english);
        Assert.Empty(EntryCheck.Evaluate(own, Language.De, "zz.i18ntool.struct", "Dateien|*.txt" + nl + "Zweite Zeile", hash, strict: false));

        var lostPipe = Assert.Single(EntryCheck.Evaluate(own, Language.De, "zz.i18ntool.struct", "Dateien *.txt" + nl + "Zweite Zeile", hash, strict: false));
        Assert.Equal((Severity.Error, "structure"), (lostPipe.Severity, lostPipe.Code));
        var lostBreak = Assert.Single(EntryCheck.Evaluate(own, Language.De, "zz.i18ntool.struct", "Dateien|*.txt Zweite Zeile", hash, strict: false));
        Assert.Equal((Severity.Warning, "structure"), (lostBreak.Severity, lostBreak.Code));
    }

    [Fact]
    public void Broken_json_a_wrong_language_and_a_damaged_entry_are_errors()
    {
        using var dir = new TempDir();
        dir.Write("de", "{ \"_lang\": \"de\", \"entries\": { ");
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(1, exit);
        Assert.Contains("[json]", output);

        dir.Write("de", Fixture.File("fr", (Fixture.Hello, "Salut")));
        Assert.Contains("[lang]", Validate(dir, "de").Out);
        Assert.Equal(1, Validate(dir, "de").Exit);

        dir.Write("de", "{ \"_lang\": \"de\", \"entries\": { \"" + Fixture.Hello + "\": { \"t\": \"Hallo\" }, \"" + Fixture.Kill + "\": \"Beenden\" } }");
        var damaged = Validate(dir, "de");
        Assert.Equal(1, damaged.Exit);
        Assert.Contains($"[damaged] de {Fixture.Hello}", damaged.Out);
        Assert.Contains($"[damaged] de {Fixture.Kill}", damaged.Out);
    }

    [Fact]
    public void Comments_and_trailing_commas_are_read_as_the_app_does_with_a_warning()
    {
        using var dir = new TempDir();
        dir.Write("de", "{ // note\n \"_lang\": \"de\", \"entries\": { \"" + Fixture.Hello + "\": { \"t\": \"Hallo\", \"src\": \"" + Fixture.Hash(Fixture.Hello) + "\", }, } }");
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(0, exit);
        Assert.Contains("[json]", output);
        Assert.Contains("1/5 translated", output);
    }

    [Fact]
    public void A_half_translated_plural_group_is_reported_and_complete_makes_missing_an_error()
    {
        using var dir = new TempDir();
        dir.Write("ru", Fixture.File("ru", (Fixture.Files + "#one", "{count} файл"), (Fixture.Files + "#other", "{count} файла")));
        var (exit, output) = Validate(dir, "ru");
        Assert.Equal(0, exit);
        Assert.Contains($"[missing-form] ru {Fixture.Files}#few", output);
        Assert.Contains($"[missing-form] ru {Fixture.Files}#many", output);

        var complete = Validate(dir, "ru", "--complete");
        Assert.Equal(1, complete.Exit);
        Assert.Contains($"[missing] ru {Fixture.Hello}", complete.Out);
    }

    [Fact]
    public void A_form_the_language_does_not_use_is_a_warning()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Files + "#few", "{count} Dateien")));
        var (exit, output) = Validate(dir, "de");
        Assert.Equal(0, exit);
        Assert.Contains("[unused-form]", output);
    }

    [Fact]
    public void Validate_all_reads_every_language_and_a_missing_file_is_just_untranslated()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Kill, "Beenden")));
        var (exit, output, _) = Fixture.Run("validate", "all", "--dir", dir.Path);
        Assert.Equal(1, exit);
        Assert.Contains("de: ", output);
        Assert.Contains("ru: 0/", output);
        Assert.Contains("zh-Hant: 0/", output);
        Assert.Equal(8, output.Split('\n').Count(line => line.Contains(" translated, ")));
    }

    [Fact]
    public void The_shipped_files_pass()
    {
        // The same call a build gate makes: every file in src/PcMieru.Core/Localization/i18n against the real string tables.
        var real = SourceCatalog.Discover();
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.True(I18nCli.Locate() is not null, "the i18n folder was not found from " + Directory.GetCurrentDirectory());
        var exit = I18nCli.Run(["validate", "all"], output, error, real);
        Assert.True(exit == 0, output + error.ToString());
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("ko")]
    [InlineData("es")]
    [InlineData("pt-BR")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("ru")]
    public void A_shipped_file_is_an_empty_skeleton_or_complete(string tag)
    {
        // Strict: a stale entry or a key the English table does not have is an error. Not "complete": the skeleton of a language that is still being drafted must pass.
        var real = SourceCatalog.Discover();
        var folder = I18nCli.Locate();
        Assert.NotNull(folder);
        Assert.True(LanguageTags.TryParse(tag, out var language));
        var report = Validator.Validate(real, language, TranslationFile.Read(Path.Combine(folder, tag + ".json")), strict: true, complete: false);
        Assert.True(report.FileExists);
        Assert.True(report.Errors == 0, string.Join(Environment.NewLine, report.Findings.Where(f => f.Severity == Severity.Error).Take(10)));
        if (report.Entries > 0)
        {
            // A draft is a whole draft: every slot translated and nothing else in the file, so its entry count is the source key count of the language.
            Assert.Equal(report.Total, report.Entries);
            Assert.Equal(report.Total, report.Translated);
        }
    }
}
