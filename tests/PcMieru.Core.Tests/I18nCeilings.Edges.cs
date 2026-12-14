namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Wire/, src/PcMieru.SensorHost/, src/PcMieru.Helper/, src/PcMieru.NetMeter/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsEdges
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "Edges",
        ["src/PcMieru.Wire/", "src/PcMieru.SensorHost/", "src/PcMieru.Helper/", "src/PcMieru.NetMeter/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Wire/Gate/GateFile.cs"] = 2,
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.SensorHost/DisplayProtectionProbe.cs"] = 1,
            ["src/PcMieru.SensorHost/GpuSampler.cs"] = 18,
            ["src/PcMieru.SensorHost/OpmOutput.cs"] = 4,
            ["src/PcMieru.SensorHost/PlayReadyProbe.cs"] = 2,
            ["src/PcMieru.SensorHost/Program.cs"] = 3,
            ["src/PcMieru.Wire/Gate/InstallGate.cs"] = 22,
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        });
}
