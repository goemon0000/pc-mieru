using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PcMieru.Core.Collection;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Core.Hardware;

/// <summary>Projects only the detail fields that are part of the MCP response.</summary>
internal sealed partial class HardwareDetailFields
{
    public JsonObject Fields { get; } = new();

    private static readonly HashSet<string> CpuKeys = new(StringComparer.Ordinal)
    {
        "vendor", "name", "family", "model", "stepping", "cpuGeneration", "microarchitecture",
        "cpuidBaseMhz", "cpuidMaxMhz", "cpuidReferenceMhz", "baseClockMhz", "socket", "smbiosMaxMhz",
        "smbiosExternalMhz", "packageCount", "physicalCores", "logicalProcessors", "smtCores", "processorGroups",
        "efficiencyClasses", "l1DataBytes", "l1InstructionBytes", "l2StaticBytes", "l3StaticBytes",
    };

    private static readonly HashSet<string> MemoryKeys = new(StringComparer.Ordinal)
    {
        "declaredMemoryDevices", "installedMemoryDevices", "spdTimings", "xmpProfiles", "expoProfiles",
        "activeTimings", "activeMemoryProfile", "slot", "bankLocator", "memoryOccupied", "capacityBytes",
        "type", "formFactor", "ranks", "manufacturer", "partNumber", "ratedSpeedMtPerSec", "setSpeedMtPerSec",
        "minStaticMillivolts", "maxStaticMillivolts", "configuredStaticMillivolts",
    };

    private static readonly HashSet<string> BoardKeys = new(StringComparer.Ordinal)
    {
        "manufacturer", "product", "revision", "biosVendor", "biosVersion", "biosDate",
    };

    public static HardwareDetailFields StaticParts(HardwareCategory category, StaticPartDetails details,
        StaticPartSection? slot = null, bool unmappedSocket = false)
    {
        var result = new HardwareDetailFields();
        var keys = category switch
        {
            HardwareCategory.Cpu => CpuKeys,
            HardwareCategory.Memory => MemoryKeys,
            _ => BoardKeys,
        };
        foreach (var field in details.Fields.Concat(slot?.Fields ?? []))
        {
            if (keys.Contains(field.Key))
            {
                result.AddStatic(field.Key, field.Value, unmappedSocket && field.Key != "packageCount");
            }
        }

        if (category == HardwareCategory.Cpu)
        {
            foreach (var section in details.Sections)
            {
                foreach (var field in section.Fields)
                {
                    if (CpuSectionKey(section.Id, field.Key))
                    {
                        result.AddStatic(section.Id + "." + field.Key.Replace(" #", ".", StringComparison.Ordinal),
                            field.Value, unmappedSocket);
                    }
                }
            }
        }

        return result;
    }

    private static bool CpuSectionKey(string section, string key) => section switch
    {
        "isaCpu" or "isaOs" or "isaProcess" => key is "SSE" or "SSE2" or "SSE3" or "SSSE3" or "SSE4.1"
            or "SSE4.2" or "POPCNT" or "LZCNT" or "BMI1" or "BMI2" or "PCLMULQDQ" or "AES-NI" or "AVX"
            or "AVX2" or "FMA3" or "AVX-VNNI" or "AVX-512F" or "AVX-512BW" or "AVX-512CD"
            or "AVX-512DQ" or "AVX-512VL" or "AVX-512VBMI",
        "topology" => IndexedKey(key, "groupLogicalCpus") || IndexedKey(key, "coreLogicalCpus") || IndexedKey(key, "efficiencyClass"),
        "l1Data" or "l1Instruction" or "l2Static" or "l3Static" =>
            IndexedKey(key, "cacheSizeBytes") || IndexedKey(key, "cacheLineBytes") || IndexedKey(key, "cacheSharing"),
        _ => false,
    };

    private static bool IndexedKey(string key, string name) => key == name ||
        (key.StartsWith(name + " #", StringComparison.Ordinal) && key.Length > name.Length + 2
            && key.AsSpan(name.Length + 2).IndexOfAnyExceptInRange('0', '9') < 0);

    private void AddStatic(string key, Value<StaticPartData> value, bool unmapped)
    {
        var data = value.Data;
        JsonNode? scalar = data?.Text is { } text ? JsonValue.Create(text)
            : data?.Int32 is { } i ? JsonValue.Create(i)
            : data?.Int64 is { } l ? JsonValue.Create(l)
            : data?.Boolean is { } b ? JsonValue.Create(b) : null;
        AddField(key, unmapped ? ValueStatus.Unsupported : value.Status, value.Source, scalar,
            unmapped ? "socketMappingUnavailable" : value.Detail);
    }

