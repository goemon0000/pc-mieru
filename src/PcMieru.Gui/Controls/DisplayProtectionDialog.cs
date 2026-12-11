using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Gui;

internal sealed class DisplayProtectionDialog : Form
{
    private const int WmDisplayChange = 0x007E;
    private const int WmWtsSessionChange = 0x02B1;
    private const uint DesktopSwitch = 0x0020; // EVENT_SYSTEM_DESKTOPSWITCH
    private readonly SensorHostClient? _client;
    private readonly TextBox _readings = new()
    {
        Name = "displayProtectionReadings", Dock = DockStyle.Fill, Multiline = true,
        ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, TabIndex = 0,
    };
    private readonly Button _again = new() { Name = "displayProtectionAgain", AutoSize = true };
    private readonly Button _close = new() { Name = "displayProtectionClose", AutoSize = true };
    private CancellationTokenSource? _wait;
    private DisplayProtectionReport? _report;
    private bool _invalidated;
    private nint _notificationsWindow;
    private nint _desktopHook;
    private readonly WinEventCallback _desktopSwitchCallback;

    public DisplayProtectionDialog(ThemeService theme, SensorHostClient? client)
    {
        _client = client;
        _desktopSwitchCallback = (_, _, _, _, _, _, _) => InvalidateResult();
        Name = "DisplayProtectionDialog";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        ClientSize = new Size(660, 420);
        MinimumSize = new Size(360, 240);
        var pad = LogicalToDeviceUnits(12);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(pad), ColumnCount = 1, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.AutoSize));
        var buttons = PageLayout.Bar("displayProtectionButtons", pad, [_again], [_close]);
        buttons.Padding = new Padding(0, pad, 0, 0);
        layout.Controls.Add(_readings, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);
        _again.Click += async (_, _) => await RunAsync();
        _close.Click += (_, _) => Close();
        CancelButton = _close;
        ApplyLanguage();
        theme.Apply(this);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await RunAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (WTSRegisterSessionNotification(Handle, 0)) // NOTIFY_FOR_THIS_SESSION
        {
            _notificationsWindow = Handle;
        }

        // Out-of-context delivery on this window's message loop. The hook exists only while the dialog is open.
        _desktopHook = SetWinEventHook(DesktopSwitch, DesktopSwitch, 0, _desktopSwitchCallback, 0, 0, 0);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_desktopHook != 0)
        {
            _ = UnhookWinEvent(_desktopHook);
            _desktopHook = 0;
        }

        if (_notificationsWindow != 0)
        {
            _ = WTSUnRegisterSessionNotification(_notificationsWindow);
            _notificationsWindow = 0;
        }

        base.OnHandleDestroyed(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _wait?.Cancel();
        base.OnFormClosed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg is WmDisplayChange or WmWtsSessionChange)
        {
            InvalidateResult();
        }

        base.WndProc(ref m);
    }

    public void InvalidateResult()
    {
        _client?.InvalidateDisplayProtection();
        _invalidated = true;
        _report = null;
        Render();
    }

    public void ApplyLanguage()
    {
        Text = Strings.Get("gui.hw.protection.title");
        _readings.AccessibleName = Text;
        _again.Text = Strings.Get("gui.hw.protection.again");
        _close.Text = Strings.Get("gui.common.close");
        Render();
    }

    private async Task RunAsync()
    {
        if (_client is null || _wait is not null)
        {
            return;
        }

        using var wait = new CancellationTokenSource();
        _wait = wait;
        _invalidated = false;
        _report = null;
        Render();
        try
        {
            var report = await _client.ReadDisplayProtectionAsync(wait.Token);
            if (!_invalidated && !wait.IsCancellationRequested)
            {
                _report = report;
            }
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
        }
        finally
        {
            _wait = null;
            if (!IsDisposed && !wait.IsCancellationRequested)
            {
                Render();
            }
        }
    }

    private void Render()
    {
        _again.Enabled = _client is not null && _wait is null;
        _readings.Text = _client is null ? Strings.Get("gui.hw.protection.unavailable")
            : _invalidated ? Strings.Get("gui.hw.protection.changed")
            : _report is { } report ? Format(report)
            : Strings.Get("gui.hw.protection.pending");
        _readings.Select(0, 0);
    }

    private static string Format(DisplayProtectionReport report)
    {
        var text = new StringBuilder();
        if (report.DisplaysState != ValueStatus.Ok)
        {
            text.AppendLine(report.Detail switch
            {
                "topologyChanged" => Strings.Get("gui.hw.protection.changed"),
                "deadlineExceeded" => Strings.Get("gui.hw.protection.deadlineExceeded"),
                _ => $"{ReadingState(report.DisplaysState)}  ({report.Detail})",
            });
        }
        else if (report.Displays.Length == 0)
        {
            text.AppendLine(Strings.Get("gui.hw.protection.empty"));
        }

        if (report.Displays.Length > 0)
        {
            text.AppendLine(Strings.Get("gui.hw.protection.certificateRevocationUnchecked")).AppendLine();
        }

        for (var i = 0; i < report.Displays.Length; i++)
        {
            var row = report.Displays[i];
            text.Append(Strings.Format("gui.hw.protection.screen", Fmt.Dict(("n", (i + 1).ToString(CultureInfo.CurrentCulture)))))
                .Append("  |  ").Append(Strings.Get("gui.hw.protection." + row.Verdict))
                .Append("  |  ").AppendLine(row.TakenAtUtc.ToLocalTime().ToString("G", CultureInfo.CurrentCulture));
            foreach (var reason in row.ReasonCodes)
            {
                text.AppendLine(Strings.Get("gui.hw.protection." + reason));
            }

            Add("gui.hw.protection.output", row.OutputTechnology, Technology);
            Add("gui.hw.protection.connector", row.ConnectorType, Technology);
            Add("gui.hw.protection.capability", row.HdcpCapability,
                capable => Strings.Get(capable ? "gui.hw.protection.supported" : "gui.hw.protection.unsupported"));
            Add("gui.hw.protection.actual", row.HdcpActual, active => active ? "ON" : "OFF");
            text.AppendLine();
        }

        if (report.OmittedCount > 0)
        {
            text.AppendLine(Strings.Format("gui.hw.protection.omitted", Fmt.Dict(("count", report.OmittedCount.ToString(CultureInfo.CurrentCulture)))));
        }

        var playReady = report.PlayReadyHardwareDrm;
        if (playReady.Status == ValueStatus.Unsupported && playReady.Detail == DisplayProtectionReport.UnverifiedPlayReady)
        {
            playReady = playReady with { Detail = Strings.Get("gui.hw.protection.playreadyUnchecked") };
        }

        Add("gui.hw.protection.playready", playReady,
            supported => Strings.Get(supported ? "gui.hw.protection.supported" : "gui.hw.protection.unsupported"));
        text.AppendLine().Append(Strings.Get("gui.hw.protection.cause"));
        return text.ToString();

        void Add<T>(string label, Value<T> field, Func<T, string> show)
        {
            var value = field.TryGet(out var data) ? show(data) : ReadingState(field.Status);
            text.Append(Strings.Get(label)).Append("  ").Append(value).Append("  (").Append(field.Source);
            if (field.Detail is { } detail)
            {
                text.Append(" / ").Append(detail);
            }

            text.AppendLine(")");
        }
    }

    private static string ReadingState(ValueStatus status) => status == ValueStatus.Unsupported
        ? Strings.Get("gui.hw.protection.unconfirmed") : Strings.Status(status);

    private static string Technology(string kind) => kind switch
    {
        "DISPLAYPORT_EXTERNAL" => Strings.Get("gui.hw.protection.tech.dp"),
        "DISPLAYPORT_EMBEDDED" => Strings.Get("gui.hw.protection.tech.edp"),
        "DISPLAYPORT_USB_TUNNEL" => Strings.Get("gui.hw.protection.tech.tunnel"),
        "INDIRECT_WIRED" => Strings.Get("gui.hw.protection.tech.wired"),
        "INDIRECT_VIRTUAL" => Strings.Get("gui.hw.protection.tech.virtual"),
        "INTERNAL" => Strings.Get("gui.hw.protection.tech.internal"),
        "HD15" => "VGA (HD15)",
        _ => kind,
    };

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(nint window, uint flags);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(nint window);

    private delegate void WinEventCallback(nint hook, uint eventId, nint window, int objectId, int childId, uint threadId, uint time);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventCallback callback, uint process, uint thread, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hook);
}
