using System.Text.Json.Serialization;
using PcMieru.Wire;

namespace PcMieru.Core.Hardware.Model;

/// <summary>
/// The detail of ONE GPU as the vendor library (NVML or ADLX) gives it, taken by SensorHost only while the app has a detail subscription
/// for that GPU (SPEC-1208 section 3.3). Every field is a <see cref="Value{T}"/> with its own status and source: what the library does not
/// give is Unsupported with the reason, and nothing is ever replaced by 0. There is deliberately no serial number, UUID or asset tag here.
/// Rides on <see cref="SensorFrame.Detail"/>; its own <see cref="SchemaVersion"/> lets a parent refuse a detail it does not understand
/// without throwing the whole frame (and the recording that depends on it) away.
/// </summary>
/// <param name="SchemaVersion">The version of this record (<see cref="CurrentSchemaVersion"/>). A different one is not read.</param>
/// <param name="GpuId">The id of the reading this detail belongs to (<see cref="GpuSensorReading.Id"/>): the adapter LUID, or "nvml:N" / "adlx:N".</param>
/// <param name="Provider">"nvml", "adlx" or "igcl": which library produced the detail. When it changes between two samples the series is cut.</param>
/// <param name="CapturedMonotonicUs">The system-wide monotonic clock in microseconds when the readings were taken (a delayed frame keeps its own time).</param>
/// <param name="IntervalMs">Milliseconds since the previous detail read of this GPU in this process, or 0 for the first one.</param>
/// <param name="PcieMaxScope">What <see cref="PcieMaxGeneration"/> and <see cref="PcieMaxWidth"/> are the maximum of: "link" (the device and the slot together), "device" or "unknown".</param>
public sealed record GpuDetailReading(
    string SchemaVersion,
    string GpuId,
    string Provider,
    long CapturedMonotonicUs,
    int IntervalMs,
    Value<string> Vbios,
    Value<int> PcieGeneration,
    Value<int> PcieWidth,
    Value<int> PcieMaxGeneration,
    Value<int> PcieMaxWidth,
    string PcieMaxScope,
    Value<int> PcieDeviceMaxGeneration,
    Value<double> GpuClockMhz,
    Value<double> MemoryClockMhz,
    Value<string> VramType,
    Value<long> MemoryUsedBytes,
    Value<long> MemoryTotalBytes,
    Value<double> FanTargetPercent,
    Value<double> FanTargetRpm,
    Value<double> FanMeasuredRpm,
    Value<double> GpuPowerWatts,
    Value<double> BoardPowerWatts,
    Value<double> PowerLimitWatts,
    Value<double> TemperatureC,
    Value<double> HotspotC)
{
    public const string CurrentSchemaVersion = "1";

    public const string ScopeLink = "link";
    public const string ScopeDevice = "device";
    public const string ScopeUnknown = "unknown";

    /// <summary>The longest text any field may carry (a VBIOS string is about 20 characters). Longer is not a reading.</summary>
    public const int MaxTextChars = 128;

    /// <summary>The frame says the nominal period of the detail (SPEC: 2 s while a subscription exists).</summary>
    public const int NominalIntervalMs = 2000;
}

/// <summary>The unit a <see cref="GpuDetailItem"/> is shown in. The page picks the number format; the model does not format.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<GpuDetailUnit>))]
public enum GpuDetailUnit
{
    Text,
    Generation,
    Lanes,
    Megahertz,
    Bytes,
    Percent,
    Rpm,
    Watts,
    Celsius,
}

/// <summary>
/// One field of a <see cref="GpuDetailReading"/> flattened for display, always in the same order: a field the library does not give keeps
/// its place and says why. <see cref="Number"/> is set only when the status is Ok (and the unit is not Text).
/// </summary>
public sealed record GpuDetailItem(string Key, GpuDetailUnit Unit, ValueStatus Status, string Source, string? Detail, double? Number, string? Text);

