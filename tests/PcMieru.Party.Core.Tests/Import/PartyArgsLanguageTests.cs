using PcMieru.Core;

namespace PcMieru.Party.Core.Tests.Import;

/// <summary>
/// <c>--lang</c> of PCMieru.Party.exe uses the check of the other command lines (Strings.CheckSelectable), so it accepts and refuses the same words for the same reasons.
/// Parts Life has its text in Japanese and English only: Japanese gets Japanese, every other accepted language gets English.
/// All ten languages are switched on in 0.9.0; Strings.UseProvided narrows the set to ja and en for a test's own flow only, to keep the "not available yet" reason under test.
/// </summary>
public class PartyArgsLanguageTests
{
    [Theory]
    [InlineData("ja", true)]
    [InlineData("en", false)]
    [InlineData("JA", true)]
    [InlineData("En", false)]
    public void Ja_and_en_are_accepted_as_before(string value, bool japanese)
    {
        Assert.True(PartyArgs.TryParse(["--lang", value], out var options, out var problem), problem);
        Assert.Equal(japanese ? PartyLanguage.Ja : PartyLanguage.En, options.Language);
    }

    [Theory]
    [InlineData("klingon")]
    [InlineData("qps")]
    [InlineData("qps-ploc")]
    [InlineData("")]
    public void An_unknown_word_and_the_pseudo_locale_are_refused_with_the_reason_it_always_had(string value)
    {
        Assert.False(PartyArgs.TryParse(["--lang", value], out _, out var problem));
        Assert.Equal("--lang must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru", problem);
    }

    [Fact]
    public void A_missing_value_is_refused_the_same_way()
    {
        Assert.False(PartyArgs.TryParse(["--lang"], out _, out var problem));
        Assert.Equal("--lang must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru", problem);
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("ko")]
    [InlineData("es")]
    [InlineData("pt-BR")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("ru")]
    public void A_language_that_is_not_switched_on_is_refused_with_the_same_text_as_the_other_command_lines(string value)
    {
        using var narrowed = Strings.UseProvided([Language.Ja, Language.En]);
        Assert.False(PartyArgs.TryParse(["--lang", value], out _, out var problem));
        var reason = Strings.CheckSelectable(value, allowPseudo: false, out _);
        Assert.NotNull(reason);
        Assert.Equal("--lang " + reason, problem);
        Assert.Contains("is not available yet", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void With_the_ten_switched_on_every_one_is_accepted_and_only_japanese_gets_japanese()
    {
        foreach (var language in LanguageTags.Real)
        {
            Assert.True(PartyArgs.TryParse(["--lang", LanguageTags.ToTag(language)], out var options, out var problem), problem);
            Assert.Equal(language == Language.Ja ? PartyLanguage.Ja : PartyLanguage.En, options.Language);
        }

        // the pseudo-locale is no language of this window, and an unknown word names the ten tags
        Assert.False(PartyArgs.TryParse(["--lang", "qps"], out _, out var qps));
        Assert.Equal("--lang must be " + string.Join(" or ", LanguageTags.Real.Select(LanguageTags.ToTag)), qps);

        // and with only ja and en in the set (the scope), a language outside it is refused again
        using (Strings.UseProvided([Language.Ja, Language.En]))
        {
            Assert.False(PartyArgs.TryParse(["--lang", "de"], out _, out _));
            Assert.True(PartyArgs.TryParse(["--lang", "en"], out _, out _));
        }
    }

    [Fact]
    public void The_other_options_still_combine_with_a_language_taken_from_the_set_in_force()
    {
        Assert.True(PartyArgs.TryParse(["--logon", "--lang", "fr"], out var options, out var problem), problem);
        Assert.True(options.Logon);
        Assert.Equal(PartyLanguage.En, options.Language);
    }
}
