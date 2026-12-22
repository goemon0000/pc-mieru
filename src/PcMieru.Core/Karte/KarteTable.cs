using System.Globalization;
using System.Text.Json.Serialization;
using PcMieru.Core.Resale;
using PcMieru.Wire;

namespace PcMieru.Core.Karte;

/// <summary>A month by the clock of this PC.</summary>
public readonly record struct KarteMonth(int Year, int Month) : IComparable<KarteMonth>
{
    private int Number => Year * 12 + Month - 1;

    public static KarteMonth Of(DateTimeOffset time, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(time, zone);
        return new(local.Year, local.Month);
    }

    public KarteMonth Plus(int months) => new((Number + months) / 12, (Number + months) % 12 + 1);
    public int CompareTo(KarteMonth other) => Number.CompareTo(other.Number);
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Year:0000}-{Month:00}");
}

/// <summary>The counters that only grow. One that goes down is a fact; why it did is not known.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<KarteCounter>))]
public enum KarteCounter
{
    PowerOnHours,
    DataWritten,
    PowerCycles
}

public sealed record KarteDrop(KarteCounter Counter, UInt128 From, UInt128 To);

[JsonConverter(typeof(CamelCaseEnumConverter<KarteRowKind>))]
public enum KarteRowKind
{
    /// <summary>The last record of the month has this drive or GPU.</summary>
    Values,

    /// <summary>No record was made in these months. Nothing is filled in.</summary>
    NoRecord,

    /// <summary>There are records, and this drive or GPU is not in them.</summary>
    Absent,

    /// <summary>There are records, and the list of drives or GPUs itself could not be read.</summary>
    NotRead
}

/// <param name="From">The first month of the row. Only a row without values can cover more than one month.</param>
/// <param name="WrittenSince">The growth since the row with values before this one. Null when either of the two was not measured.</param>
/// <param name="Since">When that earlier record was made, if it is not from the month directly before.</param>
/// <param name="First">There is no earlier row to compare with.</param>
public sealed record KarteRow(KarteRowKind Kind, KarteMonth From, KarteMonth To, DateTimeOffset? MeasuredAt = null,
    ConditionStorage? Drive = null, KarteGpu? Gpu = null, UInt128? WrittenSince = null, DateTimeOffset? Since = null, bool First = false);

/// <summary>What is taken for one drive or one GPU, over the months.</summary>
/// <param name="Name">The model name. Null when it was not measured.</param>
/// <param name="Ordinal">1, 2, ... when more than one line has the same name, else 0.</param>
/// <param name="Estimated">Two or more drives of this model and size were in one record, so which is which is an estimate.</param>
/// <param name="Drops">Why this line does not go on from an earlier one: the counters that went down, and between which values.</param>
public sealed record KarteLine(bool IsGpu, string? Name, int Ordinal, bool Estimated, IReadOnlyList<KarteDrop> Drops, IReadOnlyList<KarteRow> Rows);

/// <summary>
/// The monthly table of docs/SPEC-RESALE.md §9. A row is one month and one drive (or GPU), from the last record of that month. It states
/// differences between records and nothing about what they mean.
/// </summary>
/// <param name="Records">The records in the table's reach: those with a trusted clock.</param>
/// <param name="ClockUntrusted">Records left out, because the time in them cannot be right.</param>
public sealed record KarteTable(IReadOnlyList<KarteLine> Lines, int Records, int Months, int ClockUntrusted)
{
    private sealed class Track
    {
        public required (string? Name, long? Size) Key { get; init; }
        public required IReadOnlyList<KarteDrop> Drops { get; init; }
        public List<(int Month, ConditionStorage Drive)> Seen { get; } = [];
        public UInt128?[] Last { get; } = new UInt128?[3];
        public bool Closed { get; set; }

        /// <summary>When the power-on hours in <see cref="Last"/> were measured.</summary>
        public DateTimeOffset HoursAt { get; private set; }

        /// <summary>The drive's place among the drives of its model and size in the last record that has it.</summary>
        public int Place { get; private set; }

        public void Add(int month, DateTimeOffset time, ConditionStorage drive, int place)
        {
            Seen.Add((month, drive));
            Place = place;
            var counters = Counters(drive);
            HoursAt = counters[0] is null ? HoursAt : time;
            for (var i = 0; i < Last.Length; i++)
            {
                Last[i] = counters[i] ?? Last[i];
            }
        }

