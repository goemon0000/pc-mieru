using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The language box of the settings page is filled from the provided set (LanguageTags.PickerEntries) and picks by language, not by index.
/// The set of this release is all ten languages (0.9.0); with only ja and en in the set it must still come out exactly as the two-entry box with a fixed index 0/1 did: the same two items,
/// the same order and the same values in gui.ini. The two-language cases narrow the set for the test's own flow only (Strings.UseProvided), never for the product.
/// </summary>
public class SettingsLanguagePickerTests
{
    private const string Japanese = "日本語";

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

    /// <summary>A page over a file-backed gui.ini in a temp folder (never the real one), run on the UI thread.</summary>
    private static void WithPage(string iniText, Language language, Action<SettingsPage, GuiSettings, string> body)
    {
        var folder = Path.Combine(Path.GetTempPath(), "pcm-lang-picker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "gui.ini");
            File.WriteAllText(path, iniText);
            Ui.Run(_ =>
            {
                var locale = Harness.Locale(language);
                var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
                var pump = new SnapshotPump(services);
                var theme = new ThemeService(ThemeMode.Light);
                var settings = GuiSettings.Load(path);
                Strings.Current = settings.Language;
                var form = new MainForm(new GuiContext(services, pump, theme, settings));
                using (new Cleanup(form, theme, pump, services, locale))
                {
                    form.Show();
                    Assert.True(form.ShowPage("settings"));
                    body(Assert.IsType<SettingsPage>(form.CurrentPage), settings, path);
                }
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string StoredLanguage(string path) =>
        File.ReadAllLines(path).Single(line => line.StartsWith("language=", StringComparison.Ordinal));

    [Fact]
    public void With_only_ja_and_en_in_the_set_the_box_is_the_same_two_items_and_writes_the_same_values()
    {
        using var narrowed = Strings.UseProvided([Language.Ja, Language.En]);
        WithPage("language=ja\n", Language.Ja, (page, settings, path) =>
        {
            Assert.Equal([Japanese, "English"], page.LanguageBox.Items.Cast<string>());
            Assert.Equal(0, page.LanguageBox.SelectedIndex);

            page.LanguageBox.SelectedIndex = 1;
            Assert.Equal(Language.En, settings.Language);
            Assert.Equal(Language.En, Strings.Current);
            Assert.Equal("language=en", StoredLanguage(path));
            Assert.Equal(1, page.LanguageBox.SelectedIndex);
            Assert.Equal(2, page.LanguageBox.Items.Count);

            page.LanguageBox.SelectedIndex = 0;
            Assert.Equal(Language.Ja, settings.Language);
            Assert.Equal("language=ja", StoredLanguage(path));
            Assert.Equal([Japanese, "English"], page.LanguageBox.Items.Cast<string>());
        });
    }

    [Fact]
    public void A_language_that_is_not_switched_on_keeps_showing_by_its_tag_as_one_extra_entry_and_writes_nothing()
    {
        // With the set narrowed to ja and en, German is a real language that is not in the set, so the box shows it as one more entry after the two items, by tag, as it does for qps (SettingsLanguageBoxTests).
        using var narrowed = Strings.UseProvided([Language.Ja, Language.En]);
        WithPage("language=en\n", Language.En, (page, settings, path) =>
        {
            Strings.Current = Language.De;
            page.ApplyLanguage();
            Assert.Equal(3, page.LanguageBox.Items.Count);
            Assert.Equal("de", page.LanguageBox.Text);
            Assert.Equal(2, page.LanguageBox.SelectedIndex);
            Assert.Equal("language=en", StoredLanguage(path));

            page.LanguageBox.SelectedIndex = -1;
            page.LanguageBox.SelectedIndex = 2; // the extra entry chosen again changes nothing
            Assert.Equal(Language.En, settings.Language);
            Assert.Equal(Language.De, Strings.Current);
            Assert.Equal("language=en", StoredLanguage(path));
        });
    }

    [Fact]
    public void With_the_set_of_this_release_the_box_starts_with_ja_and_en_at_0_and_1_and_writes_the_same_values()
    {
        WithPage("language=ja\n", Language.Ja, (page, settings, path) =>
        {
            Assert.Equal(10, page.LanguageBox.Items.Count);
            Assert.Equal([Japanese, "English"], page.LanguageBox.Items.Cast<string>().Take(2));
            Assert.Equal(0, page.LanguageBox.SelectedIndex);

            page.LanguageBox.SelectedIndex = 1;
            Assert.Equal(Language.En, settings.Language);
            Assert.Equal("language=en", StoredLanguage(path));
            page.LanguageBox.SelectedIndex = 0;
            Assert.Equal(Language.Ja, settings.Language);
            Assert.Equal("language=ja", StoredLanguage(path));
        });
    }

    [Fact]
    public void With_all_ten_switched_on_the_box_lists_the_ten_endonyms_in_order_and_selects_by_language()
    {
        var names = LanguageTags.Real.Select(l => LanguageTags.EndonymOrNull(l)!).ToArray();
        Assert.Equal(10, names.Length);

        foreach (var language in LanguageTags.Real)
        {
            WithPage("language=" + LanguageTags.ToTag(language) + "\n", language, (page, settings, path) =>
            {
                Assert.Equal(names, page.LanguageBox.Items.Cast<string>());
                Assert.Equal(language, settings.Language);
                Assert.Equal(Array.IndexOf(names, LanguageTags.EndonymOrNull(language)), page.LanguageBox.SelectedIndex);
                Assert.Equal(LanguageTags.EndonymOrNull(language), page.LanguageBox.Text);
            });
        }
    }

    [Fact]
    public void With_all_ten_switched_on_choosing_an_entry_stores_its_tag_and_the_page_keeps_ten_items()
    {
        WithPage("language=ja\n", Language.Ja, (page, settings, path) =>
        {
            for (var i = 0; i < LanguageTags.Real.Count; i++)
            {
                var language = LanguageTags.Real[i];
                page.LanguageBox.SelectedIndex = i;
                Assert.Equal(language, settings.Language);
                Assert.Equal(language, Strings.Current);
                Assert.Equal("language=" + LanguageTags.ToTag(language), StoredLanguage(path));
                Assert.Equal(10, page.LanguageBox.Items.Count);
                Assert.Equal(i, page.LanguageBox.SelectedIndex);
            }
        });
    }

    [Fact]
    public void With_all_ten_switched_on_the_pseudo_locale_is_still_only_a_display_after_the_ten()
    {
        WithPage("language=ja\n", Language.Ja, (page, settings, path) =>
        {
            Strings.Current = Language.Qps;
            page.ApplyLanguage();
            Assert.Equal(11, page.LanguageBox.Items.Count);
            Assert.Equal("qps-ploc", page.LanguageBox.Text);
            Assert.Equal(10, page.LanguageBox.SelectedIndex);

            page.LanguageBox.SelectedIndex = -1;
            page.LanguageBox.SelectedIndex = 10;
            Assert.Equal(Language.Ja, settings.Language);
            Assert.Equal("language=ja", StoredLanguage(path));
        });
    }
}
