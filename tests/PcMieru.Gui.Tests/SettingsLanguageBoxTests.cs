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
                Assert.Equal(11, box.Items.Count);
                Assert.Equal("qps-ploc", box.Text);
                Assert.Equal(10, box.SelectedIndex);
                Assert.Equal(Language.Qps, context.Settings.Language);
                Assert.Equal(Language.Qps, Strings.Current);

                // showing the page again, and the page being rebuilt for another look, keep it so
                Assert.True(form.ShowPage("settings"));
                Assert.Equal("qps-ploc", Assert.IsType<SettingsPage>(form.CurrentPage).LanguageBox.Text);

                // choosing one of the ten real entries still works (index 1 is English), and then the extra entry is gone
                var settings = Assert.IsType<SettingsPage>(form.CurrentPage);
                settings.LanguageBox.SelectedIndex = 1;
                Assert.Equal(Language.En, context.Settings.Language);
                Assert.Equal(Language.En, Strings.Current);
                settings.ApplyLanguage();
                Assert.Equal(10, settings.LanguageBox.Items.Count);
                Assert.Equal(1, settings.LanguageBox.SelectedIndex);
            }
        });
    }

    [Fact]
    public void Showing_a_language_the_list_does_not_offer_and_picking_its_entry_again_leave_gui_ini_byte_for_byte_as_it_was()
    {
        // The earlier test looks at memory; this one looks at the file, which is what "nothing is written back" is about. The settings are file backed, so a write would show.
        var folder = Path.Combine(Path.GetTempPath(), "pcm-lang-box-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "gui.ini");
            File.WriteAllText(path, "language=qps-ploc\ninterval=1000\n");
            var before = File.ReadAllBytes(path);

            Ui.Run(_ =>
            {
                var locale = Harness.Locale(Language.Qps);
                var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
                var pump = new SnapshotPump(services);
                var theme = new ThemeService(ThemeMode.Light);
                var settings = GuiSettings.Load(path);
                Assert.Equal(Language.Qps, settings.Language);
                var form = new MainForm(new GuiContext(services, pump, theme, settings));
                using (new Cleanup(form, theme, pump, services, locale))
                {
                    form.Show();
                    Assert.True(form.ShowPage("settings"));
                    var page = Assert.IsType<SettingsPage>(form.CurrentPage);
                    Assert.Equal("qps-ploc", page.LanguageBox.Text);

                    // the page shown again, the box emptied and the extra entry chosen like a click (on the first version of the guard that sent index 2, a different language, to SetLanguage), the page refilled
                    Assert.True(form.ShowPage("settings"));
                    page.LanguageBox.SelectedIndex = -1;
                    page.LanguageBox.SelectedIndex = 10; // the extra entry, after the ten real ones
                    page.ApplyLanguage();

                    Assert.Equal("qps-ploc", page.LanguageBox.Text);
                    Assert.Equal(Language.Qps, Strings.Current);
                    Assert.Equal(Language.Qps, settings.Language);
                    Assert.Equal(before, File.ReadAllBytes(path));

                    // control: a real choice does reach the file, so the comparison above could have failed
                    page.LanguageBox.SelectedIndex = 1;
                    Assert.NotEqual(before, File.ReadAllBytes(path));
                    Assert.Contains("language=en", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
                }
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(Language.Ja, 0)]
    [InlineData(Language.En, 1)]
    public void Japanese_and_english_are_still_the_first_two_entries_of_the_list_of_ten(Language language, int index)
    {
        Ui.Run(_ =>
        {
            var (_, form, cleanup) = Build(language);
            using (cleanup)
            {
                Assert.True(form.ShowPage("settings"));
                var box = Assert.IsType<SettingsPage>(form.CurrentPage).LanguageBox;
                Assert.Equal(10, box.Items.Count);
                Assert.Equal(index, box.SelectedIndex);
            }
        });
    }
}
