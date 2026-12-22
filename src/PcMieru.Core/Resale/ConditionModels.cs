using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace PcMieru.Core.Resale;

/// <summary>The resale wire value has no place for diagnostic detail.</summary>
[JsonConverter(typeof(ConditionValueConverterFactory))]
public readonly record struct ConditionValue<T>(ValueStatus Status, T? Data, string Source)
{
    public bool IsOk => Status == ValueStatus.Ok;
}

internal sealed class ConditionValueConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(ConditionValue<>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(ConditionValueConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;
}

internal sealed class ConditionValueConverter<T> : JsonConverter<ConditionValue<T>>
{
    private static JsonTypeInfo<T> Info(JsonSerializerOptions options) => (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));

    public override ConditionValue<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var status = root.GetProperty("status").Deserialize<ValueStatus>(options);
        var hasValue = root.TryGetProperty("value", out var value);
        if (hasValue != (status == ValueStatus.Ok) || (hasValue && value.ValueKind == JsonValueKind.Null))
        {
            throw new JsonException();
        }

        return new(status, hasValue ? value.Deserialize(Info(options)) : default, root.GetProperty("source").GetString()!);
    }

    public override void Write(Utf8JsonWriter writer, ConditionValue<T> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("status");
        JsonSerializer.Serialize(writer, value.Status, options);
        if (value.IsOk)
        {
            writer.WritePropertyName("value");
            JsonSerializer.Serialize(writer, value.Data!, Info(options));
        }

        writer.WriteString("source", value.Source);
        writer.WriteEndObject();
    }
}

public sealed record ConditionProducer(string App, string Version, string Environment);

public sealed record ConditionSystem(
    ConditionValue<string> Manufacturer, ConditionValue<string> Product, ConditionValue<string> Chassis,
    ConditionValue<string> BoardManufacturer, ConditionValue<string> BoardProduct, ConditionValue<string> BiosVersion,
    ConditionValue<string> BiosDate, ConditionValue<bool> SecureBoot, ConditionValue<string> TpmVersion);

public sealed record ConditionCpu(ConditionValue<string> Name, ConditionValue<int> Cores,
    ConditionValue<int> Threads, ConditionValue<int> MaxClockMhz);

public sealed record ConditionMemory(ConditionValue<long> TotalBytes, ConditionValue<int> SlotsTotal,
    ConditionValue<ConditionMemoryModule[]> Modules);

public sealed record ConditionMemoryModule(ConditionValue<string> Slot, ConditionValue<long> CapacityBytes,
    ConditionValue<string> Type, ConditionValue<int> SpeedMtPerSec, ConditionValue<string> Manufacturer,
    ConditionValue<string> PartNumber);

public sealed record ConditionGpu(ConditionValue<string> Name, ConditionValue<string> Vendor,
    ConditionValue<string> PciId, ConditionValue<long> DedicatedBytes);

public sealed record ConditionStorage(int Index, ConditionValue<string> Model, ConditionValue<string> Firmware,
    ConditionValue<string> Bus, ConditionValue<string> MediaType, ConditionValue<long> CapacityBytes,
    ConditionValue<ConditionHealth> Health);

public sealed record ConditionHealth(string Kind, ConditionValue<double> TemperatureC,
    ConditionValue<U128> PowerOnHours, ConditionValue<U128> PowerCycles, ConditionValue<U128> UnsafeShutdowns,
    ConditionValue<U128> DataWrittenBytes, ConditionValue<U128> DataReadBytes, ConditionValue<double> PercentageUsed,
    ConditionValue<double> AvailableSparePercent, ConditionValue<double> AvailableSpareThresholdPercent,
    ConditionValue<int> CriticalWarning, ConditionValue<U128> MediaErrors, ConditionValue<bool> SmartPassed,
    ConditionValue<U128> ReallocatedSectors, ConditionValue<U128> PendingSectors,
    ConditionValue<U128> OfflineUncorrectable, ConditionValue<U128> CrcErrors);

public sealed record ConditionBattery(ConditionValue<bool> Present, ConditionValue<long> DesignMwh,
    ConditionValue<long> FullMwh, ConditionValue<int> CycleCount, ConditionValue<string> Chemistry);

public sealed record ConditionDisplay(ConditionValue<int> WidthPx, ConditionValue<int> HeightPx,
    ConditionValue<double> DiagonalInches, ConditionValue<bool> Internal);

public sealed record ConditionNetwork(ConditionValue<string> Kind, ConditionValue<long> LinkSpeedBitsPerSec,
    ConditionValue<string> WifiStandard);

public sealed record ConditionThermal(string Part, int Index, ConditionValue<double> Celsius);

public sealed record ConditionOs(ConditionValue<string> Name, ConditionValue<string> Edition,
    ConditionValue<string> DisplayVersion);

public sealed record ConditionCheck(string Kind, string Outcome, string Verdict,
    string FinishedAtUtc, double DurationSec, string AppVersion);

public sealed record ConditionDocument(string Format, ConditionProducer Producer, string MeasuredAtUtc,
    bool ClockTrusted, ConditionSystem System, ConditionCpu Cpu, ConditionMemory Memory,
    ConditionValue<ConditionGpu[]> Gpus, ConditionValue<ConditionStorage[]> Storage,
    ConditionValue<ConditionBattery> Battery, ConditionValue<ConditionDisplay[]> Displays,
    ConditionValue<ConditionNetwork[]> Network, ConditionValue<ConditionThermal[]> Thermal,
    ConditionOs Os, ConditionCheck[] Checks)
{
    public const string FormatId = "pcm-condition/1";
}

public sealed record ListingDocument(string Format = ListingDocument.FormatId, string? PurchasedAt = null,
    string? PurchasedAs = null, string? WarrantyUntil = null, string? Usage = null, string? Smoking = null,
    string? Pets = null, string? Cosmetic = null, string? Defects = null, string? Repairs = null,
    string? Accessories = null, string? OsIncluded = null, string? Wiped = null, string? WipeMethod = null)
{
    public const string FormatId = "pcm-listing/1";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = true)]
[JsonSerializable(typeof(ConditionDocument))]
[JsonSerializable(typeof(ListingDocument))]
[JsonSerializable(typeof(ValueStatus))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(U128))]
[JsonSerializable(typeof(ConditionMemoryModule[]))]
[JsonSerializable(typeof(ConditionGpu[]))]
[JsonSerializable(typeof(ConditionStorage[]))]
[JsonSerializable(typeof(ConditionHealth))]
[JsonSerializable(typeof(ConditionBattery))]
[JsonSerializable(typeof(ConditionDisplay[]))]
[JsonSerializable(typeof(ConditionNetwork[]))]
[JsonSerializable(typeof(ConditionThermal[]))]
public partial class ConditionJsonContext : JsonSerializerContext;
