using System.Buffers.Binary;

namespace PcMieru.Gui;

/// <summary>The screen of another PC as a picture, with a button to keep it.</summary>
internal sealed class LinkPictureDialog : Form
{
    private readonly Bitmap _bitmap;

    public LinkPictureDialog(ThemeService theme, string pcName, string fileName, byte[] png, Bitmap bitmap)
    {
        _bitmap = bitmap;
        Name = "LinkPictureDialog";
        Text = pcName;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        ClientSize = new Size(720, 460);
        MinimumSize = new Size(360, 280);
        var pad = LogicalToDeviceUnits(12);
        var picture = new PictureBox
        {
            Name = "linkPictureImage", Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = bitmap,
            AccessibleName = Strings.Get("gui.link.picture.name"), AccessibleRole = AccessibleRole.Graphic,
        };
        var save = new Button { Name = "linkPictureSave", AutoSize = true, Text = Strings.Get("gui.link.picture.save"), TabIndex = 0 };
        var close = new Button { Name = "linkPictureClose", AutoSize = true, Text = Strings.Get("gui.common.close"), TabIndex = 1 };
        var failed = new ToneLabel { Name = "linkPictureFailed", AutoSize = true };
        failed.SetTone(CellTone.Warning);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(pad), ColumnCount = 1, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.AutoSize));
        var buttons = PageLayout.Bar("linkPictureButtons", pad, [save, failed], [close]);
        buttons.Padding = new Padding(0, pad, 0, 0);
        layout.Controls.Add(picture, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);
        CancelButton = close;
        close.Click += (_, _) => Close();
        save.Click += (_, _) =>
        {
            using var chooser = new SaveFileDialog { FileName = fileName, Filter = "PNG (*.png)|*.png", DefaultExt = "png" }; // i18n-ok: symbol
            if (chooser.ShowDialog(this) == DialogResult.OK)
            {
                failed.Text = Save(chooser.FileName, png) ? string.Empty : Strings.Get("gui.link.picture.saveFailed");
            }
        };
        theme.Apply(this);
    }

    /// <summary>Null when the bytes from the other PC are not a picture of a screen's size.</summary>
    internal static Bitmap? Decode(byte[] png)
    {
        // Width and height stand at a fixed place in a PNG. A small file can claim a huge picture, so read them before decoding.
        if (png.Length < 24 || !png.AsSpan(0, 8).SequenceEqual<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return null;
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16));
        var height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20));
        if (width is 0 or > 16384 || height is 0 or > 16384 || (long)width * height > 40_000_000)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(png);
            using var image = Image.FromStream(stream);
            return new Bitmap(image);
        }
        catch (Exception e) when (e is ArgumentException or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            return null;
        }
    }

    internal static bool Save(string path, byte[] png)
    {
        try
        {
            File.WriteAllBytes(path, png);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _bitmap.Dispose();
        }
    }
}
