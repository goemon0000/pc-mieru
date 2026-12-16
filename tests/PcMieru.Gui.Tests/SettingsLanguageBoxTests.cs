using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The language box of the settings page when the app runs in a language the list does not offer: <c>--lang qps</c> leaves qps-ploc in gui.ini, and the box used to say "English" for it
/// (and opening the page would have looked as if English was the saved choice). It now names the real language and writes nothing back.
/// </summary>
public class SettingsLanguageBoxTests
{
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

    private static (GuiContext Context, MainForm Form, IDisposable Cleanup) Build(Language language)
    {
        var locale = Harness.Locale(language);
        var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        var pump = new SnapshotPump(services);
        var theme = new ThemeService(ThemeMode.Light);
        var context = new GuiContext(services, pump, theme, new GuiSettings { Language = language });
        var form = new MainForm(context);
        form.Show();
        return (context, form, new Cleanup(form, theme, pump, services, locale));
    }

    [Fact]
    public void A_language_the_list_does_not_offer_is_shown_by_its_tag_and_not_as_english_and_nothing_is_written_back()
    {
        Ui.Run(_ =>
        {
            var (context, form, cleanup) = Build(Language.Qps);
            using (cleanup)
            {
                Assert.True(form.ShowPage("settings"));
                var box = Assert.IsType<SettingsPage>(form.CurrentPage).LanguageBox;
                Assert.Equal(3, box.Items.Count);
                Assert.Equal("qps-ploc", box.Text);
                Assert.Equal(2, box.SelectedIndex);
                Assert.Equal(Language.Qps, context.Settings.Language);
                Assert.Equal(Language.Qps, Strings.Current);

                // showing the page again, and the page being rebuilt for another look, keep it so
                Assert.True(form.ShowPage("settings"));
                Assert.Equal("qps-ploc", Assert.IsType<SettingsPage>(form.CurrentPage).LanguageBox.Text);

                // choosing one of the two real entries still works, and then the extra entry is gone
                var settings = Assert.IsType<SettingsPage>(form.CurrentPage);
                settings.LanguageBox.SelectedIndex = 1;
                Assert.Equal(Language.En, context.Settings.Language);
                Assert.Equal(Language.En, Strings.Current);
                settings.ApplyLanguage();
                Assert.Equal(2, settings.LanguageBox.Items.Count);
                Assert.Equal(1, settings.LanguageBox.SelectedIndex);
            }
        });
    }

    [Theory]
    [InlineData(Language.Ja, 0)]
    [InlineData(Language.En, 1)]
    public void Japanese_and_english_are_still_the_two_entries_of_the_list(Language language, int index)
    {
        Ui.Run(_ =>
        {
            var (_, form, cleanup) = Build(language);
            using (cleanup)
            {
                Assert.True(form.ShowPage("settings"));
                var box = Assert.IsType<SettingsPage>(form.CurrentPage).LanguageBox;
                Assert.Equal(2, box.Items.Count);
                Assert.Equal(index, box.SelectedIndex);
            }
        });
    }
}
