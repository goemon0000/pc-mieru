using System.Globalization;
using PcMieru.Core.Collection;

namespace PcMieru.Gui;

internal sealed partial class CpuLivePanel : Panel
{
    private readonly Func<ICpuLiveSession> _open;
    private readonly Func<long> _now;
    private readonly bool _manualSampling;
    private readonly Func<CancellationToken, CpuLiveRead, (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)>? _readThermal;
    private readonly WrapLabel _rows = new() { Name = "cpuLiveRows", UseMnemonic = false };
    private readonly WrapLabel _notes = new() { UseMnemonic = false };
    private SamplingRun? _run;
    private CpuLiveSample? _latest;
    private (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)? _thermal;
    private ValueStatus _pdhStatus = ValueStatus.NotCollected;
    // What the rows were last formatted from. The same inputs give the same text, so nothing is formatted again.
    private bool _rendered;
    private CpuLiveSample? _renderedLatest;
    private ValueStatus _renderedStatus;
    private CpuLiveValue? _renderedThermalState;
    private IReadOnlyList<CpuLiveValue>? _renderedZones;
    internal static int FormatPasses;

    public CpuLivePanel(GuiContext context, int padding,
        Func<CancellationToken, CpuLiveRead, (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)>? readThermal = null,
        bool manualSampling = false)
    {
        var clock = context.CpuLiveClock;
        _now = clock ?? (static () => Environment.TickCount64);
        _manualSampling = manualSampling;
        var fakes = context.Services.Options.ForceFakes;
        _open = context.CpuLiveSessionFactory ?? (fakes
            ? static () => new FakeSession() : static () => new CpuLiveSession());
        _readThermal = readThermal ?? (context.CpuThermalReader is { } fixture
            ? (token, read) => CpuLiveRead.Call(read, token, () => fixture(token))
            : fakes ? null : CpuThermalZones.Read);
        Name = "perfCpuLive";
        Dock = DockStyle.Bottom;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        AutoScroll = true;
        Padding = new Padding(padding, 4, padding, 4);
        Controls.Add(_notes);
        Controls.Add(_rows);
    }

    internal string RowsText => _rows.Text + Environment.NewLine + _notes.Text;

    internal void RefreshSampling() => _run?.Refresh();

    public void SetSampling(bool on)
    {
        if (on == (_run is not null))
        {
            return;
        }

        if (on)
        {
            // The worker posts via this handle, even before the panel first receives focus.
            _ = Handle;
            _run = new SamplingRun(this, _open, _readThermal);
            _run.Start();
        }
        else
        {
            StopSampling();
        }

        RenderPoint();
    }

    private void StopSampling()
    {
        var run = _run;
        _run = null;
        _latest = null;
        _thermal = null;
        _pdhStatus = ValueStatus.NotCollected;
        run?.Stop();
    }

    public void ApplyLanguage()
    {
        AccessibleName = Strings.Get("gui.perf.live.details");
        var notes = FormatNotes();
        if (_notes.Text != notes)
        {
            _notes.Text = notes;
        }

        // The texts depend on the language, which is not one of the inputs below.
        _rendered = false;
        RenderPoint();
    }

    internal void RenderPoint()
    {
        var thermalState = _thermal?.State;
        var zones = _thermal?.Zones;
        if (_rendered && ReferenceEquals(_renderedLatest, _latest) && _renderedStatus == _pdhStatus
            && ReferenceEquals(_renderedThermalState, thermalState) && ReferenceEquals(_renderedZones, zones))
        {
            return;
        }

        (_rendered, _renderedLatest, _renderedStatus, _renderedThermalState, _renderedZones) =
            (true, _latest, _pdhStatus, thermalState, zones);
        FormatPasses++;
        var text = FormatValues(_latest, _pdhStatus, _thermal);
        if (_rows.Text != text)
        {
            _rows.Text = text;
        }
    }

    private void SetPdhTimeout()
    {
        if (_pdhStatus != ValueStatus.Timeout)
        {
            SetPdhPoint(null, ValueStatus.Timeout);
        }
    }

    private void SetPdhPoint(CpuLiveSample? point, ValueStatus status)
    {
        _latest = point;
        _pdhStatus = status;
        RenderPoint();
    }

    private void SetThermalPoint((CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) point)
    {
        var previous = _thermal;
        _thermal = point;
        if (previous is not { } prior || prior.State.Measurement != point.State.Measurement
            || prior.Zones.Count != point.Zones.Count || !prior.Zones.Zip(point.Zones).All(pair =>
                pair.First.TargetId == pair.Second.TargetId && pair.First.Measurement == pair.Second.Measurement))
        {
            RenderPoint();
        }
    }

    private static bool IsScrollKey(Keys key) => key is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown;

