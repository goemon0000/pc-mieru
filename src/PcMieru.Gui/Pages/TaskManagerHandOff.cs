using System.Runtime.InteropServices;
using System.Text;
using PcMieru.Update.Transaction;

namespace PcMieru.Gui;

/// <summary>
/// With the IFEO Debugger set, the real Taskmgr.exe that "Open Windows Task Manager" starts (not elevated) re-launches itself elevated, and that creation is hijacked again: PCMieru.exe runs elevated with the
/// real Taskmgr.exe as its parent and the first Taskmgr exits. Started from this elevated process the real Task Manager keeps its token and does not relaunch, so this one starts it and ends.
/// The conditions are narrow so that no chain Taskmgr -> PC Mieru -> Taskmgr can form: elevated, parent image is the real Taskmgr.exe, and the launcher's own marker is not in our environment.
/// </summary>
internal static class TaskManagerHandOff
{
    private const uint QueryLimitedInformation = 0x1000;

    internal static bool ShouldHandOffToRealTaskManager(bool elevated, string? parentImage, string systemDir, bool chainEnv) =>
        elevated && !chainEnv && parentImage is not null &&
        string.Equals(parentImage, Path.Combine(systemDir, "Taskmgr.exe"), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when this run was the hijacked elevation and the real Task Manager was started: the caller exits without a window.</summary>
    public static bool TryHandOff() =>
        ShouldHandOffToRealTaskManager(ProcessElevation.IsElevated(), ParentImage(),
            Environment.SystemDirectory, Environment.GetEnvironmentVariable(TaskManagerLauncher.ChainVariable) == "1") &&
        TaskManagerLauncher.Real().Open();

    private static string? ParentImage()
    {
        var info = new BasicInformation();
        if (NtQueryInformationProcess(GetCurrentProcess(), 0, ref info, Marshal.SizeOf<BasicInformation>(), out _) != 0)
        {
            return null;
        }

        var parent = OpenProcess(QueryLimitedInformation, false, (uint)info.ParentId);
        if (parent == 0)
        {
            return null;
        }

        try
        {
            // A pid can be reused: the real parent was created before us.
            if (!GetProcessTimes(parent, out var parentCreated, out _, out _, out _) ||
                !GetProcessTimes(GetCurrentProcess(), out var ownCreated, out _, out _, out _) || parentCreated >= ownCreated)
            {
                return null;
            }

            var name = new StringBuilder(1024);
            var length = (uint)name.Capacity;
            return QueryFullProcessImageName(parent, 0, name, ref length) ? name.ToString(0, (int)length) : null;
        }
        finally
        {
            CloseHandle(parent);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        public nint ExitStatus, PebBase, Affinity, BasePriority, Id, ParentId;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQueryInformationProcess(nint process, int informationClass, ref BasicInformation information, int length, out int returned);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(nint process, out long created, out long exited, out long kernel, out long user);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
