using System.Runtime.InteropServices;

namespace PcMieru.Checks.Load;

/// <summary>
/// A wait of a fraction of a millisecond, for the poll of a GPU call. Thread.Sleep(1) sleeps up to a whole timer tick (15.6 ms unless the process asked
/// for finer), which the poll turned into idle time at the end of every batch and a duty under the asked one. A high-resolution waitable timer
/// (Windows 10 1803 and later) wakes in about half a millisecond. Where there is none the wait falls back to a yield, never to a sleep of a tick.
/// One instance belongs to one thread (the owner thread of the device) and is closed with it.
/// </summary>
internal sealed partial class PreciseWait : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x001F0003;

    private IntPtr _handle;
    private bool _unavailable;

    /// <summary>True when the timer exists: the wait is a real one. For a test.</summary>
    public bool IsPrecise => _handle != IntPtr.Zero;

    public void Wait(TimeSpan span)
    {
        if (span > TimeSpan.Zero && Open())
        {
            var due = -span.Ticks; // negative: relative, in 100 ns
            if (SetWaitableTimer(_handle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)
                && WaitForSingleObject(_handle, (uint)Math.Max(2, span.TotalMilliseconds + 50)) == 0)
            {
                return;
            }
        }

        Thread.Yield();
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
    }

    private bool Open()
    {
        if (_handle == IntPtr.Zero && !_unavailable)
        {
            _handle = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, CreateWaitableTimerHighResolution, TimerAllAccess);
            _unavailable = _handle == IntPtr.Zero;
        }

        return _handle != IntPtr.Zero;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
