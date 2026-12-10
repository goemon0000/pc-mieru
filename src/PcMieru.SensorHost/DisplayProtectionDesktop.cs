using System.Runtime.InteropServices;
using PcMieru.Core;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.SensorHost;

internal static unsafe class DisplayProtectionDesktop
{
    public static string? Denial()
    {
        if (GetSystemMetrics(0x1000) != 0) // SM_REMOTESESSION
        {
            return "GetSystemMetrics(SM_REMOTESESSION): remote desktop session";
        }

        var input = OpenInputDesktop(0, false, 1); // DESKTOP_READOBJECTS
        if (input == 0)
        {
            return $"OpenInputDesktop: Win32 {Marshal.GetLastPInvokeError()}";
        }

        try
        {
            var threadName = DesktopName(GetThreadDesktop(GetCurrentThreadId()));
            return threadName is not null && threadName == DesktopName(input)
                ? null
                : "GetThreadDesktop/OpenInputDesktop: current input desktop is unavailable";
        }
        finally
        {
            _ = CloseDesktop(input);
        }
    }

    private static string? DesktopName(nint desktop)
    {
        const int nameIndex = 2; // UOI_NAME
        const int capacity = 256;
        char* name = stackalloc char[capacity];
        return desktop != 0 &&
            GetUserObjectInformationW(desktop, nameIndex, name, capacity * sizeof(char), out var size) &&
            size >= sizeof(char) && size <= capacity * sizeof(char) && size % sizeof(char) == 0 &&
            name[size / sizeof(char) - 1] == '\0'
            ? new string(name, 0, (int)size / sizeof(char) - 1)
            : null;
    }

    public static (nint Monitor, string Evidence, ValueStatus Status) Map(ProtectionPath path)
    {
        // MONITORINFOEXW (winuser.h), matched on its GDI identifier. Pseudo-monitors
        // or more than one matching handle cannot identify a physical output.
        nint match = 0;
        var count = 0;
        var infoFailed = false;
        if (!EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
            {
                var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
                if (!GetMonitorInfoW(monitor, &info))
                {
                    infoFailed = true;
                }
                else if (new ReadOnlySpan<char>(info.DeviceName, 32).TrimEnd('\0')
                    .Equals(path.GdiName.AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    match = monitor;
                    count++;
                }

                return true;
            }, 0) || infoFailed || count != 1)
        {
            return (0, $"EnumDisplayMonitors/GetMonitorInfoW: unique GDI monitor not verified ({count} matches)", ValueStatus.Unsupported);
        }

        var adapter = new GdiAdapter();
        if (path.GdiName is not { Length: > 0 and < 32 } name)
        {
            return (0, "DisplayConfigGetDeviceInfo: no usable GDI source name", ValueStatus.Unsupported);
        }

        name.AsSpan().CopyTo(new Span<char>(adapter.DeviceName, 32));
        var status = D3DKMTOpenAdapterFromGdiDisplayName(&adapter);
        if (status != 0)
        {
            return (0, $"D3DKMTOpenAdapterFromGdiDisplayName: NTSTATUS 0x{status:X8}",
                status == unchecked((int)0xC0000022) ? ValueStatus.Denied : ValueStatus.Error); // STATUS_ACCESS_DENIED
        }

        var close = new D3dKmt.CloseAdapter { Adapter = adapter.Handle };
        _ = D3dKmt.D3DKMTCloseAdapter(ref close);
        return DisplayProtection.MatchesSource(path, adapter.LuidLow, adapter.LuidHigh, adapter.SourceId)
            ? (match, "DisplayConfig/GetMonitorInfoW/D3DKMTOpenAdapterFromGdiDisplayName: one matching source", ValueStatus.Ok)
            : (0, "D3DKMTOpenAdapterFromGdiDisplayName: adapter LUID or source ID does not match DisplayConfig", ValueStatus.Unsupported);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public int MonitorLeft, MonitorTop, MonitorRight, MonitorBottom;
        public int WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        public fixed char DeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiAdapter
    {
        public fixed char DeviceName[32];
        public uint Handle;
        public uint LuidLow;
        public int LuidHigh;
        public uint SourceId;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool MonitorCallback(nint monitor, nint dc, nint rectangle, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc, nint rectangle, MonitorCallback callback, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, MonitorInfo* info);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3DKMTOpenAdapterFromGdiDisplayName(GdiAdapter* adapter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetThreadDesktop(uint thread);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, char* data, uint size, out uint required);
}
