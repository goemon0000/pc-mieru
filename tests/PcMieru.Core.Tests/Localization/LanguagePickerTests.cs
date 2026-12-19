namespace PcMieru.Core.Tests.Localization;

/// <summary>
/// The entries of the language box (LanguageTags.PickerEntries) and the test-only scope that lets a test see the app with more languages switched on
/// (Strings.UseProvided) without switching them on for the product (that stays the one line of ProvidedSet and its gate test).
/// The names are written as \u escapes so the file reads the same on every console.
/// </summary>
public class LanguagePickerTests
{
    private static readonly (Language Language, string Name)[] Ten =
    [
        (Language.Ja, "日本語"),
        (Language.En, "English"),
        (Language.ZhHans, "简体中文"),
        (Language.ZhHant, "繁體中文"),
        (Language.Ko, "한국어"),
        (Language.Es, "Español"),
        (Language.PtBr, "Português (Brasil)"),
        (Language.De, "Deutsch"),
        (Language.Fr, "Français"),
        (Language.Ru, "Русский"),
    ];

    [Fact]
    public void Every_real_language_has_its_endonym_and_the_pseudo_locale_has_none()
    {
        Assert.Equal(Ten.Select(row => row.Language), LanguageTags.Real);
        foreach (var (language, name) in Ten)
        {
            Assert.Equal(name, LanguageTags.EndonymOrNull(language));
        }

        Assert.Null(LanguageTags.EndonymOrNull(Language.Qps));
        Assert.Null(LanguageTags.EndonymOrNull((Language)999));
        Assert.Equal(Ten.Length, Ten.Select(row => row.Name).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void The_list_follows_the_set_it_is_given_in_that_order_and_never_lists_qps()
    {
        Assert.Equal(Ten, LanguageTags.PickerEntries(LanguageTags.Real));
        Assert.Equal(Ten, LanguageTags.PickerEntries(LanguageTags.All));
        Assert.Equal([(Language.En, "English"), (Language.Ja, "日本語")], LanguageTags.PickerEntries([Language.En, Language.Ja]));
        Assert.Empty(LanguageTags.PickerEntries([]));
        Assert.Empty(LanguageTags.PickerEntries([Language.Qps]));
    }

    [Fact]
    public void With_the_set_of_this_release_the_list_is_exactly_the_ten_entries_in_the_order_of_the_set_and_Ja_and_En_stay_first()
    {
        // 0.9.0 switched on all ten: the settings page lists them in the order of the set; Ja at 0 and En at 1 (the numbers older code used for the index) still lead.
        var entries = LanguageTags.PickerEntries(Strings.ProvidedLanguages);
        Assert.Equal(Ten, entries);
        Assert.Equal(0, (int)entries[0].Language);
        Assert.Equal(1, (int)entries[1].Language);
    }

    [Fact]
    public void The_scope_changes_what_the_provided_set_says_for_its_own_flow_and_gives_it_back()
    {
        // The product has all ten switched on; the scope narrows the set to Ja and En (what 0.8.x shipped) for its own flow only.
        var before = Strings.ProvidedLanguages.ToArray();
        Assert.Equal(LanguageTags.Real, before);
        Assert.True(Strings.IsProvided(Language.De));
        using (Strings.UseProvided([Language.Ja, Language.En]))
        {
            Assert.Equal([Language.Ja, Language.En], Strings.ProvidedLanguages);
            Assert.False(Strings.IsProvided(Language.De));
            Assert.False(Strings.CanSelect(Language.Ru));
            Assert.Equal([(Language.Ja, "日本語"), (Language.En, "English")], LanguageTags.PickerEntries(Strings.ProvidedLanguages));

            using (Strings.UseProvided([Language.Fr]))
            {
                Assert.Equal([Language.Fr], Strings.ProvidedLanguages);
            }

            Assert.Equal([Language.Ja, Language.En], Strings.ProvidedLanguages);
            Assert.Equal(Language.En, Strings.DefaultFromCulture(System.Globalization.CultureInfo.GetCultureInfo("de-DE")));
        }

        Assert.Equal(before, Strings.ProvidedLanguages);
        Assert.True(Strings.IsProvided(Language.De));
        Assert.Equal(Ten, LanguageTags.PickerEntries(Strings.ProvidedLanguages));
        Assert.Equal(Language.De, Strings.DefaultFromCulture(System.Globalization.CultureInfo.GetCultureInfo("de-DE")));
    }

    [Fact]
    public async Task The_scope_follows_the_tasks_started_inside_it_and_is_gone_for_a_flow_that_never_had_it()
    {
        var outside = Task.Run(() => Strings.IsProvided(Language.De)); // started before the scope exists
        await outside;
        using (Strings.UseProvided([Language.Ja, Language.En]))
        {
            Assert.False(await Task.Run(() => Strings.IsProvided(Language.De)));
        }

        Assert.True(await outside);
        Assert.True(await Task.Run(() => Strings.IsProvided(Language.De)));
    }

    [Theory]
    [InlineData("ja", Language.Ja)]
    [InlineData("EN", Language.En)]
    [InlineData("zh-Hans", Language.ZhHans)]
    [InlineData("zh_hant", Language.ZhHant)]
    [InlineData(" pt-br ", Language.PtBr)]
    [InlineData("ko", Language.Ko)]
    [InlineData("es", Language.Es)]
    [InlineData("de", Language.De)]
    [InlineData("fr", Language.Fr)]
    [InlineData("ru", Language.Ru)]
    public void The_command_line_check_takes_every_language_that_is_switched_on_and_refuses_the_other_eight_when_only_Ja_and_En_are_in_the_set(string text, Language expected)
    {
        // All ten are switched on in the product ...
        Assert.Null(Strings.CheckSelectable(text, allowPseudo: false, out var chosen));
        Assert.Equal(expected, chosen);

        // ... and a language that is not in the set in force is "not available yet" (the scope stands in for a release that has not switched it on).
        using (Strings.UseProvided([Language.Ja, Language.En]))
        {
            if (expected is Language.Ja or Language.En)
            {
                Assert.Null(Strings.CheckSelectable(text, allowPseudo: false, out _));
            }
            else
            {
                Assert.Contains("is not available yet", Strings.CheckSelectable(text, allowPseudo: true, out _), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_reasons_name_the_provided_tags_of_the_set_in_force()
    {
        const string all = "must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru";
        Assert.Equal(all, Strings.CheckSelectable("klingon", allowPseudo: false, out _));
        Assert.Equal(all, Strings.CheckSelectable("qps", allowPseudo: false, out _));
        using (Strings.UseProvided([Language.Ja, Language.En]))
        {
            Assert.Equal("must be ja or en", Strings.CheckSelectable("klingon", allowPseudo: false, out _));
            Assert.Equal("must be ja or en", Strings.CheckSelectable("qps", allowPseudo: false, out _));
            Assert.Null(Strings.CheckSelectable("qps", allowPseudo: true, out var pseudo));
            Assert.Equal(Language.Qps, pseudo);
        }
    }

    [Fact]
    public void A_language_that_exists_but_is_not_in_the_set_in_force_is_refused_as_not_available_yet()
    {
        using (Strings.UseProvided([Language.Fr]))
        {
            Assert.Equal([Language.Fr], Strings.ProvidedLanguages);
            Assert.Null(Strings.CheckSelectable("fr", allowPseudo: false, out _));
            // Ja and De both exist; neither is in the set now, so both get the "not available yet" reason (which names what is provided), not "must be ...".
            var ja = Strings.CheckSelectable("ja", allowPseudo: false, out var parsedJa);
            var de = Strings.CheckSelectable("de", allowPseudo: true, out var parsedDe);
            Assert.NotNull(ja);
            Assert.NotNull(de);
            Assert.Contains("is not available yet", ja, StringComparison.Ordinal);
            Assert.Contains("is not available yet", de, StringComparison.Ordinal);
            Assert.DoesNotContain("must be", de, StringComparison.Ordinal);
            Assert.Equal(Language.Ja, parsedJa);
            Assert.Equal(Language.De, parsedDe);
        }
    }
}
