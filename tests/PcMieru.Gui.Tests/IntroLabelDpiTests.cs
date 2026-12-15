namespace PcMieru.Gui.Tests;

/// <summary>
/// The intro lines under the bars (the diagnosis page, the tabs of the check page) grow when their text wraps (<see cref="PageLayout.GrowToFit"/>), and never get shorter than a minimum that is
/// written in 96-dpi pixels. The minimum has to follow the DPI of the window: WinForms scales the label when the window moves to another monitor, and a minimum that stayed at the pixels of the
/// DPI it was made at would shrink it back (the text, drawn in the room of 34 pixels at 144 dpi, is cut off).
/// </summary>
public sealed class IntroLabelDpiTests
{
    private const int Dpi = 144;

    [Fact]
    public void Intro_lines_made_at_100_percent_keep_their_height_when_the_window_moves_to_150_percent()
    {
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            using var rig = new QpsRig(Language.En, ThemeMode.Light, 100);
            var intros = Intros(rig);
            Assert.All(intros, static i => Assert.Equal(96, i.Label.DeviceDpi));
            rig.MoveTo(150);
            foreach (var (label, logical) in intros)
            {
                // Not in the room of the 100-percent pixels (34 or 38), but in the room the window's DPI gives the same logical height.
                Assert.True(label.Height >= Scaled(logical), $"{label.Name} is {label.Height}px high in a window of {rig.Form.DeviceDpi} dpi, a line of {logical} logical pixels is {Scaled(logical)}px");
            }
        }));
    }

    [Fact]
    public void Intro_lines_made_at_150_percent_have_the_height_the_window_gives_them_not_more()
    {
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            using var rig = new QpsRig(Language.En, ThemeMode.Light, 150);
            var intros = Intros(rig);
            foreach (var (label, logical) in intros)
            {
                // What the fixed height was before the line could grow (34 and 38 at 100 percent are 51 and 57 at 150): a text that fits in it leaves it as it is.
                var wanted = Math.Max(Scaled(logical), label.GetPreferredSize(new Size(label.Width, 0)).Height);
                Assert.Equal(wanted, label.Height);
                Assert.True(label.Height >= Scaled(logical), label.Name);
            }

            // Only where the text fits in the fixed room on this machine's fonts (on a runner with taller fonts it wraps and the label has to be taller; the loop above has judged that).
            var diagnose = intros.Single(static i => i.Label.Name == "diagnoseIntro").Label;
            if (diagnose.GetPreferredSize(new Size(diagnose.Width, 0)).Height <= 51)
            {
                Assert.Equal(51, diagnose.Height);
            }
        }));
    }

    [Fact]
    public void The_minimum_is_in_logical_pixels_so_a_label_at_150_percent_is_not_shrunk_to_the_100_percent_value()
    {
        // The control for the two above: a label that has the minimum of 34 logical pixels and is on a form at 144 dpi is not made 34 pixels high.
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            using var rig = new QpsRig(Language.En, ThemeMode.Light, 150);
            using var label = new Label { Text = "x", AutoSize = false, Dock = DockStyle.Top, Height = Scaled(34) };
            rig.Form.Controls.Add(label);
            PageLayout.GrowToFit(label, 34);
            label.Text = "y";
            Assert.Equal(51, label.Height);
        }));
    }

    private static int Scaled(int logical) => (int)Math.Round(logical * Dpi / 96.0);

    /// <summary>The intro line of the diagnosis page (34 logical pixels) and the ones of the check tabs (38), after each of those screens has been shown once.</summary>
    private static List<(Label Label, int Logical)> Intros(QpsRig rig)
    {
        PseudoLocaleWalk.Visit(rig);
        var found = new List<(Label, int)>();
        Collect(rig.Form, found);
        Assert.Contains(found, static i => i.Item1.Name == "diagnoseIntro");
        Assert.True(found.Count >= 4, "only " + found.Count + " intro lines found: " + string.Join(", ", found.Select(static i => i.Item1.Name)));
        return found;
    }

    private static void Collect(Control root, List<(Label, int)> found)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Label label && label.Name.EndsWith("Intro", StringComparison.Ordinal))
            {
                found.Add((label, label.Name == "diagnoseIntro" ? 34 : 38));
            }

            Collect(child, found);
        }
    }
}
