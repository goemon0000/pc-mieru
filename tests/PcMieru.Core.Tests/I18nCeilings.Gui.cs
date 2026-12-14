namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Gui/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsGui
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "Gui",
        ["src/PcMieru.Gui/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Gui/Update/UpdateStrings.cs"] = 2,
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Gui/Program.cs"] = 1,
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Gui/Update/GateRecovery.cs"] = 2,
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Gui/Pages/BuildCodeStrings.cs"] = 2,
        });
}
