using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>Builders for GPU detail readings and the raw vendor numbers behind them, shared by the detail model, mapper, client and session tests.</summary>
internal static class GpuDetailFixtures
{
    public const string Src = "test";
    public const string Luid = "luid_0x00000000_0x0001a2b3";

    /// <summary>A reading whose every field was read. Override a field with a <c>with</c> expression to make it missing.</summary>
    public static GpuDetailReading Reading(string id = Luid, long capturedUs = 5_000_000, string provider = "nvml", int intervalMs = 2000) =>
        new(
            GpuDetailReading.CurrentSchemaVersion,
            id,
            provider,
            capturedUs,
            intervalMs,
            Value.Ok("98.05.28.00.9b", Src),
            Value.Ok(4, Src),
            Value.Ok(16, Src),
            Value.Ok(5, Src),
            Value.Ok(16, Src),
            GpuDetailReading.ScopeLink,
            Value.Ok(5, Src),
            Value.Ok(2610.0, Src),
            Value.Ok(14000.0, Src),
            Value.Ok("GDDR7", Src),
            Value.Ok(3L * 1024 * 1024 * 1024, Src),
            Value.Ok(12L * 1024 * 1024 * 1024, Src),
            Value.Ok(35.0, Src),
            Value.Ok(1050.0, Src),
            Value.Unsupported<double>(Src, "no measured fan"),
            Value.Ok(175.0, Src),
            Value.Unsupported<double>(Src, "no board power"),
            Value.Ok(250.0, Src),
            Value.Ok(60.0, Src),
            Value.Unsupported<double>(Src, "no hotspot"));

    /// <summary>NVML numbers that were all read (code 0).</summary>
    public static NvmlLive OkLive() =>
        new(
            TemperatureC: VendorNumber.Of(61),
            GraphicsMhz: VendorNumber.Of(2610),
            MemoryMhz: VendorNumber.Of(14000),
            PowerW: VendorNumber.Of(180),
            PowerLimitW: VendorNumber.Of(250),
            FanPercent: VendorNumber.Of(40),
            UtilizationPercent: VendorNumber.Of(12),
            MemoryUsedBytes: VendorNumber.Of(3_000_000_000),
            MemoryTotalBytes: VendorNumber.Of(12_000_000_000),
            PcieGeneration: VendorNumber.Of(4),
            PcieWidth: VendorNumber.Of(16),
            ClocksEventReasons: VendorMask.Of(0));

    public static NvmlStatic OkStatic() =>
        new(
            Vbios: VendorText.Of("98.05.28.00.9b"),
            PcieMaxGeneration: VendorNumber.Of(5),
            PcieMaxWidth: VendorNumber.Of(16),
            PowerLimitMinW: VendorNumber.Of(175),
            PowerLimitMaxW: VendorNumber.Of(300),
            PowerLimitDefaultW: VendorNumber.Of(250),
            TemperatureSlowdownC: VendorNumber.Of(88));

    public static NvmlDetailExtra OkExtra() => new(VendorNumber.Of(1050), VendorNumber.Of(5));

    public static AdlxDetailRaw OkAdlx() =>
        new(
            GraphicsMhz: VendorNumber.Of(2400),
            MemoryMhz: VendorNumber.Of(2250),
            TemperatureC: VendorNumber.Of(55),
            HotspotC: VendorNumber.Of(72),
            GpuPowerW: VendorNumber.Of(150),
            BoardPowerW: VendorNumber.Of(210),
            FanRpm: VendorNumber.Of(1400),
            BiosVersion: VendorText.Of("022.001.002.008"),
            VramType: VendorText.Of("GDDR6"));

    public static GpuDetailItem Item(GpuDetailReading reading, string key) => GpuDetailFields.Items(reading).Single(i => i.Key == key);
}
