using System.Globalization;
using PcMieru.Link;

namespace PcMieru.Gui;

/// <summary>
/// The second look before another PC's drive is erased. It names the one permit it was opened for; when that permit goes away
/// or changes, the erase button stays off for good.
/// </summary>
internal sealed class LinkEraseDialog : Form
{
    private readonly LinkPcs _pcs;
    private readonly LinkRow _row;
    private readonly LinkPermit _permit;
    private readonly Button _erase = new() { Name = "linkEraseOk", AutoSize = true, DialogResult = DialogResult.OK };
    private readonly Button _no = new() { Name = "linkEraseNo", AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly WrapLabel _gone = new() { Name = "linkEraseGone", Visible = false };

    public LinkEraseDialog(ThemeService theme, LinkPcs pcs, LinkRow row, LinkPermit permit)
    {
        (_pcs, _row, _permit) = (pcs, row, permit);
        Name = "LinkEraseDialog";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        ClientSize = new Size(480, 340);
        MinimumSize = new Size(420, 380);
        Text = Strings.Get("gui.link.erase.confirm.title");
        _erase.Text = Strings.Get("gui.link.erase.confirm.ok");
        _no.Text = Strings.Get("gui.link.erase.confirm.no");
        _gone.Text = Strings.Get("gui.link.erase.confirm.gone");

        var pad = LogicalToDeviceUnits(12);
        var drive = permit.Drive;
        var unknown = Strings.Get("gui.link.erase.unknown");
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(pad), ColumnCount = 1, AutoScroll = true };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (key, value) in new[]
        {
            ("pc", row.Name),
            ("address", row.Address),
            ("drive", LinkPcs.Model(drive)),
            ("size", drive.Gb is { } gb ? UnitText.With("core.unit.size.gb", gb.ToString("0", CultureInfo.InvariantCulture)) : unknown),
            ("serial", drive.SerialLast4 ?? unknown),
            ("method", LinkPcs.MethodText(drive.Method)),
        })
        {
            Add(body, new WrapLabel { Name = "linkErase_" + key, Text = Strings.Format("gui.link.erase.confirm." + key, Fmt.Dict(("value", value))) });
        }

        Add(body, new WrapLabel { Name = "linkEraseWarning", Text = Strings.Get("gui.link.erase.confirm.warning"), Padding = new Padding(0, pad, 0, 0) });
        Add(body, _gone);

        var bar = PageLayout.Bar("linkEraseButtons", pad, [], [_erase, _no]);
        bar.Dock = DockStyle.Bottom;
        Controls.Add(body);
        Controls.Add(bar);

        // Enter, Esc and the first focus are all "do not erase".
        _no.TabIndex = 0;
        _erase.TabIndex = 1;
        AcceptButton = _no;
        CancelButton = _no;
        ActiveControl = _no;
        _pcs.Changed += Check;
        Check();
        theme.Apply(this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pcs.Changed -= Check;
        }

        base.Dispose(disposing);
    }

    private static void Add(TableLayoutPanel body, Control control)
    {
        body.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.AutoSize));
        body.Controls.Add(control, 0, body.RowCount++);
    }

    // Latched: a permit that went away does not come back, and a newer one is not the one that was shown.
    private void Check()
    {
        if (_erase.Enabled && (_row.Removed || _row.Permit is not { } now || now.Id != _permit.Id || now.Drive != _permit.Drive))
        {
            _erase.Enabled = false;
            _gone.Visible = true;
        }
    }
}
