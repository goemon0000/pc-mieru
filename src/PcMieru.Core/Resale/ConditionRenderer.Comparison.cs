using System.Globalization;

namespace PcMieru.Core.Resale;

/// <param name="Head">Everything a buyer has to look at: the counts, the notes and all rows that are not a plain match.</param>
/// <param name="Matches">The values that are the same, with their heading; empty when there are none.</param>
/// <param name="Footer">The disclaimer.</param>
public sealed record ComparisonText(string Head, string Matches, string Footer, int MatchCount)
{
    public string Folded => Head + "\n" + Footer;
    public string Text => Matches.Length == 0 ? Folded : Head + "\n" + Matches + "\n" + Footer;
}

public sealed partial class ConditionRenderer
{
    /// <summary>The comparison of a listing with the PC that arrived. It states values; it never says "the same unit" and blames nobody.</summary>
    public static ComparisonText RenderComparison(ConditionComparison comparison, Language language, TimeZoneInfo? timeZone = null) =>
        new ConditionRenderer(language, timeZone ?? TimeZoneInfo.Local).Compare(comparison);

    private ComparisonText Compare(ConditionComparison c)
    {
        var lines = new List<string>();
        if (IsSample(c.Seller) || IsSample(c.Arrived)) lines.Add(Label("sample"));
        lines.Add("【" + Label("compare.title") + "】"); // i18n-ok: symbol
        lines.Add(GroupLine(Label("compare.seller"), MeasuredLine(c.Seller)));
        lines.Add(GroupLine(Label("compare.arrived"), MeasuredLine(c.Arrived)));
        lines.Add(GroupLine(
            Label("compare.compared") + ": " + N(c.Compared),
            Total("compare.changed", ConditionRowKind.Changed),
            Total("compare.decreased", ConditionRowKind.Decreased),
            Total("compare.onlyOne", ConditionRowKind.OnlyOne),
            Total("compare.notCompared", ConditionRowKind.NotCompared)));
        if (c.Compared == 0) lines.Add(Label("compare.nothing"));
        else if (c.Differences == 0) lines.Add(Label("compare.noDifference"));
        lines.Add(Label("compare.unitNote"));
        if (c.EnvironmentsDiffer) lines.Add(Label("compare.environments"));
        if (c.OutOfOrder) lines.Add(Label("compare.order"));
        var estimated = c.Rows.Where(r => r.Estimated && r.Name is not null).Select(r => r.Name!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (estimated.Length > 0) lines.Add(F("compare.estimated", ("names", string.Join(", ", estimated))));

        var decreased = Section(ConditionRowKind.Decreased, "compare.decreased", r =>
            F("compare.decreasedRow", ("item", Subject(r)), ("before", Pair(r).Before), ("after", Pair(r).After)));
        if (decreased.Count > 0) decreased.Add(Label("compare.decreasedWhy"));
        lines.AddRange(decreased);
        lines.AddRange(Section(ConditionRowKind.Changed, "compare.changed", Both));
        lines.AddRange(Section(ConditionRowKind.OnlyOne, "compare.onlyOne", r =>
            F(r.Side == ConditionSide.Seller ? "compare.onlySeller" : "compare.onlyArrived", ("item", Alone(r)))));
        lines.AddRange(Section(ConditionRowKind.NotCompared, "compare.notCompared", NotCompared));
        lines.AddRange(Section(ConditionRowKind.Moved, "compare.moved", r => Both(r) + Difference(r)));
        var same = Section(ConditionRowKind.Same, "compare.same", r =>
        {
            var (before, after) = Pair(r);
            return before == after || r.Before!.Unit == ConditionUnit.Text ? Subject(r) + ": " + before : Both(r);
        });
        return new(string.Join('\n', lines), string.Join('\n', same), Label("disclaimer"), c.Count(ConditionRowKind.Same));

        string Total(string key, ConditionRowKind kind) => Label(key) + ": " + N(c.Count(kind));

        List<string> Section(ConditionRowKind kind, string key, Func<ConditionRow, string> write)
        {
            var rows = c.Rows.Where(r => r.Kind == kind).Select(write).ToList();
            if (rows.Count > 0) rows.Insert(0, "【" + Label(key) + "】"); // i18n-ok: symbol
            return rows;
        }
    }

    private string PartLabel(ConditionRow row)
    {
        var part = Label(row.Part switch
        {
            ConditionPart.System => "compare.pc",
            ConditionPart.Cpu => "cpu",
            ConditionPart.Memory => "memory",
            ConditionPart.Modules => "modules",
            ConditionPart.Gpu => "gpu",
            ConditionPart.Storage => "storage",
            ConditionPart.Battery => "compare.battery",
            ConditionPart.Display => "display",
            _ => "os",
        });
        return part + (row.Name is null ? "" : " " + row.Name) + (row.Number == 0 ? "" : " #" + N(row.Number));
    }

    private string Subject(ConditionRow row) => row.Item switch
    {
        "" => PartLabel(row),
        "bios" or "os" => Label(row.Item),
        _ => PartLabel(row) + " / " + Label(row.Item),
    };

    /// <summary>A part without a counterpart, with the one value that helps to find it.</summary>
    private string Alone(ConditionRow row)
    {
        if ((row.Before ?? row.After) is not { } value) return PartLabel(row);
        return PartLabel(row) + " (" + (row.Item.Length == 0 ? "" : Label(row.Item) + ": ") + Reading(value) + ")";
    }

    private string NotCompared(ConditionRow row)
    {
        if (row.Reason == ConditionReason.NoCounterpart)
        {
            return F("compare.unpaired", ("item", Alone(row)), ("side", Label(row.Side == ConditionSide.Seller ? "compare.seller" : "compare.arrived")));
        }

        return row is { Before: null, After: null } ? Subject(row) + ": " + Label("missing") : Both(row) + row.Reason switch
        {
            ConditionReason.UnitsMayDiffer => " (" + Label("compare.unitsDiffer") + ")",
            ConditionReason.NameCutShort => " (" + Label("compare.shortName") + ")",
            _ => "",
        };
    }

    private string Both(ConditionRow row)
    {
        var (before, after) = Pair(row);
        return F("compare.pair", ("item", Subject(row)), ("before", before), ("after", after));
    }

    // Two values that round to the same text are written in full: "1 TB → 1 TB" would not show what differs.
    private (string Before, string After) Pair(ConditionRow row)
    {
        var before = row.Before is null ? Label("missing") : Reading(row.Before);
        var after = row.After is null ? Label("missing") : Reading(row.After);
        return row is { Before: { } x, After: { } y } && x != y && before == after ? (Reading(x, exact: true), Reading(y, exact: true)) : (before, after);
    }

    private string Difference(ConditionRow row)
    {
        if (row is not { Before: { } x, After: { } y } || x.Unit is ConditionUnit.Text or ConditionUnit.YesNo) return "";
        var less = x.IsCounter ? y.Count < x.Count : y.Number < x.Number;
        var (small, large) = less ? (y, x) : (x, y);
        var amount = x with { Count = large.Count - small.Count, Number = large.Number - small.Number };
        var text = Reading(amount);
        // A small step in a large unit: "+0 GB" would read as no change.
        if (text.StartsWith("0 ", StringComparison.Ordinal)) text = Reading(amount, exact: true);
        return " (" + (less ? "-" : "+") + text + ")";
    }

    private string Reading(ConditionReading value, bool exact = false) => value.Unit switch
    {
        ConditionUnit.Text => value.Text,
        ConditionUnit.Count => Grouped(value.Count),
        ConditionUnit.Hours => F("compare.hoursValue", ("hours", Grouped(value.Count))),
        ConditionUnit.Bytes => exact ? Grouped(value.Count) + " B" : CounterBytes(value.Count),
        ConditionUnit.MemoryBytes => exact ? Grouped(value.Count) + " B" : MemoryBytes((long)value.Count),
        ConditionUnit.MilliwattHours => exact ? Grouped(value.Count) + " mWh" : Num((double)value.Count / 1000d) + " Wh",
        ConditionUnit.Celsius => Real(value.Number, exact) + " °C",
        ConditionUnit.Percent => Real(value.Number, exact) + "%",
        ConditionUnit.YesNo => YesNo(value.Number != 0),
        _ => Real(value.Number, exact),
    };

    private static string Grouped(UInt128 value) => value.ToString("N0", CultureInfo.InvariantCulture);
    private static string Real(double value, bool exact) => exact ? value.ToString("R", CultureInfo.InvariantCulture) : Num(value);
}
