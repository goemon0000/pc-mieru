using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PcMieru.Checks;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Resale;

namespace PcMieru.Gui;

internal sealed partial class ResalePage : PageBase
{
    /// <summary>The longest that typed notes wait before they are written to the disk; leaving the field writes them at once.</summary>
    internal const int SaveDelayMs = 2000;

    private readonly string? _openedNotesFolder;
    private readonly Func<CancellationToken, Task<(ConditionDocument Document, bool HistoryUnread)>> _measure;
    private readonly List<(Control Control, string Key)> _labels = [];
    private readonly Dictionary<string, Field> _fields = [];
    private readonly Label _heading = new SectionLabel();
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
    private readonly System.Windows.Forms.Timer _saveDelay = new() { Interval = SaveDelayMs };
    private readonly NoteSheet _localNotes;
    private readonly Dictionary<string, NoteSheet> _openedNotes = new(StringComparer.Ordinal);
    private NoteSheet _notes;
    private ConditionDocument? _document;
    private string? _openedPath;
    private CancellationTokenSource? _operation;
    private CancellationTokenSource? _importOperation;
    private ResaleErrorCode? _importError;
    private string? _statusKey;
    private bool _historyUnread;
    private bool _active;
    private bool _updating;
    private bool _valid;

    public ResalePage(GuiContext context) : this(context, null) { }

