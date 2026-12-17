namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Update/, src/PcMieru.Swap/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsUpdate
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "Update",
        ["src/PcMieru.Update/", "src/PcMieru.Swap/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Update/Transaction/RunnerPlacement.cs"] = 9,
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Swap/Program.cs"] = 1,
            ["src/PcMieru.Update/Launch/SwapApply.cs"] = 3,
            ["src/PcMieru.Update/Transaction/SwapCli.cs"] = 6,
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Update/Bundle/BundleChecker.cs"] = 45,
            ["src/PcMieru.Update/Bundle/BundleFolder.cs"] = 10,
            ["src/PcMieru.Update/Bundle/BundleManifest.cs"] = 21,
            ["src/PcMieru.Update/Bundle/BundleNames.cs"] = 11,
            ["src/PcMieru.Update/Bundle/BundleZip.cs"] = 33, // 27 at the common base; +2 on main (audit of the Update area 12-17, finding 2: two more ReadFailed refusals in Extract and CrossCheck) and +4 on the delta branch (WP5 5b: ExtractSubset), both kept
            ["src/PcMieru.Update/Bundle/DeltaDescriptor.cs"] = 34,
            ["src/PcMieru.Update/Bundle/ZipDirectory.cs"] = 26,
            ["src/PcMieru.Update/Feed/UpdateService.cs"] = 11, // raised from 8 (audit 12-17, finding 1 and 3): "state.json cannot be read" at two refusals, and "cannot be written" before the stage clears
            ["src/PcMieru.Update/Launch/SwapApply.cs"] = 1,
            ["src/PcMieru.Update/Transaction/RunnerHandOff.cs"] = 1,
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Update/Launch/ApplyProtocol.cs"] = 8,
            ["src/PcMieru.Update/Launch/SwapApply.cs"] = 3,
            ["src/PcMieru.Update/Transaction/SwapCli.cs"] = 14,
            ["src/PcMieru.Update/Transaction/TxResult.cs"] = 17,
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        });
}
