namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Link/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsLink
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "Link",
        ["src/PcMieru.Link/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        });
}
