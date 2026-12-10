using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>A power from the IGCL energy counter needs two readings of one GPU; a reset, a stale or a too-close reading never gives a number.</summary>
public class IgclEnergyTrackerTests
{
    private const string A = "luid_0x00000000_0x0001a2b3";
    private const string B = "luid_0x00000000_0x0001a2b4";

    [Fact]
    public void TheFirstReadingHasNoPowerAndTheSecondHasWatts()
    {
        var t = new IgclEnergyTracker();
        var first = t.Update(A, 1_000_000, 10_000_000);
        Assert.False(first.Ok);
        Assert.Equal(IgclResult.NeedsTwoSamples, first.Code);

        var second = t.Update(A, 16_000_000, 12_000_000);
        Assert.True(second.Ok);
        Assert.Equal(7.5, second.Number, 6);
    }

    [Fact]
    public void TwoGpusKeepTheirOwnLastReading()
    {
        var t = new IgclEnergyTracker();
        t.Update(A, 0, 1_000_000);
        t.Update(B, 0, 1_000_000);
        Assert.Equal(10.0, t.Update(A, 20_000_000, 3_000_000).Number, 6);
        Assert.Equal(5.0, t.Update(B, 10_000_000, 3_000_000).Number, 6);
    }

    [Fact]
    public void AReadingTooCloseKeepsTheOldOneSoTheNextWindowIsLonger()
    {
        var t = new IgclEnergyTracker();
        t.Update(A, 0, 1_000_000);
        Assert.Equal(IgclResult.NeedsTwoSamples, t.Update(A, 1_000_000, 1_100_000).Code);

        // 2 s after the FIRST reading: 4 J over 2 s = 2 W (not 3 J over the 1.9 s since the too-close one).
        var r = t.Update(A, 4_000_000, 3_000_000);
        Assert.True(r.Ok);
        Assert.Equal(2.0, r.Number, 6);
    }

    [Fact]
    public void AResetCounterGivesAnErrorCodeAndStartsAFreshWindow()
    {
        var t = new IgclEnergyTracker();
        t.Update(A, 9_000_000, 1_000_000);
        var reset = t.Update(A, 1_000, 3_000_000);
        Assert.False(reset.Ok);
        Assert.Equal(IgclResult.PowerWindowRejected, reset.Code);

        var next = t.Update(A, 2_001_000, 4_000_000);
        Assert.True(next.Ok);
        Assert.Equal(2.0, next.Number, 6);
    }

    [Fact]
    public void ATimestampThatDidNotAdvanceGivesAnErrorCode()
    {
        var t = new IgclEnergyTracker();
        t.Update(A, 0, 5_000_000);
        Assert.Equal(IgclResult.PowerWindowRejected, t.Update(A, 100, 5_000_000).Code);
        Assert.Equal(IgclResult.PowerWindowRejected, t.Update(A, 200, 4_000_000).Code);
    }

    [Fact]
    public void AStaleFirstReadingIsReplacedAndNothingIsReported()
    {
        var t = new IgclEnergyTracker();
        t.Update(A, 0, 1_000_000);
        // 120 s later: over the 60 s ceiling, so no power, and this reading becomes the new start.
        Assert.Equal(IgclResult.NeedsTwoSamples, t.Update(A, 100_000_000, 121_000_000).Code);
        var r = t.Update(A, 104_000_000, 123_000_000);
        Assert.True(r.Ok);
        Assert.Equal(2.0, r.Number, 6);
    }

    [Fact]
    public void ForgettingAGpuMakesItsNextReadingAFirstOne()
    {
        var t = new IgclEnergyTracker();
        t.Update(A, 0, 1_000_000);
        t.Forget(A);
        Assert.Equal(IgclResult.NeedsTwoSamples, t.Update(A, 5_000_000, 3_000_000).Code);
    }

    [Theory]
    [InlineData(0UL, 1_000_000UL, 5UL, 1_000_000UL, (int)IgclEnergyWindow.TimestampDidNotAdvance)]
    [InlineData(10UL, 1_000_000UL, 5UL, 2_000_000UL, (int)IgclEnergyWindow.CounterWentBackwards)]
    [InlineData(0UL, 0UL, 5UL, 199_999UL, (int)IgclEnergyWindow.TooClose)]
    [InlineData(0UL, 0UL, 5UL, 200_000UL, (int)IgclEnergyWindow.Usable)]
    [InlineData(0UL, 0UL, 5UL, 60_000_000UL, (int)IgclEnergyWindow.Usable)]
    [InlineData(0UL, 0UL, 5UL, 60_000_001UL, (int)IgclEnergyWindow.TooOld)]
    public void TheWindowCheckSaysWhichRuleAPairBreaks(ulong e1, ulong t1, ulong e2, ulong t2, int expected) =>
        Assert.Equal((IgclEnergyWindow)expected, IgclUnits.CheckEnergyWindow(e1, t1, e2, t2));
}
