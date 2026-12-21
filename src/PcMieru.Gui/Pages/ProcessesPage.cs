using System.Globalization;

namespace PcMieru.Gui;

/// <summary>
/// Process list. Virtual and owner-drawn, so 500 processes cost no more than the rows on screen. Every sample updates
/// the model, finds the selected process again by its identity (PID + start time, never a row number) and repaints.
/// While a row is selected or the menu is open the order is held, so the row under the pointer never runs away.
/// </summary>
internal sealed partial class ProcessesPage : PageBase
{
    private sealed record ColumnSpec(ProcessColumn Column, string Key, int Width, HorizontalAlignment Align, bool Default);

    private static readonly ColumnSpec[] Specs =
    [
        // What a first-time reader looks at: name, how busy, how big, state. PID and the fine I/O split are one click away
        // in the column chooser. Network is on by default but fills only once the user starts the meter (it costs one UAC prompt).
        // Leave room for a wider translated header (e.g. Arbeitsspeicher) and the final State column.
        new(ProcessColumn.Name, "gui.proc.col.name", 170, HorizontalAlignment.Left, true),
        new(ProcessColumn.Pid, "gui.proc.col.pid", 64, HorizontalAlignment.Right, false),
        new(ProcessColumn.Cpu, "gui.proc.col.cpu", 68, HorizontalAlignment.Right, true),
        new(ProcessColumn.Memory, "gui.proc.col.memory", 84, HorizontalAlignment.Right, true),
        new(ProcessColumn.Disk, "gui.proc.col.disk", 92, HorizontalAlignment.Right, true),
        new(ProcessColumn.IoRead, "gui.proc.col.ioread", 100, HorizontalAlignment.Right, false),
        new(ProcessColumn.IoWrite, "gui.proc.col.iowrite", 100, HorizontalAlignment.Right, false),
        new(ProcessColumn.Network, "gui.proc.col.network", 100, HorizontalAlignment.Right, true),
        new(ProcessColumn.NetSend, "gui.proc.col.netsend", 100, HorizontalAlignment.Right, false),
        new(ProcessColumn.NetReceive, "gui.proc.col.netreceive", 100, HorizontalAlignment.Right, false),
        new(ProcessColumn.Gpu, "gui.proc.col.gpu", 60, HorizontalAlignment.Right, true),
        new(ProcessColumn.State, "gui.proc.col.state", 110, HorizontalAlignment.Left, true),
        new(ProcessColumn.Threads, "gui.proc.col.threads", 96, HorizontalAlignment.Right, false),
        new(ProcessColumn.Handles, "gui.proc.col.handles", 96, HorizontalAlignment.Right, false),
        new(ProcessColumn.WorkingSet, "gui.proc.col.workingset", 116, HorizontalAlignment.Right, false),
        new(ProcessColumn.Commit, "gui.proc.col.commit", 110, HorizontalAlignment.Right, false),
        new(ProcessColumn.Priority, "gui.proc.col.priority", 110, HorizontalAlignment.Left, false),
        new(ProcessColumn.Session, "gui.proc.col.session", 110, HorizontalAlignment.Right, false),
        new(ProcessColumn.Started, "gui.proc.col.started", 170, HorizontalAlignment.Left, false),
    ];

    private sealed record ViewOption(ProcessViewMode Mode, string Key, string Saved);

    /// <summary>The View box, in order. Grouped is the default; "no groups" is how to find the heaviest process overall.</summary>
    private static readonly ViewOption[] ViewOptions =
    [
        new(ProcessViewMode.List, "gui.proc.view.list", "list"),
        new(ProcessViewMode.Flat, "gui.proc.view.flat", "flat"),
        new(ProcessViewMode.Tree, "gui.proc.view.tree", "tree"),
    ];

    private static readonly ProcessColumn[] LegacyDefault =
    [
        ProcessColumn.Name, ProcessColumn.Pid, ProcessColumn.Cpu, ProcessColumn.Memory,
        ProcessColumn.IoRead, ProcessColumn.IoWrite, ProcessColumn.Gpu, ProcessColumn.State,
    ];

    /// <summary>CPU at or above this share is shown in the accent colour (always together with the number).</summary>
    private const double HighCpuPercent = 50;

    private const long HighMemoryBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// The load cue bars are drawn against the heaviest row on screen, but never against less than these: on a quiet PC a
    /// process at 2 % must not fill the cell as a full bar would.
    /// </summary>
    private const double BarCpuFloorPercent = 20;

    private const double BarMemoryFloorBytes = 1024.0 * 1024 * 1024;

    /// <summary>1 MB/s (8 Mbps): a process at 50 kB/s must not fill the cell on a quiet connection.</summary>
    private const double BarNetFloorBytes = 1_000_000;

    /// <summary>The column layout version a saved <c>proc.cols</c> has been brought up to: 1 means the Network column was offered once.</summary>
    private const string ColumnLayoutSetting = "proc.cols.v";

    private const int ColumnLayoutVersion = 1;

    private double _barCpuScale = BarCpuFloorPercent;
    private double _barMemoryScale = BarMemoryFloorBytes;
    private double _barNetScale = BarNetFloorBytes;

    /// <summary>The memory columns in megabytes only (a column that can be compared by eye), instead of MB and GB as each size fits.</summary>
    private bool _memoryInMb;

    internal sealed record NavigationState(string Filter, ProcessKey? Selected, string SelectedName, int TopRow, ProcessKey? TopKey, ProcessKey[] Collapsed);

    private NavigationState? _restore;
    private readonly ProcessTableModel _model = new();
    private readonly ProcessClassifier _classifier;
    private readonly DetailsCache _details;
    private readonly ProcessIconCache _icons;
    private readonly List<ColumnSpec> _visible = [];
    private readonly Dictionary<ProcessColumn, int> _widths = [];
    private readonly HashSet<ProcessColumn> _shown = [];

