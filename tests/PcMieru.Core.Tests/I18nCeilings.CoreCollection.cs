namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Core/Collection/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsCoreCollection
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "CoreCollection",
        ["src/PcMieru.Core/Collection/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Core/Collection/AggregateSnapshotSource.cs"] = 4,
            ["src/PcMieru.Core/Collection/GpuSampler.cs"] = 8,
            ["src/PcMieru.Core/Collection/GpuSensorCache.cs"] = 4,
            ["src/PcMieru.Core/Collection/IconExtractor.cs"] = 6,
            ["src/PcMieru.Core/Collection/NicSampler.cs"] = 5,
            ["src/PcMieru.Core/Collection/PdhSystemSampler.cs"] = 10,
            ["src/PcMieru.Core/Collection/ProcessAccess.cs"] = 21,
            ["src/PcMieru.Core/Collection/ProcessGrouping.cs"] = 5,
            ["src/PcMieru.Core/Collection/ProcessIcons.cs"] = 4,
            ["src/PcMieru.Core/Collection/ProcessMetadataProvider.cs"] = 15,
            ["src/PcMieru.Core/Collection/SignatureVerifier.cs"] = 3,
            ["src/PcMieru.Core/Collection/SystemCpuSampler.cs"] = 2,
            ["src/PcMieru.Core/Collection/VersionInfoReader.cs"] = 1,
            ["src/PcMieru.Core/Collection/WindowsSnapshotSource.cs"] = 3,
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        });
}
