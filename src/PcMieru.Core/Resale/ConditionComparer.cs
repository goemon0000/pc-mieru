using System.Globalization;
using System.Text.Json.Serialization;
using PcMieru.Wire;

namespace PcMieru.Core.Resale;

/// <summary>What the two measurements say about one value.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<ConditionRowKind>))]
public enum ConditionRowKind
{
    /// <summary>Both were measured and are the same.</summary>
    Same,

    /// <summary>A part or a value that should stay the same is different.</summary>
    Changed,

    /// <summary>A value that only ever grows is lower in the PC that arrived.</summary>
    Decreased,

    /// <summary>Not measured on one side, or not measured in the same way. Never counted as a match.</summary>
    NotCompared,

    /// <summary>A part that only one of the two measurements has.</summary>
    OnlyOne,

    /// <summary>A value that changes with use or settings. The difference is shown and is not counted as one.</summary>
    Moved,
}

[JsonConverter(typeof(CamelCaseEnumConverter<ConditionPart>))]
public enum ConditionPart { System, Cpu, Memory, Modules, Gpu, Storage, Battery, Display, Os }

[JsonConverter(typeof(CamelCaseEnumConverter<ConditionUnit>))]
public enum ConditionUnit { Text, Count, Hours, Bytes, MemoryBytes, MilliwattHours, Celsius, Percent, Number, YesNo }

[JsonConverter(typeof(CamelCaseEnumConverter<ConditionSide>))]
public enum ConditionSide { Seller, Arrived }

/// <summary>Why two values that were both read are still not compared.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<ConditionReason>))]
public enum ConditionReason { None, UnitsMayDiffer, NameCutShort, NoCounterpart }

/// <summary>A value that was measured. Counters keep all 128 bits; they never pass through a double.</summary>
public sealed record ConditionReading(ConditionUnit Unit, string Text, UInt128 Count, double Number)
{
    public static ConditionReading Of(string text) => new(ConditionUnit.Text, text, 0, 0);
    public static ConditionReading Of(ConditionUnit unit, UInt128 count) => new(unit, "", count, 0);
    public static ConditionReading Of(ConditionUnit unit, double number) => new(unit, "", 0, number);

    public bool IsCounter => Unit is ConditionUnit.Count or ConditionUnit.Hours or ConditionUnit.Bytes
        or ConditionUnit.MemoryBytes or ConditionUnit.MilliwattHours;
}

/// <param name="Item">The label of the value: the part after "report.resale.".</param>
/// <param name="Before">The seller's value; null when it was not measured.</param>
/// <param name="After">The value of the PC that arrived; null when it was not measured.</param>
public sealed record ConditionRow(ConditionRowKind Kind, ConditionPart Part, string Item, ConditionReading? Before, ConditionReading? After)
{
    /// <summary>Which of several parts: its model or name.</summary>
    public string? Name { get; init; }

    /// <summary>Tells parts of the same name apart; 0 when the name is enough.</summary>
    public int Number { get; init; }

    /// <summary>The side that has the part, for one that has no counterpart.</summary>
    public ConditionSide? Side { get; init; }

    /// <summary>Several parts share this model, so which one is which is an estimate.</summary>
    public bool Estimated { get; init; }

    public ConditionReason Reason { get; init; }
}

public sealed record ConditionComparison(ConditionDocument Seller, ConditionDocument Arrived, IReadOnlyList<ConditionRow> Rows)
{
    /// <summary>Windows and the USB boot can read different things.</summary>
    public bool EnvironmentsDiffer => Seller.Producer.Environment != Arrived.Producer.Environment;

    /// <summary>The "arrived" measurement is not the later one. Only said when both clocks can be trusted.</summary>
    public bool OutOfOrder => Seller.ClockTrusted && Arrived.ClockTrusted && At(Arrived) <= At(Seller);

    public int Count(ConditionRowKind kind) => Rows.Count(r => r.Kind == kind);

    /// <summary>Values that both sides measured.</summary>
    public int Compared => Rows.Count(r => r.Kind is not (ConditionRowKind.NotCompared or ConditionRowKind.OnlyOne));

    public int Differences => Rows.Count(r => r.Kind is ConditionRowKind.Changed or ConditionRowKind.Decreased or ConditionRowKind.OnlyOne);