    public void Add<T>(string key, Value<T> value, DateTimeOffset? taken = null, double? interval = null, string? quality = null)
    {
        JsonNode? scalar = value.Data switch
        {
            string s => JsonValue.Create(s),
            int i => JsonValue.Create(i),
            long l => JsonValue.Create(l),
            double d when double.IsFinite(d) => JsonValue.Create(d),
            bool b => JsonValue.Create(b),
            _ => null,
        };
        AddField(key, value.Status, value.Source, scalar, value.Detail, taken, interval, quality);
    }

    public void Add(string key, CpuLiveValue value) =>
        Add(key, value.Measurement, value.CollectedUtc, value.IntervalMs, value.Quality);

    public void AddField(string key, ValueStatus status, string source, JsonNode? value, string? detail = null,
        DateTimeOffset? taken = null, double? interval = null, string? quality = null)
    {
        // Some Windows IDs survive the shared text redactor. Hardware model strings may contain slashes, but a
        // path/instance identifier or UUID in a reported model/version/slot must never leave this projection.
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && SensitiveText().IsMatch(text))
        {
            value = JsonValue.Create("<redacted>");
        }

        if (status == ValueStatus.Ok && value is null)
        {
            status = ValueStatus.Error;
        }

        var reading = new JsonObject
        {
            ["status"] = StatusName(status),
            ["source"] = SourceName(key, source),
        };
        if (status == ValueStatus.Ok)
        {
            reading["value"] = value;
        }

        var reason = Reason(status, detail);
        if (reason is not null)
        {
            reading["detail"] = reason;
        }

        var field = new JsonObject { ["reading"] = reading };
        if (taken is { } utc)
        {
            field["takenAtUtc"] = utc.UtcDateTime;
        }
        if (interval is > 0 and < double.PositiveInfinity)
        {
            field["intervalMs"] = interval.Value;
        }
        if (quality == "estimated" && status == ValueStatus.Ok)
        {
            field["quality"] = "estimated";
        }
        Fields[key] = field;
    }

    // A status outside the enum (a cast from a bad number) is "error", the same as Value<T> on the wire and Strings.Status; ToString() would give "7".
    internal static string StatusName(ValueStatus status) =>
        Enum.IsDefined(status) ? JsonNamingPolicy.CamelCase.ConvertName(status.ToString()) : JsonNamingPolicy.CamelCase.ConvertName(nameof(ValueStatus.Error));

    // Only fixed identifiers leave this boundary. Native messages and counter/registry paths are not output.
    private static string SourceName(string key, string source)
    {
        if (key == "kind" && source is GpuCollector.SoftwareKindSource or GpuCollector.HybridDiscreteKindSource
            or GpuCollector.HybridIntegratedKindSource or GpuCollector.InferredKindSource)
        {
            return source;
        }

        var prefix = (source ?? "").Split(':', 2)[0].ToLowerInvariant();
        return prefix switch
        {
            "smbios" when source is "smbios:type0" or "smbios:type2" or "smbios:type4" or "smbios:type16" or "smbios:type17" => source,
            "cpuid + published cpu identification" => "cpuidIdentification",
            "cpuid + winapi" => "cpuidAndWindows",
            ".net intrinsics" => "dotnetIntrinsics",
            "winapi" when source == "winapi:GetFirmwareType" => "windowsFirmwareType",
            "pdh gpu adapter memory" => "pdhGpuAdapterMemory",
            "acpi" or "wmi" => "wmiAcpi",
            "cpuid" or "smbios" or "winapi" or "dxgi" or "d3dkmt" or "setupapi" or "sensorhost"
                or "nvml" or "adlx" or "igcl" or "pdh" or "registry" or "fake" or "none" => prefix,
            _ => "hardware",
        };
    }

    private static string? Reason(ValueStatus status, string? detail) => detail switch
    {
        FirmwareStaticDetails.SpdUnavailable or FirmwareStaticDetails.ActiveTimingsUnavailable or FirmwareStaticDetails.ActiveProfileUnavailable => detail,
        "mapping" or "baseline" or "invalidSample" or "counterMissing" or "packageMissing" or "nominal"
            or "socketMappingUnavailable" or "dtsUnavailable" or "instantaneousClock" or "currentMultiplier"
            or "spdUnavailable" or "deviceMaximum" or "linkMaximum" or "vendorDeviceScope"
            or "liveOnly" or "detailDisabled" or "fanActualUnavailable" or "packageSum" or "zoneClassMissing" or "zoneUnits" or "zoneMissing"
            or "adapterTypeFlagsUnavailable" => detail,
        _ => status switch
        {
            ValueStatus.Ok => null,
            ValueStatus.NotCollected => "noSample",
            ValueStatus.Unsupported => "unavailableFromSource",
            ValueStatus.Denied => "accessDenied",
            ValueStatus.Timeout => "readTimeout",
            ValueStatus.Gone => "topologyChanged",
            _ => "readFailed",
        },
    };

    [GeneratedRegex("""[\\/]{2}|\\|[A-Za-z]:/|(^|\s)/\S|\bluid_0x|\b[0-9a-f]{32}\b|\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveText();
}