        public IReadOnlyList<KarteDrop> DropsTo(ConditionStorage drive)
        {
            var counters = Counters(drive);
            return Enumerable.Range(0, Last.Length).Where(i => counters[i] < Last[i])
                .Select(i => new KarteDrop((KarteCounter)i, Last[i]!.Value, counters[i]!.Value)).ToArray();
        }
    }

    public static KarteTable Build(IEnumerable<KarteDocument> records, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var all = records.ToArray();
        var trusted = all.Where(r => r.Condition.ClockTrusted).Select(r => (Time: r.MeasuredAt(), Record: r))
            .OrderBy(r => r.Time).ThenBy(r => r.Record.Id, StringComparer.Ordinal).ToArray();
        // The last record of a month stands for the month. Lines are built from those alone, so the clean-up of older records changes nothing here.
        var last = trusted.GroupBy(r => KarteMonth.Of(r.Time, zone)).OrderBy(g => g.Key).Select(g => (Month: g.Key, g.Last().Time, g.Last().Record)).ToArray();
        // A drive that was asleep gives its name and not its size. Where the name has one size only, that is the one.
        var sizes = last.SelectMany(r => r.Record.Condition.Storage.Data ?? []).Select(Key).Where(k => k is { Name: not null, Size: not null }).Distinct()
            .GroupBy(k => k.Name!, StringComparer.Ordinal).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Size, StringComparer.Ordinal);
        var months = last.Select(r => new MonthRecord(r.Month, r.Time, r.Record, [.. (r.Record.Condition.Storage.Data ?? []).Select(d => (Whole(Key(d)), d))])).ToArray();
        return new([.. Drives(months), .. Gpus(months)], trusted.Length, months.Length, all.Length - trusted.Length);

