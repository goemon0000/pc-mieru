using PcMieru.Core.Collection;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Reporting;

/// <summary>
/// The live readings of the product behind <see cref="IHardwareLiveSource"/>: the CPU through a <see cref="CpuLiveSession"/> (PDH) and the GPUs
/// through a <see cref="GpuDetailSession"/> on the SensorHost client. Device ids are opaque session ids: the CPU is <see cref="CpuDeviceId"/>,
/// a GPU is <c>gpu-N</c> in the order this process first saw it (the LUID SensorHost goes by never leaves Core). The GPU generation grows by one
/// whenever the set of GPUs SensorHost lists differs from the set listed before; the CPU generation is the logical processor count. A
/// subscription lives for one observation and is disposed with it; nothing stays resident between calls.
/// </summary>
public sealed class HardwareLiveSource : IHardwareLiveSource
{
    public const string CpuDeviceId = "cpu";

    private const string CpuSource = "pdh";
    private const string GpuSource = "sensorhost";

    private static readonly (string Metric, string Key)[] GpuMetricKeys =
    [
        ("graphicsClockMhz", "gpuClockMhz"),
        ("memoryClockMhz", "memoryClockMhz"),
        ("dedicatedUsedBytes", "memoryUsedBytes"),
        ("fanTargetRpm", "fanTargetRpm"),
        ("fanActualRpm", "fanMeasuredRpm"),
        ("powerWatts", "gpuPowerWatts"),
        ("temperatureCelsius", "temperatureC"),
        ("hotspotCelsius", "hotspotC"),
    ];

    private readonly Func<ICpuLiveSession>? _cpu;
    private readonly IFramedSensorClient? _gpu;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _sessionIdBySensorId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sensorIdBySessionId = new(StringComparer.Ordinal);
    private string[] _lastGpuSet = [];
    private int _gpuGeneration;

