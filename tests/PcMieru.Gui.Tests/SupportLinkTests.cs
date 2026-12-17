using System.Diagnostics;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The quiet "Support development (Ko-fi)" button under the version line of the settings page. It goes to one address only, opens it only when pressed
/// (never at start, never when a page is built or shown, never by a language or theme change), and sends nothing: a plain open in the default browser.
/// </summary>
public class SupportLinkTests
{
    private const string Expected = "https://ko-fi.com/kuroganeai";

    private static (GuiContext Context, MainForm Form, IDisposable Cleanup) Build()
    {
        var locale = Harness.Locale();
        var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        var pump = new SnapshotPump(services);
        var theme = new ThemeService(ThemeMode.Light);
        var context = new GuiContext(services, pump, theme, new GuiSettings());
        var form = new MainForm(context);
        form.Show();
        return (context, form, new Cleanup(form, theme, pump, services, locale));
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
    public void The_support_page_is_the_one_ko_fi_address()
    {
        Assert.Equal(Expected, GuiContext.SupportPageUrl);
    }

    [Fact]
    public void Both_languages_have_the_texts_of_the_button()
    {
        foreach (var key in new[] { "gui.settings.support", "gui.settings.support.tip" })
        {
            var entry = Assert.Single(GuiStrings.All, e => e.Key == key);
            Assert.False(string.IsNullOrWhiteSpace(entry.Ja), key + " ja");
            Assert.False(string.IsNullOrWhiteSpace(entry.En), key + " en");
        }

        Assert.Equal("開発を支援する（Ko-fi）", Strings.Get("gui.settings.support", Language.Ja));
        Assert.Equal("Support development (Ko-fi)", Strings.Get("gui.settings.support", Language.En));
    }

    [Fact]
    public void Nothing_is_opened_until_the_button_is_pressed_and_one_press_opens_the_page_once()
    {
        var opened = new List<ProcessStartInfo>();
        var previous = ShellActions.Start;
        ShellActions.Start = opened.Add;
        try
        {
            Ui.Run(_ =>
            {
                var (context, form, cleanup) = Build();
                using (cleanup)
                {
                    // Building and showing the window, every page, both languages and both themes: the shell is asked for nothing.
                    foreach (var language in new[] { Language.Ja, Language.En })
                    {
                        context.SetLanguage(language);
                        foreach (var theme in new[] { ThemeMode.Dark, ThemeMode.Light })
                        {
                            context.SetTheme(theme);
                            foreach (var entry in PageCatalog.All)
                            {
                                Assert.True(form.ShowPage(entry.Id), entry.Id);
                            }
                        }
                    }

                    Assert.Empty(opened);

                    foreach (var language in new[] { Language.Ja, Language.En })
                    {
                        context.SetLanguage(language);
                        Assert.True(form.ShowPage("settings"));
                        var settings = Assert.IsType<SettingsPage>(form.CurrentPage);
                        var button = Assert.Single(settings.Controls.Find("settingsSupportLink", true));
                        Assert.Same(settings.SupportButton, button);
                        Assert.Equal(Strings.Get("gui.settings.support", language), button.Text);
                        Assert.Empty(opened);
                    }

                    Assert.True(form.ShowPage("settings"));
                    var page = Assert.IsType<SettingsPage>(form.CurrentPage);
                    page.SupportButton.PerformClick();
                    var info = Assert.Single(opened);
                    Assert.Equal(Expected, info.FileName);
                    Assert.True(info.UseShellExecute);
                    Assert.True(string.IsNullOrEmpty(info.Arguments));
                }
            });
        }
        finally
        {
            ShellActions.Start = previous;
        }
    }
}
