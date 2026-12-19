namespace PcMieru.Gui;

/// <summary>
/// How wide a tree has to be for every one of its labels (also the ones under a closed node) to show whole: the layout of the page sizes the pane by
/// it and the smoke run asks the same question, so the two cannot disagree. A label starts after one indent per level plus the expander's, and
/// ends with a little air; the tree draws no pictures.
/// </summary>
internal static class TreeFit
{
    private const TextFormatFlags OneLine = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    /// <summary>The width of the widest label with what is in front of it and behind it, at the tree's current font and scale; 0 for an empty tree.</summary>
    public static int NeededWidth(TreeView tree)
    {
        var indent = Math.Max(tree.Indent, 1);
        var air = tree.LogicalToDeviceUnits(12);
        var needed = 0;
        Walk(tree.Nodes, 1);
        return needed;

        void Walk(TreeNodeCollection nodes, int depth)
        {
            foreach (TreeNode node in nodes)
            {
                var text = TextRenderer.MeasureText(node.Text, node.NodeFont ?? tree.Font, new Size(int.MaxValue, int.MaxValue), OneLine).Width;
                needed = Math.Max(needed, (depth * indent) + text + air);
                Walk(node.Nodes, depth + 1);
            }
        }
    }

    /// <summary>The first label that is wider than the tree's own width (its scroll bar is not counted: a bar means a cut-off label), or null.</summary>
    public static string? FirstCut(TreeView tree)
    {
        var room = tree.ClientSize.Width;
        var indent = Math.Max(tree.Indent, 1);
        var air = tree.LogicalToDeviceUnits(12);
        return Find(tree.Nodes, 1);

        string? Find(TreeNodeCollection nodes, int depth)
        {
            foreach (TreeNode node in nodes)
            {
                var text = TextRenderer.MeasureText(node.Text, node.NodeFont ?? tree.Font, new Size(int.MaxValue, int.MaxValue), OneLine).Width;
                if ((depth * indent) + text + air > room)
                {
                    return node.Text;
                }

                if (Find(node.Nodes, depth + 1) is { } inner)
                {
                    return inner;
                }
            }

            return null;
        }
    }
}
