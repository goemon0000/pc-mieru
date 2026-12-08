using System.Globalization;
using PcMieru.Core.Collection;

namespace PcMieru.Gui;

internal sealed class CpuLivePanel : Panel
{
    private readonly Func<ICpuLiveSession> _open;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = (int)CpuLiveSession.Period.TotalMilliseconds };
    private readonly WrapLabel _rows = new() { Name = "cpuLiveRows", UseMnemonic = false };
    private ICpuLiveSession? _session;
    private CancellationTokenSource? _cancel;
    private CpuLiveSample? _latest;
    private bool _reading;
    private bool _failed;

    static CpuLivePanel() => Strings.Register(CpuLiveStrings.All);

    public CpuLivePanel(GuiContext context, int padding)
    {
        _open = context.CpuLiveSessionFactory ?? (context.Services.Options.ForceFakes
            ? static () => new FakeSession() : static () => new CpuLiveSession());
        Name = "perfCpuLive";
        Dock = DockStyle.Bottom;
        AutoScroll = true;
        Visible = false;
        Padding = new Padding(padding, 4, padding, 4);
        Controls.Add(_rows);
        _timer.Tick += (_, _) => ReadPoint();
    }

    internal string RowsText => _rows.Text;

    public void SetSampling(bool on)
    {
        if (on == (_session is not null))
        {
            return;
        }

        _latest = null;
        _failed = false;
        if (on)
        {
            _session = _open();
            _cancel = new CancellationTokenSource();
            _timer.Start();
            ReadPoint();
        }
        else
        {
            _timer.Stop();
            _cancel!.Cancel();
            _session!.Dispose();
            _session = null;
            _cancel.Dispose();
            _cancel = null;
        }

        ApplyLanguage();
    }

    private async void ReadPoint()
    {
        if (_reading || _session is not { } session)
        {
            return;
        }

        _reading = true;
        var token = _cancel!.Token;
        try
        {
            var point = await Task.Run(() => session.Sample(token), token).ConfigureAwait(true);
            if (ReferenceEquals(_session, session))
            {
                _latest = point;
                _failed = false;
                ApplyLanguage();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ReferenceEquals(_session, session))
            {
                _latest = null;
                _failed = true;
                ApplyLanguage();
            }
        }
        finally
        {
            _reading = false;
            if (_session is not null && !ReferenceEquals(_session, session))
            {
                ReadPoint();
            }
        }
    }

    public void ApplyLanguage()
    {
        var text = FormatRows(_latest, _failed);
        if (_rows.Text != text)
        {
            _rows.Text = text;
        }
    }

    internal static string FormatRows(CpuLiveSample? point, bool failed = false)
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
                or "invalidSample" or "baseline" or "counterMissing" or "instanceMissing" or "packageMissing" or "zoneMissing" or "zoneUnits"
                ? Format("withReason", ("status", Get(status)), ("reason", Get(detail)))
                : Get(status);
        }

        var facts = new List<string>
        {
            Format("row", ("label", Get("instantaneous")), ("value", Display(point?.InstantaneousClockMhz.Measurement ?? CpuLiveSample.NoInstantaneousClock, "MHz"))),
            Format("row", ("label", Get("multiplier")), ("value", Display(point?.CurrentMultiplier.Measurement ?? CpuLiveSample.NoMultiplier, "×"))),
            Format("row", ("label", Get("packageTemp")), ("value", Display(point?.PackageTemperatureC.Measurement ?? CpuLiveSample.NoTemperature, "°C", "dtsUnavailable"))),
            Format("row", ("label", Get("coreTemp")), ("value", Display(point?.CoreTemperatureC.Measurement ?? CpuLiveSample.NoTemperature, "°C", "dtsUnavailable"))),
            Format("row", ("label", Get("tjMax")), ("value", Display(point?.DistanceToTjMaxC.Measurement ?? CpuLiveSample.NoTjMaxDistance, "°C"))),
        };
        var zones = point?.ThermalZones ?? [];
        var zoneText = zones.Count == 0 ? Display(point?.ThermalZoneState.Measurement ?? pending, "°C")
            : string.Join("  ", zones.Select((zone, index) => Format("zone", ("n", Number(index + 1)), ("value", Display(zone.Measurement, "°C")))));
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

        rows.Add("");
        rows.AddRange(facts);
        rows.Add("");
        rows.Add(Get("pdhNote"));
        rows.Add(Get("acpiNote"));
        return string.Join(Environment.NewLine, rows);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SetSampling(false);
            _timer.Dispose();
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