    private static DateTimeOffset At(ConditionDocument document) => DateTimeOffset.Parse(document.MeasuredAtUtc, CultureInfo.InvariantCulture);
}

/// <summary>
/// Puts the seller's measurement next to the one of the PC that arrived (docs/SPEC-RESALE.md §7). The form has no serial number, so this can
/// say that values match or differ, never that it is the same unit.
/// </summary>
public static class ConditionComparer
{
    private enum Rule { Fixed, Grows, Rises, Moves }

    public static ConditionComparison Compare(ConditionDocument seller, ConditionDocument arrived) =>
        new(seller, arrived, new Run(seller, arrived).Rows());

    private sealed record Pair<T>(T? Before, T? After, bool Estimated, bool Unsure) where T : class;

    private sealed class Run(ConditionDocument a, ConditionDocument b)
    {
        private readonly List<ConditionRow> _rows = [];
        private readonly bool _mixed = a.Producer.Environment != b.Producer.Environment;

        public IReadOnlyList<ConditionRow> Rows()
        {
            Text(ConditionPart.System, "manufacturer", a.System.Manufacturer, b.System.Manufacturer);
            Text(ConditionPart.System, "model", a.System.Product, b.System.Product);
            Text(ConditionPart.Cpu, "model", a.Cpu.Name, b.Cpu.Name);
            Add(ConditionPart.Cpu, "coreCount", Whole(a.Cpu.Cores), Whole(b.Cpu.Cores));
            Add(ConditionPart.Memory, "capacity", Size(a.Memory.TotalBytes, ConditionUnit.MemoryBytes), Size(b.Memory.TotalBytes, ConditionUnit.MemoryBytes));
            Modules();
            Gpus();
            Storage();
            Battery();
            Displays();
            Text(ConditionPart.System, "bios", a.System.BiosVersion, b.System.BiosVersion, Rule.Moves);
            Text(ConditionPart.Os, "os", a.Os.Name, b.Os.Name, Rule.Moves);
            Text(ConditionPart.Os, "edition", a.Os.Edition, b.Os.Edition, Rule.Moves);
            Text(ConditionPart.Os, "version", a.Os.DisplayVersion, b.Os.DisplayVersion, Rule.Moves);
            return _rows;
        }

        // ---- lists ----

        private void Modules()
        {
            if (!Lists(ConditionPart.Modules, a.Memory.Modules, b.Memory.Modules, out var before, out var after)) return;
            // Two modules of one part number are interchangeable here: nothing that is compared tells them apart, so no pairing is estimated.
            var pairs = Match(before, after,
                key: m => Known(m.PartNumber) is { } part && m.CapacityBytes.IsOk ? part + "\n" + m.CapacityBytes.Data : null,
                order: null,
                partial: (x, y) => Known(x.PartNumber) is { } p && p == Known(y.PartNumber) || Equal(x.CapacityBytes, y.CapacityBytes),
                conflict: (x, y) => Differ(x.PartNumber, y.PartNumber) || Conflict(x.CapacityBytes, y.CapacityBytes),
                blank: m => Known(m.PartNumber) is null && !m.CapacityBytes.IsOk);
            Emit(ConditionPart.Modules, pairs, m => Shown(m.PartNumber), m => Size(m.CapacityBytes, ConditionUnit.MemoryBytes), (x, y, name) =>
            [
                Row(ConditionPart.Modules, "partNumber", Shown(x.PartNumber), Shown(y.PartNumber)),
                Row(ConditionPart.Modules, "capacity", Size(x.CapacityBytes, ConditionUnit.MemoryBytes), Size(y.CapacityBytes, ConditionUnit.MemoryBytes)),
            ]);
        }

        private void Gpus()
        {
            if (!Lists(ConditionPart.Gpu, a.Gpus, b.Gpus, out var before, out var after)) return;
            // The name comes from the driver on Windows and from a list on the USB stick; the PCI ID is the same in both.
            var pairs = Match(before, after,
                key: g => Known(g.PciId),
                order: null,
                partial: (x, y) => Known(x.Name) is { } name && name == Known(y.Name),
                conflict: (x, y) => Differ(x.PciId, y.PciId),
                blank: g => Known(g.PciId) is null && Known(g.Name) is null);
            Emit(ConditionPart.Gpu, pairs, g => Shown(g.Name), g => Shown(g.PciId), (x, y, name) =>
                Known(x.PciId) is { } id && id == Known(y.PciId)
                    ? [Row(ConditionPart.Gpu, "pciId", Shown(x.PciId), Shown(y.PciId))]
                    : [Row(ConditionPart.Gpu, "model", Shown(x.Name), Shown(y.Name))]);
        }

