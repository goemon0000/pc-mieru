using System.Text.Json.Serialization;
using PcMieru.Wire;
namespace PcMieru.Core.Reporting;

/// <summary>What <see cref="HardwareHistoryStore.Append"/> did with a reading.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<HardwareAppendOutcome>))]
public enum HardwareAppendOutcome
{
    /// <summary>The reading became a new point.</summary>
    Added,

    /// <summary>The reading is not newer than the last point of its series (the same frame read twice): nothing was recorded or counted.</summary>
    Duplicate,

    /// <summary>The series existed under another configuration generation; it was dropped (counted) and started again with this reading.</summary>
    ReplacedSeries,
}

/// <summary>
/// The bounded in-memory history (SPEC-1208 §5.2): per series at most <see cref="MaxPointsPerSeries"/> points of the last <see cref="MaxAge"/>,
/// per process at most <see cref="MaxSeries"/> series and <see cref="MaxBytes"/> (an estimate that counts the index too). Points are kept oldest
/// first with the cut that begins each segment (start, gap, source change, host restart); a reading that is not newer than the last point
/// is a duplicate frame and is never counted twice. Eviction order: age, then the count of the series (oldest point first), then the series
/// cap (the series appended to least recently goes), then the byte cap (the oldest point of any series goes first). Ageing out is the normal
/// life of a point and is not counted as dropped; every other eviction is. Thread-safe; nothing here touches a disk or a timer.
/// </summary>
public sealed class HardwareHistoryStore
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(120);

    /// <summary>Two periods and a margin: a longer silence between two points cuts the series.</summary>
    public static readonly TimeSpan GapAfter = TimeSpan.FromSeconds(5);

    public const int MaxPointsPerSeries = 60;
    public const int MaxSeries = 32;
    public const long MaxBytes = 1024 * 1024;

    /// <summary>The nominal period of every series (SPEC-1208 §3.1: a live reading every two seconds).</summary>
    public const int PeriodMs = 2000;

    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly int _maxPoints;
    private readonly int _maxSeries;
    private readonly long _maxBytes;
    private readonly Dictionary<HardwareSeriesKey, Series> _series = [];
    private readonly Dictionary<HardwareSeriesKey, UnsupportedNote> _unsupported = [];
    private readonly Dictionary<(HardwareHistoryCategory Category, string DeviceId), long> _seen = [];
    private long _bytes;
    private long _sequence;

    /// <param name="clock">The clock the window is measured on (tests move it by hand).</param>
    /// <param name="maxPointsPerSeries">Smaller limits than the product's, for tests only; never larger.</param>
    public HardwareHistoryStore(TimeProvider? clock = null, int maxPointsPerSeries = MaxPointsPerSeries, int maxSeries = MaxSeries, long maxBytes = MaxBytes)
    {
        _clock = clock ?? TimeProvider.System;
        _maxPoints = Math.Clamp(maxPointsPerSeries, 1, MaxPointsPerSeries);
        _maxSeries = Math.Clamp(maxSeries, 1, MaxSeries);
        _maxBytes = Math.Clamp(maxBytes, 1, MaxBytes);
    }

    public int SeriesCount
    {
        get
        {
            lock (_gate)
            {
                return _series.Count;
            }
        }
    }

    /// <summary>The estimate the byte cap is applied to: every point and every index entry.</summary>
    public long EstimatedBytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    public int PointCount(HardwareSeriesKey key)
    {
        lock (_gate)
        {
            return _series.TryGetValue(key, out var series) ? series.Points.Count : 0;
        }
    }

    /// <summary>True when a point of this device was ever recorded in this process (its points may have gone by now).</summary>
    public bool Knows(HardwareHistoryCategory category, string deviceId)
    {
        lock (_gate)
        {
            return _seen.ContainsKey((category, deviceId));
        }
    }

    /// <summary>Records one reading under the configuration generation it was taken in. Never throws for a reading; see <see cref="HardwareAppendOutcome"/>.</summary>
    public HardwareAppendOutcome Append(HardwareSeriesKey key, string generation, HardwareLiveReading reading, bool hostRestarted = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(generation);
        ArgumentNullException.ThrowIfNull(reading);
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            EvictAged(now);
            Remember((key.Category, key.DeviceId));
            var outcome = HardwareAppendOutcome.Added;
            var carried = 0;
            if (_series.TryGetValue(key, out var series) && !string.Equals(series.Generation, generation, StringComparison.Ordinal))
            {
                // Another configuration: the old points are not continued under the same id. Their loss is counted so the reader sees it.
                carried = series.Points.Count + series.Dropped;
                Remove(series);
                series = null;
                outcome = HardwareAppendOutcome.ReplacedSeries;
            }

            if (series is null)
            {
                while (_series.Count >= _maxSeries)
                {
                    Remove(_series.Values.MinBy(s => s.LastAppend)!);
                }

                series = new Series(key, generation) { Dropped = carried };
                _series[key] = series;
                _bytes += series.OverheadBytes;
            }
            else if (series.Points.Count > 0 && reading.TakenAtUtc <= series.Points[^1].TakenAtUtc)
            {
                return HardwareAppendOutcome.Duplicate;
            }

            Note(key, reading.Reading);
            var cut = CutOf(series, reading, hostRestarted);
            if (cut is not null && cut != HardwareSegmentCut.Start)
            {
                series.Segment++;
            }

            var point = new HardwareHistoryPoint(reading.TakenAtUtc, reading.IntervalMs, reading.Reading, reading.Quality, series.Segment, cut);
            series.Points.Add(point);
            _bytes += PointBytes(point);
            series.LastAppend = ++_sequence;
            while (series.Points.Count > _maxPoints)
            {
                DropOldest(series);
            }

            EvictBytes();
            return outcome;
        }
    }

    /// <summary>
    /// The newest <c>Limit</c> points of the last <c>Window</c>, oldest first. <paramref name="currentGeneration"/> is the configuration of the
    /// moment (null: not known): a series recorded under another one is gone, not continued.
    /// </summary>
    public HardwareHistorySeries Read(HardwareHistoryQuery query, string? currentGeneration)
    {
        ArgumentNullException.ThrowIfNull(query);
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            EvictAged(now);
            var window = query.Window <= TimeSpan.Zero ? MaxAge : query.Window > MaxAge ? MaxAge : query.Window;
            var from = now - window;
            var limit = Math.Clamp(query.Limit, 1, _maxPoints);
            if (!_series.TryGetValue(query.Key, out var series))
            {
                return Empty(query.Key, currentGeneration, from, now, HardwareHistoryReasons.NoObservation, truncated: false, dropped: 0);
            }

            if (currentGeneration is not null && !string.Equals(series.Generation, currentGeneration, StringComparison.Ordinal))
            {
                return new HardwareHistorySeries(
                    query.Key, currentGeneration, from, now, PeriodMs, ValueStatus.Gone, HardwareHistoryReasons.ConfigurationChanged, [],
                    Truncated: true, DroppedCount: series.Points.Count + series.Dropped);
            }

            var first = 0;
            while (first < series.Points.Count && series.Points[first].TakenAtUtc < from)
            {
                first++;
            }

            var inWindow = series.Points.Count - first;
            var skipped = Math.Max(0, inWindow - limit);
            var points = series.Points.GetRange(first + skipped, inWindow - skipped).ToArray();
            var truncated = skipped > 0 || series.Dropped > 0;
            if (points.Length == 0)
            {
                var reason = series.Points.Count > 0 ? HardwareHistoryReasons.OutsideWindow : HardwareHistoryReasons.NoObservation;
                return Empty(query.Key, series.Generation, from, now, reason, truncated, series.Dropped);
            }

            var (state, why) = StateOf(points);
            return new HardwareHistorySeries(query.Key, series.Generation, from, now, PeriodMs, state, why, points, truncated, series.Dropped);
        }
    }

    // A series with no points: unsupported with the reason the source gave when a reading of it said so and nothing ok came since; otherwise
    // not collected with the fixed reason. "fanActualRpm is unsupported" is therefore said even after its points have aged out.
    private HardwareHistorySeries Empty(HardwareSeriesKey key, string? generation, DateTimeOffset from, DateTimeOffset to, string reason, bool truncated, int dropped) =>
        _unsupported.TryGetValue(key, out var note)
            ? new HardwareHistorySeries(key, generation, from, to, PeriodMs, ValueStatus.Unsupported, note.Reason, [], truncated, dropped)
            : new HardwareHistorySeries(key, generation, from, to, PeriodMs, ValueStatus.NotCollected, reason, [], truncated, dropped);

    // The state of a series with points: ok when any point is, unsupported when every point is, otherwise what the last point says.
    private static (ValueStatus State, string? Reason) StateOf(HardwareHistoryPoint[] points)
    {
        var allUnsupported = true;
        foreach (var point in points)
        {
            if (point.Reading.IsOk)
            {
                return (ValueStatus.Ok, null);
            }

            allUnsupported &= point.Reading.Status == ValueStatus.Unsupported;
        }

        var last = points[^1].Reading;
        return allUnsupported ? (ValueStatus.Unsupported, last.Detail) : (last.Status, last.Detail);
    }

    private static HardwareSegmentCut? CutOf(Series series, HardwareLiveReading reading, bool hostRestarted)
    {
        if (series.Points.Count == 0)
        {
            return HardwareSegmentCut.Start;
        }

        if (hostRestarted)
        {
            return HardwareSegmentCut.HostRestarted;
        }

        var last = series.Points[^1];
        if (!string.Equals(last.Reading.Source, reading.Reading.Source, StringComparison.Ordinal))
        {
            return HardwareSegmentCut.SourceChanged;
        }

        return reading.TakenAtUtc - last.TakenAtUtc > GapAfter ? HardwareSegmentCut.Gap : null;
    }

    private void Note(HardwareSeriesKey key, Value<double> reading)
    {
        if (reading.Status == ValueStatus.Unsupported)
        {
            if (_unsupported.TryGetValue(key, out var old))
            {
                _bytes -= old.Bytes;
            }

            while (_unsupported.Count >= _maxSeries && !_unsupported.ContainsKey(key))
            {
                var oldest = _unsupported.MinBy(n => n.Value.Sequence);
                _bytes -= oldest.Value.Bytes;
                _ = _unsupported.Remove(oldest.Key);
            }

            var note = new UnsupportedNote(reading.Detail ?? "unsupported", ++_sequence, key);
            _unsupported[key] = note;
            _bytes += note.Bytes;
        }
        else if (reading.Status == ValueStatus.Ok && _unsupported.Remove(key, out var gone))
        {
            _bytes -= gone.Bytes;
        }
    }

    private void Remember((HardwareHistoryCategory Category, string DeviceId) device)
    {
        while (_seen.Count >= _maxSeries * 2 && !_seen.ContainsKey(device))
        {
            _ = _seen.Remove(_seen.MinBy(d => d.Value).Key);
        }

        _seen[device] = ++_sequence;
    }

    private void EvictAged(DateTimeOffset now)
    {
        var cutoff = now - MaxAge;
        List<Series>? emptied = null;
        foreach (var series in _series.Values)
        {
            while (series.Points.Count > 0 && series.Points[0].TakenAtUtc < cutoff)
            {
                _bytes -= PointBytes(series.Points[0]);
                series.Points.RemoveAt(0);
            }

            if (series.Points.Count == 0)
            {
                (emptied ??= []).Add(series);
            }
        }

        if (emptied is not null)
        {
            // A series whose every point has aged out is over: it is not kept (and does not count towards the caps). What it was unsupported
            // for is remembered separately, and that the device was seen is too.
            foreach (var series in emptied)
            {
                Remove(series);
            }
        }
    }

    private void EvictBytes()
    {
        while (_bytes > _maxBytes)
        {
            Series? victim = null;
            foreach (var series in _series.Values)
            {
                if (series.Points.Count > 0 && (victim is null || series.Points[0].TakenAtUtc < victim.Points[0].TakenAtUtc))
                {
                    victim = series;
                }
            }

            if (victim is null)
            {
                return;
            }

            DropOldest(victim);
            if (victim.Points.Count == 0)
            {
                Remove(victim);
            }
        }
    }

    private void DropOldest(Series series)
    {
        _bytes -= PointBytes(series.Points[0]);
        series.Points.RemoveAt(0);
        series.Dropped++;
    }

    private void Remove(Series series)
    {
        foreach (var point in series.Points)
        {
            _bytes -= PointBytes(point);
        }

        _bytes -= series.OverheadBytes;
        _ = _series.Remove(series.Key);
    }

    // The estimate of what a point costs: the record and its boxed value, plus two bytes per character of its texts.
    private static long PointBytes(HardwareHistoryPoint point) =>
        96 + 2L * ((point.Reading.Source?.Length ?? 0) + (point.Reading.Detail?.Length ?? 0) + (point.Quality?.Length ?? 0));

    private sealed class Series(HardwareSeriesKey key, string generation)
    {
        public HardwareSeriesKey Key { get; } = key;

        public string Generation { get; } = generation;

        public List<HardwareHistoryPoint> Points { get; } = [];

        public int Dropped { get; set; }

        public int Segment { get; set; }

        public long LastAppend { get; set; }

        /// <summary>The index entry: the key texts, the generation, the list.</summary>
        public long OverheadBytes => 160 + 2L * (Key.DeviceId.Length + Key.Metric.Length + Generation.Length);
    }

    private sealed record UnsupportedNote(string Reason, long Sequence, HardwareSeriesKey Key)
    {
        public long Bytes => 64 + 2L * (Reason.Length + Key.DeviceId.Length + Key.Metric.Length);
    }
}