    private readonly GridView _list = new() { Name = "processList" };
    private readonly ProcessDetailPane _pane = new();
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, FixedPanel = FixedPanel.Panel2, Name = "processSplit" };
    private readonly TextBox _filter = new() { Name = "processFilter", Anchor = AnchorStyles.Left };
    private readonly Label _filterLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left, Name = "processFilterLabel" };
    private readonly Label _viewLabel = new() { AutoSize = true, Anchor = AnchorStyles.Right, Name = "processViewLabel" };
    private readonly ComboBox _view = new() { Name = "processView", DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Right };
    private readonly Button _columns = new() { Name = "processColumns", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Button _run = new() { Name = "processRun", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Button _meter = new() { Name = "processNetMeter", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Button _detailToggle = new() { Name = "processDetailToggle", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Label _count = new() { AutoSize = true, Name = "processCount", Margin = new Padding(0, 0, 16, 0), Anchor = AnchorStyles.Left };
    private readonly ToneLabel _hint = new() { AutoSize = true, Name = "processHint", Anchor = AnchorStyles.Left };
    private readonly Button _taskManager = new() { AutoSize = true, Margin = new Padding(0, 0, 12, 0), Name = "processTaskManager" };
    private readonly ContextMenuStrip _menu = new() { Name = "processMenu" };
    private readonly ContextMenuStrip _columnMenu = new() { Name = "processColumnMenu" };
    private readonly ToolTip _tips = new() { ShowAlways = true };

    private ProcessKey? _selectedKey;
    private string _selectedName = string.Empty;
    private ProtectionVerdict? _verdict;
    private bool _updating;
    private bool _menuOpen;
    private bool _resortNext;
    private bool _goneShown;
    private bool _splitReady;
    private bool _detailShown = true;
    private Bitmap? _shield;

    /// <summary>False when the icon source is the sample-data stand-in: no icons will ever come, so no empty slot is kept in front of the names.</summary>
    private readonly bool _iconSlots;

    public ProcessesPage(GuiContext context)
        : base(context, "processes", "gui.nav.processes")
    {
        _restore = context.ProcessView;
        if (_restore is { } saved)
        {
            _model.RestoreCollapsed(saved.Collapsed);
        }

        _filter.Text = _restore?.Filter ?? string.Empty;
        _model.Filter = _filter.Text;
        var groups = context.Services.ProcessGroups;
        _classifier = context.Services.Snapshots is IFakeImplementation
            ? ProcessClassifier.ForSampleData(groups)
            : new ProcessClassifier(WindowProbe.VisibleWindowPids, groups);
        _details = new DetailsCache(context.Services.ProcessDetails, this);
        _icons = new ProcessIconCache(context.Services.ProcessIcons, this);
        _iconSlots = context.Services.ProcessIcons is not IFakeImplementation;
        _details.Loaded += key =>
        {
            if (key == _selectedKey)
            {
                ShowSelected();
            }

            // The path is what the icon is looked up by, so a row whose details just arrived may now ask for its icon.
            QueueRepaint();
        };
        _icons.Loaded += () =>
        {
            QueueRepaint();
            ShowPaneIcon();
        };

        LoadColumnChoices();
        _detailShown = context.Settings.GetBool("proc.detail", true);
        _memoryInMb = context.Settings.GetBool("proc.memmb", false);
        _model.Mode = (ViewOptions.FirstOrDefault(o => o.Saved == context.Settings.GetValue("proc.view")) ?? ViewOptions[0]).Mode;
        if (Enum.TryParse<ProcessColumn>(context.Settings.GetValue("proc.sort"), out var sort) && Enum.IsDefined(sort))
        {
            _model.SetSort(sort, context.Settings.GetBool("proc.desc", true));
        }

        _list.Cells = Cell;
        if (context.Measure is not null)
        {
            // --measure only: the list reports what each paint drew, so the first paint with rows and the first with CPU values can be marked.
            _list.PaintObserver = NotePainted;
        }

        _list.RowStyles = row => row >= 0 && row < _model.Count && _model[row].IsGroup ? RowStyle.Header : RowStyle.Normal;
        _list.CellTip = CellTip;
        _list.ContextMenuStrip = _menu;
        _list.ColumnClick += OnColumnClick;
        _list.SelectedIndexChanged += OnSelectionChanged;
        _list.ExpanderClicked += OnExpanderClicked;
        _list.KeyDown += OnListKeyDown;
        _list.TabIndex = 6;
        _menu.Opening += OnMenuOpening;
        _menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            QueueResort();
        };

        _filter.TextChanged += (_, _) =>
        {
            _model.Filter = _filter.Text;
            _resortNext = true;
            Reload();
            UpdateFooter();
        };
        _filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && _filter.Text.Length > 0)
            {
                _filter.Clear();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Down && _list.VirtualListSize > 0)
            {
                _list.Focus();
                e.Handled = true;
            }
        };
        _view.SelectedIndexChanged += (_, _) =>
        {
            if (_updating || _view.SelectedIndex < 0)
            {
                return;
            }

            _model.Mode = ViewOptions[Math.Min(_view.SelectedIndex, ViewOptions.Length - 1)].Mode;
            Reload();
        };
        _columns.Click += (_, _) => ShowColumnMenu();
        _detailToggle.Click += (_, _) => SetDetailShown(!_detailShown);
        _run.Click += (_, _) => RunNewTask();
        _taskManager.Click += async (_, _) =>
        {
            _taskManager.Enabled = false;
            var opened = await Task.Factory.StartNew(TaskManagerLauncher.Real().Open,
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (!IsDisposed && !Disposing)
            {
                _taskManager.Enabled = true;
                if (!opened)
                {
                    Context.ReportKey("gui.proc.taskmgr.failed");
                }
            }
        };
        _pane.EndRequested += () => Run(TerminateSelectedAsync);
        _pane.FolderRequested += OpenSelectedFolder;
        _pane.WebRequested += SearchSelectedOnWeb;
        _pane.NetworkUnit = context.Settings.NetworkUnit;
        _pane.NetworkMissingTip = value => AdminHint.ForNetMeter(NetMeterUi.MissingTip(Context.NetMeter.State, value), Context.NetMeter.State.Status);
        _meter.Click += (_, _) => OnMeterClick();
        context.NetMeter.StateChanged += OnMeterStateChanged;
        context.NetworkUnitChanged += OnNetworkUnitChanged;

        BuildLayout();
        _split.Panel2Collapsed = !_detailShown;
        RebuildColumns();
        _list.ColumnsRescaled += (_, _) => WidenToHeaders(); // the widths were scaled by the ratio of the new size; the words of a header do not scale exactly like that
        _split.SplitterMoved += (_, _) =>
        {
            if (_splitReady)
            {
                _pane.Invalidate();
            }
        };
        ApplyLanguage();
    }

    /// <summary>Rows the list currently shows, group headers included. For the smoke run and tests.</summary>
    public int VisibleRowCount => _list.VirtualListSize;

    internal ProcessTableModel Model => _model;

    /// <summary>
    /// <c>--measure</c>: a paint of the list finished and drew these cells. It is "painted with rows" when a drawn cell belongs to a process row (not a
    /// group header), and "painted with CPU values" when a drawn cell of the CPU column belongs to a process whose CPU share has a value (the first
    /// sample has none: it has no baseline). The decision is made from what was drawn, not from when the data arrived. Stops watching once both
    /// marks are written, so a normal paint costs nothing afterwards.
    /// </summary>
    internal void NotePainted(IReadOnlyList<(int Row, int Column)> drawn)
    {
        if (Context.Measure is not { } marks)
        {
            return;
        }

        var cpuColumn = _visible.FindIndex(s => s.Column == ProcessColumn.Cpu);
        var rows = false;
        var cpu = false;
        foreach (var (row, column) in drawn)
        {
            if (row < 0 || row >= _model.Count || _model[row].Process is not { } process)
            {
                continue;
            }

            rows = true;
            if (column == cpuColumn && process.CpuPercent.TryGet(out _))
            {
                cpu = true;
            }
        }

        marks.Painted(rows, cpu);
        if (marks.Done)
        {
            _list.PaintObserver = null;
        }
    }

    /// <summary>
    /// <c>--measure</c>: one more sample reached the page. The watch ends after <see cref="MeasureMarks.WatchSamples"/> samples or
    /// <see cref="MeasureMarks.WatchTime"/> since the first paint even when the CPU mark never came (it stays missing), so a list that never
    /// shows CPU values does not record every paint for the rest of the run.
    /// </summary>
    private void NoteSampled()
    {
        if (Context.Measure is not { } marks)
        {
            return;
        }

        marks.Sampled();
        if (marks.Done)
        {
            _list.PaintObserver = null;
        }
    }

    internal GridView List => _list;

    internal ProcessDetailPane Pane => _pane;

    internal ProcessKey? SelectedKey => _selectedKey;

    internal bool IsFrozen => _model.Frozen;

    /// <summary>The processes among the first rows from the top of the view whose program icon is ready (for the smoke run).</summary>
    internal IEnumerable<ProcessKey> KeysWithIcon(int rows = 30) =>
        Enumerable.Range(Math.Max(_list.TopItem?.Index ?? 0, 0), Math.Min(rows, _model.Count))
            .Where(i => i < _model.Count && _model[i].Process is { } p && IconOf(p.Key) is not null)
            .Select(i => _model[i].Process!.Key);

    internal int IconsReady(int rows = 30) => KeysWithIcon(rows).Count();

    internal IReadOnlyList<ProcessColumn> VisibleColumns => [.. _visible.Select(s => s.Column)];

    /// <summary>What the list would draw in the cell of <paramref name="column"/> on <paramref name="row"/> (for the self-check); empty if the column is hidden.</summary>
    internal GridCell CellAt(int row, ProcessColumn column)
    {
        var index = _visible.FindIndex(s => s.Column == column);
        return index < 0 ? new GridCell(string.Empty) : Cell(row, index);
    }

    internal TextBox FilterBox => _filter;

    public override void OnActivated()
    {
        Context.Pump.Sampled -= OnSampled;
        Context.Pump.Sampled += OnSampled;
        if (Context.Pump.Latest is { } latest)
        {
            OnSampled(latest);
        }
    }

    public override void OnDeactivated()
    {
        Context.Pump.Sampled -= OnSampled;
    }

    public override void RefreshNow()
    {
        _resortNext = true;
        if (Context.Pump.Latest is { } latest)
        {
            OnSampled(latest);
        }

        _ = Context.Pump.TickAsync();
    }

    public override bool FocusSearch()
    {
        _filter.Focus();
        _filter.SelectAll();
        return true;
    }

    public override bool HandleDelete()
    {
        if (_selectedKey is null)
        {
            return false;
        }

        Run(TerminateSelectedAsync);
        return true;
    }

    public override void OnNavigatedTo(ProcessKey? process)
    {
        if (process is not { } key)
        {
            return;
        }

        if (_filter.Text.Length > 0)
        {
            _filter.Clear();
        }

        if (Context.Pump.Latest is { } latest)
        {
            OnSampled(latest);
        }

        var index = _model.IndexOf(key);
        if (index >= 0)
        {
            _list.SelectRow(index);
            _list.Focus();
        }
    }

    internal override bool ReleaseWhenHidden => true;

    public override void SaveState()
    {
        var top = _list.TopRow;
        var topKey = top < _model.Count ? _model[top].Process?.Key : null;
        Context.ProcessView = _restore is { } saved
            ? saved with { Filter = _filter.Text }
            : new NavigationState(_filter.Text, _selectedKey, _selectedName, top, topKey, _model.SaveCollapsed());

        var settings = Context.Settings;
        settings.SetValue("proc.view", ViewOptions.First(o => o.Mode == _model.Mode).Saved);
        settings.SetValue("proc.sort", _model.SortColumn.ToString());
        settings.SetBool("proc.desc", _model.Descending);
        settings.SetValue("proc.cols", string.Join(",", Specs.Where(s => _shown.Contains(s.Column)).Select(s => s.Column.ToString())));
        CaptureWidths();
        foreach (var (column, width) in _widths)
        {
            settings.SetInt("proc.w." + column, width);
        }

        settings.SetBool("proc.detail", _detailShown);
        settings.SetBool("proc.memmb", _memoryInMb);
        if (_splitReady && !_split.Panel2Collapsed && _split.Panel2.Width > 0)
        {
            settings.SetInt("proc.split", ToLogical(_split.Panel2.Width));
        }
    }

    public override void ApplyLanguage()
    {
        _updating = true;
        try
        {
            _filterLabel.Text = Strings.Get("gui.proc.filter");
            _viewLabel.Text = Strings.Get("gui.proc.view.label");
            _columns.Text = Strings.Get("gui.proc.columns");
            _run.Text = Strings.Get("gui.proc.run");
            _taskManager.Text = Strings.Get("gui.proc.taskmgr");
            _detailToggle.Text = Strings.Get(_detailShown ? "gui.proc.detail.hide" : "gui.proc.detail.show");
            ApplyMeterState();
            var mode = _model.Mode;
            _view.BeginUpdate();
            _view.Items.Clear();
            foreach (var option in ViewOptions)
            {
                _view.Items.Add(Strings.Get(option.Key));
            }

            _view.SelectedIndex = Math.Max(0, Array.FindIndex(ViewOptions, o => o.Mode == mode));
            _view.EndUpdate();
        }
        finally
        {
            _updating = false;
        }

        _filter.AccessibleName = Strings.Get("gui.proc.filter");
        _view.AccessibleName = Strings.Get("gui.proc.view.label");
        _list.AccessibleName = Strings.Get("gui.nav.processes");
        _tips.SetToolTip(_filter, Strings.Get("gui.proc.filter.tip"));
        _tips.SetToolTip(_view, Strings.Get("gui.proc.view.tip"));
        _tips.SetToolTip(_columns, Strings.Get("gui.proc.columns.tip"));
        _tips.SetToolTip(_detailToggle, Strings.Get("gui.proc.detail.toggle.tip"));
        foreach (ColumnHeader header in _list.Columns)
        {
            if (header.Tag is ColumnSpec spec)
            {
                header.Text = Strings.Get(spec.Key);
            }
        }

        WidenToHeaders();
        _list.FitLastColumn();
        _pane.ApplyLanguage();
        UpdateFooter();
        ShowSelected();
        _list.Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplySplit();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        ApplySplit();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Context.Pump.Sampled -= OnSampled;
            Context.NetMeter.StateChanged -= OnMeterStateChanged;
            Context.NetworkUnitChanged -= OnNetworkUnitChanged;
            _tips.Dispose();
            _menu.Dispose();
            _columnMenu.Dispose();
            _meter.Image = null;
            _shield?.Dispose();
            _icons.Dispose();
        }

        base.Dispose(disposing);
    }

    private int ToLogical(int device) => (int)Math.Round(device * 96.0 / Math.Max(DeviceDpi, 96));

    private void BuildLayout()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 9,
            RowCount = 1,
            Padding = new Padding(Px(12), Px(10), Px(12), Px(8)),
            Name = "processBar",
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(200)));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _filterLabel.Margin = new Padding(0, 0, Px(8), 0);
        _filter.Width = Px(190);
        _filter.Margin = new Padding(0);
        _viewLabel.Margin = new Padding(0, 0, Px(8), 0);
        _view.Width = Px(140);
        _view.Margin = new Padding(0, 0, Px(12), 0);
        _columns.MinimumSize = new Size(Px(72), Px(30));
        _columns.Margin = new Padding(0, 0, Px(8), 0);
        _detailToggle.MinimumSize = new Size(Px(96), Px(30));
        _detailToggle.Margin = new Padding(0, 0, Px(8), 0);
        _run.MinimumSize = new Size(Px(150), Px(30));
        _run.Margin = new Padding(0);

        // Wide enough for the longest of its three texts, so the bar does not shift when the state changes.
        _meter.MinimumSize = new Size(Px(150), Px(30));
        _meter.Margin = new Padding(0, 0, Px(16), 0);
        _meter.ImageAlign = ContentAlignment.MiddleLeft;
        _meter.TextImageRelation = TextImageRelation.ImageBeforeText;
        _filter.TabIndex = 0;
        _meter.TabIndex = 1;
        _view.TabIndex = 2;
        _columns.TabIndex = 3;
        _detailToggle.TabIndex = 4;
        _run.TabIndex = 5;
        bar.Controls.Add(_filterLabel, 0, 0);
        bar.Controls.Add(_filter, 1, 0);
        bar.Controls.Add(_meter, 3, 0);
        bar.Controls.Add(_viewLabel, 4, 0);
        bar.Controls.Add(_view, 5, 0);
        bar.Controls.Add(_columns, 6, 0);
        bar.Controls.Add(_detailToggle, 7, 0);
        bar.Controls.Add(_run, 8, 0);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, Px(32)),
            WrapContents = false,
            Padding = new Padding(Px(12), Px(7), Px(12), 0),
            Name = "processFooter",
        };
        _hint.SetTone(CellTone.Dim);
        footer.Controls.Add(_count);
        footer.Controls.Add(_taskManager);
        footer.Controls.Add(_hint);

        _split.Panel1.Controls.Add(_list);
        _split.Panel2.Controls.Add(_pane);
        _split.SplitterWidth = Px(4);

        // Dock order: the last control added is laid out outermost, so the filling split goes in first.
        Controls.Add(_split);
        Controls.Add(footer);
        Controls.Add(bar);
    }

    /// <summary>The split can only be positioned once it has a size. The detail pane keeps its width when the window is resized.</summary>
    private void ApplySplit()
    {
        // Both minima must fit even when the page is first opened at the smallest window size.
        // The list can scroll, but the detail pane needs room for whole words and its action buttons.
        const int DetailMinimum = 230;
        var listMinimum = Px(290);
        var detailMinimum = Px(DetailMinimum);
        if (_splitReady || !IsHandleCreated || _split.Width < listMinimum + detailMinimum + _split.SplitterWidth)
        {
            return;
        }

        // The minimum sizes only fit once the split has a real width; set earlier they throw.
        // Opened up for the moment: the distance is worked out against both panels even when the user keeps the detail hidden.
        _split.Panel2Collapsed = false;
        _split.Panel1MinSize = listMinimum;
        _split.Panel2MinSize = detailMinimum;
        var wanted = Px(Math.Clamp(Context.Settings.GetInt("proc.split", 290), DetailMinimum, 700));
        var distance = _split.Width - wanted - _split.SplitterWidth;
        _split.SplitterDistance = Math.Clamp(distance, _split.Panel1MinSize, _split.Width - _split.Panel2MinSize - _split.SplitterWidth);
        _splitReady = true;
        _split.Panel2Collapsed = !_detailShown;
    }

    /// <summary>
    /// Hides or shows the detail pane. With it hidden the list gets the whole width (a wide table wants it); the choice is kept.
    /// Selecting a row never opens it by itself, so the list does not jump sideways under the pointer.
    /// </summary>
    internal void SetDetailShown(bool shown)
    {
        _detailShown = shown;
        _split.Panel2Collapsed = !shown;
        _detailToggle.Text = Strings.Get(shown ? "gui.proc.detail.hide" : "gui.proc.detail.show");
        _list.FitLastColumn();
        _list.Invalidate();
    }

    private void LoadColumnChoices()
    {
        _shown.Clear();
        var saved = Context.Settings.GetValue("proc.cols");
        if (!string.IsNullOrEmpty(saved))
        {
            foreach (var part in saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Enum.TryParse<ProcessColumn>(part, out var column) && Enum.IsDefined(column))
                {
                    _shown.Add(column);
                }
            }
        }

        // Migrate the old factory default on the first load. A recreated page reads the columns saved by the user in this window.
        if (Context.ProcessView is null && _shown.Count == LegacyDefault.Length && LegacyDefault.All(_shown.Contains))
        {
            _shown.Clear();
        }

        // The Network column came after users had saved their choice of columns. A saved set gets it once; the version marker
        // then makes a later hide stick. A first run has no saved set and the defaults already include it.
        if (_shown.Count > 0 && Context.Settings.GetInt(ColumnLayoutSetting, 0) < ColumnLayoutVersion)
        {
            _shown.Add(ProcessColumn.Network);
        }

        Context.Settings.SetInt(ColumnLayoutSetting, ColumnLayoutVersion);

        if (_shown.Count == 0)
        {
            foreach (var spec in Specs.Where(s => s.Default))
            {
                _shown.Add(spec.Column);
            }
        }

        _shown.Add(ProcessColumn.Name);
        foreach (var spec in Specs)
        {
            _widths[spec.Column] = Math.Clamp(Context.Settings.GetInt("proc.w." + spec.Column, spec.Width), 40, 900);
        }
    }

    private void CaptureWidths()
    {
        for (var i = 0; i < _list.Columns.Count - 1; i++)
        {
            if (_list.Columns[i].Tag is ColumnSpec spec && _list.Columns[i].Width > 0)
            {
                _widths[spec.Column] = Math.Clamp(_list.ToLogicalWidth(_list.Columns[i].Width), 40, 900);
            }
        }
    }

    private void RebuildColumns()
    {
        CaptureWidths();
        _visible.Clear();
        _list.BeginUpdate();
        try
        {
            _list.Columns.Clear();
            foreach (var spec in Specs)
            {
                if (!_shown.Contains(spec.Column))
                {
                    continue;
                }

                _visible.Add(spec);
                _list.Columns.Add(new ColumnHeader
                {
                    Text = Strings.Get(spec.Key),
                    TextAlign = spec.Align,
                    Width = _list.ColumnWidth(_widths[spec.Column]),
                    Tag = spec,
                });
            }

            WidenToHeaders();
        }
        finally
        {
            _list.EndUpdate();
        }

        SyncSortIndicator();
        _list.FitLastColumn();
    }

    /// <summary>A header is never narrower than its own words need, in any language: a long translation ("Arbeitsspeicher") widens its column past the width the code or the settings file gives it, instead of being cut off.</summary>
    private void WidenToHeaders()
    {
        for (var i = 0; i < _list.Columns.Count; i++)
        {
            _list.Columns[i].Width = Math.Max(_list.Columns[i].Width, _list.HeaderNeed(i));
        }
    }

    private void SyncSortIndicator()
    {
        var index = _visible.FindIndex(s => s.Column == _model.SortColumn);
        _list.SetSort(index, _model.Descending);
    }

    private void ShowColumnMenu()
    {
        _columnMenu.Items.Clear();
        foreach (var spec in Specs)
        {
            var item = new ToolStripMenuItem(Strings.Get(spec.Key))
            {
                Checked = _shown.Contains(spec.Column),
                Enabled = spec.Column != ProcessColumn.Name,
                Tag = spec.Column,
                ToolTipText = spec.Column switch
                {
                    ProcessColumn.Network => Strings.Get("gui.proc.col.network.hint"),
                    ProcessColumn.NetSend or ProcessColumn.NetReceive => Strings.Get("gui.proc.col.netdir.hint"),
                    _ => null,
                },
            };
            item.Click += (_, _) =>
            {
                var column = (ProcessColumn)item.Tag!;
                if (!_shown.Remove(column))
                {
                    _shown.Add(column);
                }

                RebuildColumns();
                _list.Invalidate();
            };
            _columnMenu.Items.Add(item);
        }

        _columnMenu.Items.Add(new ToolStripSeparator());
        _columnMenu.Items.Add(new ToolStripMenuItem(Strings.Get("gui.proc.memunit.label")) { Enabled = false });
        foreach (var (inMb, key) in new[] { (false, "gui.proc.memunit.auto"), (true, "gui.proc.memunit.mb") })
        {
            var unit = new ToolStripMenuItem(Strings.Get(key)) { Checked = _memoryInMb == inMb, CheckOnClick = false };
            unit.Click += (_, _) => SetMemoryInMb(inMb);
            _columnMenu.Items.Add(unit);
        }

        // The same four choices as the Settings page; the choice goes through the context, so both stay in step.
        _columnMenu.Items.Add(new ToolStripSeparator());
        _columnMenu.Items.Add(new ToolStripMenuItem(Strings.Get("gui.proc.netunit.label")) { Enabled = false });
        foreach (var choice in NetworkUnits.All)
        {
            var netUnit = new ToolStripMenuItem(NetworkUnits.Label(choice)) { Checked = Context.Settings.NetworkUnit == choice, CheckOnClick = false, Tag = choice };
            netUnit.Click += (_, _) => Context.SetNetworkUnit(choice);
            _columnMenu.Items.Add(netUnit);
        }

        Context.Theme.StyleMenu(_columnMenu);
        _columnMenu.Show(_columns, new Point(0, _columns.Height));
    }

    private void OnColumnClick(object? sender, ColumnClickEventArgs e)
    {
        if (e.Column < 0 || e.Column >= _visible.Count)
        {
            return;
        }

        _model.SortBy(_visible[e.Column].Column);
        SyncSortIndicator();
        Reload();
    }

    private void OnExpanderClicked(int row)
    {
        if (row >= 0 && row < _model.Count && _model[row].Process is { } p && _model[row].HasChildren)
        {
            _model.ToggleExpanded(p.Key);
            Reload();
        }
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_model.Mode != ProcessViewMode.Tree || e.Modifiers != Keys.None || _list.SelectedRow is not (>= 0 and var row) || row >= _model.Count)
        {
            return;
        }

        var current = _model[row];
        if (current.Process is not { } p || !current.HasChildren)
        {
            return;
        }

        if ((e.KeyCode == Keys.Right && !current.Expanded) || (e.KeyCode == Keys.Left && current.Expanded))
        {
            _model.ToggleExpanded(p.Key);
            Reload();
            e.Handled = true;
        }
    }

    internal void OnSampled(Snapshot snapshot)
    {
        _classifier.Refresh();
        _model.Frozen = ComputeFrozen();
        _model.Update(snapshot, _classifier.Classify);
        if (_resortNext)
        {
            _resortNext = false;
            _model.Resort();
        }

        Reload();
        RestoreNavigation();
        if (_selectedKey is { } key)
        {
            if (_model.Find(key) is { } info)
            {
                _selectedName = info.Name;
                _pane.UpdateNumbers(info);
                _goneShown = false;
            }
            else if (!_goneShown)
            {
                _goneShown = true;
                _model.Frozen = false;
                _pane.ShowGone(_selectedName);
            }
        }

        UpdateFooter();
        NoteSampled();
    }

    private void RestoreNavigation()
    {
        if (_restore is not { } saved || !_list.IsHandleCreated || (_model.Count == 0 && saved.Selected is null))
        {
            return;
        }

        _restore = null;
        if (saved.Selected is { } selected)
        {
            if (_model.IndexOf(selected) is >= 0 and var row)
            {
                _list.SelectRow(row, scroll: false);
            }
            else
            {
                _selectedKey = selected;
                _selectedName = saved.SelectedName;
                if (_model.Find(selected) is not null)
                {
                    _verdict = Context.Services.Protection.Evaluate(selected);
                    ShowSelected();
                }
            }
        }

        var top = saved.TopKey is { } key ? _model.IndexOf(key) : -1;
        _list.RestoreTopRow(top >= 0 ? top : saved.TopRow);
    }

    private bool ComputeFrozen() => _menuOpen || (_selectedKey is not null && _list.SelectedRow >= 0);

    /// <summary>Pushes the model into the list: row count, selection by identity, repaint. Never scrolls on its own.</summary>
    private void Reload()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        MeasureBars();
        _updating = true;
        try
        {
            if (_list.VirtualListSize != _model.Count)
            {
                _list.VirtualListSize = _model.Count;
            }

            if (_selectedKey is { } key)
            {
                var index = _model.IndexOf(key);
                if (index != _list.SelectedRow)
                {
                    _list.SelectRow(index, scroll: false);
                }
            }
        }
        finally
        {
            _updating = false;
        }

        _list.Invalidate();
    }

    /// <summary>
    /// What a full load cue bar means right now: the heaviest process among the rows of the list (not the idle one), or the
    /// floor if all are lighter. Once per refresh, not once per paint.
    /// </summary>
    private void MeasureBars()
    {
        var cpu = BarCpuFloorPercent;
        var memory = BarMemoryFloorBytes;
        var network = BarNetFloorBytes;
        for (var i = 0; i < _model.Count; i++)
        {
            if (_model[i].Process is not { } p || p.Key.Pid == 0)
            {
                continue;
            }

            network = Math.Max(network, ProcessTableModel.NetRate(p));

            if (p.CpuPercent.TryGet(out var share) && share > cpu)
            {
                cpu = share;
            }

            if (p.PrivateWorkingSetBytes > memory)
            {
                memory = p.PrivateWorkingSetBytes;
            }
        }

        _barCpuScale = cpu;
        _barMemoryScale = memory;
        _barNetScale = network;
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (_updating)
        {
            return;
        }

        var row = _list.SelectedRow;
        ProcessKey? key = row >= 0 && row < _model.Count && _model[row].Process is { } p ? p.Key : null;
        if (key == _selectedKey && key is not null)
        {
            return;
        }

        _selectedKey = key;
        _goneShown = false;
        _verdict = key is { } k ? Context.Services.Protection.Evaluate(k) : null;
        if (key is { } selected && _model.Find(selected) is { } info)
        {
            _selectedName = info.Name;
        }

        ShowSelected();
        _model.Frozen = ComputeFrozen();
        if (key is null)
        {
            QueueResort();
        }
    }

    /// <summary>
    /// A native list reports "nothing selected" a moment before "this row selected" when the user clicks another row.
    /// Sorting at that instant would move the row from under the click, so the re-sort waits until the dust settles.
    /// </summary>
    private void QueueResort()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        BeginInvoke(() =>
        {
            if (IsDisposed || _menuOpen || _list.SelectedRow >= 0 || (_selectedKey is not null && _model.IndexOf(_selectedKey.Value) >= 0))
            {
                return;
            }

            _model.Frozen = false;
            _model.Resort();
            Reload();
        });
    }

    private void ShowSelected()
    {
        if (_selectedKey is not { } key)
        {
            _pane.ShowNothing();
            return;
        }

        if (_model.Find(key) is not { } info)
        {
            _pane.ShowGone(_selectedName);
            return;
        }

        _pane.ShowProcess(info, _details.TryGet(key), _verdict, ParentText(info));
        ShowPaneIcon();
    }

    /// <summary>The selected process's icon in the detail pane (nothing while the path or the icon is not known yet).</summary>
    private void ShowPaneIcon() =>
        _pane.SetIcon(_selectedKey is { } key && _model.Find(key) is not null ? IconOf(key) : null);

    /// <summary>The icon of a process's image file. Asks for the details (for the path) and then the icon; null until both are known.</summary>
    private Image? IconOf(ProcessKey key) =>
        _details.TryGet(key) is { } details && details.Path.TryGet(out var path) ? _icons.TryGet(path) : null;

    private bool _repaintQueued;

    /// <summary>Icons and details arrive in bursts (one per visible row); one repaint covers the burst.</summary>
    private void QueueRepaint()
    {
        if (_repaintQueued || !IsHandleCreated || IsDisposed)
        {
            return;
        }

        _repaintQueued = true;
        BeginInvoke(() =>
        {
            _repaintQueued = false;
            if (!IsDisposed)
            {
                _list.Invalidate();
            }
        });
    }

    private string ParentText(ProcessInfo info)
    {
        if (info.ParentKey is { } parentKey && _model.Find(parentKey) is { } parent)
        {
            return parent.Name + " (" + parent.Key.Pid.ToString(CultureInfo.CurrentCulture) + ")";
        }

        return info.ParentPid > 0 ? "PID " + info.ParentPid.ToString(CultureInfo.CurrentCulture) : string.Empty;
    }

    private void UpdateFooter()
    {
        _count.Text = Strings.Format("gui.proc.count", Fmt.Dict(
            ("shown", _model.ShownProcesses.ToString(CultureInfo.CurrentCulture)),
            ("total", _model.TotalCount.ToString(CultureInfo.CurrentCulture))));
        _hint.Text = _model.Frozen ? Strings.Get("gui.proc.frozen") : string.Empty;
    }

    private GridCell Cell(int row, int column)
    {
        if (row < 0 || row >= _model.Count || column < 0 || column >= _visible.Count)
        {
            return new GridCell(string.Empty);
        }

        var line = _model[row];
        if (line.Process is not { } p)
        {
            if (column != 0)
            {
                return new GridCell(string.Empty);
            }

            return new GridCell(GroupName(line.Group) + " (" + line.GroupCount.ToString(CultureInfo.CurrentCulture) + ")") { Bold = true };
        }

        switch (_visible[column].Column)
        {
            case ProcessColumn.Name:
                return new GridCell(p.Name)
                {
                    Indent = _model.Mode == ProcessViewMode.Tree ? line.Depth : 0,
                    Glyph = line.HasChildren ? (line.Expanded ? ExpanderGlyph.Expanded : ExpanderGlyph.Collapsed) : ExpanderGlyph.None,
                    IconSlot = _iconSlots,
                    Icon = IconOf(p.Key),
                };
            case ProcessColumn.Pid:
                return new GridCell(p.Key.Pid.ToString(CultureInfo.CurrentCulture));
            case ProcessColumn.Cpu:
            {
                // "System Idle Process" is the CPU nobody used, not a load: no bar.
                var cpu = Number(p.CpuPercent, highlight: HighCpuPercent);
                cpu.Bar = p.Key.Pid != 0 && p.CpuPercent.TryGet(out var share) ? share / _barCpuScale : 0;
                return cpu;
            }

            case ProcessColumn.Memory:
                return new GridCell(MemoryText(p.PrivateWorkingSetBytes), p.PrivateWorkingSetBytes >= HighMemoryBytes ? CellTone.Accent : CellTone.Normal)
                {
                    Bar = p.PrivateWorkingSetBytes / _barMemoryScale,
                };
            case ProcessColumn.Disk:
                return p.IoReadBytesPerSec.IsOk || p.IoWriteBytesPerSec.IsOk
                    ? new GridCell(Fmt.Rate(p.IoReadBytesPerSec, p.IoWriteBytesPerSec))
                    : new GridCell(Fmt.Dash, CellTone.Dim);
            case ProcessColumn.IoRead:
                return Rate(p.IoReadBytesPerSec);
            case ProcessColumn.IoWrite:
                return Rate(p.IoWriteBytesPerSec);
            case ProcessColumn.Network:
                return p.NetSendBytesPerSec.IsOk || p.NetReceiveBytesPerSec.IsOk
                    ? new GridCell(Fmt.NetRate(p.NetSendBytesPerSec, p.NetReceiveBytesPerSec, Context.Settings.NetworkUnit))
                    {
                        Bar = ProcessTableModel.NetRate(p) / _barNetScale,
                    }
                    : new GridCell(Fmt.Dash, CellTone.Dim);
            case ProcessColumn.NetSend:
                return NetRate(p.NetSendBytesPerSec);
            case ProcessColumn.NetReceive:
                return NetRate(p.NetReceiveBytesPerSec);
            case ProcessColumn.Gpu:
                return Number(p.GpuPercent, highlight: double.MaxValue);
            case ProcessColumn.State:
                return State(p);
            case ProcessColumn.Threads:
                return new GridCell(Fmt.Int(p.ThreadCount));
            case ProcessColumn.Handles:
                return new GridCell(Fmt.Int(p.HandleCount));
            case ProcessColumn.WorkingSet:
                return new GridCell(MemoryText(p.WorkingSetBytes));
            case ProcessColumn.Commit:
                return new GridCell(MemoryText(p.CommitBytes));
            case ProcessColumn.Priority:
                return new GridCell(PriorityText(p.BasePriority));
            case ProcessColumn.Session:
                return new GridCell(p.SessionId.ToString(CultureInfo.CurrentCulture));
            case ProcessColumn.Started:
                return new GridCell(Fmt.Started(p.Key));
            default:
                return new GridCell(string.Empty);
        }
    }

    /// <summary>Chooses megabytes only (true) or MB and GB as each size fits (false) for the memory columns.</summary>
    internal void SetMemoryInMb(bool value)
    {
        _memoryInMb = value;
        _list.Invalidate();
    }

    private string MemoryText(long bytes) => _memoryInMb ? Fmt.Megabytes(bytes) : Fmt.Bytes(bytes);

    private static GridCell Number(Value<double> value, double highlight) =>
        value.TryGet(out var v)
            ? new GridCell(UnitText.With("core.unit.percent", v.ToString("0.0", CultureInfo.CurrentCulture)), v >= highlight ? CellTone.Accent : CellTone.Normal)
            : new GridCell(Fmt.Dash, CellTone.Dim);

    private static GridCell Rate(Value<double> value) =>
        value.TryGet(out _) ? new GridCell(Fmt.Rate(value)) : new GridCell(Fmt.Dash, CellTone.Dim);

    private GridCell NetRate(Value<double> value) =>
        value.TryGet(out _) ? new GridCell(Fmt.NetRate(value, Context.Settings.NetworkUnit)) : new GridCell(Fmt.Dash, CellTone.Dim);

    private static GridCell State(ProcessInfo p)
    {
        if (!p.State.TryGet(out var state))
        {
            return new GridCell(Fmt.Dash, CellTone.Dim);
        }

        // Not responding is shown in words and in the accent colour; the colour is never the only signal.
        return new GridCell(
            Strings.Get("gui.proc.state." + state.ToString().ToLowerInvariant()),
            state == ProcessState.NotResponding ? CellTone.Accent : state == ProcessState.Suspended ? CellTone.Dim : CellTone.Normal);
    }

    private static string PriorityText(int basePriority) => basePriority switch
    {
        4 or 6 or 8 or 10 or 13 or 24 => Strings.Get("gui.proc.priority." + basePriority.ToString(CultureInfo.InvariantCulture)),
        _ => basePriority.ToString(CultureInfo.CurrentCulture),
    };

    private static string GroupName(ProcessGroup group) => Strings.Get(group switch
    {
        ProcessGroup.App => "gui.proc.group.apps",
        ProcessGroup.Windows => "gui.proc.group.windows",
        _ => "gui.proc.group.background",
    });

    /// <summary>
    /// The program's own description ("Google Chrome") under the exe name, once its details are in. The list itself keeps the
    /// exe name, so sorting, searching and what is read aloud all agree with what is on screen.
    /// </summary>
    private string? NameTip(ProcessInfo p) =>
        ProcessDetailPane.FriendlyName(_details.TryGet(p.Key), p.Name) is { } friendly ? friendly : null;

    private string? CellTip(int row, int column)
    {
        if (row < 0 || row >= _model.Count || column < 0 || column >= _visible.Count)
        {
            return null;
        }

        var line = _model[row];
        if (line.Process is not { } p)
        {
            return column == 0 ? Strings.Get("gui.proc.group.help") : null;
        }

        return _visible[column].Column switch
        {
            ProcessColumn.Name => NameTip(p),
            ProcessColumn.Disk when !p.IoReadBytesPerSec.IsOk && !p.IoWriteBytesPerSec.IsOk => Fmt.MissingTip(p.IoReadBytesPerSec),
            ProcessColumn.Disk => Strings.Get("gui.proc.col.disk.hint"),
            ProcessColumn.Network when !p.NetSendBytesPerSec.IsOk && !p.NetReceiveBytesPerSec.IsOk => AdminHint.ForNetMeter(NetMeterUi.MissingTip(Context.NetMeter.State, p.NetSendBytesPerSec), Context.NetMeter.State.Status),
            ProcessColumn.NetSend when !p.NetSendBytesPerSec.IsOk => AdminHint.ForNetMeter(NetMeterUi.MissingTip(Context.NetMeter.State, p.NetSendBytesPerSec), Context.NetMeter.State.Status),
            ProcessColumn.NetReceive when !p.NetReceiveBytesPerSec.IsOk => AdminHint.ForNetMeter(NetMeterUi.MissingTip(Context.NetMeter.State, p.NetReceiveBytesPerSec), Context.NetMeter.State.Status),
            ProcessColumn.Network => Strings.Get("gui.proc.col.network.hint"),
            ProcessColumn.NetSend or ProcessColumn.NetReceive => Strings.Get("gui.proc.col.netdir.hint"),
            ProcessColumn.Cpu when !p.CpuPercent.IsOk => Fmt.MissingTip(p.CpuPercent),
            ProcessColumn.Gpu when !p.GpuPercent.IsOk => Fmt.MissingTip(p.GpuPercent),
            ProcessColumn.IoRead when !p.IoReadBytesPerSec.IsOk => Fmt.MissingTip(p.IoReadBytesPerSec),
            ProcessColumn.IoWrite when !p.IoWriteBytesPerSec.IsOk => Fmt.MissingTip(p.IoWriteBytesPerSec),
            ProcessColumn.State when !p.State.IsOk => Fmt.MissingTip(p.State),
            ProcessColumn.IoRead or ProcessColumn.IoWrite => Strings.Get("gui.proc.col.io.hint"),
            ProcessColumn.Memory => Strings.Get("gui.proc.col.memory.hint"),
            _ => null,
        };
    }
}
