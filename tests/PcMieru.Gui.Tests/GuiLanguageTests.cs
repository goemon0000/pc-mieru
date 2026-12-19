namespace PcMieru.Gui.Tests;

/// <summary>The ten languages and the pseudo-locale on the Gui side: every Gui text in every language, the gui.ini values, and the places that used to assume "not ja means en".</summary>
public class GuiLanguageTests
{
    private static string TempDir() => Path.Combine(Path.GetTempPath(), "pcmieru-gui-lang-" + Guid.NewGuid().ToString("N"));

    private static void Clean(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Every_gui_text_can_be_asked_for_in_every_language_without_a_failure_or_a_bracketed_key()
    {
        Strings.Register(GuiStrings.All);
        Assert.True(LanguageSweep.AllKeysAllLanguages(GuiStrings.All) > 100);
    }

    [Fact]
    public void With_the_pseudo_locale_current_every_gui_text_comes_out_pseudo()
    {
        Strings.Register(GuiStrings.All);
        LanguageSweep.CurrentPseudoLocaleAnswersEveryKey(GuiStrings.All);
    }

    [Theory]
    [InlineData(Language.Ja, "ja")]
    [InlineData(Language.En, "en")]
    [InlineData(Language.ZhHans, "zh-Hans")]
    [InlineData(Language.ZhHant, "zh-Hant")]
    [InlineData(Language.Ko, "ko")]
    [InlineData(Language.Es, "es")]
    [InlineData(Language.PtBr, "pt-BR")]
    [InlineData(Language.De, "de")]
    [InlineData(Language.Fr, "fr")]
    [InlineData(Language.Ru, "ru")]
    [InlineData(Language.Qps, "qps-ploc")]
    public void The_settings_file_writes_the_tag_and_reads_it_back(Language language, string tag)
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "gui.ini");
        try
        {
            new GuiSettings(path) { Language = language }.Save();

            Assert.Contains("language=" + tag + "\n", File.ReadAllText(path).Replace("\r\n", "\n"), StringComparison.Ordinal);
            Assert.Equal(language, GuiSettings.Load(path).Language);
        }
        finally
        {
            Clean(dir);
        }
    }

    [Theory]
    [InlineData("language=ja\n", Language.Ja)]
    [InlineData("language=EN\n", Language.En)]
    [InlineData("language=Ja\n", Language.Ja)]
    [InlineData("language=0\n", Language.Ja)]
    [InlineData("language=1\n", Language.En)]
    [InlineData("language=  en \n", Language.En)]
    [InlineData("language=qps\n", Language.Qps)]
    [InlineData("language=de\n", Language.De)]
    [InlineData("language=zh-Hans\n", Language.ZhHans)]
    [InlineData("language=Ru\n", Language.Ru)]
    [InlineData("language=  fr  \n", Language.Fr)]
    [InlineData("language=pt_br\n", Language.PtBr)]
    public void The_settings_file_reads_tags_in_any_case_and_the_older_spellings(string text, Language expected)
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "gui.ini");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, text);

            Assert.Equal(expected, GuiSettings.Load(path).Language);
        }
        finally
        {
            Clean(dir);
        }
    }

    [Theory]
    [InlineData("language=de\n")]
    [InlineData("language=zh-Hans\n")]
    [InlineData("language=Ru\n")]
    [InlineData("language=  fr  \n")]
    [InlineData("language=pt_br\n")]
    [InlineData("language=klingon\n")]
    [InlineData("language=3\n")]
    [InlineData("language=2\n")]
    [InlineData("language=qps-xx\n")]
    [InlineData("language=ja-JP\n")]
    [InlineData("language=\n")]
    public void A_settings_file_with_a_language_nobody_knows_or_that_is_not_provided_yet_keeps_the_default(string text)
    {
        // de, zh-Hans, Ru, fr and pt_br are provided in 0.9.0 (read above); the scope narrows the set to ja and en, as in 0.8.x, to keep "not provided yet" under test.
        using var narrowed = Strings.UseProvided([Language.Ja, Language.En]);
        var dir = TempDir();
        var path = Path.Combine(dir, "gui.ini");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, text);

            Assert.Equal(new GuiSettings().Language, GuiSettings.Load(path).Language);
        }
        finally
        {
            Clean(dir);
        }
    }

    [Theory]
    [InlineData("language=klingon\n")]
    [InlineData("language=3\n")]
    [InlineData("language=2\n")]
    [InlineData("language=qps-xx\n")]
    [InlineData("language=ja-JP\n")]
    [InlineData("language=\n")]
    public void A_settings_file_with_a_language_nobody_knows_keeps_the_default_with_all_ten_provided(string text)
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "gui.ini");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, text);

            Assert.Equal(new GuiSettings().Language, GuiSettings.Load(path).Language);
        }
        finally
        {
            Clean(dir);
        }
    }

    [Theory]
    [InlineData("--lang", "de")]
    [InlineData("--lang", "zh-Hans")]
    [InlineData("--lang", "pt-BR")]
    [InlineData("--lang", "klingon")]
    public void The_gui_command_line_refuses_a_language_that_is_not_provided_with_a_reason(string flag, string value)
    {
        // de, zh-Hans and pt-BR are switched on in 0.9.0: they are "not available yet" only when the set is narrowed to ja and en (the scope); klingon is refused either way.
        using (Strings.UseProvided([Language.Ja, Language.En]))
        {
            Assert.False(GuiArgs.TryParse([flag, value], out _, out var problem));
            Assert.StartsWith("--lang ", problem, StringComparison.Ordinal);
            Assert.Contains(value == "klingon" ? "must be ja or en" : "not available yet", problem, StringComparison.Ordinal);
        }

        if (value == "klingon")
        {
            Assert.False(GuiArgs.TryParse([flag, value], out _, out var ten));
            Assert.Equal("--lang must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru", ten);
        }
        else
        {
            Assert.True(GuiArgs.TryParse([flag, value], out var options, out _));
            Assert.Equal(value, LanguageTags.ToTag(options.Language!.Value));
        }
    }

    [Theory]
    [InlineData("qps", Language.Qps)]
    [InlineData("qps-ploc", Language.Qps)]
    [InlineData("ja", Language.Ja)]
    [InlineData("EN", Language.En)]
    public void The_gui_command_line_takes_ja_en_and_the_pseudo_locale(string value, Language expected)
    {
        Assert.True(GuiArgs.TryParse(["--lang", value], out var options, out _));
        Assert.Equal(expected, options.Language);
    }

    [Theory]
    [InlineData(Language.Ja, "--lang ja")]
    [InlineData(Language.En, "--lang en")]
    [InlineData(Language.De, "--lang en")]
    [InlineData(Language.ZhHans, "--lang en")]
    [InlineData(Language.Qps, "--lang en")]
    public void The_party_launcher_only_ever_passes_ja_or_en_on(Language language, string expected)
    {
        Assert.Equal(expected, PartyLauncher.Arguments(language));
    }
}
