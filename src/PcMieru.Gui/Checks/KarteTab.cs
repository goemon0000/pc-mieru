using System.Globalization;
using PcMieru.Checks;
using PcMieru.Core.Karte;

namespace PcMieru.Gui;

/// <summary>
/// 「カルテ」 (docs/SPEC-RESALE.md §9): the records of this PC, as one row per month and part, or one row per record. It shows what was measured and
/// what was not; it says nothing about what a value means. Files are read, written and deleted on a worker.
/// </summary>
internal sealed class KarteTab : CheckTab
{
    private const int PartColumn = 1;
    private const int NoteColumn = 2;

    /// <summary>How many "a counter went down" sentences are shown. The files are not trusted, and the table needs the room.</summary>
    private const int MaxDropNotes = 2;

    /// <summary>The widest the name of a part makes its column (logical pixels). The names come from files, which are not trusted; a longer one ends in "...".</summary>
    private const int MaxPartWidth = 320;

    /// <summary>The least height of the table (logical pixels): its header and a few rows. When the window has less room, the tab scrolls.</summary>
    private const int MinTableHeight = 130;

    private readonly GuiContext _context;
    private readonly KarteHub _hub;
    private readonly Button _record = new() { AutoSize = true, Name = "karteRecord" };
    private readonly CheckBox _daily = new() { AutoSize = true, Name = "karteDaily" };
    private readonly ToggleButton _byMonth = new() { Name = "karteByMonth", Checked = true };
    private readonly ToggleButton _byRecord = new() { Name = "karteByRecord" };
    private readonly Button _delete = new() { AutoSize = true, Name = "karteDelete" };
    private readonly Button _deleteAll = new() { AutoSize = true, Name = "karteDeleteAll" };
    private readonly Button _reload = new() { AutoSize = true, Name = "karteReload" };
    private readonly GridView _months = new() { Name = "karteMonths" };
    private readonly GridView _records = new() { Name = "karteRecords", Visible = false };
    private readonly ToneLabel _notice = new() { AutoSize = false, Name = "karteNotice", Visible = false };
    private readonly Label _count = new() { AutoSize = true, Name = "karteCount" };
    private readonly ToneLabel _notes = new() { AutoSize = true, Name = "karteNotes", UseMnemonic = false };
    private readonly ToolTip _tips = new() { ShowAlways = true };

    private KarteListing? _listing;
    private KarteTable? _table;
    private (KarteLine Line, KarteRow Row)[] _rows = [];
    private KarteCells[] _cells = [];
    private KarteDeletion? _deleted;
    private CancellationTokenSource? _loadCancel;
    private int _generation;
    private bool _folderFailed;
    private bool _loading;
    private bool _deleting;
    private bool _fittingColumns;
    private (Font Font, int Scale) _fittedAt;
    private bool _isShown;
    private bool _wasBusy;

