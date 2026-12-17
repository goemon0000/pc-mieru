namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Party/, src/PcMieru.Party.Core/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsParty
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "Party",
        ["src/PcMieru.Party/", "src/PcMieru.Party.Core/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Party.Core/Game/Director.cs"] = 1,
            ["src/PcMieru.Party/I18n/ImportFieldNames.cs"] = 3,
            ["src/PcMieru.Party/I18n/Strings.cs"] = 1,
            ["src/PcMieru.Party/PartyStrings.cs"] = 3,
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Party/PartyWindow.xaml"] = 2,
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Party.Core/Import/SourceFile.cs"] = 3,
            ["src/PcMieru.Party.Core/Import/StateImport.cs"] = 3,
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Party.Core/Game/Director.cs"] = 9,
            ["src/PcMieru.Party.Core/Game/PartyComposition.cs"] = 2,
            ["src/PcMieru.Party/I18n/ImportFieldNames.cs"] = 56,
            ["src/PcMieru.Party/I18n/Strings.cs"] = 115, // +1: ImportReason.DestinationFuture sits in the same T() switch as the other ImportReason sentences (the area has no StringEntry table for them yet)
            ["src/PcMieru.Party/PartyStrings.cs"] = 3,
            ["src/PcMieru.Party/PartyWindow.Tabs.cs"] = 1,
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Party.Core/Adventure/AdventureEngine.cs"] = 1,
            ["src/PcMieru.Party.Core/Game/Director.cs"] = 1,
            ["src/PcMieru.Party/PartyWindow.Tabs.cs"] = 1,
        });
}
