using System.Buffers.Binary;
using System.Text;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.Core.Tests.Hardware;

public class BatteryTests
{
    private static RawPowerStatus Power(byte ac = 1, byte flag = 0, byte percent = 80, uint life = uint.MaxValue) => new(ac, flag, percent, life);

    private static RawBattery Laptop(uint design = 50_000, uint full = 45_000, uint cycles = 120, string chemistry = "LION", uint? state = 4, uint? voltage = 12_300, uint caps = BatteryNative.CapSystemBattery) =>
        new(caps, chemistry, design, full, cycles, state, voltage);

    private static Value<BatteryHardware> Build(RawPowerStatus power, IReadOnlyList<RawBattery> batteries, bool complete = true) =>
        BatteryBuilder.Build(power, new BatteryScan(batteries, complete));

    private static BatteryHardware Ok(Value<BatteryHardware> v)
    {
        Assert.Equal(ValueStatus.Ok, v.Status);
        return v.Data!;
    }

    [Fact]
    public void DesktopWithNoBatteryIsOneUnsupportedValueNotZeros()
    {
        var v = Build(Power(flag: 128, percent: 255), []);
        Assert.Equal(ValueStatus.Unsupported, v.Status);
        Assert.Equal("no battery in this PC", v.Detail);
        Assert.Null(v.Data);
    }

    [Theory]
    [InlineData(255, true)]
    [InlineData(255, false)]
    [InlineData(128, false)]
    public void AnUnknownPowerStatusOrAnUnreadDeviceIsNeverSaidToBeNoBattery(byte flag, bool complete)
    {
        var v = Build(Power(flag: flag, percent: 255), [], complete);
        Assert.Equal(ValueStatus.Unsupported, v.Status);
        Assert.Equal("battery status not reported", v.Detail);
    }

    [Fact]
    public void TheTagAnswerTellsAnEmptySlotFromAFailedQuestion()
    {
        Assert.Equal(7u, BatteryNative.ReadTag([7, 0, 0, 0], 0));
        Assert.Equal(0u, BatteryNative.ReadTag([0, 0, 0, 0], 0));
        Assert.Equal(0u, BatteryNative.ReadTag(null, 2));
        Assert.Null(BatteryNative.ReadTag(null, 5));
        Assert.Null(BatteryNative.ReadTag(null, 0));
        Assert.Null(BatteryNative.ReadTag([1, 0], 0));
    }

    [Fact]
    public void AUpsThatAlsoSaysSystemBatteryIsToldApartByItsShortTermFlag()
    {
        var ups = Laptop(caps: BatteryNative.CapSystemBattery | BatteryNative.CapShortTerm);
        Assert.Equal("no battery in this PC", Build(Power(flag: 128), [ups]).Detail);
        var alone = Ok(Build(Power(flag: 1), [ups]));
        Assert.True(alone.Details!.SystemBattery.IsOk);
        Assert.False(alone.Details.SystemBattery.Data);
        Assert.False(alone.DesignCapacityMilliwattHours.IsOk);
        // Next to a real battery the UPS adds nothing to it.
        Assert.Equal(50_000, Ok(Build(Power(flag: 1), [ups, Laptop()])).DesignCapacityMilliwattHours.Data);
    }

    [Fact]
    public void UpsIsNotASystemBattery()
    {
        var ups = Laptop(caps: 0);
        Assert.Equal(ValueStatus.Unsupported, Build(Power(flag: 128), [ups]).Status);
    }

    [Fact]
    public void ASystemBatteryIsFlaggedAsOneInTheDetails()
    {
        var b = Ok(Build(Power(flag: 1), [Laptop()]));
        Assert.Equal(ValueStatus.Ok, b.Details!.SystemBattery.Status);
        Assert.True(b.Details.SystemBattery.Data);
    }

    [Fact]
    public void AUsbUpsThatWindowsListsAsABatteryIsNotFlaggedAsTheSystemBattery()
    {
        // The power status of a desktop with a UPS does not say "no battery", so the category is Ok; the flag is what tells it from a laptop.
        var b = Ok(Build(Power(flag: 1), [Laptop(caps: 0)]));
        Assert.Equal(ValueStatus.Ok, b.Details!.SystemBattery.Status);
        Assert.False(b.Details.SystemBattery.Data);
    }

    [Fact]
    public void AnythingWhoseDriverGivesNoBatteryDetailsIsNotFlaggedAsTheSystemBattery()
    {
        // Neither true nor false: nothing was read that says what kind of battery it is.
        Assert.Equal(ValueStatus.Unsupported, Ok(Build(Power(flag: 1), [])).Details!.SystemBattery.Status);
        Assert.Equal(ValueStatus.Unsupported, Ok(Build(Power(flag: 1), [Laptop(caps: 0)], complete: false)).Details!.SystemBattery.Status);
    }

