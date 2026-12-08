namespace PcMieru.Core.Collection;

public sealed record CpuLiveValue(string TargetId, DateTimeOffset CollectedUtc, double IntervalMs, Value<double> Measurement, string? Quality = null);

public sealed record LogicalCpuClock(int Core, ushort Group, byte Number, byte EfficiencyClass, string? PdhInstance, CpuLiveValue ClockMhz);

public sealed record InstanceCpuClock(string PdhInstance, CpuLiveValue ClockMhz, CpuLiveValue PerformancePercent);

public sealed record CpuLiveSample(
    IReadOnlyList<LogicalCpuClock> Clocks,
    CpuLiveValue ClockState,
    CpuLiveValue PackagePowerWatts,
    IReadOnlyList<CpuLiveValue> ThermalZones,
    CpuLiveValue ThermalZoneState)
{
    public IReadOnlyList<InstanceCpuClock> InstanceClocks { get; init; } = [];

    public static Value<double> NoInstantaneousClock { get; } = Value.Unsupported<double>("none", "instantaneousClock");
    public static Value<double> NoMultiplier { get; } = Value.Unsupported<double>("none", "currentMultiplier");
    public static Value<double> NoTemperature => WindowsSnapshotSource.NoCpuTemperature;
    public static Value<double> NoTjMaxDistance { get; } = Value.Unsupported<double>("none", "dtsUnavailable");

    public CpuLiveValue InstantaneousClockMhz => Unavailable("cpu:cores", NoInstantaneousClock);
    public CpuLiveValue CurrentMultiplier => Unavailable("cpu:cores", NoMultiplier);
    public CpuLiveValue PackageTemperatureC => Unavailable("cpu:packages", NoTemperature);
    public CpuLiveValue CoreTemperatureC => Unavailable("cpu:cores", NoTemperature);
    public CpuLiveValue DistanceToTjMaxC => Unavailable("cpu:cores", NoTjMaxDistance);

    private CpuLiveValue Unavailable(string targetId, Value<double> measurement) => new(targetId, ClockState.CollectedUtc, 0, measurement);
}
