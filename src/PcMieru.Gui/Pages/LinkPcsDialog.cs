namespace PcMieru.Gui;

/// <summary>The window that connects to PCs started from the USB drive. It talks to another PC only when a button is pressed.</summary>
internal sealed class LinkPcsDialog : Form
{
    private readonly ThemeService _theme;
    private readonly LinkPcs _pcs;
    private readonly string _listingRoot;
    private readonly WrapLabel _hint = new() { Name = "linkHint" };
    private readonly Label _addressLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _portLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _codeLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly TextBox _address = new() { Name = "linkAddress" };
    private readonly TextBox _port = new() { Name = "linkPort", MaxLength = 5 };
    private readonly TextBox _code = new() { Name = "linkCode", MaxLength = 16 };
    private readonly Button _connect = new() { Name = "linkConnect", AutoSize = true };
    private readonly GridView _grid = new() { Name = "linkPcs" };
    private readonly Button _start = new() { Name = "linkStart", AutoSize = true };
    private readonly Button _stop = new() { Name = "linkStop", AutoSize = true };
    private readonly Button _picture = new() { Name = "linkPicture", AutoSize = true };
    private readonly Button _listing = new() { Name = "linkListing", AutoSize = true };
    private readonly Button _remove = new() { Name = "linkRemove", AutoSize = true };
    private readonly Button _startAll = new() { Name = "linkStartAll", AutoSize = true };
    private readonly Button _listingAll = new() { Name = "linkListingAll", AutoSize = true };
    private readonly Button _erase = new() { Name = "linkErase", AutoSize = true };
    private readonly Button _records = new() { Name = "linkRecords", AutoSize = true };
    private readonly TextBox _messages = new()
    {
        Name = "linkMessages", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
    };
    private readonly Button _close = new() { Name = "linkClose", AutoSize = true };
    private LinkRow? _selected;
    private bool _rendering;

    public LinkPcsDialog(ThemeService theme, LinkConnector connect, Action<string> openFolder, string listingRoot)
    {
        _theme = theme;
        _listingRoot = listingRoot;
        _pcs = new LinkPcs(connect, Post, openFolder, listingRoot);
        Name = "LinkPcsDialog";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        ClientSize = new Size(720, 470);
        MinimumSize = new Size(560, 460);
        var pad = LogicalToDeviceUnits(12);
        _address.Width = LogicalToDeviceUnits(140);
        _port.Width = LogicalToDeviceUnits(64);
        _code.Width = LogicalToDeviceUnits(96);
        PageLayout.Prepare(_grid, string.Empty,
            (string.Empty, 210, HorizontalAlignment.Left), (string.Empty, 90, HorizontalAlignment.Left), (string.Empty, 200, HorizontalAlignment.Left));
        _grid.Cells = Cell;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(pad, pad / 2, pad, pad), ColumnCount = 1, RowCount = 7 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Control[] parts =
        [
            Row(pad, Pair(pad, _addressLabel, _address), Pair(pad, _portLabel, _port), Pair(pad, _codeLabel, _code), _connect),
            _grid,
            Row(pad, _start, _stop, _picture, _listing, _remove),
            Row(pad, _startAll, _listingAll),
            // Apart from the buttons for every PC: erasing is asked for one PC at a time.
            Row(pad, _erase, _records),
            _messages,
            PageLayout.Bar("linkButtons", pad, [], [_close]),
        ];
        for (var i = 0; i < parts.Length; i++)
        {
            layout.RowStyles.Add(parts[i] == _grid ? new System.Windows.Forms.RowStyle(SizeType.Percent, 100)
                : parts[i] == _messages ? new System.Windows.Forms.RowStyle(SizeType.Absolute, LogicalToDeviceUnits(80))
                : new System.Windows.Forms.RowStyle(SizeType.AutoSize));
            parts[i].TabIndex = i;
            layout.Controls.Add(parts[i], 0, i);
        }

        parts[^1].Padding = new Padding(0, pad / 2, 0, 0);
        Controls.Add(layout);
        // Outside the table: an auto-sized row does not follow a line that wraps to a second one.
        _hint.Padding = new Padding(pad + _hint.Margin.Left, pad, pad + _hint.Margin.Right, 0);
        Controls.Add(_hint);
        AcceptButton = _connect;
        CancelButton = _close;

        _connect.Click += async (_, _) => await ConnectAsync();
        _start.Click += async (_, _) => await _pcs.StartAsync(Selected());
        _stop.Click += async (_, _) =>
        {
            if (_selected is { } row) await _pcs.CancelAsync(row);
        };
        _picture.Click += async (_, _) => await ShowPictureAsync();
        _listing.Click += async (_, _) => await _pcs.SaveAsync(Selected(), several: false);
        _remove.Click += (_, _) =>
        {
            if (_selected is { } row) _pcs.Remove(row);
        };
        _startAll.Click += async (_, _) => await _pcs.StartAsync(_pcs.Rows.Where(r => r.Connected).ToArray());
        _listingAll.Click += async (_, _) => await _pcs.SaveAsync(_pcs.Rows.ToArray(), several: true);
        _erase.Click += async (_, _) => await EraseAsync();
        _records.Click += async (_, _) => await SaveRecordsAsync();
        _close.Click += (_, _) => Close();
        _grid.SelectedIndexChanged += (_, _) => Select(_grid.SelectedRow);
        _grid.VirtualItemsSelectionRangeChanged += (_, _) => Select(_grid.SelectedRow);
        _pcs.Changed += Render;
        _pcs.Said += Say;

        ApplyLanguage();
        theme.Apply(this);
    }

