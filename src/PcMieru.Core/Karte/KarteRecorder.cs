using PcMieru.Core.Hardware.Model;

namespace PcMieru.Core.Karte;

/// <summary>Takes the one measurement a record is made of. It reads once and stops; nothing here repeats or stays.</summary>
public static class KarteRecorder
{
    /// <param name="automatic">
    /// The once-a-day record, which nobody asked for at this moment: a drive Windows has put to sleep is left alone and becomes "not measured".
    /// </param>
    public static async Task<KarteDocument> MeasureAsync(PcMieruServices services, string appVersion, bool automatic, CancellationToken ct = default)
    {
        var hardware = automatic ? services.Hardware.GetForDailyRecordAsync(ct) : services.Hardware.GetAsync(HardwareCategory.All, ct);
        var health = automatic ? services.StorageHealth.ReadAwakeAsync(ct) : services.StorageHealth.ReadAsync(false, ct);
        var gpus = GpusAsync(services, ct);
        await Task.WhenAll(hardware, health, gpus).ConfigureAwait(false);
        return KarteBuilder.Build(await hardware.ConfigureAwait(false), await health.ConfigureAwait(false),
            await gpus.ConfigureAwait(false), new DateTimeOffset(services.Options.Clock(), TimeSpan.Zero), appVersion);
    }

    // The GPU library runs in a process of its own and may fail alone. The drives are the reason for the record, so they are kept.
    private static async Task<Value<IReadOnlyList<GpuSensorReading>>> GpusAsync(PcMieruServices services, CancellationToken ct)
    {
        try
        {
            return await services.Sensors.ReadGpuAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Value.Failed<IReadOnlyList<GpuSensorReading>>("sensorhost", ex.GetType().Name);
        }
    }
}
