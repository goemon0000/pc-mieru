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
        "100 min processes Button:detailEnd | cut to an ellipsis",
        "100 min users GridView:userList | cut to an ellipsis",
        "100 std checks/history GridView:checksHistoryList | cut to an ellipsis",
        "100 std hardware GridView:partsGrid | cut to an ellipsis",
        "100 std overview MetricCard:cardCpu | cut to an ellipsis",
        "100 std overview MetricCard:cardNetwork | cut to an ellipsis",
        "100 std processes GridView:processList | cut to an ellipsis",
        "150 min checks/load Button:checksLoadStart | sticks out of",
        "150 min checks/record RunSummaryGrid:recordSummary | rectangle that ends",
        "150 min hardware Button:partsBuildCode | sticks out of",
        "150 min performance ToneLabel:perfDetail | sticks out of",
        "150 min processes Button:detailWeb | cut to an ellipsis",
        "150 min users GridView:userList | cut to an ellipsis",
        "150 std overview MetricCard:cardNetwork | cut to an ellipsis",
        "150 std startup GridView:startupList | rectangle that ends",
        "150 std users GridView:userList | cut to an ellipsis",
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
        "100 min performance ToneLabel: | cut to an ellipsis",
        "100 min performance ToneLabel:perfDetail | sticks out of",
        "100 min performance WrapLabel: | needs",
        "100 min performance WrapLabel:cpuLiveRows | needs",
        "100 min processes Button:detailFolder | cut to an ellipsis",
        "100 min processes Button:detailFolder | sticks out of",
        "100 min processes Button:detailWeb | cut to an ellipsis",
        "100 min processes Button:detailWeb | sticks out of",
        "100 min processes GridView:processList | rectangle that ends",
        "100 min services GridView:serviceList | rectangle that ends",
        "100 min startup GridView:startupList | rectangle that ends",
        "100 min users GridView:userList | rectangle that ends",
        "100 std performance WrapLabel: | needs",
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
        "150 min performance ToneLabel: | cut to an ellipsis",
        "150 min performance ToneLabel:perfNote | needs",
        "150 min performance WrapLabel:cpuLiveRows | needs",
        "150 min processes Button:detailFolder | cut to an ellipsis",
        "150 min processes Button:detailFolder | sticks out of",
        "150 min processes Button:detailWeb | sticks out of",
        "150 min services GridView:serviceList | rectangle that ends",
        "150 min startup GridView:startupList | rectangle that ends",
        "150 min users GridView:userList | rectangle that ends",
        "150 std hardware GridView:partsGrid | cut to an ellipsis",
        "150 std performance WrapLabel: | needs",
        "150 std processes GridView:processList | rectangle that ends",
        "150 std startup GridView:startupList | cut to an ellipsis",
        "150 std users GridView:userList | rectangle that ends",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    public void Cut_off_text_under_Qps_stays_within_the_known_lists(int dpi)
    {
        // On a thread of its own (STA, with no window and no setting left by an earlier test); the process-wide part of the DPI emulation is handled in the rig.
        OnFreshThread(() => Ui.Run(_ =>
        {
            var qpsOnly = new SortedSet<string>(StringComparer.Ordinal);
            var both = new SortedSet<string>(StringComparer.Ordinal);
            var drawn = 0;
            foreach (var dark in new[] { false, true })
            {
                var theme = dark ? ThemeMode.Dark : ThemeMode.Light;
                var english = Walk(Language.En, theme, dpi);
                var qps = Walk(Language.Qps, theme, dpi);
                Assert.Equal(english.Keys.Order(StringComparer.Ordinal), qps.Keys.Order(StringComparer.Ordinal));
                foreach (var (where, found) in qps)
                {
                    drawn += found.Drawn;
                    foreach (var key in found.Found.Keys)
                    {
                        var line = $"{dpi} {where} {key}";
                        (english[where].Found.ContainsKey(key) ? both : qpsOnly).Add(line);
                    }
                }
            }

            // Looked at something: the custom-drawn parts handed their text over (a walk that paints nothing finds nothing).
            Assert.True(drawn > 1000, "the walk drew only " + drawn + " texts");
            qpsOnly.ExceptWith(both);
            var problems = new[]
            {
                Report("Qps only", qpsOnly, QpsOnly.Where(l => l.StartsWith(dpi + " ", StringComparison.Ordinal))),
                Report("also in English", both, AlsoInEnglish.Where(l => l.StartsWith(dpi + " ", StringComparison.Ordinal))),
            };
            Assert.True(problems.All(static p => p.Length == 0), string.Join(Environment.NewLine, problems.Where(static p => p.Length > 0)));
        }));
    }

    private static void OnFreshThread(Action body)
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
    private static Dictionary<string, ScreenFindings> Walk(Language language, ThemeMode theme, int dpi)
    {
        using var rig = new QpsRig(language, theme, dpi);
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

        foreach (var (name, found) in PseudoLocaleDialogs.All(rig, dpi))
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
