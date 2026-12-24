namespace PcMieru.Core.Tests;

/// <summary>
/// One area's ceilings, kept in its own file (I18nCeilings.&lt;Area&gt;.cs) so that the agents of different areas lower their numbers without touching each other's lines.
/// A key is a path under the repo root with forward slashes. A file that is not listed has a ceiling of 0.
/// <see cref="Roots"/> are the folders the area owns (with a trailing slash); a file belongs to the area with the longest root that contains it,
/// so Core/Hardware and Core/Collection are their own areas and the rest of Core is "Core".
/// <see cref="TodoTable"/> counts the "i18n-ok: todo-table" markers per file: text that waits to move into 0-A's table. It can only go down.
/// </summary>
internal sealed record I18nAreaCeilings(
    string Area,
    string[] Roots,
    IReadOnlyDictionary<string, int> Japanese,
    IReadOnlyDictionary<string, int> WindowExits,
    IReadOnlyDictionary<string, int> Diagnostics,
    IReadOnlyDictionary<string, int> Pairs,
    IReadOnlyDictionary<string, int> TodoTable)
{
    public string TableFile => $"tests/PcMieru.Core.Tests/I18nCeilings.{Area}.cs";
}

/// <summary>
/// Source text that the user will read must reach the screen through the resource tables (Strings.Get with a key), not through a literal in code.
/// This guard counts the literals that skip the tables, in four shapes, and holds each count at a ceiling that can only go down.
///   a) Japanese literal outside a StringEntry table                  -> ceiling goal 0
///   b) literal passed straight to a window control (WinForms/WPF/XAML), a console write, or a draw call -> ceiling goal 0
///   c) English diagnostic sentence (3+ words) passed to Value.Unsupported/Failed/..., Refuse, detail:, ...Note =  -> held by the tables until reason codes replace them
///   d) bilingual pair in code (ja literal next to en literal, Ja() methods)                       -> held by the tables; a new pair is red
/// Shaped after RepoGuardTests' short-wait ratchet: more than the ceiling is red, fewer than the ceiling is red too ("lower it"), and one line comment
/// "// i18n-ok: &lt;os-name|protocol|brand|symbol|unit|test-only|model-facing|endonym|todo-table&gt;" (first thing in the comment) excuses a line that must stay as it is.
///
/// Known limits (what this guard does NOT see; a lexer, not a compiler):
///  - A line that looks like an attribute is skipped: "[name, "保存"]" and "[Get("a"), "保存"]" open like [Attr(...)] and their literals are not read (G38, G39).
///    Only "[X] = ..." (an indexer or dictionary entry) is told apart from an attribute.
///  - XAML: a Setter Value, an attribute in single quotes and Japanese written as an entity reference (&amp;#x4FDD;) are not detected (X09-X11).
///  - The marker is not judged for truth: "// i18n-ok: protocol" on an English sentence is green. A marker must only be valid, first in its comment and used; a person decides whether the reason fits.
///  - Fake*: shape (c) leaves out every file whose NAME starts with "Fake", whatever it holds (IsFake looks at the file name only).
///  - Shape (b) reads the sinks of ExitSinks only; a literal that reaches a window by another road (a variable, a helper, a field assigned elsewhere) is not followed.
/// </summary>
public class I18nGuardTests
{
    private static readonly I18nAreaCeilings[] Areas =
    [
        I18nCeilingsCore.Ceilings,
        I18nCeilingsCoreHardware.Ceilings,
        I18nCeilingsCoreCollection.Ceilings,
        I18nCeilingsChecks.Ceilings,
        I18nCeilingsCli.Ceilings,
        I18nCeilingsGui.Ceilings,
        I18nCeilingsParty.Ceilings,
        I18nCeilingsLink.Ceilings,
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

    /// <summary>The area with the longest root that contains the file (Core/Hardware beats Core).</summary>
    private static I18nAreaCeilings? AreaOf(string relative) =>
        Areas.Select(a => (Area: a, Root: a.Roots.Where(r => relative.StartsWith(r, StringComparison.Ordinal)).OrderByDescending(r => r.Length).FirstOrDefault()))
            .Where(x => x.Root is not null)
            .OrderByDescending(x => x.Root!.Length)
            .Select(x => x.Area)
            .FirstOrDefault();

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
                    problems.Add($"{file}: no I18nCeilings.<Area>.cs owns this folder; add its folder to the Roots of one area, then list the file in that area's table.");
                }

