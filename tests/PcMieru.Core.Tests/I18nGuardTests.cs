namespace PcMieru.Core.Tests;

/// <summary>
/// One area's ceilings, kept in its own file (I18nCeilings.&lt;Area&gt;.cs) so that the agents of different areas lower their numbers without touching each other's lines.
/// A key is a path under the repo root with forward slashes. A file that is not listed has a ceiling of 0.
/// </summary>
internal sealed record I18nAreaCeilings(
    string Area,
    string[] Projects,
    IReadOnlyDictionary<string, int> Japanese,
    IReadOnlyDictionary<string, int> WindowExits,
    IReadOnlyDictionary<string, int> Diagnostics,
    IReadOnlyDictionary<string, int> Pairs)
{
    public string TableFile => $"tests/PcMieru.Core.Tests/I18nCeilings.{Area}.cs";
}

/// <summary>
/// Source text that the user will read must reach the screen through the resource tables (Strings.Get with a key), not through a literal in code.
/// This guard counts the literals that skip the tables, in four shapes, and holds each count at a ceiling that can only go down.
///   a) Japanese literal outside a StringEntry table                  -> ceiling goal 0
///   b) literal passed straight to a window control (WinForms/WPF/XAML) -> ceiling goal 0
///   c) English diagnostic sentence (3+ words) passed to Value.Unsupported/Failed/..., Refuse, detail:, ...Note =  -> held by the tables until reason codes replace them
///   d) bilingual pair in code (ja literal next to en literal, Ja() methods)                       -> held by the tables; a new pair is red
/// Shaped after RepoGuardTests' short-wait ratchet: more than the ceiling is red, fewer than the ceiling is red too ("lower it"), and one line comment
/// "// i18n-ok: &lt;os-name|protocol|brand|symbol|unit|test-only|model-facing&gt;" excuses a line that must stay as it is.
/// </summary>
public class I18nGuardTests
{
    private static readonly I18nAreaCeilings[] Areas =
    [
        I18nCeilingsCore.Ceilings,
        I18nCeilingsChecks.Ceilings,
        I18nCeilingsCli.Ceilings,
        I18nCeilingsGui.Ceilings,
        I18nCeilingsParty.Ceilings,
        I18nCeilingsUpdate.Ceilings,
        I18nCeilingsEdges.Ceilings,
    ];

    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PcMieru.slnx")))
            {
                dir = dir.Parent;
            }

