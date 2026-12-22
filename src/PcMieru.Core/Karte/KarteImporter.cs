using System.Globalization;
using System.Text;
using System.Text.Json;
using PcMieru.Core.Resale;

namespace PcMieru.Core.Karte;

/// <summary>
/// Reads and writes pcm-karte/1. A stored file is untrusted: the whole wrapper goes through the checks of
/// <see cref="ConditionImporter"/>, and the measurement inside is then read as a pcm-condition/1 document of its own.
/// </summary>
public static class KarteImporter
{
    /// <summary>The measurement (256 KiB at most) and 16 KiB for the wrapper and the GPU readings.</summary>
    public const int MaxBytes = ConditionImporter.MaxBytes + 16 * 1024;

    internal const double MinCelsius = -60;
    internal const double MaxCelsius = 200;
    internal const int MaxFanRpm = 30_000;

    public static KarteDocument Import(ReadOnlyMemory<byte> bytes, DateTimeOffset? now = null)
    {
        using var json = ConditionImporter.Parse(bytes, 128, MaxBytes);
        var root = json.RootElement;
        try
        {
            ConditionImporter.Format(root, KarteDocument.FormatId);
            ConditionImporter.Object(root, ("id", Id), ("gpuSensors", ConditionImporter.Wrapped(ConditionImporter.Array(Gpu))));
            var condition = ConditionImporter.Import(
                Encoding.UTF8.GetBytes(ConditionImporter.Required(root, "condition").GetRawText()), now);
            if (condition.Checks.Length > 0)
            {
                throw new ResaleImportException(ResaleErrorCode.Shape);
            }

            var document = root.Deserialize(KarteJsonContext.Default.KarteDocument) ?? throw new JsonException();
            return document with { Condition = condition, GpuSensors = Clean(document.GpuSensors, ConditionPrivacy.AnyPc) };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new ResaleImportException(ResaleErrorCode.Shape);
        }
    }

    public static byte[] Export(KarteDocument document)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, KarteJsonContext.Default.KarteDocument);
        // What the app writes must pass the checks it reads with.
        Import(bytes);
        return bytes;
    }

    /// <summary>When the record was made, by the clock of this PC at that moment.</summary>
    public static DateTimeOffset MeasuredAt(this KarteDocument document) =>
        DateTimeOffset.Parse(document.Condition.MeasuredAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    public static bool IsId(string text) => text.Length == 32 && text.All(char.IsAsciiHexDigitLower);

    /// <summary>A GPU name is the one free text here. The rule of §2 applies to it: a name that could identify somebody is dropped whole.</summary>
    internal static ConditionValue<KarteGpu[]> Clean(ConditionValue<KarteGpu[]> gpus, ConditionPrivacy privacy) =>
        gpus is { IsOk: true, Data: { } list }
            ? gpus with { Data = list.Select(gpu => gpu with { Name = privacy.Text(gpu.Name) }).ToArray() } : gpus;

    private static void Id(JsonElement e)
    {
        ConditionImporter.Text(e);
        if (!IsId(e.GetString()!))
        {
            throw new ResaleImportException(ResaleErrorCode.Shape);
        }
    }

    private static void Gpu(JsonElement e) => ConditionImporter.Object(e, ("index", v => ConditionImporter.Long(v, 1023)),
        ("name", ConditionImporter.Wrapped(ConditionImporter.Text)),
        ("celsius", ConditionImporter.Wrapped(v => ConditionImporter.Number(v, MinCelsius, MaxCelsius))),
        ("fanPercent", ConditionImporter.Wrapped(v => ConditionImporter.Number(v, 0, 100))),
        ("fanRpm", ConditionImporter.Wrapped(v => ConditionImporter.Long(v, MaxFanRpm))));
}
