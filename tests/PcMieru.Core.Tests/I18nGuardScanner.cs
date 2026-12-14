using System.Text;
using System.Text.RegularExpressions;

namespace PcMieru.Core.Tests;

// The scanner behind I18nGuardTests. No Roslyn: a small lexer that blanks comments and swaps every string literal for a sentinel, then regexes on the result.
// Reading order for a maintainer: Lex (comments, literals, markers) -> Regions (StringEntry tables, Ja() methods) -> Scan (the four shapes a-d).

/// <summary>
/// One string literal of a C# file. <see cref="Text"/> is the content between the quotes (\uXXXX decoded, interpolation holes written as {}).
/// <see cref="Hole"/> is the text of the string literals written inside the holes ($"{(on ? "start" : "stop")}"), so that a word in a hole is not lost.
/// </summary>
internal sealed record I18nLiteral(int Index, int Line, int EndLine, string Text, bool Interpolated, string Hole = "");

/// <summary>One thing the guard counts. <see cref="Weight"/> is more than 1 only for a multi-line literal (one per line that carries Japanese).</summary>
internal sealed record I18nHit(int Line, string Snippet, int Weight = 1);

/// <summary>The result of scanning one file.</summary>
internal sealed class I18nFileResult
{
    public List<I18nHit> Japanese { get; } = [];
    public List<I18nHit> Exits { get; } = [];
    public List<I18nHit> Diagnostics { get; } = [];
    public List<I18nHit> Pairs { get; } = [];

    /// <summary>The lines whose "i18n-ok: todo-table" marker excused something: text that waits to move into a table. Held by a ceiling that can only go down.</summary>
    public List<I18nHit> TodoTable { get; } = [];
    public List<string> BadMarkers { get; } = [];
    public List<string> StaleMarkers { get; } = [];

    public static int Count(List<I18nHit> hits) => hits.Sum(h => h.Weight);
}

internal static class I18nGuardScanner
{
    /// <summary>The only words that may follow "i18n-ok:". Anything else (or nothing) fails I18nGuardTests.</summary>
    public static readonly string[] MarkerVocabulary = ["os-name", "protocol", "brand", "symbol", "unit", "test-only", "model-facing", "endonym", "todo-table"];

    private const char LiteralOpen = '\u0001';
    private const char LiteralClose = '\u0002';

    // Scripts that are not Latin: kana, kanji, CJK punctuation, fullwidth and halfwidth forms (Japanese), Hangul and Cyrillic (languages to come).
    private static readonly Regex NonLatin = new("[\u3000-\u30FF\u3400-\u4DBF\u4E00-\u9FFF\uFF00-\uFFEF\u1100-\u11FF\u3130-\u318F\uAC00-\uD7AF\u0400-\u052F]", RegexOptions.Compiled);
    private static readonly Regex Latin = new("[A-Za-z]", RegexOptions.Compiled);
    private static readonly Regex KeyShape = new(@"^[a-z][\w-]*(\.[\w{}-]+)+$", RegexOptions.Compiled);
    private static readonly Regex Escape = new(@"\\(?:u(?<h>[0-9A-Fa-f]{4})|U(?<h8>[0-9A-Fa-f]{8})|x(?<x>[0-9A-Fa-f]{1,4})|(?<c>.))", RegexOptions.Compiled | RegexOptions.Singleline);
    // A marker is the first thing in a comment ("// i18n-ok: unit"); the words after a TODO do not count.
    private static readonly Regex MarkerAny = new(@"^(?://+|/\*+)\s*i18n-ok(?<colon>:?)\s*(?<reason>[A-Za-z0-9_-]*)", RegexOptions.Compiled);
    private static readonly Regex XamlMarker = new(@"^<!--\s*i18n-ok(?<colon>:?)\s*(?<reason>[A-Za-z0-9_-]*)", RegexOptions.Compiled);