    /// <param name="cpu">Opens a CPU live session for one observation; null when this process has no live CPU readings (sample data).</param>
    /// <param name="gpu">The sensor client, when it gives frames and detail; null when it does not (sample data, or a client without detail).</param>
    internal HardwareLiveSource(Func<ICpuLiveSession>? cpu, IFramedSensorClient? gpu, TimeProvider? clock = null)
    {
        _cpu = cpu;
        _gpu = gpu;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The source of the product: real readings unless the services run on sample data.</summary>
    public static HardwareLiveSource For(PcMieruServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Func<ICpuLiveSession>? cpu = services.Options.ForceFakes ? null : static () => new CpuLiveSession();
        return new HardwareLiveSource(cpu, services.Sensors as IFramedSensorClient, TimeProvider.System);
    }

    private static string CpuGeneration => "cpu:" + Environment.ProcessorCount.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public async Task<Value<HardwareTopology>> GetTopologyAsync(HardwareHistoryCategory category, CancellationToken ct)
    {
        if (category == HardwareHistoryCategory.Cpu)
        {
            return _cpu is null
                ? Value.Unsupported<HardwareTopology>(CpuSource, "this process has no live CPU readings")
                : Value.Ok(new HardwareTopology(CpuGeneration, [CpuDeviceId]), CpuSource);
        }

        if (_gpu is null)
        {
            return Value.Unsupported<HardwareTopology>(GpuSource, "this sensor client does not give GPU detail");
        }

        var view = await _gpu.ReadGpuFramedAsync(ct).ConfigureAwait(false);
        if (!view.Gpus.TryGet(out var readings))
        {
            var status = view.Gpus.Status == ValueStatus.Ok ? ValueStatus.Error : view.Gpus.Status;
            return Value.Missing<HardwareTopology>(status, view.Gpus.Source, view.Gpus.Detail);
        }

        lock (_gate)
        {
            var ids = new string[readings.Count];
            for (var i = 0; i < readings.Count; i++)
            {
                ids[i] = SessionIdOf(readings[i].Id);
            }

            var set = readings.Select(static r => r.Id).Order(StringComparer.Ordinal).ToArray();
            if (!set.SequenceEqual(_lastGpuSet, StringComparer.Ordinal))
            {
                _lastGpuSet = set;
                _gpuGeneration++;
            }

            return Value.Ok(new HardwareTopology(GpuGeneration, ids), view.Gpus.Source);
        }
    }

    public IHardwareLiveSubscription Open(HardwareHistoryCategory category, string deviceId)
    {
        ArgumentNullException.ThrowIfNull(deviceId);
        if (category == HardwareHistoryCategory.Cpu)
        {
            return _cpu is { } open && string.Equals(deviceId, CpuDeviceId, StringComparison.Ordinal)
                ? new CpuSubscription(open(), CpuGeneration)
                : new NoSubscription(category, CpuGeneration, CpuSource, "this process has no live CPU readings");
        }

        string? sensorId;
        string generation;
        lock (_gate)
        {
            _ = _sensorIdBySessionId.TryGetValue(deviceId, out sensorId);
            generation = GpuGeneration;
        }

        if (_gpu is null || sensorId is null)
        {
            return new NoSubscription(category, generation, GpuSource, _gpu is null ? "this sensor client does not give GPU detail" : "no GPU of this session has this id");
        }

        return new GpuSubscription(this, _gpu, sensorId, generation, _clock);
    }

    private string GpuGeneration => "gpu:" + _gpuGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Called under _gate. The first GPU this process sees is gpu-1, the next new one gpu-2; a GPU seen again keeps its id.
    private string SessionIdOf(string sensorId)
    {
        if (!_sessionIdBySensorId.TryGetValue(sensorId, out var id))
        {
            id = "gpu-" + (_sessionIdBySensorId.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _sessionIdBySensorId[sensorId] = id;
            _sensorIdBySessionId[id] = sensorId;
        }

        return id;
    }

    private static Value<double> ValueOf(IReadOnlyList<GpuDetailItem> items, string key)
    {
        foreach (var item in items)
        {
            if (string.Equals(item.Key, key, StringComparison.Ordinal))
            {
                if (item.Status == ValueStatus.Ok)
                {
                    return item.Number is double number
                        ? new Value<double>(number, ValueStatus.Ok, item.Source, item.Detail)
                        : Value.Failed<double>(item.Source, "the detail field carried no number");
                }

                return new Value<double>(default, item.Status, item.Source, item.Detail);
            }
        }

        return Value.NotCollected<double>(GpuSource, "the detail has no such field");
    }

    /// <summary>The CPU over one PDH session: the clock state of the logical processors and the package power, one point per read.</summary>
    private sealed class CpuSubscription(ICpuLiveSession session, string generation) : IHardwareLiveSubscription
    {
        public async Task<HardwareLiveSample> ReadAsync(CancellationToken ct)
        {
            // PDH collects on the calling thread; the server's call thread is not held for it.
            var sample = await Task.Run(() => session.Sample(ct), ct).ConfigureAwait(false);
            var metrics = new Dictionary<string, HardwareLiveReading>(StringComparer.Ordinal)
            {
                ["effectiveClockMhz"] = Reading(sample.ClockState),
                ["packagePowerWatts"] = Reading(sample.PackagePowerWatts),
            };
            return new HardwareLiveSample(generation, metrics);
        }

        public void Dispose() => session.Dispose();

        private static HardwareLiveReading Reading(CpuLiveValue value) =>
            new(value.CollectedUtc.ToUniversalTime(), value.IntervalMs, value.Measurement, value.Quality);
    }

    /// <summary>One GPU over one detail subscription of SensorHost; disposing ends the subscription, so no detail is read while nobody asks.</summary>
    private sealed class GpuSubscription : IHardwareLiveSubscription
    {
        private readonly HardwareLiveSource _owner;
        private readonly GpuDetailSession _session;
        private readonly TimeProvider _clock;
        private string _generation;
        private bool _seenReading;

        public GpuSubscription(HardwareLiveSource owner, IFramedSensorClient client, string sensorId, string generation, TimeProvider clock)
        {
            _owner = owner;
            _clock = clock;
            _generation = generation;
            _session = new GpuDetailSession(client, sensorId, pciLocation: null, monotonicUs: null, now: () => clock.GetUtcNow());
        }

        public async Task<HardwareLiveSample> ReadAsync(CancellationToken ct)
        {
            var sample = await _session.PollAsync(ct).ConfigureAwait(false);
            var topology = await _owner.GetTopologyAsync(HardwareHistoryCategory.Gpu, ct).ConfigureAwait(false);
            if (topology.TryGet(out var current))
            {
                _generation = current.Generation;
            }

            var takenAt = sample.CapturedAt?.ToUniversalTime() ?? _clock.GetUtcNow();
            double interval = sample.CapturedAt is null ? 0 : GpuDetailReading.NominalIntervalMs;
            var quality = sample.Delayed ? "delayed" : null;
            // The session cuts every key at once only when SensorHost was restarted between two readings.
            var restarted = _seenReading && sample.CutKeys.Count >= GpuDetailFields.Keys.Count;
            _seenReading |= sample.CapturedAt is not null;
            var metrics = new Dictionary<string, HardwareLiveReading>(StringComparer.Ordinal);
            foreach (var (metric, key) in GpuMetricKeys)
            {
                metrics[metric] = new HardwareLiveReading(takenAt, interval, ValueOf(sample.Items, key), quality);
            }

            return new HardwareLiveSample(_generation, metrics, restarted);
        }

        public void Dispose() => _session.Dispose();
    }

    /// <summary>A device that cannot be read in this process: every metric of the category is unsupported with the reason, stamped now.</summary>
    private sealed class NoSubscription(HardwareHistoryCategory category, string generation, string source, string reason) : IHardwareLiveSubscription
    {
        public Task<HardwareLiveSample> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            var metrics = HardwareHistoryMetrics.For(category).ToDictionary(
                static m => m,
                _ => new HardwareLiveReading(now, 0, Value.Unsupported<double>(source, reason)),
                StringComparer.Ordinal);
            return Task.FromResult(new HardwareLiveSample(generation, metrics));
        }

        public void Dispose()
        {
        }
    }
}
