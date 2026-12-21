using PcMieru.Core.Hardware.Model;

namespace PcMieru.Gui;

/// <summary>
/// One panel per thing that can be slow: the CPU (all cores together or one graph each), the memory, and every GPU, disk
/// and network adapter. The list at the left shows each one's current value; the selected one has its graph and facts.
/// Only the selected panel is refilled each sample, and only while this page is showing.
/// </summary>
internal sealed class PerformancePage : PageBase
{
    private const string PerCoreSetting = "perf.percore";
    private const int SeriesPerGraph = 2;

    private static readonly Func<double, string> PercentAxis = v => UnitText.With("core.unit.percent", v.ToString("0", System.Globalization.CultureInfo.CurrentCulture));
    private static readonly Func<double, string> RateAxis = RateAxisText;

    /// <summary>The label of a bytes-per-second axis tick ("1.5 MB/s"); unit and pattern follow the language.</summary>
    internal static string RateAxisText(double bytesPerSecond) => Fmt.BytesPerSecond((long)bytesPerSecond);

    private readonly SummaryListBox _list = new() { Name = "perfList", Dock = DockStyle.Left };
    private readonly SectionLabel _heading = new() { Name = "perfHeading" };
    private readonly ToneLabel _detail = new() { AutoSize = true, Name = "perfDetail" };
    private readonly CheckBox _perCore = new() { AutoSize = true, Name = "perfPerCore" };

    /// <summary>What the user chose (the saved value). The box itself only shows it while the per-core values exist.</summary>
    private bool _perCoreWanted;

