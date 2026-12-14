namespace PcMieru.Core.Tests;

/// <summary>Ceilings of the i18n guard for src/PcMieru.Core/Hardware/. Only lower these numbers (see I18nGuardTests). Keys are repo-relative paths; a file that is not listed has a ceiling of 0.</summary>
internal static class I18nCeilingsCoreHardware
{
    public static readonly I18nAreaCeilings Ceilings = new(
        "CoreHardware",
        ["src/PcMieru.Core/Hardware/"],
        Japanese: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Core/Hardware/Display/DisplayProtection.cs"] = 1,
        },
        WindowExits: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        Diagnostics: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["src/PcMieru.Core/Hardware/Collectors/AudioCollector.cs"] = 7,
            ["src/PcMieru.Core/Hardware/Collectors/BatteryCollector.cs"] = 14,
            ["src/PcMieru.Core/Hardware/Collectors/CpuCollector.cs"] = 8,
            ["src/PcMieru.Core/Hardware/Collectors/CpuIdDetails.cs"] = 2,
            ["src/PcMieru.Core/Hardware/Collectors/CpuStaticDetails.cs"] = 3,
            ["src/PcMieru.Core/Hardware/Collectors/DisplayCollector.cs"] = 19,
            ["src/PcMieru.Core/Hardware/Collectors/FirmwareStaticDetails.cs"] = 5,
            ["src/PcMieru.Core/Hardware/Collectors/GpuCollector.cs"] = 14,
            ["src/PcMieru.Core/Hardware/Collectors/NetworkCollector.cs"] = 16,
            ["src/PcMieru.Core/Hardware/Collectors/OsCollector.cs"] = 11,
            ["src/PcMieru.Core/Hardware/Collectors/PciLink.cs"] = 1,
            ["src/PcMieru.Core/Hardware/Collectors/SmbiosCollectors.cs"] = 5,
            ["src/PcMieru.Core/Hardware/Collectors/StorageCollector.cs"] = 5,
            ["src/PcMieru.Core/Hardware/Collectors/StorageHealthReader.cs"] = 7,
            ["src/PcMieru.Core/Hardware/Collectors/StorageInspectionReader.cs"] = 1,
            ["src/PcMieru.Core/Hardware/Collectors/UsbCollector.cs"] = 11,
            ["src/PcMieru.Core/Hardware/Model/GpuDetail.cs"] = 1,
            ["src/PcMieru.Core/Hardware/Native/Probe.cs"] = 2,
            ["src/PcMieru.Core/Hardware/RealHardwareProvider.cs"] = 2,
            ["src/PcMieru.Core/Hardware/Sensors/GpuDetailMapper.cs"] = 13,
            ["src/PcMieru.Core/Hardware/Sensors/GpuSensorMerge.cs"] = 1,
            ["src/PcMieru.Core/Hardware/Sensors/IgclPath.cs"] = 3,
            ["src/PcMieru.Core/Hardware/Sensors/SensorHostClient.cs"] = 3,
            ["src/PcMieru.Core/Hardware/Sensors/SensorMapping.cs"] = 3,
            ["src/PcMieru.Core/Hardware/Storage/HealthParsers.cs"] = 12,
        },
        Pairs: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        },
        TodoTable: new Dictionary<string, int>(StringComparer.Ordinal)
        {
        });
}
