using PcMieru.Core.Hardware.Model;

namespace PcMieru.Core.Hardware.Sensors;

/// <summary>
/// What ADLX gave for the detail view of one GPU, as raw vendor numbers with their result codes (SensorHost fills it, this file maps it, so
/// the mapping is tested without the AMD driver). Board power and "GPU power" are kept apart: they are not the same thing.
/// </summary>
internal sealed record AdlxDetailRaw(
    VendorNumber GraphicsMhz,
    VendorNumber MemoryMhz,
    VendorNumber TemperatureC,
    VendorNumber HotspotC,
    VendorNumber GpuPowerW,
    VendorNumber BoardPowerW,
    VendorNumber FanRpm);

/// <summary>
/// What IGCL gave for the detail view of one GPU, as raw numbers with their result codes (SensorHost fills it, <see cref="GpuDetailMapper.FromIgcl"/>
/// maps it, so the mapping is tested without Intel's driver). Power is already in watts (energy counter delta, or the sustained limit in
/// milliwatts divided by 1000); a code of this app (<see cref="IgclResult.NoneListed"/> and the like) says why a value is missing.
/// </summary>
internal sealed record IgclDetailRaw(
    VendorNumber PcieGeneration,
    VendorNumber PcieWidth,
    VendorNumber PcieMaxGeneration,
    VendorNumber PcieMaxWidth,
    VendorNumber GpuMhz,
    VendorNumber MemoryMhz,
    VendorNumber TemperatureC,
    VendorNumber FanRpm,
    VendorNumber GpuPowerW,
    VendorNumber PowerLimitW,
    VendorText VramType,
    VendorNumber MemoryUsedBytes,
    VendorNumber MemoryTotalBytes);

/// <summary>
/// Turns one GPU's vendor numbers into a <see cref="GpuDetailReading"/>. The rules are the sensor frame's: a reading that did not happen is
/// Unsupported/Denied/Timeout/Error with the reason, an impossible number is an Error, and nothing is replaced by zero. Each vendor value
/// goes into the field that says what it is: a TARGET fan speed never lands in the measured field, board power, chip power and the limit are
/// three fields, and the NVML GPU temperature is never copied into the hotspot.
/// </summary>
internal static class GpuDetailMapper
{
    private const string NvmlProvider = "nvml";
    private const string AdlxProvider = "adlx";
    internal const string IgclProvider = "igcl";