                continue;
            }

            var allowed = table(area).GetValueOrDefault(file);
            if (count > allowed)
            {
                // the newest hits are the ones lower in the file: show the last three, not the first three (which are the old ones that the ceiling already holds).
                var where = string.Join(" | ", pick(result).TakeLast(3).Select(h => $"L{h.Line}: {h.Snippet}"));
                problems.Add($"{file}: {count} {what}, at most {allowed} allowed ({count - allowed} more than the list). {howToFix} Last: {where}");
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
                else if (AreaOf(file) != area)
                {
                    problems.Add($"{file}: listed in {area.TableFile}, which holds {string.Join(", ", area.Roots)} only. Move the line to the area that owns its folder.");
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

    [Fact]
    public void Text_waiting_for_a_table_is_marked_todo_table_and_the_marks_only_go_down()
    {
        Ratchet(
            "'i18n-ok: todo-table' markers (text that waits to move into 0-A's table)",
            "Do not add a todo-table marker: put the text in a table. A marker that names a reason that no language changes (symbol, unit, brand) uses that word instead.",
            r => r.TodoTable,
            a => a.TodoTable);
    }

    // ---------------------------------------------------------------- the exits of shape (b)

    /// <summary>What the design (section 3.2) lists as exits of shape (b), with the scope each one is read in. Copy of the design, not of the code.</summary>
    private static readonly (string Name, I18nGuardScanner.ExitScope Scope)[] DesignExits =
    [
        ("Text =", I18nGuardScanner.ExitScope.Window),
        ("ToolTipText =", I18nGuardScanner.ExitScope.Window),
        ("HeaderText =", I18nGuardScanner.ExitScope.Window),
        ("SetToolTip(", I18nGuardScanner.ExitScope.Window),
        ("MessageBox.Show(", I18nGuardScanner.ExitScope.Window),
        ("Items.Add(", I18nGuardScanner.ExitScope.Window),
        ("Columns.Add(", I18nGuardScanner.ExitScope.Window),
        ("new ToolStripMenuItem(", I18nGuardScanner.ExitScope.Window),
        ("new Label(", I18nGuardScanner.ExitScope.Window),
        ("Console.Write*", I18nGuardScanner.ExitScope.Console),
        ("DrawText(", I18nGuardScanner.ExitScope.Window),
        ("DrawString(", I18nGuardScanner.ExitScope.Window),
    ];

    private const string ConsolePath = "src/PcMieru.Cli/Sample.cs";

    private static string SamplePath(I18nGuardScanner.ExitScope scope) => scope == I18nGuardScanner.ExitScope.Window ? GuiPath : ConsolePath;

    [Fact]
    public void Every_exit_the_design_lists_is_in_the_scanner_and_catches_its_own_sample_once()
    {
        var problems = new List<string>();
        foreach (var (name, scope) in DesignExits)
        {
            var sink = I18nGuardScanner.ExitSinks.FirstOrDefault(s => s.Name == name);
            if (sink is null)
            {
                problems.Add($"design exit '{name}' is missing from I18nGuardScanner.ExitSinks: a literal given to it is not counted.");
                continue;
            }

            if (sink.Scope != scope)
            {
                problems.Add($"design exit '{name}' is read in {sink.Scope} projects but the design says {scope}.");
            }
        }

        foreach (var sink in I18nGuardScanner.ExitSinks)
        {
            var inScope = I18nGuardScanner.ScanText(SamplePath(sink.Scope), sink.Sample).Exits.Count;
            if (inScope != 1)
            {
                problems.Add($"exit '{sink.Name}': its sample '{sink.Sample}' counts {inScope} in {sink.Scope} projects, expected 1.");
            }

            var other = sink.Scope == I18nGuardScanner.ExitScope.Window ? I18nGuardScanner.ExitScope.Console : I18nGuardScanner.ExitScope.Window;
            var outside = I18nGuardScanner.ScanText(SamplePath(other), sink.Sample).Exits.Count;
            if (outside != 0)
            {
                problems.Add($"exit '{sink.Name}': its sample counts {outside} in {other} projects, expected 0 (wrong scope).");
            }
        }

        var duplicated = I18nGuardScanner.ExitSinks.GroupBy(s => s.Name).Where(g => g.Count() > 1).Select(g => g.Key);
        problems.AddRange(duplicated.Select(n => $"exit '{n}' is listed twice."));
        Assert.True(problems.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, problems));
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
    public void Every_folder_under_src_belongs_to_one_ceiling_area_and_no_root_is_claimed_twice()
    {
        var projects = Directory.GetDirectories(Path.Combine(Root, "src")).Select(d => Path.GetFileName(d)!).ToList();
        var problems = new List<string>();
        foreach (var project in projects)
        {
            var root = $"src/{project}/";
            if (!Areas.Any(a => a.Roots.Any(r => root.StartsWith(r, StringComparison.Ordinal))))
            {
                problems.Add($"{project}: in no ceiling area, expected one (tests/PcMieru.Core.Tests/I18nCeilings.*.cs).");
            }
        }

        foreach (var root in Areas.SelectMany(a => a.Roots))
        {
            if (!Directory.Exists(Path.Combine(Root, root.TrimEnd('/'))))
            {
                problems.Add($"{root}: named by a ceiling area but there is no such folder.");
            }
        }

        foreach (var group in Areas.SelectMany(a => a.Roots.Select(r => (Root: r, a.Area))).GroupBy(x => x.Root).Where(g => g.Count() > 1))
        {
            problems.Add($"{group.Key}: claimed by {string.Join(" and ", group.Select(x => x.Area))}, expected exactly 1.");
        }

        Assert.True(problems.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Ceiling_numbers_are_positive()
    {
        var zero = Areas.SelectMany(a => new[] { a.Japanese, a.WindowExits, a.Diagnostics, a.Pairs, a.TodoTable }.SelectMany(t => t.Where(p => p.Value <= 0).Select(p => $"{p.Key}: {p.Value}")));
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
        { "japanese in an interpolation hole", """var s = $"{(on ? "開始" : "停止")}";""", 2 },
        { "japanese in a hole beside text", """var s = $"state: {(on ? "開始" : "stop")}";""", 1 },
        { "latin words in a hole are not japanese", """var s = $"state: {(on ? "start" : "stop")}";""", 0 },
        { "dictionary initializer entry is not an attribute", "var d = new Dictionary<Mode, string>\n{\n    [Mode.Fast] = \"高速\",\n};\n", 1 },
        { "indexer assignment", """map[Mode.Fast] = "高速";""", 1 },
        { "attribute with several arguments stays hidden", """[Obsolete("使わない", true)]""", 0 },
        { "attribute on its own line stays hidden", """[Description("日本語")]""", 0 },
        { "hangul", """var s = "안녕하세요";""", 1 },
        { "cyrillic", """var s = "Привет";""", 1 },
        { "marker in the middle of a comment excuses nothing", """var s = "日本語"; // TODO i18n-ok: unit""", 1 },
        { "marker with the table reason", """var s = "日本語"; // i18n-ok: todo-table""", 0 },
        { "marker with the endonym reason", """var s = "日本語"; // i18n-ok: endonym""", 0 },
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
        { "nested menu item is one hit", GuiPath, """menu.Items.Add(new ToolStripMenuItem("Copy"));""", 1 },
        { "nested menu item with a handler is one hit", GuiPath, """menu.Items.Add(new ToolStripMenuItem("Copy", null, OnCopy));""", 1 },
        { "two menu items on two lines are two hits", GuiPath, "menu.Items.Add(new ToolStripMenuItem(\"Copy\"));\nmenu.Items.Add(new ToolStripMenuItem(\"Paste\"));\n", 2 },
        { "DrawText", GuiPath, """TextRenderer.DrawText(g, "Hello there", font, rect, color);""", 1 },
        { "DrawText of a variable", GuiPath, """TextRenderer.DrawText(g, text, font, rect, color);""", 0 },
        { "DrawText of a key", GuiPath, """TextRenderer.DrawText(g, Strings.Get("gui.a"), font, rect, color);""", 0 },
        { "DrawString", GuiPath, """g.DrawString("Hello there", font, brush, 0, 0);""", 1 },
        { "DrawString in a window project of the party", "src/PcMieru.Party/Win.cs", """dc.DrawString("Hello there", font, brush, 0, 0);""", 1 },
        { "SubItems.Add", GuiPath, """item.SubItems.Add("Ready");""", 1 },
        { "new ListViewItem", GuiPath, """var i = new ListViewItem("Ready");""", 1 },
        { "FolderBrowserDialog.Description", GuiPath, """dialog.Description = "Pick a folder";""", 1 },
        { "BalloonTipText", GuiPath, """icon.BalloonTipText = "Saved";""", 1 },
        { "Filter", GuiPath, """dialog.Filter = "Text files|*.txt";""", 1 },
        { "Clipboard.SetText", GuiPath, """Clipboard.SetText("Copied text");""", 1 },
        { "Clipboard.SetText of a variable", GuiPath, """Clipboard.SetText(report);""", 0 },
        { "WPF Run", "src/PcMieru.Party/Win.cs", """paragraph.Inlines.Add(new Run("Hello"));""", 1 },
        { "DataSource", GuiPath, """box.DataSource = new[] { "One", "Two" };""", 1 },
        { "Console.Error.WriteLine in the cli", ConsolePath, """Console.Error.WriteLine("could not open the file");""", 1 },
        { "Console.WriteLine in the cli", ConsolePath, """Console.WriteLine("Saved the report");""", 1 },
        { "context.Out.WriteLine", ConsolePath, """context.Out.WriteLine("Saved the report");""", 1 },
        { "context.Error.Write", ConsolePath, """context.Error.Write("Saved the report");""", 1 },
        { "env.Err.WriteLine", ConsolePath, """env.Err.WriteLine("Saved the report");""", 1 },
        { "stderr.WriteLine", ConsolePath, """stderr.WriteLine("Saved the report");""", 1 },
        { "interpolated console line", ConsolePath, """context.Out.WriteLine($"Saved {name}");""", 1 },
        { "host.Error.WriteLine in the updater", "src/PcMieru.Update/Launch/Run.cs", """host.Error.WriteLine("Update failed badly");""", 1 },
        { "Console.Error.WriteLine in the swap tool", "src/PcMieru.Swap/Program.cs", """Console.Error.WriteLine("Swap failed badly");""", 1 },
        { "console write of a key", ConsolePath, """context.Out.WriteLine(Strings.Get("cli.saved"));""", 0 },
        { "console write of a variable", ConsolePath, """context.Out.WriteLine(line);""", 0 },
        { "blank console line", ConsolePath, """Console.WriteLine();""", 0 },
        { "console write of a newline", ConsolePath, """context.Out.Write("\n");""", 0 },
        { "console write with a marker", ConsolePath, """context.Out.WriteLine("{\"ok\":true}"); // i18n-ok: protocol""", 0 },
        { "the program name in front of a key is not a word", ConsolePath, """context.Err.WriteLine("pcmi check: " + context.Text("cli.check.stopped"));""", 0 },
        { "the program name and a hole is not a word", ConsolePath, """context.Err.WriteLine($"pcmi {command.Name}: {ex.Message}");""", 0 },
        { "the program name and a version is not a word", ConsolePath, """context.Out.WriteLine("pcmi " + CurrentVersion);""", 0 },
        { "a word after the program name is", ConsolePath, """context.Err.WriteLine("pcmi: " + gate.Reason + (note is { } n ? " (see " + n + ")" : ""));""", 1 },
        { "an english sentence after the program name is", ConsolePath, """context.Err.WriteLine("swap: the path of this program is not known");""", 1 },
        { "names of format arguments are not words", ConsolePath, """context.Out.WriteLine(context.Format("cli.kill.multiple", ("name", name), ("count", n)));""", 0 },
        { "a flag read in the same call is not a word", ConsolePath, """context.Out.Write(args.Has("json") ? Json(report) : Render(report));""", 0 },
        { "console write is not read in a window project", GuiPath, """Console.Error.WriteLine("could not open the file");""", 0 },
        { "window text is not read in a console project", ConsolePath, """label.Text = "Save";""", 0 },
        { "console write in the party project is not read", "src/PcMieru.Party/Win.cs", """Console.Error.WriteLine("could not open the file");""", 0 },
        // words written inside an interpolation hole are words
        { "window text with words in a hole", GuiPath, """label.Text = $"{(on ? "Start now" : "Stop now")}";""", 1 },
        { "console write with words in a hole", ConsolePath, """Console.Error.WriteLine($"{(on ? "Start now" : "Stop now")}");""", 1 },
        { "a key in a hole is not a word", ConsolePath, """env.Err.WriteLine($"pcmi: {Strings.Get("cli.unknownCommand", language)} '{x}'");""", 0 },
        { "a key-shaped string in a hole is not a word", GuiPath, """label.Text = $"{(on ? "gui.start" : "gui.stop")}";""", 0 },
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
        { "sentence written inside an interpolation hole", """return Value.Unsupported<string>(Source, $"{(on ? "no battery here" : "no fan here")}");""", 1 },
        { "a key in a hole is not a sentence", """return Value.Unsupported<string>(Source, $"{Strings.Get("core.no.battery.here")}");""", 0 },
        { "bare Refuse", """return Refuse(Fault.X, "the file is not there");""", 1 },
        { "named detail", """return new Foo(Code: 1, detail: "something went wrong here");""", 1 },
        { "detail assign", """var r = new Foo { Detail = "something went wrong here" };""", 1 },
        { "Note const", """private const string FormatNote = "the format Windows mixes at";""", 1 },
        { "Note assign", """x.Note = "nothing was read back";""", 1 },
        { "interpolated", """return Result.Refuse(Fault.X, $"no device at {pci}");""", 1 },
        { "literal on the next line", "return Result.Refuse(\n    Fault.X,\n    \"the file is not there\");\n", 1 },
        { "concatenated", """return Result.Refuse(Fault.X, "the file " + name + " is not there");""", 1 },
        { "a number being formatted is not a word", """return Value.Failed<int>(Source, $"failed with 0x{hr:X8}");""", 0 },
        { "a format hole is not a word", """return Value.Failed<int>(Source, "failed with {0}");""", 0 },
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
        { "endonym", """var a = "日"; // i18n-ok: endonym""", 0, 0 },
        { "todo-table", """var a = "日"; // i18n-ok: todo-table""", 0, 0 },
        { "after a TODO is not a marker", """var a = "日"; // TODO i18n-ok: unit""", 0, 0 },
        { "after a TODO is not a marker even with a bad word", """var a = "日"; // TODO i18n-ok: because""", 0, 0 },
        { "inside a sentence is not a marker", """var a = 1; // the i18n-ok: unit rule""", 0, 0 },
        { "block comment marker", """var a = "日"; /* i18n-ok: unit */""", 0, 0 },
    };

    [Theory]
    [MemberData(nameof(MarkerShapes))]
    public void The_marker_vocabulary_is_enforced(string name, string code, int bad, int stale)
    {
        var result = I18nGuardScanner.ScanText(CorePath, code);
        Assert.True(result.BadMarkers.Count == bad && result.StaleMarkers.Count == stale,
            $"{name}: expected {bad} bad and {stale} stale, got {result.BadMarkers.Count} and {result.StaleMarkers.Count}");
    }

    // ---------------------------------------------------------------- XAML, todo-table, Fake, which files are read

    public static TheoryData<string, string, int, int, int, int> XamlShapes => new()
    {
        // name, code, exits (b), japanese (a), bad markers, stale markers
        { "latin Content", """<Button Content="Close" />""", 1, 0, 0, 0 },
        { "japanese Content", """<Button Content="閉じる" />""", 0, 1, 0, 0 },
        { "japanese ToolTip", """<Button ToolTip="閉じる" />""", 0, 1, 0, 0 },
        { "japanese Header", """<GridViewColumn Header="名前" />""", 0, 1, 0, 0 },
        { "japanese Text", """<TextBlock Text="名前" />""", 0, 1, 0, 0 },
        { "hangul Text", """<TextBlock Text="안녕하세요" />""", 0, 1, 0, 0 },
        { "AutomationProperties.Name", """<Button AutomationProperties.Name="Close the window" />""", 1, 0, 0, 0 },
        { "AutomationProperties.Name in Japanese", """<Button AutomationProperties.Name="閉じる" />""", 0, 1, 0, 0 },
        { "element content", "<TextBlock>Hello</TextBlock>", 1, 0, 0, 0 },
        { "element content in Japanese", "<TextBlock>こんにちは</TextBlock>", 0, 1, 0, 0 },
        { "element content on its own line", "<TextBlock>\n    Hello\n</TextBlock>", 1, 0, 0, 0 },
        { "element content that is only an entity", "<TextBlock>&#xE72E;</TextBlock>", 0, 0, 0, 0 },
        { "element content that is only a binding", "<TextBlock>{Binding Name}</TextBlock>", 0, 0, 0, 0 },
        { "binding", """<TextBlock Text="{Binding Name}" />""", 0, 0, 0, 0 },
        { "commented out", """<!-- <Button Content="Close" /> -->""", 0, 0, 0, 0 },
        { "marker endonym", """<Button Content="EN" /> <!-- i18n-ok: endonym -->""", 0, 0, 0, 0 },
        { "marker on japanese", """<Button Content="日本語" /> <!-- i18n-ok: endonym -->""", 0, 0, 0, 0 },
        { "marker after a TODO is not a marker", """<Button Content="EN" /> <!-- TODO i18n-ok: symbol -->""", 1, 0, 0, 0 },
        { "bad marker word", """<Button Content="EN" /> <!-- i18n-ok: nope -->""", 1, 0, 1, 0 },
        { "no colon", """<Button Content="EN" /> <!-- i18n-ok symbol -->""", 1, 0, 1, 0 },
        { "stale marker", """<Button Content="{Binding A}" /> <!-- i18n-ok: symbol -->""", 0, 0, 0, 1 },
        { "two attributes on two lines", "<Button\n    Content=\"Close\"\n    ToolTip=\"Close it\" />", 2, 0, 0, 0 },
    };

    [Theory]
    [MemberData(nameof(XamlShapes))]
    public void Xaml_words_are_counted_in_attributes_and_between_tags(string name, string code, int exits, int japanese, int bad, int stale)
    {
        var result = I18nGuardScanner.ScanText("src/PcMieru.Party/Win.xaml", code);
        var got = (I18nFileResult.Count(result.Exits), I18nFileResult.Count(result.Japanese), result.BadMarkers.Count, result.StaleMarkers.Count);
        Assert.True(got == (exits, japanese, bad, stale), $"{name}: expected exits {exits}, japanese {japanese}, bad {bad}, stale {stale}; got {got}");
    }

    public static TheoryData<string, string, string, int> TodoTableShapes => new()
    {
        { "counted once per marked line", CorePath, """var s = lang == "en" ? ", " : "・"; // i18n-ok: todo-table""", 1 },
        { "two marked lines", CorePath, "var a = \"・\"; // i18n-ok: todo-table\nvar b = \"・\"; // i18n-ok: todo-table\n", 2 },
        { "other reasons are not todo-table", CorePath, """var a = "・"; // i18n-ok: symbol""", 0 },
        { "a marker that excuses nothing is stale, not counted", CorePath, """var a = 1; // i18n-ok: todo-table""", 0 },
        { "xaml", "src/PcMieru.Party/Win.xaml", """<Button Content="EN" /> <!-- i18n-ok: todo-table -->""", 1 },
        { "after a TODO is no marker", CorePath, """var a = "・"; // TODO i18n-ok: todo-table""", 0 },
    };

    [Theory]
    [MemberData(nameof(TodoTableShapes))]
    public void The_todo_table_marks_are_counted(string name, string path, string code, int expected)
    {
        var result = I18nGuardScanner.ScanText(path, code);
        Assert.True(I18nFileResult.Count(result.TodoTable) == expected, $"{name}: expected {expected}, got {I18nFileResult.Count(result.TodoTable)}");
    }

    public static TheoryData<string, string, int> FakeShapes => new()
    {
        { "a real file counts", "src/PcMieru.Core/Hardware/RealHardware.cs", 1 },
        { "a Fake file does not", "src/PcMieru.Core/Hardware/FakeHardware.cs", 0 },
        { "a Fake file of the Gui does not", "src/PcMieru.Gui/Checks/FakeCheckRunner.cs", 0 },
        { "a Fake file of the party does not", "src/PcMieru.Party/FakeBoardFeed.cs", 0 },
        { "a name that only contains Fake does", "src/PcMieru.Core/Hardware/NotFake.cs", 1 },
        { "a folder called Fake does not exempt its files", "src/PcMieru.Core/Fake/Real.cs", 1 },
    };

    [Theory]
    [MemberData(nameof(FakeShapes))]
    public void Shape_c_leaves_out_the_Fake_files(string name, string path, int expected)
    {
        var result = I18nGuardScanner.ScanText(path, """return Value.Unsupported<string>(Source, "the driver does not say");""");
        Assert.True(I18nFileResult.Count(result.Diagnostics) == expected, $"{name}: expected {expected}, got {I18nFileResult.Count(result.Diagnostics)}");
    }

    [Fact]
    public void Fake_files_still_count_for_the_other_shapes()
    {
        var result = I18nGuardScanner.ScanText("src/PcMieru.Gui/Checks/FakeCheckRunner.cs", """label.Text = "Save changes"; var j = "日本語";""");
        Assert.True(I18nFileResult.Count(result.Exits) == 1 && I18nFileResult.Count(result.Japanese) == 1, "Fake files are left out of shape c only");
    }

    public static TheoryData<string, string, bool> ScannedFiles => new()
    {
        { "a source file", "src/PcMieru.Gui/Pages/HomePage.cs", true },
        { "a XAML file", "src/PcMieru.Party/MainWindow.xaml", true },
        { "backslashes", "src\\PcMieru.Gui\\Pages\\HomePage.cs", true },
        { "the Smoke run of the GUI", "src/PcMieru.Gui/Smoke/SmokeRun.cs", false },
        { "Measure", "src/PcMieru.Gui/Measure/Probe.cs", false },
        { "obj", "src/PcMieru.Gui/obj/Release/net10.0-windows/Gen.cs", false },
        { "obj of another project", "src/PcMieru.Core/obj/Debug/net10.0/Assembly.cs", false },
        { "bin", "src/PcMieru.Gui/bin/Release/net10.0-windows/Gen.cs", false },
        { "obj deep in a folder", "src/PcMieru.Core/Hardware/obj/x.cs", false },
        { "a folder that only starts with obj", "src/PcMieru.Core/objects/X.cs", true },
        { "a folder that only starts with bin", "src/PcMieru.Core/binary/X.cs", true },
        { "tests", "tests/PcMieru.Core.Tests/I18nGuardTests.cs", false },
        { "a file at the top", "Program.cs", false },
        { "docs", "docs/design.md", false },
        { "a resource file", "src/PcMieru.Gui/Strings.resx", false },
        { "a project file", "src/PcMieru.Gui/PcMieru.Gui.csproj", false },
    };

    [Theory]
    [MemberData(nameof(ScannedFiles))]
    public void Which_files_the_guard_reads(string name, string path, bool expected)
    {
        Assert.True(I18nGuardScanner.IsScanned(path) == expected, $"{name}: {path} expected {(expected ? "scanned" : "skipped")}");
    }
}
