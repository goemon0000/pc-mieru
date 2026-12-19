namespace PcMieru.Gui.Tests;

/// <summary>
/// The labels and reasons of the "PC configuration" page that are not in the string table (<see cref="StaticHardwareStrings"/> is loaded with the page) read only Ja or En once: another
/// language's translation file was ignored and the page showed English in Korean, German and the rest.
/// </summary>
public class StaticHardwareStringsLanguageTests
{
    [Theory]
    [InlineData(Language.Ko)]
    [InlineData(Language.De)]
    public void A_provided_language_reads_its_translation_not_English(Language language)
    {
        var before = Strings.Current;
        try
        {
            Strings.Current = language;
            var strings = new StaticHardwareStrings();
            var entries = StaticHardwareStrings.CreateEntries();
            var translated = 0;
            foreach (var entry in entries)
            {
                var text = entry.Key.StartsWith("gui.hw.f.", StringComparison.Ordinal) ? strings.Label(entry.Key["gui.hw.f.".Length..]) : strings.Get(entry.Key);
                Assert.Equal(Strings.GetEntry(entry, language), text);
                if (text != entry.En)
                {
                    translated++;
                }
            }

            // Nearly every entry has a translation; a handful (a name that reads the same in the language, such as "CPU") may equal English.
            Assert.True(translated > entries.Length * 0.8, $"{language}: {translated} of {entries.Length} entries are translated");
            Assert.NotEqual("SMBIOS does not expose SPD data. Reading SPD over SMBus requires a driver.", strings.Reason("SMBIOS does not expose SPD data. Reading SPD over SMBus requires a driver."));
        }
        finally
        {
            Strings.Current = before;
        }
    }

    [Fact]
    public void Ja_and_En_keep_their_own_text()
    {
        var before = Strings.Current;
        try
        {
            var strings = new StaticHardwareStrings();
            var spd = StaticHardwareStrings.CreateEntries().Single(e => e.Key == "gui.hw.static.reason.spd");
            Strings.Current = Language.Ja;
            Assert.Equal(spd.Ja, strings.Get(spd.Key));
            Strings.Current = Language.En;
            Assert.Equal(spd.En, strings.Get(spd.Key));
        }
        finally
        {
            Strings.Current = before;
        }
    }
}
