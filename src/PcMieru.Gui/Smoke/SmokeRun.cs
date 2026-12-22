using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace PcMieru.Gui;

internal delegate void CheckFn(string name, bool ok, string detail = "");

/// <summary>
/// `PCMieru.exe --smoke out.json [--shots dir] [--onscreen] [--dpi 150]`: opens the real window (off screen unless
/// <c>--onscreen</c>), lets the sampler run, walks every page in both languages and both themes, checks that no text is a
/// missing-key placeholder or is cut off, exercises the main behaviour of each page with whatever data the services give
/// (sample data with <c>--fakes</c>), optionally saves a PNG of the real window per page, writes a JSON verdict and exits
/// (0 = all checks passed). It exists because a window cannot be unit tested for "it opens and shows things", and a
/// published folder must prove that once before release.
/// </summary>
internal static partial class SmokeRun
{
    // 420 s (it was 300 s until the walk of the old-progress notice made the run run past it on this PC): the run with --fakes --shots walks the checks page, the two configuration code dialogs (plain and trimmed) and the update check (the first-run dialog and four
    // states of the settings section) in four looks each (about 130 s in all, more at 150%); the time is a watchdog against a hang, not a measure, so it leaves room for a slow machine.
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(600);

    /// <summary>Exceptions that reached Application.ThreadException during the run. Any entry fails the smoke run.</summary>
    public static System.Collections.Concurrent.ConcurrentQueue<string> UnhandledErrors { get; } = new();