    public static GpuDetailReading FromNvml(string gpuId, NvmlLive live, NvmlStatic fixedValues, NvmlDetailExtra extra, long capturedMonotonicUs, int intervalMs)
    {
        const VendorApi A = VendorApi.Nvml;
        return new GpuDetailReading(
            GpuDetailReading.CurrentSchemaVersion,
            gpuId,
            NvmlProvider,
            capturedMonotonicUs,
            intervalMs,
            BoundedText(A, fixedValues.Vbios, "nvml:nvmlDeviceGetVbiosVersion"),
            SensorMapping.Integer(A, live.PcieGeneration.Number, live.PcieGeneration.Code, "nvml:nvmlDeviceGetCurrPcieLinkGeneration", 1, 7),
            SensorMapping.Integer(A, live.PcieWidth.Number, live.PcieWidth.Code, "nvml:nvmlDeviceGetCurrPcieLinkWidth", 1, 32),
            SensorMapping.Integer(A, fixedValues.PcieMaxGeneration.Number, fixedValues.PcieMaxGeneration.Code, "nvml:nvmlDeviceGetMaxPcieLinkGeneration", 1, 7),
            SensorMapping.Integer(A, fixedValues.PcieMaxWidth.Number, fixedValues.PcieMaxWidth.Code, "nvml:nvmlDeviceGetMaxPcieLinkWidth", 1, 32),
            GpuDetailReading.ScopeLink,
            SensorMapping.Integer(A, extra.PcieDeviceMaxGeneration.Number, extra.PcieDeviceMaxGeneration.Code, "nvml:nvmlDeviceGetGpuMaxPcieLinkGeneration", 1, 7),
            SensorMapping.Number(A, live.GraphicsMhz.Number, live.GraphicsMhz.Code, "nvml:nvmlDeviceGetClockInfo", 0, 10_000),
            SensorMapping.Number(A, live.MemoryMhz.Number, live.MemoryMhz.Code, "nvml:nvmlDeviceGetClockInfo", 0, 50_000),
            Value.Unsupported<string>("nvml", "NVML does not report the memory type"),
            SensorMapping.Bytes(A, live.MemoryUsedBytes.Number, live.MemoryUsedBytes.Code, "nvml:nvmlDeviceGetMemoryInfo"),
            SensorMapping.Bytes(A, live.MemoryTotalBytes.Number, live.MemoryTotalBytes.Code, "nvml:nvmlDeviceGetMemoryInfo"),
            SensorMapping.NumberNote(A, live.FanPercent.Number, live.FanPercent.Code, "nvml:nvmlDeviceGetFanSpeed", 0, 100, "fan 0 only (a card with more fans is not read for them); target: the speed the driver asks of the fan, in percent of its top speed (not measured); 0 can mean the fans stopped at low load"),
            SensorMapping.NumberNote(A, extra.FanTargetRpm.Number, extra.FanTargetRpm.Code, "nvml:nvmlDeviceGetFanSpeedRPM", 0, 30_000, "fan 0 only (a card with more fans is not read for them); target: the speed the driver asks of the fan (not measured)"),
            Value.Unsupported<double>("nvml", "NVIDIA's driver does not report a measured fan speed"),
            SensorMapping.NumberNote(A, live.PowerW.Number, live.PowerW.Code, "nvml:nvmlDeviceGetPowerUsage", 0, 2000, "the driver's power draw of the GPU and its circuitry"),
            Value.Unsupported<double>("nvml:nvmlDeviceGetPowerUsage", "NVML does not say that its power value is the whole board's"),
            SensorMapping.NumberNote(A, live.PowerLimitW.Number, live.PowerLimitW.Code, "nvml:nvmlDeviceGetEnforcedPowerLimit", 0, 2000, "the limit in force now"),
            SensorMapping.Number(A, live.TemperatureC.Number, live.TemperatureC.Code, "nvml:nvmlDeviceGetTemperature", -50, 150),
            Value.Unsupported<double>("nvml", "NVML does not report a hotspot temperature"));
    }

    public static GpuDetailReading FromAdlx(string gpuId, AdlxDetailRaw raw, long capturedMonotonicUs, int intervalMs)
    {
        const VendorApi A = VendorApi.Adlx;
        const string None = "adlx";
        const string NoLink = "ADLX gives the PCIe bus type only, not the link generation or width";
        // IADLXGPU::VRAMType and ::BIOSInfo are not read: their vtable slots could not be confirmed against a pinned ADLX SDK, and a wrong slot
        // is an access violation that would end SensorHost. Re-enable only after checking the declaration order of IADLXGPU in that SDK.
        const string AbiUnconfirmed = "adlx-abi-unconfirmed: the ADLX call for this text is not made until its layout is confirmed";
        return new GpuDetailReading(
            GpuDetailReading.CurrentSchemaVersion,
            gpuId,
            AdlxProvider,
            capturedMonotonicUs,
            intervalMs,
            Value.Unsupported<string>(None, AbiUnconfirmed),
            Value.Unsupported<int>(None, NoLink),
            Value.Unsupported<int>(None, NoLink),
            Value.Unsupported<int>(None, NoLink),
            Value.Unsupported<int>(None, NoLink),
            GpuDetailReading.ScopeUnknown,
            Value.Unsupported<int>(None, NoLink),
            SensorMapping.Number(A, raw.GraphicsMhz.Number, raw.GraphicsMhz.Code, "adlx:GPUClockSpeed", 0, 10_000),
            SensorMapping.Number(A, raw.MemoryMhz.Number, raw.MemoryMhz.Code, "adlx:GPUVRAMClockSpeed", 0, 50_000),
            Value.Unsupported<string>(None, AbiUnconfirmed),
            Value.Unsupported<long>(None, "memory use is read from the Windows counters for AMD GPUs"),
            Value.Unsupported<long>(None, "memory size is read from the Windows counters for AMD GPUs"),
            Value.Unsupported<double>(None, "ADLX gives the measured fan speed in rpm only, not a target"),
            Value.Unsupported<double>(None, "ADLX gives the measured fan speed in rpm only, not a target"),
            SensorMapping.NumberNote(A, raw.FanRpm.Number, raw.FanRpm.Code, "adlx:GPUFanSpeed", 0, 30_000, "reported by the AMD driver in rpm (ADLX); not confirmed as a measurement"),
            SensorMapping.NumberNote(A, raw.GpuPowerW.Number, raw.GpuPowerW.Code, GpuPowerSource.DriverReport, 0, 2000, "the AMD driver's GPU power value; whether it is the chip's or the board's is not known"),
            SensorMapping.NumberNote(A, raw.BoardPowerW.Number, raw.BoardPowerW.Code, "adlx:GPUTotalBoardPower", 0, 2000, "power of the whole board"),
            Value.Unsupported<double>(None, "ADLX monitoring does not give the power limit"),
            SensorMapping.Number(A, raw.TemperatureC.Number, raw.TemperatureC.Code, "adlx:GPUTemperature", -50, 150),
            SensorMapping.Number(A, raw.HotspotC.Number, raw.HotspotC.Code, "adlx:GPUHotspotTemperature", -50, 200));
    }

