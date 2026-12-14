using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Gui.Tests;

/// <summary>
/// "PC configuration": the static details of a part are read when it is selected. The read of the part selected first can finish after the
/// user has moved on to another part; its result must not change what the new part's pane shows.
/// </summary>
public class HardwareDetailRaceTests
{
    private sealed class Rig : IDisposable
    {
        private readonly IDisposable _locale;
        private readonly PcMieruServices _services;
        private readonly SnapshotPump _pump;
        private readonly ThemeService _theme = new(ThemeMode.Light);
        private readonly Form _form;
        private readonly StaticPartsSession _inner = FakeStaticParts.CreateSession();

        /// <summary>The read of the CPU waits here (a slow disk or driver); every other category answers at once.</summary>
        public ManualResetEventSlim CpuGate { get; } = new(false);

        public Rig()
        {
            _locale = Harness.Locale(Language.En);
            _services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            _pump = new SnapshotPump(_services);
            var context = new GuiContext(_services, _pump, _theme, new GuiSettings())
            {
                HardwareView = new("os", null, [], 0, 0),
                StaticPartsSessionFactory = () => new StaticPartsSession(() => default, (category, _) =>
                {
                    if (category == HardwareCategory.Cpu)
                    {
                        Assert.True(CpuGate.Wait(30_000), "the CPU read was never released");
                    }

                    return _inner.GetAsync(category).GetAwaiter().GetResult();
                }),
            };
            _form = new Form
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-24000, -24000),
                Size = new Size(1000, 600),
                ShowInTaskbar = false,
            };
            Page = new HardwarePage(context) { Dock = DockStyle.Fill };
            _form.Controls.Add(Page);
            _theme.Apply(_form);
            _form.Show();
            Assert.NotEqual(nint.Zero, Page.Tree.Handle);
            Page.OnActivated();
            Assert.True(Ui.PumpUntil(() => Page.IsReady));
        }

        public HardwarePage Page { get; }

        public void Select(string id)
        {
            Page.Tree.SelectedNode = Flatten(Page.Tree.Nodes).First(n => n.Tag is PartsNode node && node.Id == id);
            Assert.True(Ui.PumpUntil(() => Page.Tree.SelectedNode is { Tag: PartsNode selected } && selected.Id == id, 2_000));
        }

        public string Selected => (Page.Tree.SelectedNode?.Tag as PartsNode)?.Id ?? "(none)";

        public bool HasDetails(string id) => PartsModel.Find(Page.Nodes, id)!.StaticFields.Count > 0;

        /// <summary>What the detail pane shows now: every line as text.</summary>
        public string[] Pane() =>
            Enumerable.Range(0, Page.LineCount).Select(i => Page.RowAt(i) is { } r ? r.Label + "=" + r.Text : "--").ToArray();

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

        public void Dispose()
        {
            CpuGate.Set();
            Page.Dispose();
            _form.Dispose();
            _pump.Dispose();
            _services.Dispose();
            _theme.Dispose();
            _locale.Dispose();
        }
    }

    /// <summary>
    /// A (the CPU) is selected and its read is slow; B (the board) is selected and shown with its own details; then A's read finishes.
    /// B's pane, B's selection and what the tree shows for B stay as they were.
    /// </summary>
    [Fact]
    public void A_slow_read_of_the_part_selected_first_does_not_change_the_pane_of_the_part_selected_after()
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig();
            rig.Select("cpu");
            rig.Select("board");
            Assert.True(Ui.PumpUntil(() => rig.HasDetails("board")), "the board's own details never arrived");
            Assert.False(rig.HasDetails("cpu"));
            var before = rig.Pane();
            Assert.Equal("board", rig.Selected);
            rig.Page.Grid.SelectRow(2, scroll: false);
            var row = rig.Page.Grid.SelectedRow;
            Assert.Equal(2, row);

            rig.CpuGate.Set();
            Assert.True(Ui.PumpUntil(() => rig.HasDetails("cpu")), "the CPU read never finished");
            Ui.PumpUntil(() => false, 300);

            Assert.Equal("board", rig.Selected);
            Assert.Equal(before, rig.Pane());
            Assert.Equal(row, rig.Page.Grid.SelectedRow);
        });
    }

    /// <summary>The same, when B has not finished either: B's pane must still be B's own rows (without details yet) after A is done.</summary>
    [Fact]
    public void The_pane_of_the_part_selected_after_stays_its_own_when_the_first_read_finishes_before_its_details()
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig();
            rig.Select("cpu");
            rig.Select("os");
            var before = rig.Pane();

            rig.CpuGate.Set();
            Assert.True(Ui.PumpUntil(() => rig.HasDetails("cpu")), "the CPU read never finished");
            Ui.PumpUntil(() => false, 300);

            Assert.Equal("os", rig.Selected);
            Assert.Equal(before, rig.Pane());
        });
    }
}
