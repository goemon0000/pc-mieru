using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

public class ThemeAndPagesTests
{
    [Fact]
    public void System_mode_follows_the_windows_setting_and_an_explicit_mode_ignores_it()
    {
        var systemDark = true;
        using var theme = new ThemeService(ThemeMode.System, () => systemDark);
        Assert.True(theme.IsDark);
        systemDark = false;
        Assert.False(theme.IsDark);
        theme.Mode = ThemeMode.Dark;
        systemDark = false;
        Assert.True(theme.IsDark);
    }

    [Fact]
    public void Changing_the_mode_raises_Changed_once_and_setting_the_same_mode_does_not()
    {
        using var theme = new ThemeService(ThemeMode.Light, () => false);
        var raised = 0;
        theme.Changed += () => raised++;
        theme.Mode = ThemeMode.Dark;
        theme.Mode = ThemeMode.Dark;
        Assert.Equal(1, raised);
    }

    [Fact]
    public void The_two_palettes_differ_and_text_stays_readable_on_its_background()
    {
        using var light = new ThemeService(ThemeMode.Light);
        using var dark = new ThemeService(ThemeMode.Dark);
        Assert.NotEqual(light.Palette, dark.Palette);
        foreach (var palette in new[] { light.Palette, dark.Palette })
        {
            Assert.True(Math.Abs(palette.Window.GetBrightness() - palette.Text.GetBrightness()) > 0.5f);
            Assert.True(Math.Abs(palette.Surface.GetBrightness() - palette.Text.GetBrightness()) > 0.5f);
            Assert.True(Math.Abs(palette.Selection.GetBrightness() - palette.SelectionText.GetBrightness()) > 0.3f);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_disabled_toggle_keeps_its_chosen_side_readable_and_every_other_disabled_label_stays_dim(bool dark)
    {
        using var theme = new ThemeService(dark ? ThemeMode.Dark : ThemeMode.Light);
        var palette = theme.Palette;
        using var chosen = new ToggleButton { Checked = true, Enabled = false };
        using var other = new ToggleButton { Enabled = false };
        using var plain = new Button { Enabled = false };

        // The chosen side is drawn on the selection's colour in the selection's own text colour: readable, as it is while the toggle is enabled.
        var chosenText = ThemeService.DisabledTextColor(chosen, palette);
        Assert.Equal(palette.SelectionText, chosenText);
        Assert.True(BuildCodeUiTests.ContrastRatio(chosenText, palette.Selection) >= 4.5, BuildCodeUiTests.ContrastRatio(chosenText, palette.Selection).ToString("F2", System.Globalization.CultureInfo.InvariantCulture));

        // The side that is not chosen and any other button keep the dim disabled colour.
        Assert.Equal(palette.TextDisabled, ThemeService.DisabledTextColor(other, palette));
        Assert.Equal(palette.TextDisabled, ThemeService.DisabledTextColor(plain, palette));

        // A test that nothing can fail proves nothing: the dim grey on the selection's background was under the line in both themes.
        Assert.True(BuildCodeUiTests.ContrastRatio(palette.TextDisabled, palette.Selection) < 4.5);
    }

    [Theory]
    [InlineData(false, "PCミエルを開いた日に 1 回記録する", 9f)]
    [InlineData(true, "PCミエルを開いた日に 1 回記録する", 9f)]
    [InlineData(true, "PCミエルを開いた日に 1 回記録する", 12f)]
    [InlineData(false, "Hide my serial numbers", 9f)]
    [InlineData(true, "Hide my serial numbers", 9f)]
    [InlineData(true, "Hide my serial numbers", 16f)]
    public void The_words_of_a_disabled_check_box_can_be_read_and_stay_where_they_are_when_it_is_enabled(bool dark, string text, float points)
    {
        using var theme = new ThemeService(dark ? ThemeMode.Dark : ThemeMode.Light);
        using var font = new Font("Yu Gothic UI", points);
        using var page = new UserControl { Size = new Size(500, 60), Font = font };
        var check = new CheckBox { AutoSize = true, Text = text, Location = new Point(5, 5) };
        page.Controls.Add(check);
        theme.Apply(page);
        page.CreateControl();

        var (enabledAt, _) = WordsOf(check);
        check.Enabled = false;
        var (disabledAt, contrast) = WordsOf(check);

        // Windows makes its own grey from the background: on the dark window that is almost the background itself.
        Assert.True(contrast >= 4.0, contrast.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ":1");
        Assert.True(
            Math.Abs(enabledAt.Left - disabledAt.Left) <= 1 && Math.Abs(enabledAt.Right - disabledAt.Right) <= 1 && Math.Abs(enabledAt.Top - disabledAt.Top) <= 1 && Math.Abs(enabledAt.Bottom - disabledAt.Bottom) <= 1,
            $"enabled {enabledAt}, disabled {disabledAt}");
    }

    [Theory]
    [InlineData(false, "10 分", 9f)]
    [InlineData(true, "10 分", 9f)]
    [InlineData(true, "10 minutes", 9f)]
    [InlineData(true, "10 minutes", 12f)]
    [InlineData(true, "10 分", 16f)]
    public void The_chosen_item_of_a_disabled_drop_down_can_be_read_and_stays_where_it_is_when_it_is_enabled(bool dark, string text, float points)
    {
        using var theme = new ThemeService(dark ? ThemeMode.Dark : ThemeMode.Light);

        // A native drop-down paints its chosen item only in a window that is shown: far outside every screen, never activated.
        using var font = new Font("Yu Gothic UI", points);
        using var window = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000), ClientSize = new Size(300, 60), Font = font };
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Location = new Point(5, 5) };
        var other = new Button { Location = new Point(220, 5), Width = 60 };
        combo.Items.Add(text);
        combo.SelectedIndex = 0;
        window.Controls.Add(other);
        window.Controls.Add(combo);
        theme.Apply(window);
        window.Show();
        window.ActiveControl = other;

