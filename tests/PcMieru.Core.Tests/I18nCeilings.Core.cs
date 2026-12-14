namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Core/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsCore
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "Core",
        ["src/PcMieru.Core/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Core/Reporting/KnownProcessData.cs"] = 69,
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Core/Reporting/HardwareLiveSource.cs"] = 4,
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        });
}