        private void Storage()
        {
            if (!Lists(ConditionPart.Storage, a.Storage, b.Storage, out var before, out var after)) return;
            var pairs = Match(before, after,
                key: s => Known(s.Model) is { } model && s.CapacityBytes.IsOk ? model + "\n" + s.CapacityBytes.Data : null,
                order: s => s.Health is { IsOk: true, Data: { PowerOnHours: { IsOk: true } hours } } ? hours.Data.Value : null,
                partial: (x, y) => Known(x.Model) is { } model && model == Known(y.Model) || CutShort(x, y),
                conflict: (x, y) => (Differ(x.Model, y.Model) && !CutShort(x, y)) || Conflict(x.CapacityBytes, y.CapacityBytes),
                blank: s => Known(s.Model) is null);
            Emit(ConditionPart.Storage, pairs, s => Shown(s.Model), s => Size(s.CapacityBytes, ConditionUnit.Bytes), Drive);
        }

        private List<ConditionRow> Drive(ConditionStorage x, ConditionStorage y, string? name)
        {
            const ConditionPart part = ConditionPart.Storage;
            var model = Row(part, "model", Shown(x.Model), Shown(y.Model));
            var rows = new List<ConditionRow>
            {
                CutShort(x, y) ? model with { Kind = ConditionRowKind.NotCompared, Reason = ConditionReason.NameCutShort } : model,
                Row(part, "capacity", Size(x.CapacityBytes, ConditionUnit.Bytes), Size(y.CapacityBytes, ConditionUnit.Bytes)),
            };
            if (x.Health is not { IsOk: true, Data: { } p } || y.Health is not { IsOk: true, Data: { } q })
            {
                rows.Add(new(ConditionRowKind.NotCompared, part, "compare.health", null, null));
                return rows;
            }

            var nvme = p.Kind == "nvme" || q.Kind == "nvme";
            var bothNvme = p.Kind == "nvme" && q.Kind == "nvme";
            // Attribute 9 of an ATA drive has no fixed unit. Windows shows the raw number, the USB stick may have converted it.
            var hours = Row(part, bothNvme ? "compare.hours" : "compare.hoursReported",
                Counter(p.PowerOnHours, bothNvme ? ConditionUnit.Hours : ConditionUnit.Count),
                Counter(q.PowerOnHours, bothNvme ? ConditionUnit.Hours : ConditionUnit.Count), Rule.Grows);
            rows.Add(!bothNvme && (_mixed || p.Kind != q.Kind) && hours is { Before: not null, After: not null }
                ? hours with { Kind = ConditionRowKind.NotCompared, Reason = ConditionReason.UnitsMayDiffer } : hours);
            Reading("powerCycles", true, Counter(p.PowerCycles), Counter(q.PowerCycles), Rule.Grows);
            Reading("unsafeShutdowns", nvme, Counter(p.UnsafeShutdowns), Counter(q.UnsafeShutdowns), Rule.Grows);
            Reading("written", true, Counter(p.DataWrittenBytes, ConditionUnit.Bytes), Counter(q.DataWrittenBytes, ConditionUnit.Bytes), Rule.Grows);
            Reading("read", true, Counter(p.DataReadBytes, ConditionUnit.Bytes), Counter(q.DataReadBytes, ConditionUnit.Bytes), Rule.Grows);
            Reading("mediaErrors", nvme, Counter(p.MediaErrors), Counter(q.MediaErrors), Rule.Grows);
            Reading("reallocated", !bothNvme, Counter(p.ReallocatedSectors), Counter(q.ReallocatedSectors), Rule.Rises);
            Reading("temperature", true, Real(p.TemperatureC, ConditionUnit.Celsius), Real(q.TemperatureC, ConditionUnit.Celsius), Rule.Moves);
            Reading("wear", nvme, Real(p.PercentageUsed, ConditionUnit.Percent), Real(q.PercentageUsed, ConditionUnit.Percent), Rule.Moves);
            Reading("spare", nvme, Real(p.AvailableSparePercent, ConditionUnit.Percent), Real(q.AvailableSparePercent, ConditionUnit.Percent), Rule.Moves);
            return rows;

            // As in the listing: a reading this kind of drive does not have is left out, not called "not measured".
            void Reading(string item, bool applies, ConditionReading? before, ConditionReading? after, Rule rule)
            {
                if (applies || before is not null || after is not null) rows.Add(Row(part, item, before, after, rule));
            }
        }

