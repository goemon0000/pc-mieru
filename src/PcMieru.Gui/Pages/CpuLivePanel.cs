using System.Globalization;
using PcMieru.Core.Collection;

namespace PcMieru.Gui;

internal sealed partial class CpuLivePanel : Panel
{
    private readonly Func<ICpuLiveSession> _open;
    private readonly Func<CancellationToken, (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)>? _readThermal;
    private readonly WrapLabel _rows = new() { Name = "cpuLiveRows", UseMnemonic = false };
    private readonly WrapLabel _notes = new() { UseMnemonic = false };
    private SamplingRun? _run;
    private CpuLiveSample? _latest;
    private (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)? _thermal;
    private bool _failed;

    static CpuLivePanel() => Strings.Register(CpuLiveStrings.All);

    public CpuLivePanel(GuiContext context, int padding)
    {
        var fakes = context.Services.Options.ForceFakes;
        _open = context.CpuLiveSessionFactory ?? (fakes
            ? static () => new FakeSession() : static () => new CpuLiveSession());
        _readThermal = context.CpuThermalReader ?? (fakes ? null : CpuThermalZones.Read);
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
        _failed = false;
        run?.Stop();
    }

    public void ApplyLanguage()
    {
        AccessibleName = Strings.Get("gui.perf.live.details");
        _notes.Text = FormatNotes();
        RenderPoint();
    }

