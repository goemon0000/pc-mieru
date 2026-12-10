using System.Globalization;
using System.Text;
using PcMieru.Core.Collection;

namespace PcMieru.Gui;

/// <summary>
/// Builds the text of the CPU live rows into one reused builder. It remembers each row it built, so a sample whose
/// displayed text for a row is the same as the last one costs nothing for that row, and a row whose text did change
/// costs its own two strings and no list, group or join.
/// </summary>
internal sealed class CpuLiveRowFormatter
{
    private const string RowKey = "gui.perf.live.row";
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _zoneBuilder = new();
    private readonly Cell _power = new();
    private readonly Cell _thermal = new();
    private readonly Cell _estimate = new();
    private readonly List<Cell> _instances = [];
    private IReadOnlyList<CpuLiveValue>? _zones;
    private Value<double> _zoneState;
    private string? _zoneText;
    private bool _started;

    /// <summary>Forgets every remembered row. Their texts depend on the language, which is not part of what they were built from.</summary>
    public void Reset()
    {
        _power.Row = null;
        _thermal.Row = null;
        _estimate.Row = null;
        _instances.Clear();
        _zones = null;
        _zoneText = null;
    }

    /// <summary>The rows for one state. The builder is the formatter's own and is rewritten by the next call.</summary>
    public StringBuilder Format(CpuLiveSample? point, ValueStatus pdhStatus,
        (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)? thermal)
    {
        var pending = Value.NotCollected<double>("none", "baseline");
        var pdh = pdhStatus == ValueStatus.NotCollected ? pending : Value.Missing<double>(pdhStatus, "PDH");
        var celsius = Strings.Get("gui.perf.live.celsius");
        var zones = thermal?.Zones ?? point?.ThermalZones ?? [];
        var zoneState = thermal?.State.Measurement ?? point?.ThermalZoneState.Measurement ?? pending;

        _text.Clear();
        _started = false;
        Line(Row(_power, Strings.Get("gui.perf.live.power"), point?.PackagePowerWatts.Measurement ?? pdh, "W"));
        Line(RowOf(_thermal, Strings.Get("gui.perf.live.thermal"), ZoneText(zones, zoneState, celsius)));
        Line("");
        var clocks = point?.Clocks ?? [];
        if (clocks.Count == 0)
        {
            Line(Row(_estimate, Strings.Get("gui.perf.live.estimate"), point?.ClockState.Measurement ?? pdh, "MHz"));
        }
        else
        {
            AppendClocks(clocks);
        }

        if (point?.InstanceClocks is { Count: > 0 } instances)
        {
            Line(Strings.Get("gui.perf.live.instances"));
            for (var i = 0; i < instances.Count; i++)
            {
                if (i == _instances.Count)
                {
                    _instances.Add(new Cell());
                }

                var instance = instances[i];
                Line(Row(_instances[i], instance.PdhInstance, instance.PerformancePercent.Measurement, "%"));
            }
        }

        return _text;
    }

    internal static string Number(double n) => n.ToString("0.#", CultureInfo.CurrentCulture);

    internal static string Text(string key, string first, string second) =>
        string.Format(CultureInfo.CurrentCulture, Strings.Get(key), first, second);

    internal static string Display(Value<double> value, string unit, string? reason = null)
    {
        if (value.TryGet(out var number))
        {
            return Number(number) + " " + unit;
        }

        var status = value.Status switch
        {
            ValueStatus.Unsupported => "gui.perf.live.unsupported",
            ValueStatus.Denied => "gui.perf.live.denied",
            ValueStatus.Timeout => "gui.perf.live.timeout",
            ValueStatus.Gone => "gui.perf.live.gone",
            ValueStatus.Error => "gui.perf.live.error",
            _ => "gui.perf.live.notCollected",
        };
        var detail = reason ?? value.Detail;
        return detail is "instantaneousClock" or "currentMultiplier" or "dtsUnavailable" or "mapping" or "nominal"
            or "invalidSample" or "baseline" or "counterMissing" or "instanceMissing" or "packageMissing" or "zoneMissing" or "zoneUnits" or "zoneClassMissing"
            ? Text("gui.perf.live.withReason", Strings.Get(status), Strings.Get("gui.perf.live." + detail))
            : Strings.Get(status);
    }

    private void Line(string text)
    {
        if (_started)
        {
            _text.Append(Environment.NewLine);
        }

        _text.Append(text);
        _started = true;
    }

