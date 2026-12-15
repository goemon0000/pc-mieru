using System.Reflection;

namespace PcMieru.Gui;

/// <summary>
/// The parts of "does the text fit" that <see cref="Clipped"/> leaves out, for the pseudo-locale walk (and any caller that wants more than the smoke run asks): a label that cuts its own text to "...",
/// a tool tip longer than a screen, a menu wider than a screen, a window title longer than its title bar, and the text of the parts that draw their own (<see cref="DrawnText"/>, collected while the window is painted).
/// <see cref="Clipped"/> itself is unchanged, so the smoke run in Japanese and English asks exactly what it asked before.
/// </summary>
internal static partial class SmokeClip
{
    private const TextFormatFlags OneLine = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    /// <summary>What <see cref="Clipped"/> does not see, in a window and everything in it.</summary>
    public static IEnumerable<string> Gaps(Form form, Rectangle screen)
    {
        if (TitleProblem(form) is { } title)
        {
            yield return title;
        }

        foreach (var problem in GapsIn(form, screen))
        {
            yield return problem;
        }
    }

    private static IEnumerable<string> GapsIn(Control root, Rectangle screen)
    {
        foreach (Control child in root.Controls)
        {
            if (child.IsDisposed)
            {
                continue;
            }

            // A hidden control (a closed pane, a page that is not on show) is not read; its tool tips and menus are, because a tip is shown for the control the pointer is over.
            if (child.Visible && child.Width > 0 && child.Height > 0 && GapProblem(child) is { } problem)
            {
                yield return problem;
            }

            foreach (var inner in GapsIn(child, screen))
            {
                yield return inner;
            }
        }

        if (root.ContextMenuStrip is { } menu)
        {
            foreach (var problem in MenuProblems(root, menu, screen))
            {
                yield return problem;
            }
        }

        foreach (var problem in TipProblems(root, screen))
        {
            yield return problem;
        }
    }

    private static string? GapProblem(Control c)
    {
        var name = $"{c.GetType().Name}:{c.Name}";
        if (c is Label { AutoEllipsis: true } label && label.Text.Length > 0)
        {
            // The label keeps one line and ends it with "..." when the text is wider than the label (or wraps and ends the last line there when the label is taller than one line).
            var room = Math.Max(1, label.ClientSize.Width - label.Padding.Horizontal);
            var wanted = TextRenderer.MeasureText(label.Text, label.Font, new Size(room, 100000), Wrap);
            if (wanted.Height > label.ClientSize.Height - label.Padding.Vertical + 2)
            {
                return $"{name} \"{Short(label.Text)}\" is cut to an ellipsis (needs {wanted.Height}px of height in {room}px of width, has {label.ClientSize.Height - label.Padding.Vertical}px)";
            }
        }

        return null;
    }

    private static string? TitleProblem(Form form)
    {
        if (form.Text.Length == 0 || form.FormBorderStyle == FormBorderStyle.None)
        {
            return null;
        }

        // The title bar: the icon (when shown) and a gap on the left, the caption buttons on the right. A window with a title longer than that ends it with "..." and nothing says so.
        var buttons = (form.ControlBox ? 1 : 0) + (form.MinimizeBox ? 1 : 0) + (form.MaximizeBox ? 1 : 0);
        var room = form.Width - form.LogicalToDeviceUnits((buttons * 46) + (form.ShowIcon ? 32 : 12) + 12);
        var need = TextRenderer.MeasureText(form.Text, SystemFonts.CaptionFont ?? form.Font, new Size(int.MaxValue, int.MaxValue), OneLine).Width;
        return need > room ? $"{form.GetType().Name}:{form.Name} title \"{Short(form.Text)}\" is wider than its title bar ({need}px in {room}px)" : null;
    }

    private static IEnumerable<string> MenuProblems(Control owner, ContextMenuStrip menu, Rectangle screen)
    {
        foreach (ToolStripItem item in menu.Items)
        {
            if (item is ToolStripSeparator || string.IsNullOrEmpty(item.Text))
            {
                continue;
            }

            var need = TextRenderer.MeasureText(item.Text!, item.Font, new Size(int.MaxValue, int.MaxValue), OneLine).Width + (owner.LogicalToDeviceUnits(60));
            if (need > screen.Width)
            {
                yield return $"{owner.GetType().Name}:{owner.Name} menu item \"{Short(item.Text)}\" is wider than the screen ({need}px in {screen.Width}px)";
            }
        }
    }

    /// <summary>A tool tip is one line wide unless its text has line breaks; a tip longer than the screen is shown cut at the screen's edge.</summary>
    private static IEnumerable<string> TipProblems(Control owner, Rectangle screen)
    {
        foreach (var field in owner.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
        {
            if (field.FieldType != typeof(ToolTip) || field.GetValue(owner) is not ToolTip tip)
            {
                continue;
            }

            foreach (var target in TipTargets(owner))
            {
                if (tip.GetToolTip(target) is { Length: > 0 } text && WidestLine(text, SystemFonts.StatusFont ?? target.Font) > screen.Width)
                {
                    yield return $"{target.GetType().Name}:{target.Name} tool tip \"{Short(text)}\" is wider than the screen";
                }
            }
        }

        if (owner is GridView { CellTip: { } cellTip } grid)
        {
            for (var row = 0; row < grid.VirtualListSize; row++)
            {
                for (var column = 0; column < grid.Columns.Count; column++)
                {
                    if (cellTip(row, column) is { Length: > 0 } text && WidestLine(text, SystemFonts.StatusFont ?? grid.Font) > screen.Width)
                    {
                        yield return $"{grid.GetType().Name}:{grid.Name} cell tip \"{Short(text)}\" ({row},{column}) is wider than the screen";
                    }
                }
            }
        }
    }

    private static IEnumerable<Control> TipTargets(Control owner)
    {
        yield return owner;
        foreach (Control child in owner.Controls)
        {
            foreach (var inner in TipTargets(child))
            {
                yield return inner;
            }
        }
    }

    private static int WidestLine(string text, Font font)
    {
        var widest = 0;
        foreach (var line in text.Split('\n'))
        {
            widest = Math.Max(widest, TextRenderer.MeasureText(line, font, new Size(int.MaxValue, int.MaxValue), OneLine).Width);
        }

        return widest;
    }

    /// <summary>One text a custom-drawn part did not fit, in the words of <see cref="Clipped"/>.</summary>
    public static string Describe(DrawnProblem p) => p.Miss switch
    {
        DrawnMiss.EllipsisCut => $"{p.Owner} draws \"{Short(p.Text)}\" cut to an ellipsis ({p.Needed}px in {p.Had}px)",
        DrawnMiss.EdgeCut => $"{p.Owner} draws \"{Short(p.Text)}\" cut off at its edge ({p.Needed}px in {p.Had}px)",
        DrawnMiss.WrapsTooTall => $"{p.Owner} draws \"{Short(p.Text)}\" wrapped taller than its room ({p.Needed}px, has {p.Had}px)",
        DrawnMiss.TooTall => $"{p.Owner} draws \"{Short(p.Text)}\" taller than its room ({p.Needed}px, has {p.Had}px)",
        _ => $"{p.Owner} draws \"{Short(p.Text)}\" in a rectangle that ends at {p.Needed}px of {p.Had}px",
    };
}