    /// <summary>
    /// IGCL's detail. Every number comes from a call whose structure is pinned to Intel's header (see <see cref="IgclAbi"/>); a value IGCL
    /// does not document stays Unsupported with a reason that says so, and a driver's own "not known" (a negative number) is Unsupported too,
    /// never shown as a number.
    /// </summary>
    public static GpuDetailReading FromIgcl(string gpuId, IgclDetailRaw raw, long capturedMonotonicUs, int intervalMs)
    {
        const VendorApi A = VendorApi.Igcl;
        const string None = "igcl";
        // ctl_device_adapter_properties_t has no VBIOS text in the structures this app pins; no other call for it is made until it is confirmed
        // on Intel hardware (a wrong layout is an access violation that would end SensorHost).
        const string AbiUnconfirmed = "igcl-abi-unconfirmed: no IGCL call for this text is made until its layout is confirmed on Intel hardware";
        const string NoTarget = "IGCL gives one fan speed; it is not read as a target";
        const string FanNote = "fan 0 only (a card with more fans is not read for them); the header calls it the current speed of the fan (-1 means it cannot be measured)";
        static VendorNumber Known(VendorNumber n) => n.Ok && n.Number < 0 ? VendorNumber.Failed(IgclResult.ValueUnknown) : n;
        // A link generation or width of 0 (or less) is the driver saying "not known", not a link of nothing: Unknown, never an out-of-range error.
        static VendorNumber KnownLink(VendorNumber n) => n.Ok && n.Number <= 0 ? VendorNumber.Failed(IgclResult.ValueUnknown) : n;
        // The header does not say whether the one power domain is the chip or the whole board, and the spec forbids substituting one for the other:
        // the power is not shown, and the energy counter is not read for it (the reason below).
        const string PowerScope = "igcl-power-scope-unconfirmed: IGCL does not say whether its power domain is the chip or the whole board, so no power is shown as the GPU power";

        var pcieGeneration = KnownLink(raw.PcieGeneration);
        var pcieWidth = KnownLink(raw.PcieWidth);
        var pcieMaxGeneration = KnownLink(raw.PcieMaxGeneration);
        var pcieMaxWidth = KnownLink(raw.PcieMaxWidth);
        var gpuMhz = Known(raw.GpuMhz);
        var memoryMhz = Known(raw.MemoryMhz);
        var fanRpm = Known(raw.FanRpm);
        return new GpuDetailReading(
            GpuDetailReading.CurrentSchemaVersion,
            gpuId,
            IgclProvider,
            capturedMonotonicUs,
            intervalMs,
            Value.Unsupported<string>(None, AbiUnconfirmed),
            SensorMapping.Integer(A, pcieGeneration.Number, pcieGeneration.Code, "igcl:ctlPciGetState", 1, 7),
            SensorMapping.Integer(A, pcieWidth.Number, pcieWidth.Code, "igcl:ctlPciGetState", 1, 32),
            SensorMapping.Integer(A, pcieMaxGeneration.Number, pcieMaxGeneration.Code, "igcl:ctlPciGetProperties", 1, 7),
            SensorMapping.Integer(A, pcieMaxWidth.Number, pcieMaxWidth.Code, "igcl:ctlPciGetProperties", 1, 32),
            GpuDetailReading.ScopeDevice,
            SensorMapping.Integer(A, pcieMaxGeneration.Number, pcieMaxGeneration.Code, "igcl:ctlPciGetProperties", 1, 7),
            SensorMapping.Number(A, gpuMhz.Number, gpuMhz.Code, "igcl:ctlFrequencyGetState(gpu)", 0, 10_000),
            SensorMapping.Number(A, memoryMhz.Number, memoryMhz.Code, "igcl:ctlFrequencyGetState(memory)", 0, 50_000),
            SensorMapping.Text(A, raw.VramType.Text, raw.VramType.Code, "igcl:ctlMemoryGetProperties"),
            SensorMapping.Bytes(A, raw.MemoryUsedBytes.Number, raw.MemoryUsedBytes.Code, "igcl:ctlMemoryGetState"),
            SensorMapping.Bytes(A, raw.MemoryTotalBytes.Number, raw.MemoryTotalBytes.Code, "igcl:ctlMemoryGetState"),
            Value.Unsupported<double>(None, NoTarget),
            Value.Unsupported<double>(None, NoTarget),
            SensorMapping.NumberNote(A, fanRpm.Number, fanRpm.Code, "igcl:ctlFanGetState", 0, 30_000, FanNote),
            Value.Unsupported<double>(None, PowerScope),
            Value.Unsupported<double>(None, "IGCL does not say that its power domain is the whole board"),
            SensorMapping.NumberNote(A, raw.PowerLimitW.Number, raw.PowerLimitW.Code, "igcl:ctlPowerGetLimits", 0, 2000, "the sustained limit of the one power domain IGCL lists, when it is enabled (which part of the board that domain is, is not confirmed)"),
            SensorMapping.NumberNote(A, raw.TemperatureC.Number, raw.TemperatureC.Code, "igcl:ctlTemperatureGetState", -50, 150, "the GPU's own sensor (the highest, when there are several)"),
            Value.Unsupported<double>(None, "the app reads IGCL's GPU temperature sensor only; no hotspot is claimed"));
    }