    protected override bool IsInputKey(Keys keyData) =>
        IsScrollKey(keyData) || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Modifiers == Keys.None && IsScrollKey(e.KeyCode))
        {
            var step = e.KeyCode is Keys.PageUp or Keys.PageDown ? ClientSize.Height : Font.Height;
            var position = AutoScrollPosition;
            AutoScrollPosition = new Point(-position.X, Math.Max(0, -position.Y
                + (e.KeyCode is Keys.Down or Keys.PageDown ? step : -step)));
            e.Handled = true;
        }
    }

    internal static string FormatRows(CpuLiveSample? point) =>
        FormatValues(point, ValueStatus.NotCollected, null) + Environment.NewLine + FormatNotes();

    private static string FormatText(string key, params string[] args) =>
        string.Format(CultureInfo.CurrentCulture, Strings.Get(key), args);

    private static string FormatValues(CpuLiveSample? point, ValueStatus pdhStatus,
        (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)? thermal)
    {
        static string Number(double n) => n.ToString("0.#", CultureInfo.CurrentCulture);
        var pending = Value.NotCollected<double>("none", "baseline");
        var pdh = pdhStatus == ValueStatus.NotCollected ? pending : Value.Missing<double>(pdhStatus, "PDH");

        string Display(Value<double> value, string unit, string? reason = null)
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
                ? FormatText("gui.perf.live.withReason", Strings.Get(status), Strings.Get("gui.perf.live." + detail))
                : Strings.Get(status);
        }

        var celsius = Strings.Get("gui.perf.live.celsius");
        var zones = thermal?.Zones ?? point?.ThermalZones ?? [];
        var zoneText = zones.Count == 0 ? Display(thermal?.State.Measurement ?? point?.ThermalZoneState.Measurement ?? pending, celsius)
            : string.Join("  ", zones.Select(zone => FormatText("gui.perf.live.zone", zone.TargetId[CpuThermalZones.TargetPrefix.Length..],
                Display(zone.Measurement, celsius))));
        var rows = new List<string>
        {
            FormatText("gui.perf.live.row", Strings.Get("gui.perf.live.power"), Display(point?.PackagePowerWatts.Measurement ?? pdh, "W")),
            FormatText("gui.perf.live.row", Strings.Get("gui.perf.live.thermal"), zoneText),
            "",
        };
        var clocks = point?.Clocks ?? [];
        if (clocks.Count == 0)
        {
            rows.Add(FormatText("gui.perf.live.row", Strings.Get("gui.perf.live.estimate"), Display(point?.ClockState.Measurement ?? pdh, "MHz")));
        }
        else
        {
            rows.Add(Strings.Get("gui.perf.live.estimate"));
            var hybrid = clocks.Select(clock => clock.EfficiencyClass).Distinct().Count() > 1;
            foreach (var core in clocks.GroupBy(clock => clock.Core).OrderBy(core => core.Key))
            {
                var label = FormatText("gui.perf.live.physicalCore", Number(core.Key));
                if (hybrid)
                {
                    label += " " + FormatText("gui.perf.live.efficiency", Number(core.First().EfficiencyClass));
                }

                var values = core.Select(clock => FormatText("gui.perf.live.logicalCpu", Number(clock.Group), Number(clock.Number),
                    Display(clock.ClockMhz.Measurement, "MHz") + (clock.ClockMhz.Quality == "estimated" ? " " + Strings.Get("gui.perf.live.estimated") : "")));
                rows.Add(FormatText("gui.perf.live.row", label, string.Join("  ", values)));
            }
        }

        if (point?.InstanceClocks is { Count: > 0 } instances)
        {
            rows.Add(Strings.Get("gui.perf.live.instances"));
            foreach (var instance in instances)
            {
                rows.Add(FormatText("gui.perf.live.row", instance.PdhInstance, Display(instance.PerformancePercent.Measurement, "%")));
            }
        }

        return string.Join(Environment.NewLine, rows);
    }

    private static string FormatNotes()
    {
        string Fact(string label, string reason) => FormatText("gui.perf.live.row", Strings.Get(label),
            FormatText("gui.perf.live.withReason", Strings.Get("gui.perf.live.unsupported"), Strings.Get(reason)));
        return string.Join(Environment.NewLine, "", Fact("gui.perf.live.instantaneous", "gui.perf.live.instantaneousClock"),
            Fact("gui.perf.live.multiplier", "gui.perf.live.currentMultiplier"), Fact("gui.perf.live.packageTemp", "gui.perf.live.dtsUnavailable"),
            Fact("gui.perf.live.coreTemp", "gui.perf.live.dtsUnavailable"), Fact("gui.perf.live.tjMax", "gui.perf.live.dtsUnavailable"), "", Strings.Get("gui.perf.live.pdhNote"), Strings.Get("gui.perf.live.acpiNote"));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopSampling();
        }

        base.Dispose(disposing);
    }

    private sealed class FakeSession : ICpuLiveSession
    {
        public CpuLiveSample Sample(CancellationToken cancellationToken)
        {
            var now = DateTimeOffset.UtcNow;
            var estimate = new CpuLiveValue("cpu:0:0", now, 2000, Value.Ok(4525.0, "fake"), "estimated");
            var power = new CpuLiveValue("cpu:packages", now, 2000, Value.Ok(46.0, "fake"));
            var thermal = new CpuLiveValue("acpi:zones", now, 0, Value.Ok(0.0, "fake"));
            var zone = new CpuLiveValue(CpuThermalZones.TargetPrefix + "1", now, 0, Value.Ok(31.5, "fake"));
            return new CpuLiveSample([new LogicalCpuClock(0, 0, 0, 0, "0,0", estimate)], estimate, power, [zone], thermal);
        }

        public void Dispose()
        {
        }
    }
}
