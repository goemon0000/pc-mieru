using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PcMieru.Gui.Tests;

/// <summary>
/// How long the settings page takes to open from another page (owner, 12-18: it opens slowly and in steps). One run builds a window on fakes, shows
/// another page, then times <c>ShowPage("settings")</c> and what follows it: the call itself (the page is made, themed and activated), the first paint of
/// the page, and every change of the size of its grid after that (one change = one more visible step). Set PCMIERU_SETTINGS_TIMING to a file to get the
/// numbers of 1 + 5 runs written there; without it the test runs one pass and holds the open to a loose bound that only a real regression (a second of
/// work on the UI thread) passes.
/// </summary>
public class SettingsOpenTimingTests
{
    /// <summary>One run of the open: all times are milliseconds from the moment ShowPage was called.</summary>
    private sealed record Run(double CallMs, double FirstPaintMs, double LastStepMs, int Steps, int Paints, int LayoutPasses);

    private static Run OpenOnce(bool hover = false)
    {
        Run? result = null;
        Ui.Run(_ =>
        {
            var locale = Harness.Locale();
            var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            var pump = new SnapshotPump(services);
            var theme = new ThemeService(ThemeMode.Light);
            var context = new GuiContext(services, pump, theme, new GuiSettings());
            var form = new MainForm(context);
            try
            {
                form.Show();
                Assert.True(form.ShowPage("processes"));
                Ui.PumpUntil(() => false, 300);

                if (hover)
                {
                    // The pointer rests on the entry for a moment before the click (what a person does): the page is built in that time.
                    form.RestPointerOn("settings");
                    Ui.PumpUntil(() => false, 900);
                }

                var watch = Stopwatch.StartNew();
                double firstPaint = -1;
                double lastStep = 0;
                var steps = 0;
                var paints = 0;
                Assert.True(form.ShowPage("settings"));
                var call = watch.Elapsed.TotalMilliseconds;
                var page = form.PageById("settings") ?? throw new InvalidOperationException("settings page missing");
                page.Paint += (_, _) =>
                {
                    paints++;
                    if (firstPaint < 0)
                    {
                        firstPaint = watch.Elapsed.TotalMilliseconds;
                    }
                };
                var grid = page.Controls.Find("settingsGrid", true).Single();
                var last = grid.Size;
                grid.SizeChanged += (_, _) =>
                {
                    if (grid.Size != last)
                    {
                        last = grid.Size;
                        steps++;
                        lastStep = watch.Elapsed.TotalMilliseconds;
                    }
                };
                page.Invalidate(true);
                Ui.PumpUntil(() => watch.Elapsed.TotalMilliseconds > 1500, 5_000);
                result = new Run(call, firstPaint, lastStep, steps, paints, ((SettingsPage)page).LayoutPasses);
            }
            finally
            {
                form.Dispose();
                theme.Dispose();
                pump.Dispose();
                services.Dispose();
                locale.Dispose();
            }
        });
        return result ?? throw new InvalidOperationException("no result");
    }

    /// <summary>Where the call goes: the page's constructor, the theme pass over it, the host adding it, and the activation, each alone (written next to the numbers of the open).</summary>
    [Fact]
    public void The_phases_of_the_open_can_be_written_out()
    {
        var path = Environment.GetEnvironmentVariable("PCMIERU_SETTINGS_TIMING");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        var lines = new List<string> { "run,ctorMs,themeMs,addMs,activateMs,showMs" };
        for (var i = 0; i < 6; i++)
        {
            Ui.Run(_ =>
            {
                var locale = Harness.Locale();
                var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
                var pump = new SnapshotPump(services);
                var theme = new ThemeService(ThemeMode.Light);
                var context = new GuiContext(services, pump, theme, new GuiSettings());
                var host = new Panel { Size = new Size(900, 600) };
                var form = new Form { ClientSize = new Size(900, 600) };
                form.Controls.Add(host);
                try
                {
                    form.Show();
                    var watch = Stopwatch.StartNew();
                    var page = new SettingsPage(context);
                    var ctor = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    page.Visible = false;
                    page.Dock = DockStyle.Fill;
                    host.Controls.Add(page);
                    var add = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    theme.Apply(page);
                    var apply = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    var all = new Stack<Control>();
                    all.Push(page);
                    while (all.Count > 0)
                    {
                        var c = all.Pop();
                        var h = c.Handle;
                        foreach (Control child in c.Controls)
                        {
                            all.Push(child);
                        }
                    }

                    var handles = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    page.PerformLayout();
                    var layoutOnly = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    page.Visible = true;
                    page.BringToFront();
                    var show = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    page.OnActivated();
                    var activate = watch.Elapsed.TotalMilliseconds;
                    lines.Add(string.Create(CultureInfo.InvariantCulture, $"{(i == 0 ? "first" : "warm" + i)},{ctor:F1},{apply:F1},{add:F1},{activate:F1},{show:F1},layoutOnly={layoutOnly:F1},handles={handles:F1}"));
                    page.Dispose();
                }
                finally
                {
                    form.Dispose();
                    theme.Dispose();
                    pump.Dispose();
                    services.Dispose();
                    locale.Dispose();
                }
            });
        }

        File.WriteAllLines(path + ".phases.csv", lines);
    }

    [Fact]
    public void The_settings_page_opens_in_few_layout_passes_and_the_numbers_can_be_written_out()
    {
        var path = Environment.GetEnvironmentVariable("PCMIERU_SETTINGS_TIMING");
        var runs = new List<Run> { OpenOnce() };
        if (!string.IsNullOrEmpty(path))
        {
            for (var i = 0; i < 5; i++)
            {
                runs.Add(OpenOnce());
            }

            for (var i = 0; i < 5; i++)
            {
                runs.Add(OpenOnce(hover: true));
            }

            var sb = new StringBuilder();
            sb.AppendLine("run,callMs,firstPaintMs,lastStepMs,steps,paints,layoutPasses");
            for (var i = 0; i < runs.Count; i++)
            {
                var r = runs[i];
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{(i == 0 ? "first" : i < 6 ? "run" + i : "hover" + (i - 5))},{r.CallMs:F1},{r.FirstPaintMs:F1},{r.LastStepMs:F1},{r.Steps},{r.Paints},{r.LayoutPasses}"));
            }

            File.WriteAllText(path, sb.ToString());
        }

        // The count is the guard that holds on any machine (the page laid its grid out 278 times at 12-18 before the fix, about 2 s here; 39 after). The time is only a net for a second of work.
        Assert.True(runs[0].LayoutPasses <= 80, "the grid of the settings page laid itself out " + runs[0].LayoutPasses + " times while the page opened");
        Assert.True(runs[0].CallMs < 5000, "the call of ShowPage(\"settings\") took " + runs[0].CallMs.ToString("F0", CultureInfo.InvariantCulture) + " ms");
    }
}