    public KarteTab(GuiContext context, Func<int, int> px)
        : base(context.Checks, px, "checksKarte")
    {
        _context = context;
        _hub = context.Karte;
        Confirm = (title, message, yes) => Dialogs.Confirm(FindForm(), context.Theme, title, message, [], yes);
        var pad = Px(12);

        Control[] bar = [_record, _daily, _byMonth, _byRecord, _delete, _deleteAll, _reload];
        for (var i = 0; i < bar.Length; i++)
        {
            bar[i].TabIndex = i;
            bar[i].Margin = new Padding(0, Px(2), i == 2 ? 0 : Px(8), Px(2));
            if (bar[i] is not CheckBox)
            {
                bar[i].MinimumSize = new Size(Px(72), Px(30));
            }
        }

        _daily.Anchor = AnchorStyles.Left;
        _daily.Checked = _hub.Daily;
        _daily.CheckedChanged += (_, _) => _hub.Daily = _daily.Checked;
        _record.Click += async (_, _) => await RecordAsync().ConfigureAwait(true);
        _byMonth.Click += (_, _) => ShowRecords(false);
        _byRecord.Click += (_, _) => ShowRecords(true);
        _delete.Click += async (_, _) => await DeleteSelectedAsync().ConfigureAwait(true);
        _deleteAll.Click += async (_, _) => await DeleteAllAsync().ConfigureAwait(true);
        _reload.Click += (_, _) => Reload();

        int[] widths = [84, 170, 160, 108, 104, 96, 96, 100, 110, 130];
        PageLayout.Prepare(_months, Strings.Get("gui.chk.karte.months.name"), [.. KarteText.Headers(Strings.Current)
            .Select((text, i) => (text, Px(widths[i]), i is 0 or PartColumn ? HorizontalAlignment.Left : HorizontalAlignment.Right))]);
        _months.Cells = MonthCell;
        _months.FillColumn = PartColumn;
        _months.SizeChanged += (_, _) =>
        {
            // The widths are measured again only when the texts or their scale changed; a resize only moves the room that is left over.
            if (_fittedAt == (_months.Font, _months.Scaled(96)))
            {
                _months.FitLastColumn();
            }
            else
            {
                FitMonthColumns();
            }
        };
        PageLayout.Prepare(_records, Strings.Get("gui.chk.karte.records.name"),
            (Strings.Get("gui.chk.hist.col.when"), Px(150), HorizontalAlignment.Left),
            (Strings.Get("gui.chk.karte.col.drives"), Px(260), HorizontalAlignment.Left),
            (Strings.Get("gui.chk.karte.col.note"), Px(200), HorizontalAlignment.Left));
        _records.Cells = RecordCell;
        _records.FillColumn = NoteColumn;
        _records.SizeChanged += (_, _) => _records.FitLastColumn();
        _records.SelectedIndexChanged += (_, _) => RefreshState();
        _months.TabIndex = _records.TabIndex = bar.Length;

        _notice.SetTone(CellTone.Accent);
        _notice.Dock = DockStyle.Top;
        _notice.Height = Px(24);
        _notice.Padding = new Padding(pad, 0, pad, 0);
        _notice.TextAlign = ContentAlignment.MiddleLeft;
        _notice.UseMnemonic = false;
        PageLayout.GrowToFit(_notice, 24);

        // The bar wraps: seven controls do not fit on one line in a narrow window, and in some languages in no window.
        var strip = new FlowLayoutPanel
        {
            Name = "karteBar",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(pad, pad * 2 / 3, pad, pad / 2),
        };
        strip.Controls.AddRange(bar);
        _count.Margin = new Padding(0, 0, Px(16), 0);
        Controls.Add(_months);
        Controls.Add(_records);
        Controls.Add(PageLayout.Footer("karteFooter", pad, _count, _notes));
        Controls.Add(_notice);
        Controls.Add(strip);
        _hub.Changed += OnHubChanged;
        ApplyLanguage();
    }

    /// <summary>Asks before something is deleted: title, message, the word on the button. A test answers instead of the dialog.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<string, string, string, bool> Confirm { get; set; }

    internal GridView Months => _months;
    internal GridView Records => _records;
    internal CheckBox DailyBox => _daily;
    internal Button RecordButton => _record;
    internal Button DeleteButton => _delete;
    internal Button DeleteAllButton => _deleteAll;
    internal string NoticeText => _notice.Text;
    internal string NotesText => _notes.Text;
    internal string CountText => _count.Text;
    internal Task LoadTask { get; private set; } = Task.CompletedTask;

    public override bool IsReady => !_loading && (_listing is not null || _folderFailed);

    public override void OnShown()
    {
        _isShown = true;
        Reload();
    }

    public override void OnHidden() => _isShown = false;

    public override void Reload() => LoadTask = LoadAsync();