        // The USB stick falls back to a name the kernel cuts to 16 characters when a drive does not answer.
        private bool CutShort(ConditionStorage x, ConditionStorage y)
        {
            if (!_mixed || !Equal(x.CapacityBytes, y.CapacityBytes) || Known(x.Model) is not { } p || Known(y.Model) is not { } q || p == q) return false;
            var (shorter, longer) = p.Length < q.Length ? (p, q) : (q, p);
            return shorter.Length is 15 or 16 && longer.StartsWith(shorter, StringComparison.Ordinal);
        }

        private void Battery()
        {
            const ConditionPart part = ConditionPart.Battery;
            if (a.Battery is not { IsOk: true, Data: { Present.IsOk: true } x } || b.Battery is not { IsOk: true, Data: { Present.IsOk: true } y })
            {
                _rows.Add(new(ConditionRowKind.NotCompared, part, "present", Present(a.Battery), Present(b.Battery)));
                return;
            }

            if (x.Present.Data != y.Present.Data)
            {
                _rows.Add(new(ConditionRowKind.OnlyOne, part, "present", null, null) { Side = x.Present.Data ? ConditionSide.Seller : ConditionSide.Arrived });
                return;
            }

            if (!x.Present.Data)
            {
                Add(part, "present", Present(a.Battery), Present(b.Battery));
                return;
            }

            var design = Row(part, "design", Size(x.DesignMwh, ConditionUnit.MilliwattHours), Size(y.DesignMwh, ConditionUnit.MilliwattHours));
            // The USB stick works out the energy from the charge and the voltage, so the last digits can differ.
            _rows.Add(_mixed && design.Kind == ConditionRowKind.Changed && Math.Abs(x.DesignMwh.Data - y.DesignMwh.Data) * 100d <= x.DesignMwh.Data
                ? design with { Kind = ConditionRowKind.Same } : design);
            Add(part, "full", Size(x.FullMwh, ConditionUnit.MilliwattHours), Size(y.FullMwh, ConditionUnit.MilliwattHours), Rule.Moves);
            Add(part, "cycles", Whole(x.CycleCount), Whole(y.CycleCount), Rule.Grows);
        }

        private static ConditionReading? Present(ConditionValue<ConditionBattery> battery) =>
            battery is { IsOk: true, Data: { Present: { IsOk: true } present } } ? ConditionReading.Of(ConditionUnit.YesNo, present.Data ? 1 : 0d) : null;

        // Only the built-in panel: a monitor on the seller's desk is not part of the PC. The resolution is a setting, the size is not.
        private void Displays()
        {
            const ConditionPart part = ConditionPart.Display;
            if (!Lists(part, a.Displays, b.Displays, out var all, out var others)) return;
            if (all.Concat(others).Any(d => !d.Internal.IsOk))
            {
                _rows.Add(new(ConditionRowKind.NotCompared, part, "diagonal", null, null));
                return;
            }

            static ConditionDisplay[] Panels(ConditionDisplay[] list) =>
                [.. list.Where(d => d.Internal.Data).OrderBy(d => d.DiagonalInches.IsOk ? d.DiagonalInches.Data : double.MaxValue)];
            var (before, after) = (Panels(all), Panels(others));
            for (var i = 0; i < Math.Max(before.Length, after.Length); i++)
            {
                var x = i < before.Length ? Real(before[i].DiagonalInches, ConditionUnit.Number) : null;
                var y = i < after.Length ? Real(after[i].DiagonalInches, ConditionUnit.Number) : null;
                if (i >= before.Length || i >= after.Length)
                {
                    _rows.Add(new(ConditionRowKind.OnlyOne, part, "diagonal", x, y) { Side = i < before.Length ? ConditionSide.Seller : ConditionSide.Arrived });
                    continue;
                }

                var row = Row(part, "diagonal", x, y);
                // The panel reports millimetres to Windows and centimetres to the USB stick.
                var tolerance = (_mixed ? 0.3 : 0.1) + 1e-9;
                _rows.Add(row.Kind == ConditionRowKind.Changed && Math.Abs(x!.Number - y!.Number) <= tolerance
                    ? row with { Kind = ConditionRowKind.Same } : row);
            }
        }