    private void RenderPoint()
    {
        var text = FormatValues(_latest, _failed, _thermal);
        if (_rows.Text != text)
        {
            _rows.Text = text;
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
        FormatValues(point, false, null) + Environment.NewLine + FormatNotes();

    private static string FormatValues(CpuLiveSample? point, bool failed,
        (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)? thermal)
    {
        const string prefix = "gui.perf.live.";
        string Get(string key) => Strings.Get(prefix + key);
        string Format(string key, params (string, string)[] args) => Strings.Format(prefix + key, Fmt.Dict(args));
        static string Number(double n) => n.ToString("0.#", CultureInfo.CurrentCulture);
        var pending = Value.Missing<double>(failed ? ValueStatus.Error : ValueStatus.NotCollected, "none", failed ? null : "baseline");

        string Display(Value<double> value, string unit, string? reason = null)
        {
            if (value.TryGet(out var number))
            {
                return Number(number) + " " + unit;
            }

            var status = value.Status switch
            {
                ValueStatus.Unsupported => "unsupported",
                ValueStatus.Denied => "denied",
                ValueStatus.Timeout => "timeout",
                ValueStatus.Gone => "gone",
                ValueStatus.Error => "error",
                _ => "notCollected",
            };
            var detail = reason ?? value.Detail;
            return detail is "instantaneousClock" or "currentMultiplier" or "dtsUnavailable" or "mapping" or "nominal"
                or "invalidSample" or "baseline" or "counterMissing" or "instanceMissing" or "packageMissing" or "zoneMissing" or "zoneUnits" or "zoneClassMissing"
                ? Format("withReason", ("status", Get(status)), ("reason", Get(detail)))
                : Get(status);
        }

        var zones = thermal?.Zones ?? point?.ThermalZones ?? [];
        var zoneText = zones.Count == 0 ? Display(thermal?.State.Measurement ?? point?.ThermalZoneState.Measurement ?? pending, "?C")
            : string.Join("  ", zones.Select(zone => Format("zone", ("n", zone.TargetId[CpuThermalZones.TargetPrefix.Length..]),
                ("value", Display(zone.Measurement, "?C")))));
        var rows = new List<string>
        {
            Format("row", ("label", Get("power")), ("value", Display(point?.PackagePowerWatts.Measurement ?? pending, "W"))),
            Format("row", ("label", Get("thermal")), ("value", zoneText)),
            "",
        };
        var clocks = point?.Clocks ?? [];
        if (clocks.Count == 0)
        {
            rows.Add(Format("row", ("label", Get("estimate")), ("value", Display(point?.ClockState.Measurement ?? pending, "MHz"))));
        }
        else
        {
            rows.Add(Get("estimate"));
            var hybrid = clocks.Select(clock => clock.EfficiencyClass).Distinct().Count() > 1;
            foreach (var core in clocks.GroupBy(clock => clock.Core).OrderBy(core => core.Key))
            {
                var label = Format("physicalCore", ("n", Number(core.Key)));
                if (hybrid)
                {
                    label += " " + Format("efficiency", ("n", Number(core.First().EfficiencyClass)));
                }

                var values = core.Select(clock => Format("logicalCpu", ("group", Number(clock.Group)), ("cpu", Number(clock.Number)),
                    ("value", Display(clock.ClockMhz.Measurement, "MHz") + (clock.ClockMhz.Quality == "estimated" ? " " + Get("estimated") : ""))));
                rows.Add(Format("row", ("label", label), ("value", string.Join("  ", values))));
            }
        }

        if (point?.InstanceClocks is { Count: > 0 } instances)
        {
            rows.Add(Get("instances"));
            foreach (var instance in instances)
            {
                var estimate = Display(instance.ClockMhz.Measurement, "MHz");
                if (instance.ClockMhz.Quality == "estimated")
                {
                    estimate += " " + Get("estimated");
                }

                var percent = Display(instance.PerformancePercent.Measurement, "%");
                rows.Add(Format("row", ("label", instance.PdhInstance), ("value", $"{estimate}   {percent}")));
            }
        }

        return string.Join(Environment.NewLine, rows);
    }

    private static string FormatNotes()
    {
        const string prefix = "gui.perf.live.";
        string Get(string key) => Strings.Get(prefix + key);
        string Fact(string label, string reason) => Strings.Format(prefix + "row", Fmt.Dict(("label", Get(label)),
            ("value", Strings.Format(prefix + "withReason", Fmt.Dict(("status", Get("unsupported")), ("reason", Get(reason)))))));
        return string.Join(Environment.NewLine, "", Fact("instantaneous", "instantaneousClock"),
            Fact("multiplier", "currentMultiplier"), Fact("packageTemp", "dtsUnavailable"),
            Fact("coreTemp", "dtsUnavailable"), Fact("tjMax", "dtsUnavailable"), "", Get("pdhNote"), Get("acpiNote"));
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
            var thermal = new CpuLiveValue("acpi:zones", now, 0, Value.Unsupported<double>("fake", "zoneMissing"));
            return new CpuLiveSample([new LogicalCpuClock(0, 0, 0, 0, "0,0", estimate)], estimate, power, [], thermal);
        }

        public void Dispose()
        {
        }
    }
}

internal static class CpuLiveStrings
{
    internal static readonly StringEntry[] All =
    [
        new("gui.perf.live.details", "CPU ?????", "CPU live details"),
        new("gui.perf.live.instances", @"PDH \Processor Information ?????????? MHz ? % Processor Performance",
            @"Estimated MHz and % Processor Performance by PDH \Processor Information instance"),
        new("gui.perf.live.zoneClassMissing", "WMI ????????????????", "WMI thermal zone class unavailable"),
        new("gui.perf.live.row", "{label}　{value}", "{label}   {value}"),
        new("gui.perf.live.withReason", "{status}（{reason}）", "{status} ({reason})"),
        new("gui.perf.live.estimate", "論理 CPU の実効クロック（区間推定）", "Effective clock per logical CPU (interval estimate)"),
        new("gui.perf.live.estimated", "［推定］", "[estimated]"),
        new("gui.perf.live.instantaneous", "コアの瞬時クロック", "Instantaneous core clock"),
        new("gui.perf.live.multiplier", "コアの現在の倍率", "Current core multiplier"),
        new("gui.perf.live.packageTemp", "CPU パッケージ温度", "CPU package temperature"),
        new("gui.perf.live.coreTemp", "CPU コア温度", "CPU core temperatures"),
        new("gui.perf.live.tjMax", "TjMax までの距離", "Distance to TjMax"),
        new("gui.perf.live.power", "CPU パッケージ電力（合計）", "CPU package power (total)"),
        new("gui.perf.live.thermal", "ACPI 熱ゾーン温度", "ACPI thermal zone temperatures"),
        new("gui.perf.live.zone", "ゾーン {n}　{value}", "Zone {n}  {value}"),
        new("gui.perf.live.physicalCore", "物理コア {n}", "Physical core {n}"),
        new("gui.perf.live.efficiency", "（効率クラス {n}）", "(efficiency class {n})"),
        new("gui.perf.live.logicalCpu", "G{group}/CPU {cpu}  {value}", "G{group}/CPU {cpu}  {value}"),
        new("gui.perf.live.unsupported", "取得非対応", "Unsupported"),
        new("gui.perf.live.denied", "アクセス拒否", "Access denied"),
        new("gui.perf.live.notCollected", "未採取", "Not collected"),
        new("gui.perf.live.timeout", "時間切れ", "Timed out"),
        new("gui.perf.live.error", "取得エラー", "Read error"),
        new("gui.perf.live.gone", "対象なし", "Target gone"),
        new("gui.perf.live.instantaneousClock", "瞬時値の取得元なし", "no instantaneous clock source"),
        new("gui.perf.live.currentMultiplier", "実倍率の取得元なし", "no actual multiplier source"),
        new("gui.perf.live.dtsUnavailable", "DTS などの値を取得できません", "DTS readings unavailable"),
        new("gui.perf.live.mapping", "PDH インスタンスと論理 CPU の対応を確認できません", "PDH instances could not be matched to logical CPUs"),
        new("gui.perf.live.nominal", "基準周波数を確認できません", "reference frequency could not be verified"),
        new("gui.perf.live.invalidSample", "有効な区間値なし", "no valid interval reading"),
        new("gui.perf.live.baseline", "区間の基準点なし", "no interval baseline"),
        new("gui.perf.live.counterMissing", "PDH カウンタなし", "PDH counter unavailable"),
        new("gui.perf.live.instanceMissing", "PDH インスタンスなし", "PDH instance unavailable"),
        new("gui.perf.live.packageMissing", "_PKG インスタンスなし", "no _PKG instance"),
        new("gui.perf.live.zoneMissing", "熱ゾーンの値が提供されていません", "no thermal zone readings exposed"),
        new("gui.perf.live.zoneUnits", "0.1 K の単位を確認できません", "0.1 K units could not be verified"),
        new("gui.perf.live.pdhNote", "PDH の推定は、同一インスタンスの命令実行中の区間性能 % × 確認済み基準周波数 ÷ 100。電力は Energy Meter の _PKG の合計です。",
            "PDH estimates use interval performance % while executing instructions × verified reference frequency ÷ 100 for each instance. Power sums Energy Meter _PKG instances."),
        new("gui.perf.live.acpiNote", "ACPI 熱ゾーンは WMI が報告するゾーンです。ゾーンは複数の部品を含むことがあります。",
            "ACPI thermal zones are reported by WMI. A zone can cover multiple components."),
    ];
}
