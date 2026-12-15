using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The status bar of the window (0.8.2): the interval at which the display is read again is set on the settings page only, the pause button stays, and "update" / "refresh" (更新) is left to updating the app.
/// The owner could not tell what the seconds box at the bottom right was for; it set the same value as "update interval" on the settings page.
/// </summary>
public class FooterIntervalTests
{
    private static (GuiContext Context, MainForm Form, SnapshotPump Pump, IDisposable Cleanup) Build(bool paused = false)
    {
        var locale = Harness.Locale();
        var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        var pump = new SnapshotPump(services);
        var theme = new ThemeService(ThemeMode.Light);
        var context = new GuiContext(services, pump, theme, new GuiSettings { Paused = paused });
        var form = new MainForm(context);
        form.Show();
        return (context, form, pump, new Cleanup(form, theme, pump, services, locale));
    }

    private sealed class Cleanup(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items)
            {
                item.Dispose();
            }
        }
    }

    [Fact]
    public void No_part_of_the_window_but_the_settings_page_sets_the_interval()
    {
        Ui.Run(_ =>
        {
            var (context, form, _, cleanup) = Build();
            using (cleanup)
            {
                Assert.Empty(form.StatusBar.Controls.Find("intervalCombo", true));
                foreach (var language in new[] { Language.Ja, Language.En })
                {
                    context.SetLanguage(language);
                    foreach (var entry in PageCatalog.All)
                    {
                        Assert.True(form.ShowPage(entry.Id), entry.Id);
                        Assert.Empty(FooterRules.IntervalControlsOutsideSettings(form));
                    }
                }

                // The settings page keeps the one box, and it still reaches the sampler.
                Assert.True(form.ShowPage("settings"));
                var settings = Assert.IsType<SettingsPage>(form.CurrentPage);
                var other = settings.IntervalBox.Items.Count - 1 == settings.IntervalBox.SelectedIndex ? 0 : settings.IntervalBox.Items.Count - 1;
                settings.IntervalBox.SelectedIndex = other;
                Assert.Equal(GuiSettings.IntervalChoices[other], context.Pump.IntervalMs);
                Assert.Empty(FooterRules.IntervalControlsOutsideSettings(form));
            }
        });
    }

    [Fact]
    public void The_rule_finds_an_interval_box_put_back_in_the_status_bar_or_on_a_page()
    {
        // A check that finds nothing in a window that is right says nothing: it has to find the thing it looks for.
        Ui.Run(_ =>
        {
            var (_, form, _, cleanup) = Build();
            using (cleanup)
            {
                Assert.True(form.ShowPage("settings"));
                Assert.Empty(FooterRules.IntervalControlsOutsideSettings(form));
                using var inBar = new ComboBox { Name = "someBox" };
                form.StatusBar.Controls.Add(inBar);
                Assert.Contains("ComboBox:someBox", FooterRules.IntervalControlsOutsideSettings(form));
                form.StatusBar.Controls.Remove(inBar);

                using var onPage = new ComboBox { Name = "anything" };
                onPage.Items.AddRange([.. GuiSettings.IntervalChoices.Select(ms => (object)Strings.Get("gui.interval." + ms))]);
                form.CurrentPage!.Controls.Add(onPage);
                Assert.Contains("ComboBox:anything", FooterRules.IntervalControlsOutsideSettings(form));
                form.CurrentPage.Controls.Remove(onPage);

                using var named = new NumericUpDown { Name = "intervalSpin" };
                form.CurrentPage.Controls.Add(named);
                Assert.Contains("NumericUpDown:intervalSpin", FooterRules.IntervalControlsOutsideSettings(form));
                form.CurrentPage.Controls.Remove(named);
            }
        });
    }

    [Theory]
    [InlineData(Language.Ja, false, "表示 ")]
    [InlineData(Language.Ja, true, "表示を一時停止中")]
    [InlineData(Language.En, false, "Shown ")]
    [InlineData(Language.En, true, "Display paused")]
    public void The_status_bar_never_says_update_or_refresh_for_the_display(Language language, bool paused, string expectedStart)
    {
        Ui.Run(_ =>
        {
            var (context, form, pump, cleanup) = Build();
            using (cleanup)
            {
                context.SetLanguage(language);
                var sample = pump.TickAsync();
                Assert.True(Ui.PumpUntil(() => sample.IsCompletedSuccessfully));
                context.SetPaused(paused);
                var texts = form.FooterTexts();
                // It looked at something: the time (or the pause) is there, and so are the pause button's own texts.
                Assert.StartsWith(expectedStart, texts[0], StringComparison.Ordinal);
                Assert.All(texts.Take(4), static text => Assert.NotEmpty(text));
                Assert.Empty(FooterRules.UpdateWordsInFooter(form));
                Assert.Equal(Strings.Get(paused ? "gui.pause.resume" : "gui.pause.pause"), texts[1]);
            }
        });
    }

    [Fact]
    public void The_rule_finds_an_update_word_put_back_in_a_status_bar_text()
    {
        Ui.Run(_ =>
        {
            var (context, form, _, cleanup) = Build();
            using (cleanup)
            {
                var pause = Assert.Single(form.StatusBar.Controls.Find("pauseButton", true));
                foreach (var (language, bad) in new[] { (Language.Ja, "更新を一時停止"), (Language.En, "Pause updates"), (Language.En, "Refresh now") })
                {
                    context.SetLanguage(language);
                    pause.Text = bad;
                    Assert.Equal([bad], FooterRules.UpdateWordsInFooter(form));
                }

                pause.Text = "Pause display";
                Assert.Empty(FooterRules.UpdateWordsInFooter(form));
            }
        });
    }

    [Fact]
    public void The_footer_texts_in_both_languages_are_the_chosen_words()
    {
        using var locale = Harness.Locale();
        Assert.Equal("表示を一時停止", Strings.Get("gui.pause.pause", Language.Ja));
        Assert.Equal("再開", Strings.Get("gui.pause.resume", Language.Ja));
        Assert.Equal("表示 16:44:18", Strings.Format("gui.status.updated", Fmt.Dict(("time", "16:44:18")), Language.Ja));
        Assert.Equal("Pause display", Strings.Get("gui.pause.pause", Language.En));
        Assert.Equal("Resume", Strings.Get("gui.pause.resume", Language.En));
        Assert.Equal("Shown 16:44:18", Strings.Format("gui.status.updated", Fmt.Dict(("time", "16:44:18")), Language.En));
        Assert.Equal("表示の更新間隔", Strings.Get("gui.interval.label", Language.Ja));
        Assert.Equal("Display refresh interval", Strings.Get("gui.interval.label", Language.En));
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void The_settings_page_says_what_the_interval_is_for(Language language)
    {
        Ui.Run(_ =>
        {
            var (context, form, _, cleanup) = Build();
            using (cleanup)
            {
                context.SetLanguage(language);
                Assert.True(form.ShowPage("settings"));
                var settings = Assert.IsType<SettingsPage>(form.CurrentPage);
                var hint = Assert.Single(settings.Controls.Find("settingsIntervalHint", true));
                Assert.Equal(Strings.Get("gui.interval.hint", language), hint.Text);
                Assert.True(hint.Visible);
                Assert.Single(settings.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<Label>(), l => l.Text == Strings.Get("gui.interval.label", language));
            }
        });
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void The_pause_button_fits_its_text_and_sits_inside_the_status_bar_at_the_smallest_window(Language language)
    {
        Ui.Run(_ =>
        {
            var (context, form, _, cleanup) = Build();
            using (cleanup)
            {
                context.SetLanguage(language);
                form.Size = form.MinimumSize;
                Ui.Settle(() => form.Size.ToString());
                var bar = form.StatusBar;
                var pause = Assert.Single(bar.Controls.Find("pauseButton", true));
                var controls = Assert.Single(bar.Controls.Find("statusControls", true));
                var updated = Assert.Single(bar.Controls.Find("updated", true));
                foreach (var paused in new[] { false, true })
                {
                    context.SetPaused(paused);
                    var width = TextRenderer.MeasureText(pause.Text, pause.Font).Width;
                    Assert.True(width + 8 <= pause.Width, $"{language} {pause.Text}: text {width} px in a button of {pause.Width}");
                    Assert.True(pause.Left >= 0 && pause.Right <= controls.ClientSize.Width, $"button {pause.Left}..{pause.Right} in {controls.ClientSize.Width}");
                    Assert.True(pause.Top >= 0 && pause.Bottom <= controls.ClientSize.Height, $"button {pause.Top}..{pause.Bottom} in {controls.ClientSize.Height}");
                    Assert.True(controls.Right <= bar.ClientSize.Width && updated.Right <= controls.Left, $"updated ends {updated.Right}, the controls start {controls.Left}");
                }
            }
        });
    }
}
