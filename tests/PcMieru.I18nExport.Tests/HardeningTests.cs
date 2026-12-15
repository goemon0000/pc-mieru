using System.Text.Json;
using PcMieru.Core;

namespace PcMieru.I18nExport.Tests;

/// <summary>
/// What the Opus review of round 1 found: a lost "|" in a list or a file filter, a plural form that cannot say its count, invisible and control characters, unpaired braces, and the
/// command line's handling of --src-version, _lang, --out, --partial and a huge input. Each test is pinned by a mutation (the check removed makes it red).
/// </summary>
public class HardeningTests
{
    private const string Pipe = "zz.i18ntool.h.pipe";
    private const string PipeEn = "Global: --lang ja|en  display language";
    private const string Filter = "zz.i18ntool.h.filter";
    private const string FilterEn = "JSON (*.json)|*.json|All files (*.*)|*.*";
    private const string Plain = "zz.i18ntool.h.plain";
    private const string Lines = "zz.i18ntool.h.lines";
    private const string Tab = "zz.i18ntool.h.tab";
    private const string Items = "zz.i18ntool.h.items";
    private const string Group = "zz.i18ntool.h.group";
    private const string Colon = "zz.i18ntool.h.colon";

    // Some of these entries break the rules of a good English table on purpose (a plural form with no {count}, a placeholder with a colon): that is what the Problems tests look at.
    private static readonly SourceCatalog Own = new(
    [
        new StringEntry(Pipe, "共通: --lang ja|en  表示言語", PipeEn),
        new StringEntry(Filter, "JSON (*.json)|*.json|すべてのファイル (*.*)|*.*", FilterEn),
        new StringEntry(Plain, "こんにちは", "Hello"),
        new StringEntry(Lines, "一行目\n二行目", "Line one\nLine two"),
        new StringEntry(Tab, "あ\tい", "A\tB"),
        new StringEntry(Items, "{count} 件", "{count} items"),
        new StringEntry(Group + "#one", "ファイル 1 個", "One file"),
        new StringEntry(Group + "#other", "{count} 個のファイル", "{count} files"),
        new StringEntry(Colon, "{x:N0} 件", "{x:N0} items"),
    ]);

    private static IReadOnlyList<Finding> Eval(string key, string text, Language language = Language.De) =>
        EntryCheck.Evaluate(Own, language, key, text, TranslationOverlay.SourceHash(Own.EnglishOf(key) ?? "?"), strict: false);

    private static Finding Only(IReadOnlyList<Finding> findings) => Assert.Single(findings);

    private static (int Exit, string Out, string Err) RunOwn(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = I18nCli.Run(args, output, error, Own);
        return (exit, output.ToString(), error.ToString());
    }

    // ---- M1: "|" -------------------------------------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_pipe_the_english_has_must_stay_and_a_lost_or_extra_one_is_an_error()
    {
        Assert.Empty(Eval(Pipe, "Global: --lang ja|en  Anzeigesprache"));

        var lost = Only(Eval(Pipe, "Global: --lang ja en  Anzeigesprache"));
        Assert.Equal((Severity.Error, "structure"), (lost.Severity, lost.Code));
        var extra = Only(Eval(Pipe, "Global: --lang ja||en  Anzeigesprache"));
        Assert.Equal((Severity.Error, "structure"), (extra.Severity, extra.Code));
    }

    [Fact]
    public void A_file_filter_keeps_its_patterns_and_only_the_descriptions_are_translated()
    {
        Assert.Empty(Eval(Filter, "JSON-Datei (*.json)|*.json|Alle Dateien (*.*)|*.*"));

        var lostPipe = Only(Eval(Filter, "JSON-Datei (*.json) *.json|Alle Dateien (*.*)|*.*"));
        Assert.Equal((Severity.Error, "structure"), (lostPipe.Severity, lostPipe.Code));

        // three pipes as in the English, four parts, but the pattern of the second pair was translated: the dialog would show no file
        var pattern = Only(Eval(Filter, "JSON-Datei (*.json)|*.json|Alle Dateien (*.*)|*.alle"));
        Assert.Equal((Severity.Error, "structure"), (pattern.Severity, pattern.Code));
        Assert.Contains("pattern", pattern.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FilterEn, true)]
    [InlineData("Markdown (*.md)|*.md|All files (*.*)|*.*", true)]
    [InlineData("All|*.*", true)]
    [InlineData(PipeEn, false)]            // the second part is no pattern
    [InlineData("a|b", false)]
    [InlineData("a|*.x|b", false)]         // an odd number of parts
    [InlineData("no pipe at all", false)]
    [InlineData("A|*.x y", false)]         // a pattern has no space
    public void A_file_filter_is_recognised_by_its_shape(string english, bool expected)
    {
        Assert.Equal(expected, EntryCheck.IsFileFilter(english));
    }

