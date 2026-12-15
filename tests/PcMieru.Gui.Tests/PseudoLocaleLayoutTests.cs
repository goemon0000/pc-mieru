using System.Text.RegularExpressions;
using Xunit.Abstractions;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The pseudo-locale walk: every screen of the app (each page, each tab of Checks, every window it opens) is built under <see cref="Language.Qps"/> (accented, 40 percent longer, in
/// brackets) at 100 and 150 percent DPI, in the light and the dark theme, at the usual window size and at the smallest one the user can make. Text that is cut off (to "...", at an edge,
/// wrapped taller than its room) or that sticks out of the part it is in is collected, with the text the custom-drawn parts hand to the screen (see <see cref="DrawnText"/>).
///
/// What is found is a ratchet, keyed by part and kind of cut (never by text or pixel, so a ticking clock does not move it): a cut that is not in the lists below is red (it is new: fix it or,
/// when it cannot be fixed now, add it), and a listed cut that is no longer found is red too ("lower it": remove it, so the next one cannot hide behind the room it left).
/// The same screens in English are walked as the baseline: a cut that English has too is in <see cref="AlsoInEnglish"/> (it is not the pseudo-locale's doing, but a longer language only
/// makes it worse), the rest is in <see cref="QpsOnly"/>.
///
/// A part nobody named ("ToneLabel:") is many parts under one key, so its lines carry how many there are ("... x7"), and English and Qps are compared by that number: English 7 and Qps 12 is
/// "x7" in <see cref="AlsoInEnglish"/> and "x5" in <see cref="QpsOnly"/>.
///
/// What this does not see: Qps is 1.4 times as many characters, not 1.4 times as many pixels (the accented letters and the brackets are about as wide as the plain ones, a narrow letter such
/// as "i" is as long as a wide one), and no CJK, Cyrillic or Hangul text is walked; those are the next steps (a pseudo CJK pass, the real languages).
/// </summary>
public sealed class PseudoLocaleLayoutTests(ITestOutputHelper output)
{
    /// <summary>"dpi size screen part | kind": cut off under Qps and not in English at the same size and theme.</summary>
    private static readonly string[] QpsOnly =
    [
        "100 min checks/history GridView:checksHistoryList | cut to an ellipsis",
        "100 min checks/record RunSummaryGrid:recordSummary | rectangle that ends",
        "100 min checks/record ToggleButton:recordLegacy | sticks out of",
        "100 min hardware Button:partsBuildCode | sticks out of",
        "100 min performance ToneLabel: | cut to an ellipsis x5",
        "100 min processes Button:detailEnd | cut to an ellipsis",
        "100 min processes GridView:processList | cut to an ellipsis",
        "100 min users GridView:userList | cut to an ellipsis",
        "100 std checks/history GridView:checksHistoryList | cut to an ellipsis",
        "100 std hardware GridView:partsGrid | cut to an ellipsis",
        "100 std overview MetricCard:cardCpu | cut to an ellipsis",
        "100 std overview MetricCard:cardNetwork | cut to an ellipsis",
        "100 std processes GridView:processList | cut to an ellipsis",
        "150 min checks/load Button:checksLoadStart | sticks out of",
        "150 min checks/record RunSummaryGrid:recordSummary | rectangle that ends",
        "150 min hardware Button:partsBuildCode | sticks out of",
        "150 min performance ToneLabel: | cut to an ellipsis x5",
        "150 min performance ToneLabel:perfDetail | sticks out of",
        "150 min processes Button:detailWeb | cut to an ellipsis",
        "150 min users GridView:userList | cut to an ellipsis",
        "150 std overview MetricCard:cardNetwork | cut to an ellipsis",
        "150 std startup GridView:startupList | rectangle that ends",
        "150 std users GridView:userList | cut to an ellipsis",
        "150m min checks/load Button:checksLoadStart | sticks out of",
        "150m min checks/record RunSummaryGrid:recordSummary | rectangle that ends",
        "150m min hardware Button:partsBuildCode | sticks out of",
        "150m min performance ToneLabel: | cut to an ellipsis x5",
        "150m min processes Button:detailWeb | cut to an ellipsis",
        "150m min users GridView:userList | cut to an ellipsis",
        "150m std overview MetricCard:cardNetwork | cut to an ellipsis",
        "150m std startup GridView:startupList | rectangle that ends",
        "150m std users GridView:userList | cut to an ellipsis",
    ];

    /// <summary>"dpi size screen part | kind": cut off in English as well (found under Qps too, where it is the same cut or a worse one).</summary>
    private static readonly string[] AlsoInEnglish =
    [
        "100 min checks/history GridView:checksHistoryList | rectangle that ends",
        "100 min checks/load Button:checksLoadStart | sticks out of",
        "100 min checks/load Button:checksLoadStop | sticks out of",
        "100 min hardware GridView:partsGrid | cut to an ellipsis",
        "100 min hardware GridView:partsGrid | rectangle that ends",
        "100 min overview MetricCard:cardCpu | cut to an ellipsis",
        "100 min overview MetricCard:cardDisk | cut to an ellipsis",
        "100 min overview MetricCard:cardGpu | cut to an ellipsis",
        "100 min overview MetricCard:cardMemory | cut to an ellipsis",
        "100 min overview MetricCard:cardNetwork | cut to an ellipsis",
        "100 min overview ToggleButton:overviewRankCpu | sticks out of",
        "100 min overview ToggleButton:overviewRankMemory | sticks out of",
        "100 min overview ToneLabel:overviewTopHint | sticks out of",
        "100 min performance ToneLabel: | cut to an ellipsis x10",
        "100 min performance ToneLabel:perfDetail | sticks out of",
        "100 min performance WrapLabel: | needs x1",
        "100 min performance WrapLabel:cpuLiveRows | needs",
        "100 min processes Button:detailFolder | cut to an ellipsis",
        "100 min processes Button:detailFolder | sticks out of",
        "100 min processes Button:detailWeb | cut to an ellipsis",
        "100 min processes Button:detailWeb | sticks out of",
        "100 min processes GridView:processList | rectangle that ends",
        "100 min services GridView:serviceList | rectangle that ends",
        "100 min startup GridView:startupList | rectangle that ends",
        "100 min users GridView:userList | rectangle that ends",
        "100 std performance WrapLabel: | needs x1",
        "100 std startup GridView:startupList | cut to an ellipsis",
        "150 min checks/history GridView:checksHistoryList | rectangle that ends",
        "150 min checks/load Button:checksLoadStop | sticks out of",
        "150 min hardware GridView:partsGrid | rectangle that ends",
        "150 min overview GridView:overviewTop | rectangle that ends",
        "150 min overview MetricCard:cardCpu | cut to an ellipsis",
        "150 min overview MetricCard:cardDisk | cut to an ellipsis",
        "150 min overview MetricCard:cardGpu | cut to an ellipsis",
        "150 min overview MetricCard:cardMemory | cut to an ellipsis",
        "150 min overview MetricCard:cardNetwork | cut to an ellipsis",
        "150 min overview ToggleButton:overviewRankMemory | sticks out of",
        "150 min overview ToneLabel:overviewTopHint | sticks out of",
        "150 min performance ToneLabel: | cut to an ellipsis x7",
        "150 min performance ToneLabel:perfNote | needs",
        "150 min performance WrapLabel:cpuLiveRows | needs",
        "150 min processes Button:detailFolder | cut to an ellipsis",
        "150 min processes Button:detailFolder | sticks out of",
        "150 min processes Button:detailWeb | sticks out of",
        "150 min services GridView:serviceList | rectangle that ends",
        "150 min startup GridView:startupList | rectangle that ends",
        "150 min users GridView:userList | rectangle that ends",
        "150 std hardware GridView:partsGrid | cut to an ellipsis",
        "150 std performance WrapLabel: | needs x1",
        "150 std processes GridView:processList | rectangle that ends",
        "150 std startup GridView:startupList | cut to an ellipsis",
        "150 std users GridView:userList | rectangle that ends",
        "150m min checks/history GridView:checksHistoryList | rectangle that ends",
        "150m min checks/load Button:checksLoadStop | sticks out of",
        "150m min hardware GridView:partsGrid | rectangle that ends",
        "150m min overview GridView:overviewTop | rectangle that ends",
        "150m min overview MetricCard:cardCpu | cut to an ellipsis",
        "150m min overview MetricCard:cardDisk | cut to an ellipsis",
        "150m min overview MetricCard:cardGpu | cut to an ellipsis",
        "150m min overview MetricCard:cardMemory | cut to an ellipsis",
        "150m min overview MetricCard:cardNetwork | cut to an ellipsis",
        "150m min overview ToggleButton:overviewRankMemory | sticks out of",
        "150m min overview ToneLabel:overviewTopHint | sticks out of",
        "150m min performance ToneLabel: | cut to an ellipsis x7",
        "150m min performance ToneLabel:perfNote | needs",
        "150m min performance WrapLabel:cpuLiveRows | needs",
        "150m min processes Button:detailFolder | cut to an ellipsis",
        "150m min processes Button:detailFolder | sticks out of",
        "150m min processes Button:detailWeb | sticks out of",
        "150m min services GridView:serviceList | rectangle that ends",
        "150m min startup GridView:startupList | rectangle that ends",
        "150m min users GridView:userList | rectangle that ends",
        "150m std hardware GridView:partsGrid | cut to an ellipsis",
        "150m std performance WrapLabel: | needs x1",
        "150m std processes GridView:processList | rectangle that ends",
        "150m std startup GridView:startupList | cut to an ellipsis",
        "150m std users GridView:userList | rectangle that ends",
    ];

    /// <summary>
    /// "100" and "150": the window is made at that DPI (what is made later is born at it). "150m": every page is made at 100 percent and the window then moves to 150 (what a window dragged to
    /// a denser monitor looks like: the parts are rescaled, not made again).
    /// </summary>
    // The lists below were recorded with the fonts of the development PC. The GitHub runner has other fonts and metrics (about 20 more cuts, taller lines), so this is run by hand before a release:
    // dotnet test tests/PcMieru.Gui.Tests -c Release --filter FullyQualifiedName~PseudoLocaleLayoutTests
    [Trait("Category", "RealMachine")]
    [Theory]
    [InlineData(100, false)]
    [InlineData(150, false)]
    [InlineData(150, true)]
    public void Cut_off_text_under_Qps_stays_within_the_known_lists(int dpi, bool movedFrom100)
    {
        var scene = movedFrom100 ? dpi + "m" : dpi.ToString();
        // On a thread of its own (STA, with no window and no setting left by an earlier test); the process-wide part of the DPI emulation is handled in the rig.
        OnFreshThread(() => Ui.Run(_ =>
        {
            // The most of each (screen, key) over the two themes, in Qps and in English.
            var qpsCounts = new Dictionary<(string Where, string Key), int>();
            var englishCounts = new Dictionary<(string Where, string Key), int>();
            var drawn = 0;
            foreach (var dark in new[] { false, true })
            {
                var theme = dark ? ThemeMode.Dark : ThemeMode.Light;
                var english = Walk(Language.En, theme, dpi, movedFrom100);
                var qps = Walk(Language.Qps, theme, dpi, movedFrom100);
                Assert.Equal(english.Keys.Order(StringComparer.Ordinal), qps.Keys.Order(StringComparer.Ordinal));
                foreach (var (where, found) in qps)
                {
                    drawn += found.Drawn;
                    Merge(qpsCounts, where, found);
                    Merge(englishCounts, where, english[where]);
                }
            }

            // Looked at something: the custom-drawn parts handed their text over (a walk that paints nothing finds nothing).
            Assert.True(drawn > 1000, "the walk drew only " + drawn + " texts");
            var (qpsOnly, both) = Split(scene, qpsCounts, englishCounts);
            var problems = new[]
            {
                Report("Qps only", qpsOnly, QpsOnly.Where(l => l.StartsWith(scene + " ", StringComparison.Ordinal))),
                Report("also in English", both, AlsoInEnglish.Where(l => l.StartsWith(scene + " ", StringComparison.Ordinal))),
            };
            Assert.True(problems.All(static p => p.Length == 0), string.Join(Environment.NewLine, problems.Where(static p => p.Length > 0)));
        }));
    }

    [Fact]
    public void A_line_of_a_list_names_its_part_or_counts_the_parts_under_it()
    {
        // "ToneLabel: | cut to an ellipsis" with nothing more would stand for any number of labels (the eighth would hide behind the seven): an unnamed part has "x<count>", a named one has none.
        var counted = new Regex(" x[1-9][0-9]*$");
        foreach (var line in QpsOnly.Concat(AlsoInEnglish))
        {
            var part = line.Split(' ')[3];
            var named = !ScreenFindings.IsUnnamed(part);
            Assert.True(named != counted.IsMatch(line), (named ? "a named part has no count: " : "an unnamed part has to say how many: ") + line);
        }
    }

    [Fact]
    public void Unnamed_parts_are_counted_and_English_and_Qps_are_compared_by_the_count()
    {
        var findings = new ScreenFindings();
        for (var i = 0; i < 12; i++)
        {
            findings.Add(new SmokeFinding("ToneLabel:", ClipKind.DrawnEllipsisCut, "a cut"));
        }

        findings.Add(new SmokeFinding("Button:one", ClipKind.SticksOut, "out"));
        findings.Add(new SmokeFinding("Button:one", ClipKind.SticksOut, "out again"));
        Assert.Equal(12, findings.Counts["ToneLabel: | cut to an ellipsis"]);
        Assert.Equal(1, findings.Counts["Button:one | sticks out of"]);
        Assert.Equal("ToneLabel: | cut to an ellipsis x12", ScreenFindings.Line("ToneLabel: | cut to an ellipsis", 12));
        Assert.Equal("Button:one | sticks out of", ScreenFindings.Line("Button:one | sticks out of", 1));

        // English 7, Qps 12: seven are in English as well, the five more are the pseudo-locale's; a named part that English has too is in English's list only.
        var qps = new Dictionary<(string, string), int> { [("overview", "ToneLabel: | cut to an ellipsis")] = 12, [("overview", "Button:one | sticks out of")] = 1, [("users", "Button:two | sticks out of")] = 1 };
        var english = new Dictionary<(string, string), int> { [("overview", "ToneLabel: | cut to an ellipsis")] = 7, [("overview", "Button:one | sticks out of")] = 1 };
        var (qpsOnly, both) = Split("100", qps, english);
        Assert.Equal(["100 overview ToneLabel: | cut to an ellipsis x5", "100 users Button:two | sticks out of"], qpsOnly);
        Assert.Equal(["100 overview Button:one | sticks out of", "100 overview ToneLabel: | cut to an ellipsis x7"], both);
    }

    private static void Merge(Dictionary<(string Where, string Key), int> into, string where, ScreenFindings found)
    {
        foreach (var (key, count) in found.Counts)
        {
            into[(where, key)] = Math.Max(into.GetValueOrDefault((where, key)), count);
        }
    }

    /// <summary>The lines of the two lists: what Qps has beyond what English has under the same key (the count of the keys of unnamed parts), and what both have.</summary>
    private static (SortedSet<string> QpsOnly, SortedSet<string> Both) Split(string scene, IReadOnlyDictionary<(string Where, string Key), int> qps, IReadOnlyDictionary<(string Where, string Key), int> english)
    {
        var qpsOnly = new SortedSet<string>(StringComparer.Ordinal);
        var both = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var ((where, key), count) in qps)
        {
            var inEnglish = english.GetValueOrDefault((where, key));
            if (count > inEnglish)
            {
                qpsOnly.Add($"{scene} {where} " + ScreenFindings.Line(key, count - inEnglish));
            }

            if (Math.Min(count, inEnglish) > 0)
            {
                both.Add($"{scene} {where} " + ScreenFindings.Line(key, Math.Min(count, inEnglish)));
            }
        }

        return (qpsOnly, both);
    }

    internal static void OnFreshThread(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>Every page and every window, in one language, theme and DPI: the usual window size, then the smallest. The key is "size screen".</summary>
    private static Dictionary<string, ScreenFindings> Walk(Language language, ThemeMode theme, int dpi, bool movedFrom100)
    {
        using var rig = new QpsRig(language, theme, movedFrom100 ? 100 : dpi);
        if (movedFrom100)
        {
            PseudoLocaleWalk.Visit(rig);
            rig.MoveTo(dpi);
        }

        Assert.Equal(96 * dpi / 100, rig.Form.DeviceDpi);
        Assert.Equal(language, Strings.Current);
        if (language == Language.Qps)
        {
            // The walk is in the pseudo-locale (every text in brackets), not in a language that happens to fit.
            Assert.StartsWith("[", Strings.Get("gui.common.close"), StringComparison.Ordinal);
        }

        var all = new Dictionary<string, ScreenFindings>(StringComparer.Ordinal);
        foreach (var (screen, found) in PseudoLocaleWalk.All(rig))
        {
            all["std " + screen] = found;
        }

        // The windows the app opens are made at the DPI they are shown at either way (they are moved there after they are shown), so the moved scene does not walk them again.
        foreach (var (name, found) in movedFrom100 ? new Dictionary<string, ScreenFindings>() : PseudoLocaleDialogs.All(rig, dpi))
        {
            all["std " + name] = found;
        }

        rig.Shrink();
        foreach (var (screen, found) in PseudoLocaleWalk.All(rig))
        {
            all["min " + screen] = found;
        }

        foreach (var (screen, found) in all.Where(static p => !p.Key.EndsWith("shell", StringComparison.Ordinal) && !p.Key.Contains("dialog/", StringComparison.Ordinal)))
        {
            Assert.True(found.Drawn > 0, screen + " drew no text");
        }

        return all;
    }

    private string Report(string what, IReadOnlySet<string> actual, IEnumerable<string> known)
    {
        var knownSet = known.ToHashSet(StringComparer.Ordinal);
        output.WriteLine($"{what}: {actual.Count} found, {knownSet.Count} known");
        foreach (var line in actual)
        {
            output.WriteLine("        \"" + line + "\",");
        }

        var added = actual.Where(l => !knownSet.Contains(l)).ToList();
        var gone = knownSet.Where(l => !actual.Contains(l)).ToList();
        var text = string.Empty;
        if (added.Count > 0)
        {
            text += $"{what}: {added.Count} new cut-off(s) (the cap is {knownSet.Count}, now {actual.Count}); fix them or add them to the list:\n" + string.Join("\n", added) + "\n";
        }

        if (gone.Count > 0)
        {
            text += $"{what}: {gone.Count} listed cut-off(s) are fixed (the cap is {knownSet.Count}, now {actual.Count}); lower it, remove from the list:\n" + string.Join("\n", gone) + "\n";
        }

        return text;
    }
}
