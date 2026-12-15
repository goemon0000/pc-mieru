namespace PcMieru.Gui;

/// <summary>Small layout helpers shared by the pages: the bar above a list and the line below it.</summary>
internal static class PageLayout
{
    /// <summary>A one-row bar: the left controls, a stretching gap, then the right controls. Everything is vertically centred.</summary>
    public static TableLayoutPanel Bar(string name, int pad, Control[] left, Control[] right)
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = left.Length + right.Length + 1,
            RowCount = 1,
            Padding = new Padding(pad, pad * 5 / 6, pad, pad * 2 / 3),
            Name = name,
        };
        var column = 0;
        foreach (var control in left)
        {
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            control.Anchor = AnchorStyles.Left;
            control.Margin = new Padding(0, 0, pad * 2 / 3, 0);
            bar.Controls.Add(control, column++, 0);
        }

        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        column++;
        foreach (var control in right)
        {
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            control.Anchor = AnchorStyles.Right;
            control.Margin = new Padding(pad * 2 / 3, 0, 0, 0);
            bar.Controls.Add(control, column++, 0);
        }

        return bar;
    }

    /// <summary>The thin line under a list: a count on the left, a hint in the dim tone next to it, and any more notes (also dim) after those.</summary>
    public static FlowLayoutPanel Footer(string name, int pad, Label count, ToneLabel hint, params ToneLabel[] more)
    {
        var footer = new FooterPanel(pad)
        {
            Dock = DockStyle.Bottom,
            WrapContents = true,
            Padding = new Padding(pad, pad * 7 / 12, pad, 0),
            Name = name,
        };
        hint.SetTone(CellTone.Dim);
        footer.Controls.Add(count);
        footer.Controls.Add(hint);
        foreach (var note in more)
        {
            note.SetTone(CellTone.Dim);
            footer.Controls.Add(note);
        }

        return footer;
    }

    /// <summary>
    /// The line under a list. Its height follows the font, so a larger text size is not cut off. When its notes do not fit on
    /// one line (real data can add a note or two: "partial only", "* means ..."), they go on the next line and a note longer
    /// than the whole width wraps inside itself; the panel grows to hold them instead of letting the text run off the side.
    /// </summary>
    private sealed class FooterPanel : FlowLayoutPanel
    {
        private readonly int _pad;

        public FooterPanel(int pad)
        {
            _pad = pad;
            Height = MinimumHeight();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            Height = MinimumHeight();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            var available = ClientSize.Width - Padding.Horizontal;
            if (available < _pad * 8)
            {
                // Not laid out yet (no width): wrapping to nothing would only make the panel absurdly tall for a moment.
                base.OnLayout(levent);
                return;
            }

            foreach (Control control in Controls)
            {
                if (control is Label { AutoSize: true } label)
                {
                    var limit = new Size(Math.Max(1, available - label.Margin.Horizontal), 0);
                    if (label.MaximumSize != limit)
                    {
                        label.MaximumSize = limit;
                    }
                }
            }

            base.OnLayout(levent);
            var wanted = Math.Max(MinimumHeight(), GetPreferredSize(new Size(Width, 0)).Height);
            if (Height != wanted)
            {
                Height = wanted;
            }
        }

        private int MinimumHeight() => Math.Max(_pad * 8 / 3, Font.Height + (_pad * 7 / 12) + (_pad * 2 / 3));
    }

    /// <summary>
    /// A text line of a fixed height (the intro under a bar) that grows when its text wraps onto more lines than that height holds: a longer text (another language) or a narrower window no
    /// longer cuts the last line off. Never shorter than <paramref name="logicalMinimumHeight"/> (in 96-dpi pixels, turned into the pixels of the window's DPI at each fit, as the page's own
    /// <c>Px</c> does), so a text that fits is laid out exactly as before, and a window that moves to another DPI keeps the scaling WinForms gave the label.
    /// </summary>
    public static void GrowToFit(Label label, int logicalMinimumHeight)
    {
        var fitting = false;
        void Fit()
        {
            if (fitting || label.IsDisposed || label.Width <= 0 || label.Text.Length == 0)
            {
                return;
            }

            // The wrapped height depends on the width only (never on the height), so setting the height cannot start a loop.
            var minimum = (int)Math.Round(logicalMinimumHeight * (label.FindForm()?.DeviceDpi ?? label.DeviceDpi) / 96.0);
            var wanted = Math.Max(minimum, label.GetPreferredSize(new Size(label.Width, 0)).Height);
            if (wanted == label.Height)
            {
                return;
            }

            fitting = true;
            try
            {
                label.Height = wanted;
            }
            finally
            {
                fitting = false;
            }
        }

        label.TextChanged += (_, _) => Fit();
        label.SizeChanged += (_, _) => Fit();
        label.FontChanged += (_, _) => Fit();
        // After the label has been scaled for the new DPI (before it, the height is still the old one).
        label.DpiChangedAfterParent += (_, _) => Fit();
    }

    /// <summary>Common settings of a simple virtual list.</summary>
    public static void Prepare(GridView grid, string accessibleName, params (string Text, int Width, HorizontalAlignment Align)[] columns)
    {
        grid.AccessibleName = accessibleName;
        grid.Dock = DockStyle.Fill;
        foreach (var (text, width, align) in columns)
        {
            grid.Columns.Add(new ColumnHeader { Text = text, Width = width, TextAlign = align });
        }
    }
}