        (string? Name, long? Size) Whole((string? Name, long? Size) key) => key is { Name: { } name, Size: null } ? (name, sizes.GetValueOrDefault(name)) : key;
    }

    private sealed record MonthRecord(KarteMonth Month, DateTimeOffset Time, KarteDocument Record,
        IReadOnlyList<((string? Name, long? Size) Key, ConditionStorage Drive)> Drives);

    private static IEnumerable<KarteLine> Drives(MonthRecord[] months)
    {
        var tracks = new List<Track>();
        var doubled = new HashSet<(string?, long?)>();
        for (var m = 0; m < months.Length; m++)
        {
            foreach (var same in months[m].Drives.GroupBy(d => d.Key))
            {
                var drives = same.Select((d, place) => (d.Drive, Place: place)).OrderByDescending(d => Counters(d.Drive)[0] ?? 0).ToArray();
                if (drives.Length > 1)
                {
                    doubled.Add(same.Key);
                }

                Continue(tracks, same.Key, drives, m, months[m].Time);
            }
        }

        foreach (var track in tracks)
        {
            var twins = tracks.Where(t => t.Key.Name == track.Key.Name).ToArray();
            yield return new(false, track.Key.Name, twins.Length > 1 ? Array.IndexOf(twins, track) + 1 : 0,
                doubled.Contains(track.Key), track.Drops, DriveRows(months, track));
        }
    }

    /// <summary>
    /// Gives every drive of one model and size the open line it can continue: none of the growing counters may go down. As many as possible
    /// are matched. A drive that fits no line, while a line is left over, starts a new one and closes the old.
    /// </summary>
    private static void Continue(List<Track> tracks, (string?, long?) key, (ConditionStorage Drive, int Place)[] drives, int month, DateTimeOffset time)
    {
        var open = tracks.Where(t => t.Key == key && !t.Closed).OrderByDescending(t => t.Last[0] ?? 0).ToArray();
        var pairs = new Pair?[drives.Length, open.Length];
        for (var d = 0; d < drives.Length; d++)
        {
            for (var i = 0; i < open.Length; i++)
            {
                pairs[d, i] = Pair.Of(open[i], drives[d].Drive, drives[d].Place, time);
            }
        }

        var lines = Math.Max(drives.Length, open.Length) <= MostWeighed ? Weigh(pairs) : Chain(pairs);
        var left = new Queue<Track>(open.Where((_, i) => !lines.Contains(i)));
        for (var d = 0; d < drives.Length; d++)
        {
            var (drive, place) = drives[d];
            if (lines[d] >= 0)
            {
                open[lines[d]].Add(month, time, drive, place);
                continue;
            }

            IReadOnlyList<KarteDrop> drops = [];
            if (left.TryDequeue(out var old))
            {
                old.Closed = true;
                drops = old.DropsTo(drive);
            }

            var track = new Track { Key = key, Drops = drops };
            track.Add(month, time, drive, place);
            tracks.Add(track);
        }
    }

    /// <summary>Up to so many drives of one model and size, every combination is weighed. A record is untrusted and can hold more.</summary>
    private const int MostWeighed = 5;

    /// <summary>What speaks against one drive going on with one line. No pair at all when a counter would go down.</summary>
    /// <param name="Hours">The growth of the power-on hours. Null when either of the two was not measured.</param>
    /// <param name="TooFast">The power-on hours grew by more than the time that went by. It speaks against the pair and does not rule it out.</param>
    /// <param name="Moved">How far the drive is from the place it had among its equals.</param>
    private sealed record Pair(double? Hours, bool TooFast, int Moved)
    {
        public static Pair? Of(Track line, ConditionStorage drive, int place, DateTimeOffset time)
        {
            if (line.DropsTo(drive).Count > 0)
            {
                return null;
            }

            double? hours = Counters(drive)[0] is { } now && line.Last[0] is { } then ? (double)(now - then) : null;
            return new(hours, hours > (time - line.HoursAt).TotalHours + 24, Math.Abs(place - line.Place));
        }
    }

    /// <summary>
    /// The line of every drive (-1: none). The most drives go on; then the fewest hours that cannot be; then growths nearest to each other,
    /// because drives in one PC run for the same time; then the fewest changes of place, which is all there is when hours were not measured.
    /// </summary>
    private static int[] Weigh(Pair?[,] pairs)
    {
        var (drives, open) = (pairs.GetLength(0), pairs.GetLength(1));
        var lines = new int[drives];
        var best = new int[drives];
        (int Without, int TooFast, double Apart, int Moved) least = (int.MaxValue, 0, 0, 0);
        Try(0, 0);
        return best;

        void Try(int d, int without)
        {
            if (without > least.Without)
            {
                return;
            }

            if (d == drives)
            {
                var cost = Cost(without);
                if (cost.CompareTo(least) < 0)
                {
                    least = cost;
                    lines.CopyTo(best, 0);
                }

                return;
            }

            for (var i = 0; i < open; i++)
            {
                if (pairs[d, i] is not null && Array.IndexOf(lines, i, 0, d) < 0)
                {
                    lines[d] = i;
                    Try(d + 1, without);
                }
            }

            lines[d] = -1;
            Try(d + 1, without + 1);
        }

        (int, int, double, int) Cost(int without)
        {
            var chosen = Enumerable.Range(0, drives).Where(d => lines[d] >= 0).Select(d => pairs[d, lines[d]]!).ToArray();
            var hours = chosen.Where(p => p.Hours is not null).Select(p => p.Hours!.Value).ToArray();
            var apart = 0.0;
            for (var a = 0; a < hours.Length; a++)
            {
                for (var b = a + 1; b < hours.Length; b++)
                {
                    apart += Math.Max(0, Math.Abs(hours[a] - hours[b]) - 1); // the counters step by a whole hour
                }
            }

            return (without, chosen.Count(p => p.TooFast), apart, chosen.Sum(p => p.Moved));
        }
    }

    /// <summary>The same for a crowd, without weighing: both sides from the most used down, a free line first, and as many as possible.</summary>
    private static int[] Chain(Pair?[,] pairs)
    {
        var (drives, open) = (pairs.GetLength(0), pairs.GetLength(1));
        var taken = new int[open];
        Array.Fill(taken, -1);
        for (var d = 0; d < drives; d++)
        {
            Match(d, new bool[open]);
        }

        return [.. Enumerable.Range(0, drives).Select(d => Array.IndexOf(taken, d))];

        bool Match(int d, bool[] tried)
        {
            for (var i = 0; i < open; i++)
            {
                if (taken[i] < 0 && pairs[d, i] is not null)
                {
                    taken[i] = d;
                    return true;
                }
            }

            for (var i = 0; i < open; i++)
            {
                if (tried[i] || pairs[d, i] is null)
                {
                    continue;
                }

                tried[i] = true;
                if (Match(taken[i], tried))
                {
                    taken[i] = d;
                    return true;
                }
            }

            return false;
        }
    }

    private static KarteRow[] DriveRows(MonthRecord[] months, Track track)
    {
        var rows = new List<KarteRow>();
        for (var i = 0; i < track.Seen.Count; i++)
        {
            var (m, drive) = track.Seen[i];
            if (i == 0)
            {
                rows.Add(new(KarteRowKind.Values, months[m].Month, months[m].Month, months[m].Time, drive, First: true));
                continue;
            }

            var (before, earlier) = track.Seen[i - 1];
            Between(rows, months, before, m, r => ListRead(r, track.Key));
            UInt128? grown = Counters(drive)[1] is { } now && Counters(earlier)[1] is { } then ? now - then : null;
            rows.Add(new(KarteRowKind.Values, months[m].Month, months[m].Month, months[m].Time, drive, null, grown,
                months[before].Month.Plus(1) == months[m].Month ? null : months[before].Time));
        }

        // A line another one took over from ends there. A drive without a name or a size cannot be looked for.
        if (track is { Closed: false, Key: { Name: not null, Size: not null } })
        {
            Between(rows, months, track.Seen[^1].Month, months.Length, r => ListRead(r, track.Key));
        }

        return [.. rows];
    }

    /// <summary>Whether the record can tell that this drive is not in it: the list was read, and no drive that may be this one is without a name or a size.</summary>
    private static bool ListRead(MonthRecord month, (string? Name, long? Size) key) =>
        month.Record.Condition.Storage.IsOk && !month.Drives.Select(d => d.Key).Any(k => k != key && (k.Name is null || key.Name is null || k.Name == key.Name)
            && (k.Size is null || key.Size is null || k.Size == key.Size));

    // Two GPUs of one name have nothing that grows to tell them apart by. They keep the order the driver gives them in.
    private static IEnumerable<KarteLine> Gpus(MonthRecord[] months)
    {
        var lines = new List<(string? Name, int Nth, List<(int Month, KarteGpu Gpu)> Seen)>();
        for (var m = 0; m < months.Length; m++)
        {
            foreach (var same in (months[m].Record.GpuSensors.Data ?? []).GroupBy(g => g.Name.IsOk ? g.Name.Data : null))
            {
                var nth = 0;
                foreach (var gpu in same)
                {
                    nth++;
                    var at = lines.FindIndex(l => l.Name == same.Key && l.Nth == nth);
                    if (at < 0)
                    {
                        at = lines.Count;
                        lines.Add((same.Key, nth, []));
                    }

                    lines[at].Seen.Add((m, gpu));
                }
            }
        }

        foreach (var (name, nth, seen) in lines)
        {
            var rows = new List<KarteRow>();
            for (var i = 0; i < seen.Count; i++)
            {
                if (i > 0)
                {
                    Between(rows, months, seen[i - 1].Month, seen[i].Month, r => r.Record.GpuSensors.IsOk);
                }

                var month = months[seen[i].Month];
                rows.Add(new(KarteRowKind.Values, month.Month, month.Month, month.Time, Gpu: seen[i].Gpu, First: i == 0));
            }

            if (name is not null)
            {
                Between(rows, months, seen[^1].Month, months.Length, r => r.Record.GpuSensors.IsOk);
            }

            yield return new(true, name, lines.Count(l => l.Name == name) > 1 ? nth : 0, false, [], rows);
        }
    }

    /// <summary>
    /// The rows without values between two months that have them, or from the last one that has them to the last month with a record
    /// (<paramref name="to"/> is then the number of months). Months of one kind in a row become one row.
    /// </summary>
    private static void Between(List<KarteRow> rows, MonthRecord[] months, int from, int to, Func<MonthRecord, bool> listRead)
    {
        for (var m = from; m < to && m + 1 < months.Length; m++)
        {
            var hole = (First: months[m].Month.Plus(1), Last: months[m + 1].Month.Plus(-1));
            if (hole.First.CompareTo(hole.Last) <= 0)
            {
                Gap(KarteRowKind.NoRecord, hole.First, hole.Last);
            }

            if (m + 1 < to)
            {
                Gap(listRead(months[m + 1]) ? KarteRowKind.Absent : KarteRowKind.NotRead, months[m + 1].Month, months[m + 1].Month);
            }
        }

        void Gap(KarteRowKind kind, KarteMonth first, KarteMonth last)
        {
            if (rows[^1].Kind == kind)
            {
                rows[^1] = rows[^1] with { To = last };
            }
            else
            {
                rows.Add(new(kind, first, last));
            }
        }
    }

    private static (string? Name, long? Size) Key(ConditionStorage d) =>
        (d.Model.IsOk ? d.Model.Data : null, d.CapacityBytes.IsOk ? d.CapacityBytes.Data : null);

    /// <summary>In the order of <see cref="KarteCounter"/>.</summary>
    private static UInt128?[] Counters(ConditionStorage drive)
    {
        var health = drive.Health.Data;
        return health is null ? new UInt128?[3]
            : [Read(health.PowerOnHours), Read(health.DataWrittenBytes), Read(health.PowerCycles)];

        static UInt128? Read(ConditionValue<U128> value) => value.IsOk ? value.Data.Value : null;
    }
}
