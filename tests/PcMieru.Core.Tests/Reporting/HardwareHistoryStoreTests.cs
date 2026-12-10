using PcMieru.Core;
using PcMieru.Core.Reporting;
using PcMieru.Core.Tests.Collection;

namespace PcMieru.Core.Tests.Reporting;

/// <summary>
/// The bounded store behind <c>get_hardware_history</c> (SPEC-1208 §5.2): points go by age, count and bytes, series by count and by
/// configuration, and nothing is ever filled in or interpolated. Time is a <see cref="ManualClock"/>, so every cut and every age-out lands
/// exactly where the test puts it.
/// </summary>
public sealed class HardwareHistoryStoreTests
{
    private const string Gen = "cpu:8";

    private static readonly HardwareSeriesKey ClockKey = new(HardwareHistoryCategory.Cpu, "cpu", "effectiveClockMhz");
    private static readonly HardwareSeriesKey PowerKey = new(HardwareHistoryCategory.Cpu, "cpu", "packagePowerWatts");
    private static readonly HardwareSeriesKey FanKey = new(HardwareHistoryCategory.Gpu, "gpu-1", "fanActualRpm");

    [Fact]
    public void A_series_never_observed_reads_as_not_collected_with_the_fixed_reason()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);

        var series = store.Read(Query(ClockKey), Gen);

        Assert.Equal(ValueStatus.NotCollected, series.State);
        Assert.Equal(HardwareHistoryReasons.NoObservation, series.Reason);
        Assert.Empty(series.Points);
        Assert.False(series.Truncated);
        Assert.Equal(0, series.DroppedCount);
        Assert.Equal(Gen, series.TopologyGeneration);
        Assert.Equal(HardwareHistoryStore.PeriodMs, series.PeriodMs);
        Assert.Equal(clock.GetUtcNow(), series.ToUtc);
        Assert.Equal(TimeSpan.FromSeconds(120), series.ToUtc - series.FromUtc);
        Assert.Equal(0, store.SeriesCount);
        Assert.False(store.Knows(HardwareHistoryCategory.Cpu, "cpu"));
    }

    [Fact]
    public void Points_come_back_oldest_first_and_the_limit_keeps_the_newest()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);
        AppendRun(store, clock, ClockKey, 10, 20, 30, 40, 50);

        var all = store.Read(Query(ClockKey), Gen);
        Assert.Equal([10, 20, 30, 40, 50], Values(all));
        Assert.Equal(ValueStatus.Ok, all.State);
        Assert.Null(all.Reason);
        Assert.False(all.Truncated);
        Assert.Equal(0, all.DroppedCount);
        Assert.Equal(HardwareSegmentCut.Start, all.Points[0].Cut);
        Assert.All(all.Points.Skip(1), p => Assert.Null(p.Cut));
        Assert.All(all.Points, p => Assert.Equal(0, p.Segment));
        Assert.True(all.Points.Zip(all.Points.Skip(1)).All(pair => pair.First.TakenAtUtc < pair.Second.TakenAtUtc));

        var newest = store.Read(Query(ClockKey, limit: 3), Gen);
        Assert.Equal([30, 40, 50], Values(newest));
        Assert.True(newest.Truncated);
        Assert.Equal(0, newest.DroppedCount);
        Assert.Equal(5, store.PointCount(ClockKey));
    }

    [Fact]
    public void A_reading_not_newer_than_the_last_is_a_duplicate_and_not_a_point()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);
        Assert.Equal(HardwareAppendOutcome.Added, store.Append(ClockKey, Gen, Ok(clock, 1)));

        Assert.Equal(HardwareAppendOutcome.Duplicate, store.Append(ClockKey, Gen, Ok(clock, 2)));
        var earlier = new HardwareLiveReading(clock.GetUtcNow().AddSeconds(-1), 2000, Value.Ok(3.0, "pdh"));
        Assert.Equal(HardwareAppendOutcome.Duplicate, store.Append(ClockKey, Gen, earlier));
        Assert.Equal(1, store.PointCount(ClockKey));
        Assert.Equal([1], Values(store.Read(Query(ClockKey), Gen)));

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(HardwareAppendOutcome.Added, store.Append(ClockKey, Gen, Ok(clock, 4)));
        Assert.Equal([1, 4], Values(store.Read(Query(ClockKey), Gen)));
    }

    [Fact]
    public void The_window_hides_older_points_and_after_two_minutes_they_are_gone()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);
        _ = store.Append(ClockKey, Gen, Ok(clock, 1));
        clock.Advance(TimeSpan.FromSeconds(10));
        _ = store.Append(ClockKey, Gen, Ok(clock, 2));

        var recent = store.Read(Query(ClockKey, windowSec: 5), Gen);
        Assert.Equal([2], Values(recent));
        Assert.False(recent.Truncated);
        Assert.Equal(clock.GetUtcNow().AddSeconds(-5), recent.FromUtc);

        clock.Advance(TimeSpan.FromSeconds(10));
        var outside = store.Read(Query(ClockKey, windowSec: 5), Gen);
        Assert.Equal(ValueStatus.NotCollected, outside.State);
        Assert.Equal(HardwareHistoryReasons.OutsideWindow, outside.Reason);
        Assert.Empty(outside.Points);
        Assert.Equal(2, store.PointCount(ClockKey));

        // 131 s after the first point and 121 s after the last: both aged out, the series is over, the device is still remembered.
        clock.Advance(TimeSpan.FromSeconds(111));
        var aged = store.Read(Query(ClockKey), Gen);
        Assert.Equal(ValueStatus.NotCollected, aged.State);
        Assert.Equal(HardwareHistoryReasons.NoObservation, aged.Reason);
        Assert.Equal(0, aged.DroppedCount);
        Assert.Equal(0, store.SeriesCount);
        Assert.Equal(0, store.PointCount(ClockKey));
        Assert.True(store.Knows(HardwareHistoryCategory.Cpu, "cpu"));
        Assert.False(store.Knows(HardwareHistoryCategory.Gpu, "cpu"));
    }

    [Fact]
    public void A_window_longer_than_the_cap_or_a_limit_outside_the_cap_is_clamped()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);
        AppendRun(store, clock, ClockKey, 1, 2, 3);

        var wide = store.Read(new HardwareHistoryQuery(ClockKey, TimeSpan.FromMinutes(10), 1000), Gen);
        Assert.Equal(TimeSpan.FromSeconds(120), wide.ToUtc - wide.FromUtc);
        Assert.Equal(3, wide.Points.Count);

        var one = store.Read(new HardwareHistoryQuery(ClockKey, TimeSpan.Zero, 0), Gen);
        Assert.Equal(TimeSpan.FromSeconds(120), one.ToUtc - one.FromUtc);
        Assert.Equal([3], Values(one));
        Assert.True(one.Truncated);
    }

    [Fact]
    public void The_count_cap_drops_the_oldest_and_counts_them()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock, maxPointsPerSeries: 3);
        AppendRun(store, clock, ClockKey, 10, 20, 30, 40, 50);

        Assert.Equal(3, store.PointCount(ClockKey));
        var series = store.Read(Query(ClockKey), Gen);
        Assert.Equal([30, 40, 50], Values(series));
        Assert.Equal(2, series.DroppedCount);
        Assert.True(series.Truncated);
    }

    [Fact]
    public void A_gap_a_source_change_and_a_host_restart_each_start_a_new_segment()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);
        _ = store.Append(ClockKey, Gen, Ok(clock, 1));
        clock.Advance(TimeSpan.FromSeconds(2));
        _ = store.Append(ClockKey, Gen, Ok(clock, 2));
        clock.Advance(TimeSpan.FromSeconds(8));
        _ = store.Append(ClockKey, Gen, Ok(clock, 3));
        clock.Advance(TimeSpan.FromSeconds(2));
        _ = store.Append(ClockKey, Gen, Ok(clock, 4, source: "sensorhost"));
        clock.Advance(TimeSpan.FromSeconds(2));
        _ = store.Append(ClockKey, Gen, Ok(clock, 5, source: "sensorhost"), hostRestarted: true);
        clock.Advance(TimeSpan.FromSeconds(2));
        _ = store.Append(ClockKey, Gen, Ok(clock, 6, source: "sensorhost"));

        var points = store.Read(Query(ClockKey), Gen).Points;
        Assert.Equal(
            [HardwareSegmentCut.Start, null, HardwareSegmentCut.Gap, HardwareSegmentCut.SourceChanged, HardwareSegmentCut.HostRestarted, null],
            points.Select(p => p.Cut).ToArray());
        Assert.Equal([0, 0, 1, 2, 3, 3], points.Select(p => p.Segment).ToArray());
    }

    [Fact]
    public void A_gap_of_exactly_five_seconds_is_not_a_cut()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);
        _ = store.Append(ClockKey, Gen, Ok(clock, 1));
        clock.Advance(HardwareHistoryStore.GapAfter);
        _ = store.Append(ClockKey, Gen, Ok(clock, 2));
        clock.Advance(HardwareHistoryStore.GapAfter + TimeSpan.FromMilliseconds(1));
        _ = store.Append(ClockKey, Gen, Ok(clock, 3));

        var points = store.Read(Query(ClockKey), Gen).Points;
        Assert.Equal([HardwareSegmentCut.Start, null, HardwareSegmentCut.Gap], points.Select(p => p.Cut).ToArray());
    }

    [Fact]
    public void A_new_generation_replaces_the_series_and_carries_what_was_lost()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);
        AppendRun(store, clock, ClockKey, 1, 2);
        clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(HardwareAppendOutcome.ReplacedSeries, store.Append(ClockKey, "cpu:16", Ok(clock, 3)));

        var current = store.Read(Query(ClockKey), "cpu:16");
        Assert.Equal([3], Values(current));
        Assert.Equal("cpu:16", current.TopologyGeneration);
        Assert.Equal(2, current.DroppedCount);
        Assert.True(current.Truncated);
        Assert.Equal(HardwareSegmentCut.Start, current.Points[0].Cut);

        var old = store.Read(Query(ClockKey), Gen);
        Assert.Equal(ValueStatus.Gone, old.State);
        Assert.Equal(HardwareHistoryReasons.ConfigurationChanged, old.Reason);
        Assert.Empty(old.Points);
        Assert.True(old.Truncated);
        Assert.Equal(3, old.DroppedCount);
        Assert.Equal(Gen, old.TopologyGeneration);

        // Not knowing the configuration of the moment reads the series as it was recorded.
        var unknown = store.Read(Query(ClockKey), null);
        Assert.Equal([3], Values(unknown));
        Assert.Equal("cpu:16", unknown.TopologyGeneration);
    }

    [Fact]
    public void The_series_cap_evicts_the_series_least_recently_appended()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock, maxSeries: 2);
        _ = store.Append(ClockKey, Gen, Ok(clock, 1));
        clock.Advance(TimeSpan.FromSeconds(2));
        _ = store.Append(PowerKey, Gen, Ok(clock, 2));
        clock.Advance(TimeSpan.FromSeconds(2));
        _ = store.Append(ClockKey, Gen, Ok(clock, 3));
        clock.Advance(TimeSpan.FromSeconds(2));

        _ = store.Append(FanKey, "gpu:1", Ok(clock, 4, source: "sensorhost"));

        Assert.Equal(2, store.SeriesCount);
        Assert.Equal(0, store.PointCount(PowerKey));
        Assert.Equal(HardwareHistoryReasons.NoObservation, store.Read(Query(PowerKey), Gen).Reason);
        Assert.Equal([1, 3], Values(store.Read(Query(ClockKey), Gen)));
        Assert.Equal([4], Values(store.Read(Query(FanKey), "gpu:1")));
        Assert.True(store.Knows(HardwareHistoryCategory.Cpu, "cpu"));
    }

    [Fact]
    public void The_byte_cap_drops_the_oldest_point_of_all_series_and_keeps_the_newest()
    {
        const long cap = 1500;
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock, maxBytes: cap);
        for (var i = 0; i < 20; i++)
        {
            if (i > 0)
            {
                clock.Advance(TimeSpan.FromSeconds(2));
            }

            _ = store.Append(i % 2 == 0 ? ClockKey : PowerKey, Gen, Ok(clock, i));
        }

        Assert.InRange(store.EstimatedBytes, 1, cap);
        var clocks = store.Read(Query(ClockKey), Gen);
        var powers = store.Read(Query(PowerKey), Gen);
        Assert.True(clocks.Points.Count + powers.Points.Count < 20, "the cap kept nothing out");
        Assert.Equal(20, clocks.Points.Count + powers.Points.Count + clocks.DroppedCount + powers.DroppedCount);
        Assert.True(clocks.DroppedCount > 0 && powers.DroppedCount > 0);
        Assert.InRange(Math.Abs(clocks.DroppedCount - powers.DroppedCount), 0, 1);
        Assert.Equal(18, Values(clocks)[^1]);
        Assert.Equal(19, Values(powers)[^1]);
        Assert.True(clocks.Truncated && powers.Truncated);
        Assert.True(clocks.Points[0].TakenAtUtc > powers.Points[0].TakenAtUtc.AddSeconds(-4), "the oldest point was not the one dropped");
    }

    [Fact]
    public void An_unsupported_note_survives_the_age_out_and_an_ok_reading_clears_it()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);
        var unsupported = new HardwareLiveReading(clock.GetUtcNow(), 0, Value.Unsupported<double>("sensorhost", "noFanSensor"));
        _ = store.Append(FanKey, "gpu:1", unsupported);

        var fresh = store.Read(Query(FanKey), "gpu:1");
        Assert.Equal(ValueStatus.Unsupported, fresh.State);
        Assert.Equal("noFanSensor", fresh.Reason);
        Assert.Single(fresh.Points);
        Assert.Equal(ValueStatus.Unsupported, fresh.Points[0].Reading.Status);

        clock.Advance(TimeSpan.FromSeconds(130));
        var aged = store.Read(Query(FanKey), "gpu:1");
        Assert.Equal(0, store.SeriesCount);
        Assert.Equal(ValueStatus.Unsupported, aged.State);
        Assert.Equal("noFanSensor", aged.Reason);
        Assert.Empty(aged.Points);

        _ = store.Append(FanKey, "gpu:1", Ok(clock, 1200, source: "sensorhost"));
        Assert.Equal(ValueStatus.Ok, store.Read(Query(FanKey), "gpu:1").State);
        clock.Advance(TimeSpan.FromSeconds(130));
        var gone = store.Read(Query(FanKey), "gpu:1");
        Assert.Equal(ValueStatus.NotCollected, gone.State);
        Assert.Equal(HardwareHistoryReasons.NoObservation, gone.Reason);
    }

    [Fact]
    public void A_reading_that_was_not_collected_is_a_point_and_sets_the_state_when_it_is_the_last()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock);
        _ = store.Append(ClockKey, Gen, Ok(clock, 1));
        clock.Advance(TimeSpan.FromSeconds(2));
        _ = store.Append(ClockKey, Gen, new HardwareLiveReading(clock.GetUtcNow(), 2000, Value.NotCollected<double>("pdh", "counterGap")));

        var both = store.Read(Query(ClockKey), Gen);
        Assert.Equal(2, both.Points.Count);
        Assert.Equal(ValueStatus.Ok, both.State);
        Assert.Equal(ValueStatus.NotCollected, both.Points[1].Reading.Status);
        Assert.Equal("counterGap", both.Points[1].Reading.Detail);
        Assert.Null(both.Points[1].Cut);

        var last = store.Read(Query(ClockKey, limit: 1), Gen);
        Assert.Equal(ValueStatus.NotCollected, last.State);
        Assert.Equal("counterGap", last.Reason);
        Assert.Single(last.Points);
    }

    [Fact]
    public void The_limits_given_to_the_constructor_never_widen_the_product_ones()
    {
        var clock = new ManualClock();
        var store = new HardwareHistoryStore(clock, maxPointsPerSeries: 1000, maxSeries: 1000, maxBytes: long.MaxValue);
        for (var i = 0; i < 61; i++)
        {
            if (i > 0)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
            }

            _ = store.Append(ClockKey, Gen, Ok(clock, i));
        }

        Assert.Equal(HardwareHistoryStore.MaxPointsPerSeries, store.PointCount(ClockKey));
        Assert.Equal(1, store.Read(Query(ClockKey), Gen).DroppedCount);

        for (var i = 1; i <= HardwareHistoryStore.MaxSeries + 1; i++)
        {
            _ = store.Append(new HardwareSeriesKey(HardwareHistoryCategory.Gpu, "gpu-" + i, "temperatureCelsius"), "gpu:1", Ok(clock, i, source: "sensorhost"));
        }

        Assert.Equal(HardwareHistoryStore.MaxSeries, store.SeriesCount);
        Assert.True(store.EstimatedBytes <= HardwareHistoryStore.MaxBytes);
    }

    private static HardwareLiveReading Ok(ManualClock clock, double value, string source = "pdh", string? quality = null) =>
        new(clock.GetUtcNow(), 2000, Value.Ok(value, source), quality);

    private static HardwareHistoryQuery Query(HardwareSeriesKey key, int windowSec = 120, int limit = 60) =>
        new(key, TimeSpan.FromSeconds(windowSec), limit);

    private static double[] Values(HardwareHistorySeries series) => series.Points.Select(p => p.Reading.Data).ToArray();

    private static void AppendRun(HardwareHistoryStore store, ManualClock clock, HardwareSeriesKey key, params double[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            if (i > 0)
            {
                clock.Advance(TimeSpan.FromSeconds(2));
            }

            Assert.Equal(HardwareAppendOutcome.Added, store.Append(key, Gen, Ok(clock, values[i])));
        }
    }
}
