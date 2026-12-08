using System.Text;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Smbios;

namespace PcMieru.Core.Hardware;

public static class FakeStaticParts
{
    /// <summary>Same fixture regardless of the host. No native reads when the window runs on sample data.</summary>
    public static StaticPartsSession CreateSession() => new(Firmware, (category, firmware) =>
    {
        var details = category switch
        {
            HardwareCategory.Cpu => Cpu(firmware),
            HardwareCategory.Memory => FirmwareStaticDetails.Memory(firmware),
            HardwareCategory.Board => FirmwareStaticDetails.Board(firmware),
            _ => throw new ArgumentOutOfRangeException(nameof(category)),
        };
        return new StaticPartDetails(Mark(details.Fields), details.Sections.Select(s => s with { Fields = Mark(s.Fields) }).ToArray());
    });

    private static StaticPartField[] Mark(IReadOnlyList<StaticPartField> fields) =>
        fields.Select(f => f with { Value = f.Value with { Source = "fake" } }).ToArray();

    private static StaticPartDetails Cpu(Value<SmbiosTable> firmware)
    {
        var brand = Encoding.ASCII.GetBytes("AMD Ryzen 9 7950X 16-Core Processor".PadRight(48));
        var cpuid = new CpuIdDetails((leaf, _) => leaf switch
        {
            0 => new CpuIdRegisters(7, 0x68747541, 0x444D4163, 0x69746E65),
            1 => new CpuIdRegisters(0xA60F12, Ecx: 0x7EF8320B, Edx: 0x178BFBFF),
            7 => new CpuIdRegisters(0, Ebx: 0xD19F6FBB),
            0x80000000 => new CpuIdRegisters(0x80000004),
            0x80000001 => new CpuIdRegisters(0, Ecx: 0x20),
            >= 0x80000002 and <= 0x80000004 => BrandLeaf((int)(leaf - 0x80000002) * 16),
            _ => null,
        });
        var banks = new[] { new GroupAffinity(0, 0xFFFF), new GroupAffinity(0, 0xFFFF0000) };
        var cores = Enumerable.Range(0, 16).Select(i => new CpuCoreAffinity(0, [new GroupAffinity(0, 3UL << (2 * i))])).ToArray();
        var topology = new CpuTopology(16, 32, 1, 1, 1, 16, new Dictionary<int, int> { [0] = 16 }, [])
        {
            GroupInfos = [new ProcessorGroupInfo(0, 32, 0xFFFFFFFF)],
            CoreAffinities = cores,
            CacheInstances =
            [
                .. cores.Select(c => new CpuCacheInstance(1, 2, 32 * 1024, 64, c.Affinities)),
                .. cores.Select(c => new CpuCacheInstance(1, 1, 32 * 1024, 64, c.Affinities)),
                .. cores.Select(c => new CpuCacheInstance(2, 0, 1024 * 1024, 64, c.Affinities)),
                .. banks.Select(b => new CpuCacheInstance(3, 0, 32 * 1024 * 1024, 64, [b])),
            ],
        };

        return CpuStaticDetails.Build(cpuid, Value.Ok(topology, "fake"), firmware, _ => Value.Ok(true, "fake"),
            () => Value.Ok(0xE6UL, "fake"), name => name is "SSE" or "SSE2" or "AVX" or "AVX2", Value.Ok(4500, "fake"));

        CpuIdRegisters BrandLeaf(int offset) =>
            new(BitConverter.ToUInt32(brand, offset), BitConverter.ToUInt32(brand, offset + 4),
                BitConverter.ToUInt32(brand, offset + 8), BitConverter.ToUInt32(brand, offset + 12));
    }

    private static Value<SmbiosTable> Firmware()
    {
        var bios = new byte[9];
        bios[4] = 1; bios[5] = 2; bios[8] = 3;
        var board = new byte[7];
        board[4] = 1; board[5] = 2; board[6] = 3;
        var cpu = new byte[0x19];
        cpu[4] = 1; cpu[0x12] = 100; cpu[0x14] = 0x44; cpu[0x15] = 0x16; cpu[0x18] = 0x41;
        var array = new byte[0x0F];
        array[5] = 3; array[0x0D] = 4;

        return Value.Ok(SmbiosTable.ParseStructures(
        [
            .. Structure(0, 0, bios, "Fake BIOS Vendor", "F31", "2025-10-01"),
            .. Structure(2, 2, board, "Fake Computer Co.", "FAKE-X670 PRO", "1.xx"),
            .. Structure(4, 4, cpu, "AM5"),
            .. Structure(16, 16, array),
            .. Slot(17, "DIMM_A1", null),
            .. Slot(18, "DIMM_A2", "FK5600-32G-01"),
            .. Slot(19, "DIMM_B1", null),
            .. Slot(20, "DIMM_B2", "FK5600-32G-02"),
        ], 3, 5), "fake");
    }

    private static byte[] Slot(byte handle, string locator, string? part)
    {
        var device = new byte[0x28];
        device[4] = 16;
        device[0x10] = 1;
        if (part is null)
        {
            return Structure(17, handle, device, locator);
        }

        device[0x0C] = 0xFF; device[0x0D] = 0x7F;
        device[0x0E] = 9; device[0x12] = 0x22;
        device[0x15] = 0xE0; device[0x16] = 0x15;
        device[0x17] = 2; device[0x1A] = 3; device[0x1B] = 2;
        device[0x1D] = 0x80;
        device[0x20] = 0xC0; device[0x21] = 0x12;
        device[0x22] = 0x4C; device[0x23] = 0x04;
        device[0x24] = 0xE2; device[0x25] = 0x04;
        device[0x26] = 0x4C; device[0x27] = 0x04;
        return Structure(17, handle, device, locator, "Fake Memory Inc.", part);
    }

    private static byte[] Structure(byte type, byte handle, byte[] bytes, params string[] strings)
    {
        bytes[0] = type;
        bytes[1] = (byte)bytes.Length;
        bytes[2] = handle;
        return [.. bytes, .. Encoding.ASCII.GetBytes(string.Join('\0', strings)), 0, 0];
    }
}