    // Text that is not prose: a path, a registry key, a WMI query, a URL.
    private static readonly Regex NotProse = new(
        @"^(?:[A-Za-z]:[\\/]|\\\\|HKEY_|HKLM|HKCU|SOFTWARE[\\/]|SYSTEM[\\/]|SELECT\s|Win32_|ROOT[\\/]|https?://)|\\\\",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // The statement a literal sits in is not shown to anybody: a throw, or a Log/Trace/Debug call.
    private static readonly Regex HiddenStatement = new(
        @"\bthrow\b|\b_?[Ll]og(?:ger)?\s*\.|\b(?:Trace|Debug)\s*\.|\bLog[A-Z]\w*\s*\(|\bTrace[A-Z]\w*\s*\(|\bDebug[A-Z]\w*\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex AttributeLine = new(@"^\s*\[\s*[A-Za-z_][\w.]*\s*(?:\(|\]|,)", RegexOptions.Compiled);

    // "[Mode.Fast] = ..." opens like an attribute but is an indexer or a dictionary initializer entry: its value is shown.
    private static readonly Regex IndexerAssign = new(@"\]\s*=(?![=>])", RegexOptions.Compiled);
    private static readonly Regex StringEntryToken = new(@"\bStringEntry\b", RegexOptions.Compiled);
    private static readonly Regex JaMethod = new(@"\bstring\s+Ja\s*\(", RegexOptions.Compiled);
    private static readonly Regex AccessorBody = new(@"^(?:\s|;|get|set|init|private|internal|protected|public)*$", RegexOptions.Compiled);

    // shape (b): where a window or a console takes its words. ONE table (ExitSinks, below); I18nGuardTests compares it with the list of the design.
    private static readonly Regex XamlAttribute = new(
        @"\b(?<name>Text|Content|ToolTip|Header|Title|Watermark|Label|AutomationProperties\.Name|AutomationProperties\.HelpText)\s*=\s*""(?<value>[^""]*)""",
        RegexOptions.Compiled);
    private static readonly Regex XamlComment = new(@"<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex XamlElementText = new(@">(?<value>[^<>{]+)<", RegexOptions.Compiled);
    private static readonly Regex XamlEntity = new(@"&#?\w+;", RegexOptions.Compiled);

    /// <summary>The scope of a sink: the programs that draw windows, or the programs that write to a console.</summary>
    public enum ExitScope { Window, Console }

    /// <summary>One way a literal reaches a person. <see cref="Name"/> is how the design (3.2) names it; <see cref="Sample"/> is a line that must be counted once.</summary>
    public sealed record ExitSink(string Name, Regex Pattern, bool IsCall, ExitScope Scope, string Sample);

    private static ExitSink Assign(string property) =>
        new(property + " =", new Regex(@"(?<![\w])" + property + @"\s*\+?=(?![=>])", RegexOptions.Compiled), false, ExitScope.Window, "x." + property + " = \"Save changes\";");

    private static ExitSink Call(string name, string pattern, string sample, ExitScope scope = ExitScope.Window) =>
        new(name, new Regex(pattern, RegexOptions.Compiled), true, scope, sample);

    /// <summary>
    /// Every exit that shape (b) knows. The design (3.2) lists: Text =, ToolTipText =, HeaderText =, SetToolTip(, MessageBox.Show(, Items.Add(, Columns.Add(,
    /// new ToolStripMenuItem(, new Label, Console.Write* (Cli, Update, Swap), DrawString/DrawText(. The rest are exits the design did not name and the code uses.
    /// </summary>
    public static readonly ExitSink[] ExitSinks =
    [
        Assign("Text"), Assign("ToolTipText"), Assign("HeaderText"), Assign("PlaceholderText"), Assign("AccessibleName"), Assign("AccessibleDescription"),
        Assign("Title"), Assign("Content"), Assign("Header"), Assign("ToolTip"), Assign("Description"), Assign("BalloonTipText"), Assign("BalloonTipTitle"),
        Assign("Filter"), Assign("DataSource"),
        Call("SetToolTip(", @"\bSetToolTip\s*\(", "tip.SetToolTip(button, \"Save changes\");"),
        Call("MessageBox.Show(", @"\bMessageBox\s*\.\s*Show\s*\(", "MessageBox.Show(\"Save changes\");"),
        Call("Items.Add(", @"\bItems\s*\.\s*(?:Add|AddRange|Insert)\s*\(", "list.Items.Add(\"Save changes\");"),
        Call("Columns.Add(", @"\bColumns\s*\.\s*Add\s*\(", "grid.Columns.Add(\"Save changes\", 80);"),
        Call("Rows.Add(", @"\bRows\s*\.\s*Add\s*\(", "grid.Rows.Add(\"Save changes\");"),
        Call("SubItems.Add(", @"\bSubItems\s*\.\s*Add\s*\(", "item.SubItems.Add(\"Save changes\");"),
        Call("Dialogs.Confirm(", @"\bDialogs\s*\.\s*(?:Confirm|Info)\s*\(", "Dialogs.Confirm(form, theme, \"Save changes\");"),
        Call("Clipboard.SetText(", @"\bClipboard\s*\.\s*SetText\s*\(", "Clipboard.SetText(\"Save changes\");"),
        Call("DrawText(", @"\bTextRenderer\s*\.\s*DrawText\s*\(", "TextRenderer.DrawText(g, \"Save changes\", font, rect, color);"),
        Call("DrawString(", @"\.\s*DrawString\s*\(", "g.DrawString(\"Save changes\", font, brush, 0, 0);"),
        Call("new ToolStripMenuItem(", @"\bnew\s+ToolStripMenuItem\s*\(", "var m = new ToolStripMenuItem(\"Save changes\");"),
        Call("new Label(", @"\bnew\s+Label\s*\(", "var l = new Label(\"Save changes\");"),
        Call("new ListViewItem(", @"\bnew\s+ListViewItem\s*\(", "var i = new ListViewItem(\"Save changes\");"),
        Call("new Run(", @"\bnew\s+Run\s*\(", "var r = new Run(\"Save changes\");"),
        Call(
            "new Control(",
            @"\bnew\s+(?:ToolStripButton|ToolStripLabel|ToolStripStatusLabel|Button|CheckBox|RadioButton|LinkLabel|GroupBox|ColumnHeader|TabPage|TextBlock|MenuItem)\s*\(",
            "var b = new Button(\"Save changes\");"),
        Call(
            "Console.Write*",
            @"\bConsole\s*\.\s*(?:(?:Out|Error)\s*\.\s*)?Write(?:Line)?\s*\(|\b\w+\s*\.\s*(?:Out|Error|Err)\s*\.\s*Write(?:Line)?\s*\(|\b(?:stderr|stdout|output)\s*\.\s*Write(?:Line)?\s*\(",
            "Console.Error.WriteLine(\"could not save changes\");",
            ExitScope.Console),
    ];

    /// <summary>The projects whose sinks of this scope are read: windows are drawn by Gui and Party; consoles are written by Cli, Update and Swap.</summary>
    public static bool InScope(ExitScope scope, string relativePath)
    {
        var p = relativePath.Replace('\\', '/');
        return scope == ExitScope.Window
            ? p.StartsWith("src/PcMieru.Gui/", StringComparison.Ordinal) || p.StartsWith("src/PcMieru.Party/", StringComparison.Ordinal)
            : p.StartsWith("src/PcMieru.Cli/", StringComparison.Ordinal) || p.StartsWith("src/PcMieru.Update/", StringComparison.Ordinal) || p.StartsWith("src/PcMieru.Swap/", StringComparison.Ordinal);
    }

    // shape (c): where a diagnostic sentence leaves the code.
    private static readonly Regex DiagnosticCall = new(
        @"\bValue\s*\.\s*(?:Unsupported|Failed|Denied|Missing|Gone|NotCollected)\s*(?:<[^()]*?>)?\s*\(|\b\w*Refuse\s*\(",
        RegexOptions.Compiled);
    private static readonly Regex DiagnosticAssign = new(
        @"\b\w*Note\s*=(?![=>])|\b[dD]etail\s*=(?![=>])",
        RegexOptions.Compiled);
    private static readonly Regex DiagnosticNamed = new(@"(?<=[(,]\s*)(?:detail|note)\s*:(?!:)", RegexOptions.Compiled);

    // calls whose arguments are keys or placeholders, never words: stripped before looking for literals.
    // (context.Text / context.Format are the Cli's way to Strings.Get; args.Has("json") reads a flag, it does not show one.)
    private static readonly Regex KeyCall = new(
        @"\b(?:Strings\s*\.\s*(?:Get|Format)|nameof|Fmt\s*\.\s*Dict|context\s*\.\s*(?:Text|Format)|args\s*\.\s*\w+)\s*\(",
        RegexOptions.Compiled);

    // On a console the program's own name in front of a message ("pcmi check: ", "swap: ") is not a word of the message.
    private static readonly Regex ProgramLead = new(@"^\s*(?:pcmi|swap)(?:\s+[\w.-]+)?\s*:?", RegexOptions.Compiled);

    // shape (d): a Japanese literal followed by a literal in another language.
    // The second literal is only looked at (not consumed), so that ("key", "ja", "en") finds the pair ja+en after key+ja was seen.
    private static readonly Regex PairShape = new("\u0001(?<a>\\d+)\u0002\\s*[,:]\\s*(?=\u0001(?<b>\\d+)\u0002)", RegexOptions.Compiled);
    /// <summary>The ternary written the other way round: en ? "English" : "japanese" (a Latin literal, a colon, then the Japanese one).</summary>
    private static readonly Regex PairReverse = new("\u0001(?<b>\\d+)\u0002\\s*:\\s*(?=\u0001(?<a>\\d+)\u0002)", RegexOptions.Compiled);

    /// <summary>A literal next to == or != is a value being compared, not a word shown to the user.</summary>
    private static readonly Regex ComparedBefore = new("(?:==|!=)\\s*$", RegexOptions.Compiled);
    private static readonly Regex ComparedAfter = new("^\\s*(?:==|!=)", RegexOptions.Compiled);

    // "0x{hr:X8}" is a number being formatted, not a word: the hole goes and the bare 0x with it.
    private static readonly Regex HoleBlock = new(@"\{[^{}]*\}", RegexOptions.Compiled);
    private static readonly Regex HexPrefix = new(@"^\W*0[xX]\W*$", RegexOptions.Compiled);

    public static bool HasNonLatin(string text) => NonLatin.IsMatch(text);

    /// <summary>The strings written inside the holes of an interpolated literal that are words: $"{(on ? "Start now" : "Stop now")}". Keys (dots, no spaces) and paths are not.</summary>
    private static List<string> HoleWords(I18nLiteral literal) =>
        literal.Hole.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(h => Latin.IsMatch(h) && !KeyShape.IsMatch(h) && !NotProse.IsMatch(h)).ToList();

    public static bool IsKeyShape(string text) => KeyShape.IsMatch(text);

    /// <summary>The words of an English sentence: tokens that carry a letter. 3 or more is a sentence for shape (c).</summary>
    public static int WordCount(string text) =>
        HoleBlock.Replace(text, " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(t => Latin.IsMatch(t) && !HexPrefix.IsMatch(t));

    // ---------------------------------------------------------------- the scanned file

    private sealed class Source
    {
        public string Path = "";
        public string[] RawLines = [];
        public string Flat = "";
        public readonly List<I18nLiteral> Literals = [];
        public readonly Dictionary<int, List<string>> Markers = [];
        public readonly List<int> MarkerLines = [];
        public readonly List<(int From, int To)> Tables = [];
        public readonly List<(int From, int To)> JaMethods = [];
        public readonly HashSet<int> UsedMarkerLines = [];
        public int[] LineStarts = [];

        public int LineOf(int position)
        {
            var index = Array.BinarySearch(LineStarts, position);
            return (index >= 0 ? index : ~index - 1) + 1;
        }

        public string Raw(int line) => line >= 1 && line <= RawLines.Length ? RawLines[line - 1].Trim() : string.Empty;

        public string Snippet(int line)
        {
            var raw = Raw(line);
            return raw.Length > 110 ? raw[..110] + "..." : raw;
        }

        public static bool In(List<(int From, int To)> ranges, int line)
        {
            foreach (var (from, to) in ranges)
            {
                if (line >= from && line <= to)
                {
                    return true;
                }
            }

            return false;
        }
    }

    // ---------------------------------------------------------------- public entry points

    /// <summary>Which files the guard reads: src/**/*.cs and src/**/*.xaml, minus obj, bin, Smoke (the self-test run of the GUI) and Measure.</summary>
    public static bool IsScanned(string relativePath)
    {
        var p = "/" + relativePath.Replace('\\', '/');
        if (!p.StartsWith("/src/", StringComparison.Ordinal))
        {
            return false;
        }

        if (p.Contains("/obj/", StringComparison.Ordinal) || p.Contains("/bin/", StringComparison.Ordinal)
            || p.Contains("/Smoke/", StringComparison.Ordinal) || p.Contains("/Measure/", StringComparison.Ordinal))
        {
            return false;
        }

        return p.EndsWith(".cs", StringComparison.Ordinal) || p.EndsWith(".xaml", StringComparison.Ordinal);
    }

    public static I18nFileResult ScanText(string relativePath, string text)
    {
        var path = relativePath.Replace('\\', '/');
        var result = new I18nFileResult();
        if (path.EndsWith(".xaml", StringComparison.Ordinal))
        {
            ScanXaml(path, text, result);
            return result;
        }

        var src = Lex(path, text);
        FindRegions(src);
        ScanSource(src, result);
        return result;
    }

    // ---------------------------------------------------------------- lexer

    private static Source Lex(string path, string text)
    {
        var src = new Source { Path = path, RawLines = text.Replace("\r\n", "\n").Split('\n') };
        text = text.Replace("\r\n", "\n");
        var flat = new StringBuilder(text.Length);
        var line = 1;
        var i = 0;
        var n = text.Length;
        var atLineStart = true;
        while (i < n)
        {
            var c = text[i];
            if (c == '\n')
            {
                line++;
                flat.Append('\n');
                i++;
                atLineStart = true;
                continue;
            }

            if (atLineStart && c == '#')
            {
                while (i < n && text[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (c is not (' ' or '\t'))
            {
                atLineStart = false;
            }

            if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                var j = i;
                while (j < n && text[j] != '\n')
                {
                    j++;
                }

                NoteMarkers(src, text.Substring(i, j - i), line);
                i = j;
                continue;
            }

            if (c == '/' && i + 1 < n && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var stop = end < 0 ? n : end + 2;
                var segmentStart = i;
                for (var j = i; j < stop; j++)
                {
                    if (text[j] == '\n')
                    {
                        NoteMarkers(src, text.Substring(segmentStart, j - segmentStart), line);
                        line++;
                        flat.Append('\n');
                        segmentStart = j + 1;
                    }
                }

                NoteMarkers(src, text[segmentStart..stop], line);
                i = stop;
                continue;
            }

            if (c == '\'')
            {
                var j = i + 1;
                if (j < n && text[j] == '\\')
                {
                    j += 2;
                    while (j < n && text[j] != '\'' && text[j] != '\n')
                    {
                        j++;
                    }
                }
                else
                {
                    j++;
                }

                flat.Append("'c'");
                i = Math.Min(j + 1, n);
                continue;
            }

            if ((c == '"' || c == '$' || c == '@') && TryReadString(text, i, out var end2, out var content, out var interpolated, out var verbatim, out var newlines, out var hole))
            {
                var index = src.Literals.Count;
                var decoded = verbatim ? content : Decode(content);
                src.Literals.Add(new I18nLiteral(index, line, line + newlines, decoded, interpolated, Decode(hole)));
                flat.Append(LiteralOpen).Append(index).Append(LiteralClose).Append('\n', newlines);
                line += newlines;
                i = end2;
                continue;
            }

            flat.Append(c);
            i++;
        }

        src.Flat = flat.ToString();
        var starts = new List<int> { 0 };
        for (var k = 0; k < src.Flat.Length; k++)
        {
            if (src.Flat[k] == '\n')
            {
                starts.Add(k + 1);
            }
        }

        src.LineStarts = [.. starts];
        return src;
    }

    /// <summary>Turns "\\n" into a newline and "\\u65e5" into the character, so an escape letter (the n of a newline) is not mistaken for a word and an escaped kanji is not missed.</summary>
    private static string Decode(string content) => Escape.Replace(content, m =>
    {
        if (m.Groups["h"].Success)
        {
            return ((char)Convert.ToInt32(m.Groups["h"].Value, 16)).ToString();
        }

        if (m.Groups["h8"].Success)
        {
            var value = Convert.ToInt32(m.Groups["h8"].Value, 16);
            return value is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32(value) : "?";
        }

        if (m.Groups["x"].Success)
        {
            return ((char)Convert.ToInt32(m.Groups["x"].Value, 16)).ToString();
        }

        return m.Groups["c"].Value switch
        {
            "n" => "\n",
            "r" => "\r",
            "t" => "\t",
            "0" => "\0",
            "a" or "b" or "f" or "v" => " ",
            var other => other,
        };
    });

    private static void NoteMarkers(Source src, string comment, int line)
    {
        foreach (Match m in MarkerAny.Matches(comment))
        {
            var reason = m.Groups["colon"].Value.Length == 0 ? "(no colon)" : m.Groups["reason"].Value;
            if (!src.Markers.TryGetValue(line, out var list))
            {
                src.Markers[line] = list = [];
                src.MarkerLines.Add(line);
            }

            list.Add(reason);
        }
    }

    private static bool TryReadString(string text, int start, out int end, out string content, out bool interpolated, out bool verbatim, out int newlines, out string hole)
    {
        hole = string.Empty;
        end = start;
        content = string.Empty;
        interpolated = false;
        verbatim = false;
        newlines = 0;
        var n = text.Length;
        var k = start;
        var dollars = 0;
        var ats = 0;
        while (k < n && (text[k] == '$' || text[k] == '@'))
        {
            if (text[k] == '$')
            {
                dollars++;
            }
            else
            {
                ats++;
            }

            k++;
        }

        if (k >= n || text[k] != '"')
        {
            return false;
        }

        interpolated = dollars > 0;
        verbatim = ats > 0;
        var quotes = 0;
        while (k + quotes < n && text[k + quotes] == '"')
        {
            quotes++;
        }

        var sb = new StringBuilder();
        var holes = new StringBuilder();
        if (quotes >= 3 && ats == 0)
        {
            // raw string literal: """ ... """ (more quotes allowed). Interpolation holes are not parsed; they stay in the text.
            var open = k + quotes;
            var closer = new string('"', quotes);
            var close = text.IndexOf(closer, open, StringComparison.Ordinal);
            if (close < 0)
            {
                close = n;
            }

            content = text[open..close];
            newlines = content.Count(ch => ch == '\n');
            end = Math.Min(close + quotes, n);
            while (end < n && text[end] == '"')
            {
                end++;
            }

            verbatim = true;
            return true;
        }

        k++;
        while (k < n)
        {
            var ch = text[k];
            if (verbatim)
            {
                if (ch == '"')
                {
                    if (k + 1 < n && text[k + 1] == '"')
                    {
                        sb.Append("\"\"");
                        k += 2;
                        continue;
                    }

                    break;
                }
            }
            else
            {
                if (ch == '\\' && k + 1 < n)
                {
                    sb.Append(ch).Append(text[k + 1]);
                    k += 2;
                    continue;
                }

                if (ch == '"' || ch == '\n')
                {
                    break;
                }
            }

            if (interpolated && ch == '{')
            {
                if (k + 1 < n && text[k + 1] == '{')
                {
                    sb.Append("{{");
                    k += 2;
                    continue;
                }

                var depth = 1;
                k++;
                while (k < n && depth > 0)
                {
                    var h = text[k];
                    if (h == '\n')
                    {
                        newlines++;
                    }
                    else if (h == '"')
                    {
                        // a string written inside the hole: keep its words, so that $"{(on ? "start" : "stop")}" does not hide them
                        k++;
                        var inner = k;
                        while (k < n && text[k] != '"')
                        {
                            if (text[k] == '\\')
                            {
                                k++;
                            }

                            k++;
                        }

                        holes.Append(text, inner, Math.Min(k, n) - inner).Append('\n');
                    }
                    else if (h == '{')
                    {
                        depth++;
                    }
                    else if (h == '}')
                    {
                        depth--;
                    }

                    k++;
                }

                sb.Append("{}");
                continue;
            }

            if (ch == '\n')
            {
                newlines++;
            }

            sb.Append(ch);
            k++;
        }

        content = sb.ToString();
        hole = holes.ToString();
        end = Math.Min(k + 1, n);
        return true;
    }

    // ---------------------------------------------------------------- regions

    private static void FindRegions(Source src)
    {
        foreach (Match m in StringEntryToken.Matches(src.Flat))
        {
            if (RegionFrom(src.Flat, m.Index, tableDeclaration: true) is { } end)
            {
                src.Tables.Add((src.LineOf(m.Index), src.LineOf(end)));
            }
        }

        foreach (Match m in JaMethod.Matches(src.Flat))
        {
            if (RegionFrom(src.Flat, m.Index + m.Length - 1, tableDeclaration: false) is { } end)
            {
                src.JaMethods.Add((src.LineOf(m.Index), src.LineOf(end)));
            }
        }
    }

    /// <summary>
    /// From a declaration, the position where it ends: the ";" after "=" or "=>", or the "}" of a method body. Null when it is not a declaration with a value
    /// (a parameter, a local, a "new List&lt;StringEntry&gt;()"): those open no region, so a method that merely takes a StringEntry cannot hide its body.
    /// </summary>
    private static int? RegionFrom(string flat, int from, bool tableDeclaration)
    {
        var parens = 0;
        var sawParameters = false;
        for (var q = from; q < flat.Length; q++)
        {
            var ch = flat[q];
            if (ch == '(')
            {
                parens++;
                sawParameters = true;
                continue;
            }

            if (ch == ')')
            {
                if (parens == 0)
                {
                    return null;
                }

                parens--;
                continue;
            }

            if (parens > 0)
            {
                continue;
            }

            if (ch == ';')
            {
                return null;
            }

            if (ch == '=')
            {
                if (q + 1 < flat.Length && flat[q + 1] == '=')
                {
                    return null;
                }

                return EndOfStatement(flat, q + 1);
            }

            if (ch == '{')
            {
                var close = MatchBrace(flat, q);
                if (close < 0)
                {
                    return null;
                }

                if (tableDeclaration && AccessorBody.IsMatch(flat.Substring(q + 1, close - q - 1)))
                {
                    q = close;
                    continue;
                }

                return sawParameters ? close : null;
            }
        }

        return null;
    }

    private static int MatchBrace(string flat, int open)
    {
        var depth = 0;
        for (var q = open; q < flat.Length; q++)
        {
            if (flat[q] == '{')
            {
                depth++;
            }
            else if (flat[q] == '}' && --depth == 0)
            {
                return q;
            }
        }

        return -1;
    }

    private static int EndOfStatement(string flat, int from)
    {
        var depth = 0;
        for (var q = from; q < flat.Length; q++)
        {
            var ch = flat[q];
            if (ch is '(' or '[' or '{')
            {
                depth++;
            }
            else if (ch is ')' or ']' or '}')
            {
                if (--depth < 0)
                {
                    return q;
                }
            }
            else if (ch == ';' && depth == 0)
            {
                return q;
            }
        }

        return flat.Length - 1;
    }

    // ---------------------------------------------------------------- the four shapes

    private static void ScanSource(Source src, I18nFileResult result)
    {
        var literalsInPairs = ScanPairs(src, result);
        ScanJapanese(src, result, literalsInPairs);
        ScanExits(src, result);
        if (!IsFake(src.Path))
        {
            ScanDiagnostics(src, result);
        }

        foreach (var line in src.MarkerLines)
        {
            foreach (var reason in src.Markers[line])
            {
                if (!MarkerVocabulary.Contains(reason))
                {
                    result.BadMarkers.Add($"L{line}: 'i18n-ok: {(reason == "(no colon)" ? "" : reason)}' is not 'i18n-ok: <{string.Join("|", MarkerVocabulary)}>'");
                }
            }

            if (!src.UsedMarkerLines.Contains(line) && src.Markers[line].All(r => MarkerVocabulary.Contains(r)))
            {
                result.StaleMarkers.Add($"L{line}: 'i18n-ok' excuses nothing here. Remove it.");
            }
            else if (src.UsedMarkerLines.Contains(line) && src.Markers[line].Contains(TodoTableReason))
            {
                result.TodoTable.Add(new I18nHit(line, src.Snippet(line)));
            }
        }
    }

    /// <summary>The marker reason for text that waits to move into a table (0-A). It is counted, and the count can only go down.</summary>
    public const string TodoTableReason = "todo-table";

    /// <summary>Test doubles (Fake*.cs) speak English to nobody: shape (c) leaves them out.</summary>
    public static bool IsFake(string relativePath) =>
        Path.GetFileName(relativePath.Replace('\\', '/')).StartsWith("Fake", StringComparison.Ordinal);

    /// <summary>A valid marker on the line excuses the hit; the marker is then "used".</summary>
    private static bool Excused(Source src, int line)
    {
        if (src.Markers.TryGetValue(line, out var reasons) && reasons.Any(r => MarkerVocabulary.Contains(r)))
        {
            src.UsedMarkerLines.Add(line);
            return true;
        }

        return false;
    }

    private static string StatementPrefix(Source src, int position)
    {
        var q = position - 1;
        var limit = Math.Max(0, position - 400);
        while (q >= limit && src.Flat[q] is not (';' or '{' or '}'))
        {
            q--;
        }

        return src.Flat[(q + 1)..position];
    }

    /// <summary>True when the text is not shown: a throw, a Log/Trace/Debug call, or an attribute argument.</summary>
    private static bool Hidden(Source src, int position)
    {
        if (HiddenStatement.IsMatch(StatementPrefix(src, position)))
        {
            return true;
        }

        var line = src.LineOf(position);
        var start = src.LineStarts[line - 1];
        var end = line < src.LineStarts.Length ? src.LineStarts[line] : src.Flat.Length;
        var text = src.Flat[start..end];
        return AttributeLine.IsMatch(text) && !IndexerAssign.IsMatch(text);
    }

    private static int PositionOf(Source src, I18nLiteral literal) => src.Flat.IndexOf(LiteralOpen + literal.Index.ToString() + LiteralClose, StringComparison.Ordinal);

    private static HashSet<int> ScanPairs(Source src, I18nFileResult result)
    {
        var inPairs = new HashSet<int>();
        void Take(int japaneseIndex, int latinIndex, int position)
        {
            var first = src.Literals[japaneseIndex];
            var second = src.Literals[latinIndex];
            if (!HasNonLatin(first.Text) || HasNonLatin(second.Text) || !Latin.IsMatch(second.Text))
            {
                return;
            }

            if (Source.In(src.Tables, first.Line) || Hidden(src, position) || !inPairs.Add(first.Index))
            {
                return;
            }

            if (!Excused(src, first.Line))
            {
                result.Pairs.Add(new I18nHit(first.Line, src.Snippet(first.Line)));
            }
        }

        foreach (Match m in PairShape.Matches(src.Flat))
        {
            Take(int.Parse(m.Groups["a"].Value), int.Parse(m.Groups["b"].Value), m.Index);
        }

        foreach (Match m in PairReverse.Matches(src.Flat))
        {
            Take(int.Parse(m.Groups["a"].Value), int.Parse(m.Groups["b"].Value), m.Index);
        }

        return inPairs;
    }

    private static int JapaneseLines(I18nLiteral literal) =>
        literal.Text.Split('\n').Count(l => NonLatin.IsMatch(l)) + literal.Hole.Split('\n').Count(l => NonLatin.IsMatch(l));

    private static void ScanJapanese(Source src, I18nFileResult result, HashSet<int> inPairs)
    {
        foreach (var literal in src.Literals)
        {
            var lines = JapaneseLines(literal);
            if (lines == 0 || Source.In(src.Tables, literal.Line) || inPairs.Contains(literal.Index))
            {
                continue;
            }

            if (Hidden(src, PositionOf(src, literal)) || Excused(src, literal.Line))
            {
                continue;
            }

            // The Japanese half of a Ja()/En() pair of methods is a bilingual location (shape d), not a stray literal (shape a).
            var target = Source.In(src.JaMethods, literal.Line) ? result.Pairs : result.Japanese;
            target.Add(new I18nHit(literal.Line, src.Snippet(literal.Line), lines));
        }
    }

    private static bool IsCompared(Source src, I18nLiteral literal)
    {
        var position = PositionOf(src, literal);
        if (position < 0)
        {
            return false;
        }

        var token = LiteralOpen + literal.Index.ToString() + LiteralClose;
        var before = src.Flat[Math.Max(0, position - 12)..position];
        var after = src.Flat[(position + token.Length)..Math.Min(src.Flat.Length, position + token.Length + 12)];
        return ComparedBefore.IsMatch(before) || ComparedAfter.IsMatch(after);
    }

    private static void ScanExits(Source src, I18nFileResult result)
    {
        // one literal is one exit: Items.Add(new ToolStripMenuItem("Copy")) is a single hit, found by the outer sink first.
        var claimed = new HashSet<int>();
        var found = new List<(int Index, int Length, ExitSink Sink)>();
        foreach (var sink in ExitSinks)
        {
            if (!InScope(sink.Scope, src.Path))
            {
                continue;
            }

            foreach (Match m in sink.Pattern.Matches(src.Flat))
            {
                found.Add((m.Index, m.Length, sink));
            }
        }

        foreach (var (index, length, sink) in found.OrderBy(f => f.Index).ThenByDescending(f => f.Length))
        {
            var line = src.LineOf(index);
            if (Source.In(src.Tables, line) || Hidden(src, index))
            {
                continue;
            }

            var span = sink.IsCall ? CallSpan(src.Flat, index + length) : AssignSpan(src.Flat, index + length);
            var console = sink.Scope == ExitScope.Console;
            bool Words(I18nLiteral l) => Latin.IsMatch(console ? ProgramLead.Replace(HoleBlock.Replace(l.Text, " "), string.Empty) : l.Text) || HoleWords(l).Count > 0;
            if (FirstLiteral(src, span, l => Words(l) && !KeyShape.IsMatch(l.Text) && !NotProse.IsMatch(l.Text) && !IsCompared(src, l), claimed) is null)
            {
                continue;
            }

            if (!Excused(src, line))
            {
                result.Exits.Add(new I18nHit(line, src.Snippet(line)));
            }
        }
    }

    private static void ScanDiagnostics(Source src, I18nFileResult result)
    {
        var claimed = new HashSet<int>();
        var sinks = new List<(int Index, int Length, int Kind)>();
        foreach (Match m in DiagnosticCall.Matches(src.Flat))
        {
            sinks.Add((m.Index, m.Length, 0));
        }

        foreach (Match m in DiagnosticAssign.Matches(src.Flat))
        {
            sinks.Add((m.Index, m.Length, 1));
        }

        foreach (Match m in DiagnosticNamed.Matches(src.Flat))
        {
            sinks.Add((m.Index, m.Length, 2));
        }

        foreach (var (index, length, kind) in sinks.OrderBy(s => s.Index))
        {
            var line = src.LineOf(index);
            if (Source.In(src.Tables, line) || Hidden(src, index))
            {
                continue;
            }

            var span = kind == 0 ? CallSpan(src.Flat, index + length) : kind == 1 ? AssignSpan(src.Flat, index + length) : NamedSpan(src.Flat, index + length);
            var found = FirstLiteral(src, span, l => !HasNonLatin(l.Text) && WordCount(l.Text) + HoleWords(l).Sum(WordCount) >= 3 && !KeyShape.IsMatch(l.Text) && !NotProse.IsMatch(l.Text), claimed);
            if (found is null)
            {
                continue;
            }

            if (!Excused(src, line) && !Excused(src, found.Line))
            {
                result.Diagnostics.Add(new I18nHit(line, src.Snippet(line)));
            }
        }
    }

    /// <summary>The first literal in the span that passes the test, outside calls that only carry keys (Strings.Get, nameof, Fmt.Dict).</summary>
    private static I18nLiteral? FirstLiteral(Source src, string span, Func<I18nLiteral, bool> test, HashSet<int>? claimed)
    {
        span = StripKeyCalls(span);
        foreach (Match m in Regex.Matches(span, "\u0001(\\d+)\u0002"))
        {
            var literal = src.Literals[int.Parse(m.Groups[1].Value)];
            if (claimed is not null && claimed.Contains(literal.Index))
            {
                continue;
            }

            if (test(literal))
            {
                claimed?.Add(literal.Index);
                return literal;
            }
        }

        return null;
    }

    private static string StripKeyCalls(string span)
    {
        while (true)
        {
            var m = KeyCall.Match(span);
            if (!m.Success)
            {
                return span;
            }

            var depth = 1;
            var q = m.Index + m.Length;
            while (q < span.Length && depth > 0)
            {
                if (span[q] == '(')
                {
                    depth++;
                }
                else if (span[q] == ')')
                {
                    depth--;
                }

                q++;
            }

            span = span[..m.Index] + span[q..];
        }
    }

    /// <summary>After "(": up to the matching ")".</summary>
    private static string CallSpan(string flat, int from)
    {
        var depth = 1;
        var q = from;
        while (q < flat.Length && depth > 0 && q - from < 4000)
        {
            if (flat[q] is '(' or '[' or '{')
            {
                depth++;
            }
            else if (flat[q] is ')' or ']' or '}')
            {
                depth--;
            }

            q++;
        }

        return flat[from..Math.Max(from, q - 1)];
    }

    /// <summary>After "=": up to the ";" or "," that ends it, or the bracket that closes the initializer around it.</summary>
    private static string AssignSpan(string flat, int from)
    {
        var depth = 0;
        var q = from;
        while (q < flat.Length && q - from < 4000)
        {
            var ch = flat[q];
            if (ch is '(' or '[' or '{')
            {
                depth++;
            }
            else if (ch is ')' or ']' or '}')
            {
                if (--depth < 0)
                {
                    break;
                }
            }
            else if (depth == 0 && ch is ';' or ',')
            {
                break;
            }

            q++;
        }

        return flat[from..q];
    }

    /// <summary>After "detail:": up to the "," or ")" that ends the argument.</summary>
    private static string NamedSpan(string flat, int from) => AssignSpan(flat, from);

    // ---------------------------------------------------------------- XAML

    /// <summary>
    /// A XAML page shows words in attributes (Text, Content, ToolTip, Header, Title, Watermark, Label, AutomationProperties.Name) and between tags
    /// (&lt;TextBlock&gt;Hello&lt;/TextBlock&gt;). A value in Latin letters is shape (b); a value in Japanese (or another script) is shape (a).
    /// A marker is a comment on the same line that starts with i18n-ok: reason.
    /// </summary>
    private static void ScanXaml(string path, string text, I18nFileResult result)
    {
        text = text.Replace("\r\n", "\n");
        var lines = text.Split('\n');
        var used = new HashSet<int>();
        var markerLines = new SortedDictionary<int, string>();
        foreach (Match c in XamlComment.Matches(text))
        {
            var m = XamlMarker.Match(c.Value);
            if (m.Success)
            {
                var line = LineAt(text, c.Index);
                markerLines[line] = m.Groups["colon"].Value.Length == 0 ? "(no colon)" : m.Groups["reason"].Value;
            }
        }

        // a comment shows nothing: blank it (keeping its newlines) so that a commented-out Text="..." is not counted.
        var body = XamlComment.Replace(text, c => new string('\n', c.Value.Count(ch => ch == '\n')));

        void Take(int line, string value)
        {
            if (value.StartsWith('{') || KeyShape.IsMatch(value) || NotProse.IsMatch(value))
            {
                return;
            }

            var target = HasNonLatin(value) ? result.Japanese : Latin.IsMatch(value) ? result.Exits : null;
            if (target is null)
            {
                return;
            }

            if (markerLines.TryGetValue(line, out var reason) && MarkerVocabulary.Contains(reason))
            {
                used.Add(line);
                return;
            }

            target.Add(new I18nHit(line, lines[line - 1].Trim()));
        }

        foreach (Match m in XamlAttribute.Matches(body))
        {
            Take(LineAt(body, m.Index), XamlEntity.Replace(m.Groups["value"].Value, " ").Trim());
        }

        foreach (Match m in XamlElementText.Matches(body))
        {
            var group = m.Groups["value"];
            var lead = group.Value.Length - group.Value.TrimStart().Length;
            Take(LineAt(body, group.Index + lead), XamlEntity.Replace(group.Value, " ").Trim());
        }

        foreach (var (line, reason) in markerLines)
        {
            if (!MarkerVocabulary.Contains(reason))
            {
                result.BadMarkers.Add($"L{line}: 'i18n-ok: {(reason == "(no colon)" ? "" : reason)}' is not 'i18n-ok: <{string.Join("|", MarkerVocabulary)}>'");
            }
            else if (!used.Contains(line))
            {
                result.StaleMarkers.Add($"L{line}: 'i18n-ok' excuses nothing here. Remove it.");
            }
            else if (reason == TodoTableReason)
            {
                result.TodoTable.Add(new I18nHit(line, lines[line - 1].Trim()));
            }
        }
    }

    private static int LineAt(string text, int position)
    {
        var line = 1;
        for (var i = 0; i < position && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }
}