    [Fact]
    public void The_pairs_and_the_patterns_of_a_filter_are_judged_separately()
    {
        Assert.Null(EntryCheck.FilterProblem(FilterEn, "X (*.json)|*.json|Y (*.*)|*.*"));
        Assert.NotNull(EntryCheck.FilterProblem(FilterEn, "X (*.json)|*.json|Y"));           // odd number of parts
        Assert.NotNull(EntryCheck.FilterProblem(FilterEn, "X (*.json)|*.js|Y (*.*)|*.*"));   // a changed pattern
    }

    [Fact]
    public void The_real_file_filters_of_the_app_are_recognised_as_filters()
    {
        var filters = SourceCatalog.Discover().Entries.Where(e => e.Key.StartsWith("gui.diag.filter.", StringComparison.Ordinal)).ToArray();
        Assert.True(filters.Length >= 2);
        foreach (var entry in filters)
        {
            Assert.True(EntryCheck.IsFileFilter(entry.En), entry.Key);
            Assert.True(EntryCheck.IsFileFilter(entry.Ja), entry.Key);
        }
    }

    [Fact]
    public void A_pipe_the_english_never_had_and_a_lost_line_break_stay_warnings()
    {
        var added = Only(Eval(Plain, "Hallo|Welt"));
        Assert.Equal((Severity.Warning, "structure"), (added.Severity, added.Code));
        var lostBreak = Only(Eval(Lines, "Zeile eins Zeile zwei"));
        Assert.Equal((Severity.Warning, "structure"), (lostBreak.Severity, lostBreak.Code));
        Assert.Empty(Eval(Lines, "Zeile eins\nZeile zwei"));
    }

