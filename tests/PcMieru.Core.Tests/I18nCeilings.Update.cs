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
            ["src/PcMieru.Update/Bundle/BundleZip.cs"] = 31,
            ["src/PcMieru.Update/Bundle/DeltaDescriptor.cs"] = 34,
            ["src/PcMieru.Update/Bundle/ZipDirectory.cs"] = 26,
            ["src/PcMieru.Update/Feed/UpdateService.cs"] = 8,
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
