using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PcMieru.Checks.SystemInfo;

internal sealed class SystemStartupDiagnostics : IWindowsStartupSource
{
    private const string CurrentVersion = @"Software\Microsoft\Windows\CurrentVersion\";

    public void ReadNames(StartupLocation location, int limit, StartupScan scan, Action check)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new StartupReadException("apiUnavailable");
        }
        if (location.RegistryBits is { } bits)
        {
            if (bits == 32 && !Environment.Is64BitOperatingSystem)
            {
                throw new StartupReadException("apiUnavailable");
            }
            ReadRegistry(location, bits, limit, scan, check);
        }
        else
        {
            ReadFolder(location, limit, scan, check);
        }
    }

    private static void ReadRegistry(StartupLocation location, int bits, int limit, StartupScan scan, Action check)
    {
        var hive = location.Scope == "user" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        var view = bits == 64 ? RegistryView.Registry64 : RegistryView.Registry32;
        var subkey = location.Kind == "runOnce" ? "RunOnce" : "Run";
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(CurrentVersion + subkey, writable: false);
        if (key is null)
        {
            return;
        }

        // RegEnumValueW can return the name and type without fetching its data. The buffer fits a maximum-length name and NUL.
        var name = new StringBuilder(16384);
        for (var index = 0; index < limit; index++)
        {
            check();
            var length = (uint)name.Capacity;
            var status = RegEnumValue(key.Handle, (uint)index, name, ref length, IntPtr.Zero, out var kind, IntPtr.Zero, IntPtr.Zero);
            switch (status)
            {
                case 259: // ERROR_NO_MORE_ITEMS
                    return;
                case 0:
                    scan.Scanned++;
                    if (IsRunEntry(length, kind))
                    {
                        scan.Add("", name.ToString(), location.Kind, new(location.Source, location.Scope));
                    }
                    break;
                default:
                    throw new StartupReadException(status switch
                    {
                        5 => "accessDenied",
                        1018 => "sourceChanged",
                        _ => "readFailed",
                    });
            }
        }
        check();
        if (key.ValueCount > limit)
        {
            scan.Fail("scanLimit");
        }
    }

    internal static bool IsRunEntry(uint nameLength, uint kind) => nameLength != 0 && kind is 1 or 2; // REG_SZ, REG_EXPAND_SZ

    private static void ReadFolder(StartupLocation location, int limit, StartupScan scan, Action check)
    {
        var folder = Environment.GetFolderPath(location.Scope == "user" ? Environment.SpecialFolder.Startup
            : Environment.SpecialFolder.CommonStartup, Environment.SpecialFolderOption.DoNotVerify);
        if (folder.Length == 0)
        {
            throw new StartupReadException("apiUnavailable");
        }
        string path;
        try
        {
            path = LocalFolder(folder, root => new DriveInfo(root).DriveType, File.GetAttributes,
                component => new DirectoryInfo(component).LinkTarget, check);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            return; // The local Startup location has not been created.
        }

        using var files = Directory.EnumerateFiles(path).GetEnumerator();
        while (scan.Scanned < limit)
        {
            check();
            if (!files.MoveNext())
            {
                return;
            }
            scan.Scanned++;
            var name = Path.GetFileName(files.Current);
            if (!name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                scan.Add("", name, location.Kind, new(location.Source, location.Scope));
            }
        }
        // A file enumerator has no count. Stop without touching another entry.
        scan.Fail("scanLimit");
    }

    internal static string LocalFolder(string folder, Func<string, DriveType> driveType,
        Func<string, FileAttributes> attributes, Func<string, string?> linkTarget, Action check)
    {
        for (var links = 0; links <= 63; links++)
        {
            check();
            var fullPath = Path.GetFullPath(folder);
            var root = Path.GetPathRoot(fullPath)!;
            if (!Path.IsPathFullyQualified(folder) || root.Length != 3 || root[1] != ':' ||
                driveType(root) is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
            {
                throw new StartupReadException("nonLocalSource");
            }

            // Read each link itself and verify the redirected path before examining its descendants.
            var components = fullPath[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            var redirected = false;
            for (var i = 0; i < components.Length; i++)
            {
                check();
                var parent = current;
                current = Path.Combine(parent, components[i]);
                if ((attributes(current) & FileAttributes.ReparsePoint) == 0)
                {
                    continue;
                }
                check();
                var target = linkTarget(current);
                if (string.IsNullOrEmpty(target) || (Path.IsPathRooted(target) && !Path.IsPathFullyQualified(target)))
                {
                    throw new StartupReadException("nonLocalSource");
                }
                folder = Path.Combine(Path.Combine(parent, target), Path.Combine(components[(i + 1)..]));
                redirected = true;
                break;
            }
            if (!redirected)
            {
                return fullPath;
            }
        }
        throw new StartupReadException("nonLocalSource");
    }

    public IStartupTaskFolder OpenTasks(Action check)
    {
        if (!OperatingSystem.IsWindows() || Type.GetTypeFromProgID("Schedule.Service") is not { } type)
        {
            throw new StartupReadException("apiUnavailable");
        }

        object service = Activator.CreateInstance(type)!;
        try
        {
            check();
            ((dynamic)service).Connect();
            check();
            return new ComFolder((object)((dynamic)service).GetFolder("\\"), service);
        }
        catch
        {
            Marshal.FinalReleaseComObject(service);
            throw;
        }
    }

    private sealed class ComFolder(object folder, object? service = null) : IStartupTaskFolder
    {
        public string Path => ((dynamic)folder).Path;
        public IStartupTaskItems<IStartupTask> GetTasks() =>
            new ComItems<IStartupTask>((object)((dynamic)folder).GetTasks(1), item => new ComTask(item));
        public IStartupTaskItems<IStartupTaskFolder> GetFolders() =>
            new ComItems<IStartupTaskFolder>((object)((dynamic)folder).GetFolders(0), item => new ComFolder(item));

        public void Dispose()
        {
            try
            {
                Marshal.FinalReleaseComObject(folder);
            }
            finally
            {
                if (service is not null)
                {
                    Marshal.FinalReleaseComObject(service);
                }
            }
        }
    }

    private sealed class ComItems<T>(object collection, Func<object, T> wrap) : IStartupTaskItems<T> where T : IDisposable
    {
        public int Count => ((dynamic)collection).Count;
        public T Item(int index) => wrap((object)((dynamic)collection).Item(index));
        public void Dispose() => Marshal.FinalReleaseComObject(collection);
    }

    private sealed class ComTask(object task) : IStartupTask
    {
        public string Name => ((dynamic)task).Name;
        public int State => ((dynamic)task).State;
        public bool Enabled => ((dynamic)task).Enabled;
        public DateTime LastRunTime => ((dynamic)task).LastRunTime;
        public DateTime NextRunTime => ((dynamic)task).NextRunTime;
        public int LastTaskResult => ((dynamic)task).LastTaskResult;
        public void Dispose() => Marshal.FinalReleaseComObject(task);
    }

    [DllImport("advapi32.dll", EntryPoint = "RegEnumValueW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegEnumValue(SafeRegistryHandle key, uint index, StringBuilder name, ref uint nameLength,
        IntPtr reserved, out uint type, IntPtr data, IntPtr dataLength);
}
