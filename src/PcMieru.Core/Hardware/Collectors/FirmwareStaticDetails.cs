using System.Globalization;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Smbios;
using static PcMieru.Core.Hardware.Model.StaticPartField;

namespace PcMieru.Core.Hardware.Collectors;

internal static class FirmwareStaticDetails
{
    private const string Array = "smbios:type16";
    private const string Device = "smbios:type17";
    internal const string SpdUnavailable = "SMBIOS does not expose SPD data. Reading SPD over SMBus requires a driver.";
    internal const string ActiveTimingsUnavailable = "SMBIOS and Windows WMI do not expose active memory timings. A platform-specific reader is required.";
    internal const string ActiveProfileUnavailable = "SMBIOS and Windows WMI do not report which memory profile is selected. Speed and voltage alone cannot identify it.";

    internal static StaticPartDetails Memory(Value<SmbiosTable> firmware)
    {
        var table = firmware.Data;
        var arrays = table?.OfType(16).Where(a => a.U8(0x05) is null or 0x03).ToArray() ?? [];
        var otherArrays = table?.OfType(16).Where(a => a.U8(0x05) is { } use and not 0x03)
            .Select(a => a.Handle).ToHashSet() ?? [];
        var systemDevices = table?.OfType(17)
            .Where(d => !otherArrays.Contains(d.U16(0x04) ?? -1))
            .ToArray() ?? [];
        var devices = systemDevices.Where(d => d.U8(0x12) != 0x1F).ToArray();
        var declared = arrays.Length > 0 && arrays.All(a => a.U16(0x0D) is > 0)
            ? (int?)arrays.Sum(a => a.U16(0x0D)!.Value) : null;
        var devicesByArray = systemDevices.ToLookup(d => d.U16(0x04) ?? -1);
        var arrayHandles = arrays.Select(a => (int)a.Handle).ToHashSet();
        var arraysMatch = declared is not null && arrayHandles.Count == arrays.Length
            && devicesByArray.All(group => arrayHandles.Contains(group.Key))
            && arrays.All(a => devicesByArray[a.Handle].Count() == a.U16(0x0D))
            && systemDevices.Select(d => d.Handle).Distinct().Count() == systemDevices.Length;
        var sizes = devices.Select(d => d.U16(0x0C)).ToArray();
        var installed = arraysMatch && sizes.Length > 0 && sizes.All(s => s is not null)
            ? Value.Ok(sizes.Count(s => s != 0), Device)
            : Missing<int>(firmware, Device, arraysMatch
                ? "SMBIOS does not enumerate the occupancy of every memory device"
                : "SMBIOS Type 17 records do not match the Type 16 counts by array");
        var fields = new List<StaticPartField>
        {
            From("declaredMemoryDevices", declared is { } n ? Value.Ok(n, Array)
                : Missing<int>(firmware, Array, "no memory device count in SMBIOS Type 16")),
            From("installedMemoryDevices", installed),
            From("spdTimings", Value.Unsupported<string>(Device, SpdUnavailable)),
            From("xmpProfiles", Value.Unsupported<string>(Device, SpdUnavailable)),
            From("expoProfiles", Value.Unsupported<string>(Device, SpdUnavailable)),
            From("activeTimings", Value.Unsupported<string>(Device, ActiveTimingsUnavailable)),
            From("activeMemoryProfile", Value.Unsupported<string>(Device, ActiveProfileUnavailable)),
        };
        var sections = new List<StaticPartSection>();
        if (devices.Length == 0)
        {
            sections.Add(new("slots", "memorySlots",
                [From("slot", Missing<string>(firmware, Device, "no SMBIOS Type 17 memory devices"))]));
        }

        var names = MemoryCollector.SlotNames(devices);
        for (var i = 0; i < devices.Length; i++)
        {
            var d = devices[i];
            var empty = sizes[i] == 0;
            var size = sizes[i] == 0x7FFF
                && (!AtLeast(table!, 2, 7) || d.U32(0x1C) is not (>= 0x7FFF and <= 0x7FFFFFFF))
                ? null : MemoryCollector.InstalledBytes(d);
            var type = MemoryCollector.Type(d);
            var typeValue = type.IsOk && type.Data != MemoryType.Unknown
                ? new Value<string>(type.Data == MemoryType.Other && d.U8(0x12) is { } code
                    ? "0x" + code.ToString("X2", CultureInfo.InvariantCulture)
                    : type.Data.ToString().ToUpperInvariant(), ValueStatus.Ok, Device, type.Detail)
                : Value.Unsupported<string>(Device, "not reported");
            List<StaticPartField> slot =
            [
                From("slot", Probe.FirmwareText(Device, d.Str(0x10))),
                From("bankLocator", Probe.FirmwareText(Device, d.Str(0x11))),
                From("memoryOccupied", sizes[i] is null ? Value.Unsupported<bool>(Device, "SMBIOS does not report slot occupancy")
                    : Value.Ok(!empty, Device)),
                From("capacityBytes", size is { } b ? Value.Ok(b, Device)
                    : Value.Unsupported<long>(Device, "SMBIOS does not report memory capacity")),
                From("type", Module(typeValue)),
                From("formFactor", Module(Probe.Text(Device, d.U8(0x0E) is { } form and > 2 ? MemoryCollector.FormFactor(form) : null))),
                From("ranks", Module(Number(AtLeast(table!, 2, 6) && d.U8(0x1B) is { } ranks ? ranks & 0xF : null))),
                From("manufacturer", Module(Probe.FirmwareText(Device, d.Str(0x17)))),
                From("partNumber", Module(Probe.FirmwareText(Device, d.Str(0x1A)))),
                From("ratedSpeedMtPerSec", Module(Speed(table!, d, 0x15, 0x54))),
                From("setSpeedMtPerSec", Module(Speed(table!, d, 0x20, 0x58))),
                From("minStaticMillivolts", Module(Voltage(0x22))),
                From("maxStaticMillivolts", Module(Voltage(0x24))),
                From("configuredStaticMillivolts", Module(Voltage(0x26))),
            ];

            // Titles may include a bank prefix to disambiguate identical firmware locators.
            var title = Probe.IsPlaceholder(d.Str(0x10) ?? "Unknown") ? $"Slot #{i + 1}" : names[i];
            sections.Add(new("slot." + d.Handle.ToString("X4", CultureInfo.InvariantCulture) + "." + i, title, slot, LocalizeTitle: false));

            Value<T> Module<T>(Value<T> value) => empty ? Value.Unsupported<T>(Device, "slot is empty") : value;
            Value<int> Voltage(int offset) => Number(AtLeast(table!, 2, 8) ? d.U16(offset) : null);
        }

        return new(fields, sections);
    }

