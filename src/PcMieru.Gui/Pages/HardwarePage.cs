using System.Globalization;
using System.Text.Json.Nodes;
using PcMieru.Checks.Build;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Share;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Gui;

/// <summary>
/// The PC's parts. A tree of categories on the left (items such as each GPU, memory module or drive volume below them) and,
/// on the right, a property grid with the value, the status and the source of every value. Ids and serial numbers are
/// folded under a "details" row. Copy as text or JSON, with personal data hidden by default. What could not be read is
/// shown as such, with the reason on hover, never as an empty cell or a zero.
/// </summary>
internal sealed class HardwarePage : PageBase
{
    private const int LabelColumn = 0;
    private const int ValueColumn = 1;
    private const int StatusColumn = 2;
    private const int HintLength = 72;

    private readonly TreeView _tree = new() { Name = "partsTree" };
    private TableLayoutPanel? _body;
    private readonly GridView _grid = new() { Name = "partsGrid" };
    private readonly Button _reload = new() { Name = "partsReload", AutoSize = true };
    private readonly Button _copyText = new() { Name = "partsCopyText", AutoSize = true, Enabled = false };
    private readonly Button _copyJson = new() { Name = "partsCopyJson", AutoSize = true, Enabled = false };
    private readonly Button _share = new() { Name = "partsShare", AutoSize = true };
    private readonly Button _buildCode = new() { Name = "partsBuildCode", AutoSize = true };
    private readonly Button _displayProtection = new() { Name = "partsDisplayProtection", AutoSize = true, Visible = false };
    private readonly CheckBox _redact = new() { Name = "partsRedact", AutoSize = true, Checked = true };
    private readonly Label _stamp = new() { AutoSize = true, Name = "partsStamp", Margin = new Padding(0, 0, 16, 0) };
    private readonly ToneLabel _hint = new() { AutoSize = true, Name = "partsHint" };
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private readonly List<Line> _lines = [];

    internal sealed record NavigationState(string SelectedId, string? TreeTopId, string[] Expanded, int SelectedRow, int TopRow);

    private NavigationState? _restore;
    private JsonObject? _root;
    private List<PartsNode> _nodes = [];
    private DateTime _collected;
    private string _selectedId = "cpu";
    private bool _expertOpen;
    private bool _loaded;
    private bool _reloadNeeded;
    private CancellationTokenSource? _loadCancel;
    private CancellationTokenSource? _detailsCancel;
    private StaticPartsSession? _staticSession;
    private StaticHardwareStrings? _staticStrings;
    private readonly Dictionary<HardwareCategory, StaticPartDetails> _staticDetails = new();
    private int _staticGeneration;
    private bool _active;
    private bool _building;
    private DisplayProtectionDialog? _displayDialog;

    /// <summary>How often the live GPU block is read while one GPU is shown (SPEC-1208 3.3: every two seconds, only while the view is open).</summary>
    internal const int GpuDetailPeriodMs = 2000;

    private GpuDetailSession? _gpuSession;
    private string? _gpuSessionKey;
    private string? _gpuSessionNode;
    private GpuDetailSample? _gpuSample;
    private System.Windows.Forms.Timer? _gpuTimer;
    private CancellationTokenSource? _gpuCancel;
    private bool _gpuPolling;
    private int _gpuEpoch;

