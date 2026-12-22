namespace PcMieru.Gui.Tests;

/// <summary>
/// The scroll bars are native: BackColor does not reach them, so in the dark theme they stayed white next to dark text
/// boxes. The pixels of the bar itself are read, because the colours of the control say nothing about it.
/// </summary>
public class DarkScrollBarTests
{
    public static TheoryData<string, bool> Cases => new()
    {
        { "text", false }, { "text", true },
        { "list", false }, { "list", true },
        { "panel", false }, { "panel", true },
        { "page", false }, { "page", true },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_scroll_bar_follows_the_theme_whether_or_not_the_window_existed_first(string kind, bool handleFirst)
    {
        using var control = Create(kind);
        using var theme = new ThemeService(ThemeMode.Dark);
        if (handleFirst)
        {
            control.CreateControl();
        }

        theme.Apply(control);
        control.CreateControl();
        AssertBar(control, dark: true);

        theme.Mode = ThemeMode.Light;
        theme.Apply(control);
        AssertBar(control, dark: false);
    }

    [Fact]
    public void A_text_box_whose_bars_change_later_keeps_the_dark_ones()
    {
        // The report preview does this when it switches between text and JSON: Windows makes a new handle.
        using var box = (TextBox)Create("text");
        box.CreateControl();
        using var theme = new ThemeService(ThemeMode.Dark);
        theme.Apply(box);
        var before = box.Handle;
        box.ScrollBars = ScrollBars.Both;

        Assert.NotEqual(before, box.Handle);
        AssertBar(box, dark: true);
    }

    private static Control Create(string kind)
    {
        var size = new Size(200, 160);
        switch (kind)
        {
            case "text":
                return new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Size = size, Text = string.Join("\r\n", Enumerable.Range(0, 60)) };
            case "list":
                var list = new ListBox { Size = size, IntegralHeight = false };
                list.Items.AddRange([.. Enumerable.Range(0, 60).Cast<object>()]);
                return list;
            default:
                ScrollableControl host = kind == "page" ? new UserControl() : new Panel();
                host.Size = size;
                host.AutoScroll = true;
                host.Controls.Add(new Label { AutoSize = false, Size = new Size(20, 900) });
                return host;
        }
    }

    private static void AssertBar(Control control, bool dark)
    {
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        var bar = SystemInformation.VerticalScrollBarWidth;
        var total = 0f;
        var count = 0;
        var undrawn = 0;
        for (var x = control.Width - bar + 3; x < control.Width - 3; x++)
        {
            for (var y = 30; y < control.Height - 30; y++)
            {
                var pixel = bitmap.GetPixel(x, y);
                total += pixel.GetBrightness();
                count++;
                undrawn += pixel.A == 0 ? 1 : 0;
            }
        }

        var mean = total / count;
        // A bar that was not drawn at all reads as black: that must not pass for a dark one.
        Assert.True(undrawn == 0, $"{undrawn} of {count} pixels of the scroll bar were not drawn");
        Assert.True(dark ? mean < 0.5f : mean > 0.5f, $"mean brightness of the scroll bar: {mean:F2}");
    }
}