    [Fact]
    public void LaptopBatteryReportsChargeCapacityWearAndCycles()
    {
        var b = Ok(Build(Power(ac: 0, flag: 1, percent: 63, life: 5400), [Laptop(state: 2)]));
        Assert.Equal(63, b.ChargePercent.Data);
        Assert.False(b.OnAc.Data);
        Assert.Equal(50_000, b.DesignCapacityMilliwattHours.Data);
        Assert.Equal(45_000, b.FullChargeCapacityMilliwattHours.Data);
        Assert.Equal(10.0, b.WearPercent.Data);
        Assert.Equal(120, b.CycleCount.Data);
        Assert.Equal("Lithium-ion", b.Details!.Chemistry.Data);
        Assert.Equal("discharging", b.Details.Status.Data);
        Assert.Equal(12_300, b.Details.VoltageMillivolts.Data);
        Assert.Equal(90, b.Details.RemainingMinutes.Data);
    }

    [Fact]
    public void ChargingOnAcShowsNoRemainingTime()
    {
        var b = Ok(Build(Power(ac: 1, flag: 8, percent: 40), [Laptop(state: 5)]));
        Assert.True(b.OnAc.Data);
        Assert.Equal("charging", b.Details!.Status.Data);
        Assert.Equal(ValueStatus.Unsupported, b.Details.RemainingMinutes.Status);
    }

    [Fact]
    public void WearIsNeverNegative()
    {
        var b = Ok(Build(Power(), [Laptop(design: 40_000, full: 42_000)]));
        Assert.Equal(0.0, b.WearPercent.Data);
        Assert.Contains("at or above", b.WearPercent.Detail);
    }

    [Fact]
    public void WearIsRoundedToOneDecimal()
    {
        var b = Ok(Build(Power(), [Laptop(design: 53_000, full: 47_123)]));
        Assert.Equal(11.1, b.WearPercent.Data);
    }

    [Fact]
    public void ZeroCycleCountMeansNotReportedNotBrandNew()
    {
        var b = Ok(Build(Power(), [Laptop(cycles: 0)]));
        Assert.Equal(ValueStatus.Unsupported, b.CycleCount.Status);
    }

    [Fact]
    public void RelativeCapacityBatteryDoesNotInventMilliwattHours()
    {
        var b = Ok(Build(Power(), [Laptop(caps: BatteryNative.CapSystemBattery | BatteryNative.CapRelative)]));
        Assert.Equal(ValueStatus.Unsupported, b.DesignCapacityMilliwattHours.Status);
        Assert.Equal(ValueStatus.Unsupported, b.FullChargeCapacityMilliwattHours.Status);
        Assert.Equal(ValueStatus.Unsupported, b.WearPercent.Status);
    }

    [Fact]
    public void UnknownCapacityAndVoltageAreUnsupported()
    {
        var b = Ok(Build(Power(), [Laptop(design: BatteryNative.Unknown, full: 0, voltage: BatteryNative.Unknown)]));
        Assert.Equal(ValueStatus.Unsupported, b.DesignCapacityMilliwattHours.Status);
        Assert.Equal(ValueStatus.Unsupported, b.FullChargeCapacityMilliwattHours.Status);
        Assert.Equal(ValueStatus.Unsupported, b.Details!.VoltageMillivolts.Status);
    }

    [Fact]
    public void BatteryPresentButDriverGivesNoDetailsStillShowsChargeAndSaysWhy()
    {
        var b = Ok(Build(Power(ac: 0, flag: 1, percent: 55), []));
        Assert.Equal(55, b.ChargePercent.Data);
        Assert.Equal(ValueStatus.Unsupported, b.DesignCapacityMilliwattHours.Status);
        Assert.Equal(ValueStatus.Unsupported, b.WearPercent.Status);
        Assert.Equal(ValueStatus.Unsupported, b.Details!.Chemistry.Status);
        Assert.Equal("on battery", b.Details.Status.Data);
    }

    [Fact]
    public void ChargeLevelOutOfRangeIsUnsupported()
    {
        var b = Ok(Build(Power(percent: 255), [Laptop()]));
        Assert.Equal(ValueStatus.Unsupported, b.ChargePercent.Status);
    }

    [Fact]
    public void TwoBatteriesAreAddedUpAndSaidSo()
    {
        var b = Ok(Build(Power(), [Laptop(), Laptop(design: 10_000, full: 3_000)]));
        Assert.Contains("2 batteries", b.DesignCapacityMilliwattHours.Detail);
        Assert.Equal(60_000, b.DesignCapacityMilliwattHours.Data);
        Assert.Equal(48_000, b.FullChargeCapacityMilliwattHours.Data);
        Assert.Equal(20.0, b.WearPercent.Data);
        Assert.False(b.CycleCount.IsOk);
        Assert.Contains("2 batteries", b.CycleCount.Detail);
        Assert.Equal("Lithium-ion", b.Details!.Chemistry.Data);
        Assert.Contains("first", b.Details.VoltageMillivolts.Detail);
    }

