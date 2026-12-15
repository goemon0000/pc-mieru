using System.Text.RegularExpressions;

namespace PcMieru.Core.Tests;

/// <summary>
/// 0.8.0 unit 0-E: a number and its unit shown on a screen are written through UnitText (the core.unit.* and core.fmt.* keys), so a language can change the unit and the order. This guard counts
/// the places in src/PcMieru.Gui/ that still glue a unit to a number in code (<c>+ " GB"</c>, <c>+ "/s"</c>, <c>$"{x} MB"</c>), and holds each file at a ceiling that can only go down.
/// Shaped after I18nGuardTests: more than the ceiling is red (a new literal), fewer than the ceiling is red too ("lower it", so the fixed one cannot come back), and a listed file that is gone is red.
/// The marker <c>// i18n-ok</c> does not exempt a line here: a unit that no language changes still reads through the table, which costs nothing.
/// </summary>
public class UnitLiteralGuardTests
{
    private const string Unit = @"(?:%|/s|/秒|[kKMGT]?B(?:/s)?|[kKMGT]?bps|[kKMGT]?Hz|MT/s|mV|V|W|Wh|mm|ms|bit|rpm|°C|fps)";

    /// <summary>A literal that is only a unit, added to something: <c>x + " GB"</c>, <c>x + "/s"</c>, <c>"MB" + x</c>.</summary>
    private static readonly Regex Concatenated = new(@"\+\s*\$?""\s?" + Unit + @"""|""\s?" + Unit + @"""\s*\+", RegexOptions.CultureInvariant);

    /// <summary>A unit right after a hole of an interpolated string: <c>$"{x:0.00} MB/s"</c>.</summary>
    private static readonly Regex Interpolated = new(@"\$""[^""]*\}\s?" + Unit + @"(?![A-Za-z])", RegexOptions.CultureInvariant);

    /// <summary>
    /// The places that wait for 0.8.x. Every file that is not listed has a ceiling of 0. The text builders (CheckFormat's byte ladder and percent, BuildCodeStrings' "GB" and "MT/s") move with their
    /// screens; the Smoke lines are the checker's own log text, not a screen.
    /// </summary>
    private static readonly Dictionary<string, int> Ceilings = new(StringComparer.Ordinal)
    {
        ["src/PcMieru.Gui/Checks/CheckFormat.cs"] = 3,
        ["src/PcMieru.Gui/Pages/BuildCodeStrings.cs"] = 3,
        ["src/PcMieru.Gui/Smoke/SmokeRun.cs"] = 1,
        ["src/PcMieru.Gui/Smoke/SmokeRun.NetMeter.cs"] = 1,
        ["src/PcMieru.Gui/Smoke/SmokeRun.Record.cs"] = 1,
    };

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

    /// <summary>The lines of one source text that glue a unit to a number. A whole-line comment is not code.</summary>
    internal static List<(int Line, string Text)> Hits(string source)
    {
        var hits = new List<(int, string)>();
        var lines = source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            if (Concatenated.IsMatch(trimmed) || Interpolated.IsMatch(trimmed))
            {
                hits.Add((i + 1, trimmed));
            }
        }

        return hits;
    }

    [Fact]
    public void Numbers_and_units_in_the_gui_are_joined_by_the_tables_and_the_leftovers_only_go_down()
    {
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, "src", "PcMieru.Gui"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Root, path).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            seen.Add(relative);
            var hits = Hits(File.ReadAllText(path));
            var allowed = Ceilings.GetValueOrDefault(relative);
            if (hits.Count > allowed)
            {
                var where = string.Join(" | ", hits.TakeLast(3).Select(h => $"L{h.Line}: {h.Text}"));
                problems.Add($"{relative}: {hits.Count} number+unit literals, at most {allowed} allowed. Write it with UnitText.With(\"core.unit...\", number) (or UnitText.PerSecond / Fmt.BytesPerSecond). Last: {where}");
            }
            else if (hits.Count < allowed)
            {
                problems.Add($"{relative}: {hits.Count} number+unit literals left, the list says {allowed}. Lower it in UnitLiteralGuardTests.Ceilings (remove the line at 0) so it cannot come back.");
            }
        }

        foreach (var file in Ceilings.Keys.Where(f => !seen.Contains(f)))
        {
            problems.Add($"{file}: listed in UnitLiteralGuardTests.Ceilings but there is no such file. Remove the line.");
        }

        Assert.True(problems.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void No_ceiling_line_is_zero()
    {
        var zero = Ceilings.Where(p => p.Value <= 0).Select(p => p.Key).ToList();
        Assert.True(zero.Count == 0, "A ceiling of 0 is the default; delete the line: " + string.Join("; ", zero));
    }

    [Theory]
    [InlineData("var t = bytes.ToString(\"N0\") + \" B\";", 1)]
    [InlineData("var t = Fmt.Bytes(x) + \"/s\";", 1)]
    [InlineData("var t = v.ToString(\"0.0\") + \" %\";", 1)]
    [InlineData("var t = v.ToString(\"0\") + \"%\";", 1)]
    [InlineData("var t = \"VRAM \" + v + \" GB\";", 1)]
    [InlineData("var t = $\"{rate:0.00} MB/s\";", 1)]
    [InlineData("var t = $\"{x} %\";", 1)]
    [InlineData("var t = x + \" ms\";", 1)]
    [InlineData("var t = \"°C\" + x;", 1)]
    public void The_shapes_of_a_glued_unit_are_found(string line, int expected)
    {
        Assert.Equal(expected, Hits(line).Count);
    }

    [Theory]
    [InlineData("var t = UnitText.With(\"core.unit.percent\", v.ToString(\"0.0\"));")]
    [InlineData("var t = UnitText.PerSecond(Bytes(x));")]
    [InlineData("// var t = x + \" GB\";")]
    [InlineData("var t = name + \" Window\";")]
    [InlineData("var t = a + \" - \" + b;")]
    [InlineData("var t = x + \" (\" + y + \")\";")]
    [InlineData("var t = $\"{x} items\";")]
    [InlineData("var t = a + \"Bytes\";")]
    public void Other_text_is_left_alone(string line)
    {
        Assert.Empty(Hits(line));
    }
}
