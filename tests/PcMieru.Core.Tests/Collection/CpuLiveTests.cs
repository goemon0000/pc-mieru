using PcMieru.Core.Collection;
using PcMieru.Core.Hardware.Collectors;
using Xunit.Abstractions;

namespace PcMieru.Core.Tests.Collection;

public sealed class CpuLiveTests(ITestOutputHelper output)
{
    [Fact]
    public void Same_instance_and_a_stable_verified_reference_are_required_and_boost_is_uncapped()
    {
        var bases = Rows(new("0,0", 3200, 0), new("0,1", 4500, 1));
        var perf = Rows(new("0,1", 130, 1), new("0,0", 80, 0));
        var crossInstance = Rows(new PdhValue("0,0", 130, 1));
        Assert.Equal(5850, CpuLiveRules.Estimate("0,1", 4500, bases, bases, perf, 2000).Data);
        Assert.Equal(2560, CpuLiveRules.Estimate("0,0", 3200, bases, bases, perf, 2000).Data);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,1", 4500, bases, bases, crossInstance, 2000).Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.Estimate("0,1", null, bases, bases, perf, 2000).Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.Estimate("0,1", 3200, bases, bases, perf, 2000).Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.Estimate(null, 4500, bases, bases, perf, 2000).Status);
        var changed = Rows(new PdhValue("0,1", 4501, 0));
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.Estimate("0,1", 4500, bases, changed, perf, 2000).Status);
    }

    [Fact]
    public void Invalid_status_on_either_counter_or_point_duplicate_instances_and_zero_interval_do_not_estimate()
    {
        var bases = Rows(new PdhValue("0,0", 3200, 0));
        var perf = Rows(new PdhValue("0,0", 80, 0));
        var badFrequency = Rows(new PdhValue("0,0", 3200, 0xC0000BBA));
        var badPerf = Rows(new PdhValue("0,0", 80, 0xC0000BBA));
        var duplicates = Rows(new("0,0", 80, 0), new("0,0", 120, 0));
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, badFrequency, bases, perf, 2000).Status);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, bases, badFrequency, perf, 2000).Status);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, bases, bases, badPerf, 2000).Status);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, bases, bases, duplicates, 2000).Status);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, bases, bases, perf, 0).Status);
        Assert.Equal(ValueStatus.Ok, CpuLiveRules.Estimate("0,0", 3200, bases, bases, Rows(new PdhValue("0,0", 0, 1)), 2000).Status);
    }

    [Fact]
    public void Numa_node_and_index_are_joined_to_os_groups_and_core_classes_above_64_logical_cpus()
    {
        var processors = Enumerable.Range(0, 70).Select(i =>
            new CpuLiveProcessor(new LogicalCpu(i, (ushort)(i / 64), (byte)(i % 64), i < 64 ? i / 2 : i - 32, (byte)(i < 64 ? 1 : 0)),
                (ushort)(i < 64 ? 3 : 8), i < 64 ? 4000 : 3000)).ToArray();
        var names = Enumerable.Range(0, 70).Select(i => i < 64 ? $"3,{i}" : $"8,{i - 64}").Reverse().Append("_Total").Append("3,_Total").ToArray();

        var map = CpuLiveRules.MapInstances(processors, names);
        Assert.Equal(70, map.Count);
        Assert.Equal("3,63", map[processors[63].Cpu]);
        Assert.Equal("8,0", map[processors[64].Cpu]);
        Assert.Equal(((ushort)1, (byte)0, (byte)0), (processors[64].Cpu.Group, processors[64].Cpu.Number, processors[64].Cpu.EfficiencyClass));
        Assert.Equal(processors[0].Cpu.Core, processors[1].Cpu.Core);
        Assert.NotEqual(processors[1].Cpu.EfficiencyClass, processors[64].Cpu.EfficiencyClass);

        var incomplete = CpuLiveRules.MapInstances(processors, names.Where(name => name != "8,0"));
        Assert.Equal(64, incomplete.Count);
        Assert.DoesNotContain(processors[64].Cpu, incomplete.Keys);
        Assert.Empty(CpuLiveRules.MapInstances(processors.Select(p => p with { NumaNode = 3 }).ToArray(), names));
        Assert.Empty(CpuLiveRules.MapInstances(processors.Select(p => p with { NumaNode = null }).ToArray(), names));
        Assert.Equal(64, CpuLiveRules.MapInstances(processors, names.Append("8,0")).Count);
    }

    [Fact]
    public void A_node_can_start_at_a_nonzero_processor_number()
    {
        CpuLiveProcessor[] cpus =
        [
            new(new LogicalCpu(0, 7, 4, 1, 0), 12, 3000),
            new(new LogicalCpu(1, 7, 6, 2, 0), 12, 3000),
        ];
        var map = CpuLiveRules.MapInstances(cpus, ["12,1", "12,0"]);
        Assert.Equal("12,0", map[cpus[0].Cpu]);
        Assert.Equal("12,1", map[cpus[1].Cpu]);
        Assert.Empty(CpuLiveRules.MapInstances(cpus, ["7,4", "7,6"]));
    }

    [Fact]
    public void Zero_backward_and_suspend_sized_intervals_do_not_supply_a_baseline()
    {
        Assert.Equal(0, CpuLiveSession.IntervalMs(0, 100));
        Assert.Equal(0, CpuLiveSession.IntervalMs(100, 100));
        Assert.Equal(0, CpuLiveSession.IntervalMs(101, 100));
        Assert.Equal(0, CpuLiveSession.IntervalMs(100, 100 + TimeSpan.FromMinutes(1).Ticks));
        Assert.Equal(2000, CpuLiveSession.IntervalMs(100, 100 + TimeSpan.FromSeconds(2).Ticks));
    }

    [Fact]
    public void Only_pkg_instances_make_the_package_total_after_a_baseline()
    {
        var pkg = PdhReadRuleTests.Power(
            PdhReadRuleTests.Valid("RAPL_Package0_PKG", 40_000),
            PdhReadRuleTests.Valid("RAPL_Package1_pkg", 20_000),
            PdhReadRuleTests.Valid("RAPL_Package1_PP0", 900_000));
        Assert.Equal(60, CpuLiveRules.PackagePower(pkg, 2000).Data);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.PackagePower(pkg, 0).Status);
        var noPkg = PdhReadRuleTests.Power(PdhReadRuleTests.Valid("RAPL_Package1_PP0", 9000));
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.PackagePower(noPkg, 2000).Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.PackagePower(new(PackagePowerState.NoCounter, 0), 0).Status);
    }

    [Fact]
    public void Acpi_read_requires_a_zone_value_and_confirmed_units_and_preserves_access_denial()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(ValueStatus.Denied, CpuThermalZones.Format(unchecked((int)0x80041003), false, [], now).State.Measurement.Status);
        Assert.Equal(ValueStatus.Unsupported, CpuThermalZones.Format(unchecked((int)0x80041010), false, [], now).State.Measurement.Status);
        Assert.Equal("zoneMissing", CpuThermalZones.Format(0, true, [null, 0], now).State.Measurement.Detail);
        Assert.Equal("zoneUnits", CpuThermalZones.Format(0, false, [3000], now).State.Measurement.Detail);
        Assert.True(CpuThermalZones.ConfirmsTenthsKelvin("0.1 K", null));
        Assert.True(CpuThermalZones.ConfirmsTenthsKelvin(null, "Temperature at thermal zone in tenths of degrees Kelvin"));
        Assert.False(CpuThermalZones.ConfirmsTenthsKelvin("Celsius", "tenths of degrees Kelvin"));
        Assert.False(CpuThermalZones.ConfirmsTenthsKelvin(null, null));
        var zones = CpuThermalZones.Format(0, true, [3000, null], now).Zones;
        Assert.Equal(26.85, zones[0].Measurement.Data, 6);
        Assert.Equal("acpi:zone:1", zones[0].TargetId);
        Assert.Equal(now, zones[0].CollectedUtc);
        Assert.Equal(ValueStatus.Unsupported, zones[1].Measurement.Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveSample.NoTemperature.Status);
    }

    [Fact]
    public async Task Real_machine_reports_the_available_counters_from_the_current_token()
    {
        using var session = new CpuLiveSession();
        var utilization = new SystemCpuSampler();
        var first = await Task.Run(() => session.Sample());
        Assert.DoesNotContain(first.Clocks, clock => clock.ClockMhz.Measurement.IsOk);
        Assert.False(first.PackagePowerWatts.Measurement.IsOk);
        Assert.Equal(ValueStatus.Unsupported, first.PackageTemperatureC.Measurement.Status);
        Assert.Equal(first.ClockState.CollectedUtc, first.PackageTemperatureC.CollectedUtc);
        utilization.Sample();
        await Task.Delay(CpuLiveSession.Period);
        var next = await Task.Run(() => session.Sample());
        output.WriteLine($"CPU utilization: {Show(utilization.Sample().Total)} %");
        var mapped = next.Clocks.Count(clock => clock.PdhInstance is not null);
        var estimates = next.Clocks.Count(clock => clock.ClockMhz.Measurement.IsOk);
        output.WriteLine($"PDH mapped {mapped}/{next.Clocks.Count} logical CPUs, {estimates} estimates, interval {next.ClockState.IntervalMs:F0} ms");
        foreach (var clock in next.Clocks.Take(4))
        {
            output.WriteLine($"{clock.PdhInstance} -> {clock.ClockMhz.TargetId}: {Show(clock.ClockMhz.Measurement)}");
        }

        output.WriteLine($"ACPI {Show(next.ThermalZoneState.Measurement)}; package power {Show(next.PackagePowerWatts.Measurement)}");
    }

    private static string Show(Value<double> value) => value.IsOk ? $"{value.Data:F2} ({value.Source})" : $"{value.Status}: {value.Detail}";
    private static Dictionary<string, PdhValue> Rows(params PdhValue[] rows) => CpuLiveRules.UniqueValues(rows);
}
