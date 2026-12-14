namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Cli/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsCli
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "Cli",
        ["src/PcMieru.Cli/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Cli/Mcp/WindowsAdminGuidanceTool.cs"] = 2,
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Cli/Program.cs"] = 1,
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Cli/CliLabels.cs"] = 187,
            ["src/PcMieru.Cli/Mcp/WindowsAdminGuidanceTool.cs"] = 7,
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        });
}
