using PcMieru.Core.Resale;

namespace PcMieru.Gui;

/// <summary>
/// "Compare with the listing text" (docs/SPEC-RESALE.md §7.1): for a buyer who has no file from the seller. What is typed stays in memory, with
/// the measurement it was typed for, and is never saved.
/// </summary>
internal sealed partial class ResalePage
{
    private readonly RichTextBox _claimsText = new() { ReadOnly = true, DetectUrls = false, Name = "resaleClaims" };
    private readonly TextBox _claimCpu = new() { Name = "claimCpu", MaxLength = 200 };
    private readonly TextBox _claimMemory = new() { Name = "claimMemory", MaxLength = 200 };
    private readonly TextBox _claimStorage = new() { Name = "claimStorage", MaxLength = 200 };
    private Control _claimsColumn = null!;
    private Button _openClaims = null!;
    private Button _copyClaims = null!;
    private bool _claiming;

    internal Button OpenClaimsButton => _openClaims;
    internal Button CopyClaimsButton => _copyClaims;
    internal bool IsClaiming => _claiming;
    internal string VisibleClaims => _claimsText.Text;
    internal TextBox ClaimInput(string name) => name switch { "cpu" => _claimCpu, "memory" => _claimMemory, _ => _claimStorage };

    private DraftColumn ClaimsColumn()
    {
        _openClaims = Button("gui.resale.claims", OpenClaims);
        _copyClaims = Button("gui.common.copy", () => { if (_copyClaims.Enabled) Context.CopyText(_claimsText.Text); });
        var column = new DraftColumn(Px(8)) { Visible = false };
        column.AddRow(Label("report.resale.claims.title", section: true), Button("gui.resale.compareBack", CloseClaims));
        column.AddRow(Label("gui.resale.claimsHint"));
        foreach (var (box, key) in new[] { (_claimCpu, "gui.resale.claimCpu"), (_claimMemory, "gui.resale.claimMemory"), (_claimStorage, "gui.resale.claimStorage") })
        {
            box.TextChanged += (_, _) => ClaimsChanged();
            column.AddRow(Label(key), box);
        }
        column.AddRow(_claimsText, weight: 100);
        column.AddRow(_copyClaims);
        _claimsColumn = column;
        return column;
    }

    internal void OpenClaims()
    {
        // A seller's file that is still being read must not close this again. A result that is being opened goes on.
        if (_sellerOperation is not null && ReferenceEquals(_importOperation, _sellerOperation)) CancelImport();
        _sellerOperation = null;
        _seller = null;
        _sellerPath = null;
        _claiming = true;
        RenderDraft();
        _claimCpu.Select();
    }

    internal void CloseClaims()
    {
        var focused = _claimsColumn.ContainsFocus;
        _claiming = false;
        RenderDraft();
        if (focused) _openClaims.Select();
    }

    private void ClaimsChanged()
    {
        if (_updating) return;
        _notes.Claims = new(_claimCpu.Text, _claimMemory.Text, _claimStorage.Text);
        RenderClaims();
    }

    /// <summary>Another measurement is another PC: its fields show what was typed for it, which is nothing at first.</summary>
    private void ShowClaims()
    {
        _updating = true;
        _claimCpu.Text = _notes.Claims.Cpu;
        _claimMemory.Text = _notes.Claims.Memory;
        _claimStorage.Text = _notes.Claims.Storage;
        _updating = false;
    }

    private void RenderClaims()
    {
        var visible = _claiming && _document is not null ? ConditionRenderer.RenderClaims(_notes.Claims, _document, Strings.Current) : "";
        if (_claimsText.Text != visible) _claimsText.Text = visible;
        _claimsText.AccessibleName = Strings.Get("report.resale.claims.title");
        _copyClaims.Enabled = _active && visible.Length > 0 && !_notes.Claims.IsEmpty;
    }
}