    [Fact]
    public void Import_refuses_a_lost_pipe_and_writes_nothing()
    {
        using var dir = new TempDir();
        var bad = RunOwn("import", "de", dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Pipe] = "Global: --lang ja en" } })), "--dir", dir.Path);
        Assert.Equal(1, bad.Exit);
        Assert.Contains($"[structure] de {Pipe}", bad.Out, StringComparison.Ordinal);
        Assert.False(File.Exists(dir.FileOf("de")));

        var good = RunOwn("import", "de", dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Pipe] = "Global: --lang ja|en  Anzeigesprache" } })), "--dir", dir.Path);
        Assert.Equal(0, good.Exit);
        Assert.True(File.Exists(dir.FileOf("de")));
    }

    // ---- M2: a plural form and the count -----------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_russian_one_form_may_say_the_count_when_the_group_has_it_and_may_not_leave_it_out()
    {
        // The English "One file" has no {count}, the group's "other" form has. Russian "one" covers 21 and 101: "{count} файл" is right, "Один файл" is not.
        Assert.Empty(Eval(Group + "#one", "{count} файл", Language.Ru));

        var left = Only(Eval(Group + "#one", "Один файл", Language.Ru));
        Assert.Equal((Severity.Error, "count"), (left.Severity, left.Code));
        Assert.Equal("count", Only(Eval(Group + "#one", "Un fichier", Language.Fr)).Code);

        // German and Spanish "one" mean exactly 1, so they may say "Eine Datei"; a text with a placeholder neither form has is still refused.
        Assert.Empty(Eval(Group + "#one", "Eine Datei", Language.De));
        Assert.Empty(Eval(Group + "#one", "Un archivo", Language.Es));
        Assert.Equal("placeholders", Only(Eval(Group + "#one", "{count} файл {extra}", Language.Ru)).Code);
        Assert.Equal("count", Only(Eval(Group + "#other", "Dateien", Language.De)).Code);
    }

    [Fact]
    public void A_group_whose_other_form_counts_must_have_the_count_in_every_form_of_its_english()
    {
        Assert.Contains(Own.Problems, p => p.Contains(Group + "#one", StringComparison.Ordinal) && p.Contains("{count}", StringComparison.Ordinal));
        Assert.DoesNotContain(Own.Problems, p => p.Contains(Group + "#other", StringComparison.Ordinal));
        Assert.Empty(Fixture.Catalog.Problems);
    }

    // ---- the table rules the tool relies on ----------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_placeholder_name_with_a_colon_is_a_fault_of_the_english_table()
    {
        Assert.Contains(Own.Problems, p => p.Contains(Colon, StringComparison.Ordinal) && p.Contains("{x:N0}", StringComparison.Ordinal) && p.Contains("English", StringComparison.Ordinal));
        Assert.Contains(Own.Problems, p => p.Contains(Colon, StringComparison.Ordinal) && p.Contains("Japanese", StringComparison.Ordinal));
        Assert.DoesNotContain(Own.Problems, p => p.Contains(Items, StringComparison.Ordinal));
    }

    // ---- M3: control characters and invisible direction marks ---------------------------------------------------------------------------------------------------------------

    public static TheoryData<int> Hidden() =>
    [
        0x00, 0x01, 0x08, 0x09, 0x0B, 0x0D, 0x1B, 0x1F,
        0x200E, 0x200F, 0x202A, 0x202B, 0x202C, 0x202D, 0x202E, 0x2066, 0x2067, 0x2068, 0x2069,
    ];

    [Theory]
    [MemberData(nameof(Hidden))]
    public void A_control_character_or_an_invisible_direction_mark_the_english_lacks_is_an_error(int code)
    {
        var finding = Only(Eval(Plain, "Hallo" + (char)code + "Welt"));
        Assert.Equal((Severity.Error, "control"), (finding.Severity, finding.Code));
        Assert.Contains("U+" + code.ToString("X4"), finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_break_and_what_the_english_itself_contains_are_fine()
    {
        Assert.Empty(Eval(Lines, "Zeile eins\nZeile zwei"));
        Assert.Empty(Eval(Tab, "C\tD"));      // the English has a tab
        Assert.Equal("control", Only(Eval(Tab, "C\rD")).Code);
    }

    [Fact]
    public void A_key_with_a_control_character_is_reported_as_such_and_not_as_an_orphan()
    {
        var finding = Only(EntryCheck.Evaluate(Own, Language.De, Plain + (char)0x200E, "Hallo", "x", strict: false));
        Assert.Equal((Severity.Error, "control"), (finding.Severity, finding.Code));
        Assert.Equal("control", Only(EntryCheck.Evaluate(Own, Language.De, "zz.nothing" + (char)9, "Hallo", "x", strict: false)).Code);
        Assert.Equal("orphan", Only(EntryCheck.Evaluate(Own, Language.De, "zz.nothing", "Hallo", "x", strict: false)).Code);
    }

    [Fact]
    public void Import_refuses_a_text_with_a_carriage_return_and_validate_finds_it_in_a_file()
    {
        using var dir = new TempDir();
        var json = JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Plain] = "Hallo\rWelt" } });
        var import = RunOwn("import", "de", dir.Incoming(json), "--dir", dir.Path);
        Assert.Equal(1, import.Exit);
        Assert.Contains($"[control] de {Plain}", import.Out, StringComparison.Ordinal);
        Assert.False(File.Exists(dir.FileOf("de")));

        dir.Write("de", TranslationFile.Render("de", "0.8.0", [KeyValuePair.Create(Plain, ("Hallo\u200EWelt", TranslationOverlay.SourceHash("Hello")))]));
        var validate = RunOwn("validate", "de", "--dir", dir.Path);
        Assert.Equal(1, validate.Exit);
        Assert.Contains($"[control] de {Plain}", validate.Out, StringComparison.Ordinal);
    }

    // ---- unpaired braces ----------------------------------------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("{count} Elemente {")]
    [InlineData("{count}} Elemente")]
    [InlineData("} {count} Elemente")]
    public void Braces_that_do_not_pair_up_are_an_error_although_the_placeholders_are_all_there(string text)
    {
        var finding = Only(Eval(Items, text));
        Assert.Equal((Severity.Error, "structure"), (finding.Severity, finding.Code));
        Assert.Contains("braces", finding.Message, StringComparison.Ordinal);
        Assert.Empty(Eval(Items, "{count} Elemente"));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("{a} and {b}", true)]
    [InlineData("{a", false)]
    [InlineData("a}", false)]
    [InlineData("{{a}}", false)]
    [InlineData("}{", false)]
    public void IsBalanced_pairs_every_open_brace_with_the_next_close(string text, bool expected)
    {
        Assert.Equal(expected, EntryCheck.IsBalanced(text));
    }

    [Fact]
    public void Every_english_text_of_the_real_table_has_balanced_braces()
    {
        // the rule "the translation must be balanced if the English is" would hide an English that is not
        foreach (var entry in SourceCatalog.Discover().Entries)
        {
            Assert.True(EntryCheck.IsBalanced(entry.En), entry.Key);
        }
    }

    // ---- the command line ----------------------------------------------------------------------------------------------------------------------------------------------------------

    private static string Incoming(TempDir dir, string key, string text) =>
        dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [key] = text } }));

    [Fact]
    public void The_src_version_the_caller_gives_wins_and_without_one_the_file_keeps_its_own()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        Assert.Equal("0.8.0", TranslationFile.Read(dir.FileOf("de")).SrcVersion);

        Assert.Equal(0, Fixture.Run("import", "de", Incoming(dir, Fixture.Kill, "{name} beenden"), "--dir", dir.Path).Exit);
        Assert.Equal("0.8.0", TranslationFile.Read(dir.FileOf("de")).SrcVersion);

        Assert.Equal(0, Fixture.Run("import", "de", Incoming(dir, Fixture.Items, "{count} Elemente"), "--dir", dir.Path, "--src-version", "0.9.1").Exit);
        Assert.Equal("0.9.1", TranslationFile.Read(dir.FileOf("de")).SrcVersion);
    }

    [Fact]
    public void A_file_made_for_another_language_is_not_written_into()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("fr", (Fixture.Hello, "Salut")));
        var before = File.ReadAllBytes(dir.FileOf("de"));

        var result = Fixture.Run("import", "de", Incoming(dir, Fixture.Kill, "{name} beenden"), "--dir", dir.Path);
        Assert.Equal(1, result.Exit);
        Assert.Contains("[lang]", result.Out, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("de")));
    }

    [Fact]
    public void Export_will_not_write_over_the_translation_file_of_the_folder()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        var before = File.ReadAllBytes(dir.FileOf("de"));

        var same = Fixture.Run("export", "de", "--dir", dir.Path, "--out", dir.FileOf("de"));
        Assert.Equal(2, same.Exit);
        Assert.Contains("translation file itself", same.Err, StringComparison.Ordinal);
        var spelledDifferently = Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(dir.Path, "sub", "..", "de.json"));
        Assert.Equal(2, spelledDifferently.Exit);
        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("de")));

        var elsewhere = Path.Combine(dir.Path, "work-order.json");
        Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", elsewhere).Exit);
        Assert.Equal(Fixture.Run("export", "de", "--dir", dir.Path).Out, File.ReadAllText(elsewhere));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("empty")]
    public void A_path_that_cannot_exist_is_a_usage_error_and_not_a_crash(string kind)
    {
        using var dir = new TempDir();
        var bad = kind == "null" ? Path.Combine(dir.Path, "a" + (char)0 + "b.json") : string.Empty;
        var result = Fixture.Run("export", "de", "--dir", dir.Path, "--out", bad);
        Assert.Equal(2, result.Exit);
        Assert.Contains("i18n-export:", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Partial_with_nothing_accepted_writes_nothing_and_leaves_an_existing_file_alone()
    {
        using var dir = new TempDir();
        var refused = Incoming(dir, Fixture.Kill, "Beenden");      // loses {name}

        var none = Fixture.Run("import", "de", refused, "--dir", dir.Path, "--partial");
        Assert.Equal(1, none.Exit);
        Assert.Contains("nothing written", none.Out, StringComparison.Ordinal);
        Assert.False(File.Exists(dir.FileOf("de")), "a file with no entries was created");

        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        var before = File.ReadAllBytes(dir.FileOf("de"));
        Assert.Equal(1, Fixture.Run("import", "de", refused, "--dir", dir.Path, "--partial", "--src-version", "9.9.9").Exit);
        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("de")));

        // one accepted among the refused is still written
        var mixed = dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Fixture.Kill] = "Beenden", [Fixture.Items] = "{count} Elemente" } }));
        Assert.Equal(1, Fixture.Run("import", "de", mixed, "--dir", dir.Path, "--partial").Exit);
        Assert.Contains(Fixture.Items, File.ReadAllText(dir.FileOf("de")), StringComparison.Ordinal);
    }

    [Fact]
    public void An_import_file_larger_than_the_app_would_read_is_refused_unread()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "huge.json");
        using (var stream = new FileStream(path, FileMode.CreateNew))
        {
            stream.SetLength(I18nCli.MaxInputBytes + 1);
        }

        var result = Fixture.Run("import", "de", path, "--dir", dir.Path);
        Assert.Equal(2, result.Exit);
        Assert.Contains("16 MB", result.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(dir.FileOf("de")));

        // exactly at the cap is read (and then found not to be JSON, which is another refusal)
        using (var stream = new FileStream(path, FileMode.Open))
        {
            stream.SetLength(I18nCli.MaxInputBytes);
        }

        Assert.DoesNotContain("16 MB", Fixture.Run("import", "de", path, "--dir", dir.Path).Err, StringComparison.Ordinal);
    }
}