    internal ResalePage(GuiContext context,
        Func<CancellationToken, Task<(ConditionDocument Document, bool HistoryUnread)>>? measure)
        : base(context, "resale", "gui.nav.resale")
    {
        ResaleStrings.Register();
        var notesPath = context.Settings.ResaleNotesPath;
        _openedNotesFolder = notesPath is null ? null : Path.Combine(Path.GetDirectoryName(notesPath)!, "resale-notes");
        _notes = _localNotes = new(notesPath);
        ConfirmClear = () => Dialogs.Confirm(FindForm(), Context.Theme, Strings.Get("gui.resale.clear"),
            Strings.Get("gui.resale.clearAsk"), [], Strings.Get("gui.resale.clear"));
        _measure = measure ?? ReadMeasurementAsync;
        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        columns.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.Percent, 100));
        var left = _left = new ScrollColumn(Px(8));
        var right = new DraftColumn(Px(8));
        columns.Controls.Add(left, 0, 0);
        columns.Controls.Add(ComparisonOver(right), 1, 0);
        Controls.Add(columns);

        left.Add(_heading);
        left.Add(Button("gui.resale.thisPc", () => Run(MeasureAsync)));
        left.Add(Button("gui.resale.open", ChooseResult));
        left.Add(Button("gui.resale.link", OpenLink));
        left.Add(_openClaims);
        left.Add(_chooseSeller);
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
        _saveDelay.Tick += (_, _) => SaveState();
        _unfilled.Cursor = Cursors.Hand;
        _unfilled.MouseClick += (_, e) =>
        {
            // A drag selects the text to copy it.
            if (e.Button == MouseButtons.Left && _unfilled.SelectionLength == 0) GoToField(FieldAt(e.Location));
        };
        _unfilled.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.Enter) return;
            e.Handled = e.SuppressKeyPress = true;
            GoToField(FieldOfLineAt(_unfilled.SelectionStart));
        };
        ApplyLanguage();
    }

    internal Button CopyButton => _copy;
    internal Button SaveTextButton => _saveText;
    internal Button SaveMeasurementButton => _saveMeasurement;
    internal ConditionDocument? Document => _document;
    internal string VisibleDraft => _draft.Text;
    internal string StatusText => _status.Text;
    internal string HistoryText => _historyUnread ? _history.Text : "";
    internal bool IsImported => _openedPath is not null;
    internal Control Input(string field) => _fields[field].Input;
    internal TextBox UnfilledList => _unfilled;
    public override bool IsReady => _operation is null && _importOperation is null;

    public override void OnActivated()
    {
        _active = true;
        if (!_notes.Loaded)
        {
            UseNotes(_notes);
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
        SaveState();
        _copy.Enabled = _saveText.Enabled = _saveMeasurement.Enabled = _copyComparison.Enabled = _saveComparison.Enabled = _copyClaims.Enabled = false;
    }

    /// <summary>Writes the notes that are not on the disk yet: typed since the last save, or a save that failed.</summary>
    public override void SaveState()
    {
        _saveDelay.Stop();
        var shown = (_notes.Shown, _notes.StatusKey);
        foreach (var notes in _openedNotes.Values.Append(_localNotes).Where(n => n.Dirty))
        {
            SaveNotes(notes);
        }
        // Only when the save changed what the page shows: the draft may be scrolled or selected by now.
        if (!IsDisposed && !Disposing && shown != (_notes.Shown, _notes.StatusKey)) RenderDraft();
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
            _saveDelay.Dispose();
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
        // "Measure again" must read the PC again, not the values kept from an earlier page.
        Context.Services.Hardware.Invalidate();
        Context.NotifyHardwareInvalidated();
        _document = null;
        if (IsImported)
        {
            _openedPath = null;
            UseNotes(_localNotes);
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
                return (ConditionImporter.Import(bytes), Convert.ToHexString(SHA256.HashData(bytes)));
            }, operation.Token).ConfigureAwait(true);
            if (!CurrentImport(operation)) return;
            CancelOperation();
            _openedPath = path;
            _document = document;
            _historyUnread = false;
            _importError = null;
            _statusKey = null;
            // By content: the same result opened from a copy keeps its notes, and another result under the same name does not get them.
            if (!_openedNotes.TryGetValue(id, out var notes))
            {
                _openedNotes[id] = notes = new(_openedNotesFolder is null ? null : Path.Combine(_openedNotesFolder, id + ".json"));
            }
            UseNotes(notes);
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
        input.Leave += (_, _) => SaveState();
        input.Name = "resale." + name;
        var warning = new ToneLabel { UseMnemonic = false, Name = "resale.warning." + name };
        warning.SetTone(CellTone.Warning);
        column.Add(input);
        column.Add(warning);
        _fields.Add(name, new(label, input, warning, options));
    }

    private void NotesChanged()
    {
        if (_updating) return;
        _notes.Shown = ReadNotes(normalize: false);
        _notes.Dirty = true;
        // Every save waits for the disk, so not on every key. Not restarted by the next key: typing without a pause is saved too.
        _saveDelay.Start();
        RenderDraft();
    }

    private void UseNotes(NoteSheet notes)
    {
        _notes = notes;
        if (!notes.Loaded)
        {
            notes.Loaded = true;
            try
            {
                notes.Shown = notes.Store.Read();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ResaleImportException)
            {
                notes.StatusKey = "gui.resale.notesUnread";
            }
        }
        ShowClaims();
        ShowNotes(notes.Shown);
    }

    private void SaveNotes(NoteSheet notes, bool clear = false)
    {
        if (!notes.Loaded) return;
        try
        {
            var before = notes.Shown;
            if (clear) notes.Store.Clear();
            else notes.Shown = notes.Store.Save(before);
            notes.Dirty = false;
            // "Could not read" stays on screen while the old notes are set aside, not back.
            if (notes.StatusKey == "gui.resale.saveFailed" || !notes.Store.SetAside) notes.StatusKey = null;
            if (!ReferenceEquals(notes, _notes)) return;
            _updating = true;
            foreach (var (name, get, _) in ResaleNotesStore.Fields)
            {
                // Only what another window changed: the caret stays where the user types.
                if (get(before) != get(notes.Shown)) Set(name, get(notes.Shown));
            }
            _updating = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ResaleImportException)
        {
            notes.Dirty = true;
            notes.StatusKey = "gui.resale.saveFailed";
        }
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
        foreach (var (name, get, _) in ResaleNotesStore.Fields)
        {
            Set(name, get(notes));
        }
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

    internal Func<bool> ConfirmClear;

    internal void ClearNotes()
    {
        var asked = _notes;
        // A result that finished opening behind the question has its own notes: the answer was not about them.
        if (!ConfirmClear() || !ReferenceEquals(asked, _notes)) return;
        asked.Shown = new();
        SaveNotes(asked, clear: true);
        ShowNotes(asked.Shown);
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
        _status.Text = _importError is { } error ? ResaleStrings.Error(error, Strings.Current) :
            _statusKey is { } key ? Strings.Get(key) : "";
        _status.Visible = _status.Text.Length > 0;
        _notesStatus.Text = _notes.StatusKey is { } notesKey ? Strings.Get(notesKey) : "";
        _notesStatus.Visible = _notesStatus.Text.Length > 0;
        _history.Text = Strings.Get("report.resale.historyUnread");
        _history.Visible = _historyUnread;
        _invalid.Text = Strings.Get("gui.resale.invalid");
        _invalid.Visible = !_valid;
        var shortText = _mode.SelectedIndex == 0;
        var rendered = _valid && _document is not null
            ? ConditionRenderer.Render(_document, ReadNotes(), Strings.Current, shortText, historyUnread: _historyUnread) : null;
        _draft.Text = rendered?.Text ?? "";
        _count.Text = shortText ? $"{_draft.Text.Length} / 1000" : _draft.Text.Length.ToString(CultureInfo.CurrentCulture);
        _truncated.Text = Strings.Get("report.resale.truncated");
        _truncated.Visible = rendered?.Truncated == true;
        _unfilled.Text = ListText(rendered?.UnfilledNotes);
        _missing.Text = ListText(rendered?.NotMeasured);
        _copy.Enabled = _saveText.Enabled = _active && rendered is not null;
        _saveMeasurement.Enabled = _active && rendered is not null && !IsImported;
        RenderComparison();
        RenderClaims();
        _left.Fit();
    }

    /// <summary>The field that the line of "not written yet" under this point names; null beside the text.</summary>
    private string? FieldAt(Point point)
    {
        var index = _unfilled.GetCharIndexFromPosition(point);
        // The nearest character is also given for the empty space under the last line.
        return point.Y < _unfilled.GetPositionFromCharIndex(index).Y + _unfilled.Font.Height ? FieldOfLineAt(index) : null;
    }

    private string? FieldOfLineAt(int index)
    {
        // By line break, not by the lines of the box: those also count where a long name wraps.
        var text = _unfilled.Text;
        var line = text[..Math.Min(index, text.Length)].Count(c => c == '\n');
        var name = text.Split(Environment.NewLine)[line];
        return _fields.FirstOrDefault(f => f.Value.Label.Text == name).Key;
    }

    private void GoToField(string? name)
    {
        if (name is null) return;
        var field = _fields[name];
        field.Input.Select();
        _left.ScrollControlIntoView(field.Input);
        _left.ScrollControlIntoView(field.Label);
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
        WriteFile(dialog.FileName, () => measurement ? ConditionImporter.Export(document) : Encoding.UTF8.GetBytes(text));
    }

    internal void WriteFile(string target, Func<byte[]> content)
    {
        try
        {
            if (new[] { _openedPath, _sellerPath }.OfType<string>().Any(opened => OnOpenedMedia(target, opened, ResaleMedium.Of)))
            {
                _statusKey = "gui.resale.noWrite";
            }
            else
            {
                File.WriteAllBytes(target, content());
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

    // The USB stick a result was opened from is never written to, by whatever path it is reached. A copy opened from a built-in disk or a share
    // only protects itself.
    internal static bool OnOpenedMedia(string target, string opened, Func<string, ResaleMedium?> mediumOf)
    {
        target = RealPath(target);
        opened = RealPath(opened);
        return string.Equals(target, opened, StringComparison.OrdinalIgnoreCase) ||
            (mediumOf(opened) is { External: true } source && mediumOf(target) is { } destination && source.SharesDriveWith(destination));
    }

    private static string RealPath(string path) => FolderGuard.TryResolve(path, out var real) ? real : Path.GetFullPath(path);

    /// <summary>The notes of one measurement: what its fields show, and the file they are saved in.</summary>
    private sealed class NoteSheet(string? path)
    {
        public ResaleNotesStore Store { get; } = new(path);
        public ListingDocument Shown { get; set; } = new();
        public bool Loaded { get; set; }

        /// <summary>Not on the disk yet: typed since the last save, or the save failed (tried again at the next one, at the latest when the page or the window closes).</summary>
        public bool Dirty { get; set; }
        public string? StatusKey { get; set; }

        /// <summary>Typed from the listing this PC was bought from. Never on the disk.</summary>
        public ListingClaims Claims { get; set; } = new();
    }

    private sealed record Field(Label Label, Control Input, Label Warning, string[]? Options);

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