    public HardwarePage(GuiContext context)
        : base(context, "hardware", "gui.nav.hardware")
    {
        _expertOpen = context.Settings.GetBool("hw.expert", false);
        _restore = context.HardwareView;
        _selectedId = _restore?.SelectedId ?? _selectedId;

        _tree.Dock = DockStyle.Fill;
        _tree.BorderStyle = BorderStyle.None;
        _tree.HideSelection = false;
        _tree.ShowLines = false;
        _tree.FullRowSelect = true;
        _tree.ItemHeight = Px(28);
        _tree.AfterSelect += (_, e) =>
        {
            if (!_building && e.Node?.Tag is PartsNode node)
            {
                _selectedId = node.Id;
                if (node.CategoryKey != "display")
                {
                    _displayDialog?.Close();
                }

                ShowNode(node);
                if (_active && IsReady && _loadCancel is null)
                {
                    LoadSelectedDetails();
                }
            }
        };

        PageLayout.Prepare(
            _grid,
            Strings.Get("gui.nav.hardware"),
            (string.Empty, Px(210), HorizontalAlignment.Left),
            (string.Empty, Px(380), HorizontalAlignment.Left),
            (string.Empty, Px(130), HorizontalAlignment.Left));
        _grid.FillColumn = ValueColumn;
        _grid.ScrollsBackWhenWhole = true;
        _grid.Cells = Cell;
        _grid.RowStyles = row => row >= 0 && row < _lines.Count && _lines[row].Row is null ? RowStyle.Header : RowStyle.Normal;
        _grid.CellTip = CellTip;
        _grid.ExpanderClicked += ToggleExpert;
        _grid.KeyDown += OnGridKey;
        _grid.SelectedIndexChanged += (_, _) => UpdateHint();
        _grid.SizeChanged += (_, _) => _grid.FitLastColumn();

        _reload.MinimumSize = new Size(Px(88), Px(30));
        _copyText.MinimumSize = new Size(Px(88), Px(30));
        _copyJson.MinimumSize = new Size(Px(88), Px(30));
        _share.MinimumSize = new Size(Px(88), Px(30));
        _buildCode.MinimumSize = new Size(Px(88), Px(30));
        _reload.Click += (_, _) => RefreshNow();
        _copyText.Click += (_, _) => Copy(json: false);
        _copyJson.Click += (_, _) => Copy(json: true);
        _share.Click += (_, _) => Run(ShareAsync);
        _buildCode.Click += (_, _) => Run(BuildCodeAsync);
        _displayProtection.Click += (_, _) => OpenDisplayProtection();
        _redact.Checked = Context.Services.Redactor.Enabled && context.Settings.GetBool("hw.redact", true);
        _redact.Enabled = Context.Services.Redactor.Enabled;
        _redact.CheckedChanged += (_, _) => context.Settings.SetBool("hw.redact", _redact.Checked);

        _reload.TabIndex = 0;
        _tree.TabIndex = 1;
        _grid.TabIndex = 2;
        _redact.TabIndex = 3;
        _copyText.TabIndex = 4;
        _copyJson.TabIndex = 5;
        _share.TabIndex = 6;
        _buildCode.TabIndex = 7;
        _displayProtection.TabIndex = 8;

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Name = "partsBody" };
        _body = body;
        body.SizeChanged += (_, _) => FitTreePane();
        _tree.FontChanged += (_, _) => FitTreePane();
        _tree.ShowNodeToolTips = true;
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(260)));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.Percent, 100));
        _tree.Margin = Padding.Empty;
        _grid.Margin = Padding.Empty;
        body.Controls.Add(_tree, 0, 0);
        body.Controls.Add(_grid, 1, 0);

        var pad = Px(12);
        Controls.Add(body);
        Controls.Add(PageLayout.Footer("partsFooter", pad, _stamp, _hint));
        // The share button has a bar of its own under the first one: the first bar already fills the page's width at the window's
        // smallest size, and a button this wide would push the copy buttons off the right edge.
        var shareBar = PageLayout.Bar("partsShareBar", pad, [_share, _buildCode, _displayProtection], []);
        shareBar.Padding = new Padding(pad, 0, pad, pad * 2 / 3);
        Controls.Add(shareBar);
        Controls.Add(PageLayout.Bar("partsBar", pad, [_reload], [_redact, _copyText, _copyJson]));
        ApplyLanguage();
        Context.HardwareInvalidated += OnHardwareInvalidated;
    }

    internal TreeView Tree => _tree;

    internal GridView Grid => _grid;

    internal CheckBox RedactBox => _redact;

    internal IReadOnlyList<PartsNode> Nodes => _nodes;

    internal bool ExpertOpen => _expertOpen;

    internal int LineCount => _lines.Count;

    /// <summary>The line under the list (the general hint, or the selected row's source or reason).</summary>
    internal string HintText => _hint.Text;

    internal PartsRow? RowAt(int index) => index >= 0 && index < _lines.Count ? _lines[index].Row : null;

    public override bool IsReady => _loaded && !_reloadNeeded;

    internal bool Loaded => _loaded;

    public override void OnActivated()
    {
        if (_reloadNeeded && _loaded)
        {
            _restore = RememberNavigation();
            _root = null;
            _loaded = false;
            _nodes = [];
            RebuildTree();
        }

        _active = true;
        Context.Pump.StateChanged -= OnPumpStateChanged; // never twice, whatever order the shell calls these in
        Context.Pump.StateChanged += OnPumpStateChanged;
        SyncGpuDetail(_tree.SelectedNode?.Tag as PartsNode);
        if (!IsReady && _loadCancel is null)
        {
            Run(LoadAsync);
        }
        else if (_loaded && _loadCancel is null && StaticPartsSession.Supports(DetailCategory(_selectedId))
            && !_staticDetails.ContainsKey(DetailCategory(_selectedId)))
        {
            LoadSelectedDetails();
        }
    }

    public override void OnDeactivated()
    {
        _active = false;
        _displayDialog?.Close();
        Context.Pump.StateChanged -= OnPumpStateChanged;
        EndGpuDetail();
        CancelDetailWaits();
        if (_loadCancel is { } load)
        {
            _reloadNeeded = true;
            load.Cancel();
        }
    }

    public override void RefreshNow()
    {
        Context.HardwareRefreshPending = true;
        if (_loadCancel is null)
        {
            Run(LoadAsync);
        }
    }

    public override void ApplyLanguage()
    {
        _reload.Text = Strings.Get("gui.common.reload");
        _copyText.Text = Strings.Get("gui.hw.copy.text");
        _copyJson.Text = Strings.Get("gui.hw.copy.json");
        _share.Text = Strings.Get("gui.hw.share");
        _buildCode.Text = Strings.Get("gui.hw.pcb1");
        _displayProtection.Text = Strings.Get("gui.hw.protection.open");
        _displayDialog?.ApplyLanguage();
        _redact.Text = Strings.Get("gui.hw.redact");
        _tips.SetToolTip(_redact, Strings.Get(Context.Services.Redactor.Enabled ? "gui.hw.redact.tip" : "gui.hw.redact.off"));
        _tips.SetToolTip(_copyText, Strings.Get("gui.hw.copy.tip"));
        _tips.SetToolTip(_copyJson, Strings.Get("gui.hw.copy.tip"));
        _tips.SetToolTip(_share, Strings.Get("gui.hw.share.tip"));
        _tips.SetToolTip(_buildCode, Strings.Get("gui.hw.pcb1.tip"));
        _tree.AccessibleName = Strings.Get("gui.hw.tree");
        _grid.AccessibleName = Strings.Get("gui.nav.hardware");
        string[] keys = ["item", "value", "status"];
        for (var i = 0; i < keys.Length && i < _grid.Columns.Count; i++)
        {
            _grid.Columns[i].Text = Strings.Get("gui.hw.col." + keys[i]);
        }

        _hint.SetTone(CellTone.Dim);
        UpdateHint();
        UpdateStamp();
        if (IsReady)
        {
            RenderTree(rememberNavigation: true);
        }

        _grid.Invalidate();
    }

    internal override bool ReleaseWhenHidden => true;

    public override void SaveState()
    {
        Context.Settings.SetBool("hw.expert", _expertOpen);
        if (_loaded || _restore is not null)
        {
            Context.HardwareView = _restore ?? RememberNavigation();
        }
    }

    private static IEnumerable<TreeNode> TreeNodes(TreeNodeCollection nodes)
    {
        foreach (TreeNode node in nodes)
        {
            yield return node;
            foreach (var child in TreeNodes(node.Nodes))
            {
                yield return child;
            }
        }
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        _tree.ItemHeight = Px(28);
    }

    protected override void Dispose(bool disposing)
    {
        // A control can be disposed twice (its parent disposes it and so does its owner): the source is cancelled and let go of once.
        if (disposing && !_codeSourceDisposed)
        {
            _codeSourceDisposed = true;
            // A configuration code that is still being read is not wanted any more (the read gives up; no dialog opens on a page that is gone).
            _codeCancel.Cancel();
            _codeCancel.Dispose();
            _displayDialog?.Close();
            Context.HardwareInvalidated -= OnHardwareInvalidated;
            Context.Pump.StateChanged -= OnPumpStateChanged;
            _active = false;
            EndGpuDetail();
            _loadCancel?.Cancel();
            CancelDetailWaits();
            _staticSession = null;
            _staticStrings = null;
            _staticDetails.Clear();
            _root = null;
            _nodes = [];
            _lines.Clear();
            _tree.Nodes.Clear();
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    private async Task LoadAsync()
    {
        using var cancel = new CancellationTokenSource();
        _loadCancel = cancel;
        _stamp.Text = Strings.Get("gui.common.loading");
        _reload.Enabled = false;
        UpdateCopyButtons();
        try
        {
            if (Context.HardwareRefreshPending)
            {
                Context.HardwareRefreshPending = false;
                Context.Services.Hardware.Invalidate();
                InvalidateStaticDetails();
            }

            if (StaticPartsSession.Supports(DetailCategory(_selectedId)))
            {
                _staticSession ??= CreateStaticSession();
            }

            var info = await Context.Services.Hardware.GetAsync(HardwareCategory.All, cancel.Token).ConfigureAwait(true);
            cancel.Token.ThrowIfCancellationRequested();
            int generation;
            HardwareCategory requested;
            do
            {
                generation = _staticGeneration;
                requested = DetailCategory(_selectedId);
                await ReadDetailsAsync(_selectedId, cancel.Token).ConfigureAwait(true);
            }
            while ((generation != _staticGeneration || requested != DetailCategory(_selectedId)) && !cancel.IsCancellationRequested);

            cancel.Token.ThrowIfCancellationRequested();
            if (!IsDisposed && !Disposing)
            {
                Show(info);
            }
        }
        finally
        {
            _loadCancel = null;
            if (!IsDisposed && !Disposing)
            {
                _reload.Enabled = true;
                UpdateStamp();
                UpdateCopyButtons();
                if (_active && Context.HardwareRefreshPending)
                {
                    Run(LoadAsync);
                }
                else if (cancel.IsCancellationRequested && _active)
                {
                    OnActivated();
                }
            }
        }
    }

    /// <summary>Takes a finished read: rebuilds the tree from its JSON form and keeps the selection when the same part is still there.</summary>
    internal void Show(HardwareInfo info)
    {
        _root = PcMieruJson.ToNode(info) as JsonObject;
        _collected = info.CollectedAtUtc;
        RenderTree(rememberNavigation: _loaded);
        _loaded = true;
        _reloadNeeded = false;
        UpdateStamp();
        UpdateCopyButtons();
    }

    private void OnHardwareInvalidated()
    {
        _displayDialog?.InvalidateResult();
        InvalidateStaticDetails();
        if (_loadCancel is { } load)
        {
            load.Cancel();
        }
        else if (_active)
        {
            Run(LoadAsync);
        }
    }

    private void InvalidateStaticDetails()
    {
        _reloadNeeded = true;
        UpdateCopyButtons();
        _staticGeneration++;
        _staticSession = null;
        _staticDetails.Clear();
        CancelDetailWaits();
    }

    private void CancelDetailWaits()
    {
        _detailsCancel?.Cancel();
        _detailsCancel?.Dispose();
        _detailsCancel = null;
    }

    private static HardwareCategory DetailCategory(string nodeId) => nodeId.Split('.', 2)[0] switch
    {
        "cpu" => HardwareCategory.Cpu,
        "memory" => HardwareCategory.Memory,
        "board" => HardwareCategory.Board,
        _ => HardwareCategory.All,
    };

    private async Task<bool> ReadDetailsAsync(string nodeId, CancellationToken ct)
    {
        var category = DetailCategory(nodeId);
        if (!StaticPartsSession.Supports(category) || _staticDetails.ContainsKey(category))
        {
            return false;
        }

        var generation = _staticGeneration;
        _staticSession ??= CreateStaticSession();
        var details = await _staticSession.GetAsync(category, ct).ConfigureAwait(true);
        return _active && !ct.IsCancellationRequested && generation == _staticGeneration && _staticDetails.TryAdd(category, details);
    }

    private StaticPartsSession CreateStaticSession() =>
        Context.StaticPartsSessionFactory?.Invoke() ?? (Context.Services.Options.ForceFakes || Context.Services.Hardware is FakeHardwareProvider
            ? FakeStaticParts.CreateSession()
            : Context.Services.Hardware is RealHardwareProvider real ? real.CreateStaticPartsSession() : new StaticPartsSession());

    private async void LoadSelectedDetails()
    {
        if (!StaticPartsSession.Supports(DetailCategory(_selectedId)) || _staticDetails.ContainsKey(DetailCategory(_selectedId)))
        {
            return;
        }

        var ct = (_detailsCancel ??= new CancellationTokenSource()).Token;
        try
        {
            if (await ReadDetailsAsync(_selectedId, ct).ConfigureAwait(true) && _loadCancel is null)
            {
                RenderTree(rememberNavigation: true);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_active && !ct.IsCancellationRequested)
            {
                Context.Report(Strings.Format("gui.status.failed", Fmt.Dict(("error", ex.GetType().Name))));
            }
        }
    }

    private NavigationState RememberNavigation() => new(
        (_tree.SelectedNode?.Tag as PartsNode)?.Id ?? _selectedId,
        (_tree.TopNode?.Tag as PartsNode)?.Id,
        TreeNodes(_tree.Nodes).Where(n => n.IsExpanded).Select(n => ((PartsNode)n.Tag!).Id).ToArray(),
        _grid.SelectedRow,
        _grid.TopRow);

    private void RenderTree(bool rememberNavigation)
    {
        if (rememberNavigation)
        {
            _restore = RememberNavigation();
        }

        _nodes = _root is null ? [] : PartsModel.Build(_root);
        if (_root is not null)
        {
            var strings = _staticStrings ??= new StaticHardwareStrings();
            foreach (var node in _nodes)
            {
                if (_staticDetails.TryGetValue(DetailCategory(node.Id), out var details))
                {
                    PartsModel.ApplyStaticDetails(node, details, strings);
                }
            }
        }

        RebuildTree();
        if (_restore is { } saved)
        {
            _restore = null;
            if (saved.SelectedId == (_tree.SelectedNode?.Tag as PartsNode)?.Id)
            {
                _grid.SelectRow(saved.SelectedRow, scroll: false);
                _grid.RestoreTopRow(saved.TopRow);
            }
        }

    }

    private void RebuildTree()
    {
        _building = true;
        _tree.BeginUpdate();
        try
        {
            _tree.Nodes.Clear();
            TreeNode? select = null;
            foreach (var node in _nodes)
            {
                var item = Add(_tree.Nodes, node);
                select ??= item;
                if (node.Id == _selectedId || _selectedId.StartsWith(node.Id + ".", StringComparison.Ordinal))
                {
                    select = item;
                    if (node.StaticFields.Count > 0)
                    {
                        item.Expand();
                    }
                }

                if (FindTreeNode(item, _selectedId) is { } inner)
                {
                    select = inner;
                    item.Expand();
                }
            }

            if (_restore is { } saved)
            {
                var expanded = saved.Expanded.ToHashSet(StringComparer.Ordinal);
                TreeNode? top = null;
                foreach (var item in TreeNodes(_tree.Nodes))
                {
                    var id = ((PartsNode)item.Tag!).Id;
                    if (expanded.Contains(id))
                    {
                        item.Expand();
                    }

                    if (id == saved.TreeTopId)
                    {
                        top = item;
                    }
                }

                _tree.SelectedNode = select;
                if (top is not null)
                {
                    _tree.TopNode = top;
                }
            }
            else
            {
                _tree.SelectedNode = select;
            }
        }
        finally
        {
            _tree.EndUpdate();
            _building = false;
        }

        FitTreePane();
        var selected = _tree.SelectedNode?.Tag as PartsNode;
        _selectedId = selected?.Id ?? _selectedId;
        ShowNode(selected);
    }

    /// <summary>
    /// The tree pane is 260 px, or wider when a label of the language needs it (a label under a closed node counts too), up to two fifths of the
    /// page so the table beside it keeps its room; a label that still does not fit shows whole in a tool tip.
    /// </summary>
    private void FitTreePane()
    {
        if (_body is null || _body.ColumnStyles.Count == 0 || _body.Width <= 0)
        {
            return;
        }

        var bar = SystemInformation.GetVerticalScrollBarWidthForDpi(Math.Max(DeviceDpi, 96));
        var wanted = Math.Max(Px(260), TreeFit.NeededWidth(_tree) + bar);
        wanted = Math.Min(wanted, Math.Max(Px(260), _body.Width * 2 / 5));
        if (Math.Abs(_body.ColumnStyles[0].Width - wanted) > 0.5f)
        {
            _body.ColumnStyles[0].Width = wanted;
        }
    }

    private static TreeNode Add(TreeNodeCollection into, PartsNode node)
    {
        var item = into.Add(node.DisplayTitle);
        item.Tag = node;
        foreach (var child in node.Children)
        {
            Add(item.Nodes, child);
        }

        return item;
    }

    private static TreeNode? FindTreeNode(TreeNode from, string id)
    {
        foreach (TreeNode child in from.Nodes)
        {
            if (child.Tag is PartsNode node && node.Id == id)
            {
                return child;
            }

            if (FindTreeNode(child, id) is { } inner)
            {
                return inner;
            }
        }

        return null;
    }

    private string? _shownId;

    private void ShowNode(PartsNode? node)
    {
        _displayProtection.Visible = node?.CategoryKey == "display";

        // A different part starts at its first row; the same part again (a reload, the expert block) keeps its place. This comes first, while the
        // list still has the rows it was scrolled in. WinForms' VirtualListSize setter takes the top row before it sets the new count and then puts
        // the list back on that row (kept inside the new count): a long list scrolled to row 5 followed by a short one left the short list on its
        // row 5, with its first rows above the window and the pane empty. With the top row already at 0, the setter has nothing to put back.
        var shownId = node?.Id;
        if (shownId != _shownId)
        {
            _shownId = shownId;
            _grid.ScrollToFirstRow();
        }

        _lines.Clear();
        if (node is not null)
        {
            var rows = PartsModel.Rows(node, _staticStrings);
            if (GpuLiveRows.IsGpuItem(node))
            {
                // The live block always has all its places, so the grid never changes length when a value comes or goes.
                rows.AddRange(GpuLiveRows.Build(_gpuSessionNode == node.Id ? _gpuSample : null));
            }

            var expert = new List<PartsRow>();
            foreach (var row in rows)
            {
                if (row.Expert)
                {
                    expert.Add(row);
                }
                else
                {
                    _lines.Add(new Line(row, 0));
                }
            }

            if (expert.Count > 0)
            {
                _lines.Add(new Line(null, expert.Count));
                if (_expertOpen)
                {
                    foreach (var row in expert)
                    {
                        _lines.Add(new Line(row, 0));
                    }
                }
            }
        }

        _grid.SetRowCount(_lines.Count);
        _grid.Invalidate();
        UpdateHint();
        SyncGpuDetail(node);
    }

    /// <summary>
    /// Starts, keeps or ends the live GPU subscription so that it exists exactly while this page is active and shows one GPU. A different GPU (or the
    /// same one after a reload that changed its identity) ends the old subscription before the new one starts: SensorHost reads one GPU at a time.
    /// </summary>
    private void SyncGpuDetail(PartsNode? node)
    {
        if (!_active || IsDisposed || Disposing || node is null || !GpuLiveRows.IsGpuItem(node))
        {
            EndGpuDetail();
            return;
        }

        if (GpuLiveSuspended)
        {
            // The same rules as the CPU live view: nothing is subscribed (so SensorHost reads no detail) while the window is minimized or
            // hidden, the PC sleeps or sampling is paused. The rows keep their places and say why they are not read.
            EndGpuDetail();
            RefreshLiveLines(GpuLiveRows.Suspended());
            return;
        }

        var (luid, pci) = GpuLiveRows.Identity(node);
        var key = node.Id + "|" + luid + "|" + pci;
        if (key == _gpuSessionKey)
        {
            return;
        }

        EndGpuDetail();
        _gpuSessionKey = key;
        _gpuSessionNode = node.Id;
        var session = Context.OpenGpuDetail(luid, pci);
        _gpuSession = session;
        if (session is null)
        {
            RefreshLiveLines(GpuLiveRows.NoReader());
            return;
        }

        _gpuCancel = new CancellationTokenSource();
        var timer = new System.Windows.Forms.Timer { Interval = GpuDetailPeriodMs };
        timer.Tick += (_, _) => _ = PollGpuAsync();
        _gpuTimer = timer;
        timer.Start();
        _ = PollGpuAsync();
    }

    /// <summary>
    /// True while the live GPU view must not read: the PC is going to sleep (<see cref="GuiContext.CpuLiveSuspended"/>), the window is minimized or
    /// hidden (slow mode), or the user paused sampling. This is the rule of the CPU live view (<c>!CpuLiveSuspended &amp;&amp; Pump.Running</c>, which
    /// is not used itself because it also needs the loop to be started).
    /// </summary>
    private bool GpuLiveSuspended => Context.CpuLiveSuspended || Context.Pump.SlowMode || Context.Pump.Paused;

    /// <summary>The shell tells the page that the PC is going to sleep or has woken (WM_POWERBROADCAST).</summary>
    internal void OnLiveSuspendChanged() => ResyncGpuDetail();

    private void OnPumpStateChanged()
    {
        if (!_active || IsDisposed || Disposing)
        {
            return;
        }

        if (!InvokeRequired)
        {
            ResyncGpuDetail();
            return;
        }

        if (IsHandleCreated)
        {
            try
            {
                BeginInvoke(new Action(ResyncGpuDetail));
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
            {
                // The page went away between the check and the call: nothing to do.
            }
        }
    }

    private void ResyncGpuDetail()
    {
        if (_active && !IsDisposed && !Disposing)
        {
            SyncGpuDetail(_tree.SelectedNode?.Tag as PartsNode);
        }
    }

    /// <summary>Ends the live GPU subscription (SensorHost then reads no detail) and forgets what it showed. Safe to call when there is none.</summary>
    private void EndGpuDetail()
    {
        _gpuEpoch++;
        _gpuPolling = false;
        var timer = _gpuTimer;
        _gpuTimer = null;
        timer?.Stop();
        timer?.Dispose();
        var cancel = _gpuCancel;
        _gpuCancel = null;
        cancel?.Cancel();
        cancel?.Dispose();
        var session = _gpuSession;
        _gpuSession = null;
        _gpuSessionKey = null;
        _gpuSessionNode = null;
        _gpuSample = null;
        session?.Dispose();
    }

    private async Task PollGpuAsync()
    {
        if (_gpuPolling || GpuLiveSuspended || _gpuSession is not { } session || _gpuCancel is not { } cancel)
        {
            return;
        }

        _gpuPolling = true;
        var epoch = _gpuEpoch;
        try
        {
            var sample = await session.PollAsync(cancel.Token).ConfigureAwait(true);
            if (epoch == _gpuEpoch && !IsDisposed && !Disposing)
            {
                _gpuSample = sample;
                RefreshLiveLines(GpuLiveRows.Build(sample));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The view was left while a read was on its way: nothing to show.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (epoch == _gpuEpoch && !IsDisposed && !Disposing)
            {
                _gpuSample = null;
                RefreshLiveLines(GpuLiveRows.Build(new GpuDetailSample(
                    GpuDetailFields.Missing(ValueStatus.Error, "sensorhost", ex.GetType().Name),
                    null, null, null, new HashSet<string>(StringComparer.Ordinal), false)));
            }
        }
        finally
        {
            if (epoch == _gpuEpoch)
            {
                _gpuPolling = false;
            }
        }
    }

    /// <summary>Replaces the live rows in place (same keys, same places), so the selection and scroll position of the grid stay where they are.</summary>
    private void RefreshLiveLines(IReadOnlyList<PartsRow> rows)
    {
        var changed = false;
        for (var i = 0; i < _lines.Count; i++)
        {
            if (_lines[i].Row is { } old && old.Key.StartsWith(GpuLiveRows.KeyPrefix, StringComparison.Ordinal)
                && rows.FirstOrDefault(r => r.Key == old.Key) is { } fresh)
            {
                _lines[i] = _lines[i] with { Row = fresh };
                changed = true;
            }
        }

        if (changed)
        {
            _grid.Invalidate();
            UpdateHint();
        }
    }

    private void OpenDisplayProtection()
    {
        if (_displayDialog is { } open)
        {
            open.Activate();
            return;
        }

        var owner = FindForm();
        if (owner is null)
        {
            return;
        }

        var client = Context.Services.Options.InProcessOnly ? null : Context.Services.Sensors as SensorHostClient;
        var dialog = new DisplayProtectionDialog(Context.Theme, client);
        _displayDialog = dialog;
        dialog.FormClosed += (_, _) => _displayDialog = null;
        dialog.Show(owner);
    }

    private void ToggleExpert(int row)
    {
        if (row < 0 || row >= _lines.Count || _lines[row].Row is not null)
        {
            return;
        }

        _expertOpen = !_expertOpen;
        Context.Settings.SetBool("hw.expert", _expertOpen);
        ShowNode(_tree.SelectedNode?.Tag as PartsNode);
        _grid.SelectRow(row, scroll: false);
    }

    private void OnGridKey(object? sender, KeyEventArgs e)
    {
        var row = _grid.SelectedRow;
        if (row < 0 || row >= _lines.Count || e.Modifiers != Keys.None)
        {
            return;
        }

        var header = _lines[row].Row is null;
        if (header && (e.KeyCode is Keys.Enter or Keys.Space || (e.KeyCode == Keys.Right && !_expertOpen) || (e.KeyCode == Keys.Left && _expertOpen)))
        {
            ToggleExpert(row);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    private GridCell Cell(int row, int column)
    {
        if (row < 0 || row >= _lines.Count)
        {
            return new GridCell(string.Empty);
        }

        var line = _lines[row];
        if (line.Row is not { } r)
        {
            return column == LabelColumn
                ? new GridCell(Strings.Format("gui.hw.expert", Fmt.Dict(("count", line.ExpertCount.ToString(CultureInfo.CurrentCulture)))))
                {
                    Bold = true,
                    Glyph = _expertOpen ? ExpanderGlyph.Expanded : ExpanderGlyph.Collapsed,
                }
                : new GridCell(string.Empty);
        }

        // The status column is for what could not be read: a value that was read has nothing to explain, so its cell stays empty.
        var ok = r.Status == ValueStatus.Ok;
        return column switch
        {
            LabelColumn => new GridCell(r.Label, CellTone.Dim),
            ValueColumn => new GridCell(r.Text, ok ? CellTone.Normal : CellTone.Dim),
            StatusColumn => ok
                ? (r.Stamp is { } stamp ? new GridCell(stamp, CellTone.Dim) : new GridCell(string.Empty))
                : new GridCell(PartsModel.StatusText(r.Status)),
            _ => new GridCell(string.Empty),
        };
    }

    private string? CellTip(int row, int column)
    {
        if (row < 0 || row >= _lines.Count || _lines[row].Row is not { } r)
        {
            return null;
        }

        if (r.Status != ValueStatus.Ok)
        {
            return Reason(r);
        }

        // Where a value came from is a detail, not a column: it is under the pointer, and in the line under the list for the selected row.
        var origin = r.Stamp is null ? Origin(r) : GpuLiveRows.SourceLine(r);
        return column == ValueColumn && r.Text.Length > 40 ? r.Text + Environment.NewLine + origin : origin;
    }

    /// <summary>"Source: WMI". The sample data's own name for itself ("fake") is shown as what it is.</summary>
    internal static string Origin(PartsRow row) =>
        Strings.Format("gui.hw.src", Fmt.Dict(("source", PartsModel.SourceText(row.Source))));

    /// <summary>The line under the list: the general hint, or for the selected row where it came from (or why it could not be read).</summary>
    private void UpdateHint()
    {
        var row = _grid.SelectedRow;
        if (row < 0 || row >= _lines.Count || _lines[row].Row is not { } r)
        {
            _hint.Text = Strings.Get("gui.hw.hint");
            return;
        }

        var text = r.Status == ValueStatus.Ok ? (r.Stamp is null ? Origin(r) : GpuLiveRows.SourceLine(r)) : Reason(r);
        _hint.Text = text.Length > HintLength ? text[..(HintLength - 1)] + "…" : text;
    }

    /// <summary>Why a value is missing: its status, the reason the reader gave, and where it looked.</summary>
    internal static string Reason(PartsRow row)
    {
        var status = PartsModel.StatusText(row.Status);
        var source = PartsModel.SourceText(row.Source);
        return string.IsNullOrWhiteSpace(row.Detail)
            ? Strings.Format("gui.hw.tip", Fmt.Dict(("status", status), ("source", source)))
            : Strings.Format("gui.hw.tip.detail", Fmt.Dict(("status", status), ("detail", row.Detail), ("source", source)));
    }

    private void UpdateStamp()
    {
        if (_loadCancel is not null)
        {
            return;
        }

        _stamp.Text = _loaded
            ? Strings.Format("gui.hw.stamp", Fmt.Dict(("time", _collected.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture))))
            : string.Empty;
    }

    /// <summary>The text or JSON that Copy puts on the clipboard. Redacted from a copy of the tree, so the screen keeps its values.</summary>
    internal string BuildCopy(bool json, bool redact) =>
        _root is null ? string.Empty : BuildCopyText(_root, _nodes, _staticStrings, Context.Services.Redactor, json, redact);

    /// <summary>The steps of <see cref="BuildCopy"/> on what the page holds, so a test can walk them with a tree it made.</summary>
    internal static string BuildCopyText(JsonObject root, IReadOnlyList<PartsNode> shown, StaticHardwareStrings? strings, IRedactor redactor, bool json, bool redact)
    {
        var tree = redact ? (redactor.RedactJson(root.DeepClone(), redact) as JsonObject ?? root) : root;
        if (json)
        {
            return tree.ToJsonString(PcMieruJson.Indented);
        }

        if (!redact)
        {
            return PartsModel.ToText(shown, strings);
        }

        var copyNodes = PartsModel.Build(tree);
        // A failed refresh can clear the detail cache while the previous rows are still on screen.
        for (var i = 0; i < copyNodes.Count; i++)
        {
            PartsModel.CopyStaticDetails(shown[i], copyNodes[i]);
        }

        // The static details put back above were never in the tree, so the tree's own pass did not see them: run them through the same
        // field entry the report and the MCP detail use (whole value, shape, echo), with the serials of this tree.
        var serials = PcMieru.Core.Reporting.SerialMatcher.FromTree(root);
        foreach (var node in copyNodes)
        {
            PartsModel.ScrubStaticFields(node, serials, PcMieru.Core.Reporting.SimpleRedactor.Placeholder);
        }

        var text = PartsModel.ToText(copyNodes, strings);
        // and the echo on the final text as a backstop, as the Markdown has
        text = serials.Apply(text, PcMieru.Core.Reporting.SimpleRedactor.Placeholder);
        return redactor.RedactText(text, redact);
    }

    private void Copy(bool json)
    {
        if (!CanCopy)
        {
            Context.Report(Strings.Get("gui.common.loading"));
            return;
        }

        var redact = _redact.Checked && Context.Services.Redactor.Enabled;
        Context.CopyText(BuildCopy(json, redact), redact ? "gui.hw.copied.redacted" : "gui.hw.copied.plain");
    }

    private bool CanCopy => _root is not null && _loadCancel is null && !Context.HardwareRefreshPending;

    private void UpdateCopyButtons() => _copyText.Enabled = _copyJson.Enabled = CanCopy;

    /// <summary>
    /// "型番だけコピー（サイト用）": collects the model-numbers document and shows it in a dialog. Nothing is copied or sent until the person
    /// presses Copy in the dialog. Kept separate from the page's own tree so the document can never pick up fields the page shows.
    /// </summary>
    internal async Task ShareAsync()
    {
        // One at a time: the button is off while the list is being collected and while the dialog is open, and a second call that
        // gets past it anyway (a keyboard repeat, a test) does nothing.
        if (_sharing)
        {
            return;
        }

        _sharing = true;
        _share.Enabled = false;
        try
        {
            string json;
            try
            {
                json = await PartsShare.CreateJsonAsync(ShareReader ?? DefaultShareReader, AppInfo.Version, includeUsb: false).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                // The status bar is easy to miss: say it where the person is looking.
                if (!IsDisposed && !Disposing)
                {
                    Dialogs.Info(FindForm(), Context.Theme, Strings.Get("gui.hw.share"), Strings.Format("gui.hw.share.error", Fmt.Dict(("error", ex.Message))));
                }
                return;
            }

            if (!IsDisposed && !Disposing)
            {
                PartsShareDialog.Open(FindForm(), Context.Theme, json, text => Context.CopyText(text, "gui.common.copied"));
            }
        }
        finally
        {
            _sharing = false;
            if (!IsDisposed && !Disposing)
            {
                _share.Enabled = true;
            }
        }
    }

    private bool _sharing;

    private Task<HardwareInfo> DefaultShareReader(HardwareCategory category, CancellationToken ct) => Context.Services.Hardware.GetAsync(category, ct);

    /// <summary>Where the share document reads the hardware from. Null means the app's hardware service; tests put their own here.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<HardwareCategory, CancellationToken, Task<HardwareInfo>>? ShareReader { get; set; }

    /// <summary>The share button, for tests.</summary>
    internal Button ShareButton => _share;

    /// <summary>The configuration code button, for tests.</summary>
    internal Button BuildCodeButton => _buildCode;

    /// <summary>Where the configuration code comes from. Null means the window's provider (the real one, or the sample with <c>--fakes</c>); tests put their own here.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal IBuildCodeProvider? BuildCodeProvider { get; set; }

    private readonly CancellationTokenSource _codeCancel = new();
    private bool _codeSourceDisposed;
    private bool _codeRunning;

    /// <summary>
    /// "構成コードをコピー（/my-config 用）": makes the configuration code and shows it in a dialog. The read (WMI and the graphics adapter) is
    /// slow, so it runs on a pool thread and nothing before it touches the machine on the UI thread. Nothing is copied, saved or sent until the
    /// person presses a button in the dialog. A read that fails opens no dialog: the status line says that it failed, with the type and the HRESULT
    /// of the exception and never its message (which can carry a path or a user name). The button is back on every path.
    /// </summary>
    internal async Task BuildCodeAsync()
    {
        if (_codeRunning || IsDisposed)
        {
            return;
        }

        _codeRunning = true;
        _buildCode.Enabled = false;
        try
        {
            var provider = BuildCodeProvider ?? Context.BuildCode;
            var cancel = _codeCancel.Token;
            BuildCodeResult result;
            try
            {
                result = await Task.Run(() => provider.CreateAsync(cancel), cancel).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                // Our own cancel (the page is going away): quiet. Any other cancellation (a provider that gives up on a token of its own) is a
                // failed read and falls through to the fixed text below, so a button press never ends with no dialog and no word.
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!IsDisposed && !Disposing)
                {
                    Context.Report(Strings.Format("gui.hw.pcb1.failed", Fmt.Dict(("detail", CheckFormat.ExceptionDetail(ex)))));
                }

                return;
            }

            if (IsDisposed || Disposing)
            {
                return;
            }

            try
            {
                BuildCodeDialog.Open(FindForm(), Context.Theme, result, text => Context.CopyText(text, "gui.common.copied"));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The page's own error path (Run) would write the exception's message; this one never does.
                Context.Report(Strings.Format("gui.hw.pcb1.failed", Fmt.Dict(("detail", CheckFormat.ExceptionDetail(ex)))));
            }
        }
        finally
        {
            _codeRunning = false;
            if (!IsDisposed && !Disposing)
            {
                _buildCode.Enabled = true;
            }
        }
    }

    private readonly record struct Line(PartsRow? Row, int ExpertCount);

    /// <summary>The GPU node the live block is subscribed to, or null. For tests.</summary>
    internal string? LiveGpuNode => _gpuSessionNode is not null && _gpuSession is not null ? _gpuSessionNode : null;

    /// <summary>Reads the live block once now, outside the two-second timer. For tests.</summary>
    internal Task PollLiveNowAsync() => PollGpuAsync();
}
