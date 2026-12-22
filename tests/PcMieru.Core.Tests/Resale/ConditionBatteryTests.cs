using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Resale;

namespace PcMieru.Core.Tests.Resale;

/// <summary>What the condition document says about the battery, from raw readings: "none" only when the PC said so.</summary>
public class ConditionBatteryTests
{
    private const uint SystemPack = BatteryNative.CapSystemBattery;

    private static RawBattery Raw(uint caps = SystemPack, uint design = 50_000, uint full = 45_000, uint cycles = 120) =>
        new(caps, "LION", design, full, cycles, 4, 12_300);

    private static ConditionValue<ConditionBattery> Convert(byte flag, bool complete, params RawBattery[] batteries)
    {
        var battery = BatteryBuilder.Build(new RawPowerStatus(1, flag, 80, uint.MaxValue), new BatteryScan(batteries, complete));
        return ConditionBuilder.Build(FakeHardwareData.Create(new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc)) with { Battery = battery }, [], [], "1.0.0").Battery;
    }

    [Fact]
    public void A_pc_that_says_it_has_no_battery_has_none()
    {
        var present = Convert(128, true).Data!.Present;
        Assert.Equal(ValueStatus.Ok, present.Status);
        Assert.False(present.Data);
    }

    [Theory]
    [InlineData(255, true)]
    [InlineData(255, false)]
    [InlineData(128, false)]
    public void A_battery_that_could_not_be_read_is_not_written_as_none(byte flag, bool complete)
    {
        var battery = Convert(flag, complete);
        Assert.NotEqual(ValueStatus.Ok, battery.Status);
        Assert.Null(battery.Data);
    }

    [Fact]
    public void A_battery_without_driver_details_is_neither_present_nor_absent()
    {
        var battery = Convert(1, true);
        Assert.Equal(ValueStatus.Unsupported, battery.Data!.Present.Status);
        Assert.NotEqual(ValueStatus.Ok, battery.Data.DesignMwh.Status);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(SystemPack | BatteryNative.CapShortTerm)]
    public void A_ups_is_not_the_battery_of_the_pc_and_its_figures_are_left_out(uint caps)
    {
        var battery = Convert(1, true, Raw(caps)).Data!;
        Assert.Equal(ValueStatus.Ok, battery.Present.Status);
        Assert.False(battery.Present.Data);
        Assert.NotEqual(ValueStatus.Ok, battery.DesignMwh.Status);
        Assert.NotEqual(ValueStatus.Ok, battery.FullMwh.Status);
        Assert.NotEqual(ValueStatus.Ok, battery.CycleCount.Status);
        Assert.NotEqual(ValueStatus.Ok, battery.Chemistry.Status);
    }

    [Fact]
    public void Two_batteries_are_one_total_without_a_cycle_count()
    {
        var battery = Convert(1, true, Raw(), Raw(design: 10_000, full: 9_000)).Data!;
        Assert.True(battery.Present.Data);
        Assert.Equal(60_000, battery.DesignMwh.Data);
        Assert.Equal(54_000, battery.FullMwh.Data);
        Assert.NotEqual(ValueStatus.Ok, battery.CycleCount.Status);
    }

    [Fact]
    public void Zero_capacity_and_zero_cycles_are_not_readings()
    {
        var battery = Convert(1, true, Raw(full: 0, cycles: 0)).Data!;
        Assert.Equal(50_000, battery.DesignMwh.Data);
        Assert.NotEqual(ValueStatus.Ok, battery.FullMwh.Status);
        Assert.NotEqual(ValueStatus.Ok, battery.CycleCount.Status);
    }
}
