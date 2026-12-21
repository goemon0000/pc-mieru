namespace PcMieru.Gui.Tests;

public sealed class TranslatedLayoutTests
{
    [Trait("Category", "RealMachine")]
    [Fact]
    public void Default_process_columns_fit_at_100_percent_in_every_provided_language()
    {
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            foreach (var language in Strings.ProvidedLanguages)
            {
                using var rig = new QpsRig(language, ThemeMode.Light, 100);
                Assert.Equal(language, Strings.Current);
                Assert.Equal(96, rig.Form.DeviceDpi);
                var page = Assert.IsType<ProcessesPage>(Show(rig, "processes"));
                var list = page.List;
                Assert.True(page.VisibleRowCount > 0);
                Assert.Contains(ProcessColumn.State, page.VisibleColumns);
                QpsRig.Paint(rig.Form);
                var width = list.Columns.Cast<ColumnHeader>().Sum(c => c.Width);
                // SmokeClip flags a stale bar only. A real overflow is also a defect at the initial size.
                Assert.True(width <= list.ColumnRoom(), $"{language}: {width}px in {list.ColumnRoom()}px");
                Assert.DoesNotContain(SmokeClip.ClippedList(page), f => f.Part == "GridView:processList" &&
                    f.Kind is ClipKind.HorizontalScrollBar or ClipKind.HeaderWide);
            }
        }));
    }

    [Trait("Category", "RealMachine")]
    [Theory]
    [InlineData(100, "overview", "overviewTopTitle")]
    [InlineData(150, "overview", "overviewTopTitle")]
    [InlineData(100, "processes", "detailEmpty")]
    [InlineData(150, "processes", "detailEmpty")]
    public void Russian_labels_have_room_for_whole_words(int scale, string screen, string name)
    {
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            using var rig = new QpsRig(Language.Ru, ThemeMode.Light, scale);
            Assert.Equal(Language.Ru, Strings.Current);
            CheckWords(Show(rig, screen), name);
            // Reopen at minimum size too: the Processes page is rebuilt when revisited.
            Show(rig, "settings");
            rig.Shrink();
            CheckWords(Show(rig, screen), name);
        }));
    }

    private static PageBase Show(QpsRig rig, string screen)
    {
        Assert.True(rig.Form.ShowPage(screen));
        var page = Assert.IsAssignableFrom<PageBase>(rig.Form.CurrentPage);
        Assert.True(Ui.PumpUntil(() => page.IsReady, 15_000));
        Ui.Settle(() => page.Size.ToString());
        return page;
    }

    private static void CheckWords(PageBase page, string name)
    {
        var label = Assert.IsAssignableFrom<Label>(Assert.Single(page.Controls.Find(name, true)));
        Assert.True(label.Visible);
        Assert.NotEmpty(label.Text);
        Assert.True(page.RectangleToScreen(page.ClientRectangle).Contains(label.RectangleToScreen(label.ClientRectangle)));
        var room = label.ClientSize.Width - label.Padding.Horizontal;
        foreach (var word in label.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var width = TextRenderer.MeasureText(word, label.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
            Assert.True(width <= room, $"{label.Name}: {word} needs {width}px in {room}px");
        }
    }
}