    internal LinkPcs Pcs => _pcs;

    /// <summary>Shows a screen picture. Tests replace it so that no modal window opens.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<string, PcMieru.Link.LinkPicture>? ShowPicture { get; set; }

    /// <summary>Asks before erasing. Tests replace it so that no modal window opens.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<LinkEraseDialog, DialogResult>? AskErase { get; set; }

    /// <summary>Gets the folder for the erase records, from where it opens first. Null when the person chose none.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<string, string?>? ChooseFolder { get; set; }

    public void ApplyLanguage()
    {
        Text = Strings.Get("gui.link.title");
        _hint.Text = Strings.Get("gui.link.hint");
        foreach (var (label, box, key) in new[] { (_addressLabel, _address, "address"), (_portLabel, _port, "port"), (_codeLabel, _code, "code") })
        {
            label.Text = Strings.Get("gui.link." + key);
            box.AccessibleName = label.Text;
        }

        _connect.Text = Strings.Get("gui.link.connect");
        _grid.AccessibleName = Strings.Get("gui.link.list");
        _grid.Columns[0].Text = Strings.Get("gui.link.column.name");
        _grid.Columns[1].Text = Strings.Get("gui.link.code");
        _grid.Columns[2].Text = Strings.Get("gui.link.column.state");
        _start.Text = Strings.Get("gui.link.start");
        _stop.Text = Strings.Get("gui.link.stop");
        _picture.Text = Strings.Get("gui.link.picture");
        _listing.Text = Strings.Get("gui.link.listing");
        _remove.Text = Strings.Get("gui.link.remove");
        _startAll.Text = Strings.Get("gui.link.startAll");
        _listingAll.Text = Strings.Get("gui.link.listingAll");
        _erase.Text = Strings.Get("gui.link.erase");
        _records.Text = Strings.Get("gui.link.records");
        _messages.AccessibleName = Strings.Get("gui.link.messages");
        _close.Text = Strings.Get("gui.common.close");
        Render();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _pcs.Dispose();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pcs.Dispose();
        }

