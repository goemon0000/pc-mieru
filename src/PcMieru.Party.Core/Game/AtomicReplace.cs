using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcMieru.Party.Game;

/// <summary>
/// Replaces a file by renaming another one over it with POSIX semantics (<c>FileRenameInfoEx</c> with
/// <c>FILE_RENAME_FLAG_REPLACE_IF_EXISTS | FILE_RENAME_FLAG_POSIX_SEMANTICS</c>, Windows 10 1809 and later).
/// The old name is unlinked at once, so a reader that holds the target open with <see cref="FileShare.Delete"/> (the MCP tool get_parts_life does, for about a
/// millisecond) no longer makes the save fail: it goes on reading the old bytes from its own handle, and everyone who opens the name afterwards gets the new file.
/// A plain <see cref="File.Move(string, string, bool)"/> (MoveFileEx) is refused while ANY handle is open on the target, however it was shared (measured).
/// </summary>
internal static partial class AtomicReplace
{
    private const uint Delete = 0x00010000;
    private const uint ShareAll = 7; // FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE
    private const uint OpenExisting = 3;
    private const uint AttributeNormal = 0x80;
    private const int FileRenameInfoExClass = 22; // FILE_INFO_BY_HANDLE_CLASS.FileRenameInfoEx
    private const uint ReplaceIfExists = 0x1; // FILE_RENAME_FLAG_REPLACE_IF_EXISTS
    private const uint PosixSemantics = 0x2; // FILE_RENAME_FLAG_POSIX_SEMANTICS

    /// <summary>ERROR_ACCESS_DENIED: a refusal that can also be a delete that is still pending on the target.</summary>
    internal const int AccessDenied = 5;

    /// <summary>ERROR_SHARING_VIOLATION.</summary>
    internal const int SharingViolation = 32;

    /// <summary>ERROR_NOT_SUPPORTED: the file system does not know the call.</summary>
    internal const int NotSupported = 50;

    /// <summary>ERROR_INVALID_PARAMETER: an older system or a file system that does not know the information class or the flags.</summary>
    internal const int InvalidParameter = 87;

    /// <summary>True when the failure means "this system or file system cannot do a POSIX rename": the caller falls back to the plain move.</summary>
    internal static bool IsUnsupported(int error) => error is NotSupported or InvalidParameter;

    /// <summary>True for the failures that a reader holding the target for an instant can cause (sharing violation, or access denied by a pending delete).</summary>
    internal static bool IsContention(int error) => error is SharingViolation or AccessDenied;

    /// <summary>The Win32 error inside an exception of a file call (<c>0x8007xxxx</c> HResults), or 0 when it holds none.</summary>
    internal static int Win32Of(Exception e) => (e.HResult >> 16) == unchecked((short)0x8007) ? e.HResult & 0xFFFF : 0;

    /// <summary>
    /// Renames <paramref name="source"/> over <paramref name="target"/> with POSIX semantics. Returns 0 on success, otherwise the Win32 error
    /// (see <see cref="IsUnsupported"/> and <see cref="IsContention"/>). Nothing is thrown for a refusal.
    /// </summary>
    internal static int Replace(string source, string target)
    {
        using var handle = CreateFileW(source, Delete, ShareAll, 0, OpenExisting, AttributeNormal, 0);
        if (handle.IsInvalid)
        {
            return Marshal.GetLastPInvokeError();
        }

        var name = Verbatim(Path.GetFullPath(target));
        var headerSize = (int)Marshal.OffsetOf<FileRenameInfoHeader>(nameof(FileRenameInfoHeader.FileNameLength)) + sizeof(uint);
        var nameBytes = name.Length * sizeof(char);
        var size = headerSize + nameBytes + sizeof(char);
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            for (var i = 0; i < size; i++)
            {
                Marshal.WriteByte(buffer, i, 0);
            }

            Marshal.StructureToPtr(new FileRenameInfoHeader { Flags = ReplaceIfExists | PosixSemantics, RootDirectory = 0, FileNameLength = (uint)nameBytes }, buffer, false);
            Marshal.Copy(name.ToCharArray(), 0, buffer + headerSize, name.Length);
            return SetFileInformationByHandle(handle, FileRenameInfoExClass, buffer, (uint)size) ? 0 : Marshal.GetLastPInvokeError();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>The exception a file call would have thrown for this Win32 error, so the caller reports the same kind of failure whichever way it replaced the file.</summary>
    internal static Exception ToException(int error, string path)
    {
        var message = new Win32Exception(error).Message + " : '" + path + "'";
        var hr = unchecked((int)(0x80070000u | (uint)error));
        return error switch
        {
            AccessDenied => new UnauthorizedAccessException(message),
            2 => new FileNotFoundException(message),
            3 => new DirectoryNotFoundException(message),
            _ => new IOException(message, hr),
        };
    }

    /// <summary>The <c>\\?\</c> form of a full path, which the rename accepts whatever the length (a UNC path becomes <c>\\?\UNC\server\share</c>).</summary>
    private static string Verbatim(string fullPath)
    {
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return fullPath;
        }

        return fullPath.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + fullPath[2..] : @"\\?\" + fullPath;
    }

    /// <summary>FILE_RENAME_INFO_EX up to its file name: flags, root directory (none), length of the name in bytes. The name follows, then a terminating 0.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FileRenameInfoHeader
    {
        public uint Flags;
        public nint RootDirectory;
        public uint FileNameLength;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeFileHandle CreateFileW(string fileName, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, nint information, uint size);
}