    [Theory]
    [InlineData(0u, BatteryNative.CapSystemBattery)]
    [InlineData(BatteryNative.Unknown, BatteryNative.CapSystemBattery)]
    [InlineData(9_000u, BatteryNative.CapSystemBattery | BatteryNative.CapRelative)]
    public void ATotalIsNotGivenWhenOneBatteryDoesNotReportItsPart(uint full, uint caps)
    {
        var b = Ok(Build(Power(), [Laptop(), Laptop(design: 10_000, full: full, caps: caps)]));
        Assert.False(b.FullChargeCapacityMilliwattHours.IsOk);
        Assert.False(b.WearPercent.IsOk);
    }

    [Fact]
    public void TwoKindsOfBatteryHaveNoSingleChemistry() =>
        Assert.False(Ok(Build(Power(), [Laptop(), Laptop(chemistry: "LiP")])).Details!.Chemistry.IsOk);

    [Fact]
    public void OneReadBatteryIsNotTheWholePcWhenAnotherCouldNotBeRead()
    {
        var b = Ok(Build(Power(flag: 1), [Laptop()], complete: false));
        Assert.True(b.Details!.SystemBattery.Data);
        Assert.False(b.DesignCapacityMilliwattHours.IsOk);
        Assert.Contains("could not be read", b.DesignCapacityMilliwattHours.Detail);
        Assert.False(b.FullChargeCapacityMilliwattHours.IsOk);
        Assert.False(b.WearPercent.IsOk);
        Assert.False(b.CycleCount.IsOk);
        Assert.False(b.Details.Chemistry.IsOk);
    }

    [Theory]
    [InlineData("LION", "Lithium-ion")]
    [InlineData("LiP", "Lithium polymer")]
    [InlineData("NiMH", "Nickel metal hydride")]
    [InlineData("PbAc", "Lead acid")]
    public void ChemistryCodesGetPlainNames(string code, string expected) => Assert.Equal(expected, BatteryBuilder.ChemistryName(code));

    [Fact]
    public void UnknownChemistryCodeIsShownAsReported()
    {
        var b = Ok(Build(Power(), [Laptop(chemistry: "XYZ1")]));
        Assert.Equal("XYZ1", b.Details!.Chemistry.Data);
        var none = Ok(Build(Power(), [Laptop(chemistry: "")]));
        Assert.Equal(ValueStatus.Unsupported, none.Details!.Chemistry.Status);
    }

    [Theory]
    [InlineData(4u, "charging")]
    [InlineData(5u, "charging")]
    [InlineData(2u, "discharging")]
    [InlineData(1u, "plugged in, not charging")]
    [InlineData(0u, "idle")]
    [InlineData(10u, "discharging (critical)")]
    public void PowerStateFlagsAreWords(uint state, string expected) => Assert.Equal(expected, BatteryBuilder.StateName(state));

    [Fact]
    public void BatteryInformationIsParsedFromTheIoctlLayout()
    {
        var b = new byte[36];
        BinaryPrimitives.WriteUInt32LittleEndian(b, BatteryNative.CapSystemBattery);
        Encoding.ASCII.GetBytes("LION").CopyTo(b, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), 57_000);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16), 51_000);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(32), 301);
        var info = BatteryNative.ParseInformation(b)!;
        Assert.Equal(BatteryNative.CapSystemBattery, info.Capabilities);
        Assert.Equal("LION", info.Chemistry);
        Assert.Equal(57_000u, info.DesignedCapacity);
        Assert.Equal(51_000u, info.FullChargedCapacity);
        Assert.Equal(301u, info.CycleCount);
    }

    [Fact]
    public void ShortIoctlAnswersAreNotParsed()
    {
        Assert.Null(BatteryNative.ParseInformation(new byte[35]));
        Assert.Equal((null, null), BatteryNative.ParseStatus(new byte[15]));
    }

    [Fact]
    public void BatteryStatusIsParsedFromTheIoctlLayout()
    {
        var b = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 12_450);
        Assert.Equal((4u, 12_450u), BatteryNative.ParseStatus(b));
    }

    [Fact]
    public void IoctlRequestsHaveTheDocumentedSizes()
    {
        Assert.Equal(12, BatteryNative.QueryInformation(7, 0).Length);
        Assert.Equal(20, BatteryNative.WaitStatus(7).Length);
        Assert.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(BatteryNative.WaitStatus(7)));
    }

    [Trait("Category", "RealMachine")]
    [Fact]
    public void RealCollectionRunsOnThisMachineWithoutThrowing()
    {
        var v = BatteryCollector.Collect();
        Assert.True(v.Status is ValueStatus.Ok or ValueStatus.Unsupported or ValueStatus.Error, v.Detail);
        if (v.Status == ValueStatus.Ok)
        {
            Assert.InRange(v.Data!.ChargePercent.Data, 0, 100);
        }
    }
}
