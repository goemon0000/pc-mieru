using System.Text;
using PcMieru.Core.Resale;

namespace PcMieru.Gui;

/// <summary>
/// "Compare the PC that arrived" (docs/SPEC-RESALE.md §7): the seller's file next to the measurement chosen on the left. It takes the place of
/// the listing draft while it is open.
/// </summary>
internal sealed partial class ResalePage
{
    private readonly RichTextBox _comparison = new() { ReadOnly = true, DetectUrls = false, Name = "resaleComparison" };
    private Control _draftColumn = null!;
    private Control _comparisonColumn = null!;
    private Button _chooseSeller = null!;
    private Button _fold = null!;
    private Button _copyComparison = null!;
    private Button _saveComparison = null!;
    private ConditionDocument? _seller;
    private string? _sellerPath;
    private bool _unfolded;
    private CancellationTokenSource? _sellerOperation;

    internal Button FoldButton => _fold;
    internal Button CopyComparisonButton => _copyComparison;
    internal Button SaveComparisonButton => _saveComparison;
    internal bool IsComparing => _seller is not null;
    internal string VisibleComparison => _comparison.Text;

    /// <summary>The right side of the page: the draft, and the comparison that covers it.</summary>
    private Panel ComparisonOver(Control draft)
    {
        _draftColumn = draft;
        _chooseSeller = Button("gui.resale.compare", ChooseSeller);
        _copyComparison = Button("gui.common.copy", () => { if (_copyComparison.Enabled) Context.CopyText(_comparison.Text); });
        _saveComparison = Button("gui.resale.saveText", SaveComparison);
        // Its text says what a press does, so it needs no separate checked state.
        _fold = new Button { UseMnemonic = false };
        _fold.Click += (_, _) => ToggleMatches();
        var column = new DraftColumn(Px(8)) { Visible = false };
        column.AddRow(Label("report.resale.compare.title", section: true), Button("gui.resale.compareBack", CloseComparison));
        column.AddRow(Label("gui.resale.compareHint"));
        column.AddRow(_comparison, weight: 100);
        column.AddRow(_fold);
        column.AddRow(_copyComparison, _saveComparison);
        _comparisonColumn = column;
        var host = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        host.Controls.Add(draft);
        host.Controls.Add(column);
        host.Controls.Add(ClaimsColumn());
        return host;
    }

    private void ChooseSeller()
    {
        using var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json", RestoreDirectory = true }; // i18n-ok: symbol
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
        {
            Run(() => CompareAsync(dialog.FileName));
        }
    }

    internal async Task CompareAsync(string path)
    {
        if (!_active) return;
        // A comparison that is open stays until the new file has passed validation. A running measurement goes on: it is the other half.
        CancelImport();
        using var operation = new CancellationTokenSource();
        _importOperation = _sellerOperation = operation;
        try
        {
            var document = await Task.Run(async () =>
                ConditionImporter.Import(await ConditionImporter.ReadFileAsync(path, operation.Token).ConfigureAwait(false)),
                operation.Token).ConfigureAwait(true);
            if (!CurrentImport(operation)) return;
            _seller = document;
            _claiming = false;
            _sellerPath = path;
            _unfolded = false;
            _importError = null;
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
                _sellerOperation = null;
                RenderDraft();
            }
        }
    }

    internal void CloseComparison()
    {
        var focused = _comparisonColumn.ContainsFocus;
        _seller = null;
        _sellerPath = null;
        RenderDraft();
        if (focused) _chooseSeller.Select();
    }

    private void ToggleMatches()
    {
        _unfolded = !_unfolded;
        if (RenderComparison() is { } text && _unfolded)
        {
            _comparison.Select(text.Head.Length + 1, 0);
            _comparison.ScrollToCaret();
        }
    }

    private ComparisonText? RenderComparison()
    {
        var text = _seller is not null && _document is not null
            ? ConditionRenderer.RenderComparison(ConditionComparer.Compare(_seller, _document), Strings.Current) : null;
        var visible = text is null ? "" : _unfolded ? text.Text : text.Folded;
        // Typing a note renders again; the same text must not lose its scroll position.
        if (_comparison.Text != visible) _comparison.Text = visible;
        _comparison.AccessibleName = Strings.Get("report.resale.compare.title");
        _fold.Text = Strings.Format(_unfolded ? "gui.resale.hideSame" : "gui.resale.showSame", Fmt.Dict(("count", Fmt.Int(text?.MatchCount ?? 0))));
        _fold.Enabled = text is { MatchCount: > 0 };
        _copyComparison.Enabled = _saveComparison.Enabled = _active && text is not null;
        _comparisonColumn.Visible = IsComparing;
        _claimsColumn.Visible = _claiming;
        _draftColumn.Visible = !IsComparing && !_claiming;
        return text;
    }

    private void SaveComparison()
    {
        if (!_saveComparison.Enabled) return;
        var text = _comparison.Text;
        using var dialog = new SaveFileDialog
        {
            Filter = "TXT (*.txt)|*.txt", // i18n-ok: symbol
            FileName = "comparison.txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            RestoreDirectory = true
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || text != _comparison.Text) return;
        WriteFile(dialog.FileName, () => Encoding.UTF8.GetBytes(text));
    }
}
