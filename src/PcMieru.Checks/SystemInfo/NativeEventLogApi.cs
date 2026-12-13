// Provenance: the three wevtapi calls (EvtQuery, EvtNext, EvtClose) and the batch loop around them are those of the owner's parts-life
// EventCounts (src/PartsLife.Checks/SystemInfo/EventCounts.cs), MIT, same owner, here as LibraryImport behind IEventLogApi.

using System.Runtime.InteropServices;

namespace PcMieru.Checks.SystemInfo;

/// <summary>
/// Read-only wevtapi.dll calls from System32. The existing counter uses the query cursor;
/// diagnostics also render selected values and inspect whether a channel is enabled.
/// </summary>
internal sealed partial class NativeEventLogApi : IDiagnosticEventApi
{
    public int Query(string channel, string xpath, int flags, out nint resultSet)
    {
        resultSet = EvtQuery(0, channel, xpath, flags);
        return resultSet != 0 ? 0 : LastErrorOrFailure();
    }

    public int Next(nint resultSet, int timeoutMs, Span<nint> events, out int returned)
    {
        if (EvtNext(resultSet, events.Length, ref MemoryMarshal.GetReference(events), timeoutMs, 0, out var got))
        {
            returned = got;
            return 0;
        }

        var error = LastErrorOrFailure();
        returned = 0; // the old code looked at the handles only of a call that succeeded
        return error;
    }

    public void Close(nint handle)
    {
        if (handle != 0)
        {
            _ = EvtClose(handle);
        }
    }

    // A failed call with no error code (never seen) must not read as success.
    private static int LastErrorOrFailure()
    {
        var error = Marshal.GetLastPInvokeError();
        return error != 0 ? error : -1;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wevtapi.dll", EntryPoint = "EvtQuery", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint EvtQuery(nint session, string path, string query, int flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wevtapi.dll", EntryPoint = "EvtNext", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtNext(nint resultSet, int eventsSize, ref nint events, int timeout, int flags, out int returned);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wevtapi.dll", EntryPoint = "EvtClose")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtClose(nint handle);

    public unsafe int CreateContext(string[] paths, out nint context)
    {
        Span<nint> pointers = stackalloc nint[paths.Length];
        pointers.Clear();
        try
        {
            for (var i = 0; i < paths.Length; i++)
            {
                pointers[i] = Marshal.StringToCoTaskMemUni(paths[i]);
            }
            fixed (nint* values = pointers)
            {
                context = EvtCreateRenderContext(paths.Length, values, 0); // EvtRenderContextValues
                return context != 0 ? 0 : LastErrorOrFailure();
            }
        }
        finally
        {
            foreach (var pointer in pointers)
            {
                Marshal.FreeCoTaskMem(pointer);
            }
        }
    }

    public unsafe int Render(nint context, nint record, Span<EventCell> cells)
    {
        // A single bounded buffer holds both the variants and any referenced strings.
        const int size = 16 * 1024;
        byte* buffer = stackalloc byte[size];
        if (!EvtRender(context, record, 0, size, buffer, out var used, out var count))
        {
            return LastErrorOrFailure();
        }
        if (count != cells.Length || used > size)
        {
            return -1;
        }
        return ReadRenderedValues((nint)buffer, used, cells);
    }

    internal static unsafe int ReadRenderedValues(nint address, int used, Span<EventCell> cells)
    {
        var count = cells.Length;
        if (used < count * sizeof(EventVariant))
        {
            return -1;
        }
        var buffer = (byte*)address;
        var variants = (EventVariant*)buffer;
        for (var i = 0; i < count; i++)
        {
            var item = variants[i];
            if (item.Type is 1 or 2) // UnicodeString or AnsiString
            {
                var start = (byte*)(nuint)item.Data;
                var offset = start - buffer;
                if (offset < count * sizeof(EventVariant) || offset >= used)
                {
                    return -1;
                }
                var remaining = (int)(used - offset);
                if (item.Type == 2)
                {
                    // HangType in Application Hang 1002 v0 is rendered as ANSI on Windows 11.
                    var end = new ReadOnlySpan<byte>(start, remaining).IndexOf((byte)0);
                    if (end < 0)
                    {
                        return -1;
                    }
                    cells[i] = new(Marshal.PtrToStringAnsi((nint)start, end), null);
                }
                else
                {
                    if ((offset & 1) != 0)
                    {
                        return -1;
                    }
                    var span = new ReadOnlySpan<char>(start, remaining / sizeof(char));
                    var end = span.IndexOf('\0');
                    if (end < 0)
                    {
                        return -1;
                    }
                    cells[i] = new(span[..end].ToString(), null);
                }
                continue;
            }
            cells[i] = new(null, item.Type switch
            {
                4 => (byte)item.Data,                    // Byte
                6 => (ushort)item.Data,                  // UInt16
                7 or 8 or 20 => (uint)item.Data,         // Int32, UInt32 or HexInt32 (keep the code's bit pattern)
                10 or 17 or 21 => item.Data,             // UInt64, FileTime or HexInt64
                13 => (uint)item.Data != 0 ? 1UL : 0UL,  // Boolean is a 32-bit BOOL
                _ => null,
            }, item.Type == 0, (int)item.Type);
        }
        return 0;
    }

    public unsafe int Enabled(string channel, out bool enabled)
    {
        enabled = false;
        var config = EvtOpenChannelConfig(0, channel, 0);
        if (config == 0)
        {
            return LastErrorOrFailure();
        }
        try
        {
            EventVariant option;
            if (!EvtGetChannelConfigProperty(config, 0, 0, sizeof(EventVariant), &option, out _))
            {
                return LastErrorOrFailure();
            }
            if (option.Type != 13) // Boolean
            {
                return -1;
            }
            enabled = (uint)option.Data != 0;
            return 0;
        }
        finally
        {
            Close(config);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventVariant
    {
        public ulong Data;
        public uint Count;
        public uint Type;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wevtapi.dll", SetLastError = true)]
    private static unsafe partial nint EvtCreateRenderContext(int count, nint* paths, int flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EvtRender(nint context, nint fragment, int flags, int size, byte* buffer, out int used, out int count);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wevtapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint EvtOpenChannelConfig(nint session, string channel, int flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EvtGetChannelConfigProperty(nint config, int property, int flags, int size, EventVariant* value, out int used);
}
