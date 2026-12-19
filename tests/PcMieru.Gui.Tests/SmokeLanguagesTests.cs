namespace PcMieru.Gui.Tests;

/// <summary>The languages the real-window smoke run walks: Ja and En as ever, plus the --lang language when it is another provided one.</summary>
public class SmokeLanguagesTests
{
    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    [InlineData(Language.Qps)]
    public void Ja_En_and_the_pseudo_locale_keep_the_old_pair(Language start)
    {
        Assert.Equal([Language.Ja, Language.En], SmokeLanguages.For(start));
    }

    [Fact]
    public void A_provided_language_is_walked_after_Ja_and_En()
    {
        Assert.Equal([Language.Ja, Language.En, Language.De], SmokeLanguages.For(Language.De));
        Assert.Equal([Language.Ja, Language.En, Language.ZhHans], SmokeLanguages.For(Language.ZhHans));
        Assert.Equal("zhhans", SmokeLanguages.Tag(Language.ZhHans));
    }

    [Fact]
    public void The_extra_language_can_be_limited_to_the_light_theme()
    {
        Assert.Equal([ThemeMode.Light], SmokeLanguages.ThemesFor(Language.De, extraLightOnly: true));
        Assert.Equal([ThemeMode.Light, ThemeMode.Dark], SmokeLanguages.ThemesFor(Language.En, extraLightOnly: true));
        Assert.Equal([ThemeMode.Light, ThemeMode.Dark], SmokeLanguages.ThemesFor(Language.De, extraLightOnly: false));
    }
}