    internal static StaticPartDetails Board(Value<SmbiosTable> firmware)
    {
        var board = firmware.Data?.First(2);
        var bios = firmware.Data?.First(0);
        return new(
        [
            Text("manufacturer", board, "smbios:type2", 0x04),
            Text("product", board, "smbios:type2", 0x05),
            Text("revision", board, "smbios:type2", 0x06),
            Text("biosVendor", bios, "smbios:type0", 0x04),
            Text("biosVersion", bios, "smbios:type0", 0x05),
            Text("biosDate", bios, "smbios:type0", 0x08),
        ], []);

        StaticPartField Text(string key, SmbiosStructure? structure, string source, int offset) =>
            From(key, structure is null ? Missing<string>(firmware, source, "structure not present in SMBIOS")
                : Probe.FirmwareText(source, structure.Str(offset)));
    }

    private static Value<int> Speed(SmbiosTable table, SmbiosStructure device, int offset, int extended)
    {
        if (!AtLeast(table, 3, 1))
        {
            return Value.Unsupported<int>(Device, "this SMBIOS version does not define speeds in MT/s");
        }

        var speed = device.U16(offset);
        if (speed != 0xFFFF)
        {
            return Number(speed);
        }

        return AtLeast(table, 3, 3) && device.U32(extended) is { } mt and >= 0xFFFF and <= 0x7FFFFFFF
            ? Value.Ok((int)mt, Device) : Value.Unsupported<int>(Device, "extended memory speed was not reported");
    }

    private static bool AtLeast(SmbiosTable table, int major, int minor) =>
        table.Major > major || (table.Major == major && table.Minor >= minor);

    private static Value<int> Number(int? n) =>
        n is > 0 ? Value.Ok(n.Value, Device) : Value.Unsupported<int>(Device, "not reported");

    private static Value<T> Missing<T>(Value<SmbiosTable> firmware, string source, string reason) =>
        firmware.IsOk ? Value.Unsupported<T>(source, reason) : Value.Missing<T>(firmware.Status, source, firmware.Detail);
}