        var (enabledAt, enabled) = ChosenItemOf(window, combo);
        combo.Enabled = false;
        var (disabledAt, disabled) = ChosenItemOf(window, combo);

        // WinForms makes a new native window for many changes of a property: the words must be painted in that one too.
        typeof(Control).GetMethod("RecreateHandle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(combo, null);
        var (_, recreated) = ChosenItemOf(window, combo);
        Assert.True(enabled >= 4.5 && disabled >= 4.0 && recreated >= 4.0, FormattableString.Invariant($"enabled {enabled:F2}:1, disabled {disabled:F2}:1, in a new native window {recreated:F2}:1"));
        Assert.True(
            Math.Abs(enabledAt.Left - disabledAt.Left) <= 1 && Math.Abs(enabledAt.Right - disabledAt.Right) <= 1 && Math.Abs(enabledAt.Top - disabledAt.Top) <= 1 && Math.Abs(enabledAt.Bottom - disabledAt.Bottom) <= 1,
            $"enabled {enabledAt}, disabled {disabledAt}");
    }

    /// <summary>Where a drop-down really painted its chosen item, and the strongest contrast of those pixels with the fill they stand on (the most common colour), away from the frame and the arrow.</summary>
    private static (Rectangle At, double Contrast) ChosenItemOf(Form window, ComboBox combo)
    {
        using var bitmap = new Bitmap(window.Width, window.Height);
        for (var take = 0; take < 3; take++)
        {
            Application.DoEvents();
            Thread.Sleep(120);
            combo.Invalidate(true);
            combo.Update();
            using var g = Graphics.FromImage(bitmap);
            var hdc = g.GetHdc();
            try
            {
                Assert.True(PrintWindow(window.Handle, hdc, 2));
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }

        var at = combo.PointToScreen(Point.Empty) - (Size)window.Location;
        var inside = Rectangle.FromLTRB(3, 3, combo.Width - 30, combo.Height - 3);
        var pixels = new List<(Point At, Color Color)>();
        for (var y = inside.Top; y < inside.Bottom; y++)
        {
            for (var x = inside.Left; x < inside.Right; x++)
            {
                pixels.Add((new Point(x, y), bitmap.GetPixel(at.X + x, at.Y + y)));
            }
        }

        var fill = pixels.GroupBy(p => p.Color).MaxBy(g => g.Count())!.Key;
        var words = pixels.Where(p => BuildCodeUiTests.ContrastRatio(p.Color, fill) > 1.2).ToList();
        Assert.True(words.Count > 0, "no words were painted at all");
        return (
            Rectangle.FromLTRB(words.Min(p => p.At.X), words.Min(p => p.At.Y), words.Max(p => p.At.X) + 1, words.Max(p => p.At.Y) + 1),
            words.Max(p => BuildCodeUiTests.ContrastRatio(p.Color, fill)));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    /// <summary>Where a check box really painted its words (everything right of the box that is not the background) and the strongest contrast among those pixels.</summary>
    private static (Rectangle At, double Contrast) WordsOf(CheckBox check)
    {
        using var bitmap = new Bitmap(check.Width, check.Height);
        check.DrawToBitmap(bitmap, new Rectangle(Point.Empty, check.Size));
        var (left, top, right, bottom, best) = (int.MaxValue, int.MaxValue, -1, -1, 1.0);
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = check.LogicalToDeviceUnits(13) + 1; x < bitmap.Width; x++)
            {
                var contrast = BuildCodeUiTests.ContrastRatio(bitmap.GetPixel(x, y), check.BackColor);
                best = Math.Max(best, contrast);
                if (contrast > 1.2)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        Assert.True(right >= 0, "no words were painted at all");
        return (Rectangle.FromLTRB(left, top, right + 1, bottom + 1), best);
    }

    [Fact]
    public void A_button_on_the_dark_window_has_an_outline_that_shows_against_the_window_and_against_the_button_itself()
    {
        // WCAG 2.1 1.4.11: the outline of a control needs 3:1 against what it sits on. The dark outline was (70,70,70): 1.7:1 on the window, so the 「回復する」 button of the start gate window
        // read as a dim rectangle with no edge. The number is in the failure text so that a change of the colour shows what it came to.
        using var dark = new ThemeService(ThemeMode.Dark);
        var palette = dark.Palette;
        var onWindow = BuildCodeUiTests.ContrastRatio(palette.ButtonBorder, palette.Window);
        var onItself = BuildCodeUiTests.ContrastRatio(palette.ButtonBorder, palette.Surface);
        Assert.True(onWindow >= 3.0, "outline on the window: " + onWindow.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ":1");
        Assert.True(onItself >= 3.0, "outline on the button's own fill: " + onItself.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ":1");

        // The theme really puts that colour on a button and on an unchosen toggle (a palette entry nobody reads would prove nothing).
        using var button = new Button();
        using var toggle = new ToggleButton();
        dark.Apply(button);
        dark.Apply(toggle);
        Assert.Equal(palette.ButtonBorder, button.FlatAppearance.BorderColor);
        Assert.Equal(palette.ButtonBorder, toggle.FlatAppearance.BorderColor);
        Assert.NotEqual(palette.Border, button.FlatAppearance.BorderColor);
    }

    [Fact]
    public void Switching_the_theme_repaints_panels_and_labels_instead_of_freezing_the_first_colour()
    {
        using var theme = new ThemeService(ThemeMode.Dark);
        using var page = new UserControl();
        var panel = new Panel();
        var label = new Label();
        panel.Controls.Add(label);
        page.Controls.Add(panel);

        theme.Apply(page);
        Assert.Equal(theme.Palette.Window, panel.BackColor);

        theme.Mode = ThemeMode.Light;
        theme.Apply(page);
        Assert.Equal(theme.Palette.Window, page.BackColor);
        Assert.Equal(theme.Palette.Window, panel.BackColor);
        Assert.Equal(theme.Palette.Window, label.BackColor);
        Assert.Equal(theme.Palette.Text, label.ForeColor);
        Assert.Empty(SmokeTheme.Mismatches(page, theme.Palette));
    }

    [Fact]
    public void Page_ids_are_unique_lowercase_words_and_each_has_a_navigation_text_in_both_languages()
    {
        Strings.Register(GuiStrings.All);
        var ids = PageCatalog.All.Select(p => p.Id).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Matches("^[a-z]+$", id));
        foreach (var entry in PageCatalog.All)
        {
            Assert.StartsWith("gui.nav.", entry.TitleKey, StringComparison.Ordinal);
            Assert.False(Strings.Get(entry.TitleKey, Language.Ja).StartsWith('['));
            Assert.False(Strings.Get(entry.TitleKey, Language.En).StartsWith('['));
        }
    }

    [Fact]
    public void Every_page_class_is_in_the_catalog_and_builds_without_a_window()
    {
        using var _ = Harness.Locale();
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        using var pump = new SnapshotPump(services);
        using var theme = new ThemeService(ThemeMode.Light);
        var context = new GuiContext(services, pump, theme, new GuiSettings());

        var built = new List<PageBase>();
        try
        {
            foreach (var entry in PageCatalog.All)
            {
                var page = entry.Create(context);
                built.Add(page);
                Assert.Equal(entry.Id, page.Id);
                Assert.Equal(entry.TitleKey, page.TitleKey);
                Assert.Equal(Strings.Get(entry.TitleKey), page.Title);
                page.ApplyLanguage();
            }

            var declared = typeof(PageBase).Assembly.GetTypes()
                .Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(PageBase)))
                .OrderBy(t => t.Name, StringComparer.Ordinal)
                .ToArray();
            var inCatalog = built.Select(p => p.GetType()).OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();
            Assert.Equal(declared, inCatalog);
        }
        finally
        {
            foreach (var page in built)
            {
                page.Dispose();
            }
        }
    }

    [Fact]
    public void Returning_to_processes_and_parts_recreates_the_pages_and_restores_the_view()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var context = new GuiContext(services, pump, theme, new GuiSettings());
            using var form = new MainForm(context);
            form.Show();

            Assert.True(form.ShowPage("processes"));
            var processes = Assert.IsType<ProcessesPage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => processes.VisibleRowCount > 0));
            var selected = Enumerable.Range(0, processes.Model.Count)
                .Select(i => processes.Model[i].Process).First(p => p is not null)!;
            processes.FilterBox.Text = selected.Name;
            processes.List.SelectRow(processes.Model.IndexOf(selected.Key));
            processes.SetDetailShown(false);
            Assert.Equal(selected.Key, processes.SelectedKey);

            Assert.True(form.ShowPage("hardware"));
            Assert.True(processes.IsDisposed);
            Assert.Null(form.PageById("processes"));
            var parts = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => parts.Loaded));
            var node = parts.Tree.Nodes[1];
            parts.Tree.SelectedNode = node;
            var partId = Assert.IsType<PartsNode>(node.Tag).Id;
            parts.Grid.SelectRow(0);

            Assert.True(form.ShowPage("overview"));
            Assert.True(parts.IsDisposed);
            Assert.Null(form.PageById("hardware"));
            context.SetTheme(ThemeMode.Dark);
            context.SetLanguage(Language.Ja);
            Assert.True(form.ShowPage("processes"));
            var freshProcesses = Assert.IsType<ProcessesPage>(form.CurrentPage);
            Assert.NotSame(processes, freshProcesses);
            Assert.Equal(Strings.Get("gui.nav.processes", Language.Ja), freshProcesses.Title);
            Assert.Equal(selected.Name, freshProcesses.FilterBox.Text);
            Assert.Equal(selected.Key, freshProcesses.SelectedKey);
            Assert.False(context.Settings.GetBool("proc.detail", true));

            Assert.True(form.ShowPage("hardware"));
            var freshParts = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.NotSame(parts, freshParts);
            Assert.True(Ui.PumpUntil(() => freshParts.Loaded));
            Assert.Equal(partId, Assert.IsType<PartsNode>(freshParts.Tree.SelectedNode?.Tag).Id);
            Assert.Equal(0, freshParts.Grid.SelectedRow);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_process_that_exits_during_navigation_stays_selected_as_gone(bool empty)
    {
        var snapshot = await Harness.FakeSnapshotAsync();
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            var source = new NavigationSamples(snapshot);
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, registry =>
            {
                registry.Set<ISnapshotSource>(source);
                registry.Set(new SamplerLoop(source, registry.Get<ISamplerControl>()));
            });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var context = new GuiContext(services, pump, theme, new GuiSettings { Paused = true });
            using var form = new MainForm(context);
            form.Show();
            Assert.True(form.ShowPage("processes"));
            var page = Assert.IsType<ProcessesPage>(form.CurrentPage);
            var firstSample = pump.TickAsync();
            Assert.True(Ui.PumpUntil(() => firstSample.IsCompletedSuccessfully));
            var selected = Enumerable.Range(0, page.Model.Count)
                .Select(i => page.Model[i].Process).First(p => p is not null)!;
            page.List.SelectRow(page.Model.IndexOf(selected.Key));
            Assert.Equal(selected.Key, page.SelectedKey);
            Assert.True(page.Pane.ShowsProcess);

            Assert.True(form.ShowPage("overview"));
            Assert.True(page.IsDisposed);
            source.Current = snapshot with
            {
                Processes = empty ? [] : snapshot.Processes.Where(p => p.Key != selected.Key).ToArray(),
            };
            var nextSample = pump.TickAsync();
            Assert.True(Ui.PumpUntil(() => nextSample.IsCompletedSuccessfully));
            Assert.Same(source.Current, pump.Latest);

            Assert.True(form.ShowPage("processes"));
            var recreated = Assert.IsType<ProcessesPage>(form.CurrentPage);
            Assert.NotSame(page, recreated);
            Assert.Equal(selected.Key, recreated.SelectedKey);
            Assert.Equal(-1, recreated.List.SelectedRow);
            Assert.False(recreated.Pane.ShowsProcess);
            Assert.Equal(selected.Name, Assert.Single(recreated.Pane.Controls.Find("detailTitle", true)).Text);
            var message = Assert.Single(recreated.Pane.Controls.Find("detailEmpty", true));
            Assert.True(message.Visible);
            Assert.Equal(Strings.Get("gui.proc.detail.gone"), message.Text);
        });
    }

    private sealed class NavigationSamples(Snapshot initial) : ISnapshotSource, IFakeImplementation
    {
        public Snapshot Current { get; set; } = initial;

        public Task<Snapshot> SampleAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public void ResetBaseline()
        {
        }

        public void Dispose()
        {
        }
    }
}
