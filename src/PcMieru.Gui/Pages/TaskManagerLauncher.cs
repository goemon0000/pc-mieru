using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PcMieru.Gui;

internal sealed class TaskManagerLauncher(string systemDirectory, Func<string, bool> exists, Func<string, uint, bool> start)
{
    internal const uint DebugOnlyThisProcess = 0x00000002;

    public static TaskManagerLauncher Real() => new(Environment.SystemDirectory, File.Exists, Native.StartAndDetach);

    public bool Open()
    {
        try
        {
            var path = Path.Combine(systemDirectory, "Taskmgr.exe");
            return exists(path) && start(path, DebugOnlyThisProcess);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    private static class Native
    {
        private const uint ExceptionEvent = 1;
        private const uint CreateProcessEvent = 3;
        private const uint ExitProcessEvent = 5;
        private const uint LoadDllEvent = 6;
        private const uint Breakpoint = 0x80000003;
        private const uint DebugContinue = 0x00010002;
        private const uint ExceptionNotHandled = 0x80010001;

        public static bool StartAndDetach(string path, uint flags)
        {
            var startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfo>() };
            var command = new StringBuilder("\"" + path + "\"");
            if (!CreateProcess(path, command, 0, 0, false, flags, 0, Path.GetDirectoryName(path)!, ref startup, out var process))
            {
                return false;
            }

            var attached = true;
            try
            {
                // The debug connection must exist before setting this policy. Keep all debug calls on its creating thread.
                if (!DebugSetProcessKillOnExit(false))
                {
                    return false;
                }

                var clock = Stopwatch.StartNew();
                const int timeoutMs = 5000;
                while (clock.ElapsedMilliseconds < timeoutMs &&
                       WaitForDebugEvent(out var e, (uint)Math.Max(0, timeoutMs - clock.ElapsedMilliseconds)))
                {
                    // Image file handles belong to the debugger. Windows owns the debug-event process and thread handles.
                    var image = e.Code switch
                    {
                        CreateProcessEvent or LoadDllEvent => e.Data.First,
                        _ => 0,
                    };
                    if (image != 0)
                    {
                        CloseHandle(image);
                    }

                    var startupBreakpoint = e.Code == ExceptionEvent && unchecked((uint)e.Data.First) == Breakpoint;
                    var status = e.Code == ExceptionEvent && !startupBreakpoint ? ExceptionNotHandled : DebugContinue;
                    if (!ContinueDebugEvent(e.ProcessId, e.ThreadId, status))
                    {
                        return false;
                    }

                    if (e.Code == ExitProcessEvent)
                    {
                        attached = false;
                        return false;
                    }

                    if (startupBreakpoint)
                    {
                        attached = !DebugActiveProcessStop(process.ProcessId);
                        return !attached;
                    }
                }

                return false;
            }
            finally
            {
                if (attached)
                {
                    DebugActiveProcessStop(process.ProcessId);
                }

                CloseHandle(process.Thread);
                CloseHandle(process.Process);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public uint Size;
            public nint Reserved, Desktop, Title;
            public uint X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
            public ushort ShowWindow, ReservedBytes;
            public nint ReservedData, StdInput, StdOutput, StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public nint Process, Thread;
            public uint ProcessId, ThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DebugEvent
        {
            public uint Code, ProcessId, ThreadId;
            public DebugEventData Data;
        }

        // The union is pointer-aligned. Its largest member (EXCEPTION_DEBUG_INFO) needs 160 bytes on x64.
        // CREATE_PROCESS_DEBUG_INFO and LOAD_DLL_DEBUG_INFO both begin with an image file handle.
        [StructLayout(LayoutKind.Sequential, Size = 160)]
        private struct DebugEventData
        {
            public nint First;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcess(string application, StringBuilder command, nint processAttributes,
            nint threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, nint environment,
            string directory, ref StartupInfo startup, out ProcessInfo process);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DebugSetProcessKillOnExit([MarshalAs(UnmanagedType.Bool)] bool killOnExit);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WaitForDebugEvent(out DebugEvent debugEvent, uint milliseconds);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ContinueDebugEvent(uint processId, uint threadId, uint status);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DebugActiveProcessStop(uint processId);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint handle);
    }
}
