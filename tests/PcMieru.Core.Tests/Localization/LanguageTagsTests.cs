using System.Globalization;

namespace PcMieru.Core.Tests.Localization;

/// <summary>The ten languages and the pseudo-locale: their numbers, their BCP-47 tags and the language the OS says.</summary>
public class LanguageTagsTests
{
    [Fact]
    public void Ja_and_en_keep_the_numbers_older_code_and_the_settings_combo_use()
    {
        Assert.Equal(0, (int)Language.Ja);
        Assert.Equal(1, (int)Language.En);
        Assert.Equal("ja", LanguageTags.ToTag(Language.Ja));
        Assert.Equal("en", LanguageTags.ToTag(Language.En));
    }

    [Fact]
    public void Every_language_has_one_tag_and_comes_back_from_it()
    {
        var values = Enum.GetValues<Language>();
        Assert.Equal(11, values.Length);
        Assert.Equal(values.Order(), LanguageTags.All.Order());
        Assert.Equal(10, LanguageTags.Real.Count);
        Assert.DoesNotContain(Language.Qps, LanguageTags.Real);
        var tags = values.Select(LanguageTags.ToTag).ToArray();
        Assert.Equal(tags.Length, tags.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(["ja", "en", "zh-Hans", "zh-Hant", "ko", "es", "pt-BR", "de", "fr", "ru", "qps-ploc"], values.OrderBy(v => (int)v).Select(LanguageTags.ToTag));
        foreach (var language in values)
        {
            Assert.True(LanguageTags.TryParse(LanguageTags.ToTag(language), out var back));
            Assert.Equal(language, back);
        }
    }

    [Theory]
    [InlineData("JA", Language.Ja)]
    [InlineData(" en ", Language.En)]
    [InlineData("zh-hans", Language.ZhHans)]
    [InlineData("ZH-HANT", Language.ZhHant)]
    [InlineData("zh_Hans", Language.ZhHans)]
    [InlineData("pt-br", Language.PtBr)]
    [InlineData("PT_BR", Language.PtBr)]
    [InlineData("qps", Language.Qps)]
    [InlineData("QPS-PLOC", Language.Qps)]
    public void Parsing_a_tag_ignores_case_spaces_and_underscores(string text, Language expected)
    {
        Assert.True(LanguageTags.TryParse(text, out var language));
        Assert.Equal(expected, language);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("klingon")]
    [InlineData("0")]
    [InlineData("Ja,En")]
    [InlineData("ja-JP")]
    [InlineData("zh")]
    [InlineData("pt")]
    [InlineData("zhhans")]
    [InlineData("auto")]
    public void Anything_that_is_not_a_tag_is_not_a_language(string? text)
    {
        Assert.False(LanguageTags.TryParse(text, out _));
    }

    [Fact]
    public void A_number_that_is_no_language_has_no_tag_and_cannot_be_written()
    {
        Assert.Null(LanguageTags.TagOrNull((Language)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => LanguageTags.ToTag((Language)99));
    }

    [Theory]
    [InlineData("ja", Language.Ja)]
    [InlineData("ja-JP", Language.Ja)]
    [InlineData("en", Language.En)]
    [InlineData("en-US", Language.En)]
    [InlineData("en-GB", Language.En)]
    [InlineData("zh-TW", Language.ZhHant)]
    [InlineData("zh-HK", Language.ZhHant)]
    [InlineData("zh-MO", Language.ZhHant)]
    [InlineData("zh-Hant", Language.ZhHant)]
    [InlineData("zh-Hant-TW", Language.ZhHant)]
    [InlineData("zh-Hant-HK", Language.ZhHant)]
    [InlineData("zh-CHT", Language.ZhHant)]
    [InlineData("zh-CN", Language.ZhHans)]
    [InlineData("zh-SG", Language.ZhHans)]
    [InlineData("zh-Hans", Language.ZhHans)]
    [InlineData("zh-Hans-CN", Language.ZhHans)]
    [InlineData("zh-Hans-HK", Language.ZhHans)]
    [InlineData("zh-CHS", Language.ZhHans)]
    [InlineData("zh", Language.ZhHans)]
    [InlineData("ko-KR", Language.Ko)]
    [InlineData("es-ES", Language.Es)]
    [InlineData("es-MX", Language.Es)]
    [InlineData("pt-BR", Language.PtBr)]
    [InlineData("pt-PT", Language.PtBr)]
    [InlineData("pt", Language.PtBr)]
    [InlineData("de-DE", Language.De)]
    [InlineData("de-AT", Language.De)]
    [InlineData("fr-FR", Language.Fr)]
    [InlineData("fr-CA", Language.Fr)]
    [InlineData("ru-RU", Language.Ru)]
    [InlineData("it-IT", Language.En)]
    [InlineData("ar-SA", Language.En)]
    [InlineData("qps-ploc", Language.En)]
    [InlineData("", Language.En)]
    public void The_language_of_the_os_maps_to_ours(string cultureName, Language expected)
    {
        Assert.Equal(expected, LanguageTags.FromCultureName(cultureName));
    }

    [Theory]
    [InlineData("ja-JP", Language.Ja)]
    [InlineData("en-US", Language.En)]
    [InlineData("zh-TW", Language.En)]
    [InlineData("zh-CN", Language.En)]
    [InlineData("pt-BR", Language.En)]
    [InlineData("ko-KR", Language.En)]
    [InlineData("es-ES", Language.En)]
    [InlineData("de-DE", Language.En)]
    [InlineData("fr-FR", Language.En)]
    [InlineData("ru-RU", Language.En)]
    [InlineData("it-IT", Language.En)]
    public void The_default_language_is_only_ever_one_that_is_provided(string cultureName, Language expected)
    {
        // Pinned on purpose: 0.8.0 ships no translation, so a German or Chinese OS must still get English. When a language ships, it moves into ProvidedLanguages and this row changes with it.
        Assert.Equal(expected, Strings.DefaultFromCulture(CultureInfo.GetCultureInfo(cultureName)));
        Assert.Equal([Language.Ja, Language.En], Strings.ProvidedLanguages);
    }

    [Fact]
    public void The_invariant_culture_defaults_to_english_and_the_default_is_never_a_language_that_is_not_provided()
    {
        Assert.Equal(Language.En, Strings.DefaultFromCulture(CultureInfo.InvariantCulture));
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures | CultureTypes.NeutralCultures))
        {
            Assert.True(Strings.IsProvided(Strings.DefaultFromCulture(culture)), culture.Name);
        }

        Assert.True(Strings.IsProvided(Strings.DefaultFromCulture()));
    }

    [Fact]
    public void Only_provided_languages_and_the_pseudo_locale_can_be_named_on_a_command_line()
    {
        foreach (var language in LanguageTags.All)
        {
            Assert.Equal(language is Language.Ja or Language.En or Language.Qps, Strings.CanSelect(language));
        }

        Assert.Null(Strings.CheckSelectable("ja", false, out var ja));
        Assert.Equal(Language.Ja, ja);
        Assert.Null(Strings.CheckSelectable("EN", false, out var en));
        Assert.Equal(Language.En, en);
        Assert.Null(Strings.CheckSelectable("qps", true, out var qps));
        Assert.Equal(Language.Qps, qps);
        Assert.NotNull(Strings.CheckSelectable("qps", false, out _));
        Assert.Equal("must be ja or en", Strings.CheckSelectable("klingon", true, out _));
        var notYet = Strings.CheckSelectable("DE", true, out var de);
        Assert.Equal(Language.De, de);
        Assert.Contains("'de' is not available yet", notYet, StringComparison.Ordinal);
        Assert.Contains("まだ提供されていません", notYet, StringComparison.Ordinal);
        Assert.DoesNotContain("DE", notYet, StringComparison.Ordinal);
    }
}
