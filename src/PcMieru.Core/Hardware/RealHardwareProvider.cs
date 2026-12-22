using System.Collections.Concurrent;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Sensors;
using PcMieru.Core.Hardware.Smbios;

namespace PcMieru.Core.Hardware;

/// <summary>
/// Real <see cref="IHardwareProvider"/>. Each category is collected once and cached until <see cref="Invalidate"/>, because most of it
/// (SMBIOS, EDID, driver data) cannot change while the app runs. A category that was not asked for is reported as NotCollected.
/// Nothing here needs administrator rights.
/// GPU facts are collected once; what only the vendor's library knows (VBIOS, power limit) is merged in on every call from
/// <paramref name="sensors"/>, so a sensor host that was slow to start does not leave "unknown" in place for the rest of the session.
/// </summary>
public sealed class RealHardwareProvider(Func<DateTime>? clock = null, ISensorClient? sensors = null) : IHardwareProvider
{
    private readonly Func<DateTime> _clock = clock ?? (static () => DateTime.UtcNow);
    private sealed class ReadGeneration
    {
        internal readonly ConcurrentDictionary<HardwareCategory, object> Static = new();
        internal readonly ConcurrentDictionary<HardwareCategory, (DateTime At, object Value)> Live = new();
        internal readonly Lazy<(Value<SmbiosTable> Legacy, Value<SmbiosTable> Strict)> Firmware = new(SmbiosReader.ReadFirmware);
        private readonly object _guardGate = new();
        private (DeviceGuardState? State, int HResult)? _deviceGuard;

        internal (DeviceGuardState? State, int HResult) DeviceGuard()
        {
            lock (_guardGate)
            {
                return _deviceGuard ??= OsCollector.ReadDeviceGuard();
            }
        }
    }

    private ReadGeneration _generation = new();

    private static readonly TimeSpan LiveLifetime = TimeSpan.FromSeconds(5);

    // The client has its own limit (4 s for the first reading); this one only keeps a misbehaving client from holding up the whole report.
    private static readonly TimeSpan SensorWait = TimeSpan.FromSeconds(5);

    public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default) => GetAsync(category, false, ct);

    public Task<HardwareInfo> GetForDailyRecordAsync(CancellationToken ct = default) => GetAsync(HardwareCategory.All, true, ct);

    private async Task<HardwareInfo> GetAsync(HardwareCategory category, bool dailyRecord, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var generation = Volatile.Read(ref _generation);

        bool Want(HardwareCategory c) => dailyRecord ? c is not (HardwareCategory.Audio or HardwareCategory.Usb) : category is HardwareCategory.All || category == c;

        Task<Value<T>> Run<T>(HardwareCategory c, Func<Value<T>> collect) =>
            Want(c)
                ? Task.Run(() => (Value<T>)generation.Static.GetOrAdd(c, _ => collect()), ct)
                : Task.FromResult(Value.NotCollected<T>("hardware", "not requested"));

        // Charge level and uptime move all the time, so these two are re-read after a few seconds instead of being kept until Invalidate.
        Task<Value<T>> RunLive<T>(HardwareCategory c, Func<Value<T>> collect) =>
            Want(c)
                ? Task.Run(() => Live(generation.Live, c, collect), ct)
                : Task.FromResult(Value.NotCollected<T>("hardware", "not requested"));

        Value<SmbiosTable> Firmware() => generation.Firmware.Value.Legacy;
        var cpu = Run(HardwareCategory.Cpu, () => CpuCollector.Collect(Firmware().Data));
        var memory = Run(HardwareCategory.Memory, () => MemoryCollector.Collect(Firmware().Data, Firmware().Detail));
        var board = Run(HardwareCategory.Board, () => BoardCollector.Collect(Firmware().Data, Firmware().Detail));
        var collectedGpus = Run(HardwareCategory.Gpu, GpuCollector.Collect);
        var gpus = Want(HardwareCategory.Gpu) && sensors is not null ? WithSensors(collectedGpus, sensors, ct) : collectedGpus;
        // The short list of drives is not kept: the hardware page needs the whole one. What that page has read already is taken as it is.
        var storage = dailyRecord && !generation.Static.ContainsKey(HardwareCategory.Storage)
            ? Task.Run(StorageCollector.CollectIdentities, ct)
            : Run(HardwareCategory.Storage, StorageCollector.Collect);
        var network = Run(HardwareCategory.Network, NetworkCollector.Collect);
        var displays = Run(HardwareCategory.Display, () => DisplayCollector.Collect());
        var audio = Run(HardwareCategory.Audio, AudioCollector.Collect);
        var usb = Run(HardwareCategory.Usb, UsbCollector.Collect);
        var battery = RunLive(HardwareCategory.Battery, BatteryCollector.Collect);
        var os = RunLive(HardwareCategory.Os, () => OsCollector.Collect(generation.DeviceGuard, _clock()));

        await Task.WhenAll(cpu, memory, board, gpus, storage, network, displays, audio, usb, battery, os).ConfigureAwait(false);
        return new HardwareInfo(
            HardwareInfo.CurrentSchemaVersion,
            _clock(),
            cpu.Result,
            memory.Result,
            board.Result,
            gpus.Result,
            storage.Result,
            network.Result,
            displays.Result,
            audio.Result,
            usb.Result,
            battery.Result,
            os.Result);
    }

    public void Invalidate() => Volatile.Write(ref _generation, new ReadGeneration());

    /// <summary>Shares the firmware snapshot with hardware reads started in the current cache generation.</summary>
    public StaticPartsSession CreateStaticPartsSession()
    {
        var firmware = Volatile.Read(ref _generation).Firmware;
        return new StaticPartsSession(() => firmware.Value.Strict);
    }

    private static async Task<Value<IReadOnlyList<GpuHardware>>> WithSensors(Task<Value<IReadOnlyList<GpuHardware>>> collected, ISensorClient sensors, CancellationToken ct)
    {
        var gpus = await collected.ConfigureAwait(false);
        if (gpus.Status != ValueStatus.Ok)
        {
            return gpus;
        }

        Value<IReadOnlyList<GpuSensorReading>> readings;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(SensorWait);
        try
        {
            readings = await sensors.ReadGpuAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            readings = Value.Missing<IReadOnlyList<GpuSensorReading>>(ValueStatus.Timeout, "sensorhost", "the sensor host did not answer in time");
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            readings = Value.Failed<IReadOnlyList<GpuSensorReading>>("sensorhost", "reading the sensor host failed: " + ex.GetType().Name);
        }

        return GpuSensorMerge.Apply(gpus, readings);
    }

    private Value<T> Live<T>(ConcurrentDictionary<HardwareCategory, (DateTime At, object Value)> cache,
        HardwareCategory category, Func<Value<T>> collect)
    {
        var now = _clock();
        if (cache.TryGetValue(category, out var entry) && now - entry.At < LiveLifetime && entry.Value is Value<T> cached)
        {
            return cached;
        }

        var fresh = collect();
        cache[category] = (now, fresh);
        return fresh;
    }
}
