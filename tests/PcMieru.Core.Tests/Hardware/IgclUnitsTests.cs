using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>The IGCL unit conversions: each one is the header's own statement (microjoules and microseconds give watts as they stand; the limits are milliwatts).</summary>
public class IgclUnitsTests
{
    [Fact]
    public void MicrojoulesPerMicrosecondIsWatts()
    {
        // 15 J over 2 s = 7.5 W: 15_000_000 uJ over 2_000_000 us.
        Assert.True(IgclUnits.TryWattsFromEnergy(1_000_000, 10_000_000, 16_000_000, 12_000_000, out var watts, out var reason));
        Assert.Equal(7.5, watts, 6);
        Assert.Equal(string.Empty, reason);
    }

    [Fact]
    public void ACounterThatWentBackwardsGivesNoPower()
    {
        Assert.False(IgclUnits.TryWattsFromEnergy(5_000_000, 1_000_000, 4_000_000, 3_000_000, out var watts, out var reason));
        Assert.True(double.IsNaN(watts));
        Assert.Contains("backwards", reason);
    }

    [Theory]
    [InlineData(1_000_000UL, 1_000_000UL)]
    [InlineData(1_000_000UL, 900_000UL)]
    public void ATimestampThatDidNotAdvanceGivesNoPower(ulong t1, ulong t2)
    {
        Assert.False(IgclUnits.TryWattsFromEnergy(0, t1, 100, t2, out _, out var reason));
        Assert.Contains("did not advance", reason);
    }

    [Fact]
    public void AWindowThatIsTooShortOrTooOldGivesNoPower()
    {
        // 150 ms is under the 200 ms floor; 61 s is over the 60 s ceiling; exactly the limits are accepted.
        Assert.False(IgclUnits.TryWattsFromEnergy(0, 0, 10, 150_000, out _, out var shortReason));
        Assert.Contains("too close", shortReason);
        Assert.False(IgclUnits.TryWattsFromEnergy(0, 0, 10, 61_000_000, out _, out var oldReason));
        Assert.Contains("too old", oldReason);
        Assert.True(IgclUnits.TryWattsFromEnergy(0, 0, 200_000, 200_000, out var atFloor, out _));
        Assert.Equal(1.0, atFloor, 6);
        Assert.True(IgclUnits.TryWattsFromEnergy(0, 0, 60_000_000, 60_000_000, out var atCeiling, out _));
        Assert.Equal(1.0, atCeiling, 6);
    }

    [Fact]
    public void AnEnergyCounterOfAnyWidthDoesNotOverflowTheArithmetic()
    {
        Assert.True(IgclUnits.TryWattsFromEnergy(ulong.MaxValue - 2_000_000, 0, ulong.MaxValue, 1_000_000, out var watts, out _));
        Assert.Equal(2.0, watts, 6);
    }

    [Theory]
    [InlineData(35_000, true, 35.0)]
    [InlineData(1, true, 0.001)]
    [InlineData(0, false, 0.0)]
    [InlineData(-1, false, -0.001)]
    public void LimitsAreMilliwattsAndZeroOrNegativeIsNotALimit(int milliwatts, bool ok, double expected)
    {
        Assert.Equal(ok, IgclUnits.TryWattsFromMilliwatts(milliwatts, out var watts));
        Assert.Equal(expected, watts, 6);
    }

    [Theory]
    [InlineData(1350.0, true)]
    [InlineData(0.0, true)]
    [InlineData(-1.0, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    public void ANegativeFrequencyMeansNotKnown(double actual, bool ok) =>
        Assert.Equal(ok, IgclUnits.TryMhz(actual, out _));

    [Fact]
    public void UsedMemoryIsSizeMinusFree()
    {
        Assert.True(IgclUnits.TryUsedBytes(6UL << 30, 8UL << 30, out var used, out var total));
        Assert.Equal(2L << 30, used);
        Assert.Equal(8L << 30, total);
    }

    [Theory]
    [InlineData(0UL, 0UL)]
    [InlineData(9UL, 8UL)]
    [InlineData(1UL, ulong.MaxValue)]
    public void ASizeOfZeroOrAFreeAboveTheSizeIsNotAMemoryState(ulong free, ulong size) =>
        Assert.False(IgclUnits.TryUsedBytes(free, size, out _, out _));

    [Theory]
    [InlineData(0, "HBM")]
    [InlineData(1, "DDR")]
    [InlineData(2, "DDR3")]
    [InlineData(3, "DDR4")]
    [InlineData(4, "DDR5")]
    [InlineData(5, "LPDDR")]
    [InlineData(6, "LPDDR3")]
    [InlineData(7, "LPDDR4")]
    [InlineData(8, "LPDDR5")]
    [InlineData(9, "GDDR4")]
    [InlineData(10, "GDDR5")]
    [InlineData(11, "GDDR5X")]
    [InlineData(12, "GDDR6")]
    [InlineData(13, "GDDR6X")]
    [InlineData(14, "GDDR7")]
    [InlineData(15, null)]
    [InlineData(16, null)]
    [InlineData(-1, null)]
    public void MemoryTypesAreTheHeadersEnumAndUnknownIsNull(int type, string? expected) =>
        Assert.Equal(expected, IgclUnits.MemoryTypeName(type));

    [Theory]
    [InlineData(4, 7, true)]
    [InlineData(16, 32, true)]
    [InlineData(-1, 7, false)]
    [InlineData(0, 7, false)]
    [InlineData(8, 7, false)]
    public void ALinkNumberOfMinusOneMeansNotKnown(int value, int max, bool ok) =>
        Assert.Equal(ok, IgclUnits.TryLinkNumber(value, max, out _));
}
