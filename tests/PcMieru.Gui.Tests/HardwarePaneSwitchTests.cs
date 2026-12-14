using System.Globalization;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The detail list of the "PC configuration" page after the selection moves from a long list (the motherboard, scrolled) to a short one (a drive,
/// a volume): the native list keeps the place it was scrolled to when its row count changes, so the new rows sat above the top of the window and
/// the pane showed only its column headers. The page is shown (off screen): the native layout is only there for a window that has been shown.
/// </summary>
public class HardwarePaneSwitchTests
{
    private sealed class Rig : IDisposable
    {
        private readonly IDisposable _locale;
        private readonly ThemeService _theme = new(ThemeMode.Light);
        private readonly Form _form;

        public Rig(Language language, int height = 480)
        {
            _locale = Harness.Locale(language);
            Services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            Pump = new SnapshotPump(Services);
            var settings = new GuiSettings();
            settings.SetBool("hw.expert", true); // the long motherboard list of the report: the expert block is open
            Context = new GuiContext(Services, Pump, _theme, settings);
            Dialogs.AutoAnswer = false;
            Dialogs.Log.Clear();
            _form = new Form
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-24000, -24000),
                Size = new Size(1000, height),
                ShowInTaskbar = false,
            };
            Page = new HardwarePage(Context) { Dock = DockStyle.Fill };
            _form.Controls.Add(Page);
            _theme.Apply(_form); // the palette: without it the grid draws with the system default and reports nothing
            _form.Show();
            Assert.NotEqual(nint.Zero, Page.Tree.Handle); // AfterSelect requires a native tree handle.
            Page.OnActivated();
            Assert.True(Ui.PumpUntil(() => Page.IsReady));
            Settle();
            Page.Grid.EnsureVisible(0);
            RestTop = Page.Grid.RowRect(0)?.Top ?? -1;
            Assert.True(RestTop > 0, "no first row: " + Facts);
            Page.Grid.PaintObserver = cells =>
            {
                foreach (var (row, _) in cells)
                {
                    Painted.Add(row);
                }
            };
        }

        public Form Host => _form;

        public PcMieruServices Services { get; }

        public SnapshotPump Pump { get; }

        public GuiContext Context { get; }

        public HardwarePage Page { get; }

        /// <summary>Where the first row sits when the list is not scrolled.</summary>
        public int RestTop { get; }

        /// <summary>The rows the grid drew in the last <see cref="PaintNow"/> (reported by the grid after each paint).</summary>
        public HashSet<int> Painted { get; } = [];

        /// <summary>
        /// Has the list draw what it shows now, and returns what it drew. A window that is entirely off the screen has no visible region, so Windows
        /// never sends it a WM_PAINT of its own: the message is sent here with a memory device context in wParam (the same way MeasureTests does), and the
        /// native list runs its owner-draw pass into that context. This says which rows the list draws; it cannot see pixels left over on screen.
        /// </summary>
        public void PaintNow()
        {
            Painted.Clear();
            Page.Grid.Invalidate();
            Page.Grid.Update();
            Application.DoEvents();
            using var bitmap = new Bitmap(Page.Grid.ClientSize.Width, Page.Grid.ClientSize.Height);
            using var graphics = Graphics.FromImage(bitmap);
            var hdc = graphics.GetHdc();
            try
            {
                HardwarePaneSwitchTests.SendMessage(Page.Grid.Handle, 0x000F, hdc, IntPtr.Zero);
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }
        }

        public void Settle() => Ui.Settle(() => Facts);

        public string Facts => $"selected {(Page.Tree.SelectedNode?.Tag as PartsNode)?.Id}, {Page.LineCount} lines, top row {Page.Grid.TopRow}, fit {Fit}, first row at {Page.Grid.RowRect(0)?.Top} px";

        public int Fit => Page.Grid.RowsThatFit(Page.Grid.Height);

        public void Dispose()
        {
            Page.Grid.PaintObserver = null;
            Page.Dispose();
            _form.Dispose();
            Dialogs.AutoAnswer = null;
            Dialogs.Log.Clear();
            Pump.Dispose();
            Services.Dispose();
            _theme.Dispose();
            _locale.Dispose();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    private static IEnumerable<TreeNode> Flatten(TreeNodeCollection nodes)
    {
        foreach (TreeNode node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Nodes))
            {
                yield return child;
            }
        }
    }

    /// <summary>Selects a node by id. The tree is rebuilt when the static details arrive, so a node is looked up afresh every time.</summary>
    private static void Select(Rig rig, string id)
    {
        rig.Page.Tree.SelectedNode = Flatten(rig.Page.Tree.Nodes).First(n => n.Tag is PartsNode node && node.Id == id);
        Assert.True(Ui.PumpUntil(() => rig.Page.Tree.SelectedNode is { Tag: PartsNode selected } && selected.Id == id, 2_000));
        rig.Settle();
    }

    /// <summary>Scrolls the (long) motherboard list down, as the wheel would, and checks that it did scroll.</summary>
    private static void ScrollBoard(Rig rig, bool wheel = false)
    {
        Select(rig, "board");
        Assert.True(rig.Page.LineCount > rig.Fit, "the motherboard list does not need scrolling: " + rig.Facts);
        if (wheel)
        {
            // The mouse wheel, as the person turns it: the notches go to the native list as WM_MOUSEWHEEL.
            for (var notch = 0; notch < 6; notch++)
            {
                SendMessage(rig.Page.Grid.Handle, 0x020A, (IntPtr)(-120 << 16), IntPtr.Zero);
                rig.Settle();
            }
        }
        else
        {
            rig.Page.Grid.EnsureVisible(rig.Page.LineCount - 1);
        }

        rig.Settle();
        Assert.True(rig.Page.Grid.TopRow > 0, "the list did not scroll: " + rig.Facts);
    }

    /// <summary>
    /// What a person sees of the pane after a change: rows, all of them with their words, the first one right under the header, no row on show
    /// that the list did not draw, and no empty band at the bottom (the list is not scrolled past the place where its last row meets the bottom).
    /// </summary>
    private static void AssertPaneHasItsRows(Rig rig, string step, bool fromTop = true)
    {
        var page = rig.Page;
        var grid = page.Grid;
        var where = $"{step}: {rig.Facts}";
        rig.PaintNow();
        Assert.True(page.LineCount > 0, "no lines " + where);
        Assert.True(page.LineCount == grid.VirtualListSize, "the grid does not have the lines of the page " + where);
        for (var i = 0; i < page.LineCount; i++)
        {
            var first = grid.Cells!(i, 0);
            Assert.False(string.IsNullOrWhiteSpace(first.Text), $"line {i} has no label {where}");
            if (page.RowAt(i) is not null)
            {
                Assert.False(string.IsNullOrEmpty(grid.Cells!(i, 1).Text), $"line {i} has no value {where}");
            }
        }

        var fit = rig.Fit;
        var top = grid.TopRow;
        if (fromTop)
        {
            // A part just selected starts at its first row (the place of the list before it is not kept).
            Assert.True(top == 0, "the list was not put back at its first row " + where);
        }

        Assert.True(top <= Math.Max(page.LineCount - fit, 0), "the list is scrolled past the place where its last row meets the bottom (an empty band under it) " + where);

        // Whatever the scroll, the row on top sits right under the header: nothing is left between the header and the first row on show.
        Assert.True(grid.RowRect(top) is { } rect && Math.Abs(rect.Top - rig.RestTop) <= 2, $"the first row on show is not under the header (at rest {rig.RestTop} px) {where}");

        // The list draws every row it shows.
        var shown = 0;
        for (var i = top; i < page.LineCount && grid.RowRect(i) is { } row && row.Top < grid.ClientSize.Height; i++)
        {
            shown++;
            Assert.True(rig.Painted.Contains(i), $"row {i} is on show but was not drawn {where} (drawn: {string.Join(",", rig.Painted.Order())})");
        }

        Assert.True(shown >= Math.Min(page.LineCount, fit), $"{shown} rows on show, fewer than the {Math.Min(page.LineCount, fit)} that fit {where}");
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void A_short_list_after_a_scrolled_long_one_still_shows_its_rows(Language language)
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig(language, 300);
            var page = rig.Page;

            Select(rig, "cpu");
            AssertPaneHasItsRows(rig, "cpu0");
            page.Grid.EnsureVisible(page.LineCount - 1);
            rig.Settle();
            Select(rig, "storage.0.volumes.0");
            AssertPaneHasItsRows(rig, "storage volume0");

            ScrollBoard(rig);
            Select(rig, "storage.0");
            AssertPaneHasItsRows(rig, "storage drive");

            ScrollBoard(rig);
            Select(rig, "storage.0.volumes.0");
            AssertPaneHasItsRows(rig, "storage volume");

            Select(rig, "cpu");
            AssertPaneHasItsRows(rig, "cpu");

            Select(rig, "board");
            AssertPaneHasItsRows(rig, "board again");

            Select(rig, "storage.0.volumes.0");
            rig.Host.Height = 600;
            rig.Settle();
            AssertPaneHasItsRows(rig, "volume tall");
        });
    }

    /// <summary>The report of the owner: a window tall enough for a drive or a volume to be whole in it, with the motherboard list needing a scroll.</summary>
    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void A_list_that_fits_the_window_is_not_left_empty_after_a_scrolled_motherboard(Language language)
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig(language, 500);
            var page = rig.Page;
            Select(rig, "board");
            var board = page.LineCount;
            Select(rig, "storage.0.volumes.0");
            var volume = page.LineCount;

            // The window is made the height at which the volume is whole in it and the motherboard list, scrolled to its end, has its top row
            // at or after the last row of the volume (the retained place of the old list is then outside the new one, as with the long list of a real PC).
            for (var height = 300; height <= 760 && !(rig.Fit >= volume && board - rig.Fit >= volume); height += 10)
            {
                rig.Host.Height = height;
                rig.Settle();
            }

            Assert.True(rig.Fit >= volume && board - rig.Fit >= volume, $"the window does not fit the lists of this test (board {board}, volume {volume} lines): " + rig.Facts);

            // The report: the motherboard scrolled with the wheel, then the volume (the storage branch of the tree walked down), then the drive.
            foreach (var chain in new[] { new[] { "storage.0.volumes.0" }, new[] { "storage.1.volumes.0", "storage.0.volumes.0" }, new[] { "storage.0.volumes.0", "storage.0" } })
            {
                ScrollBoard(rig, wheel: true);
                foreach (var id in chain)
                {
                    Select(rig, id);
                    AssertPaneHasItsRows(rig, id);
                    if (id.Contains("volumes"))
                    {
                        Assert.True(page.LineCount <= rig.Fit, "the list of this step should fit the window: " + rig.Facts);
                    }
                }
            }

            ScrollBoard(rig);
            Select(rig, "storage.0.volumes.0");
            Select(rig, "board");
            AssertPaneHasItsRows(rig, "board back");
        });
    }

    /// <summary>The expert block is closed while its header is near the top of a scrolled list: the same part, fewer rows, and still more rows than fit.</summary>
    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void Closing_the_expert_block_of_a_scrolled_list_does_not_leave_it_scrolled_past_its_end(Language language)
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig(language, 300);
            var page = rig.Page;
            Select(rig, "cpu");
            var header = Enumerable.Range(0, page.LineCount).First(i => page.RowAt(i) is null);
            var closed = header + 1; // the lines left when the block is closed

            // The window shows two rows: closed, the list has a last place for its top row (closed - 2) that is before where the header was (header).
            for (var height = 360; height >= 200 && rig.Fit > 2; height -= 10)
            {
                rig.Host.Height = height;
                rig.Settle();
            }

            Assert.True(rig.Fit == 2 && closed > rig.Fit && page.LineCount > closed, $"the list does not fit this test (header at {header}): " + rig.Facts);

            // The header is the first row on show.
            page.Grid.RestoreTopRow(header);
            rig.Settle();
            Assert.True(page.Grid.TopRow == header, "the list did not scroll to its header: " + rig.Facts);

            page.Grid.SelectRow(header, scroll: false);
            ToggleHeader(page.Grid);
            rig.Settle();
            Assert.Equal(closed, page.LineCount);
            AssertPaneHasItsRows(rig, "expert closed", fromTop: false);

            ToggleHeader(page.Grid);
            rig.Settle();
            Assert.True(page.LineCount > closed, "the expert block did not open: " + rig.Facts);
            AssertPaneHasItsRows(rig, "expert open again", fromTop: false);
        });
    }

    private static void ToggleHeader(GridView grid)
    {
        // The Enter key on a header row: the page opens or closes its expert block.
        var onKeyDown = typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        onKeyDown.Invoke(grid, [new KeyEventArgs(Keys.Enter)]);
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void Every_kind_of_part_shows_its_rows_after_a_scrolled_motherboard(Language language)
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig(language, 300);
            var ids = Flatten(rig.Page.Tree.Nodes).Select(n => (n.Tag as PartsNode)?.Id).OfType<string>().Where(id => id != "board").ToList();
            Assert.True(ids.Count >= 10, "the tree has too few parts to tour: " + string.Join(",", ids));
            foreach (var id in ids)
            {
                ScrollBoard(rig);
                Select(rig, id);
                AssertPaneHasItsRows(rig, id);
            }

            Select(rig, "board");
            AssertPaneHasItsRows(rig, "board last");
        });
    }
}