    /// <summary>A detail for a GPU the library cannot read at all (not listed, library missing): every field says the same reason, in the same place.</summary>
    public static GpuDetailReading Unavailable(string gpuId, string provider, ValueStatus status, string source, string reason, long capturedMonotonicUs, int intervalMs)
    {
        Value<T> Gone<T>() => Value.Missing<T>(status, source, reason);
        return new GpuDetailReading(
            GpuDetailReading.CurrentSchemaVersion,
            gpuId,
            provider is NvmlProvider or AdlxProvider or IgclProvider ? provider : NvmlProvider,
            capturedMonotonicUs,
            intervalMs,
            Gone<string>(),
            Gone<int>(),
            Gone<int>(),
            Gone<int>(),
            Gone<int>(),
            GpuDetailReading.ScopeUnknown,
            Gone<int>(),
            Gone<double>(),
            Gone<double>(),
            Gone<string>(),
            Gone<long>(),
            Gone<long>(),
            Gone<double>(),
            Gone<double>(),
            Gone<double>(),
            Gone<double>(),
            Gone<double>(),
            Gone<double>(),
            Gone<double>(),
            Gone<double>());
    }

    /// <summary>
    /// The sources of a detail's fields as one comparable text, so a history that draws a series can cut it where the current-value source
    /// changed (the same field read from another library or another function is not the same series).
    /// </summary>
    public static IReadOnlySet<string> ChangedSources(GpuDetailReading? previous, GpuDetailReading next)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        if (previous is null)
        {
            return changed;
        }

        var before = GpuDetailFields.Items(previous);
        var after = GpuDetailFields.Items(next);
        for (var i = 0; i < before.Count && i < after.Count; i++)
        {
            if (!string.Equals(before[i].Source, after[i].Source, StringComparison.Ordinal))
            {
                changed.Add(after[i].Key);
            }
        }

        return changed;
    }

    private static Value<string> BoundedText(VendorApi api, VendorText text, string source)
    {
        var value = SensorMapping.Text(api, text.Text, text.Code, source);
        return value.Data is { Length: > GpuDetailReading.MaxTextChars }
            ? Value.Failed<string>(source, "the driver returned a text far longer than any reading")
            : value;
    }
}
