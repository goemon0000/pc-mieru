namespace PcMieru.Gui;

/// <summary>
/// What the pseudo-locale walk needs from the parts that paint their own text (the metric card, the graph, the navigation, the wrapped and the summary lists, the grid):
/// the text they hand to <see cref="TextRenderer"/> together with the rectangle they hand it, because a native control can be asked how wide its text is, but a part that draws
/// by itself only knows when it draws. Every such part paints through <see cref="Draw(Control, IDeviceContext, string, Font, Rectangle, Color, TextFormatFlags)"/>; with no trace on the
/// thread (every normal run) that is the call it replaces and nothing else, so the painting still allocates nothing.
/// </summary>
internal static class DrawnText
{
    [ThreadStatic]
    private static DrawnTextTrace? s_trace;

    /// <summary>The trace the paint on this thread writes to, or null (normal).</summary>
    internal static DrawnTextTrace? Trace
    {
        get => s_trace;
        set => s_trace = value;
    }

    public static void Draw(Control owner, IDeviceContext dc, string? text, Font font, Rectangle bounds, Color color, TextFormatFlags flags)
    {
        TextRenderer.DrawText(dc, text, font, bounds, color, flags);
        s_trace?.Add(owner, text ?? string.Empty, font, bounds, flags);
    }

    public static void Draw(Control owner, IDeviceContext dc, ReadOnlySpan<char> text, Font font, Rectangle bounds, Color color, TextFormatFlags flags)
    {
        TextRenderer.DrawText(dc, text, font, bounds, color, flags);
        if (s_trace is { } trace)
        {
            trace.Add(owner, text.ToString(), font, bounds, flags);
        }
    }
}

/// <summary>How a drawn text missed its rectangle.</summary>
internal enum DrawnMiss
{
    /// <summary>One line wider than the rectangle, drawn with an ellipsis.</summary>
    EllipsisCut,

    /// <summary>One line wider than the rectangle, drawn without one: cut at the edge.</summary>
    EdgeCut,

    /// <summary>A wrapped text taller than the rectangle.</summary>
    WrapsTooTall,

    /// <summary>A line taller than the rectangle.</summary>
    TooTall,

    /// <summary>A rectangle that ends beyond the part it is drawn in.</summary>
    OutsidePart,
}

/// <summary>One text that did not fit: who drew it, what, how, and the size it needed against the size it had (width for a line, height for a wrapped text).</summary>
internal readonly record struct DrawnProblem(string Owner, string Text, DrawnMiss Miss, int Needed, int Had);

/// <summary>
/// The texts one paint drew and which of them did not fit the rectangle they were given: a line wider than its rectangle (with an ellipsis flag the text was cut to "..."; without one it was
/// cut at the edge), a wrapped text taller than its rectangle, a rectangle that goes out of the part it is in. Used only by the smoke run and the tests (the pseudo-locale walk).
/// </summary>
internal sealed class DrawnTextTrace
{
    private readonly HashSet<DrawnProblem> _seen = [];
    private readonly List<DrawnProblem> _problems = [];

    /// <summary>How many texts were drawn (a walk that drew none looked at nothing).</summary>
    public int Drawn { get; private set; }

    /// <summary>The texts that did not fit, each one once.</summary>
    public IReadOnlyList<DrawnProblem> Problems => _problems;

    internal void Add(Control owner, string text, Font font, Rectangle bounds, TextFormatFlags flags)
    {
        if (text.Length == 0)
        {
            return;
        }

        Drawn++;
        var wrap = (flags & TextFormatFlags.WordBreak) != 0;
        var ellipsis = (flags & (TextFormatFlags.EndEllipsis | TextFormatFlags.PathEllipsis | TextFormatFlags.WordEllipsis)) != 0;
        var measuring = flags & (TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.SingleLine | TextFormatFlags.TextBoxControl);
        var name = owner.GetType().Name + ":" + owner.Name;
        DrawnProblem? problem = null;
        if (wrap)
        {
            var needed = TextRenderer.MeasureText(text, font, new Size(Math.Max(bounds.Width, 1), int.MaxValue), measuring);
            if (needed.Height > bounds.Height + 2)
            {
                // A wrapped text that is given an ellipsis is cut to one (its last line ends in it), not left running over.
                problem = new DrawnProblem(name, text, ellipsis ? DrawnMiss.EllipsisCut : DrawnMiss.WrapsTooTall, needed.Height, bounds.Height);
            }
        }
        else
        {
            var needed = TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), measuring);
            if (needed.Width > bounds.Width + 1)
            {
                problem = new DrawnProblem(name, text, ellipsis ? DrawnMiss.EllipsisCut : DrawnMiss.EdgeCut, needed.Width, bounds.Width);
            }
            else if (needed.Height > bounds.Height + 2)
            {
                problem = new DrawnProblem(name, text, DrawnMiss.TooTall, needed.Height, bounds.Height);
            }
        }

        if (problem is null && bounds.Right > owner.ClientSize.Width + 1 && bounds.Width > 0)
        {
            problem = new DrawnProblem(name, text, DrawnMiss.OutsidePart, bounds.Right, owner.ClientSize.Width);
        }

        if (problem is { } found && _seen.Add(found))
        {
            _problems.Add(found);
        }
    }
}
