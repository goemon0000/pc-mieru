namespace PcMieru.Gui.Tests;

/// <summary>
/// The performance page of the CPU in the smallest window the user can make (the minimum size of the window, 480 logical pixels high): the bar, the statistics rows (up to <c>PerfMetrics.MaxStats</c> / 2 rows of
/// 24 logical pixels), the note and the live panel are stacked under the graph. The graph keeps its own minimum height and is not cut off, and the statistics stay inside the page (at 100 percent; see the note on the theory for 150).
/// </summary>
public sealed class PerformanceSmallestWindowTests
{
    [Theory]
    // 150 percent is not run: QpsRig.EmulateDpi caps the window to the work area, so on a runner with a small screen the window cannot reach the real minimum size at 150 percent (the CI runner got a 82 px wide page room there).
    [InlineData(100)]
    public void The_cpu_page_in_the_smallest_window_keeps_its_graph_at_the_minimum_and_its_statistics_inside(int dpiPercent)
    {
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            using var rig = new QpsRig(Language.En, ThemeMode.Light, dpiPercent);
            rig.Shrink();
            rig.Context.Navigate("performance", argument: "cpu");
            var page = Assert.IsType<PerformancePage>(rig.Form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => page.CpuLive is not null && page.ShownStats.Count > 0), "the CPU page never showed its statistics");
            var right = Assert.IsType<Panel>(Assert.Single(page.Controls.Find("perfRight", true)));
            var stats = Assert.IsType<TableLayoutPanel>(Assert.Single(page.Controls.Find("perfStats", true)));
            Ui.Settle(() => string.Join("|", page.Graphs.Select(g => g.Bounds.ToString())) + "|" + stats.Bounds + "|" + right.Size + "|" + page.CpuLive!.Bounds);

            var host = Assert.IsType<TableLayoutPanel>(Assert.Single(page.Controls.Find("perfGraphs", true)));
            var head = Assert.Single(page.Controls.Find("perfHead", true));
            var live = page.CpuLive!;
            var hostReport = $"graphs host {host.Bounds}, head {head.Bounds}, cpuLive {live.Bounds}, page room {right.ClientSize}";
            Assert.True(host.Height > 0, $"the container of the graphs collapsed ({hostReport})");
            Assert.True(live.Top >= head.Bottom, $"the live CPU panel overlaps the header ({hostReport})");
            Assert.True(live.Top >= host.Bottom, $"the live CPU panel overlaps the graphs ({hostReport})");

            var dpi = rig.Form.DeviceDpi;
            var minimumHeight = (int)Math.Round(80 * dpi / 96.0);
            var room = right.RectangleToScreen(right.ClientRectangle);
            var report = $"{dpiPercent}%: window {rig.Form.Size}, page room {right.ClientSize}, stats {stats.Bounds}, cpuLive {page.CpuLive!.Bounds}";
            foreach (var graph in page.Graphs.Where(static g => g.Visible))
            {
                Assert.True(graph.Height >= minimumHeight, $"{graph.Name} is {graph.Height}px high, its minimum is {minimumHeight}px ({report})");
                var onScreen = graph.RectangleToScreen(graph.ClientRectangle);
                Assert.True(room.Contains(onScreen), $"{graph.Name} {onScreen} sticks out of the page's room {room} ({report})");
            }

            var statsOnScreen = stats.RectangleToScreen(stats.ClientRectangle);
            Assert.True(room.Contains(statsOnScreen), $"the statistics {statsOnScreen} stick out of the page's room {room} ({report})");
            var shown = stats.Controls.OfType<Label>().Where(static l => l.Visible).ToList();
            Assert.NotEmpty(shown);
            foreach (var label in shown)
            {
                Assert.True(stats.ClientRectangle.Contains(label.Bounds), $"the statistic '{label.Text}' {label.Bounds} is outside its table {stats.ClientRectangle} ({report})");
            }
        }));
    }
}
