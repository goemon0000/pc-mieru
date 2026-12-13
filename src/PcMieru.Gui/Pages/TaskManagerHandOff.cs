using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using PcMieru.Update.Transaction;

namespace PcMieru.Gui;

/// <summary>
/// With the IFEO Debugger set, the real Taskmgr.exe that "Open Windows Task Manager" starts (not elevated) re-launches itself elevated, and that creation is hijacked again: PCMieru.exe runs elevated with the
/// real Taskmgr.exe as its parent and the first Taskmgr exits. Started from this elevated process the real Task Manager keeps its token and does not relaunch, so this one starts it and ends.
/// The conditions are narrow so that no chain Taskmgr -> PC Mieru -> Taskmgr can form: elevated, the launcher's own chain variable is not in our environment, and either the parent image is the real Taskmgr.exe or a fresh taskmgr-handoff.txt (written by the button) exists.
/// </summary>
internal static class TaskManagerHandOff
{
    private const uint QueryLimitedInformation = 0x1000;

    internal const string MarkerFileName = "taskmgr-handoff.txt";
    internal static readonly TimeSpan MarkerMaxAge = TimeSpan.FromSeconds(20);
    internal static readonly TimeSpan MarkerClockSkew = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The real Taskmgr.exe started by the button relaunches itself elevated and exits at once, so the parent of the hijacked elevation is often already gone. The marker (written right before the button
    /// starts the real one) stands in for the parent: a fresh one (age from -2 s to 20 s) counts like the real Taskmgr.exe as parent. Not elevated or the chain variable set: never.
    /// </summary>
    internal static bool ShouldHandOffToRealTaskManager(bool elevated, string? parentImage, string systemDir, bool chainEnv, TimeSpan? markerAge = null) =>
        elevated && !chainEnv &&
        (IsFresh(markerAge) ||
         (parentImage is not null && string.Equals(parentImage, Path.Combine(systemDir, "Taskmgr.exe"), StringComparison.OrdinalIgnoreCase)));

    internal static bool IsFresh(TimeSpan? age) => age is { } a && a >= -MarkerClockSkew && a <= MarkerMaxAge;

    /// <summary>Writes the current UTC time (ISO-8601) into the marker file of <paramref name="folder"/>. Best effort: it never throws.</summary>
    internal static void WriteMarker(string folder, DateTime utcNow)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, MarkerFileName), utcNow.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
        }
    }

    /// <summary>The marker's age, or null when there is none, it cannot be read or parsed, or it is stale or future-dated (an unusable marker is deleted). A fresh marker stays: the caller deletes it once used.</summary>
    internal static TimeSpan? ReadMarkerAge(string folder, DateTime utcNow)
    {
        try
        {
            if (!File.Exists(Path.Combine(folder, MarkerFileName)))
            {
                return null;
            }

            TimeSpan? age = null;
            if (DateTimeOffset.TryParse(File.ReadAllText(Path.Combine(folder, MarkerFileName)).Trim(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var written))
            {
                age = utcNow - written.UtcDateTime;
            }

            if (!IsFresh(age))
            {
                DeleteMarker(folder);
                return null;
            }

            return age;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    internal static void DeleteMarker(string folder)
    {
        try
        {
            File.Delete(Path.Combine(folder, MarkerFileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
        }
    }

    /// <summary>The per-user folder gui.ini lives in (%LOCALAPPDATA%\PCMieru).</summary>
    internal static string MarkerFolder() => Path.GetDirectoryName(PcMieru.Core.Siblings.GuiIniFile.DefaultPath)!;

    /// <summary>True when this run was the hijacked elevation and the real Task Manager was started: the caller exits without a window.</summary>
    public static bool TryHandOff()
    {
        var elevated = ProcessElevation.IsElevated();
        var chain = Environment.GetEnvironmentVariable(TaskManagerLauncher.ChainVariable) == "1";
        var folder = MarkerFolder();
        var age = elevated && !chain ? ReadMarkerAge(folder, DateTime.UtcNow) : null;
        if (!ShouldHandOffToRealTaskManager(elevated, ParentImage(), Environment.SystemDirectory, chain, age))
        {
            return false;
        }

        DeleteMarker(folder);
        return TaskManagerLauncher.RealElevated().Open();
    }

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