        // A list that was not read is one "not compared" row: an empty list means "none" only when it was read.
        private bool Lists<T>(ConditionPart part, ConditionValue<T[]> before, ConditionValue<T[]> after, out T[] x, out T[] y)
        {
            (x, y) = (before.Data ?? [], after.Data ?? []);
            if (before.IsOk && after.IsOk) return true;
            _rows.Add(new(ConditionRowKind.NotCompared, part, "", null, null));
            return false;
        }

        // ---- pairing ----

        /// <summary>
        /// Pairs without relying on the order of the lists: first by the whole identity, then by the half of it that both sides have. What is
        /// left has no counterpart, unless a part that could not be identified might be the one.
        /// </summary>
        private static List<Pair<T>> Match<T>(T[] before, T[] after, Func<T, string?> key, Func<T, UInt128?>? order,
            Func<T, T, bool> partial, Func<T, T, bool> conflict, Func<T, bool> blank) where T : class
        {
            var left = before.ToList();
            var right = after.ToList();
            var pairs = new List<Pair<T>>();
            foreach (var group in before.Where(x => key(x) is not null).GroupBy(key).ToArray())
            {
                var candidates = right.Where(y => key(y) == group.Key).ToList();
                Take([.. group], candidates);
            }

            foreach (var x in left.ToArray())
            {
                if (!left.Any(z => ReferenceEquals(z, x))) continue;
                var candidates = right.Where(y => partial(x, y) && !conflict(x, y)).ToList();
                if (candidates.Count > 0) Take([.. left.Where(z => partial(z, candidates[0]) && !conflict(z, candidates[0]))], candidates);
            }

            var (restLeft, restRight) = (left.ToArray(), right.ToArray());
            pairs.AddRange(restLeft.Select(x => new Pair<T>(x, null, false, blank(x) || restRight.Any(y => !conflict(x, y)))));
            pairs.AddRange(restRight.Select(y => new Pair<T>(null, y, false, blank(y) || restLeft.Any(x => !conflict(x, y)))));
            return pairs;

            void Take(List<T> xs, List<T> ys)
            {
                var estimated = order is not null && xs.Count > 0 && ys.Count > 0 && xs.Count + ys.Count > 2;
                foreach (var (x, y) in ByUse(xs, ys, order ?? (_ => null)))
                {
                    pairs.Add(new(x, y, estimated, false));
                    left.RemoveAt(left.FindIndex(z => ReferenceEquals(z, x)));
                    right.RemoveAt(right.FindIndex(z => ReferenceEquals(z, y)));
                }
            }
        }

        /// <summary>
        /// Several of one model, by the time they were used. In that order when no time would run backwards; otherwise each drive, from the most
        /// used one down, takes the nearest one that was not used less, so that one swapped drive does not make the others look swapped too.
        /// </summary>
        private static List<(T X, T Y)> ByUse<T>(List<T> before, List<T> after, Func<T, UInt128?> order) where T : class
        {
            static UInt128 Last(UInt128? hours) => hours ?? UInt128.MaxValue;
            var xs = before.OrderBy(x => Last(order(x))).ToList();
            var ys = after.OrderBy(y => Last(order(y))).ToList();
            var result = new List<(T, T)>();
            if (xs.Count != ys.Count || xs.Zip(ys).Any(p => order(p.First) is { } h && order(p.Second) is { } k && k < h))
            {
                foreach (var x in xs.Where(x => order(x) is not null).Reverse().ToArray())
                {
                    if (ys.FirstOrDefault(y => order(y) >= order(x)) is not { } y) continue;
                    result.Add((x, y));
                    // By reference: two drives of a file can be equal in every value.
                    xs.RemoveAll(z => ReferenceEquals(z, x));
                    ys.RemoveAll(z => ReferenceEquals(z, y));
                }
            }

            result.AddRange(xs.Zip(ys));
            return result;
        }

