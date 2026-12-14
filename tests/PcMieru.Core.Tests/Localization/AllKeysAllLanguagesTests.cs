namespace PcMieru.Core.Tests.Localization;

/// <summary>Every text the Core library registers, asked in all eleven languages (the Gui and Cli test projects do the same for their own texts).</summary>
public class AllKeysAllLanguagesTests
{
    private static PcMieruServices Services() => PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });

    [Fact]
    public void No_key_throws_or_shows_as_a_bracketed_key_in_any_language()
    {
        using var _ = Services();
        var entries = Strings.All;

        Assert.True(LanguageSweep.AllKeysAllLanguages(entries) > 100);
    }

    [Fact]
    public void Asking_for_a_plain_key_through_the_plural_api_gives_the_same_text_as_get_in_every_language()
    {
        using var _ = Services();
        var keys = Strings.All.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in keys.Where(k => !k.Contains('#', StringComparison.Ordinal) && !keys.Contains(k + "#other") && !keys.Contains(k + "#one")))
        {
            foreach (var language in LanguageTags.All)
            {
                foreach (var count in new[] { 0m, 1m, 2m, 5m, 1.5m })
                {
                    Assert.Equal(Strings.Get(key, language), Strings.GetPlural(key, count, language));
                }
            }
        }
    }

    [Fact]
    public void A_variant_key_is_only_ever_one_of_the_four_suffixes()
    {
        using var _ = Services();
        foreach (var key in Strings.All.Select(e => e.Key).Where(k => k.Contains('#', StringComparison.Ordinal)))
        {
            Assert.Matches("^[a-z0-9.]+#(one|few|many|other)$", key);
        }
    }

    [Fact]
    public void A_language_number_that_does_not_exist_gets_english_for_every_key()
    {
        using var _ = Services();
        foreach (var entry in Strings.All)
        {
            Assert.Equal(entry.En, Strings.Get(entry.Key, (Language)99));
            Assert.Equal(entry.En, Strings.Get(entry.Key, (Language)(-3)));
        }
    }

    [Fact]
    public void The_pseudo_locale_of_a_key_is_the_pseudo_locale_of_its_english()
    {
        using var _ = Services();
        foreach (var entry in Strings.All)
        {
            Assert.Equal(PseudoLocale.Convert(entry.En), Strings.Get(entry.Key, Language.Qps));
        }
    }

    [Fact]
    public void The_shipped_translation_files_leave_no_complaint_after_a_sweep_of_every_key()
    {
        using var _ = Services();
        LanguageSweep.AllKeysAllLanguages(Strings.All);

        Assert.Empty(Strings.TranslationDiagnostics);
    }
}
