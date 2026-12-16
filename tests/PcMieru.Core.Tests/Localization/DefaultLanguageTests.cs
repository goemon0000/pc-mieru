using System.Globalization;

namespace PcMieru.Core.Tests.Localization;

/// <summary>
/// The language a person who never chose one gets: the language of the OS, when it is one of the AVAILABLE languages, otherwise English. The shipped set is still Ja and En
/// (<see cref="LanguageTagsTests"/> pins that); these tests give <see cref="Strings"/> a set of their own, so the mapping is proven for the day translations are bundled.
/// </summary>
public class DefaultLanguageTests
{
    private static IReadOnlyCollection<Language> Available(params string[] tags) =>
        tags.Select(tag => LanguageTags.TryParse(tag, out var language) ? language : throw new ArgumentException(tag)).ToArray();

    private static readonly IReadOnlyCollection<Language> Everything = Available("ja", "en", "de", "es", "fr", "ko", "pt-BR", "ru", "zh-Hans", "zh-Hant");

    [Theory]
    [InlineData("de-DE", "de")]
    [InlineData("de-AT", "de")]
    [InlineData("de-CH", "de")]
    [InlineData("es-ES", "es")]
    [InlineData("es-MX", "es")]
    [InlineData("es-419", "es")]
    [InlineData("fr-CA", "fr")]
    [InlineData("ko-KR", "ko")]
    [InlineData("ru-RU", "ru")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("zh", "zh-Hans")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("zh-Hans-CN", "zh-Hans")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-Hant", "zh-Hant")]
    [InlineData("zh-HK", "zh-Hant")]
    [InlineData("zh-MO", "zh-Hant")]
    [InlineData("zh-Hant-TW", "zh-Hant")]
    [InlineData("ja-JP", "ja")]
    [InlineData("en-GB", "en")]
    public void The_os_language_becomes_the_default_when_it_is_available(string cultureName, string expectedTag)
    {
        Assert.Equal(expectedTag, LanguageTags.ToTag(Strings.DefaultFromCulture(CultureInfo.GetCultureInfo(cultureName), Everything)));
    }

    [Theory]
    [InlineData("it-IT")]
    [InlineData("ar-SA")]
    [InlineData("hi-IN")]
    [InlineData("")]
    [InlineData("qps-ploc")]
    public void A_language_nobody_ships_gets_english(string cultureName)
    {
        // the name alone says En, also for the pseudo locale (ICU may not know it as a CultureInfo, so it is only tested as a string)
        Assert.Equal(Language.En, LanguageTags.FromCultureName(cultureName));
        if (!cultureName.StartsWith("qps", StringComparison.Ordinal))
        {
            Assert.Equal(Language.En, Strings.DefaultFromCulture(CultureInfo.GetCultureInfo(cultureName), Everything));
        }
    }

    [Theory]
    [InlineData("de-DE", "en")]
    [InlineData("zh-TW", "en")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("pt-PT", "en")]
    [InlineData("es-MX", "es")]
    [InlineData("ja-JP", "ja")]
    public void A_language_that_is_not_in_the_available_set_gets_english_and_never_a_neighbour(string cultureName, string expectedTag)
    {
        // only German-less, Traditional-less: zh-TW must not fall back to zh-Hans, nor pt-PT to anything
        var available = Available("ja", "en", "es", "zh-Hans");
        Assert.Equal(expectedTag, LanguageTags.ToTag(Strings.DefaultFromCulture(CultureInfo.GetCultureInfo(cultureName), available)));
    }

    [Fact]
    public void An_empty_set_still_answers_english_and_the_set_is_not_changed_by_asking()
    {
        Assert.Equal(Language.En, Strings.DefaultFromCulture(CultureInfo.GetCultureInfo("de-DE"), []));
        Assert.Equal([Language.Ja, Language.En], Strings.ProvidedLanguages);
    }

    [Fact]
    public void The_one_argument_form_uses_the_provided_languages()
    {
        foreach (var name in new[] { "ja-JP", "en-US", "de-DE", "zh-TW", "pt-PT", "es-MX" })
        {
            var culture = CultureInfo.GetCultureInfo(name);
            Assert.Equal(Strings.DefaultFromCulture(culture, Strings.ProvidedLanguages), Strings.DefaultFromCulture(culture));
        }
    }
}