            Assert.NotNull(dir);
            return dir.FullName;
        }
    }

    private static readonly Lazy<SortedDictionary<string, I18nFileResult>> Scanned = new(() =>
    {
        var found = new SortedDictionary<string, I18nFileResult>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, "src"), "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Root, path).Replace('\\', '/');
            if (I18nGuardScanner.IsScanned(relative))
            {
                found[relative] = I18nGuardScanner.ScanText(relative, File.ReadAllText(path));
            }
        }

        return found;
    });

    /// <summary>"PcMieru.Gui" for src/PcMieru.Gui/Pages/X.cs.</summary>
    private static string ProjectOf(string relative) => relative.Split('/')[1];

    private static I18nAreaCeilings? AreaOf(string relative) => Areas.FirstOrDefault(a => a.Projects.Contains(ProjectOf(relative)));

    // ---------------------------------------------------------------- the ratchets

    private void Ratchet(
        string what,
        string howToFix,
        Func<I18nFileResult, List<I18nHit>> pick,
        Func<I18nAreaCeilings, IReadOnlyDictionary<string, int>> table)
    {
        var problems = new List<string>();
        foreach (var (file, result) in Scanned.Value)
        {
            var count = I18nFileResult.Count(pick(result));
            var area = AreaOf(file);
            if (area is null)
            {
                if (count > 0)
                {
                    problems.Add($"{file}: project {ProjectOf(file)} is in no I18nCeilings.<Area>.cs; add it to the Projects of one area, then list the file in that area's table.");
                }

                continue;
            }

            var allowed = table(area).GetValueOrDefault(file);
            if (count > allowed)
            {
                var where = string.Join(" | ", pick(result).Take(3).Select(h => $"L{h.Line}: {h.Snippet}"));
                problems.Add($"{file}: {count} {what}, at most {allowed} allowed. {howToFix} First: {where}");
            }
            else if (count < allowed)
            {
                problems.Add($"{file}: {count} {what} left, the list says {allowed}. Lower it in {area.TableFile} (remove the line at 0) so it cannot come back.");
            }
        }

        foreach (var area in Areas)
        {
            foreach (var (file, allowed) in table(area).OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!Scanned.Value.ContainsKey(file))
                {
                    problems.Add($"{file}: listed in {area.TableFile} ({allowed}) but there is no such file under src/ any more. Remove the line.");
                }
                else if (!area.Projects.Contains(ProjectOf(file)))
                {
                    problems.Add($"{file}: listed in {area.TableFile}, which holds {string.Join(", ", area.Projects)} only. Move the line to the area of its project.");
                }
            }
        }

        Assert.True(problems.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Japanese_literals_outside_the_string_tables_stay_at_their_ceiling_and_a_fixed_one_comes_off_the_list()
    {
        Ratchet(
            "Japanese literals outside a StringEntry table",
            "Move the text into a StringEntry table and read it with Strings.Get; if it must stay (an OS name to match, a model-facing text, a symbol) put '// i18n-ok: os-name|model-facing|symbol|...' on the line.",
            r => r.Japanese,
            a => a.Japanese);
    }

    [Fact]
    public void Window_controls_take_their_words_from_the_tables_not_from_a_literal()
    {
        Ratchet(
            "literals passed straight to a window control",
            "Use Strings.Get(\"gui...\") (WinForms) or the Party I18n table; a unit or a symbol that no language changes gets '// i18n-ok: unit' (XAML: '<!-- i18n-ok: symbol -->').",
            r => r.Exits,
            a => a.WindowExits);
    }

    [Fact]
    public void English_diagnostic_sentences_stay_at_their_ceiling_until_reason_codes_replace_them()
    {
        Ratchet(
            "English diagnostic sentences (3+ words) in Value.Unsupported/Failed/..., Refuse, detail:, Note =",
            "Give the reader a reason code that a table can translate (Observation MessageKey), or put the sentence in a table; text for a model only gets '// i18n-ok: model-facing'.",
            r => r.Diagnostics,
            a => a.Diagnostics);
    }

    [Fact]
    public void Bilingual_pairs_written_in_code_do_not_grow_and_a_removed_one_comes_off_the_list()
    {
        Ratchet(
            "bilingual pairs in code (ja literal beside en literal, or inside a Ja() method)",
            "Do not write a new pair in code: add the two texts to a StringEntry table. These are the old second mechanism.",
            r => r.Pairs,
            a => a.Pairs);
    }

    // ---------------------------------------------------------------- the marker

    [Fact]
    public void An_i18n_ok_marker_names_a_reason_from_the_list_and_excuses_something()
    {
        var problems = new List<string>();
        foreach (var (file, result) in Scanned.Value)
        {
            problems.AddRange(result.BadMarkers.Select(m => $"{file}:{m}"));
            problems.AddRange(result.StaleMarkers.Select(m => $"{file}:{m}"));
        }

        Assert.True(problems.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_project_under_src_belongs_to_exactly_one_ceiling_area()
    {
        var projects = Directory.GetDirectories(Path.Combine(Root, "src")).Select(d => Path.GetFileName(d)!).ToList();
        var problems = new List<string>();
        foreach (var project in projects)
        {
            var owners = Areas.Count(a => a.Projects.Contains(project));
            if (owners != 1)
            {
                problems.Add($"{project}: in {owners} ceiling areas, expected exactly 1 (tests/PcMieru.Core.Tests/I18nCeilings.*.cs).");
            }
        }

        foreach (var project in Areas.SelectMany(a => a.Projects).Where(p => !projects.Contains(p)))
        {
            problems.Add($"{project}: named by a ceiling area but there is no such folder under src/.");
        }

        Assert.True(problems.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Ceiling_numbers_are_positive()
    {
        var zero = Areas.SelectMany(a => new[] { a.Japanese, a.WindowExits, a.Diagnostics, a.Pairs }.SelectMany(t => t.Where(p => p.Value <= 0).Select(p => $"{p.Key}: {p.Value}")));
        Assert.True(!zero.Any(), "A ceiling of 0 is the default; delete the line: " + string.Join("; ", zero));
    }

    // ---------------------------------------------------------------- pinned shapes: what counts, what does not

    private const string CorePath = "src/PcMieru.Core/Sample.cs";
    private const string GuiPath = "src/PcMieru.Gui/Pages/Sample.cs";

    public static TheoryData<string, string, int> JapaneseShapes => new()
    {
        // counts
        { "plain literal", """const string A = "日本語";""", 1 },
        { "interpolated", """var s = $"{n}個";""", 1 },
        { "verbatim", """var s = @"日本語";""", 1 },
        { "unicode escape", """var s = "\u65e5\u672c";""", 1 },
        { "slashes inside a string are not a comment", """var u = "http://日本語";""", 1 },
        { "fullwidth symbol only", """var s = "（";""", 1 },
        { "kana only", """var s = "あ";""", 1 },
        { "after a char literal of a quote", """var q = '"'; var s = "日本語";""", 1 },
        { "two literals on one line", """var s = "日本" + "語";""", 2 },
        { "a method that merely takes a StringEntry does not hide its body", "void F(StringEntry e)\n{\n    var s = \"日本語\";\n}\n", 1 },
        { "a new List of StringEntry does not hide the next statement", "var l = new List<StringEntry>();\nvar s = \"日本語\";\n", 1 },
        { "invalid marker excuses nothing", """var s = "日本語"; // i18n-ok: nope""", 1 },
        { "multi-line raw literal counts each Japanese line", "var s = \"\"\"\n  ja: 日本語\n  en: text\n  ja2: 説明\n  \"\"\";\n", 2 },
        { "a block comment ends before the code", "/* note */ var s = \"日本語\";", 1 },
        // does not count
        { "line comment", "// 日本語\nvar s = 1;", 0 },
        { "doc comment", "/// <summary>日本語</summary>\nvar s = 1;", 0 },
        { "block comment", "/* 日本語\n   もっと */ var s = 1;", 0 },
        { "trailing comment", """var s = 1; // 日本語""", 0 },
        { "table property", "static IReadOnlyList<StringEntry> Texts { get; } =\n[\n    new(\"a.b\", \"日本\", \"Jp\"),\n    new(\"a.c\", \"二つ\", \"Two\"),\n];\n", 0 },
        { "table expression body", """IReadOnlyList<StringEntry> T => [ new("x.y", "日", "d") ];""", 0 },
        { "table field", "private static readonly StringEntry[] _e =\n[\n    new(\"a.b\", \"日本\", \"Jp\"),\n];\n", 0 },
        { "table method body", "static IEnumerable<StringEntry> Make()\n{\n    yield return new(\"a.b\", \"日本\", \"Jp\");\n}\n", 0 },
        { "table row helper", """static StringEntry Item(string id) => new("c." + id, "日本", "Jp");""", 0 },
        { "throw", """throw new InvalidOperationException("日本語");""", 0 },
        { "log call", """Log.Warn("日本語");""", 0 },
        { "trace call", """Trace.WriteLine("日本語");""", 0 },
        { "attribute", """[Description("日本語")]""", 0 },
        { "marker os-name", """var s = "日本語"; // i18n-ok: os-name""", 0 },
        { "marker model-facing", """var s = "日本語"; // i18n-ok: model-facing""", 0 },
        { "adjacent pair is shape d", """var s = T("終了", "Close");""", 0 },
        { "inside a Ja method is shape d", """static string Ja(int x) => x switch { 1 => "日本語", _ => "" };""", 0 },
        { "english only", """var s = "hello";""", 0 },
        { "reverse ternary is shape d", """var s = en ? "English" : "日本語";""", 0 },
        { "escape does not hide a japanese literal", """var s = "\n日本語";""", 1 },
        { "japanese inside a comment inside a string-like text", "var s = 1; /* \"日本語\" */", 0 },
    };

    [Theory]
    [MemberData(nameof(JapaneseShapes))]
    public void Shape_a_japanese_literal(string name, string code, int expected)
    {
        var result = I18nGuardScanner.ScanText(CorePath, code);
        Assert.True(I18nFileResult.Count(result.Japanese) == expected, $"{name}: expected {expected}, got {I18nFileResult.Count(result.Japanese)}");
    }

    public static TheoryData<string, string, string, int> ExitShapes => new()
    {
        // counts
        { "Text assign", GuiPath, """label.Text = "Save";""", 1 },
        { "initializer", GuiPath, "var b = new Button\n{\n    Text = \"OK\",\n    Name = \"ok\",\n};\n", 1 },
        { "MessageBox", GuiPath, """MessageBox.Show("Done", "x");""", 1 },
        { "Items.Add", GuiPath, """list.Items.Add("All");""", 1 },
        { "Columns.Add", GuiPath, """grid.Columns.Add("Name", 80);""", 1 },
        { "SetToolTip", GuiPath, """tip.SetToolTip(button, "Close");""", 1 },
        { "ToolStripMenuItem", GuiPath, """var m = new ToolStripMenuItem("Copy");""", 1 },
        { "ternary literals", GuiPath, """box.Text = on ? "ON" : "OFF";""", 1 },
        { "interpolated", GuiPath, """box.Text = $"{n} items";""", 1 },
        { "after Strings.Get in the same expression", GuiPath, """box.Text = Strings.Get("gui.a") + " items";""", 1 },
        { "ToolTipText", GuiPath, """row.ToolTipText = "Some words";""", 1 },
        { "HeaderText", GuiPath, """col.HeaderText = "Name";""", 1 },
        { "dialog on several lines", GuiPath, "Dialogs.Confirm(\n    form,\n    theme,\n    \"Delete this?\");\n", 1 },
        { "WPF Content", "src/PcMieru.Party/Win.cs", """button.Content = "Close";""", 1 },
        { "xaml content", "src/PcMieru.Party/Win.xaml", """<Button Content="Close" />""", 1 },
        { "xaml title", "src/PcMieru.Party/Win.xaml", """<Window Title="Parts Life" />""", 1 },
        // does not count
        { "Strings.Get", GuiPath, """label.Text = Strings.Get("gui.x");""", 0 },
        { "Strings.Format with a dictionary", GuiPath, """label.Text = Strings.Format("gui.x", Fmt.Dict(("error", e.Message)));""", 0 },
        { "Items.Add of a key", GuiPath, """list.Items.Add(Strings.Get("gui.y"));""", 0 },
        { "symbol", GuiPath, """b.Text = "✕";""", 0 },
        { "ellipsis", GuiPath, """b.Text = "…";""", 0 },
        { "empty", GuiPath, """b.Text = "";""", 0 },
        { "a variable", GuiPath, """b.Text = name;""", 0 },
        { "key shape", GuiPath, """b.Text = "gui.some.key";""", 0 },
        { "comparison", GuiPath, """if (b.Text == "Save") { }""", 0 },
        { "escape letter is not a word", GuiPath, """b.Text = "\n";""", 0 },
        { "escapes only", GuiPath, """b.Text = "\t\r\n";""", 0 },
        { "compared value inside the expression", GuiPath, """b.Text = mode == "fast" ? Strings.Get("gui.a") : Strings.Get("gui.b");""", 0 },
        { "compared with not-equal", GuiPath, """b.Text = "None" != mode ? Strings.Get("gui.a") : "";""", 0 },
        { "unit with marker", GuiPath, """b.Text = v + " MHz"; // i18n-ok: unit""", 0 },
        { "brand with marker", GuiPath, """b.Text = "PC Mieru"; // i18n-ok: brand""", 0 },
        { "japanese is shape a", GuiPath, """b.Text = "保存";""", 0 },
        { "throw", GuiPath, """throw new InvalidOperationException("Text = \"Save\"");""", 0 },
        { "table", GuiPath, """static IReadOnlyList<StringEntry> T => [ new("x.y", "日", "Save") ];""", 0 },
        { "not a window project", CorePath, """label.Text = "Save";""", 0 },
        { "smoke is not scanned by path", "src/PcMieru.Gui/Smoke/X.cs", """label.Text = "Save";""", 0 },
        { "xaml binding", "src/PcMieru.Party/Win.xaml", """<Button Content="{Binding Name}" />""", 0 },
        { "xaml symbol", "src/PcMieru.Party/Win.xaml", """<Button Content="✕" />""", 0 },
        { "xaml marker", "src/PcMieru.Party/Win.xaml", """<Button Content="EN" /> <!-- i18n-ok: symbol -->""", 0 },
        { "xaml empty", "src/PcMieru.Party/Win.xaml", """<TextBlock Text="" />""", 0 },
    };

    [Theory]
    [MemberData(nameof(ExitShapes))]
    public void Shape_b_window_exit(string name, string path, string code, int expected)
    {
        // Smoke and Measure are skipped before scanning; the test mirrors that.
        var result = I18nGuardScanner.IsScanned(path) ? I18nGuardScanner.ScanText(path, code) : new I18nFileResult();
        Assert.True(I18nFileResult.Count(result.Exits) == expected, $"{name}: expected {expected}, got {I18nFileResult.Count(result.Exits)}");
    }

    public static TheoryData<string, string, int> DiagnosticShapes => new()
    {
        // counts
        { "Value.Unsupported", """return Value.Unsupported<string>(Source, "the driver does not say");""", 1 },
        { "Value.Failed", """return Value.Failed<int>(Source, "the call came back empty");""", 1 },
        { "nested generic", """return Value.Unsupported<IReadOnlyList<string>>(Source, "there is no list here");""", 1 },
        { "Refuse", """return Result.Refuse(Fault.X, "the file is not there");""", 1 },
        { "bare Refuse", """return Refuse(Fault.X, "the file is not there");""", 1 },
        { "named detail", """return new Foo(Code: 1, detail: "something went wrong here");""", 1 },
        { "detail assign", """var r = new Foo { Detail = "something went wrong here" };""", 1 },
        { "Note const", """private const string FormatNote = "the format Windows mixes at";""", 1 },
        { "Note assign", """x.Note = "nothing was read back";""", 1 },
        { "interpolated", """return Result.Refuse(Fault.X, $"no device at {pci}");""", 1 },
        { "literal on the next line", "return Result.Refuse(\n    Fault.X,\n    \"the file is not there\");\n", 1 },
        { "concatenated", """return Result.Refuse(Fault.X, "the file " + name + " is not there");""", 1 },
        { "two sentences claim once each", """var a = Value.Unsupported<string>(S, "no such thing here"); var b = Value.Failed<int>(S, "it did not work");""", 2 },
        // does not count
        { "a reason code", """return Value.Unsupported<string>(Source, "schemaVersion");""", 0 },
        { "two words", """return Value.Failed<int>(Source, "not available");""", 0 },
        { "no literal", """return Result.Refuse(Fault.X, ex.GetType().Name);""", 0 },
        { "key", """return Result.Refuse(Fault.X, Strings.Get("core.some.thing"));""", 0 },
        { "japanese sentence is shape a", """return Result.Refuse(Fault.X, "これは日本語の文です 三語");""", 0 },
        { "throw", """throw new InvalidOperationException("the file is not there at all");""", 0 },
        { "log", """Log.Warn("the file is not there at all");""", 0 },
        { "plain sentence elsewhere", """var s = "the file is not there at all";""", 0 },
        { "table", """static IReadOnlyList<StringEntry> T => [ new("x.y", "日", "the file is not there") ];""", 0 },
        { "marker model-facing", """return Value.Unsupported<string>(Source, "the driver does not say"); // i18n-ok: model-facing""", 0 },
        { "path", """return Result.Refuse(Fault.X, "C:\\Program Files\\Some Company\\x");""", 0 },
        { "Notes plural property is not a note assign", """var a = notes == "the file is not there at all";""", 0 },
    };

    [Theory]
    [MemberData(nameof(DiagnosticShapes))]
    public void Shape_c_english_diagnostic_sentence(string name, string code, int expected)
    {
        var result = I18nGuardScanner.ScanText(CorePath, code);
        Assert.True(I18nFileResult.Count(result.Diagnostics) == expected, $"{name}: expected {expected}, got {I18nFileResult.Count(result.Diagnostics)}");
    }

    public static TheoryData<string, string, int> PairShapes => new()
    {
        // counts
        { "T call", """public static string Close => T("終了", "Close");""", 1 },
        { "ternary", """var s = ja ? "日本語" : "English";""", 1 },
        { "pair split over two lines", "public static string Tip => T(\"日本語の説明\",\n                                   \"English words\");\n", 1 },
        { "pattern then ja then en", """Add("SaveVersion", "保存の版", "Save version");""", 1 },
        { "tuple", """("Cpu", "処理装置", "Processor"),""", 1 },
        { "one line in a Ja method", "public static string Ja(int r) => r switch\n{\n    1 => \"日本語\",\n    _ => \"その他\",\n};\n", 2 },
        { "three pairs on one line", """var a = T("あ", "A") + T("い", "B") + T("う", "C");""", 3 },
        { "reverse ternary", """var s = en ? "English" : "日本語";""", 1 },
        { "reverse ternary beside a forward pair", """var a = en ? "One" : "一"; var b = T("二", "Two");""", 2 },
        { "forward ternary is counted once", """var s = ja ? "日本語" : "English"; var t = 1;""", 1 },
        // does not count
        { "two english", """var s = T("Close", "Quit");""", 0 },
        { "two japanese", """var s = T("終了", "閉じる");""", 0 },
        { "english first", """var s = T("Close", "終了");""", 0 },
        { "reverse with japanese on both sides of the colon", """var s = en ? "日本" : "語";""", 0 },
        { "key then ja", """Add("SaveVersion", "保存の版");""", 0 },
        { "table row", """static IReadOnlyList<StringEntry> T => [ new("x.y", "日", "d") ];""", 0 },
        { "throw", """throw new Exception(T("終了", "Close"));""", 0 },
        { "marker", """var s = T("終了", "Close"); // i18n-ok: os-name""", 0 },
        { "separated by code", """var s = F("終了") + G("Close");""", 0 },
    };

    [Theory]
    [MemberData(nameof(PairShapes))]
    public void Shape_d_bilingual_pair(string name, string code, int expected)
    {
        var result = I18nGuardScanner.ScanText(CorePath, code);
        Assert.True(I18nFileResult.Count(result.Pairs) == expected, $"{name}: expected {expected}, got {I18nFileResult.Count(result.Pairs)}");
    }

    public static TheoryData<string, string, int, int> MarkerShapes => new()
    {
        { "every word of the list is fine", """var a = "日"; // i18n-ok: os-name""", 0, 0 },
        { "protocol", """var a = "日"; // i18n-ok: protocol""", 0, 0 },
        { "brand", """var a = "日"; // i18n-ok: brand""", 0, 0 },
        { "symbol", """var a = "日"; // i18n-ok: symbol""", 0, 0 },
        { "unit", """var a = "日"; // i18n-ok: unit""", 0, 0 },
        { "test-only", """var a = "日"; // i18n-ok: test-only""", 0, 0 },
        { "model-facing", """var a = "日"; // i18n-ok: model-facing""", 0, 0 },
        { "empty reason", """var a = "日"; // i18n-ok:""", 1, 0 },
        { "word outside the list", """var a = "日"; // i18n-ok: because""", 1, 0 },
        { "word that only starts like one", """var a = "日"; // i18n-ok: os-names""", 1, 0 },
        { "no colon", """var a = "日"; // i18n-ok os-name""", 1, 0 },
        { "capitalised", """var a = "日"; // i18n-ok: OS-name""", 1, 0 },
        { "marker with nothing to excuse", """var a = 1; // i18n-ok: unit""", 0, 1 },
        { "marker in a string is not a marker", """var a = "i18n-ok: nope";""", 0, 0 },
        { "marker on another line does not reach", "// i18n-ok: unit\nvar a = \"日\";", 0, 1 },
    };

    [Theory]
    [MemberData(nameof(MarkerShapes))]
    public void The_marker_vocabulary_is_enforced(string name, string code, int bad, int stale)
    {
        var result = I18nGuardScanner.ScanText(CorePath, code);
        Assert.True(result.BadMarkers.Count == bad && result.StaleMarkers.Count == stale,
            $"{name}: expected {bad} bad and {stale} stale, got {result.BadMarkers.Count} and {result.StaleMarkers.Count}");
    }
}
