namespace PcMieru.Gui;

/// <summary>
/// The languages the real-window smoke run walks and takes pictures in: Ja and En always, plus the language the run started in (<c>--lang</c>) when that is a provided language
/// other than those two, so that each translation can be looked at on the real window (long strings, CJK fonts, cut-off text). The pseudo-locale is not added.
/// </summary>
internal static class SmokeLanguages
{
    /// <summary>The language the run started in; set once by <see cref="SmokeRun.Run"/> before anything is walked (Ja when no run is going on, so the pair stays Ja and En).</summary>
    public static Language Start { get; set; } = Language.Ja;

    /// <summary>Ja, En, then <paramref name="start"/> when it is another provided language.</summary>
    public static Language[] For(Language start) =>
        start is Language.Ja or Language.En || !Strings.IsProvided(start) ? [Language.Ja, Language.En] : [Language.Ja, Language.En, start];

    /// <summary><see cref="For"/> the language this run started in.</summary>
    public static Language[] ForRun() => For(Start);

    /// <summary>The picture names carry this: "ja", "en", "de", "zhhans" (the enum name in lower case).</summary>
    public static string Tag(Language language) => language.ToString().ToLowerInvariant();

    /// <summary>The themes walked in <paramref name="language"/>: both in Ja and En, and in the extra language both unless <paramref name="extraLightOnly"/>.</summary>
    public static ThemeMode[] ThemesFor(Language language, bool extraLightOnly) =>
        extraLightOnly && language is not (Language.Ja or Language.En) ? [ThemeMode.Light] : [ThemeMode.Light, ThemeMode.Dark];
}