    private bool _syncingPerCore;
    private readonly TableLayoutPanel _graphHost = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Name = "perfGraphs" };
    private readonly GraphControl[] _graphs = [new() { Name = "perfGraph0" }, new() { Name = "perfGraph1" }];
    private readonly double[][][] _data = [[new double[SnapshotPump.HistoryLength], new double[SnapshotPump.HistoryLength]], [new double[SnapshotPump.HistoryLength], new double[SnapshotPump.HistoryLength]]];
    private readonly Panel _coreHost = new() { Dock = DockStyle.Fill, AutoScroll = true, Visible = false, Name = "perfCores" };
    private readonly List<GraphControl> _coreGraphs = [];
    private readonly List<double[]> _coreData = [];
    private readonly ToneLabel _note = new() { Dock = DockStyle.Bottom, AutoSize = false, Name = "perfNote" };
    private readonly ToneLabel _listNote = new() { Dock = DockStyle.Bottom, AutoSize = false, Visible = false, Name = "perfListNote" };
    private readonly TableLayoutPanel _stats = new() { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 4, Name = "perfStats" };
    private readonly ToneLabel[] _captions = new ToneLabel[PerfMetrics.MaxStats];
    private readonly ToneLabel[] _values = new ToneLabel[PerfMetrics.MaxStats];
    private readonly string?[] _tipText = new string?[PerfMetrics.MaxStats];
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private readonly Panel _right;
    private CpuLivePanel? _cpuLive;

    private List<PerfPanel> _panels = [];
    private PerfPanel? _current;
    private GraphSpec[] _specs = [];
    private Snapshot? _last;
    private PerfFacts _facts = PerfFacts.Empty;
    private bool _factsRequested;
    private bool _rebuilding;
    private bool _layingOut;
    private int _scaleMs;
    private string? _wanted;
    private bool _active;

    public PerformancePage(GuiContext context)
        : base(context, "performance", "gui.nav.performance")
    {
        var pad = Px(16);
        _list.Width = Px(236);
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (!_rebuilding)
            {
                SelectionChanged();
            }
        };
        _detail.SetTone(CellTone.Dim);
        _note.SetTone(CellTone.Dim);
        _note.Height = Px(28);
        _note.Padding = new Padding(pad, Px(6), pad, 0);
        _note.SizeChanged += (_, _) => FitNote();
        _note.FontChanged += (_, _) => FitNote();
        _listNote.SetTone(CellTone.Dim);
        _listNote.Padding = new Padding(pad, Px(6), pad, 0);
        _perCoreWanted = context.Settings.GetBool(PerCoreSetting, false);
        // Nothing has been sampled yet, so there are no per-core values: start unchecked and disabled and let the first
        // RefreshView (SyncPerCoreBox) show the saved choice. The handler is not attached yet, so this saves nothing.
        _perCore.Checked = false;
        _perCore.Enabled = false;
        _perCore.CheckedChanged += (_, _) =>
        {
            if (_syncingPerCore)
            {
                // The box was only repainted to match what is on screen; the saved choice is not the user's new answer.
                return;
            }

            _perCoreWanted = _perCore.Checked;
            Context.Settings.SetBool(PerCoreSetting, _perCoreWanted);
            if (_current is not null)
            {
                ConfigureView(_current);
                if (_last is { } snapshot)
                {
                    RefreshView(snapshot);
                }
            }
        };

        _graphHost.Padding = new Padding(pad, 0, pad, 0);
        _graphHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _graphHost.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.Percent, 100));
        _graphHost.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.Percent, 0));
        for (var g = 0; g < _graphs.Length; g++)
        {
            _graphs[g].Dock = DockStyle.Fill;
            _graphs[g].Margin = new Padding(0, 0, 0, g == 0 ? Px(10) : 0);
            _graphs[g].MinimumSize = new Size(Px(120), Px(80));
            _graphHost.Controls.Add(_graphs[g], 0, g);
        }

        _coreHost.SizeChanged += (_, _) => LayoutCores();

        _stats.Padding = new Padding(pad, Px(4), pad, 0);
        _stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 22));
        _stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        _stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 22));
        _stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        _stats.RowCount = PerfMetrics.MaxStats / 2;
        for (var i = 0; i < PerfMetrics.MaxStats; i++)
        {
            if (i % 2 == 0)
            {
                _stats.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.AutoSize));
            }

            _captions[i] = new ToneLabel { AutoSize = false, Height = Px(24), Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Visible = false, UseMnemonic = false };
            _values[i] = new ToneLabel { AutoSize = false, Height = Px(24), Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Visible = false, UseMnemonic = false };
            _captions[i].SetTone(CellTone.Dim);
            _stats.Controls.Add(_captions[i], (i % 2) * 2, i / 2);
            _stats.Controls.Add(_values[i], ((i % 2) * 2) + 1, i / 2);
        }

        var bar = PageLayout.Bar("perfHead", pad, [_heading, _detail], [_perCore]);
        _right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 0, pad), Name = "perfRight" };
        _right.Controls.Add(_graphHost);
        _right.Controls.Add(_coreHost);
        _right.Controls.Add(_listNote);
        _right.Controls.Add(_note);
        _right.Controls.Add(_stats);
        _right.Controls.Add(bar);
        _right.SizeChanged += (_, _) => FitCpuLive();
        _stats.SizeChanged += (_, _) => FitCpuLive();
        _note.SizeChanged += (_, _) => FitCpuLive();

        Controls.Add(_right);
        Controls.Add(_list);
        _list.TabIndex = 0;
        _perCore.TabIndex = 1;
        Context.NetworkUnitChanged += OnNetworkUnitChanged;
        ApplyLanguage();
    }

    internal SummaryListBox List => _list;

    internal ToneLabel ListNote => _listNote;

    internal CheckBox PerCoreBox => _perCore;

    /// <summary>True while the per-logical-CPU graphs (not the single total graph) are what is on screen.</summary>
    internal bool CoresShown => _coreHost.Visible;

    /// <summary>Hands the page a sample as if the pump had produced it. For tests; the page's own path is <see cref="OnSampled"/>.</summary>
    internal void FeedForTest(Snapshot snapshot) => OnSampled(snapshot);

    internal PerfPanel? Current => _current;

    internal IReadOnlyList<GraphControl> CoreGraphs => _coreGraphs;

    internal GraphControl[] Graphs => _graphs;

    internal CpuLivePanel? CpuLive => _cpuLive;

    internal IReadOnlyList<string> ShownStats => _values.Where(v => v.Visible).Select(v => _captions[Array.IndexOf(_values, v)].Text + ": " + v.Text).ToList();

    public override void OnActivated()
    {
        Context.Pump.Sampled -= OnSampled;
        Context.Pump.Sampled += OnSampled;
        Context.Pump.StateChanged -= UpdateCpuLive;
        Context.Pump.StateChanged += UpdateCpuLive;
        if (Context.NavigationArgument is { Length: > 0 } argument)
        {
            Select(argument);
        }

        if (!_factsRequested)
        {
            _factsRequested = true;
            Run(LoadFactsAsync);
        }

        if (Context.Pump.Latest is { } latest)
        {
            OnSampled(latest);
        }

        _active = true;
        UpdateCpuLive();
    }

    public override void OnDeactivated()
    {
        _active = false;
        Context.Pump.Sampled -= OnSampled;
        Context.Pump.StateChanged -= UpdateCpuLive;
        UpdateCpuLive();
    }

    internal void OnCpuPowerChanged()
    {
        _cpuLive?.SetSampling(false);
        UpdateCpuLive();
    }

    private void UpdateCpuLive()
    {
        var selected = _active && _current is { Kind: PerfKind.Cpu } && !Context.Pump.SlowMode;
        if (!selected)
        {
            _cpuLive?.Dispose();
            _cpuLive = null;
            return;
        }

        if (_cpuLive is null)
        {
            _cpuLive = new CpuLivePanel(Context, Px(16));
            _right.Controls.Add(_cpuLive);
            _right.Controls.SetChildIndex(_cpuLive, 2);
            Context.Theme.Apply(_cpuLive);
            _cpuLive.ApplyLanguage();
            FitCpuLive();
        }

        _cpuLive.SetSampling(!Context.CpuLiveSuspended && Context.Pump.Running);
    }

    private void FitCpuLive()
    {
        if (_cpuLive is { } live)
        {
            // What the bar, the statistics and the notes leave is shared with the graph, which keeps its minimum height: the live panel gives way, it scrolls.
            var taken = _right.Controls.Cast<Control>().Where(c => c != live && c.Visible && c.Dock is DockStyle.Top or DockStyle.Bottom).Sum(c => c.Height);
            var room = _right.DisplayRectangle.Height - taken - Px(80);
            live.Height = Math.Max(0, Math.Min(Math.Min(Px(230), _right.ClientSize.Height * 2 / 5), room));
        }
    }

    public override void OnNavigatedTo(ProcessKey? process)
    {
        if (Context.TakeNavigationArgument() is { Length: > 0 } argument)
        {
            Select(argument);
        }
    }

    public override void RefreshNow()
    {
        Context.Services.Hardware.Invalidate();
        Context.NotifyHardwareInvalidated();
        _factsRequested = true;
        Run(LoadFactsAsync);
        base.RefreshNow();
    }

    public override void ApplyLanguage()
    {
        _cpuLive?.ApplyLanguage();
        _perCore.Text = Strings.Get("gui.perf.percore");
        _list.AccessibleName = Strings.Get("gui.nav.performance");
        UpdateTimeScale(force: true);
        for (var g = 0; g < _graphs.Length; g++)
        {
            _graphs[g].EmptyText = Strings.Get("gui.perf.collecting");
        }

        for (var i = 0; i < _coreGraphs.Count; i++)
        {
            _coreGraphs[i].Title = Strings.Format("gui.perf.core", Fmt.Dict(("n", i.ToString(System.Globalization.CultureInfo.CurrentCulture))));
        }

        if (_last is { } snapshot)
        {
            ShowListNotices(snapshot.System);
            Rebuild(PerfMetrics.Panels(snapshot.System), snapshot);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            OnDeactivated();
            Context.NetworkUnitChanged -= OnNetworkUnitChanged;
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>An axis label of a network graph. Graph history stays in bytes per second; only the label follows the unit setting.</summary>
    private string NetworkAxis(double bytesPerSecond) => Fmt.NetRate(bytesPerSecond, Context.Settings.NetworkUnit);

    /// <summary>The unit changed: every network number on this page is written again, at once.</summary>
    private void OnNetworkUnitChanged()
    {
        if (_last is not { } snapshot)
        {
            return;
        }

        // The axis step is set per view, so it is configured again even when this page is not the one showing.
        if (_current is { } panel)
        {
            ConfigureView(panel);
        }

        // Fills the list headlines and the selected panel from the last sample, the way a new sample would.
        OnSampled(snapshot);
    }

    internal void Select(string argument)
    {
        var index = _panels.FindIndex(p => PerfMetrics.Argument(p.Kind) == argument || p.Key == argument);
        if (index >= 0)
        {
            _list.SelectedIndex = index;
        }
        else
        {
            _wanted = argument;
        }
    }

    private async Task LoadFactsAsync()
    {
        var cpu = await Context.Services.Hardware.GetAsync(HardwareCategory.Cpu).ConfigureAwait(true);
        var memory = await Context.Services.Hardware.GetAsync(HardwareCategory.Memory).ConfigureAwait(true);
        _facts = PerfFacts.From(cpu, memory);
        if (_last is { } snapshot && IsHandleCreated)
        {
            RefreshView(snapshot);
        }
    }

    private void OnSampled(Snapshot snapshot)
    {
        _last = snapshot;
        ShowListNotices(snapshot.System);
        var panels = PerfMetrics.Panels(snapshot.System);
        if (!_list.HasKeys(panels.ConvertAll(p => p.Key)))
        {
            Rebuild(panels, snapshot);
            return;
        }

        _panels = panels;
        for (var i = 0; i < panels.Count; i++)
        {
            _list.SetValue(i, PerfMetrics.Headline(panels[i], snapshot.System, Context.Settings.NetworkUnit));
        }

        if (_current is not null)
        {
            RefreshView(snapshot);
        }
    }

    /// <summary>A list that is empty because it could not be read gets a line saying so, instead of silently having no panel.</summary>
    private void ShowListNotices(SystemInfo system)
    {
        var notices = PerfMetrics.ListNotices(system);
        var text = string.Join(Environment.NewLine, notices);
        if (_listNote.Text != text)
        {
            _listNote.Text = text;
        }

        _listNote.Height = (Px(18) * Math.Max(1, notices.Count)) + Px(8);
        _listNote.Visible = notices.Count > 0;
    }

    private void Rebuild(List<PerfPanel> panels, Snapshot snapshot)
    {
        _last = snapshot;
        _panels = panels;
        var select = _current?.Key;
        if (_wanted is not null)
        {
            select = panels.FirstOrDefault(p => PerfMetrics.Argument(p.Kind) == _wanted || p.Key == _wanted)?.Key ?? select;
            _wanted = null;
        }

        _rebuilding = true;
        try
        {
            _list.SetItems([.. panels.Select(p => new SummaryItem(p.Key, p.Name, PerfMetrics.Headline(p, snapshot.System, Context.Settings.NetworkUnit)))], select);
        }
        finally
        {
            _rebuilding = false;
        }

        SelectionChanged();
    }

    private void SelectionChanged()
    {
        var index = _list.SelectedIndex;
        _current = index >= 0 && index < _panels.Count ? _panels[index] : null;
        UpdateCpuLive();
        if (_current is null)
        {
            return;
        }

        ConfigureView(_current);
        if (_last is { } snapshot)
        {
            RefreshView(snapshot);
        }
    }

    /// <summary>
    /// Says how far back the graphs reach: the left edge is "N s ago" (the readings a graph holds times the time between them),
    /// the right edge "now". Follows the interval in force, so a slower setting does not leave a wrong "60 s" on the axis.
    /// </summary>
    private void UpdateTimeScale(bool force = false)
    {
        var interval = _last?.IntervalMs is > 0 ? _last.IntervalMs : Context.Pump.EffectiveIntervalMs;
        if (interval <= 0 || (!force && interval == _scaleMs))
        {
            return;
        }

        _scaleMs = interval;
        var now = Strings.Get("gui.perf.now");
        var ago = Strings.Format("gui.perf.ago", Fmt.Dict(("span", PerfMetrics.Span(PerfMetrics.HistorySeconds(interval)))));
        for (var g = 0; g < _graphs.Length; g++)
        {
            _graphs[g].TimeStartText = ago;
            _graphs[g].TimeEndText = now;
        }

        _note.Text = Strings.Format("gui.perf.note", Fmt.Dict(("now", now), ("ago", ago), ("interval", PerfMetrics.Span(interval / 1000.0)), ("count", SnapshotPump.HistoryLength.ToString(System.Globalization.CultureInfo.CurrentCulture))));
        FitNote();
    }

    /// <summary>The note under the graphs (smoke run and tests read it).</summary>
    internal string NoteText => _note.Text;

    /// <summary>Gives the note the height its wrapped text needs at the current width and text size, so a longer language or a larger font does not cut it off.</summary>
    private void FitNote()
    {
        var width = _note.ClientSize.Width - _note.Padding.Horizontal;
        if (width <= 0 || _note.Text.Length == 0)
        {
            return;
        }

        var text = TextRenderer.MeasureText(_note.Text, _note.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Height;
        var height = Math.Max(Px(28), text + _note.Padding.Vertical + Px(4));
        if (_note.Height != height)
        {
            _note.Height = height;
        }
    }

    /// <summary>What the "per logical CPU" box should show: the saved choice, but unchecked while there are no per-core values
    /// (the box is disabled then and the graph is the single total, so a checked box would say the opposite). The saved value is not touched.</summary>
    internal static bool ShownPerCoreChecked(bool savedChoice, bool perCoreValuesAvailable) => savedChoice && perCoreValuesAvailable;

    private void SyncPerCoreBox(bool valuesAvailable)
    {
        _perCore.Enabled = valuesAvailable;
        var shown = ShownPerCoreChecked(_perCoreWanted, valuesAvailable);
        if (_perCore.Checked == shown)
        {
            return;
        }

        _syncingPerCore = true;
        try
        {
            _perCore.Checked = shown;
        }
        finally
        {
            _syncingPerCore = false;
        }
    }

    private bool ShowingCores => _perCoreWanted && _current is { Kind: PerfKind.Cpu } && _last is { System.Cpu.PerLogicalPercent.Count: > 0 };

    /// <summary>Everything that depends on which panel is selected and not on the numbers: titles, axes, which graph is visible.</summary>
    private void ConfigureView(PerfPanel panel)
    {
        _specs = PerfMetrics.Graphs(panel.Kind);
        _heading.Text = panel.Name;
        _perCore.Visible = panel.Kind == PerfKind.Cpu;
        var cores = ShowingCores;
        _graphHost.Visible = !cores;
        _coreHost.Visible = cores;
        for (var g = 0; g < _graphs.Length; g++)
        {
            var on = g < _specs.Length;
            _graphs[g].Visible = on;
            if (!on)
            {
                continue;
            }

            var spec = _specs[g];
            _graphs[g].Title = Strings.Get(spec.TitleKey);
            _graphs[g].FixedMaximum = spec.FixedMaximum;
            _graphs[g].AutoFloor = spec.AutoFloor;
            var network = spec.BytesAxis && panel.Kind == PerfKind.Network;
            _graphs[g].AxisFormatter = network ? NetworkAxis : spec.BytesAxis ? RateAxis : PercentAxis;
            _graphs[g].AxisStep = network ? NetworkUnits.AxisStep(Context.Settings.NetworkUnit) : 1;
            for (var s = 0; s < SeriesPerGraph; s++)
            {
                _graphs[g].SetSeriesName(s, s < spec.SeriesKeys.Length ? Strings.Get(spec.SeriesKeys[s]) : string.Empty);
            }
        }

        _graphHost.RowStyles[0].Height = _specs.Length == 1 ? 100 : 60;
        _graphHost.RowStyles[1].Height = _specs.Length == 1 ? 0 : 40;
    }

    /// <summary>The per-sample work for the selected panel: refill its arrays, set the values, repaint what is on screen.</summary>
    private void RefreshView(Snapshot snapshot)
    {
        if (_current is not { } panel)
        {
            return;
        }

        var history = Context.Pump.History;
        var count = Math.Min(history.Count, SnapshotPump.HistoryLength);
        var offset = history.Count - count;
        UpdateTimeScale();
        var headline = PerfMetrics.Headline(panel, snapshot.System, Context.Settings.NetworkUnit);
        _detail.Text = PerfMetrics.Detail(panel, snapshot.System, _facts);
        SyncPerCoreBox(snapshot.System.Cpu.PerLogicalPercent.Count > 0);

        if (ShowingCores)
        {
            if (!_coreHost.Visible)
            {
                ConfigureView(panel);
            }

            FillCores(snapshot, history, count, offset);
        }
        else
        {
            if (_coreHost.Visible)
            {
                ConfigureView(panel);
            }

            for (var t = 0; t < count; t++)
            {
                var point = PerfMetrics.GraphPoint(panel, history[offset + t].System);
                _data[0][0][t] = point.Primary;
                _data[0][1][t] = point.PrimaryOther;
                _data[1][0][t] = point.Secondary;
                _data[1][1][t] = point.SecondaryOther;
            }

            for (var g = 0; g < _specs.Length; g++)
            {
                var spec = _specs[g];
                for (var s = 0; s < SeriesPerGraph; s++)
                {
                    _graphs[g].SetSeries(s, _data[g][s], s < spec.Series ? count : 0);
                }

                _graphs[g].ValueText = g == 0 ? headline : GraphValue(panel, snapshot, g);
                _graphs[g].Invalidate();
            }
        }

        ShowStats(PerfMetrics.Stats(panel, snapshot, _facts, Context.Settings.NetworkUnit));
    }

    private static string GraphValue(PerfPanel panel, Snapshot snapshot, int graph)
    {
        var system = snapshot.System;
        switch (panel.Kind)
        {
            case PerfKind.Gpu when system.Gpus.FirstOrDefault(g => g.Id == panel.DeviceId) is { } gpu:
                return gpu.DedicatedUsedBytes.TryGet(out var used) && gpu.DedicatedTotalBytes.TryGet(out var total)
                    ? Fmt.Bytes(used) + " / " + Fmt.Bytes(total)
                    : Fmt.Dash;
            case PerfKind.Disk when system.Disks.FirstOrDefault(d => d.Id == panel.DeviceId) is { } disk:
                return Fmt.Rate(disk.ReadBytesPerSec, disk.WriteBytesPerSec);
            default:
                return Fmt.Dash;
        }
    }

    private void FillCores(Snapshot snapshot, IReadOnlyList<Snapshot> history, int count, int offset)
    {
        var cores = snapshot.System.Cpu.PerLogicalPercent;
        EnsureCores(cores.Count);
        for (var c = 0; c < _coreGraphs.Count; c++)
        {
            var values = _coreData[c];
            for (var t = 0; t < count; t++)
            {
                var per = history[offset + t].System.Cpu.PerLogicalPercent;
                values[t] = c < per.Count && per[c].TryGet(out var v) ? v : double.NaN;
            }

            _coreGraphs[c].SetSeries(0, values, count);
            _coreGraphs[c].ValueText = c < cores.Count ? Fmt.Percent(cores[c]) : Fmt.Dash;
            _coreGraphs[c].Invalidate();
        }
    }

    private void EnsureCores(int count)
    {
        if (count == _coreGraphs.Count)
        {
            return;
        }

        _coreHost.SuspendLayout();
        foreach (var old in _coreGraphs)
        {
            _coreHost.Controls.Remove(old);
            old.Dispose();
        }

        _coreGraphs.Clear();
        _coreData.Clear();
        for (var i = 0; i < count; i++)
        {
            var graph = new GraphControl
            {
                Name = "perfCore" + i,
                MinimumSize = Size.Empty,
                FixedMaximum = 100,
                Title = Strings.Format("gui.perf.core", Fmt.Dict(("n", i.ToString(System.Globalization.CultureInfo.CurrentCulture)))),
                AxisFormatter = null,
            };
            _coreGraphs.Add(graph);
            _coreData.Add(new double[SnapshotPump.HistoryLength]);
            _coreHost.Controls.Add(graph);
        }

        Context.Theme.Apply(_coreHost);
        _coreHost.ResumeLayout(performLayout: false);
        LayoutCores();
    }

    /// <summary>Lays the per-processor graphs out in rows of equal cells; a page that does not fit scrolls.</summary>
    private void LayoutCores()
    {
        if (_coreGraphs.Count == 0 || _layingOut)
        {
            return;
        }

        _layingOut = true;
        try
        {
            var pad = Px(16);
            var gap = Px(8);
            var width = _coreHost.ClientSize.Width - (pad * 2);
            var height = _coreHost.ClientSize.Height;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            _coreHost.AutoScrollPosition = Point.Empty;
            var n = _coreGraphs.Count;
            var columns = Math.Clamp((width + gap) / (Px(150) + gap), 1, n);
            var rows = (n + columns - 1) / columns;
            var cellWidth = (width - (gap * (columns - 1))) / columns;
            var cellHeight = Math.Max(Px(84), (height - (gap * (rows - 1))) / rows);
            for (var i = 0; i < n; i++)
            {
                _coreGraphs[i].SetBounds(pad + ((i % columns) * (cellWidth + gap)), i / columns * (cellHeight + gap), cellWidth, cellHeight);
            }

            var total = (rows * (cellHeight + gap)) - gap;
            _coreHost.AutoScrollMinSize = total > height ? new Size(0, total) : Size.Empty;
        }
        finally
        {
            _layingOut = false;
        }
    }

    private void ShowStats(List<StatLine> lines)
    {
        for (var i = 0; i < PerfMetrics.MaxStats; i++)
        {
            if (i >= lines.Count)
            {
                _captions[i].Visible = false;
                _values[i].Visible = false;
                continue;
            }

            var line = lines[i];
            _captions[i].Text = line.Label;
            _values[i].Text = line.Value;
            _values[i].SetTone(line.Dim ? CellTone.Dim : CellTone.Normal);
            _captions[i].Visible = true;
            _values[i].Visible = true;
            var tip = string.IsNullOrEmpty(line.Tip) ? null : line.Tip;
            if (_tipText[i] != tip)
            {
                _tipText[i] = tip;
                _tips.SetToolTip(_values[i], tip);
            }
        }
    }
}

internal static class PerfStrings
{
    public static readonly StringEntry[] All =
    [
        new("gui.perf.cpu", "CPU", "CPU"),
        new("gui.perf.live.details", "CPU 詳細計測", "CPU live details"),
        new("gui.perf.live.instances", @"PDH \Processor Information のインスタンス別 % Processor Performance",
            @"% Processor Performance by PDH \Processor Information instance"),
        new("gui.perf.live.zoneClassMissing", "WMI の熱ゾーンクラスを利用できません", "WMI thermal zone class unavailable"),
        new("gui.perf.live.celsius", "°C", "°C"),
        new("gui.perf.live.row", "{0}　{1}", "{0}   {1}"),
        new("gui.perf.live.withReason", "{0}（{1}）", "{0} ({1})"),
        new("gui.perf.live.estimate", "論理 CPU の実効クロック（区間推定）", "Effective clock per logical CPU (interval estimate)"),
        new("gui.perf.live.estimated", "［推定］", "[estimated]"),
        new("gui.perf.live.instantaneous", "コアの瞬時クロック", "Instantaneous core clock"),
        new("gui.perf.live.multiplier", "コアの現在の倍率", "Current core multiplier"),
        new("gui.perf.live.packageTemp", "CPU パッケージ温度", "CPU package temperature"),
        new("gui.perf.live.coreTemp", "CPU コア温度", "CPU core temperatures"),
        new("gui.perf.live.tjMax", "TjMax までの距離", "Distance to TjMax"),
        new("gui.perf.live.power", "CPU パッケージ電力（合計）", "CPU package power (total)"),
        new("gui.perf.live.thermal", "ACPI 熱ゾーン温度", "ACPI thermal zone temperatures"),
        new("gui.perf.live.zone", "ゾーン {0}　{1}", "Zone {0}  {1}"),
        new("gui.perf.live.physicalCore", "物理コア {0}", "Physical core {0}"),
        new("gui.perf.live.efficiency", "（効率クラス {0}）", "(efficiency class {0})"),
        new("gui.perf.live.logicalCpu", "G{0}/CPU {1}  {2}", "G{0}/CPU {1}  {2}"),
        new("gui.perf.live.unsupported", "取得非対応", "Unsupported"),
        new("gui.perf.live.denied", "アクセス拒否", "Access denied"),
        new("gui.perf.live.notCollected", "未採取", "Not collected"),
        new("gui.perf.live.timeout", "時間切れ", "Timed out"),
        new("gui.perf.live.error", "取得エラー", "Read error"),
        new("gui.perf.live.gone", "対象なし", "Target gone"),
        new("gui.perf.live.instantaneousClock", "瞬時値の取得元なし", "no instantaneous clock source"),
        new("gui.perf.live.currentMultiplier", "実倍率の取得元なし", "no actual multiplier source"),
        new("gui.perf.live.dtsUnavailable", "DTS などの値を取得できません", "DTS readings unavailable"),
        new("gui.perf.live.mapping", "PDH インスタンスと論理 CPU の対応を確認できません", "PDH instances could not be matched to logical CPUs"),
        new("gui.perf.live.nominal", "基準周波数を確認できません", "reference frequency could not be verified"),
        new("gui.perf.live.invalidSample", "有効な区間値なし", "no valid interval reading"),
        new("gui.perf.live.baseline", "区間の基準点なし", "no interval baseline"),
        new("gui.perf.live.counterMissing", "PDH カウンタなし", "PDH counter unavailable"),
        new("gui.perf.live.instanceMissing", "PDH インスタンスなし", "PDH instance unavailable"),
        new("gui.perf.live.packageMissing", "_PKG インスタンスなし", "no _PKG instance"),
        new("gui.perf.live.zoneMissing", "熱ゾーンの値が提供されていません", "no thermal zone readings exposed"),
        new("gui.perf.live.zoneUnits", "0.1 K の単位を確認できません", "0.1 K units could not be verified"),
        new("gui.perf.live.pdhNote", "電力は Energy Meter の _PKG の合計です。",
            "Power sums Energy Meter _PKG instances."),
        new("gui.perf.live.acpiNote", "ACPI 熱ゾーンは WMI が報告するゾーンです。ゾーンは複数の部品を含むことがあります。",
            "ACPI thermal zones are reported by WMI. A zone can cover multiple components."),
        new("gui.perf.memory", "メモリ", "Memory"),
        new("gui.perf.disk", "ディスク {name}", "Disk {name}"),
        new("gui.perf.percore", "論理CPUごとに表示", "Show each logical CPU separately"),
        new("gui.perf.core", "論理CPU {n}", "Logical CPU {n}"),
        new("gui.perf.note", "グラフの右端が「{now}」、左端が「{ago}」です（{interval}ごとに測った直近 {count} 回分）", "The right edge is \"{now}\" and the left edge is \"{ago}\" (the last {count} readings, one every {interval})"),
        new("gui.perf.now", "現在", "Now"),
        new("gui.perf.ago", "{span}前", "{span} ago"),
        new("gui.perf.span.sec", "{n} 秒", "{n} s"),
        new("gui.perf.span.min", "{n} 分", "{n} min"),
        new("gui.perf.collecting", "データ収集中…", "Collecting data…"),
        new("gui.perf.list.gpu", "GPU", "GPU"),
        new("gui.perf.list.disks", "ディスク", "Disks"),
        new("gui.perf.list.nics", "ネットワーク", "Network adapters"),
        new("gui.perf.list.unread", "{list} を一覧に出せません（{status}）", "{list} cannot be listed ({status})"),
        new("gui.perf.total", "合計 {size}", "{size} in total"),
        new("gui.perf.link", "リンク速度 {speed}", "Link speed {speed}"),
        new("gui.fmt.temp", "{value} ℃", "{value} C"),

        new("gui.perf.g.cpu", "使用率", "Usage"),
        new("gui.perf.g.memory", "メモリの使用量", "Memory in use"),
        new("gui.perf.g.gpu", "GPU の使用率（いちばん忙しい処理）", "GPU usage (busiest engine)"),
        new("gui.perf.g.gpumem", "専用メモリの使用量", "Dedicated memory in use"),
        new("gui.perf.g.diskactive", "アクティブな時間", "Active time"),
        new("gui.perf.g.diskrate", "読み書きの速さ", "Read and write speed"),
        new("gui.perf.g.netrate", "通信の速さ", "Network speed"),
        new("gui.perf.read", "読み取り", "Read"),
        new("gui.perf.write", "書き込み", "Write"),
        new("gui.perf.send", "送信", "Send"),
        new("gui.perf.receive", "受信", "Receive"),

        new("gui.perf.s.usage", "使用率", "Usage"),
        new("gui.perf.s.speed", "現在のクロック", "Current clock"),
        new("gui.perf.s.logical", "論理CPU数", "Logical CPUs"),
        new("gui.perf.s.cores", "コア数", "Cores"),
        new("gui.perf.s.base", "基本クロック", "Base clock"),
        new("gui.perf.s.l1", "L1 キャッシュ", "L1 cache"),
        new("gui.perf.s.l2", "L2 キャッシュ", "L2 cache"),
        new("gui.perf.s.l3", "L3 キャッシュ", "L3 cache"),
        new("gui.perf.s.processes", "プロセスの数", "Processes"),
        new("gui.perf.s.uptime", "起動してからの時間", "Up time"),
        new("gui.perf.s.used", "使用中", "In use"),
        new("gui.perf.s.available", "空き", "Available"),
        new("gui.perf.s.commit", "コミット済み", "Committed"),
        new("gui.perf.s.cache", "キャッシュ", "Cached"),
        new("gui.perf.s.paged", "ページプール", "Paged pool"),
        new("gui.perf.s.nonpaged", "非ページプール", "Non-paged pool"),
        new("gui.perf.s.slots", "スロットの使用", "Slots used"),
        new("gui.perf.s.memtype", "種類", "Type"),
        new("gui.perf.s.memspeed", "動作速度（設定値）", "Speed (configured)"),
        new("gui.perf.s.active", "アクティブな時間", "Active time"),
        new("gui.perf.s.read", "読み取り", "Read"),
        new("gui.perf.s.write", "書き込み", "Write"),
        new("gui.perf.s.response", "平均の応答時間", "Average response time"),
        new("gui.perf.s.send", "送信", "Send"),
        new("gui.perf.s.receive", "受信", "Receive"),
        new("gui.perf.s.link", "リンク速度", "Link speed"),
        new("gui.perf.s.state", "状態", "Status"),
        new("gui.perf.s.up", "接続中", "Connected"),
        new("gui.perf.s.down", "つながっていません", "Not connected"),
        new("gui.perf.s.dedicated", "専用メモリ", "Dedicated memory"),
        new("gui.perf.s.shared", "共有メモリ", "Shared memory"),
        new("gui.perf.s.temp", "温度", "Temperature"),
        new("gui.perf.s.power", "消費電力", "Power"),
        new("gui.perf.s.power.driver", "消費電力（ドライバーの報告値）", "Power (driver report)"),
        new(
            "gui.perf.s.power.driver.tip",
            "AMD のドライバーが報告する GPU の電力です。チップが実際に使っている電力とは限りません。",
            "The GPU power the AMD driver reports. It may not be the power the chip really draws."),
        new("gui.perf.s.fan", "ファン", "Fan"),
        new("gui.perf.s.clock", "クロック", "Clock"),
        new("gui.perf.s.engine", "処理 {type}", "Engine {type}"),
        new("gui.perf.s.cpupower", "CPU パッケージ電力", "CPU package power"),
        new("gui.perf.s.ac", "AC 電源", "AC power"),
        new("gui.perf.s.ac.on", "接続中", "Plugged in"),
        new("gui.perf.s.ac.off", "バッテリー駆動", "On battery"),
        new("gui.perf.s.battery", "バッテリー", "Battery"),
        new("gui.perf.s.battery.charging", "充電中", "charging"),
        new("gui.perf.s.battery.plugged", "AC 接続", "plugged in"),
        new("gui.perf.s.battery.discharging", "放電中", "on battery"),
        new("gui.perf.s.battery.unknown", "状態不明", "state unknown"),
        new("gui.perf.s.limit", "クロックの制限理由", "Clock limit reasons"),
        new("gui.perf.reason.none", "なし", "None"),
        new("gui.perf.reason.other", "その他（ドライバーの新しい理由）", "Other (a reason newer than this app knows)"),
        new("gui.perf.reason.gpuIdle", "アイドル", "GPU idle"),
        new("gui.perf.reason.applicationsClocksSetting", "アプリによるクロック設定", "Application clock setting"),
        new("gui.perf.reason.swPowerCap", "電力上限（ソフトウェア）", "Power cap (software)"),
        new("gui.perf.reason.hwSlowdown", "ハードウェアによる減速", "Hardware slowdown"),
        new("gui.perf.reason.syncBoost", "同期ブースト", "Sync boost"),
        new("gui.perf.reason.swThermalSlowdown", "温度による減速（ソフトウェア）", "Thermal slowdown (software)"),
        new("gui.perf.reason.hwThermalSlowdown", "温度による減速（ハードウェア）", "Thermal slowdown (hardware)"),
        new("gui.perf.reason.hwPowerBrakeSlowdown", "電源ブレーキによる減速", "Power brake slowdown"),
        new("gui.perf.reason.displayClockSetting", "ディスプレイのクロック設定", "Display clock setting"),
    ];
}
