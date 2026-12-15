using System.Drawing.Imaging;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The positive controls of the pseudo-locale walk: each way of cutting a text off that the walk looks for is made on purpose here, on a part of its own, and must be found; the same part with
/// room enough must be found clean. A detector that finds nothing in the app is only worth something when it is seen finding something here.
/// </summary>
public sealed class CutOffDetectionTests
{
    private static readonly Rectangle Screen = new(0, 0, 1920, 1080);

    private static DrawnTextTrace Trace(Action<Control, Graphics> draw, Size client)
    {
        var trace = new DrawnTextTrace();
        using var owner = new Panel { Name = "probe", ClientSize = client };
        using var picture = new Bitmap(client.Width, client.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(picture);
        DrawnText.Trace = trace;
        try
        {
            draw(owner, g);
        }
        finally
        {
            DrawnText.Trace = null;
        }

        return trace;
    }

    private const string Wide = "Wide wide wide wide wide wide wide wide wide wide wide";

    [Fact]
    public void A_line_that_does_not_fit_is_found_cut_with_and_without_an_ellipsis()
    {
        var ellipsis = Trace((o, g) => DrawnText.Draw(o, g, Wide, o.Font, new Rectangle(0, 0, 60, 24), Color.Black, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine), new Size(300, 40));
        Assert.Equal(DrawnMiss.EllipsisCut, Assert.Single(ellipsis.Problems).Miss);

        var edge = Trace((o, g) => DrawnText.Draw(o, g, Wide, o.Font, new Rectangle(0, 0, 60, 24), Color.Black, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine), new Size(300, 40));
        Assert.Equal(DrawnMiss.EdgeCut, Assert.Single(edge.Problems).Miss);
    }

    [Fact]
    public void A_wrapped_text_taller_than_its_room_and_a_line_taller_than_its_room_are_found()
    {
        var wrapped = Trace((o, g) => DrawnText.Draw(o, g, Wide + " " + Wide, o.Font, new Rectangle(0, 0, 100, 20), Color.Black, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding), new Size(300, 100));
        Assert.Equal(DrawnMiss.WrapsTooTall, Assert.Single(wrapped.Problems).Miss);

        var tall = Trace((o, g) => DrawnText.Draw(o, g, "Tall", o.Font, new Rectangle(0, 0, 200, 6), Color.Black, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine), new Size(300, 100));
        Assert.Equal(DrawnMiss.TooTall, Assert.Single(tall.Problems).Miss);
    }

    [Fact]
    public void A_rectangle_that_ends_beyond_the_part_it_is_drawn_in_is_found()
    {
        var trace = Trace((o, g) => DrawnText.Draw(o, g, "Ok", o.Font, new Rectangle(0, 0, 400, 24), Color.Black, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine), new Size(100, 40));
        Assert.Equal(DrawnMiss.OutsidePart, Assert.Single(trace.Problems).Miss);
    }

    [Fact]
    public void Text_that_fits_is_drawn_and_counted_but_not_reported()
    {
        var trace = Trace(
            (o, g) =>
            {
                DrawnText.Draw(o, g, "Ok", o.Font, new Rectangle(0, 0, 200, 24), Color.Black, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                DrawnText.Draw(o, g, Wide + " " + Wide, o.Font, new Rectangle(0, 0, 100, 400), Color.Black, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                DrawnText.Draw(o, g, string.Empty, o.Font, new Rectangle(0, 0, 1, 1), Color.Black, TextFormatFlags.NoPadding);
            },
            new Size(300, 400));
        Assert.Empty(trace.Problems);
        Assert.Equal(2, trace.Drawn);
    }

    [Fact]
    public void A_painting_with_no_trace_on_the_thread_records_nothing_and_still_draws()
    {
        Assert.Null(DrawnText.Trace);
        using var owner = new Panel { Name = "probe", ClientSize = new Size(100, 40) };
        using var picture = new Bitmap(100, 40, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(picture);
        g.Clear(Color.White);
        DrawnText.Draw(owner, g, "Ink", owner.Font, new Rectangle(0, 0, 100, 40), Color.Black, TextFormatFlags.NoPadding);
        Assert.True(Enumerable.Range(0, 100).Any(x => Enumerable.Range(0, 40).Any(y => picture.GetPixel(x, y).R < 128)), "nothing was drawn");
    }

    [Fact]
    public void An_AutoEllipsis_label_a_long_title_a_long_menu_item_and_a_long_tip_are_each_found_by_Gaps()
    {
        Ui.Run(context =>
        {
            var longText = string.Concat(Enumerable.Repeat("Wide ", 80));
            using var form = new QuietForm { Name = "probe", Text = longText, Width = 300, Height = 200, StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000), ShowInTaskbar = false };
            var label = new Label { Name = "cutLabel", AutoEllipsis = true, AutoSize = false, Text = "A label with a text that is far too long for the room it has", Location = new Point(4, 4), Size = new Size(80, 20) };
            var fits = new Label { Name = "fitsLabel", AutoEllipsis = true, AutoSize = false, Text = "Ok", Location = new Point(4, 30), Size = new Size(80, 20) };
            var holder = new TipHolder { Name = "holder", Location = new Point(4, 60), Size = new Size(100, 30) };
            holder.Menu.Items.Add(longText);
            holder.ContextMenuStrip = holder.Menu;
            holder.Tip.SetToolTip(holder, longText);
            form.Controls.AddRange([label, fits, holder]);
            form.Show();

            var gaps = SmokeClip.Gaps(form, Screen).ToList();
            Assert.Contains(gaps, g => g.Contains("title", StringComparison.Ordinal) && g.Contains("title bar", StringComparison.Ordinal));
            Assert.Contains(gaps, g => g.Contains("cutLabel", StringComparison.Ordinal) && g.Contains("ellipsis", StringComparison.Ordinal));
            Assert.Contains(gaps, g => g.Contains("menu item", StringComparison.Ordinal));
            Assert.Contains(gaps, g => g.Contains("tool tip", StringComparison.Ordinal));
            Assert.DoesNotContain(gaps, g => g.Contains("fitsLabel", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void A_window_whose_texts_all_fit_has_no_gaps()
    {
        Ui.Run(context =>
        {
            using var form = new QuietForm { Name = "probe", Text = "Ok", Width = 400, Height = 200, StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000), ShowInTaskbar = false };
            var label = new Label { Name = "fitsLabel", AutoEllipsis = true, AutoSize = false, Text = "Ok", Location = new Point(4, 4), Size = new Size(80, 20) };
            var holder = new TipHolder { Name = "holder", Location = new Point(4, 60), Size = new Size(100, 30) };
            holder.Menu.Items.Add("Copy");
            holder.ContextMenuStrip = holder.Menu;
            holder.Tip.SetToolTip(holder, "Short");
            form.Controls.AddRange([label, holder]);
            form.Show();
            Assert.Empty(SmokeClip.Gaps(form, Screen));
        });
    }

    /// <summary>A window that is shown without taking the focus (and off the screen), so that its parts are Visible the way they are in the walk.</summary>
    private sealed class QuietForm : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    /// <summary>A part with a tool tip and a menu in fields of its own, like the parts of the app that the Gaps look in.</summary>
    private sealed class TipHolder : Panel
    {
        internal readonly ToolTip Tip = new();
        internal readonly ContextMenuStrip Menu = new();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Tip.Dispose();
                Menu.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