    public static int Run(MainForm form, GuiContext context, string outputPath, string? shotsDirectory, bool onScreen, int dpiPercent, DateTime startedAt, bool netMeter = false, bool resaleOnly = false)
    {
        var checks = new JsonArray();
        SmokeLanguages.Start = Strings.Current;
        var runner = new Runner(form, context, checks, shotsDirectory, onScreen, dpiPercent, startedAt, netMeter);
        var exitCode = 1;

        // Program.cs has done this before the window existed (so a startup page never held the real ones); a caller that has not gets it here.
        Prepare(context);
        var partyScratch = context.PartyRoamingRoot;

        // A dialog must never wait for a click in an unattended run; "no" is the safe answer.
        Dialogs.AutoAnswer = false;
        form.ShowInTaskbar = false;
        form.PreventActivation();
        if (onScreen)
        {
            form.TopMost = true; // not activated, so it would otherwise sit behind whatever is open
        }
        else
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-24000, -24000);
        }

        using var watchdog = new System.Windows.Forms.Timer { Interval = (int)Budget.TotalMilliseconds };
        watchdog.Tick += (_, _) =>
        {
            runner.Check("finished in time", false, "the smoke run did not finish within " + Budget.TotalSeconds + " s");
            exitCode = 2;
            form.Close();
        };
        watchdog.Start();

        form.Shown += async (_, _) =>
        {
            runner.Timing["shownMs"] = Ms(startedAt);
            try
            {
                if (resaleOnly)
                    await runner.ResaleScript().ConfigureAwait(true);
                else
                    await runner.Script().ConfigureAwait(true);
                exitCode = checks.All(c => (bool)c!["ok"]!) ? 0 : 1;
            }
            catch (Exception ex)
            {
                runner.Check("no exception", false, ex.GetType().Name + ": " + ex.Message);
                exitCode = 1;
            }
            finally
            {
                form.Close();
            }
        };

        Application.Run(form);
        runner.Check("no unhandled exception on the UI thread", UnhandledErrors.IsEmpty, string.Join(" || ", UnhandledErrors.Take(3)));
        exitCode = checks.All(c => (bool)c!["ok"]!) ? exitCode : Math.Max(exitCode, 1);
        RemovePartyScratch(partyScratch);
        runner.Write(outputPath, exitCode);
        return exitCode;
    }

    /// <summary>
    /// The smoke run's stand-ins for what a real start would name, put into the context BEFORE the main window (and so any page, <c>--page</c> included) is made: DESIGN-C 4.1 items 1-2, the notice that old
    /// Parts Life progress is waiting looks only in a scratch folder of the run (never at the real roaming folder; no resolver is set) and the Parts Life button starts nothing (the run presses none);
    /// DESIGN-C 3 item 5, the sign-in setting works on an in-memory store, never on the registry. Done once: a context that already has its launcher stand-in is left as it is.
    /// </summary>
    internal static void Prepare(GuiContext context)
    {
        if (context.PartyLauncherOverride is not null)
        {
            return;
        }

        context.PartyRoamingRoot = MakePartyScratch();
        context.PartyLauncherOverride = new PartyLauncher(() => false, _ => true, (_, arguments) =>
        {
            PartyStarts.Add(arguments);
            return true;
        });
        context.LogonStore = new PcMieru.Core.Siblings.MemoryRunStore();
        // The sign-in switch of the run sees every exe as there (the old Parts Life and the Party exe next to this one are stand-ins) and takes a lock of its own, never the one of a real start.
        context.LogonSeam = new LogonSeams(FileExists: _ => true, LockName: @"Local\PCMieru.Smoke.Logon." + Guid.NewGuid().ToString("N"));
    }

    /// <summary>A prepared run that ends before <see cref="Run"/> (a <c>--page</c> that does not exist): takes its scratch roaming folder away again.</summary>
    internal static void Discard(GuiContext context) => RemovePartyScratch(context.PartyRoamingRoot);

    private static double Ms(DateTime since) => Math.Round((DateTime.Now - since).TotalMilliseconds);

    internal static string ReportJson(string path, JsonObject report, IEnumerable<string> screenshots)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        report["screenshots"] = new JsonArray(screenshots
            .Select(shot => (JsonNode?)JsonValue.Create(Path.GetRelativePath(directory, Path.GetFullPath(shot))))
            .ToArray());
        return report.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    private sealed partial class Runner(MainForm form, GuiContext context, JsonArray checks, string? shotsDirectory, bool onScreen, int dpiPercent, DateTime startedAt, bool netMeter)
    {
        private readonly List<string> _shots = [];

        public JsonObject Timing { get; } = [];

        private string LastOpen { get; set; } = string.Empty;

        public void Check(string name, bool ok, string detail = "") =>
            checks.Add(new JsonObject { ["name"] = name, ["ok"] = ok, ["detail"] = detail });

        public async Task Script()
        {
            if (dpiPercent > 0)
            {
                await EmulateDpi().ConfigureAwait(true);
            }

            // First data on the page the app opens on.
            // "--page" may have opened another page first; the check follows whichever page it is.
            var first = form.CurrentPage;
            bool FirstHasRows() => first switch
            {
                OverviewPage o => o.Apps.Count > 0,
                ProcessesPage p => p.VisibleRowCount > 0,
                { } other => other.IsReady,
                _ => false,
            };
            await Until(FirstHasRows, 6000).ConfigureAwait(true);
            Timing["firstRowsMs"] = Ms(startedAt);
            Timing["sinceProcessStartMs"] = Math.Round((DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds);
            await Until(() => context.Pump.History.Count >= 2, 5000).ConfigureAwait(true);
            Check("sampler produced snapshots", context.Pump.Latest is not null && context.Pump.History.Count >= 2, context.Pump.History.Count + " samples");
            Check("first page shows rows", FirstHasRows(), first?.GetType().Name ?? "no page");

            // One sampler: a report made while the window samples reads the loop's snapshots instead of sampling the source again.
            // A snapshot the report took itself would not be in the loop's history.
            var report = await context.Services.Reports.BuildAsync(new ReportOptions(DurationSec: 1, IncludeHardware: false, IncludeStorageHealth: false)).ConfigureAwait(true);
            var fromLoop = context.Services.Sampler.History.Any(h => h.TakenAtUtc == report.Summary.TakenAtUtc);
            Check("a report reads the sampler's history instead of sampling again", fromLoop, report.Summary.TakenAtUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture));

            var processes = await Open("processes").ConfigureAwait(true) as ProcessesPage;
            await Until(() => processes is { VisibleRowCount: > 0 }, 5000).ConfigureAwait(true);
            Timing["processRowsMs"] = Ms(startedAt);
            var appRows = processes is null ? 0 : Enumerable.Range(0, processes.Model.Count).Count(i => processes.Model[i] is { IsGroup: true, Group: ProcessGroup.App });
            Check("process list has an apps group (a window is open)", appRows > 0, appRows + " group headers");
            Check("process list is filled", processes is { VisibleRowCount: > 0 }, (processes?.VisibleRowCount ?? 0) + " rows, selected " + (processes?.List.SelectedIndices.Count ?? -1) + ", row " + (processes?.List.SelectedRow ?? -2));

            if (processes is not null)
            {
                // Default columns: what a first-time reader looks at. PID and the I/O split stay behind the column chooser.
                var columns = processes.VisibleColumns;
                var wanted = new[] { ProcessColumn.Name, ProcessColumn.Cpu, ProcessColumn.Memory, ProcessColumn.Disk, ProcessColumn.Network, ProcessColumn.Gpu, ProcessColumn.State };
                var hidden = new[] { ProcessColumn.Pid, ProcessColumn.IoRead, ProcessColumn.IoWrite, ProcessColumn.NetSend, ProcessColumn.NetReceive };
                Check(
                    "process list starts with name, CPU, memory, disk, network, GPU and state; PID, I/O and the network split are behind the column chooser",
                    wanted.All(columns.Contains) && !hidden.Any(columns.Contains),
                    string.Join(",", columns));

                // The load cue bars of the CPU and memory cells are fractions of the heaviest row (or of a floor): in range, and
                // the heaviest memory row fills its bar unless every process is under the floor.
                var memoryBars = new List<double>();
                var cpuBars = new List<double>();
                for (var i = 0; i < processes.Model.Count; i++)
                {
                    if (processes.Model[i].IsGroup)
                    {
                        continue;
                    }

                    memoryBars.Add(processes.CellAt(i, ProcessColumn.Memory).Bar);
                    cpuBars.Add(processes.CellAt(i, ProcessColumn.Cpu).Bar);
                }

                Check(
                    "load cue bars are between 0 and 1 and the memory column has at least one",
                    memoryBars.Count > 0 && memoryBars.Concat(cpuBars).All(b => b is >= 0 and <= 1.0000001) && memoryBars.Max() > 0,
                    $"memory max {(memoryBars.Count > 0 ? memoryBars.Max() : -1):0.00}, cpu max {(cpuBars.Count > 0 ? cpuBars.Max() : -1):0.00}");

                // The memory unit can be fixed to MB; every row then reads in MB (and the biggest GB figure becomes a MB one).
                var processRows = Enumerable.Range(0, processes.Model.Count).Where(i => !processes.Model[i].IsGroup).ToList();
                var automatic = processRows.Select(i => processes.CellAt(i, ProcessColumn.Memory).Text).ToList();
                processes.SetMemoryInMb(true);
                var fixedMb = processRows.Select(i => processes.CellAt(i, ProcessColumn.Memory).Text).ToList();
                processes.SetMemoryInMb(false);
                var megabyteSuffix = UnitText.With("core.unit.size.mb", string.Empty); // " MB" in Ja and En, "MB" where the language writes the unit close to the number (Ko)
                Check(
                    "fixing the memory unit to MB puts every process memory cell in MB",
                    fixedMb.Count > 0 && fixedMb.All(t => t.EndsWith(megabyteSuffix, StringComparison.Ordinal)) && automatic.Count == fixedMb.Count,
                    string.Join(" | ", fixedMb.Take(4)) + " (automatic: " + string.Join(" | ", automatic.Take(4)) + ")");

                // Network (send + receive). With the sample data the meter runs and every process has a rate; on a real machine the
                // meter is off until the user starts it, so the cell is the dash and its tip says how to turn the meter on.
                var networkColumn = columns.ToList().IndexOf(ProcessColumn.Network);
                string NetworkText(int row) => processes.CellAt(row, ProcessColumn.Network).Text;
                var meterRuns = context.NetMeter.State.Status == NetMeterStatus.Running;
                var inBits = processRows.Select(NetworkText).ToList();
                if (meterRuns)
                {
                    var networkTip = processes.List.CellTip?.Invoke(processRows[0], networkColumn) ?? string.Empty;
                    Check(
                        "network column shows every process's rate in bits per second by default, with a bar on the busiest",
                        inBits.Count > 0 && inBits.All(t => t.EndsWith("bps", StringComparison.Ordinal)) && processRows.Max(i => processes.CellAt(i, ProcessColumn.Network).Bar) > 0,
                        string.Join(" | ", inBits.Take(4)));
                    Check(
                        "a network cell's tip says what the column counts",
                        networkTip == Strings.Get("gui.proc.col.network.hint") && !SmokeText.IsPlaceholder(networkTip),
                        networkTip);
                    var unitBefore = context.Settings.NetworkUnit;
                    context.SetNetworkUnit(NetworkUnit.AutoBytes);
                    var inBytes = processRows.Select(NetworkText).ToList();
                    context.SetNetworkUnit(NetworkUnit.FixedMegabits);
                    var inMegabits = processRows.Select(NetworkText).ToList();
                    context.SetNetworkUnit(unitBefore);
                    Check(
                        "switching the network unit to bytes per second rewrites every network cell",
                        inBytes.All(t => t.EndsWith("B/s", StringComparison.Ordinal)) && inBytes.Count == inBits.Count,
                        string.Join(" | ", inBytes.Take(4)));
                    Check(
                        "a fixed Mbps unit writes every network cell in Mbps",
                        inMegabits.All(t => t.EndsWith("Mbps", StringComparison.Ordinal)),
                        string.Join(" | ", inMegabits.Take(4)));
                }
                else
                {
                    var reason = processes.List.CellTip?.Invoke(processRows[0], networkColumn) ?? string.Empty;
                    Check(
                        "network column is the dash, with the reason in its tip, while the meter is not running",
                        inBits.Count > 0 && inBits.All(t => t == Fmt.Dash) && reason.Length > 0 && !SmokeText.IsPlaceholder(reason),
                        string.Join(" | ", inBits.Take(2)) + " / " + reason);
                }

                // The button follows the meter: start (with the shield), getting ready, stop, or not there when it cannot run.
                var meterState = context.NetMeter.State.Status;
                var expectedButton = NetMeterUi.Button(meterState);
                var meterButton = processes.MeterButton;
                Check(
                    "the meter button shows what the meter's state asks for",
                    meterButton.Visible == expectedButton.Visible && meterButton.Enabled == expectedButton.Enabled && meterButton.Text == Strings.Get(expectedButton.TextKey) && (meterButton.Image is not null) == expectedButton.Shield,
                    meterState + ": '" + meterButton.Text + "', visible " + meterButton.Visible + ", enabled " + meterButton.Enabled + ", shield " + (meterButton.Image is not null));

                // The detail pane can be hidden; the list then takes its width, and showing it again gives the width back.
                var widthWith = processes.List.Width;
                processes.SetDetailShown(false);
                await Task.Delay(120).ConfigureAwait(true);
                var widthWithout = processes.List.Width;
                processes.SetDetailShown(true);
                await Task.Delay(120).ConfigureAwait(true);
                Check(
                    "hiding the process detail pane widens the list, and showing it again restores the width",
                    widthWithout > widthWith && processes.List.Width == widthWith,
                    $"{widthWith} -> {widthWithout} -> {processes.List.Width}");
            }

            if (processes is not null && !context.Services.UsesFakeData)
            {
                // Program icons come from the collection area (path first, then the image); a real list shows at least one.
                await Until(() => processes.IconsReady() > 0, 15000).ConfigureAwait(true);
                Check("process list shows program icons", processes.IconsReady() > 0, processes.IconsReady() + " of the first rows");

                // Selecting a row (read-only) fills the detail pane, which shows the same icon.
                if (processes.KeysWithIcon().Select(k => (ProcessKey?)k).FirstOrDefault() is { } withIcon)
                {
                    processes.OnNavigatedTo(withIcon);
                    await Until(() => processes.Pane.HasIcon, 5000).ConfigureAwait(true);
                    Check("detail pane shows the selected process's icon", processes.Pane.HasIcon);
                }
            }

            foreach (var language in SmokeLanguages.ForRun())
            {
                foreach (var theme in SmokeLanguages.ThemesFor(language, ExtraLanguageLightOnly))
                {
                    context.SetLanguage(language);
                    context.SetTheme(theme);
                    await Task.Delay(150).ConfigureAwait(true);
                    var pass = $"{language}/{theme}";
                    Check($"theme applies ({pass})", form.BackColor == context.Theme.Palette.Window && context.Theme.IsDark == (theme == ThemeMode.Dark));
                    await WalkPages(language, theme).ConfigureAwait(true);
                }
            }

            if (processes is not null && !context.Services.UsesFakeData && processes.SelectedKey is not null)
            {
                // After the language and theme walk the page was hidden and shown again; the icon must still be there.
                var selected = processes.SelectedKey;
                var reopened = await Open("processes").ConfigureAwait(true) as ProcessesPage;
                await Until(() => reopened?.Pane.HasIcon == true, 5000).ConfigureAwait(true);
                Check("detail pane still shows the icon after the language and theme walk", reopened?.SelectedKey == selected && reopened?.Pane.HasIcon == true);
            }

            await Behaviour().ConfigureAwait(true);
            if (netMeter)
            {
                await RealNetMeter().ConfigureAwait(true);
            }

            Check("window title mentions sample data", !context.Services.UsesFakeData || form.Text.Contains(Strings.Get("core.fake.notice"), StringComparison.Ordinal), form.Text);
        }

        private async Task WalkPages(Language language, ThemeMode theme)
        {
            for (var i = 0; i < form.PageCount; i++)
            {
                var id = PageCatalog.All[i].Id;
                var label = $"{language}/{theme}/{id}";
                var page = await Open(id).ConfigureAwait(true);
                Check($"page opens ({label})", page is { Visible: true, IsHandleCreated: true }, LastOpen);
                if (page is null)
                {
                    continue;
                }

                Check($"page has its data ({label})", page.IsReady);
                var missing = SmokeText.Missing(page).Concat(SmokeText.Missing(form)).Distinct().Take(5).ToList();
                Check($"no missing strings ({label})", missing.Count == 0, string.Join(" | ", missing));
                Check($"title is translated ({label})", page.Title == Strings.Get(page.TitleKey, language) && !page.Title.StartsWith('['));
                Check($"navigation follows the page ({label})", form.SelectedNavIndex == i, "selected " + form.SelectedNavIndex);
                var off = SmokeTheme.Mismatches(form, context.Theme.Palette).Take(5).ToList();
                Check($"colours follow the theme ({label})", off.Count == 0, string.Join(" | ", off));
                var clipped = SmokeClip.Clipped(form).Distinct().Take(6).ToList();
                Check($"no cut-off text ({label})", clipped.Count == 0, string.Join(" | ", clipped));
                if (shotsDirectory is not null)
                {
                    var scale = dpiPercent > 0 ? "@" + dpiPercent : string.Empty;
                    _shots.Add(await Capture(shotsDirectory, $"{language.ToString().ToLowerInvariant()}-{theme.ToString().ToLowerInvariant()}-{id}{scale}.png"));
                }

                if (page is HardwarePage parts && context.Services.Options.ForceFakes)
                {
                    await StaticParts(parts, language, theme, label).ConfigureAwait(true);
                }
                if (page is ResalePage resale && context.Services.Options.ForceFakes)
                {
                    await ResaleResults(resale, language, theme, label).ConfigureAwait(true);
                }
            }
        }

        /// <summary>When true the extra language (--lang) is walked in the light theme only, to keep the run inside the watchdog; Ja and En always get both themes.</summary>
        private const bool ExtraLanguageLightOnly = true;

        private async Task StaticParts(HardwarePage parts, Language language, ThemeMode theme, string label)
        {
            var initial = parts.Tree.SelectedNode;
            parts.Tree.SelectedNode = parts.Tree.Nodes[1]; // Memory.
            await Until(() => parts.Nodes[1].StaticFields.Count > 0, 4000).ConfigureAwait(true);
            var row = Enumerable.Range(0, parts.LineCount).FirstOrDefault(i => parts.RowAt(i)?.Key == "xmpProfiles", -1);
            var tip = row >= 0 ? parts.Grid.CellTip?.Invoke(row, 1) ?? "" : "";
            var spd = StaticHardwareStrings.CreateEntries().Single(e => e.Key == "gui.hw.static.reason.spd");
            Check($"parts: the missing XMP row explains SPD ({label})", row >= 0 && tip.Contains(Strings.GetEntry(spd, language), StringComparison.Ordinal), tip);
            var filled = parts.Tree.SelectedNode?.Nodes.Cast<TreeNode>()
                .FirstOrDefault(n => n.Tag is PartsNode { Title: "DIMM_A2" });
            Check($"parts: a populated slot is reachable ({label})", filled is not null);
            if (filled is not null)
            {
                parts.Tree.SelectedNode = filled;
                Check($"parts: speed and configured voltage carry their units ({label})",
                    Enumerable.Range(0, parts.LineCount).Any(i => parts.RowAt(i) is { Key: "ratedSpeedMtPerSec" } speed && speed.Text == UnitText.With("core.unit.mts", "5600"))
                    && Enumerable.Range(0, parts.LineCount).Any(i => parts.RowAt(i) is { Key: "configuredStaticMillivolts" } volts && volts.Text == UnitText.With("core.unit.mv", "1100")),
                    string.Join(" | ", Enumerable.Range(0, parts.LineCount).Select(i => parts.RowAt(i)).Where(r => r is { Key: "ratedSpeedMtPerSec" or "configuredStaticMillivolts" }).Select(r => r!.Text)));
                if (shotsDirectory is not null)
                {
                    var scale = dpiPercent > 0 ? "@" + dpiPercent : string.Empty;
                    _shots.Add(await Capture(shotsDirectory, $"{language.ToString().ToLowerInvariant()}-{theme.ToString().ToLowerInvariant()}-hardware-memory-slot{scale}.png"));
                }
            }

            if (initial?.Tag is PartsNode original)
            {
                parts.Tree.SelectedNode = parts.Tree.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Tag is PartsNode node && node.Id == original.Id)
                    ?? parts.Tree.Nodes[0];
            }
        }

        /// <summary>Opens a page, waits for its first data and lets it paint once.</summary>
        private async Task<PageBase?> Open(string id)
        {
            form.ShowPage(id);
            var page = form.CurrentPage;
            var trace = $"asked {id}, got {page?.Id}, nav {form.SelectedNavIndex}";
            if (page is not null)
            {
                await Until(() => page.IsReady, 4000).ConfigureAwait(true);
            }

            await Task.Delay(250).ConfigureAwait(true);
            LastOpen = trace + $"; later current {form.CurrentPage?.Id}, nav {form.SelectedNavIndex}";
            return page;
        }

        /// <summary>True when the numbers never go up from one to the next (and there are at least two: one number proves no order).</summary>
        private static bool Descending(IEnumerable<double> values)
        {
            var list = values.ToArray();
            return list.Length >= 2 && list.Zip(list.Skip(1)).All(p => p.First >= p.Second);
        }

        private static async Task Until(Func<bool> condition, int timeoutMs)
        {
            var watch = Stopwatch.StartNew();
            while (!condition() && watch.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(20).ConfigureAwait(true);
            }
        }

        /// <summary>What each page does with data, checked in whichever language and theme the walk ended on.</summary>
        private async Task Behaviour()
        {
            if (await Open("overview").ConfigureAwait(true) is OverviewPage overview)
            {
                Check("overview: cards carry values", overview.CpuCard.ValueText != Fmt.Dash && overview.MemoryCard.ValueText != Fmt.Dash, overview.CpuCard.ValueText + " / " + overview.MemoryCard.ValueText);
                Check("overview: heavy apps are listed", overview.Apps.Count is > 0 and <= 5, overview.Apps.Count + " apps");
                overview.RankMemoryButton.PerformClick();
                Check("overview: memory order ranks the list by memory", overview.RankMemoryButton.Checked && !overview.RankCpuButton.Checked && Descending(overview.Apps.Select(a => (double)a.MemoryBytes)), string.Join(", ", overview.Apps.Select(a => a.Name + " " + a.MemoryBytes)));
                overview.RankCpuButton.PerformClick();
                Check("overview: CPU order ranks the list by CPU", overview.RankCpuButton.Checked && !overview.RankMemoryButton.Checked && Descending(overview.Apps.Select(a => a.Cpu)), string.Join(", ", overview.Apps.Select(a => a.Name + " " + a.Cpu.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))));
                var notes = overview.Notes.Items.Cast<WrapItem>().ToArray();
                Check("overview: an insight with a headline offers a link to a page", notes.All(n => n.Headline.Length == 0 || (n.LinkText.Length > 0 && n.Open is not null)), notes.Length + " rows, " + notes.Count(n => n.Headline.Length > 0) + " with a headline");
            }

            if (await Open("performance").ConfigureAwait(true) is PerformancePage performance)
            {
                Check("performance: one entry per device", performance.List.Items.Count >= 3, performance.List.Items.Count + " entries");
                Check("performance: a panel is shown", performance.Current is not null);
                Check("performance: graphs exist", performance.Graphs.Length > 0);
                if (performance.Graphs.Length > 0 && context.Pump.Latest is { } sampled)
                {
                    var graph = performance.Graphs[0];
                    var ago = Strings.Format("gui.perf.ago", Fmt.Dict(("span", PerfMetrics.Span(PerfMetrics.HistorySeconds(sampled.IntervalMs)))));
                    Check("performance: the time axis names how far back the left edge is", graph.TimeStartText == ago && graph.TimeEndText == Strings.Get("gui.perf.now"), graph.TimeStartText + " / " + graph.TimeEndText + " (wanted " + ago + ")");
                    Check("performance: the note under the graphs says the same span", performance.NoteText.Contains(ago, StringComparison.Ordinal) && !SmokeText.IsPlaceholder(performance.NoteText), performance.NoteText);
                    Check("performance: a graph that has readings is not shown as collecting", !graph.Collecting, string.Empty);
                }

                // The network graph's axis and its numbers follow the network unit (the history itself stays in bytes).
                performance.Select("network");
                await Task.Delay(200).ConfigureAwait(true);
                if (performance.Current is { Kind: PerfKind.Network } && performance.Graphs.Length > 0)
                {
                    var axis = performance.Graphs[0].AxisFormatter;
                    var unitBefore = context.Settings.NetworkUnit;
                    context.SetNetworkUnit(NetworkUnit.AutoBits);
                    var bitsAxis = axis?.Invoke(1_250_000) ?? string.Empty;
                    var bitsStats = string.Join(" | ", performance.ShownStats);
                    context.SetNetworkUnit(NetworkUnit.AutoBytes);
                    var bytesAxis = axis?.Invoke(1_250_000) ?? string.Empty;
                    var bytesStats = string.Join(" | ", performance.ShownStats);
                    var bytesStep = performance.Graphs[0].AxisStep;
                    context.SetNetworkUnit(unitBefore);
                    Check("performance: the network axis is in bits per second by default (10 Mbps for 1.25 MB/s)", bitsAxis.StartsWith("10", StringComparison.Ordinal) && bitsAxis.EndsWith("Mbps", StringComparison.Ordinal), bitsAxis);
                    Check("performance: the network axis follows the unit setting at once", bytesAxis.EndsWith("MB/s", StringComparison.Ordinal) && bytesStep == 1, bytesAxis);
                    Check("performance: the network numbers follow the unit setting at once", bitsStats.Contains("bps", StringComparison.Ordinal) && !bitsStats.Contains("B/s", StringComparison.Ordinal) && bytesStats.Contains("B/s", StringComparison.Ordinal), bitsStats + " -> " + bytesStats);
                    if (shotsDirectory is not null)
                    {
                        // The walk shows the first panel of each page (the CPU); the network graph, whose axis carries the unit, gets its own pictures.
                        var scale = dpiPercent > 0 ? "@" + dpiPercent : string.Empty;
                        var language = Strings.Current;
                        var theme = context.Theme.IsDark ? ThemeMode.Dark : ThemeMode.Light;
                        foreach (var shotLanguage in SmokeLanguages.ForRun())
                        {
                            foreach (var shotTheme in SmokeLanguages.ThemesFor(shotLanguage, ExtraLanguageLightOnly).Reverse())
                            {
                                context.SetLanguage(shotLanguage);
                                context.SetTheme(shotTheme);
                                await Task.Delay(250).ConfigureAwait(true);
                                _shots.Add(await Capture(shotsDirectory, $"{shotLanguage.ToString().ToLowerInvariant()}-{shotTheme.ToString().ToLowerInvariant()}-performance-network{scale}.png"));
                            }
                        }

                        context.SetLanguage(language);
                        context.SetTheme(theme);
                        await Task.Delay(150).ConfigureAwait(true);
                    }
                }
                else
                {
                    Check("performance: a network adapter has a panel", !context.Services.UsesFakeData, performance.Current?.Kind.ToString() ?? "none");
                }
            }

            if (await Open("startup").ConfigureAwait(true) is StartupPage startup)
            {
                Check("startup: items are listed", startup.Grid.VirtualListSize > 0, startup.Grid.VirtualListSize + " rows");
                Check("startup: the page is served from memory, never from the real Run keys or Startup folder", context.Services.Startup is not PcMieru.Core.Management.StartupManager, context.Services.Startup.GetType().Name);
            }

            if (await Open("services").ConfigureAwait(true) is ServicesPage services)
            {
                var all = services.Grid.VirtualListSize;
                Check("services: services are listed", all > 0, all + " rows");
                services.FilterBox.Text = "zzzz-no-such-service";
                await Until(() => services.Grid.VirtualListSize == 0, 2000).ConfigureAwait(true);
                Check("services: the filter narrows the list", services.Grid.VirtualListSize == 0, services.Grid.VirtualListSize + " rows left");
                services.FilterBox.Text = string.Empty;
                await Until(() => services.Grid.VirtualListSize == all, 2000).ConfigureAwait(true);
                Check("services: clearing the filter restores the list", services.Grid.VirtualListSize == all, services.Grid.VirtualListSize + " of " + all);
            }

            if (await Open("users").ConfigureAwait(true) is UsersPage users)
            {
                Check("users: sessions are listed", users.Rows.Count > 0, users.Rows.Count + " rows");
                var ownSession = (uint)System.Diagnostics.Process.GetCurrentProcess().SessionId;
                var ownRow = users.Rows.ToList().FindIndex(r => r.IsSession && r.Session.SessionId == ownSession && r.Session.UserName.Length > 0);
                if (ownRow >= 0)
                {
                    var own = users.Rows[ownRow].Session.UserName;
                    Check("users: the signed-in user's own row is marked", users.NameTextOf(ownRow) == Strings.Format("gui.users.you", Fmt.Dict(("name", own))), users.NameTextOf(ownRow));
                    var marked = Enumerable.Range(0, users.Rows.Count).Count(i => users.Rows[i].IsSession && users.NameTextOf(i) != (users.Rows[i].Session.UserName.Length > 0 ? users.Rows[i].Session.UserName : Strings.Get("gui.users.system")));
                    Check("users: only that one row is marked", marked == 1, marked + " rows marked");
                }
            }

            if (await Open("hardware").ConfigureAwait(true) is HardwarePage hardware)
            {
                Check("hardware: all categories are in the tree", hardware.Nodes.Count == 11, hardware.Nodes.Count + " categories");
                Check("hardware: properties are listed", hardware.LineCount > 0, hardware.LineCount + " lines");
                Check("hardware: the source is not a column (item, value, status)", hardware.Grid.Columns.Count == 3, hardware.Grid.Columns.Count + " columns");
                var sampleName = Strings.Get("gui.hw.src.sample");
                Check("hardware: the sample data's source is said as sample data", PartsModel.SourceText(PartsModel.SampleSource) == sampleName && !PartsModel.SourceText(PartsModel.SampleSource).Contains("fake", StringComparison.Ordinal), PartsModel.SourceText(PartsModel.SampleSource));
                hardware.Grid.SelectRow(0);
                var origin = hardware.RowAt(0) is { } first ? HardwarePage.Origin(first) : string.Empty;
                var tip = hardware.Grid.CellTip?.Invoke(0, 1) ?? string.Empty;
                Check("hardware: a row's source is in its tip", origin.Length > 0 && tip.Contains(origin, StringComparison.Ordinal) && !tip.Contains("fake", StringComparison.Ordinal), tip);
                Check("hardware: the selected row's source is in the line under the list", hardware.HintText == origin, hardware.HintText);
            }

            if (await Open("settings").ConfigureAwait(true) is SettingsPage settings)
            {
                var before = context.Pump.IntervalMs;
                settings.IntervalBox.SelectedIndex = Array.IndexOf(GuiSettings.IntervalChoices, 5000);
                Check("settings: the interval reaches the sampler", context.Pump.IntervalMs == 5000, context.Pump.IntervalMs + " ms");
                settings.IntervalBox.SelectedIndex = Array.IndexOf(GuiSettings.IntervalChoices, before);
                settings.PauseBox.Checked = true;
                Check("settings: pause reaches the sampler", context.Pump.Paused);
                settings.PauseBox.Checked = false;
                Check("settings: resume reaches the sampler", !context.Pump.Paused);
                FooterChecks();

                // The network unit has four choices and bits-per-second automatic is the default; measuring at startup is off by default.
                var unitDefault = context.Settings.NetworkUnit;
                Check("settings: the network unit lists its four choices", settings.NetUnitBox.Items.Count == NetworkUnits.All.Length, settings.NetUnitBox.Items.Count + " items");
                Check("settings: the network unit box shows the current unit", settings.NetUnitBox.SelectedIndex == NetworkUnits.All.ToList().IndexOf(unitDefault), settings.NetUnitBox.Text);
                settings.NetUnitBox.SelectedIndex = NetworkUnits.All.ToList().IndexOf(NetworkUnit.FixedMegabytes);
                Check("settings: the network unit reaches the setting", context.Settings.NetworkUnit == NetworkUnit.FixedMegabytes, context.Settings.NetworkUnit.ToString());
                context.SetNetworkUnit(NetworkUnit.AutoBytes);
                Check("settings: a unit chosen elsewhere moves the box", settings.NetUnitBox.SelectedIndex == NetworkUnits.All.ToList().IndexOf(NetworkUnit.AutoBytes), settings.NetUnitBox.Text);
                context.SetNetworkUnit(unitDefault);
                Check("settings: measuring network traffic at startup is off by default", !settings.NetAutostartBox.Checked && !context.Settings.NetMeterAutostart);
                settings.NetAutostartBox.Checked = true;
                Check("settings: the startup measuring choice reaches the setting", context.Settings.NetMeterAutostart);
                settings.NetAutostartBox.Checked = false;
                Check("settings: the startup measuring choice can be turned off again", !context.Settings.NetMeterAutostart);
            }

            await ChecksRun().ConfigureAwait(true);
            await FakeChecksRun().ConfigureAwait(true);
            await RecordRun().ConfigureAwait(true);
            await Pcb1Run().ConfigureAwait(true);
            await UpdateRun().ConfigureAwait(true);
            await PartyImportRun().ConfigureAwait(true);
            await PartyLogonRun().ConfigureAwait(true);
            await ReportRun().ConfigureAwait(true);
        }

        /// <summary>
        /// Walks the tabs of the checks page and looks at the history. It never starts a check (a smoke run measures nothing, loads nothing and writes
        /// nothing under the data folder): it only reads what the tabs show.
        /// </summary>
        private async Task ChecksRun()
        {
            if (await Open("checks").ConfigureAwait(true) is not ChecksPage checksPage)
            {
                Check("checks: the page opens", false, LastOpen);
                return;
            }

            string[] order = ["system", "load", "storage", "record", "history", "karte"];
            Check("checks: the tabs are system, load, storage, recording, history and the monthly log, in that order", checksPage.TabIds.SequenceEqual(order), string.Join(",", checksPage.TabIds));
            Check("checks: opening the page starts no check", !context.Checks.IsBusy && context.Checks.State == CheckRunState.NotRun, context.Checks.State.ToString());
            Check("checks: opening the page made no recorder and no store of recordings", !context.Recording.BackendCreated && !context.Recording.StoreCreated && !context.Recording.IsActive, $"recorder {context.Recording.BackendCreated}, store {context.Recording.StoreCreated}");
            foreach (var id in order)
            {
                if (id is "record" or "karte" && !context.Services.Options.ForceFakes)
                {
                    // The recording tab reads the folder of recordings when it is shown: a plain smoke run never shows it (RecordRun checks that nothing was made).
                    // The monthly log may set a damaged file aside when it is shown, and a smoke run writes nothing under the data folder.
                    continue;
                }

                checksPage.SelectTab(id);
                await Until(() => checksPage.IsReady, 4000).ConfigureAwait(true);
                await Task.Delay(150).ConfigureAwait(true);
                var missing = SmokeText.Missing(checksPage).Distinct().Take(5).ToList();
                Check($"checks: tab {id} has its texts", checksPage.IsReady && missing.Count == 0, string.Join(" | ", missing));
                var clipped = SmokeClip.Clipped(form).Distinct().Take(6).ToList();
                Check($"checks: tab {id} has no cut-off text", clipped.Count == 0, string.Join(" | ", clipped));
            }

            if (checksPage.TabOf("history") is CheckHistoryTab history)
            {
                if (context.Services.Options.ForceFakes)
                {
                    Check("checks: the history of the sample data lists the sample runs", history.View == HistoryView.List && history.Entries.Count == FakeCheckData.Seed.Count, history.View + " / " + history.Entries.Count);
                    history.SelectEntry(0);
                    await Until(() => history.DetailTask.IsCompleted && history.Detail.RowCount > 0, 4000).ConfigureAwait(true);
                    Check("checks: selecting a run shows its saved values", history.Detail.RowCount > 0, history.Detail.RowCount + " rows");
                }
                else
                {
                    Check("checks: the history was read", history.View is HistoryView.Empty or HistoryView.List or HistoryView.Failed, history.View.ToString());
                }
            }

            Check("checks: walking the tabs started no check", !context.Checks.IsBusy && context.Checks.State == CheckRunState.NotRun, context.Checks.State.ToString());
            checksPage.SelectTab("system");
        }

        /// <summary>Generates a report for the shortest duration, then checks the text, the redaction default and both formats.</summary>
        private async Task ReportRun()
        {
            if (await Open("diagnose").ConfigureAwait(true) is not DiagnosePage diagnose)
            {
                return;
            }

            Check("report: redaction is on by default", diagnose.RedactBox.Checked);
            diagnose.Duration.SelectedIndex = 0;
            diagnose.StartButton.PerformClick();
            await Until(() => diagnose.Document is not null, 20000).ConfigureAwait(true);
            Check("report: a report was generated", diagnose.Document is not null && diagnose.TextView.Text.Length > 100, diagnose.TextView.Text.Length + " characters");
            Check("report: it is not running any more", !diagnose.IsRunning);
            Check("report: no missing strings in the text", !SmokeText.IsPlaceholder(diagnose.TextView.Text), string.Empty);
            var shown = diagnose.TextView.Text;
            Check("report: the formatted preview is what opens first", diagnose.View == DiagnoseView.Preview && diagnose.PreviewView.Checked && !diagnose.MarkdownView.Checked && !diagnose.JsonView.Checked);
            Check("report: the preview has no Markdown marks left in it", !shown.Contains("## ", StringComparison.Ordinal) && !shown.Contains('`', StringComparison.Ordinal) && !shown.Contains("|---", StringComparison.Ordinal), Excerpt(shown));
            Check("report: Copy and Save give the Markdown text, not the preview", diagnose.ExportText.StartsWith("# ", StringComparison.Ordinal) && diagnose.ExportText.Contains("\n## ", StringComparison.Ordinal), Excerpt(diagnose.ExportText));
            if (shotsDirectory is not null)
            {
                var scale = dpiPercent > 0 ? "@" + dpiPercent : string.Empty;
                _shots.Add(await Capture(shotsDirectory, $"{Strings.Current.ToString().ToLowerInvariant()}-{(context.Theme.IsDark ? "dark" : "light")}-diagnose-report{scale}.png"));

                // The same document again in the other language and theme (the page renders it again on a change), then back.
                var language = Strings.Current;
                var theme = context.Theme.IsDark ? ThemeMode.Dark : ThemeMode.Light;
                var otherLanguage = language == Language.Ja ? Language.En : Language.Ja;
                var otherTheme = theme == ThemeMode.Dark ? ThemeMode.Light : ThemeMode.Dark;
                var before = diagnose.TextView.Text;
                var stateBefore = diagnose.StateText;
                context.SetLanguage(otherLanguage);
                context.SetTheme(otherTheme);
                await Task.Delay(250).ConfigureAwait(true);
                var rendered = diagnose.TextView.Text;
                Check("report: the text follows the language", rendered.Length > 100 && !string.Equals(rendered, before, StringComparison.Ordinal) && !SmokeText.IsPlaceholder(rendered), before.Length + " -> " + rendered.Length + " characters");
                Check("report: the line under the text follows the language", diagnose.StateText.Length > 0 && !string.Equals(diagnose.StateText, stateBefore, StringComparison.Ordinal) && !SmokeText.IsPlaceholder(diagnose.StateText), stateBefore + " -> " + diagnose.StateText);
                _shots.Add(await Capture(shotsDirectory, $"{otherLanguage.ToString().ToLowerInvariant()}-{(otherTheme == ThemeMode.Dark ? "dark" : "light")}-diagnose-report{scale}.png"));
                context.SetLanguage(language);
                context.SetTheme(theme);
                await Task.Delay(150).ConfigureAwait(true);
            }

            // The other two forms: the Markdown source (what Copy gives) and JSON; the preview comes back at the end.
            diagnose.MarkdownView.PerformClick();
            Check("report: the Markdown view shows the source text", diagnose.View == DiagnoseView.Markdown && diagnose.MarkdownView.Checked && !diagnose.PreviewView.Checked && diagnose.TextView.Text.StartsWith("# ", StringComparison.Ordinal) && diagnose.TextView.Text.Contains("## ", StringComparison.Ordinal), Excerpt(diagnose.TextView.Text));
            if (shotsDirectory is not null)
            {
                var scale = dpiPercent > 0 ? "@" + dpiPercent : string.Empty;
                _shots.Add(await Capture(shotsDirectory, $"{Strings.Current.ToString().ToLowerInvariant()}-{(context.Theme.IsDark ? "dark" : "light")}-diagnose-markdown{scale}.png"));
            }

            diagnose.JsonView.PerformClick();
            Check("report: the JSON view shows JSON", diagnose.View == DiagnoseView.Json && diagnose.TextView.Text.TrimStart().StartsWith('{') && diagnose.ExportText.TrimStart().StartsWith('{'), Excerpt(diagnose.TextView.Text));
            diagnose.PreviewView.PerformClick();
            Check("report: back to the preview", diagnose.View == DiagnoseView.Preview && diagnose.TextView.Text.Length > 100 && !diagnose.TextView.Text.Contains("## ", StringComparison.Ordinal), Excerpt(diagnose.TextView.Text));
        }

        /// <summary>
        /// The system DPI of the test PC is 96, so a "150 %" window is made by sending the message Windows sends when a
        /// window moves to a denser monitor. WinForms then rescales fonts and layout exactly as it does there.
        /// </summary>
        private async Task EmulateDpi()
        {
            var target = 96 * dpiPercent / 100;
            var scale = (double)target / form.DeviceDpi;

            // A denser monitor has more pixels, this one does not: keep the grown window inside the work area so a
            // picture of it is not cut off by the screen edge (the layout is rescaled by the factor, not by the size).
            var area = Screen.FromControl(form).WorkingArea;
            var rect = new NativeRect
            {
                Left = area.Left,
                Top = area.Top,
                Right = area.Left + Math.Min((int)(form.Width * scale), area.Width),
                Bottom = area.Top + Math.Min((int)(form.Height * scale), area.Height),
            };
            var memory = Marshal.AllocHGlobal(Marshal.SizeOf<NativeRect>());
            try
            {
                Marshal.StructureToPtr(rect, memory, false);
                SendMessage(form.Handle, 0x02E0, (IntPtr)((target << 16) | target), memory);
            }
            finally
            {
                Marshal.FreeHGlobal(memory);
            }

            await Task.Delay(600).ConfigureAwait(true);
            Check($"dpi emulation reached {target}", form.DeviceDpi == target, "device dpi " + form.DeviceDpi);
        }

        private static string Excerpt(string text)
        {
            var line = text.ReplaceLineEndings(" ");
            return line.Length <= 60 ? line : line[..60] + "...";
        }

        /// <summary>
        /// The window as the user sees it, title bar and frame included: PrintWindow asks the compositor for the real
        /// content (so it also works off screen), CopyFromScreen reads the pixels when the window is on screen. This is
        /// how the dark native headers and the dark title bar are verified; DrawToBitmap paints through a different path.
        /// A window that was just switched to another page may still be half repainted (an off-screen window is painted
        /// lazily), so the picture is taken again until two takes in a row agree.
        /// </summary>
        /// <param name="target">The window to take. Null: the app's window. A dialog the run shows without activating it (the configuration code) passes itself.</param>
        /// <param name="regions">
        /// Parts of the window that must show text (the code box, the parts list). A take in which one of them is flat is not kept as the settled picture
        /// (it is taken again), and the picture that is kept is checked: each region shows at least <see cref="SmokePixels.MinDistinctColours"/> distinct colours.
        /// </param>
        private async Task<string> Capture(string directory, string fileName, Form? target = null, IReadOnlyList<(string Name, Control Region)>? regions = null)
        {
            var subject = target ?? form;
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, fileName);

            // The window is looked up again for every take: if something moves or resizes it while the page settles
            // (the first versions cut a corner out of one picture), the two takes differ and the loop goes on.
            Bitmap? previous = null;
            Rectangle previousCrop = default;
            Bitmap? current = null;
            Rectangle currentCrop = default;
            Point previousOrigin = default;
            Point currentOrigin = default;
            for (var attempt = 0; attempt < 12; attempt++)
            {
                RedrawWindow(subject.Handle, IntPtr.Zero, IntPtr.Zero, RedrawAll);
                await Task.Delay(attempt == 0 ? 120 : 200).ConfigureAwait(true);
                await PaintFully(subject).ConfigureAwait(true);
                if (onScreen && !await EnsureUncovered(subject).ConfigureAwait(true))
                {
                    // Something else is drawn over the window (the owner is working on this PC): a picture now would show it.
                    previous?.Dispose();
                    previous = null;
                    continue;
                }

                GetWindowRect(subject.Handle, out var window);
                var width = window.Right - window.Left;
                var height = window.Bottom - window.Top;

                // Windows 10/11 frames carry an invisible resize border; crop to the visible frame.
                currentCrop = new Rectangle(0, 0, width, height);
                if (DwmGetWindowAttribute(subject.Handle, 9, out var frame, Marshal.SizeOf<NativeRect>()) == 0 && frame.Right > frame.Left)
                {
                    currentCrop = Rectangle.Intersect(currentCrop, new Rectangle(frame.Left - window.Left, frame.Top - window.Top, frame.Right - frame.Left, frame.Bottom - frame.Top));
                }

                current = Take(subject, window, width, height, fileName);
                currentOrigin = new Point(window.Left, window.Top);

                // Live numbers move in the sample data, so the whole picture may differ a little between two takes; the
                // navigation never changes, so its strip must be identical. A list that is caught between "background drawn"
                // and "items drawn" is a few hundred pixels: far under the whole-picture limit, and the take it is in
                // would have been kept.
                var strip = target is null ? new Rectangle(0, 0, Math.Min(current.Width, form.DeviceDpi * 210 / 96), current.Height) : Rectangle.Empty;
                // A take in which a region that must show text is flat is never "settled", however well the two takes agree: two blank code boxes agree
                // perfectly, and the whole-picture limit above is far larger than the code box.
                if (previous is not null && previousCrop == currentCrop && Differs(previous, current) < 0.015 && Differs(previous, current, strip) == 0 && FlatRegions(current, currentOrigin, regions).Count == 0)
                {
                    break;
                }

                previous?.Dispose();
                previous = current;
                previousCrop = currentCrop;
                previousOrigin = currentOrigin;
                current = null;
            }

            // Settled: the last two agree, keep the newest. Never settled (live numbers kept moving): keep the last one.
            // Never uncovered: no picture is taken, and the run says so (the PNG is not written, so a stale one cannot pass).
            var kept = current ?? previous;
            var crop = current is not null ? currentCrop : previousCrop;
            var keptOrigin = current is not null ? currentOrigin : previousOrigin;
            if (kept is null)
            {
                Check("window capture not covered: " + fileName, false, "another window stayed on top of the app");
                File.Delete(path);
                return path;
            }

            if (!ReferenceEquals(kept, previous))
            {
                previous?.Dispose();
            }

            using var full = kept;
            if (regions is not null)
            {
                foreach (var (name, region) in regions)
                {
                    var found = SmokePixels.DistinctColours(full, SmokePixels.TextAreaInPicture(region, keptOrigin));
                    Check($"window capture: {name} of {fileName} is painted, not flat (at least {SmokePixels.MinDistinctColours} distinct colours in its text area, scroll bar left out)", found >= SmokePixels.MinDistinctColours, found + " distinct colours");
                }
            }

            using var cropped = full.Clone(crop, PixelFormat.Format32bppArgb);
            cropped.Save(path, ImageFormat.Png);
            return path;
        }

        /// <summary>The regions of <paramref name="regions"/> that show fewer than <see cref="SmokePixels.MinDistinctColours"/> colours in this take.</summary>
        private static List<string> FlatRegions(Bitmap take, Point origin, IReadOnlyList<(string Name, Control Region)>? regions)
        {
            var flat = new List<string>();
            if (regions is null)
            {
                return flat;
            }

            foreach (var (name, region) in regions)
            {
                if (SmokePixels.DistinctColours(take, SmokePixels.TextAreaInPicture(region, origin)) < SmokePixels.MinDistinctColours)
                {
                    flat.Add(name);
                }
            }

            return flat;
        }

        /// <summary>
        /// Paints the window and every control in it now and waits until nothing in it still has something to paint: a control that was
        /// shown a moment ago (the code box of a dialog that was just opened) is painted from the message queue, and a picture taken before
        /// that holds its background only. The window's own redraw above asks for it; this loop is what makes sure it has happened.
        /// </summary>
        private static async Task PaintFully(Control subject)
        {
            for (var round = 0; round < 8; round++)
            {
                RedrawWindow(subject.Handle, IntPtr.Zero, IntPtr.Zero, RedrawAll);
                foreach (var control in Descendants(subject))
                {
                    if (control.IsHandleCreated && control.Visible)
                    {
                        control.Update();
                    }
                }

                Application.DoEvents();
                await Task.Delay(40).ConfigureAwait(true);
                if (!Descendants(subject).Any(static c => c.IsHandleCreated && c.Visible && GetUpdateRect(c.Handle, out _, false)))
                {
                    return;
                }
            }
        }

        private static IEnumerable<Control> Descendants(Control root)
        {
            yield return root;
            foreach (Control child in root.Controls)
            {
                foreach (var inner in Descendants(child))
                {
                    yield return inner;
                }
            }
        }

        /// <summary>
        /// True when nothing else is drawn over the window. The window is topmost but never activated, and another topmost
        /// window (a chat, an overlay) that was used later sits above it; raise it again (still without activating) and look.
        /// </summary>
        private async Task<bool> EnsureUncovered(Form subject)
        {
            for (var round = 0; round < 3; round++)
            {
                if (CoveredPoints(subject) == 0)
                {
                    return true;
                }

                SetWindowPos(subject.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // TOPMOST, NOSIZE | NOMOVE | NOACTIVATE
                await Task.Delay(180).ConfigureAwait(true);
            }

            return CoveredPoints(subject) == 0;
        }

        /// <summary>How many of a 5 x 4 grid of points inside the visible frame belong to some other window.</summary>
        private static int CoveredPoints(Form subject)
        {
            if (DwmGetWindowAttribute(subject.Handle, 9, out var frame, Marshal.SizeOf<NativeRect>()) != 0 || frame.Right <= frame.Left)
            {
                GetWindowRect(subject.Handle, out frame);
            }

            var covered = 0;
            for (var gx = 0; gx < 5; gx++)
            {
                for (var gy = 0; gy < 4; gy++)
                {
                    var x = frame.Left + ((frame.Right - frame.Left) * ((gx * 2) + 1) / 10);
                    var y = frame.Top + ((frame.Bottom - frame.Top) * ((gy * 2) + 1) / 8);
                    var hit = WindowFromPoint(new NativePoint { X = x, Y = y });
                    if (hit == IntPtr.Zero || GetAncestor(hit, 2) != subject.Handle) // GA_ROOT
                    {
                        covered++;
                    }
                }
            }

            return covered;
        }

        private Bitmap Take(Form subject, NativeRect window, int width, int height, string fileName)
        {
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            if (onScreen)
            {
                graphics.CopyFromScreen(window.Left, window.Top, 0, 0, new Size(width, height));
                return bitmap;
            }

            var hdc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(subject.Handle, hdc, 2))
                {
                    Check("window capture: " + fileName, false, "PrintWindow failed");
                }
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }

            return bitmap;
        }

        /// <summary>The fraction of pixels that differ clearly: live numbers moving in the sample data stay far below it, a half painted page does not.</summary>
        private static double Differs(Bitmap a, Bitmap b) => Differs(a, b, new Rectangle(Point.Empty, a.Size));

        /// <summary>The same, counted inside <paramref name="region"/> only.</summary>
        private static double Differs(Bitmap a, Bitmap b, Rectangle region)
        {
            if (a.Size != b.Size)
            {
                return 1;
            }

            var rect = new Rectangle(Point.Empty, a.Size);
            region.Intersect(rect);
            if (region.IsEmpty)
            {
                return 0;
            }

            var da = a.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var db = b.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var bytes = Math.Abs(da.Stride) * a.Height;
                var left = new byte[bytes];
                var right = new byte[bytes];
                Marshal.Copy(da.Scan0, left, 0, bytes);
                Marshal.Copy(db.Scan0, right, 0, bytes);
                long different = 0;
                for (var y = region.Top; y < region.Bottom; y++)
                {
                    for (var x = region.Left; x < region.Right; x++)
                    {
                        var i = (y * da.Stride) + (x * 4);
                        if (Math.Abs(left[i] - right[i]) + Math.Abs(left[i + 1] - right[i + 1]) + Math.Abs(left[i + 2] - right[i + 2]) > 24)
                        {
                            different++;
                        }
                    }
                }

                return (double)different / ((long)region.Width * region.Height);
            }
            finally
            {
                a.UnlockBits(da);
                b.UnlockBits(db);
            }
        }

        public void Write(string path, int exitCode)
        {
            var report = new JsonObject
            {
                ["ok"] = exitCode == 0,
                ["version"] = AppInfo.Version,
                ["updateNote"] = UpdateNoteOfThisInstall(),
                ["dpi"] = form.DeviceDpi,
                ["sampleData"] = context.Services.UsesFakeData,
                ["fakeAreas"] = new JsonArray(context.Services.FakeAreas.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
                ["timing"] = Timing,
                ["checks"] = checks,
            };
            File.WriteAllText(path, ReportJson(path, report, _shots), new System.Text.UTF8Encoding(false));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    private const uint RedrawAll = 0x0001 | 0x0004 | 0x0080 | 0x0100 | 0x0400; // INVALIDATE | ERASE | ALLCHILDREN | UPDATENOW | FRAME

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(IntPtr hwnd, IntPtr update, IntPtr region, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUpdateRect(IntPtr hwnd, out NativeRect rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect value, int size);
}

/// <summary>Panels and labels take their background from the page, so after any theme change they must all equal the window colour.</summary>
internal static class SmokeTheme
{
    public static IEnumerable<string> Mismatches(Control root, Palette palette)
    {
        foreach (Control child in root.Controls)
        {
            var expectedText = child is ToneLabel tone ? tone.ExpectedColor(palette) : palette.Text;
            if (child is Label or Panel && (child.BackColor != palette.Window || child.ForeColor != expectedText))
            {
                yield return $"{child.GetType().Name}:{child.Name}";
            }

            foreach (var inner in Mismatches(child, palette))
            {
                yield return inner;
            }
        }
    }
}

/// <summary>
/// Finds text that does not fit where it is drawn (Japanese is wider than the English the layout was first tried with):
/// a label, button or check box whose wrapped text is taller than the control, a combo box whose text is wider than its
/// field, a column header wider than its column, a control that sticks out of its parent.
/// </summary>
internal static partial class SmokeClip
{
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    public static IEnumerable<string> Clipped(Control root) => ClippedList(root).Select(static f => f.Text);

    /// <summary>What does not fit in a control tree: the part ("Type:Name"), the kind of fault and the words.</summary>
    internal static IEnumerable<SmokeFinding> ClippedList(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (!child.Visible || child.Width <= 0 || child.Height <= 0)
            {
                continue;
            }

            if (Problem(child) is { } problem)
            {
                yield return problem;
            }

            foreach (var inner in ClippedList(child))
            {
                yield return inner;
            }
        }
    }

    private static SmokeFinding? Problem(Control c)
    {
        var name = $"{c.GetType().Name}:{c.Name}";
        switch (c)
        {
            case Label { AutoEllipsis: true }:
                break;
            case Label or ButtonBase when c.Text.Length > 0 && !c.AutoSize:
            {
                var glyph = c is CheckBox or RadioButton ? c.LogicalToDeviceUnits(20) : c is Button ? c.LogicalToDeviceUnits(10) : 0;
                var width = Math.Max(1, c.ClientSize.Width - c.Padding.Horizontal - glyph);
                var wanted = TextRenderer.MeasureText(c.Text, c.Font, new Size(width, 100000), Wrap);
                if (wanted.Height > c.ClientSize.Height - c.Padding.Vertical + 2)
                {
                    return new SmokeFinding(name, ClipKind.Needs, $"{name} \"{Short(c.Text)}\" needs {wanted.Height}px, has {c.ClientSize.Height - c.Padding.Vertical}px");
                }

                break;
            }

            case ComboBox combo:
            {
                var room = combo.Width - combo.LogicalToDeviceUnits(30);
                foreach (var item in combo.Items)
                {
                    var text = item.ToString() ?? string.Empty;
                    if (TextRenderer.MeasureText(text, combo.Font).Width > Math.Max(room, combo.DropDownWidth - combo.LogicalToDeviceUnits(10)))
                    {
                        return new SmokeFinding(name, ClipKind.ComboItemWide, $"{name} item \"{Short(text)}\" is wider than the list");
                    }
                }

                if (combo.SelectedItem?.ToString() is { } selected && TextRenderer.MeasureText(selected, combo.Font).Width > room)
                {
                    return new SmokeFinding(name, ClipKind.ComboFieldWide, $"{name} shows \"{Short(selected)}\" wider than its field");
                }

                break;
            }

            case TreeView tree when TreeFit.FirstCut(tree) is { } cut:
                return new SmokeFinding(name, ClipKind.TreeNodeCut, $"{name} label \"{Short(cut)}\" is wider than the tree ({tree.ClientSize.Width}px, needs {TreeFit.NeededWidth(tree)}px at {tree.DeviceDpi} dpi)");

            case ListView list:
                foreach (ColumnHeader column in list.Columns)
                {
                    var headerNeed = column.Text.Length == 0 ? 0 : TextRenderer.MeasureText(column.Text, list.Font).Width + list.LogicalToDeviceUnits(14);
                    if (column.Width > 0 && headerNeed > column.Width)
                    {
                        return new SmokeFinding(name, ClipKind.HeaderWide, $"{name} header \"{Short(column.Text)}\" is wider than its column ({column.Width}px, needs {headerNeed}px at {list.DeviceDpi} dpi)");
                    }
                }

                // A scroll bar under a table takes a row's worth of height and cuts the last row in half. It is right
                // when the columns really are wider than the window; it is a fault when they fit (the vertical bar's width is counted too).
                var style = list.IsHandleCreated ? GetWindowLongPtr(list.Handle, -16).ToInt64() : 0;
                if ((style & 0x00100000) != 0)
                {
                    var total = 0;
                    foreach (ColumnHeader column in list.Columns)
                    {
                        total += column.Width;
                    }

                    var bar = (style & 0x00200000) != 0 ? SystemInformation.GetVerticalScrollBarWidthForDpi(list.FindForm()?.DeviceDpi ?? list.DeviceDpi) : 0;
                    if (total + bar > list.ClientSize.Width)
                    {
                        break;
                    }

                    var info = new ScrollInfo { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = 0x17 };
                    GetScrollInfo(list.Handle, 0, ref info);
                    return new SmokeFinding(name, ClipKind.HorizontalScrollBar, $"{name} has a horizontal scroll bar (columns {total}px in {list.ClientSize.Width}px; range {info.Min}..{info.Max}, page {info.Page}, pos {info.Pos})");
                }

                break;
        }

        if (c.Parent is { } parent && c.Dock == DockStyle.None && parent is not ScrollableControl { AutoScroll: true } && c.Visible
            && (c.Right > parent.ClientSize.Width + 1 || c.Bottom > parent.ClientSize.Height + 1))
        {
            return new SmokeFinding(name, ClipKind.SticksOut, $"{name} sticks out of {parent.Name} ({c.Right}x{c.Bottom} in {parent.ClientSize.Width}x{parent.ClientSize.Height})");
        }

        return null;
    }

    private static string Short(string text) => text.Length <= 28 ? text : text[..28] + "...";

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollInfo
    {
        public uint Size;
        public uint Mask;
        public int Min;
        public int Max;
        public uint Page;
        public int Pos;
        public int TrackPos;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo info);
}

/// <summary>Collects the visible texts of a control tree and flags the ones that are "[key]" placeholders.</summary>
internal static class SmokeText
{
    public static IEnumerable<string> Missing(Control root) => Texts(root).Where(IsPlaceholder);

    public static bool IsPlaceholder(string text) =>
        text.Contains("[gui.", StringComparison.Ordinal)
        || text.Contains("[core.", StringComparison.Ordinal)
        || text.Contains("[cli.", StringComparison.Ordinal)
        || text.Contains("[hw.", StringComparison.Ordinal)
        || text.Contains("[mgmt.", StringComparison.Ordinal);

    public static IEnumerable<string> Texts(Control control)
    {
        yield return control.Text;
        yield return control.AccessibleName ?? string.Empty;
        switch (control)
        {
            case ListView { VirtualMode: false } list:
                foreach (ColumnHeader column in list.Columns)
                {
                    yield return column.Text;
                }

                foreach (ListViewItem item in list.Items)
                {
                    foreach (ListViewItem.ListViewSubItem sub in item.SubItems)
                    {
                        yield return sub.Text;
                    }
                }

                break;
            case ListView list:
                foreach (ColumnHeader column in list.Columns)
                {
                    yield return column.Text;
                }

                break;
            case ListBox box:
                foreach (var item in box.Items)
                {
                    yield return item.ToString() ?? string.Empty;
                }

                break;
            case ComboBox combo:
                foreach (var item in combo.Items)
                {
                    yield return item.ToString() ?? string.Empty;
                }

                break;
            case TreeView tree:
                foreach (var text in NodeTexts(tree.Nodes))
                {
                    yield return text;
                }

                break;
        }

        foreach (Control child in control.Controls)
        {
            foreach (var text in Texts(child))
            {
                yield return text;
            }
        }
    }

    private static IEnumerable<string> NodeTexts(TreeNodeCollection nodes)
    {
        foreach (TreeNode node in nodes)
        {
            yield return node.Text;
            foreach (var text in NodeTexts(node.Nodes))
            {
                yield return text;
            }
        }
    }
}
