using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PcMieru.Checks;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Resale;

namespace PcMieru.Gui;

internal sealed class ResalePage : PageBase
{
    private readonly ResaleNotesStore _store;
    private readonly Func<CancellationToken, Task<(ConditionDocument Document, bool HistoryUnread)>> _measure;
    private readonly List<(Control Control, string Key)> _labels = [];
    private readonly Dictionary<string, Field> _fields = [];
    private readonly Label _heading = new SectionLabel();
    private readonly Label _memoryOnly = new();
    private readonly Label _status = new();
    private readonly Label _notesStatus = new();
    private readonly Label _history = new();
    private readonly Label _count = new();
    private readonly Label _truncated = new();
    private readonly Label _invalid = new();
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Name = "resaleMode" };
    private readonly RichTextBox _draft = new() { ReadOnly = true, DetectUrls = false, Name = "resaleDraft" };
    private readonly TextBox _unfilled = new() { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox _missing = new() { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly Button _copy;
    private readonly Button _saveText;
    private readonly Button _saveMeasurement;
    private readonly ScrollColumn _left;
    private ListingDocument _localNotes = new();
    private readonly Dictionary<string, ListingDocument> _openedNotes = new(StringComparer.OrdinalIgnoreCase);
    private string? _openedId;
    private ConditionDocument? _document;
    private string? _openedPath;
    private CancellationTokenSource? _operation;
    private CancellationTokenSource? _importOperation;
    private ResaleErrorCode? _importError;
    private string? _statusKey;
    private string? _notesStatusKey;
    private bool _historyUnread;
    private bool _notesLoaded;
    private bool _active;
    private bool _updating;
    private bool _valid;

    public ResalePage(GuiContext context) : this(context, null) { }

    internal ResalePage(GuiContext context,
        Func<CancellationToken, Task<(ConditionDocument Document, bool HistoryUnread)>>? measure)
        : base(context, "resale", "gui.nav.resale")
    {
        ResaleStrings.Register();
        _store = new(context.Settings.ResaleNotesPath);
        _measure = measure ?? ReadMeasurementAsync;
        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        columns.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.Percent, 100));
        var left = _left = new ScrollColumn(Px(8));
        var right = new DraftColumn(Px(8));
        columns.Controls.Add(left, 0, 0);
        columns.Controls.Add(right, 1, 0);
        Controls.Add(columns);

        left.Add(_heading);
        left.Add(Button("gui.resale.thisPc", () => Run(MeasureAsync)));
        left.Add(Button("gui.resale.open", ChooseResult));
        left.Add(_memoryOnly);
        left.Add(_status);
        left.Add(_notesStatus);
        left.Add(_history);
        left.Add(Label("gui.resale.purchase", section: true));
        AddField(left, "purchasedAt", "purchasedAt");
        AddField(left, "purchasedAs", "purchasedAs", ["new", "used", "built", "unknown"]);
        AddField(left, "warrantyUntil", "warranty");
        left.Add(Label("gui.resale.condition", section: true));
        AddField(left, "usage", "usage");
        AddField(left, "smoking", "smoking", ["yes", "no"]);
        AddField(left, "pets", "pets", ["yes", "no"]);
        AddField(left, "cosmetic", "cosmetic");
        AddField(left, "defects", "defects");
        AddField(left, "repairs", "repairs");
        left.Add(Label("gui.resale.included", section: true));
        AddField(left, "accessories", "accessories");
        AddField(left, "osIncluded", "osIncluded");
        AddField(left, "wiped", "wiped", ["done", "willDo"]);
        AddField(left, "wipeMethod", "wipeMethod");
        left.Add(Button("gui.resale.clear", ClearNotes));

        right.AddRow(Label("gui.resale.draft", section: true), _mode);
        right.AddRow(_invalid);
        right.AddRow(_draft, weight: 65);
        right.AddRow(_count);
        right.AddRow(_truncated);
        _copy = Button("gui.common.copy", Copy);
        _saveText = Button("gui.resale.saveText", () => SaveFile(false));
        _saveMeasurement = Button("gui.resale.saveMeasurement", () => SaveFile(true));
        right.AddRow(_copy, _saveText);
        right.AddRow(_saveMeasurement);
        right.AddRow(Label("gui.resale.unfilled", section: true), Label("report.resale.notMeasured", section: true));
        right.AddRow(_unfilled, _missing, weight: 35);
        _mode.SelectedIndexChanged += (_, _) => { if (!_updating) RenderDraft(); };
        ApplyLanguage();
    }

    internal Button CopyButton => _copy;
    internal Button SaveTextButton => _saveText;
    internal Button SaveMeasurementButton => _saveMeasurement;
    internal string VisibleDraft => _draft.Text;
    internal string StatusText => _status.Text;
    internal string HistoryText => _historyUnread ? _history.Text : "";
    internal bool IsImported => _openedPath is not null;
    internal Control Input(string field) => _fields[field].Input;
    public override bool IsReady => _operation is null && _importOperation is null;

    public override void OnActivated()
    {
        _active = true;
        if (!_notesLoaded)
        {
            _notesLoaded = true;
            try
            {
                _localNotes = _store.Read();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ResaleImportException)
            {
                _notesStatusKey = "gui.resale.notesUnread";
            }
            ShowNotes(_localNotes);
        }
        if (_document is null)
        {
            Run(MeasureAsync);
        }
        else
        {
            RenderDraft();
        }
    }

    public override void OnDeactivated()
    {
        _active = false;
        CancelOperation();
        CancelImport();
        _copy.Enabled = _saveText.Enabled = _saveMeasurement.Enabled = false;
    }

    public override void RefreshNow()
    {
        if (!IsImported)
        {
            Run(MeasureAsync);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            OnDeactivated();
        }
        base.Dispose(disposing);
    }

    private async Task<(ConditionDocument, bool)> ReadMeasurementAsync(CancellationToken ct)
    {
        var hardware = await Context.Services.Hardware.GetAsync(HardwareCategory.All, ct).ConfigureAwait(false);
        var health = await Context.Services.StorageHealth.ReadAsync(false, ct).ConfigureAwait(false);
        var checks = await ConditionHistory.ReadAsync(Context.Checks.History, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return (ConditionBuilder.Build(hardware, health, checks.Checks, AppInfo.Version), checks.Unread);
    }

    private CancellationTokenSource BeginOperation()
    {
        CancelOperation();
        CancelImport();
        return _operation = new CancellationTokenSource();
    }

    private void CancelOperation()
    {
        var operation = _operation;
        _operation = null;
        operation?.Cancel();
    }

    private void CancelImport()
    {
        var operation = _importOperation;
        _importOperation = null;
        operation?.Cancel();
    }

    private bool Current(CancellationTokenSource operation) =>
        _active && !IsDisposed && ReferenceEquals(_operation, operation) && !operation.IsCancellationRequested;

    private bool CurrentImport(CancellationTokenSource operation) =>
        _active && !IsDisposed && ReferenceEquals(_importOperation, operation) && !operation.IsCancellationRequested;

    internal async Task MeasureAsync()
    {
        if (!_active) return;
        using var operation = BeginOperation();
        _document = null;
        if (IsImported)
        {
            _openedPath = null;
            _openedId = null;
            ShowNotes(_localNotes);
        }
        _historyUnread = false;
        _importError = null;
        _statusKey = "gui.common.loading";
        RenderDraft();
        try
        {
            // Resolve the window-owned controller on the UI thread before the worker reads it.
            _ = Context.Checks;
            var result = await Task.Run(() => _measure(operation.Token), operation.Token).ConfigureAwait(true);
            if (!Current(operation)) return;
            _document = result.Document;
            _historyUnread = result.HistoryUnread;
            _statusKey = null;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (Current(operation)) _statusKey = "gui.resale.measureFailed";
        }
        finally
        {
            if (Current(operation))
            {
                _operation = null;
                RenderDraft();
            }
        }
    }

    private void ChooseResult()
    {
        using var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json", RestoreDirectory = true }; // i18n-ok: symbol
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
        {
            Run(() => OpenResultAsync(dialog.FileName));
        }
    }

    internal async Task OpenResultAsync(string path)
    {
        if (!_active) return;
        // Keep the old document and notes until the entire import has passed validation.
        CancelImport();
        using var operation = new CancellationTokenSource();
        _importOperation = operation;
        try
        {
            var (document, id) = await Task.Run(async () =>
            {
                var bytes = await ConditionImporter.ReadFileAsync(path, operation.Token).ConfigureAwait(false);
                return (ConditionImporter.Import(bytes), Path.GetFullPath(path) + "|" + Convert.ToHexString(SHA256.HashData(bytes)));
            }, operation.Token).ConfigureAwait(true);
            if (!CurrentImport(operation)) return;
            CancelOperation();
            if (!IsImported) _localNotes = ReadNotes(normalize: false);
            _openedId = id;
            _openedPath = path;
            _document = document;
            _historyUnread = false;
            _importError = null;
            _statusKey = null;
            ShowNotes(_openedNotes.GetValueOrDefault(id) ?? new());
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (ResaleImportException ex)
        {
            if (CurrentImport(operation)) _importError = ex.Code;
        }
        finally
        {
            if (CurrentImport(operation))
            {
                _importOperation = null;
                RenderDraft();
            }
        }
    }

    private Label Label(string key, bool section = false)
    {
        var label = section ? new SectionLabel() : new Label { UseMnemonic = false };
        _labels.Add((label, key));
        return label;
    }

    private Button Button(string key, Action click)
    {
        var button = new Button { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        _labels.Add((button, key));
        button.Click += (_, _) => click();
        return button;
    }

    private void AddField(ScrollColumn column, string name, string key, string[]? options = null)
    {
        var label = Label("report.resale." + key);
        column.Add(label);
        Control input;
        if (options is null)
        {
            var date = name is "purchasedAt" or "warrantyUntil";
            var box = new TextBox { Multiline = !date, AcceptsReturn = !date, MaxLength = 0 };
            if (!date)
            {
                box.Height = Px(48);
                box.ScrollBars = ScrollBars.Vertical;
            }
            box.TextChanged += (_, _) => NotesChanged();
            input = box;
        }
        else
        {
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            combo.SelectedIndexChanged += (_, _) => NotesChanged();
            input = combo;
        }
        input.Name = "resale." + name;
        var warning = new ToneLabel { UseMnemonic = false, Name = "resale.warning." + name };
        warning.SetTone(CellTone.Warning);
        column.Add(input);
        column.Add(warning);
        _fields.Add(name, new(input, warning, options));
    }

    private void NotesChanged()
    {
        if (_updating) return;
        var notes = ReadNotes(normalize: false);
        if (_openedId is { } id) _openedNotes[id] = notes;
        else _localNotes = notes;
        ValidateFields();
        if (!IsImported && _valid && _notesLoaded)
        {
            try
            {
                _store.Write(ReadNotes());
                // "Could not read" stays on screen: the old notes are set aside, not back.
                if (_notesStatusKey == "gui.resale.saveFailed") _notesStatusKey = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _notesStatusKey = "gui.resale.saveFailed";
            }
        }
        RenderDraft();
    }

    private string? Value(string name, bool normalize = true)
    {
        var field = _fields[name];
        if (field.Input is ComboBox combo)
        {
            return combo.SelectedIndex > 0 ? field.Options![combo.SelectedIndex - 1] : null;
        }
        var value = field.Input.Text;
        return value.Length == 0 ? null : !normalize || name is "purchasedAt" or "warrantyUntil"
            ? value : ConditionImporter.NormalizeListingText(value);
    }

    private ListingDocument ReadNotes(bool normalize = true) => new(
        PurchasedAt: Value("purchasedAt", normalize), PurchasedAs: Value("purchasedAs"), WarrantyUntil: Value("warrantyUntil", normalize),
        Usage: Value("usage", normalize), Smoking: Value("smoking"), Pets: Value("pets"), Cosmetic: Value("cosmetic", normalize),
        Defects: Value("defects", normalize), Repairs: Value("repairs", normalize), Accessories: Value("accessories", normalize),
        OsIncluded: Value("osIncluded", normalize), Wiped: Value("wiped"), WipeMethod: Value("wipeMethod", normalize));

    private void ShowNotes(ListingDocument notes)
    {
        _updating = true;
        Set("purchasedAt", notes.PurchasedAt);
        Set("purchasedAs", notes.PurchasedAs);
        Set("warrantyUntil", notes.WarrantyUntil);
        Set("usage", notes.Usage);
        Set("smoking", notes.Smoking);
        Set("pets", notes.Pets);
        Set("cosmetic", notes.Cosmetic);
        Set("defects", notes.Defects);
        Set("repairs", notes.Repairs);
        Set("accessories", notes.Accessories);
        Set("osIncluded", notes.OsIncluded);
        Set("wiped", notes.Wiped);
        Set("wipeMethod", notes.WipeMethod);
        _updating = false;
        RenderDraft();
    }

    private void Set(string name, string? value)
    {
        var field = _fields[name];
        if (field.Input is ComboBox combo)
        {
            combo.SelectedIndex = Array.IndexOf(field.Options!, value) + 1;
        }
        else field.Input.Text = value ?? "";
    }

    private void ValidateFields()
    {
        _valid = true;
        foreach (var (name, field) in _fields)
        {
            var value = Value(name);
            string? reason = null;
            if (value is not null && field.Options is null)
            {
                if (name is "purchasedAt" or "warrantyUntil")
                {
                    var error = ConditionImporter.ValidateListingDate(name, value);
                    reason = error switch
                    {
                        ResaleErrorCode.Text => Strings.Get("gui.resale.invalidChars"),
                        ResaleErrorCode.Range => Strings.Get(name == "purchasedAt" ? "gui.resale.purchaseDate" : "gui.resale.warrantyDate"),
                        _ => null
                    };
                }
                else if (ConditionImporter.ValidateListingText(name, value) is not null)
                {
                    var limit = ConditionImporter.ListingTextLimit(name);
                    reason = value.Length > limit
                        ? Strings.Format("gui.resale.tooLong", Fmt.Dict(("limit", limit.ToString(CultureInfo.InvariantCulture))))
                        : Strings.Get("gui.resale.invalidChars");
                }
                if (reason is not null) _valid = false;
                if (ConditionRenderer.MayIdentifyPerson(value) && name is not ("purchasedAt" or "warrantyUntil"))
                {
                    reason = string.Join(" ", new[] { reason, Strings.Get("report.resale.notesPrivacy") }.OfType<string>());
                }
            }
            field.Warning.Text = reason ?? "";
            field.Warning.Visible = reason is not null;
        }
    }

    private void ClearNotes()
    {
        if (!Dialogs.Confirm(FindForm(), Context.Theme, Strings.Get("gui.resale.clear"),
            Strings.Get("gui.resale.clearAsk"), [], Strings.Get("gui.resale.clear"))) return;
        ShowNotes(new());
        NotesChanged();
    }

    public override void ApplyLanguage()
    {
        _updating = true;
        foreach (var (control, key) in _labels) control.Text = Strings.Get(key);
        var mode = Math.Max(0, _mode.SelectedIndex);
        _mode.Items.Clear();
        _mode.Items.AddRange([Strings.Get("gui.resale.short"), Strings.Get("gui.resale.detailed")]);
        _mode.SelectedIndex = mode;
        foreach (var field in _fields.Values)
        {
            if (field.Input is not ComboBox combo) continue;
            var selected = Math.Max(0, combo.SelectedIndex);
            combo.Items.Clear();
            combo.Items.Add("");
            foreach (var option in field.Options!) combo.Items.Add(Strings.Get("report.resale.enum." + option));
            combo.SelectedIndex = selected;
        }
        _updating = false;
        RenderDraft();
    }

    private void RenderDraft()
    {
        ValidateFields();
        var heading = Strings.Get(IsImported ? "gui.resale.other" : "gui.resale.thisPc");
        if (_document is { } document)
        {
            var system = document.System;
            var name = string.Join(" ", new[] { system.Manufacturer, system.Product }
                .Where(v => v.IsOk && !string.IsNullOrWhiteSpace(v.Data)).Select(v => v.Data));
            heading += Environment.NewLine + (name.Length > 0 ? name : Strings.Get("gui.resale.unknown")) +
                Environment.NewLine + ConditionRenderer.MeasurementDate(document, Strings.Current);
        }
        _heading.Text = heading;
        _memoryOnly.Text = Strings.Get("gui.resale.memoryOnly");
        _memoryOnly.Visible = IsImported;
        _status.Text = _importError is { } error ? ResaleStrings.Error(error, Strings.Current) :
            _statusKey is { } key ? Strings.Get(key) : "";
        _status.Visible = _status.Text.Length > 0;
        _notesStatus.Text = !IsImported && _notesStatusKey is { } notesKey ? Strings.Get(notesKey) : "";
        _notesStatus.Visible = _notesStatus.Text.Length > 0;
        _history.Text = Strings.Get("report.resale.historyUnread");
        _history.Visible = _historyUnread;
        _invalid.Text = Strings.Get("gui.resale.invalid");
        _invalid.Visible = !_valid;
        var shortText = _mode.SelectedIndex == 0;
        var rendered = _valid && _document is not null
            ? ConditionRenderer.Render(_document, ReadNotes(), Strings.Current, shortText) : null;
        _draft.Text = rendered?.Text ?? "";
        _count.Text = shortText ? $"{_draft.Text.Length} / 1000" : _draft.Text.Length.ToString(CultureInfo.CurrentCulture);
        _truncated.Text = Strings.Get("report.resale.truncated");
        _truncated.Visible = rendered?.Truncated == true;
        _unfilled.Text = ListText(rendered?.UnfilledNotes);
        _missing.Text = ListText(rendered?.NotMeasured);
        _copy.Enabled = _saveText.Enabled = _active && rendered is not null;
        _saveMeasurement.Enabled = _active && rendered is not null && !IsImported;
        _left.Fit();
    }

    private static string ListText(IReadOnlyList<string>? list) => list is null ? "" :
        list.Count == 0 ? Strings.Get("report.resale.none") : string.Join(Environment.NewLine, list);

    private void Copy()
    {
        if (_copy.Enabled) Context.CopyText(_draft.Text);
    }

    private void SaveFile(bool measurement)
    {
        if (!(measurement ? _saveMeasurement.Enabled : _saveText.Enabled)) return;
        var document = _document!;
        var text = _draft.Text;
        using var dialog = new SaveFileDialog
        {
            Filter = measurement ? "JSON (*.json)|*.json" : "TXT (*.txt)|*.txt", // i18n-ok: symbol
            FileName = measurement ? "pcm-condition-" + DateTimeOffset.Parse(document.MeasuredAtUtc, CultureInfo.InvariantCulture)
                .UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json" : "resale.txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            RestoreDirectory = true
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || document != _document || text != _draft.Text) return;
        try
        {
            if (IsImported && OnOpenedMedia(dialog.FileName, _openedPath!, IsRemovable))
            {
                _statusKey = "gui.resale.noWrite";
            }
            else
            {
                File.WriteAllBytes(dialog.FileName, measurement ? ConditionImporter.Export(document) : Encoding.UTF8.GetBytes(text));
                _statusKey = "gui.resale.saved";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ResaleImportException)
        {
            _statusKey = "gui.resale.saveFailed";
        }
        _importError = null;
        RenderDraft();
    }

    // The USB stick a result was opened from is never written to. A copy opened from a fixed disk or a share only protects itself.
    internal static bool OnOpenedMedia(string target, string opened, Func<string, bool> isRemovable)
    {
        target = Path.GetFullPath(target);
        opened = Path.GetFullPath(opened);
        var root = Path.GetPathRoot(opened)!;
        return string.Equals(target, opened, StringComparison.OrdinalIgnoreCase) ||
            (string.Equals(Path.GetPathRoot(target), root, StringComparison.OrdinalIgnoreCase) && isRemovable(root));
    }

    // DriveInfo takes a drive letter only and throws for a share.
    private static bool IsRemovable(string root) =>
        !root.StartsWith(@"\\", StringComparison.Ordinal) && new DriveInfo(root).DriveType == DriveType.Removable;

    private sealed record Field(Control Input, Label Warning, string[]? Options);

    // The preview, actions and both lists share the visible right column. The
    // preview and lists divide the height that is left after the wrapped labels.
    private sealed class DraftColumn : TableLayoutPanel
    {
        private readonly int _pad;

        public DraftColumn(int pad)
        {
            _pad = pad;
            Dock = DockStyle.Fill;
            Padding = new Padding(pad);
            ColumnCount = 2;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            ClientSizeChanged += (_, _) => Fit();
            FontChanged += (_, _) => Fit();
        }

        public void AddRow(Control first, Control? second = null, int weight = 0)
        {
            var row = RowCount++;
            RowStyles.Add(weight > 0
                ? new System.Windows.Forms.RowStyle(SizeType.Percent, weight)
                : new System.Windows.Forms.RowStyle(SizeType.AutoSize));
            AddCell(first, row, 0, second is null ? 2 : 1);
            if (second is not null) AddCell(second, row, 1, 1);
            Fit();
        }

        private void AddCell(Control control, int row, int column, int span)
        {
            control.Margin = new Padding(_pad / 4);
            control.Dock = DockStyle.Fill;
            if (control is Label label) label.AutoSize = true;
            if (control is Button button) button.AutoSize = false;
            Controls.Add(control, column, row);
            SetColumnSpan(control, span);
            if (control is System.Windows.Forms.Label or System.Windows.Forms.Button)
                control.TextChanged += (_, _) => Fit();
            if (control is System.Windows.Forms.Button)
                control.FontChanged += (_, _) => Fit();
        }

        private void Fit()
        {
            SuspendLayout();
            foreach (Control control in Controls)
            {
                var width = Math.Max(1, (ClientSize.Width - Padding.Horizontal) * GetColumnSpan(control) / 2 - control.Margin.Horizontal);
                if (control is Label)
                    control.MaximumSize = new Size(width, 0);
                else if (control is Button)
                {
                    var size = TextRenderer.MeasureText(control.Text, control.Font, new Size(Math.Max(1, width - Padding.Horizontal), 100000),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                    control.Height = size.Height + Padding.Vertical;
                }
            }
            ResumeLayout();
        }
    }

    // The editable rows have their own scroll area. Wrapped labels grow vertically.
    private sealed class ScrollColumn : Panel
    {
        private readonly Panel _stack;
        private bool _fitting;
        private bool _ready;
        private bool _fitQueued;

        public ScrollColumn(int pad)
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
            _stack = new Panel
            {
                Padding = new Padding(pad), Location = Point.Empty
            };
            Controls.Add(_stack);
            ClientSizeChanged += (_, _) => RequestFit();
            VisibleChanged += (_, _) => RequestFit();
            FontChanged += (_, _) => RequestFit();
        }

        public void Add(Control control)
        {
            if (control is Label label)
            {
                label.AutoSize = false;
                label.UseMnemonic = false;
            }
            if (control is System.Windows.Forms.Label or System.Windows.Forms.Button)
            {
                control.AutoSize = false;
            }
            if (control is ComboBox or TextBox)
            {
                control.SizeChanged += (_, _) => RequestFit();
                control.FontChanged += (_, _) => RequestFit();
            }
            _stack.Controls.Add(control);
        }

        // RenderDraft changes all labels together. Native edits may resize once
        // more when Windows applies a font, so coalesce their layout requests.
        private void RequestFit()
        {
            if (!_ready || _fitting || _fitQueued || !Visible || IsDisposed || Disposing) return;
            if (!IsHandleCreated)
            {
                Fit();
                return;
            }
            _fitQueued = true;
            BeginInvoke(() =>
            {
                _fitQueued = false;
                Fit();
            });
        }

        public void Fit()
        {
            _ready = true;
            if (_fitting || !Visible || IsDisposed || Disposing) return;
            _fitting = true;
            try
            {
                var pad = _stack.Padding.Left;
                var stackWidth = Math.Max(1, ClientSize.Width -
                    SystemInformation.GetVerticalScrollBarWidthForDpi(FindForm()?.DeviceDpi ?? DeviceDpi));
                var width = Math.Max(1, stackWidth - _stack.Padding.Horizontal);
                var y = _stack.Padding.Top;
                foreach (Control control in _stack.Controls)
                {
                    if (!control.Visible) continue;
                    control.Width = width;
                    if (control is System.Windows.Forms.Label or System.Windows.Forms.Button)
                    {
                        var button = control is Button;
                        var size = TextRenderer.MeasureText(control.Text, control.Font,
                            new Size(Math.Max(1, width - (button ? pad * 2 : 0)), 100000),
                            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                        control.Height = Math.Max(control.Font.Height, size.Height) + (button ? pad * 2 : 0);
                    }
                    // Use the native control's actual height after changing its width.
                    // Its preferred size can lag behind a DPI/font change.
                    control.Location = new Point(pad, y);
                    y += control.Height + pad / 2;
                }
                _stack.Size = new Size(stackWidth, y + _stack.Padding.Bottom);
            }
            finally
            {
                _fitting = false;
            }
        }
    }
}
