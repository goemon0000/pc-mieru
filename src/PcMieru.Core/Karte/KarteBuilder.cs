using System.Globalization;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;
using PcMieru.Core.Resale;

namespace PcMieru.Core.Karte;

/// <summary>Puts one measurement into the pcm-karte/1 form.</summary>
public static class KarteBuilder
{
    private const int MaxGpus = 64;

    /// <param name="measuredAt">The moment of this record. The hardware list may come from a cache and carries an older time.</param>
    /// <param name="owner">The names that must not reach the document. The user and the PC that run this when it is left out.</param>
    public static KarteDocument Build(HardwareInfo hardware, IReadOnlyList<DriveHealth> health,
        Value<IReadOnlyList<GpuSensorReading>> gpus, DateTimeOffset measuredAt, string appVersion, RedactionContext? owner = null)
    {
        owner ??= RedactionContext.FromEnvironment();
        var condition = ConditionBuilder.Build(hardware, health, [], appVersion, owner) with
        {
            MeasuredAtUtc = measuredAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
        };
        return new(KarteDocument.FormatId, Guid.NewGuid().ToString("N"), condition,
            KarteImporter.Clean(Gpus(gpus), new ConditionPrivacy(owner)));
    }

    private static ConditionValue<KarteGpu[]> Gpus(Value<IReadOnlyList<GpuSensorReading>> gpus) => gpus.TryGet(out var list)
        ? new(ValueStatus.Ok, list.Take(MaxGpus).Select((gpu, index) => new KarteGpu(index, Name(gpu),
            Take(gpu.TemperatureC, KarteImporter.MinCelsius, KarteImporter.MaxCelsius), Take(gpu.FanPercent, 0, 100),
            Rpm(gpu.Extras?.FanRpm))).ToArray(), Source(gpus.Source))
        : new(gpus.Status, null, Source(gpus.Source));

    private static ConditionValue<string> Name(GpuSensorReading gpu)
    {
        var name = gpu.Name.Trim();
        return name.Length > 0 && ConditionImporter.SafeText(name) ? new(ValueStatus.Ok, name, Source(gpu.TemperatureC.Source))
            : new(ValueStatus.Error, null, Source(gpu.TemperatureC.Source));
    }

    private static ConditionValue<double> Take(Value<double> value, double min, double max) =>
        !value.IsOk ? new(value.Status, default, Source(value.Source))
        : double.IsFinite(value.Data) && value.Data >= min && value.Data <= max ? new(ValueStatus.Ok, value.Data, Source(value.Source))
        : new(ValueStatus.Error, default, Source(value.Source));

    private static ConditionValue<int> Rpm(Value<double>? value)
    {
        var rpm = Take(value ?? Value.NotCollected<double>("none"), 0, KarteImporter.MaxFanRpm);
        return new(rpm.Status, rpm.IsOk ? (int)Math.Round(rpm.Data) : 0, rpm.Source);
    }

    /// <summary>Only the name of the reading interface is kept. The text after it holds call names and prose.</summary>
    private static string Source(string? input) =>
        input?.Split(':', ' ')[0].ToLowerInvariant() is "nvml" or "adlx" or "igcl" or "sensorhost" or "fake"
            ? input.Split(':', ' ')[0].ToLowerInvariant() : "none";
}
