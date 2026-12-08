using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Collection;
using PcMieru.Core.Hardware;

namespace PcMieru.Gui.Tests;

/// <summary>WM_DEVICECHANGE makes the hardware provider forget its cache (B.md 6), for the three "device list changed" notifications only.</summary>
public class DeviceChangeTests
{
    private sealed class CountingHardware : IHardwareProvider
    {
        public int Invalidations;

        public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default) => throw new InvalidOperationException("a plug event must not read hardware");

        public void Invalidate() => Invalidations++;
    }

    private static Message Device(int message, long wParam) => Message.Create(0, message, (nint)wParam, 0);

    [Fact]
    public void Returning_to_hardware_before_cancel_finishes_retries_the_pending_refresh()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            var hardware = new HardwareRefresh();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, r => r.Set<IHardwareProvider>(hardware));
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            using var form = new MainForm(new GuiContext(services, pump, theme, new GuiSettings()));
            form.Show();
            Assert.True(form.ShowPage("hardware"));
            var page = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => page.IsReady));
            var stamp = Assert.IsType<Label>(Assert.Single(page.Controls.Find("partsStamp", true)));
            var previous = stamp.Text;

            page.RefreshNow();
            Assert.Equal(2, hardware.Calls);
            Assert.Equal(1, hardware.Invalidations);
            Assert.True(form.ShowPage("overview"));
            Assert.True(hardware.RefreshToken.IsCancellationRequested);
            Assert.True(form.ShowPage("hardware"));
            Assert.Same(page, form.CurrentPage);
            Assert.Equal(2, hardware.Calls);

            hardware.HeldRead.SetCanceled(hardware.RefreshToken);
            Assert.True(Ui.PumpUntil(() => hardware.Calls == 3 && page.IsReady));
            Assert.NotEqual(previous, stamp.Text);
        });
    }

    [Fact]
    public void F5_during_the_first_read_of_recreated_hardware_refreshes_once_after_it()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            var hardware = new HardwareRefresh();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, r => r.Set<IHardwareProvider>(hardware));
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            using var form = new MainForm(new GuiContext(services, pump, theme, new GuiSettings()));
            form.Show();
            Assert.True(form.ShowPage("hardware"));
            var first = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => first.IsReady));
            Assert.True(form.ShowPage("overview"));
            Assert.True(first.IsDisposed);
            Assert.True(form.ShowPage("hardware"));
            var recreated = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.NotSame(first, recreated);
            Assert.Equal(2, hardware.Calls);

            recreated.RefreshNow(); // The handler MainForm calls for F5.
            recreated.RefreshNow();
            Assert.Equal(2, hardware.Calls);
            Assert.Equal(0, hardware.Invalidations);
            hardware.HeldRead.SetResult(FakeHardwareData.Create(HardwareRefresh.InitialTime.AddSeconds(2)));

            Assert.True(Ui.PumpUntil(() => !recreated.HasPendingWork));
            Assert.True(recreated.IsReady);
            Assert.Equal(1, hardware.Invalidations);
            Assert.Equal(3, hardware.Calls);
            Assert.Equal(1, hardware.InvalidationsAtLastRead);
        });
    }

    [Fact]
    public void F5_queued_during_hardware_read_survives_page_release()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            var hardware = new HardwareRefresh();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, r => r.Set<IHardwareProvider>(hardware));
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            using var form = new MainForm(new GuiContext(services, pump, theme, new GuiSettings()));
            form.Show();
            Assert.True(form.ShowPage("hardware"));
            var first = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => first.IsReady));
            Assert.True(form.ShowPage("overview"));
            Assert.True(first.IsDisposed);
            Assert.True(form.ShowPage("hardware"));
            var reading = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.NotSame(first, reading);
            Assert.Equal(2, hardware.Calls);

            reading.RefreshNow(); // The handler MainForm calls for F5.
            reading.RefreshNow();
            Assert.Equal(0, hardware.Invalidations);
            Assert.True(form.ShowPage("overview"));
            Assert.True(hardware.RefreshToken.IsCancellationRequested);
            hardware.HeldRead.SetCanceled(hardware.RefreshToken);
            Assert.True(Ui.PumpUntil(() => reading.IsDisposed));
            Assert.Equal(2, hardware.Calls);

            Assert.True(form.ShowPage("hardware"));
            var recreated = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.NotSame(reading, recreated);
            Assert.True(Ui.PumpUntil(() => recreated.IsReady && !recreated.HasPendingWork));
            Assert.Equal(1, hardware.InvalidationsAtLastRead);
            Assert.Equal(1, hardware.Invalidations);
            Assert.Equal(3, hardware.Calls);

            Assert.True(form.ShowPage("overview"));
            Assert.True(recreated.IsDisposed);
            Assert.True(form.ShowPage("hardware"));
            Assert.True(Ui.PumpUntil(() => form.CurrentPage.IsReady));
            Assert.Equal(1, hardware.Invalidations);
            Assert.Equal(4, hardware.Calls);
        });
    }

    private sealed class HardwareRefresh : IHardwareProvider
    {
        public static readonly DateTime InitialTime = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

        public TaskCompletionSource<HardwareInfo> HeldRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken RefreshToken { get; private set; }

        public int Calls { get; private set; }

        public int Invalidations { get; private set; }

        public int InvalidationsAtLastRead { get; private set; }

        public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default)
        {
            InvalidationsAtLastRead = Invalidations;
            if (++Calls == 2)
            {
                RefreshToken = ct;
                return HeldRead.Task;
            }

            return Task.FromResult(FakeHardwareData.Create(InitialTime.AddSeconds(Calls)));
        }

        public void Invalidate() => Invalidations++;
    }

    [Theory]
    [InlineData(0x0007)] // DBT_DEVNODES_CHANGED
    [InlineData(0x8000)] // DBT_DEVICEARRIVAL
    [InlineData(0x8004)] // DBT_DEVICEREMOVECOMPLETE
    public void A_device_list_change_drops_the_cache_and_reads_nothing(int wParam)
    {
        var hardware = new CountingHardware();

        var handled = DeviceChange.Handle(Device(DeviceChange.WmDeviceChange, wParam), hardware);

        Assert.True(handled);
        Assert.Equal(1, hardware.Invalidations);
    }

    [Theory]
    [InlineData(0x0017)] // DBT_QUERYCHANGECONFIG
    [InlineData(0x0018)] // DBT_CONFIGCHANGED
    [InlineData(0x8001)] // DBT_DEVICEQUERYREMOVE
    [InlineData(0x8003)] // DBT_DEVICEREMOVEPENDING
    [InlineData(0x0000)]
    public void Other_device_notifications_leave_the_cache_alone(int wParam)
    {
        var hardware = new CountingHardware();

        Assert.False(DeviceChange.Handle(Device(DeviceChange.WmDeviceChange, wParam), hardware));
        Assert.Equal(0, hardware.Invalidations);
    }

    [Fact]
    public void Another_window_message_with_the_same_number_in_wParam_is_not_a_device_change()
    {
        var hardware = new CountingHardware();

        Assert.False(DeviceChange.Handle(Device(0x0113 /* WM_TIMER */, 0x0007), hardware));
        Assert.Equal(0, hardware.Invalidations);
    }

    [Theory]
    [InlineData(0x0218, 0x0012, true)] // WM_POWERBROADCAST, PBT_APMRESUMEAUTOMATIC
    [InlineData(0x0218, 0x0004, false)] // PBT_APMSUSPEND
    [InlineData(0x0219, 0x0018, true)] // WM_DEVICECHANGE, DBT_CONFIGCHANGED
    [InlineData(0x0219, 0x0017, false)] // DBT_QUERYCHANGECONFIG
    public void Static_parts_invalidate_on_resume_or_configuration_change(int message, int wParam, bool expected) =>
        Assert.Equal(expected, DeviceChange.AffectsStaticDetails(message, (nint)wParam));

    [Fact]
    public void The_main_form_routes_the_message_through_it()
    {
        var source = File.ReadAllText(Path.Combine(Harness.GuiSource, "Shell", "MainForm.cs"));
        Assert.Contains("WndProc(ref Message m)", source, StringComparison.Ordinal);
        Assert.Contains("DeviceChange.Handle(m, _context.Services.Hardware)", source, StringComparison.Ordinal);
    }
}
