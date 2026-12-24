using System.Globalization;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;

namespace PcMieru.Core.Resale;

/// <summary>Copies only the fields of pcm-condition/1. Raw hardware is never serialized.</summary>
public sealed class ConditionBuilder
{
    private readonly SerialMatcher _serials;

    private ConditionBuilder(HardwareInfo hardware) => _serials = SerialMatcher.FromSerials(Serials(hardware));

    /// <param name="owner">The names that must not reach the document. The user and the PC that run this when it is left out.</param>
    public static ConditionDocument Build(HardwareInfo hardware, IReadOnlyList<DriveHealth> health,
        IReadOnlyList<ConditionCheck> checks, string appVersion, RedactionContext? owner = null) =>
        new ConditionPrivacy(owner ?? RedactionContext.FromEnvironment())
            .Clean(new ConditionBuilder(hardware).BuildDocument(hardware, health, checks, appVersion));

    private ConditionDocument BuildDocument(HardwareInfo hardware, IReadOnlyList<DriveHealth> health,
        IReadOnlyList<ConditionCheck> checks, string appVersion)
    {
        var storage = Project(hardware.Storage, disks => disks.Where(IsInternal).Select((disk, index) =>
            new ConditionStorage(index, Text(disk.Model), Text(disk.Firmware),
                disk.Bus.IsOk ? Map(disk.Bus, Bus) : new(ValueStatus.Ok, "other", Source(disk.Bus.Source)),
                Map(disk.Details?.MediaType ?? default, MediaType), Copy(disk.CapacityBytes),
                Drive(disk, health))).Concat(PooledDrives(disks)).ToArray());

        return new(ConditionDocument.FormatId, new("PCMieru", appVersion, "windows"),
            hardware.CollectedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), true,
            new(Text(Leaf(hardware.Board, b => b.Details?.System.Manufacturer ?? default)),
                Text(Leaf(hardware.Board, b => b.Details?.System.Product ?? default)),
                Map(Leaf(hardware.Board, b => b.Details?.Chassis.Type ?? default), Chassis),
                Text(Leaf(hardware.Board, b => b.Manufacturer)), Text(Leaf(hardware.Board, b => b.Product)),
                Text(Leaf(hardware.Board, b => b.BiosVersion)), BiosDate(Leaf(hardware.Board, b => b.BiosDate)),
                Copy(Leaf(hardware.Board, b => b.SecureBoot)), Text(Leaf(hardware.Board, b => b.TpmVersion))),
            new(Text(Leaf(hardware.Cpu, c => c.Name)), Copy(Leaf(hardware.Cpu, c => c.PhysicalCores)),
                Copy(Leaf(hardware.Cpu, c => c.LogicalProcessors)), Copy(Leaf(hardware.Cpu, c => c.Details?.MaxClockMhz ?? default))),
            new(Copy(Leaf(hardware.Memory, m => m.TotalBytes)), Copy(Leaf(hardware.Memory, m => m.SlotsTotal)), Modules(hardware.Memory)),
            Project(hardware.Gpus, gpus => gpus.Select(gpu => new ConditionGpu(Text(gpu.Name), Text(gpu.Vendor),
                PciId(gpu.PciId), Copy(gpu.DedicatedBytes))).ToArray()),
            storage, Battery(hardware.Battery),
            Project(hardware.Displays, displays => displays.Select(Display).ToArray()),
            Project(hardware.Network, adapters => adapters.Where(a => !(a.Kind.IsOk && a.Kind.Data is NetworkKind.Virtual or NetworkKind.Loopback))
                .Select(a => new ConditionNetwork(a.Kind.IsOk && a.Kind.Data is NetworkKind.Ethernet or NetworkKind.Wifi
                        ? Map(a.Kind, k => k == NetworkKind.Wifi ? "wifi" : "ethernet") : Missing<string>(a.Kind.Status, a.Kind.Source),
                    Copy(a.LinkSpeedBitsPerSec), Text(a.Details?.WifiStandard ?? default))).ToArray()),
            Thermal(storage),
            new(Text(Leaf(hardware.Os, o => o.Name)), Text(Leaf(hardware.Os, o => o.Details?.Edition ?? default)),
                Text(Leaf(hardware.Os, o => o.Details?.DisplayVersion ?? default))),
            checks.ToArray());
    }

    private static IEnumerable<string> Serials(HardwareInfo hardware)
    {
        var values = new List<Value<string>>();
        if (hardware.Board.TryGet(out var board))
        {
            values.Add(board.SerialNumber);
            if (board.Details is { } details)
            {
                values.Add(details.System.SerialNumber);
                values.Add(details.Chassis.SerialNumber);
            }
        }

        if (hardware.Memory.TryGet(out var memory))
        {
            values.AddRange(memory.Modules.Select(m => m.SerialNumber));
        }

        if (hardware.Storage.TryGet(out var storage))
        {
            values.AddRange(storage.Select(d => d.SerialNumber));
        }

        if (hardware.Displays.TryGet(out var displays))
        {
            values.AddRange(displays.Select(d => d.Details?.SerialNumber ?? default));
        }

        return values.Where(v => v.IsOk && v.Data is not null).Select(v => v.Data!);
    }

    private ConditionValue<string> Text(Value<string> input)
    {
        if (!input.TryGet(out var text))
        {
            return Missing<string>(input.Status, input.Source);
        }

        // A serial echo makes this measurement unsuitable for sharing.
        if (!ConditionImporter.SafeText(text) || _serials.IsWholeValue(text) || _serials.Apply(text, "") != text)
        {
            return Missing<string>(ValueStatus.Error, input.Source);
        }

        return new(ValueStatus.Ok, text, Source(input.Source));
    }

    private static Value<T> Leaf<TParent, T>(Value<TParent> parent, Func<TParent, Value<T>> get) =>
        parent.TryGet(out var data) ? get(data) : new(default, parent.Status, parent.Source);

    internal static ConditionValue<T> Missing<T>(ValueStatus status = ValueStatus.NotCollected, string? source = null) =>
        new(status == ValueStatus.Ok ? ValueStatus.Error : status, default, Source(source));

    private static string Source(string? input)
    {
        // Existing sources include API names, parameters and prose. Only the collector's fixed prefix belongs here.
        var prefix = input?.Split(':', ' ')[0].ToLowerInvariant();
        return prefix is "smbios" or "cpuid" or "winapi" or "dxgi" or "edid" or "displayconfig" or "ioctl" or
            "iphlpapi" or "wlanapi" or "kernel32" or "battery-ioctl" or "ntdll" or "registry" or "wmi" or
            "composite" or "nvme" or "ata" or "os" or "storage" or "battery" or "uefi" or "tpm" or "fake" or "none"
            ? prefix : "none";
    }

    // A GPU that is not on PCI (Windows on Arm) reports an ACPI vendor id, which has no vvvv:dddd form.
    private static ConditionValue<string> PciId(Value<string> value) =>
        value.IsOk && !ConditionImporter.IsPciId(value.Data!) ? Missing<string>(ValueStatus.Unsupported, value.Source) : Copy(value);

    private static ConditionValue<T> Copy<T>(Value<T> value) => Map(value, static v => v);

    private static ConditionValue<TOut> Map<T, TOut>(Value<T> value, Func<T, TOut> map)
    {
        if (!value.TryGet(out var data))
        {
            return Missing<TOut>(value.Status, value.Source);
        }

        var result = map(data);
        if (result is null || result is long l && (l < 0 || l >= 1L << 53) ||
            result is int i && i < 0 || result is double d && !double.IsFinite(d))
        {
            return Missing<TOut>(ValueStatus.Error, value.Source);
        }

        return new(ValueStatus.Ok, result, Source(value.Source));
    }

    private static ConditionValue<TOut[]> Project<T, TOut>(Value<T> value, Func<T, TOut[]> map)
    {
        var result = Map(value, map);
        return result.Data is { Length: > 64 } ? Missing<TOut[]>(ValueStatus.Error, result.Source) : result;
    }

    private ConditionValue<ConditionMemoryModule[]> Modules(Value<MemoryHardware> memory)
    {
        if (!memory.TryGet(out var data))
        {
            return Missing<ConditionMemoryModule[]>(memory.Status, memory.Source);
        }

        if (data.Modules.Count == 0 && (!data.SlotsUsed.IsOk || data.SlotsUsed.Data != 0))
        {
            return Missing<ConditionMemoryModule[]>(data.SlotsUsed.Status, data.SlotsUsed.Source);
        }

        return Project(memory, m => m.Modules.Where(module => !module.CapacityBytes.IsOk || module.CapacityBytes.Data != 0)
            .Select(module => new ConditionMemoryModule(Text(module.Slot),
            Copy(module.CapacityBytes), MemoryKind(module.Type), Copy(module.SpeedMtPerSec), Text(module.Manufacturer), Text(module.PartNumber))).ToArray());
    }

    // Unknown is a firmware that does not say. "other" would claim a type outside the list.
    private static ConditionValue<string> MemoryKind(Value<MemoryType> value) =>
        value is { IsOk: true, Data: MemoryType.Unknown } ? Missing<string>(ValueStatus.Unsupported, value.Source) : Map(value, type => type switch
        {
            MemoryType.Ddr3 => "ddr3", MemoryType.Ddr4 => "ddr4", MemoryType.Ddr5 => "ddr5",
            MemoryType.Lpddr4 => "lpddr4", MemoryType.Lpddr5 => "lpddr5", _ => "other"
        });

    /// <summary>Windows normally hides the drives of a Storage Spaces pool and shows the virtual disks made from them. How many drives there are
    /// is not known, so one row without values says that something was not measured.</summary>
    private static IEnumerable<ConditionStorage> PooledDrives(IReadOnlyList<StorageDevice> disks) =>
        disks.Where(d => d.Bus is { IsOk: true, Data: StorageBus.Spaces }).Take(1).Select(d => new ConditionStorage(disks.Count(IsInternal),
            Missing<string>(), Missing<string>(), new(ValueStatus.Ok, "other", Source(d.Bus.Source)), Missing<string>(), Missing<long>(),
            Missing<ConditionHealth>()));

    private static bool IsInternal(StorageDevice disk) =>
        !(disk.Bus.IsOk && disk.Bus.Data is StorageBus.Usb or StorageBus.Virtual or StorageBus.Iscsi or StorageBus.Spaces)
        && disk.Details?.Removable is not { IsOk: true, Data: true };

    private static string Bus(StorageBus bus) => bus switch
    {
        StorageBus.Nvme => "nvme", StorageBus.Sata => "sata", StorageBus.Raid => "raid", _ => "other"
    };

    private static string MediaType(string type) => type.ToUpperInvariant() switch
    {
        "SSD" => "ssd", "HDD" => "hdd", "EMMC" => "emmc", _ => "other"
    };

    private static string Chassis(string type) => type switch
    {
        "Portable" or "Laptop" or "Notebook" or "Sub notebook" or "Convertible" or "Detachable" => "notebook",
        "Desktop" or "Low profile desktop" or "Pizza box" or "Mini tower" or "Tower" or "Space-saving" => "desktop",
        "All in one" => "allInOne", "Tablet" => "tablet", "Mini PC" or "Stick PC" => "mini",
        "Main server chassis" or "Rack mount" => "server", _ => "other"
    };

    private ConditionValue<string> BiosDate(Value<string> input)
    {
        var text = Text(input);
        if (!text.IsOk)
        {
            return text;
        }

        return DateOnly.TryParseExact(text.Data, ["yyyy-MM-dd", "MM/dd/yyyy", "M/d/yyyy", "MM/dd/yy"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? text with { Data = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }
            : Missing<string>(ValueStatus.Error, text.Source);
    }

    private static ConditionValue<ConditionHealth> Drive(StorageDevice disk, IReadOnlyList<DriveHealth> health)
    {
        var matches = health.Where(h => h.PhysicalDriveNumber == disk.PhysicalDriveNumber &&
            disk.Model.TryGet(out var model) && h.Model.Equals(model, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1)
        {
            return Missing<ConditionHealth>();
        }

        return Map(matches[0].Health, h =>
        {
            var nvme = h.Kind == StorageHealthKind.Nvme;
            var source = nvme ? "nvme" : "ata";
            ConditionValue<U128> Attribute(int id)
            {
                var attributes = h.Attributes.Where(a => a.Id == id).ToArray();
                return !nvme && attributes.Length == 1
                    ? new(ValueStatus.Ok, attributes[0].Raw, source) : Missing<U128>(ValueStatus.Unsupported, source);
            }

            return new ConditionHealth(source, Bounded(h.TemperatureC, -60, 200),
                Copy(h.PowerOnHours), Copy(h.PowerCycles),
                // ATA 192 counts every retract of the heads on many disks, also at a normal shutdown. Only NVMe defines this number.
                nvme ? Copy(h.UnsafeShutdowns) : Missing<U128>(ValueStatus.Unsupported, source), Copy(h.DataWrittenBytes), Copy(h.DataReadBytes),
                Bounded(h.PercentageUsed, 0, double.MaxValue), Bounded(h.AvailableSparePercent, 0, 100),
                Bounded(h.AvailableSpareThresholdPercent, 0, 100), h.CriticalWarning.Data > 255
                    ? Missing<int>(ValueStatus.Error, h.CriticalWarning.Source) : Copy(h.CriticalWarning),
                Copy(h.MediaErrors), Missing<bool>(ValueStatus.Unsupported, source),
                Attribute(5), Attribute(197), Attribute(198), Attribute(199));
        });
    }

    internal static ConditionValue<double> Bounded(Value<double> input, double min, double max) =>
        input.IsOk && (input.Data < min || input.Data > max) ? Missing<double>(ValueStatus.Error, input.Source) : Copy(input);

    private ConditionValue<ConditionBattery> Battery(Value<BatteryHardware> input)
    {
        // "No battery" is written only when the PC said so. A UPS that Windows lists as a battery is not one either, and its figures are left out.
        if (input.Status == ValueStatus.Unsupported && input.Detail is "no battery in this PC" or "no battery (desktop)"
            || input.TryGet(out var seen) && seen.Details?.SystemBattery is { IsOk: true, Data: false })
        {
            var source = Source(input.Source);
            return new(ValueStatus.Ok, new(new(ValueStatus.Ok, false, source), Missing<long>(ValueStatus.Unsupported, source),
                Missing<long>(ValueStatus.Unsupported, source), Missing<int>(ValueStatus.Unsupported, source),
                Missing<string>(ValueStatus.Unsupported, source)), source);
        }

        return Map(input, b => new ConditionBattery(b.Details?.SystemBattery is { IsOk: true, Data: true }
                ? new(ValueStatus.Ok, true, Source(input.Source)) : Missing<bool>(ValueStatus.Unsupported, input.Source),
            Copy(b.DesignCapacityMilliwattHours), Copy(b.FullChargeCapacityMilliwattHours), Copy(b.CycleCount),
            Text(b.Details?.Chemistry ?? default)));
    }

    private static ConditionDisplay Display(DisplayDevice display)
    {
        var resolution = display.CurrentResolution.IsOk ? display.CurrentResolution : display.PreferredResolution;
        var width = Missing<int>(resolution.Status, resolution.Source);
        var height = width;
        if (resolution.TryGet(out var text))
        {
            var pieces = text.Split(['x', '×'], StringSplitOptions.TrimEntries);
            if (pieces.Length == 2 && int.TryParse(pieces[0], NumberStyles.None, CultureInfo.InvariantCulture, out var w)
                && int.TryParse(pieces[1], NumberStyles.None, CultureInfo.InvariantCulture, out var h) && w > 0 && h > 0)
            {
                width = new(ValueStatus.Ok, w, Source(resolution.Source));
                height = new(ValueStatus.Ok, h, Source(resolution.Source));
            }
        }

        return new(width, height, Bounded(display.Details?.DiagonalInches ?? default, 0, double.MaxValue),
            display.Connection.Data == DisplayConnection.Unknown ? Missing<bool>(display.Connection.Status, display.Connection.Source)
                : Map(display.Connection, c => c == DisplayConnection.Internal));
    }

    private static ConditionValue<ConditionThermal[]> Thermal(ConditionValue<ConditionStorage[]> storage)
    {
        if (!storage.IsOk || storage.Data is null || storage.Data.Length == 0)
        {
            return Missing<ConditionThermal[]>();
        }

        return new(ValueStatus.Ok, storage.Data.Select(d => new ConditionThermal("storage", d.Index,
            d.Health.IsOk ? d.Health.Data!.TemperatureC : Missing<double>(d.Health.Status, d.Health.Source))).ToArray(), storage.Source);
    }
}
