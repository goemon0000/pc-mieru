using System.Globalization;
using PcMieru.Core.Collection;

namespace PcMieru.Gui;

internal sealed partial class CpuLivePanel : Panel
{
    private readonly Func<ICpuLiveSession> _open;
    private readonly Func<long> _now;
    private readonly bool _manualSampling;
    private readonly bool _ownThermalSession;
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
    // Keeps the text of each row it built, so that a sample changes only the rows that changed.
    private readonly CpuLiveRowFormatter _formatter = new();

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
        // The product reads through a WMI connection that each sampling run makes once and closes at its end;
        // a reader that is passed in (a test) or a fixture keeps its own way of reading.
        _ownThermalSession = readThermal is null && context.CpuThermalReader is null && !fakes;
        _readThermal = readThermal ?? (context.CpuThermalReader is { } fixture
            ? (token, read) => CpuLiveRead.Call(read, token, () => fixture(token))
            : null);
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
            var connection = _ownThermalSession ? new CpuThermalZones.Session() : null;
            _run = new SamplingRun(this, _open, connection is null ? _readThermal : connection.Read, connection);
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
        _formatter.Reset();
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
        var text = _formatter.Format(_latest, _pdhStatus, _thermal);
        // The builder is compared with what is shown, so an unchanged text makes no string at all.
        if (!text.Equals(_rows.Text.AsSpan()))
        {
            _rows.Text = text.ToString();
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
        (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)? thermal) =>
        new CpuLiveRowFormatter().Format(point, pdhStatus, thermal).ToString();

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
