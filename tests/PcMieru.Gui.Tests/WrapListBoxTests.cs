namespace PcMieru.Gui.Tests;

/// <summary>
/// The rows of the Overview's insights box. A list box keeps one height per row in a single byte, so a row taller than that came back as its height
/// modulo 256 (a 299 px row was 43 px high on the screen); and the link line was a single line, cut at the edge when the box was narrow.
/// </summary>
public sealed class WrapListBoxTests
{
    private const int NativeRowLimit = 255;

    /// <summary>Room for every row of a test at once, so that no scroll bar is in the box (a list box that is printed draws its rows over the bar).</summary>
    private const int TallWindow = 900;

    private static readonly string Body = string.Join(" ", Enumerable.Repeat("The load looks concentrated on one logical CPU, so a single thread may be the bottleneck.", 12));

    private static WrapItem Observation(string link) => new("[Possible]", Body, false, "One logical CPU is working much harder than the rest", link, () => { });

    /// <summary>A list in a window that is shown, <paramref name="width"/> pixels wide and as tall as the window of the smallest size has room for the box.</summary>
    private static void InWindow(int width, Action<Form, WrapListBox> body, int dpi = 100, int height = 280, Action<WrapListBox>? beforeShow = null)
    {
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            // Another density: the rig makes the thread and the process ready for the emulation (it is put back when the rig goes), and the window then moves the way the pseudo-locale walk moves it.
            using var rig = dpi == 100 ? null : new QpsRig(Language.En, ThemeMode.Light, 100);
            using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000), ClientSize = new Size(width, height) };
            var box = new WrapListBox { Dock = DockStyle.Fill, Name = "rows" };
            box.ApplyTheme(new Palette(Color.WhiteSmoke, Color.White, Color.Black, Color.DimGray, Color.RoyalBlue, Color.Gainsboro, Color.LightBlue, Color.Black, Color.Gray, Color.Green, Color.Orange, Color.Red, Color.Gainsboro));
            form.Controls.Add(box);
            beforeShow?.Invoke(box);
            form.Show();
            Assert.True(Ui.PumpUntil(() => form.IsHandleCreated && form.Visible && box.IsHandleCreated));
            if (dpi != 100)
            {
                QpsRig.EmulateDpi(form, 96 * dpi / 100);
                Assert.Equal(96 * dpi / 100, form.DeviceDpi);
            }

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

    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(200)]
    public void A_long_text_without_a_headline_keeps_the_whole_lines_that_fit_and_ends_in_an_ellipsis(int dpi)
    {
        InWindow(300, (form, box) =>
        {
            box.SetItems([new WrapItem("[Fact]", Body, true)]);
            Ui.Settle(() => box.Size + "|" + box.GetItemRectangle(0));
            var rect = box.GetItemRectangle(0);
            Assert.Equal(box.ContentHeight(), rect.Height);
            var cut = Assert.Single(QpsRig.Paint(form).Problems, p => p.Owner.Contains("WrapListBox"));
            Assert.Equal(DrawnMiss.EllipsisCut, cut.Miss);
            var line = TextRenderer.MeasureText("Ag", box.Font, new Size(1000, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak).Height;
            Assert.True(cut.Had > 0 && cut.Had < cut.Needed, "the text was given " + cut.Had + " of the " + cut.Needed + " px it needs");
            Assert.Equal(0, cut.Had % line);
            Assert.True(rect.Height > NativeRowLimit - line, "the row is " + rect.Height + " px high: a line of " + line + " px more would have fitted");
        }, dpi);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(200)]
    public void The_link_of_every_row_stays_inside_its_row_in_a_narrow_box(int dpi)
    {
        InWindow(240, (form, box) =>
        {
            var link = "See details (Performance and the longest page name there is, and then some more of it)";
            box.SetItems([Observation(link), new WrapItem("[Fact]", "A short one.", true, string.Join(" ", Enumerable.Repeat("A headline that goes on and on", 12)), link, () => { }), new WrapItem("[Fact]", "No headline.", true, string.Empty, link, () => { })]);
            Ui.Settle(() => box.Size + "|" + box.GetItemRectangle(0));
            for (var i = 0; i < box.Items.Count; i++)
            {
                var rect = box.GetItemRectangle(i);
                var bounds = box.LinkBounds(i);
                Assert.True(bounds.Left >= rect.Left && bounds.Right <= rect.Right && bounds.Top >= rect.Top && bounds.Bottom <= rect.Bottom, "row " + i + ": the link " + bounds + " is outside the row " + rect);
            }

            Assert.Equal(box.ContentHeight(), Enumerable.Range(0, box.Items.Count).Sum(i => box.GetItemRectangle(i).Height));
            // Only the cuts that end in an ellipsis: nothing at an edge, nothing outside the box.
            Assert.All(QpsRig.Paint(form).Problems.Where(p => p.Owner.Contains("WrapListBox")), p => Assert.Equal(DrawnMiss.EllipsisCut, p.Miss));
        }, dpi, TallWindow);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public void In_a_box_narrower_than_its_text_floor_the_link_is_still_inside_the_row(int dpi)
    {
        InWindow(150, (form, box) =>
        {
            box.SetItems([Observation("See details (Performance)"), new WrapItem("[Fact]", "Short.", true, "Headline", "See details (Performance)", () => { })]);
            Ui.Settle(() => box.Size + "|" + box.GetItemRectangle(0));
            for (var i = 0; i < box.Items.Count; i++)
            {
                var rect = box.GetItemRectangle(i);
                var bounds = box.LinkBounds(i);
                Assert.True(bounds.Right <= rect.Right && bounds.Bottom <= rect.Bottom, "row " + i + ": the link " + bounds + " is outside the row " + rect);
            }

            Assert.Equal(box.ContentHeight(), Enumerable.Range(0, box.Items.Count).Sum(i => box.GetItemRectangle(i).Height));
            Assert.All(QpsRig.Paint(form).Problems.Where(p => p.Owner.Contains("WrapListBox")), p => Assert.Equal(DrawnMiss.EllipsisCut, p.Miss));
        }, dpi, TallWindow);
    }

    private const int LbGetCount = 0x018B;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [Fact]
    public void Rows_put_in_before_the_box_has_a_handle_are_in_the_native_list_once_and_fit_the_final_width()
    {
        var rows = Enumerable.Range(0, 14).Select(_ => new WrapItem(string.Empty, string.Join(" ", Enumerable.Repeat("wordy", 12)), false)).ToList();
        InWindow(300, (form, box) =>
        {
            Ui.Settle(() => box.ClientSize + "|" + box.GetItemRectangle(0));
            Assert.True(box.ClientSize.Width < box.Width, "a scroll bar is needed for this test (client " + box.ClientSize.Width + ", box " + box.Width + ")");
            Assert.Equal(box.Items.Count, (int)SendMessage(box.Handle, LbGetCount, IntPtr.Zero, IntPtr.Zero));
            Assert.Equal(box.ContentHeight() / box.Items.Count, box.GetItemRectangle(0).Height);
        }, beforeShow: box => box.SetItems(rows));
    }

    [Fact]
    public void Rows_are_measured_again_when_a_scroll_bar_takes_width_from_the_box()
    {
        InWindow(300, (form, box) =>
        {
            Func<int, int, string> text = (n, letters) => string.Join(" ", Enumerable.Repeat(new string('w', letters), n));
            var measure = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            var filler = Enumerable.Range(0, 14).Select(_ => new WrapItem(string.Empty, "A line", false)).ToList();
            box.SetItems(filler);
            Ui.Settle(() => box.ClientSize + "|" + box.GetItemRectangle(0));
            var narrow = box.ClientSize.Width;
            var wide = narrow + SystemInformation.VerticalScrollBarWidth;
            Assert.True(narrow < box.Width, "a scroll bar is needed for this test (client " + narrow + ", box " + box.Width + ")");
            box.SetItems([new WrapItem(string.Empty, "A line", false)]);
            Ui.Settle(() => box.ClientSize + "|" + box.GetItemRectangle(0));
            Assert.Equal(wide, box.ClientSize.Width);
            // A text that wraps to one line more at the width a scroll bar leaves than at the full width.
            var fits = (from letters in Enumerable.Range(2, 20) from n in Enumerable.Range(2, 12) where TextRenderer.MeasureText(text(n, letters), box.Font, new Size(narrow - 20, int.MaxValue), measure).Height > TextRenderer.MeasureText(text(n, letters), box.Font, new Size(wide - 20, int.MaxValue), measure).Height select (n, letters)).FirstOrDefault();
            Assert.True(fits.n > 0, "no text wraps differently at " + narrow + " and " + wide + " px");
            box.SetItems([.. Enumerable.Range(0, 14).Select(_ => new WrapItem(string.Empty, text(fits.n, fits.letters), false))]);
            Ui.Settle(() => box.ClientSize + "|" + box.GetItemRectangle(0));
            Assert.Equal(narrow, box.ClientSize.Width);
            // Every row is the same: the first one (the rows below the box have no rectangle) is a fourteenth of what the rows need at the width the box has now.
            Assert.Equal(box.ContentHeight() / box.Items.Count, box.GetItemRectangle(0).Height);
        });
    }
}
