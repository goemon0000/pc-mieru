using PcMieru.Core;
using PcMieru.Core.Collection;
using PcMieru.Core.Reporting;

namespace PcMieru.Core.Tests.Reporting;

/// <summary>
/// <see cref="HardwareLiveSource"/>, the door the history reads through: the CPU is the one device "cpu" over a CPU live session, a process
/// without live readers says so as unsupported (never as "not collected"), and device ids are short opaque ASCII, never a LUID or a path.
/// The GPU side needs SensorHost frames and is confirmed on a machine (stage 8 report), not here.
/// </summary>
public sealed class HardwareLiveSourceTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 30, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_cpu_is_one_device_named_cpu_whose_generation_is_the_processor_count()
    {
        var source = new HardwareLiveSource(() => new FakeCpuSession(), null);

        var cpu = await source.GetTopologyAsync(HardwareHistoryCategory.Cpu, CancellationToken.None);
        Assert.True(cpu.TryGet(out var topology));
        Assert.Equal([HardwareLiveSource.CpuDeviceId], topology.DeviceIds);
        Assert.Equal("cpu:" + Environment.ProcessorCount, topology.Generation);

        var gpu = await source.GetTopologyAsync(HardwareHistoryCategory.Gpu, CancellationToken.None);
        Assert.Equal(ValueStatus.Unsupported, gpu.Status);
        Assert.Equal("sensorhost", gpu.Source);
    }

    [Fact]
    public async Task The_cpu_subscription_maps_the_clock_state_and_the_package_power_and_closes_the_session()
    {
        var session = new FakeCpuSession();
        var opened = 0;
        var source = new HardwareLiveSource(() => { opened++; return session; }, null);
        var topology = (await source.GetTopologyAsync(HardwareHistoryCategory.Cpu, CancellationToken.None)).Data!;

        HardwareLiveSample sample;
        using (var subscription = source.Open(HardwareHistoryCategory.Cpu, "cpu"))
        {
            sample = await subscription.ReadAsync(CancellationToken.None);
            Assert.False(session.Disposed);
        }

        Assert.Equal(1, opened);
        Assert.Equal(1, session.Samples);
        Assert.True(session.Disposed);
        Assert.Equal(topology.Generation, sample.TopologyGeneration);
        Assert.False(sample.HostRestarted);
        Assert.Equal(["effectiveClockMhz", "packagePowerWatts"], sample.Metrics.Keys.Order(StringComparer.Ordinal).ToArray());

        var clock = sample.Metrics["effectiveClockMhz"];
        Assert.Equal(At, clock.TakenAtUtc);
        Assert.Equal(2000, clock.IntervalMs);
        Assert.True(clock.Reading.IsOk);
        Assert.Equal(4200, clock.Reading.Data);
        Assert.Equal("pdh", clock.Reading.Source);
        Assert.Equal("steady", clock.Quality);

        var power = sample.Metrics["packagePowerWatts"];
        Assert.Equal(ValueStatus.Unsupported, power.Reading.Status);
        Assert.Equal("noPowerCounter", power.Reading.Detail);
        Assert.Null(power.Quality);
    }

    [Fact]
    public async Task Without_live_readers_both_categories_are_unsupported_and_anything_opened_reads_unsupported()
    {
        var source = new HardwareLiveSource(null, null);

        var cpu = await source.GetTopologyAsync(HardwareHistoryCategory.Cpu, CancellationToken.None);
        Assert.Equal(ValueStatus.Unsupported, cpu.Status);
        Assert.Equal("pdh", cpu.Source);
        var gpu = await source.GetTopologyAsync(HardwareHistoryCategory.Gpu, CancellationToken.None);
        Assert.Equal(ValueStatus.Unsupported, gpu.Status);
        Assert.Equal("sensorhost", gpu.Source);

        using var cpuReader = source.Open(HardwareHistoryCategory.Cpu, "cpu");
        var cpuSample = await cpuReader.ReadAsync(CancellationToken.None);
        Assert.Equal(HardwareHistoryMetrics.Cpu.Order(StringComparer.Ordinal), cpuSample.Metrics.Keys.Order(StringComparer.Ordinal));
        Assert.All(cpuSample.Metrics.Values, r => Assert.Equal(ValueStatus.Unsupported, r.Reading.Status));
        Assert.All(cpuSample.Metrics.Values, r => Assert.Equal("pdh", r.Reading.Source));
        Assert.All(cpuSample.Metrics.Values, r => Assert.Equal(0, r.IntervalMs));

        using var gpuReader = source.Open(HardwareHistoryCategory.Gpu, "gpu-1");
        var gpuSample = await gpuReader.ReadAsync(CancellationToken.None);
        Assert.StartsWith("gpu:", gpuSample.TopologyGeneration, StringComparison.Ordinal);
        Assert.Equal(HardwareHistoryMetrics.Gpu.Order(StringComparer.Ordinal), gpuSample.Metrics.Keys.Order(StringComparer.Ordinal));
        Assert.All(gpuSample.Metrics.Values, r => Assert.Equal(ValueStatus.Unsupported, r.Reading.Status));
        Assert.All(gpuSample.Metrics.Values, r => Assert.Equal("sensorhost", r.Reading.Source));
        Assert.Equal(ValueStatus.Unsupported, gpuSample.Metrics["fanActualRpm"].Reading.Status);
    }

    [Fact]
    public async Task An_id_that_is_not_the_cpu_does_not_open_a_session()
    {
        var opened = 0;
        var source = new HardwareLiveSource(() => { opened++; return new FakeCpuSession(); }, null);

        using var reader = source.Open(HardwareHistoryCategory.Cpu, "cpu-2");
        var sample = await reader.ReadAsync(CancellationToken.None);

        Assert.Equal(0, opened);
        Assert.All(sample.Metrics.Values, r => Assert.Equal(ValueStatus.Unsupported, r.Reading.Status));
        Assert.Equal("cpu:" + Environment.ProcessorCount, sample.TopologyGeneration);
    }

    [Theory]
    [InlineData("cpu", true)]
    [InlineData("gpu-1", true)]
    [InlineData("gpu:0.1_a", true)]
    [InlineData("", false)]
    [InlineData(" cpu", false)]
    [InlineData("gpu 1", false)]
    [InlineData(@"PCI\VEN_10DE&DEV_2B85", false)]
    [InlineData(@"\\?\DISPLAY#NVDA", false)]
    [InlineData("gpu/1", false)]
    [InlineData("ｃｐｕ", false)]
    public void Device_ids_are_short_opaque_ascii(string id, bool valid)
    {
        Assert.Equal(valid, HardwareDeviceId.IsValid(id));
    }

    [Fact]
    public void A_device_id_longer_than_sixty_four_characters_is_refused()
    {
        Assert.True(HardwareDeviceId.IsValid(new string('a', HardwareDeviceId.MaxChars)));
        Assert.False(HardwareDeviceId.IsValid(new string('a', HardwareDeviceId.MaxChars + 1)));
        Assert.False(HardwareDeviceId.IsValid(null));
    }

    [Fact]
    public void The_metric_lists_are_fixed_and_case_sensitive()
    {
        Assert.Equal(["effectiveClockMhz", "packagePowerWatts"], HardwareHistoryMetrics.Cpu);
        Assert.Equal(
            ["graphicsClockMhz", "memoryClockMhz", "dedicatedUsedBytes", "fanTargetRpm", "fanActualRpm", "powerWatts", "temperatureCelsius", "hotspotCelsius"],
            HardwareHistoryMetrics.Gpu);
        Assert.Equal(10, HardwareHistoryMetrics.All.Count);
        Assert.Equal(HardwareHistoryMetrics.All.Count, HardwareHistoryMetrics.All.Distinct(StringComparer.Ordinal).Count());
        Assert.All(HardwareHistoryMetrics.All, m => Assert.InRange(m.Length, 1, HardwareHistoryMetrics.MaxMetricChars));

        Assert.True(HardwareHistoryMetrics.IsAllowed(HardwareHistoryCategory.Cpu, "effectiveClockMhz"));
        Assert.True(HardwareHistoryMetrics.IsAllowed(HardwareHistoryCategory.Gpu, "fanActualRpm"));
        Assert.False(HardwareHistoryMetrics.IsAllowed(HardwareHistoryCategory.Cpu, "powerWatts"));
        Assert.False(HardwareHistoryMetrics.IsAllowed(HardwareHistoryCategory.Gpu, "effectiveClockMhz"));
        Assert.False(HardwareHistoryMetrics.IsAllowed(HardwareHistoryCategory.Cpu, "EffectiveClockMhz"));
        Assert.False(HardwareHistoryMetrics.IsAllowed(HardwareHistoryCategory.Gpu, null));
        Assert.False(HardwareHistoryMetrics.IsAllowed(HardwareHistoryCategory.Gpu, ""));
    }

    /// <summary>A CPU live session that answers one fixed sample and remembers being closed; nothing of PDH is touched.</summary>
    private sealed class FakeCpuSession : ICpuLiveSession
    {
        public int Samples { get; private set; }

        public bool Disposed { get; private set; }

        public CpuLiveSample Sample(CancellationToken cancellationToken = default)
        {
            Samples++;
            var clock = new CpuLiveValue("cpu:cores", At, 2000, Value.Ok(4200.0, "pdh"), "steady");
            var power = new CpuLiveValue("cpu:packages", At, 2000, Value.Unsupported<double>("pdh", "noPowerCounter"));
            var zones = new CpuLiveValue("cpu:thermal", At, 0, Value.Unsupported<double>("pdh", "noThermalZone"));
            return new CpuLiveSample([], clock, power, [], zones);
        }

        public void Dispose() => Disposed = true;
    }
}