/// <summary>The fixed field list of the GPU detail view and the flattening of a reading into it.</summary>
public static class GpuDetailFields
{
    /// <summary>The keys in display order. A localized label exists for each (<c>gui.gpu.f.&lt;key&gt;</c>).</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        "vbios",
        "pcieGeneration", "pcieWidth", "pcieMaxGeneration", "pcieMaxWidth", "pcieDeviceMaxGeneration",
        "gpuClockMhz", "memoryClockMhz",
        "vramType", "memoryUsedBytes", "memoryTotalBytes",
        "temperatureC", "hotspotC",
        "fanTargetPercent", "fanTargetRpm", "fanMeasuredRpm",
        "gpuPowerWatts", "boardPowerWatts", "powerLimitWatts",
    ];

    /// <summary>Every field of the view with the reason, for a GPU that has no reading (yet, or at all). Same keys, same order.</summary>
    public static IReadOnlyList<GpuDetailItem> Missing(ValueStatus status, string source, string? detail) =>
        [.. Keys.Select(key => new GpuDetailItem(key, UnitOf(key), status, source, detail, null, null))];

    public static GpuDetailUnit UnitOf(string key) => key switch
    {
        "pcieGeneration" or "pcieMaxGeneration" or "pcieDeviceMaxGeneration" => GpuDetailUnit.Generation,
        "pcieWidth" or "pcieMaxWidth" => GpuDetailUnit.Lanes,
        "gpuClockMhz" or "memoryClockMhz" => GpuDetailUnit.Megahertz,
        "memoryUsedBytes" or "memoryTotalBytes" => GpuDetailUnit.Bytes,
        "fanTargetPercent" => GpuDetailUnit.Percent,
        "fanTargetRpm" or "fanMeasuredRpm" => GpuDetailUnit.Rpm,
        "gpuPowerWatts" or "boardPowerWatts" or "powerLimitWatts" => GpuDetailUnit.Watts,
        "temperatureC" or "hotspotC" => GpuDetailUnit.Celsius,
        _ => GpuDetailUnit.Text,
    };

    /// <summary>All fields of a reading in <see cref="Keys"/> order.</summary>
    public static IReadOnlyList<GpuDetailItem> Items(GpuDetailReading r)
    {
        var maxNote = r.PcieMaxScope switch
        {
            GpuDetailReading.ScopeLink => "link maximum (the device and the slot together)",
            GpuDetailReading.ScopeDevice => "device maximum",
            _ => null,
        };
        return
        [
            Text("vbios", r.Vbios),
            Num("pcieGeneration", Conv(r.PcieGeneration, static v => (double)v), null),
            Num("pcieWidth", Conv(r.PcieWidth, static v => (double)v), null),
            Num("pcieMaxGeneration", Conv(r.PcieMaxGeneration, static v => (double)v), maxNote),
            Num("pcieMaxWidth", Conv(r.PcieMaxWidth, static v => (double)v), maxNote),
            Num("pcieDeviceMaxGeneration", Conv(r.PcieDeviceMaxGeneration, static v => (double)v), "device maximum"),
            Num("gpuClockMhz", r.GpuClockMhz, null),
            Num("memoryClockMhz", r.MemoryClockMhz, null),
            Text("vramType", r.VramType),
            Num("memoryUsedBytes", Conv(r.MemoryUsedBytes, static v => (double)v), null),
            Num("memoryTotalBytes", Conv(r.MemoryTotalBytes, static v => (double)v), null),
            Num("temperatureC", r.TemperatureC, null),
            Num("hotspotC", r.HotspotC, null),
            Num("fanTargetPercent", r.FanTargetPercent, null),
            Num("fanTargetRpm", r.FanTargetRpm, null),
            Num("fanMeasuredRpm", r.FanMeasuredRpm, null),
            Num("gpuPowerWatts", r.GpuPowerWatts, null),
            Num("boardPowerWatts", r.BoardPowerWatts, null),
            Num("powerLimitWatts", r.PowerLimitWatts, null),
        ];
    }

    /// <summary>A number of another type as a double, keeping the status, source and note (Value.Map would drop the note of an Ok value).</summary>
    private static Value<double> Conv<T>(Value<T> v, Func<T, double> convert) =>
        v.TryGet(out var data) ? new Value<double>(convert(data), ValueStatus.Ok, v.Source, v.Detail) : new Value<double>(default, v.Status, v.Source, v.Detail);

    private static GpuDetailItem Text(string key, Value<string> v) =>
        new(key, GpuDetailUnit.Text, v.Status, v.Source, v.Detail, null, v.Status == ValueStatus.Ok ? v.Data : null);

    private static GpuDetailItem Num(string key, Value<double> v, string? note) =>
        new(key, UnitOf(key), v.Status, v.Source, v.Detail ?? (v.Status == ValueStatus.Ok ? note : null), v.Status == ValueStatus.Ok ? v.Data : null, null);
}
