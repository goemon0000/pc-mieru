using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Gui;

/// <summary>
/// The sensor client of a <c>--fakes</c> run for the GPU detail view: one NVIDIA-like card whose id is the LUID of the sample GPU, with a
/// fresh reading on every read and a few fields that the library does not give (so the page shows its "missing" rows too). It starts nothing
/// and reads nothing from the machine. It also counts subscriptions, which is how a test sees that leaving the view ends it.
/// </summary>
internal sealed class FakeGpuDetailClient : IFramedSensorClient
{
    public const string GpuId = "luid_0x00000000_0x0000d1a2";
    private const string Src = "fake:nvml";

    private string? _subscribed;
    private long _sequence;

    public int RequestedPeriodMs => 2000;

    public bool IsHostRestarting => false;

    /// <summary>The GPU the view is subscribed to now, or null.</summary>
    public string? Subscribed => Volatile.Read(ref _subscribed);

    /// <summary>How many times a subscription was started (a GPU set after none, or another GPU).</summary>
    public int Subscriptions { get; private set; }

    public Task<Value<IReadOnlyList<GpuSensorReading>>> ReadGpuAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<GpuSensorReading> gpus =
        [
            new GpuSensorReading(
                GpuId,
                "NVIDIA GeForce RTX 5070",
                Value.Ok(60.0, Src),
                Value.Ok(175.0, Src),
                Value.Ok(250.0, Src),
                Value.Unsupported<double>(Src, "this board reports no fan"),
                Value.Ok(2500.0, Src)),
        ];
        return Task.FromResult(Value.Ok(gpus, "fake:sensorhost"));
    }

    public async Task<GpuSensorView> ReadGpuFramedAsync(CancellationToken ct = default)
    {
        var gpus = await ReadGpuAsync(ct).ConfigureAwait(false);
        return new GpuSensorView(gpus, Origin());
    }

    public void SetGpuDetail(string? gpuId)
    {
        if (gpuId is not null && !string.Equals(Volatile.Read(ref _subscribed), gpuId, StringComparison.Ordinal))
        {
            Subscriptions++;
        }

        Volatile.Write(ref _subscribed, gpuId);
    }

    public Task<GpuDetailView> ReadGpuDetailAsync(string gpuId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(Subscribed, gpuId, StringComparison.Ordinal))
        {
            return Task.FromResult(new GpuDetailView(null, ValueStatus.NotCollected, "not subscribed to this GPU", null));
        }

        var now = MonotonicClock.NowMicroseconds();
        var reading = new GpuDetailReading(
            GpuDetailReading.CurrentSchemaVersion,
            gpuId,
            "nvml",
            now,
            GpuDetailReading.NominalIntervalMs,
            Value.Ok("98.05.xx.00.01", Src),
            Value.Ok(4, Src),
            Value.Ok(16, Src),
            Value.Ok(5, Src),
            Value.Ok(16, Src),
            GpuDetailReading.ScopeLink,
            Value.Ok(5, Src),
            Value.Ok(2610.0, Src),
            Value.Ok(14000.0, Src),
            Value.Unsupported<string>(Src, "NVML does not name the memory type"),
            Value.Ok(3L * 1024 * 1024 * 1024, Src),
            Value.Ok(12L * 1024 * 1024 * 1024, Src),
            Value.Ok(35.0, Src),
            Value.Ok(1050.0, Src),
            Value.Unsupported<double>(Src, "NVML reports the fan target, not a measured speed"),
            Value.Ok(175.0, Src),
            Value.Unsupported<double>(Src, "NVML does not report whole-board power"),
            Value.Ok(250.0, Src),
            Value.Ok(60.0, Src),
            Value.Unsupported<double>(Src, "NVML has no hotspot temperature"));
        return Task.FromResult(new GpuDetailView(reading, ValueStatus.Ok, string.Empty, Origin()));
    }

    public void Dispose()
    {
    }

    private SourceOrigin Origin() => new(new FrameId(1, Interlocked.Increment(ref _sequence)), MonotonicClock.NowMicroseconds(), 2000);
}