        private void Emit<T>(ConditionPart part, List<Pair<T>> pairs, Func<T, ConditionReading?> name, Func<T, ConditionReading?> detail,
            Func<T, T, string?, List<ConditionRow>> compare) where T : class
        {
            string? NameOf(Pair<T> pair) => (pair.Before is { } x ? name(x) : null)?.Text ?? (pair.After is { } y ? name(y) : null)?.Text;
            var names = pairs.Select(NameOf).ToArray();
            var numbers = new Dictionary<string, int>();
            for (var i = 0; i < pairs.Count; i++)
            {
                var key = Normal(names[i] ?? "");
                var number = names.Count(n => Normal(n ?? "") == key) == 1 ? 0 : numbers[key] = numbers.GetValueOrDefault(key) + 1;
                var pair = pairs[i];
                List<ConditionRow> rows = pair is { Before: { } x, After: { } y }
                    ? compare(x, y, names[i])
                    : [new ConditionRow(pair.Unsure ? ConditionRowKind.NotCompared : ConditionRowKind.OnlyOne, part, "",
                        pair.Before is { } p ? detail(p) : null, pair.After is { } q ? detail(q) : null)
                    {
                        Side = pair.Before is null ? ConditionSide.Arrived : ConditionSide.Seller,
                        Reason = pair.Unsure ? ConditionReason.NoCounterpart : ConditionReason.None,
                    }];
                _rows.AddRange(rows.Select(r => r with { Name = names[i], Number = number, Estimated = pair.Estimated }));
            }
        }

        // ---- values ----

        private void Text(ConditionPart part, string item, ConditionValue<string> before, ConditionValue<string> after, Rule rule = Rule.Fixed) =>
            Add(part, item, Shown(before), Shown(after), rule);

        private void Add(ConditionPart part, string item, ConditionReading? before, ConditionReading? after, Rule rule = Rule.Fixed) =>
            _rows.Add(Row(part, item, before, after, rule));

        private static ConditionRow Row(ConditionPart part, string item, ConditionReading? before, ConditionReading? after, Rule rule = Rule.Fixed) =>
            new(Judge(before, after, rule), part, item, before, after);

        private static ConditionRowKind Judge(ConditionReading? before, ConditionReading? after, Rule rule)
        {
            if (before is null || after is null) return ConditionRowKind.NotCompared;
            if (before.Unit == ConditionUnit.Text ? Normal(before.Text) == Normal(after.Text) : before == after) return ConditionRowKind.Same;
            return rule switch
            {
                Rule.Grows => after.Count < before.Count ? ConditionRowKind.Decreased : ConditionRowKind.Moved,
                Rule.Rises => after.Count < before.Count ? ConditionRowKind.Decreased : ConditionRowKind.Changed,
                Rule.Moves => ConditionRowKind.Moved,
                _ => ConditionRowKind.Changed,
            };
        }

        private static ConditionReading? Shown(ConditionValue<string> value) =>
            value is { IsOk: true, Data: { } text } && Normal(text).Length > 0 ? ConditionReading.Of(text) : null;

        private static ConditionReading? Whole(ConditionValue<int> value) =>
            value.IsOk ? ConditionReading.Of(ConditionUnit.Count, (UInt128)Math.Max(0, value.Data)) : null;

        private static ConditionReading? Size(ConditionValue<long> value, ConditionUnit unit) =>
            value.IsOk ? ConditionReading.Of(unit, (UInt128)Math.Max(0, value.Data)) : null;

        private static ConditionReading? Counter(ConditionValue<U128> value, ConditionUnit unit = ConditionUnit.Count) =>
            value.IsOk ? ConditionReading.Of(unit, value.Data.Value) : null;

        private static ConditionReading? Real(ConditionValue<double> value, ConditionUnit unit) =>
            value.IsOk ? ConditionReading.Of(unit, value.Data) : null;

        private static string Normal(string text) =>
            string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

        private static string? Known(ConditionValue<string> value) => Shown(value) is { } reading ? Normal(reading.Text) : null;

        private static bool Differ(ConditionValue<string> x, ConditionValue<string> y) =>
            Known(x) is { } p && Known(y) is { } q && p != q;

        private static bool Conflict(ConditionValue<long> x, ConditionValue<long> y) => x.IsOk && y.IsOk && x.Data != y.Data;
        private static bool Equal(ConditionValue<long> x, ConditionValue<long> y) => x.IsOk && y.IsOk && x.Data == y.Data;
    }
}