    // A row whose value is the same as last time, or whose number prints the same, is the row it already was.
    private static string Row(Cell cell, string label, Value<double> value, string unit)
    {
        if (cell.Row is not null && cell.Label == label && cell.Unit == unit)
        {
            if (cell.Value.Equals(value))
            {
                return cell.Row;
            }

            if (value.TryGet(out var number) && PrintsAs(cell.Display, number, unit))
            {
                cell.Value = value;
                return cell.Row;
            }
        }

        var display = Display(value, unit);
        cell.Set(label, unit, value, display, Text(RowKey, label, display));
        return cell.Row!;
    }

    private static string RowOf(Cell cell, string label, string display)
    {
        if (cell.Row is null || cell.Label != label || cell.Display != display)
        {
            cell.Set(label, null, default, display, Text(RowKey, label, display));
        }

        return cell.Row!;
    }

    private static bool PrintsAs(string? shown, double number, string unit)
    {
        Span<char> buffer = stackalloc char[64];
        return shown is not null
            && number.TryFormat(buffer, out var written, "0.#", CultureInfo.CurrentCulture)
            && shown.Length == written + 1 + unit.Length
            && shown[written] == ' '
            && shown.AsSpan(0, written).SequenceEqual(buffer[..written])
            && shown.AsSpan(written + 1).SequenceEqual(unit);
    }

    private string ZoneText(IReadOnlyList<CpuLiveValue> zones, Value<double> state, string celsius)
    {
        if (_zoneText is not null && _zoneState.Equals(state) && SameZones(_zones, zones))
        {
            return _zoneText;
        }

        string text;
        if (zones.Count == 0)
        {
            text = Display(state, celsius);
        }
        else
        {
            _zoneBuilder.Clear();
            for (var i = 0; i < zones.Count; i++)
            {
                if (i > 0)
                {
                    _zoneBuilder.Append("  ");
                }

                _zoneBuilder.Append(Text("gui.perf.live.zone", zones[i].TargetId[CpuThermalZones.TargetPrefix.Length..],
                    Display(zones[i].Measurement, celsius)));
            }

            text = _zoneBuilder.ToString();
        }

        (_zones, _zoneState, _zoneText) = (zones, state, text);
        return text;
    }

    private static bool SameZones(IReadOnlyList<CpuLiveValue>? remembered, IReadOnlyList<CpuLiveValue> zones)
    {
        if (ReferenceEquals(remembered, zones))
        {
            return true;
        }

        if (remembered is null || remembered.Count != zones.Count)
        {
            return false;
        }

        for (var i = 0; i < zones.Count; i++)
        {
            if (remembered[i].TargetId != zones[i].TargetId || !remembered[i].Measurement.Equals(zones[i].Measurement))
            {
                return false;
            }
        }

        return true;
    }

    // Only a sample that carries logical CPU clocks gets here; the live PDH session reports none (the
    // per-instance rows are its output), so this is for fixtures and fakes and keeps its simple form.
    private void AppendClocks(IReadOnlyList<LogicalCpuClock> clocks)
    {
        Line(Strings.Get("gui.perf.live.estimate"));
        var hybrid = clocks.Select(clock => clock.EfficiencyClass).Distinct().Count() > 1;
        foreach (var core in clocks.GroupBy(clock => clock.Core).OrderBy(core => core.Key))
        {
            var label = Text("gui.perf.live.physicalCore", Number(core.Key), "");
            if (hybrid)
            {
                label += " " + Text("gui.perf.live.efficiency", Number(core.First().EfficiencyClass), "");
            }

            var values = core.Select(clock => string.Format(CultureInfo.CurrentCulture, Strings.Get("gui.perf.live.logicalCpu"),
                Number(clock.Group), Number(clock.Number),
                Display(clock.ClockMhz.Measurement, "MHz") + (clock.ClockMhz.Quality == "estimated" ? " " + Strings.Get("gui.perf.live.estimated") : "")));
            Line(Text(RowKey, label, string.Join("  ", values)));
        }
    }

    private sealed class Cell
    {
        public string? Label;
        public string? Unit;
        public Value<double> Value;
        public string? Display;
        public string? Row;

        public void Set(string label, string? unit, Value<double> value, string display, string row) =>
            (Label, Unit, Value, Display, Row) = (label, unit, value, display, row);
    }
}
