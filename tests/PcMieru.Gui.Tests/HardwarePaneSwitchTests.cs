using System.Globalization;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The detail list of the "PC configuration" page after the selection moves from a long list (the motherboard, scrolled) to a short one (a drive,
/// a volume): the native list keeps the place it was scrolled to when its row count changes, so the new rows sat above the top of the window and
/// the pane showed only its column headers. The page is shown (off screen, low enough that the motherboard list needs a scroll bar): the native
/// layout is only there for a window that has been shown.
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
            _form.Show();
            Assert.NotEqual(nint.Zero, Page.Tree.Handle); // AfterSelect requires a native tree handle.
            Page.OnActivated();
            Assert.True(Ui.PumpUntil(() => Page.IsReady));
            Settle();
            Page.Grid.EnsureVisible(0);
            RestTop = Page.Grid.RowRect(0)?.Top ?? -1;
            Assert.True(RestTop > 0, "no first row: " + Facts);
        }

        public Form Host => _form;

        public PcMieruServices Services { get; }

        public SnapshotPump Pump { get; }

        public GuiContext Context { get; }

        public HardwarePage Page { get; }

        /// <summary>Where the first row sits when the list is not scrolled.</summary>
        public int RestTop { get; }

        public void Settle() => Ui.Settle(() => Facts);

        public string Facts => $"selected {(Page.Tree.SelectedNode?.Tag as PartsNode)?.Id}, {Page.LineCount} lines, top row {Page.Grid.TopRow}, fit {Page.Grid.RowsThatFit(Page.Grid.Height)}, first row at {Page.Grid.RowRect(0)?.Top} px";

        public void Dispose()
        {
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

    /// <summary>What a person sees of the pane after a switch: rows, all of them with their words, the first one under the header and on show.</summary>
    private static void AssertPaneHasItsRows(Rig rig, string step)
    {
        var page = rig.Page;
        var grid = page.Grid;
        var where = $"{step}: {rig.Facts}";
        Assert.True(page.LineCount > 0, "no lines " + where);
        Assert.Equal(page.LineCount, grid.VirtualListSize);
        for (var i = 0; i < page.LineCount; i++)
        {
            var first = grid.Cells!(i, 0);
            Assert.False(string.IsNullOrWhiteSpace(first.Text), $"line {i} has no label {where}");
            if (page.RowAt(i) is not null)
            {
                Assert.False(string.IsNullOrEmpty(grid.Cells!(i, 1).Text), $"line {i} has no value {where}");
            }
        }

        // A part just selected starts at its first row (the place of the list before it is not kept).
        Assert.Equal(0, grid.TopRow);

        // The list shows its rows: the row on top is whole under the header, and no row above it is out of sight when every row fits.
        Assert.True(grid.TopRow < page.LineCount, "the list is scrolled past its last row " + where);
        Assert.True(grid.IsRowVisible(grid.TopRow), "the top row is not on show " + where);
        var fit = grid.RowsThatFit(grid.Height);
        if (page.LineCount <= fit)
        {
            Assert.Equal(0, grid.TopRow);
        }

        if (grid.TopRow == 0)
        {
            Assert.True(grid.RowRect(0) is { } rect && Math.Abs(rect.Top - rig.RestTop) <= 2, $"the first row is not under the header (at rest {rig.RestTop} px) {where}");
        }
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
            Select(rig, "board");
            AssertPaneHasItsRows(rig, "board");

            // The expert block is open, so the list is long: scroll it down by hand, as the wheel would.
            Assert.True(page.LineCount > page.Grid.RowsThatFit(page.Grid.Height), "the motherboard list does not need scrolling: " + rig.Facts);
            page.Grid.EnsureVisible(page.LineCount - 1);
            rig.Settle();
            Assert.True(page.Grid.TopRow > 0, "the list did not scroll: " + rig.Facts);

            Select(rig, "storage.0");
            AssertPaneHasItsRows(rig, "storage drive");

            Select(rig, "board");
            page.Grid.EnsureVisible(page.LineCount - 1);
            rig.Settle();
            Assert.True(page.Grid.TopRow > 0, "the list did not scroll again: " + rig.Facts);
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

    /// <summary>Scrolls the (long) motherboard list down, as the wheel would, and checks that it did scroll.</summary>
    private static void ScrollBoard(Rig rig)
    {
        Select(rig, "board");
        Assert.True(rig.Page.LineCount > rig.Page.Grid.RowsThatFit(rig.Page.Grid.Height), "the motherboard list does not need scrolling: " + rig.Facts);
        rig.Page.Grid.EnsureVisible(rig.Page.LineCount - 1);
        rig.Settle();
        Assert.True(rig.Page.Grid.TopRow > 0, "the list did not scroll: " + rig.Facts);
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