    public override void Release()
    {
        _hub.Changed -= OnHubChanged;
        _loadCancel?.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Release();
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override int LeastFillHeight => _months.Scaled(MinTableHeight);

    internal void ShowRecords(bool records)
    {
        _byMonth.Checked = !records;
        _byRecord.Checked = records;
        _months.Visible = !records;
        _records.Visible = records;
        RefreshState();
    }

    internal async Task RecordAsync()
    {
        _deleted = null;
        await _hub.RecordAsync().ConfigureAwait(true);
    }

    internal Task DeleteSelectedAsync()
    {
        if (_records.SelectedRow is var row && (row < 0 || row >= RecordCount))
        {
            return Task.CompletedTask;
        }

        var record = _listing!.Records[row];
        return DeleteAsync(Strings.Format("gui.chk.karte.delete.message", Fmt.Dict(("time", KarteText.Time(record)))), () => _hub.Store.DeleteAsync(record));
    }

    internal Task DeleteAllAsync() => _listing is not { Files: > 0 } listing ? Task.CompletedTask
        : DeleteAsync(Strings.Format("gui.chk.karte.deleteall.message", Fmt.Dict(("count", N(listing.Files)))), () => _hub.Store.DeleteAllAsync(listing));

    private async Task DeleteAsync(string message, Func<Task<KarteDeletion>> delete)
    {
        if (_deleting || _hub.Busy || !Confirm(Strings.Get("gui.chk.karte.delete.title"), message, Strings.Get("gui.chk.karte.delete.confirm"))
            || IsDisposed || _hub.Busy)
        {
            // Asked again after the answer: the once-a-day record can begin while the question is on the screen.
            return;
        }

        _deleting = true;
        RefreshState();
        try
        {
            _deleted = await delete().ConfigureAwait(true);
        }
        catch (CheckHistoryFolderException)
        {
            // The list is read next and says that the folder cannot be opened.
        }
        finally
        {
            _deleting = false;
        }

        if (!IsDisposed)
        {
            Reload();
            await LoadTask.ConfigureAwait(true);
        }
    }

    private async Task LoadAsync()
    {
        var generation = ++_generation;
        _loadCancel?.Cancel();
        _loadCancel = new CancellationTokenSource();
        var ct = _loadCancel.Token;
        _loading = true;
        RefreshState();

        KarteListing? listing = null;
        KarteTable? table = null;
        try
        {
            // A look by a trial or verification run must not rename a file of the owner.
            (listing, table) = await Task.Run(async () =>
            {
                var read = await _hub.Store.ListAsync(!_context.Verifying, ct).ConfigureAwait(false);
                return (read, KarteTable.Build(read.Records));
            }, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is CheckHistoryFolderException or IOException or UnauthorizedAccessException)
        {
        }

        if (generation != _generation || IsDisposed)
        {
            return;
        }

        _loading = false;
        _folderFailed = listing is null;
        _listing = listing;
        _table = table;
        // The newest month first, as the history lists its runs; the lines stay together.
        _rows = table is null ? [] : [.. table.Lines.SelectMany(line => line.Rows.Reverse().Select(row => (line, row)))];
        FillTables();
    }

    private void FillTables()
    {
        _cells = [.. _rows.Select(r => KarteText.Cells(r.Line, r.Row, Strings.Current))];
        _months.VirtualListSize = _cells.Length;
        _records.SelectedIndices.Clear();
        _records.VirtualListSize = RecordCount;
        FitMonthColumns();
        _months.Invalidate();
        _records.Invalidate();
        RefreshState();
    }

    /// <summary>Every column as wide as its header and its values need, in every language and scale; the part's name takes the width left over.</summary>
    private void FitMonthColumns()
    {
        if (_fittingColumns || _months.IsDisposed || _months.Columns.Count == 0)
        {
            return;
        }

        _fittingColumns = true;
        _fittedAt = (_months.Font, _months.Scaled(96));
        try
        {
            var air = _months.Scaled(8);
            for (var column = 0; column < _months.Columns.Count; column++)
            {
                if (column != PartColumn && _months.ContentNeed(column) + air is var width && _months.Columns[column].Width != width)
                {
                    _months.Columns[column].Width = width;
                }
            }

            _months.FillMinimum = Math.Min(_months.ContentNeed(PartColumn) + air, _months.Scaled(MaxPartWidth));
            _months.FitLastColumn();
        }
        finally
        {
            _fittingColumns = false;
        }
    }

    private void OnHubChanged()
    {
        if (IsDisposed)
        {
            return;
        }

        if (_wasBusy && !_hub.Busy && _isShown)
        {
            Reload();
        }

        _wasBusy = _hub.Busy;
        RefreshState();
    }

    public override void ApplyLanguage()
    {
        _daily.Text = Strings.Get("gui.chk.karte.daily");
        _tips.SetToolTip(_daily, Strings.Get("gui.chk.karte.daily.tip"));
        _byMonth.Text = Strings.Get("gui.chk.karte.view.months");
        _byRecord.Text = Strings.Get("gui.chk.karte.view.records");
        _delete.Text = Strings.Get("gui.chk.karte.delete");
        _deleteAll.Text = Strings.Get("gui.chk.karte.deleteall");
        _reload.Text = Strings.Get("gui.chk.hist.reload");
        _months.AccessibleName = Strings.Get("gui.chk.karte.months.name");
        _records.AccessibleName = Strings.Get("gui.chk.karte.records.name");
        var headers = KarteText.Headers(Strings.Current);
        for (var i = 0; i < headers.Count; i++)
        {
            _months.Columns[i].Text = headers[i];
        }

        _records.Columns[0].Text = Strings.Get("gui.chk.hist.col.when");
        _records.Columns[1].Text = Strings.Get("gui.chk.karte.col.drives");
        _records.Columns[2].Text = Strings.Get("gui.chk.karte.col.note");
        FillTables();
    }

    public override void RefreshState()
    {
        var idle = !_hub.Busy && !_deleting;
        _record.Text = Strings.Get(_hub.Busy ? "gui.chk.karte.recording" : "gui.chk.karte.record");
        _record.Enabled = idle && !_hub.IsSample;
        _daily.Enabled = !_hub.IsSample;
        _delete.Visible = _byRecord.Checked;
        _delete.Enabled = idle && _records.SelectedRow >= 0;
        _deleteAll.Enabled = idle && _listing is { Files: > 0 };
        _count.Text = _listing is { } listing ? Strings.Format("gui.chk.karte.count", Fmt.Dict(("count", N(listing.Records.Count))))
            : _loading ? Strings.Get("gui.chk.karte.loading") : string.Empty;

        var notes = new List<string>();
        if (_table is { } table)
        {
            notes.AddRange(KarteText.Notes(table, Strings.Current));
        }

        notes.Add(KarteText.FansNotRead(Strings.Current));
        _notes.Text = string.Join("\n", notes);

        var notice = Notices();
        _notice.Text = string.Join("\n", notice);
        _notice.Visible = notice.Count > 0;
    }

    private List<string> Notices()
    {
        var language = Strings.Current;
        var lines = new List<string>();
        if (_hub.IsSample)
        {
            lines.Add(KarteText.SampleRefused(language));
        }

        if (_folderFailed)
        {
            lines.Add(KarteText.FolderFailed(language));
        }

        if (_hub.Last is { } last)
        {
            var text = last.Record is { } record ? KarteText.Saved(record, language) : KarteText.NotSaved(last.Failure, language);
            lines.Add(last.Automatic ? Strings.Format("gui.chk.karte.daily.result", Fmt.Dict(("text", text))) : text);
        }

        if (_deleted is { } deleted)
        {
            lines.Add(Strings.Format("gui.chk.karte.deleted", Fmt.Dict(("count", N(deleted.Deleted)))));
            if (deleted.Failed > 0)
            {
                lines.Add(Strings.Format("gui.chk.karte.deletefailed", Fmt.Dict(("count", N(deleted.Failed)))));
            }
        }

        if (_listing is { } listing)
        {
            lines.AddRange(listing.Warnings.Select(w => KarteText.Warning(w.Code, w.Count, language)));
            if (listing.NotRead > 0)
            {
                lines.Add(KarteText.NotRead(listing.NotRead, language));
            }
        }

        if (_table is { } table)
        {
            var drops = KarteText.Drops(table, language);
            lines.AddRange(drops.Take(MaxDropNotes));
            if (drops.Count > MaxDropNotes)
            {
                lines.Add(Strings.Format("gui.chk.karte.moredrops", Fmt.Dict(("count", N(drops.Count - MaxDropNotes)))));
            }
        }

        return lines;
    }

    private int RecordCount => _listing?.Records.Count ?? 0;

    private GridCell MonthCell(int row, int column)
    {
        if (row < 0 || row >= _cells.Length)
        {
            return new GridCell(string.Empty);
        }

        // A gap is told in words, dim, and never as a value.
        return new GridCell(_cells[row].ToArray()[column], _rows[row].Row.Kind == KarteRowKind.Values ? CellTone.Normal : CellTone.Dim);
    }

    private GridCell RecordCell(int row, int column)
    {
        if (row < 0 || row >= RecordCount)
        {
            return new GridCell(string.Empty);
        }

        var record = _listing!.Records[row];
        return new GridCell(column switch
        {
            0 => KarteText.Time(record),
            1 => record.Condition.Storage is { IsOk: true, Data: { } drives }
                ? string.Join(", ", drives.Select(d => d.Model is { IsOk: true, Data: { } name } ? name : Strings.Get("report.karte.nameless")))
                : Strings.Get("report.resale.missing"),
            _ => record.Condition.ClockTrusted ? string.Empty : Strings.Get("gui.chk.karte.note.clock"),
        });
    }

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);
}
