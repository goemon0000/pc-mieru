using System.Text.Json.Serialization;
using PcMieru.Core.Resale;
using PcMieru.Wire;

namespace PcMieru.Core.Karte;

/// <summary>
/// One record of the monthly history of one's own PC (docs/SPEC-RESALE.md §9): one measurement in the pcm-condition/1 form, and the GPU
/// temperature and fan, which that form does not hold. The time of the record is <see cref="ConditionDocument.MeasuredAtUtc"/>; there is no other.
/// </summary>
/// <param name="Id">32 lowercase hexadecimal digits, random. It names the record, never the PC.</param>
public sealed record KarteDocument(string Format, string Id, ConditionDocument Condition, ConditionValue<KarteGpu[]> GpuSensors)
{
    public const string FormatId = "pcm-karte/1";
}

public sealed record KarteGpu(int Index, ConditionValue<string> Name, ConditionValue<double> Celsius,
    ConditionValue<double> FanPercent, ConditionValue<int> FanRpm);

// ConditionValue<T> asks the options in use for the type inside it, so every type of the pcm-condition/1 form is listed here as well.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(KarteDocument))]
[JsonSerializable(typeof(KarteGpu[]))]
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
public partial class KarteJsonContext : JsonSerializerContext;
