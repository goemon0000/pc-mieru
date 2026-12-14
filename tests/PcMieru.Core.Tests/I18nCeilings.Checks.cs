namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Checks/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsChecks
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "Checks",
        ["src/PcMieru.Checks/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Checks/Load/GpuCheckProcedure.cs"] = 7,
            ["src/PcMieru.Checks/Load/GpuLoadTarget.cs"] = 6,
            ["src/PcMieru.Checks/Load/GpuLoadTest.cs"] = 7,
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Checks/Build/BuildRules.cs"] = 1,
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        });
}
