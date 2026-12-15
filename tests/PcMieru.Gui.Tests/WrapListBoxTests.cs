namespace PcMieru.Gui.Tests;

/// <summary>
/// The rows of the Overview's insights box. A list box keeps one height per row in a single byte, so a row taller than that came back as its height
/// modulo 256 (a 299 px row was 43 px high on the screen); and the link line was a single line, cut at the edge when the box was narrow.
/// </summary>
public sealed class WrapListBoxTests
{
    private const int NativeRowLimit = 255;

    private static readonly string Body = string.Join(" ", Enumerable.Repeat("The load looks concentrated on one logical CPU, so a single thread may be the bottleneck.", 12));

    private static WrapItem Observation(string link) => new("[Possible]", Body, false, "One logical CPU is working much harder than the rest", link, () => { });

    /// <summary>A list in a window that is shown, <paramref name="width"/> pixels wide and as tall as the window of the smallest size has room for the box.</summary>
    private static void InWindow(int width, Action<Form, WrapListBox> body)
    {
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000), ClientSize = new Size(width, 280) };
            var box = new WrapListBox { Dock = DockStyle.Fill, Name = "rows" };
            box.ApplyTheme(new Palette(Color.WhiteSmoke, Color.White, Color.Black, Color.DimGray, Color.RoyalBlue, Color.Gainsboro, Color.LightBlue, Color.Black, Color.Gray, Color.Green, Color.Orange, Color.Red, Color.Gainsboro));
            form.Controls.Add(box);
            form.Show();
            Assert.True(Ui.PumpUntil(() => form.IsHandleCreated && form.Visible && box.IsHandleCreated));
            body(form, box);
            form.Close();
        }));
    }

    [Fact]
    public void A_row_taller_than_a_native_row_can_be_still_has_the_height_it_was_measured_to_and_keeps_its_link_inside()
    {
        InWindow(300, (form, box) =>
        {
            box.SetItems([Observation("See details (Performance)")]);
            Ui.Settle(() => box.Size + "|" + box.GetItemRectangle(0));
            var rect = box.GetItemRectangle(0);
            Assert.Equal(box.ContentHeight(), rect.Height);
            Assert.True(rect.Height <= NativeRowLimit, "the row is " + rect.Height + " px high");
            var link = box.LinkBounds(0);
            Assert.True(link.Bottom <= rect.Bottom, "the link line ends at " + link.Bottom + " in a row that ends at " + rect.Bottom);
            Assert.DoesNotContain(QpsRig.Paint(form).Problems, p => p.Owner.Contains("WrapListBox"));
        });
    }

    [Fact]
    public void A_link_wider_than_the_box_wraps_instead_of_being_cut_at_the_edge()
    {
        InWindow(240, (form, box) =>
        {
            box.SetItems([new WrapItem("[Possible]", "Short text.", false, "Short headline", "See details (Performance and the longest page name there is)", () => { })]);
            Ui.Settle(() => box.Size + "|" + box.GetItemRectangle(0));
            Assert.Equal(box.ContentHeight(), box.GetItemRectangle(0).Height);
            Assert.True(box.LinkBounds(0).Right <= box.ClientSize.Width);
            Assert.DoesNotContain(QpsRig.Paint(form).Problems, p => p.Owner.Contains("WrapListBox"));
        });
    }

    [Fact]
    public void A_short_row_is_unchanged_by_the_limit()
    {
        InWindow(600, (form, box) =>
        {
            box.SetItems([new WrapItem("[Fact]", "Nothing stands out right now", true)]);
            Ui.Settle(() => box.Size + "|" + box.GetItemRectangle(0));
            Assert.Equal(box.ContentHeight(), box.GetItemRectangle(0).Height);
            Assert.DoesNotContain(QpsRig.Paint(form).Problems, p => p.Owner.Contains("WrapListBox"));
        });
    }
}