        base.Dispose(disposing);
    }

    // Events of a connection arrive on pool threads, possibly after the window is gone.
    private void Post(Action action)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static FlowLayoutPanel Row(int pad, params Control[] controls)
    {
        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
            Margin = new Padding(0, pad / 2, 0, 0),
        };
        for (var i = 0; i < controls.Length; i++)
        {
            controls[i].Anchor = AnchorStyles.Left;
            controls[i].Margin = new Padding(0, 0, pad * 2 / 3, pad / 3);
            controls[i].TabIndex = i;
            row.Controls.Add(controls[i]);
        }

        return row;
    }

    private static Control Pair(int pad, Label label, TextBox box)
    {
        var pair = Row(pad, label, box);
        pair.Dock = DockStyle.None;
        pair.WrapContents = false;
        pair.Margin = Padding.Empty;
        label.Margin = new Padding(0, 0, pad / 3, 0);
        return pair;
    }

    private async Task ConnectAsync()
    {
        var typed = (Address: _address.Text, Port: _port.Text, Code: _code.Text);
        _address.Clear();
        _port.Clear();
        _code.Clear();
        _address.Focus();
        var added = await _pcs.ConnectAsync(typed.Address, typed.Port, typed.Code);
        // Put back to be corrected, unless the next PC is being typed already.
        if (!added && !IsDisposed && _address.TextLength + _port.TextLength + _code.TextLength == 0)
        {
            (_address.Text, _port.Text, _code.Text) = typed;
        }
    }

    private async Task ShowPictureAsync()
    {
        if (_selected is not { } row || await _pcs.PictureAsync(row) is not { } picture || IsDisposed)
        {
            return;
        }

        if (ShowPicture is { } show)
        {
            show(row.Name, picture);
        }
        else if (LinkPictureDialog.Decode(picture.Png) is { } bitmap)
        {
            using var dialog = new LinkPictureDialog(_theme, row.Name, picture.Name, picture.Png, bitmap);
            dialog.ShowDialog(this);
        }
        else
        {
            Say(row.Name + ": " + Strings.Get("gui.link.picture.bad"));
        }
    }

    private async Task EraseAsync()
    {
        if (_selected is not { Permit: { } permit } row)
        {
            return;
        }

        using var dialog = new LinkEraseDialog(_theme, _pcs, row, permit);
        if ((AskErase?.Invoke(dialog) ?? dialog.ShowDialog(this)) == DialogResult.OK && !IsDisposed)
        {
            await _pcs.EraseAsync(row, permit);
        }
    }

    private async Task SaveRecordsAsync()
    {
        if (_selected is { } row && (ChooseFolder ?? Browse)(_listingRoot) is { } folder && !IsDisposed)
        {
            await _pcs.SaveRecordsAsync(row, folder);
        }
    }

    private string? Browse(string start)
    {
        try
        {
            Directory.CreateDirectory(start); // the picker opens elsewhere when the folder is not there yet
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        using var dialog = new FolderBrowserDialog
        {
            Description = Strings.Get("gui.link.records.choose"), UseDescriptionForTitle = true, InitialDirectory = start,
        };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    private LinkRow[] Selected() => _selected is { } row ? [row] : [];

    private void Select(int index)
    {
        if (!_rendering && index >= 0 && index < _pcs.Rows.Count)
        {
            _selected = _pcs.Rows[index];
            Enable();
        }
    }

    private GridCell Cell(int row, int column)
    {
        if (row < 0 || row >= _pcs.Rows.Count)
        {
            return new GridCell(string.Empty);
        }

        var pc = _pcs.Rows[row];
        return new GridCell(column switch { 0 => pc.Name, 1 => pc.Code, _ => _pcs.StateText(pc) });
    }

    private void Render()
    {
        _rendering = true;
        try
        {
            var rows = _pcs.Rows;
            if (_selected is null || !rows.Contains(_selected))
            {
                _selected = rows.Count > 0 ? rows[0] : null;
            }

            _grid.VirtualListSize = rows.Count;
            _grid.SelectRow(_selected is null ? -1 : rows.ToList().IndexOf(_selected), scroll: false);
            _grid.Invalidate();
        }
        finally
        {
            _rendering = false;
        }

        Enable();
    }

    private void Enable()
    {
        var row = _selected;
        _start.Enabled = row is { Connected: true, Erases: false };
        _stop.Enabled = row is { Connected: true, Erases: false };
        _picture.Enabled = row is { Connected: true };
        _listing.Enabled = row is { Connected: true, Saving: false, Erases: false };
        _remove.Enabled = row is not null;
        _startAll.Enabled = _pcs.Rows.Any(r => r is { Connected: true, Erases: false });
        _listingAll.Enabled = _pcs.Rows.Any(r => r is { Connected: true, Saving: false, Erases: false });
        _erase.Enabled = row?.Permit is not null;
        _records.Enabled = row is { Connected: true, Saving: false, Erases: true };
    }

    private void Say(string text) => _messages.AppendText(text.ReplaceLineEndings(Environment.NewLine) + Environment.NewLine);
}
