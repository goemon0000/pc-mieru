using System.Runtime.InteropServices;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Storage;

namespace PcMieru.Gui;

/// <summary>The volume a file is on, the drives below it, and whether it can be unplugged (a USB drive, also one Windows calls a fixed disk).</summary>
internal sealed record ResaleMedium(string Volume, IReadOnlyList<int> Drives, bool External)
{
    public bool SharesDriveWith(ResaleMedium other) =>
        string.Equals(Volume, other.Volume, StringComparison.OrdinalIgnoreCase) || Drives.Intersect(other.Drives).Any();

    /// <summary>Null for a share and for a path whose volume Windows does not name. Reads only.</summary>
    public static ResaleMedium? Of(string path)
    {
        var mount = new char[Math.Max(260, path.Length + 2)];
        var volume = new char[64];
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || !GetVolumePathNameW(path, mount, (uint)mount.Length) ||
            !GetVolumeNameForVolumeMountPointW(Text(mount), volume, (uint)volume.Length))
        {
            return null;
        }

        var name = Text(volume);
        // Without the trailing backslash the volume is opened, not its root folder.
        using var handle = Kernel32.OpenDeviceNoAccess(name.TrimEnd('\\'));
        var extents = handle.IsInvalid ? null : Ioctl.Call(handle, Ioctl.GetVolumeDiskExtents, null, 8 + (24 * 16), out _);
        var descriptor = handle.IsInvalid ? null
            : Ioctl.Call(handle, Ioctl.QueryProperty, StorageProtocol.BuildPropertyQuery(StorageProtocol.StorageDeviceProperty), 1024, out _);
        var device = descriptor is null ? null : StorageProtocol.ParseDeviceDescriptor(descriptor);
        return new(name,
            extents is null ? [] : StorageProtocol.ParseVolumeExtents(extents).Select(e => e.Disk).Distinct().ToList(),
            device is null
                ? new DriveInfo(Text(mount)).DriveType == DriveType.Removable
                : device.Removable || StorageCollector.MapBus(device.BusType) == StorageBus.Usb);
    }

    private static string Text(char[] buffer) => new(buffer, 0, Math.Max(0, Array.IndexOf(buffer, '\0')));

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string fileName, [Out] char[] volumePathName, uint length);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] volumeName, uint length);
}
