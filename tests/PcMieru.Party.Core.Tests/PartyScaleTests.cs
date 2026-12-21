using PcMieru.Party.Ui;

namespace PcMieru.Party.Core.Tests;

/// <summary>
/// ⤢（拡大率の吸着）。表示倍率 150% / 200% で下限 0.8 を割っていた不具合（INV-01）の再発を止める。
/// </summary>
public class PartyScaleTests
{
    private const double Min = 0.8;
    private const double Max = 6.0;
    private const double Tol = 1e-9;

    public static TheoryData<double> Dpis => new() { 1.0, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0 };

    /// <summary>開始の拡大率を 0.8〜6.0 の範囲で細かく振る（範囲の外側も少し足す）。</summary>
    private static IEnumerable<double> StartScales()
    {
        for (double s = 0.5; s <= 6.5 + 1e-9; s += 0.05) yield return Math.Round(s, 2);
    }

    [Theory]
    [MemberData(nameof(Dpis))]
    public void Result_always_stays_inside_the_bounds(double dpi)
    {
        foreach (double start in StartScales())
        {
            double s = start;
            for (int i = 0; i < 12; i++)
            {
                s = PartyScale.NextSnap(s, dpi);
                Assert.True(s >= Min - Tol && s <= Max + Tol, $"dpi {dpi}: start {start}, press {i + 1} -> {s}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Dpis))]
    public void Result_is_a_whole_number_of_physical_pixels(double dpi)
    {
        foreach (double start in StartScales())
        {
            double s = PartyScale.NextSnap(start, dpi);
            double n = s * dpi;
            Assert.True(Math.Abs(n - Math.Round(n)) < 1e-6, $"dpi {dpi}: start {start} -> {s} ({n} px)");
        }
    }

    [Theory]
    [MemberData(nameof(Dpis))]
    public void Three_presses_come_back_to_the_start(double dpi)
    {
        foreach (double start in StartScales())
        {
            double first = PartyScale.NextSnap(start, dpi);
            double s = first;
            for (int i = 0; i < 3; i++) s = PartyScale.NextSnap(s, dpi);
            Assert.True(Math.Abs(s - first) < Tol, $"dpi {dpi}: start {start}: {first} -> {s}");
        }
    }

    [Fact]
    public void At_100_percent_it_cycles_1_2_3_like_before()
    {
        Assert.Equal(2.0, PartyScale.NextSnap(1.0, 1.0), 9);
        Assert.Equal(3.0, PartyScale.NextSnap(2.0, 1.0), 9);
        Assert.Equal(1.0, PartyScale.NextSnap(3.0, 1.0), 9);
    }

    [Fact]
    public void At_150_percent_it_cycles_2_3_4_physical_pixels()
    {
        double s = PartyScale.NextSnap(4.0 / 1.5, 1.5);          // 4 px（最後の段）の次は 2 px へ戻る
        Assert.Equal(2.0 / 1.5, s, 9);                           // 1.333
        s = PartyScale.NextSnap(s, 1.5);
        Assert.Equal(2.0, s, 9);
        s = PartyScale.NextSnap(s, 1.5);
        Assert.Equal(4.0 / 1.5, s, 9);                           // 2.667
        s = PartyScale.NextSnap(s, 1.5);
        Assert.Equal(2.0 / 1.5, s, 9);
    }

    [Fact]
    public void At_200_percent_it_cycles_1_1_5_2()
    {
        double s = PartyScale.NextSnap(1.0, 2.0);                // 2 px 相当 → 3 px
        Assert.Equal(1.5, s, 9);
        s = PartyScale.NextSnap(s, 2.0);
        Assert.Equal(2.0, s, 9);
        s = PartyScale.NextSnap(s, 2.0);
        Assert.Equal(1.0, s, 9);                                 // 下限 0.8 を割る 0.5 には戻らない
        s = PartyScale.NextSnap(s, 2.0);
        Assert.Equal(1.5, s, 9);
    }

    [Fact]
    public void Below_the_lowest_step_goes_to_the_lowest_step_first()
    {
        Assert.Equal(1.0, PartyScale.NextSnap(0.5, 2.0), 9);     // 0.5 = 1 px 相当 → 最小の 2 px
        Assert.Equal(2.0 / 1.5, PartyScale.NextSnap(0.67, 1.5), 9);
    }

    [Fact]
    public void Above_the_top_step_goes_back_to_the_lowest_step()
    {
        Assert.Equal(1.0, PartyScale.NextSnap(6.0, 1.0), 9);
        Assert.Equal(2.0 / 1.5, PartyScale.NextSnap(6.0, 1.5), 9);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.PositiveInfinity)]
    public void A_dpi_that_is_not_positive_counts_as_100_percent(double dpi)
    {
        foreach (double start in StartScales())
            Assert.Equal(PartyScale.NextSnap(start, 1.0), PartyScale.NextSnap(start, dpi), 9);
    }

    [Fact]
    public void A_scale_that_is_not_a_number_does_not_throw_and_lands_on_the_lowest_step()
    {
        Assert.Equal(1.0, PartyScale.NextSnap(double.NaN, 1.0), 9);
        Assert.Equal(1.0, PartyScale.NextSnap(double.PositiveInfinity, 2.0), 9);
    }
}
