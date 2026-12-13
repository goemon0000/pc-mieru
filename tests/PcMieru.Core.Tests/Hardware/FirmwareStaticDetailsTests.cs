using System.Buffers.Binary;
using System.Text;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Smbios;
using PcMieru.Core.Tests.Collection;

namespace PcMieru.Core.Tests.Hardware;

public class FirmwareStaticDetailsTests
{
    [Fact]
    public void DDR4_and_DDR5_slots_distinguish_empty_from_installed_with_unknown_capacity()
    {
        var empty = Slot(0x13, 2, 0, 0);
        var unknown = Slot(0x13, 3, 0xFFFF, 0);
        var ddr4 = Slot(0x28, 4, 16384, 0x1A);
        var ddr5 = Slot(0x5C, 5, 0x7FFF, 0x22);
        U16(ddr4, 0x15, 3200);
        U16(ddr4, 0x22, 1200);
        U16(ddr5, 0x15, 0xFFFF);
        U16(ddr5, 0x20, 0xFFFF);
        U16(ddr5, 0x24, 1350);
        U16(ddr5, 0x26, 1100);
        U32(ddr5, 0x1C, 65536);
        U32(ddr5, 0x54, 70000);
        U32(ddr5, 0x58, 68000);
        ddr5[0x1B] = 2;

        var result = FirmwareStaticDetails.Memory(Raw(3, 8, Array(4), empty, unknown, ddr4, ddr5));
        Assert.Equal(4, Field(result.Fields, "declaredMemoryDevices").Data?.Int32);
        Assert.Equal(3, Field(result.Fields, "installedMemoryDevices").Data?.Int32);
        Assert.Equal(false, Field(result.Sections[0].Fields, "memoryOccupied").Data?.Boolean);
        Assert.Equal(0L, Field(result.Sections[0].Fields, "capacityBytes").Data?.Int64);
        Assert.Equal(true, Field(result.Sections[1].Fields, "memoryOccupied").Data?.Boolean);
        Assert.Equal(ValueStatus.Unsupported, Field(result.Sections[1].Fields, "capacityBytes").Status);
        Assert.Null(Field(result.Sections[1].Fields, "capacityBytes").Data);
        var four = result.Sections[2].Fields;
        Assert.Equal("DDR4", Field(four, "type").Data?.Text);
        Assert.Equal(3200, Field(four, "ratedSpeedMtPerSec").Data?.Int32);
        Assert.Equal(ValueStatus.Unsupported, Field(four, "setSpeedMtPerSec").Status);
        Assert.Equal(1200, Field(four, "minStaticMillivolts").Data?.Int32);
        Assert.Equal(ValueStatus.Unsupported, Field(four, "configuredStaticMillivolts").Status);
        var five = result.Sections[3].Fields;
        Assert.Equal("DDR5", Field(five, "type").Data?.Text);
        Assert.Equal("Die", Field(five, "formFactor").Data?.Text);
        Assert.Equal(2, Field(five, "ranks").Data?.Int32);
        Assert.Equal(64L * 1024 * 1024 * 1024, Field(five, "capacityBytes").Data?.Int64);
        Assert.Equal(70000, Field(five, "ratedSpeedMtPerSec").Data?.Int32);
        Assert.Equal(68000, Field(five, "setSpeedMtPerSec").Data?.Int32);
        Assert.Equal(ValueStatus.Unsupported, Field(five, "minStaticMillivolts").Status);
        Assert.Equal(1350, Field(five, "maxStaticMillivolts").Data?.Int32);
        Assert.Equal(1100, Field(five, "configuredStaticMillivolts").Data?.Int32);
        Assert.All(result.Fields.Skip(2), f =>
        {
            Assert.Equal(ValueStatus.Unsupported, f.Value.Status);
            Assert.Null(f.Value.Data);
            Assert.NotEmpty(f.Value.Detail!);
        });
    }

    [Fact]
    public void Matching_total_does_not_hide_a_missing_memory_array()
    {
        var arrayA = Array(1);
        var arrayB = Array(1);
        arrayB[2] = 32;
        var populated = Slot(0x28, 2, 8192, 0x1A);
        var empty = Slot(0x28, 3, 0, 0);
        var incomplete = FirmwareStaticDetails.Memory(Raw(3, 8, arrayA, arrayB, populated, empty));
        Assert.Equal(2, Field(incomplete.Fields, "declaredMemoryDevices").Data?.Int32);
        var installed = Field(incomplete.Fields, "installedMemoryDevices");
        Assert.Equal(ValueStatus.Unsupported, installed.Status);
        Assert.NotEmpty(installed.Detail!);

        empty[4] = 32;
        var complete = FirmwareStaticDetails.Memory(Raw(3, 8, arrayA, arrayB, populated, empty));
        Assert.Equal(1, Field(complete.Fields, "installedMemoryDevices").Data?.Int32);
    }

    [Fact]
    public void Version_length_and_extended_sentinels_are_checked_independently()
    {
        var longSlot = Slot(0x5C, 2, 0x7FFF, 0x1A);
        U16(longSlot, 0x15, 0xFFFF);
        U16(longSlot, 0x20, 4800);
        U16(longSlot, 0x22, 1200);
        U32(longSlot, 0x54, 70000);
        U32(longSlot, 0x58, 89000);
        var v30 = SlotFields(Raw(3, 0, Array(1), longSlot));
        Assert.Equal(ValueStatus.Unsupported, Field(v30, "ratedSpeedMtPerSec").Status);
        Assert.Equal(ValueStatus.Unsupported, Field(v30, "setSpeedMtPerSec").Status);
        var v32 = SlotFields(Raw(3, 2, Array(1), longSlot));
        Assert.Equal(ValueStatus.Unsupported, Field(v32, "ratedSpeedMtPerSec").Status);
        Assert.Equal(4800, Field(v32, "setSpeedMtPerSec").Data?.Int32);
        Assert.Equal(1200, Field(v32, "minStaticMillivolts").Data?.Int32);
        Assert.Equal(ValueStatus.Unsupported, Field(v32, "capacityBytes").Status);
        Assert.Equal(4800, Field(SlotFields(Raw(3, 8, Array(1), longSlot)), "setSpeedMtPerSec").Data?.Int32);

        var shortSlot = Header(17, 2, 0x08);
        var insufficient = FirmwareStaticDetails.Memory(Raw(3, 8, Array(2), shortSlot));
        Assert.Equal(ValueStatus.Unsupported, Field(insufficient.Fields, "installedMemoryDevices").Status);
        var fields = Assert.Single(insufficient.Sections).Fields;
        Assert.Equal(ValueStatus.Unsupported, Field(fields, "capacityBytes").Status);
        Assert.Equal(ValueStatus.Unsupported, Field(fields, "memoryOccupied").Status);
        Assert.Equal(ValueStatus.Unsupported, Field(fields, "minStaticMillivolts").Status);
    }

    [Fact]
    public void Board_and_memory_details_do_not_publish_serial_asset_tags_or_UUIDs()
    {
        var board = Header(2, 2, 9);
        board[4] = 1; board[5] = 2; board[6] = 3; board[7] = 4; board[8] = 5;
        var bios = Header(0, 1, 9);
        bios[4] = 2; bios[5] = 3; bios[8] = 1;
        var system = Header(1, 3, 0x1B);
        system[7] = 1;
        system.AsSpan(8, 16).Fill(0xAA);
        var memory = Slot(0x28, 4, 8192, 0x1A);
        memory[0x10] = 1; memory[0x17] = 2; memory[0x18] = 3; memory[0x19] = 4; memory[0x1A] = 5;

        var fw = Raw(3, 8, Data(bios, "12/01/2026", "To Be Filled By O.E.M.", "F23"),
            Data(board, "ASUS", "Product A", "Default String", "SERIAL-BOARD-007", "ASSET-BOARD-008"),
            Data(system, "SERIAL-SYSTEM-007"),
            Data(memory, "DIMM A", "Module maker", "SERIAL-MEMORY-018", "ASSET-MEMORY-019", "P-32"));
        var boardDetails = FirmwareStaticDetails.Board(fw);
        Assert.Equal("ASUS", Field(boardDetails.Fields, "manufacturer").Data?.Text);
        Assert.Equal(ValueStatus.Unsupported, Field(boardDetails.Fields, "biosVendor").Status);
        Assert.Equal(ValueStatus.Unsupported, Field(boardDetails.Fields, "revision").Status);
        Assert.Equal("F23", Field(boardDetails.Fields, "biosVersion").Data?.Text);
        Assert.Equal("P-32", Field(SlotFields(fw), "partNumber").Data?.Text);
        var values = string.Join(" ", boardDetails.Fields.Concat(SlotFields(fw)).Select(f => f.Value.Data));
        Assert.DoesNotContain("SERIAL-", values, StringComparison.Ordinal);
        Assert.DoesNotContain("ASSET-", values, StringComparison.Ordinal);
        Assert.DoesNotContain("AAAAAAAA", values, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Missing_firmware_distinguishes_an_absent_record_from_a_failed_or_denied_read()
    {
        foreach (var status in new[] { ValueStatus.Denied, ValueStatus.Error, ValueStatus.Unsupported })
        {
            var firmware = Value.Missing<SmbiosTable>(status, "test", "fixture");
            Assert.All(FirmwareStaticDetails.Board(firmware).Fields, f => Assert.Equal(status, f.Value.Status));
            Assert.Equal(status, Field(FirmwareStaticDetails.Memory(firmware).Fields, "installedMemoryDevices").Status);
        }
    }

    [Fact]
    public async Task Session_reads_only_requested_categories_and_old_reads_cannot_fill_the_new_cache()
    {
        var count = 0;
        var requests = new System.Collections.Concurrent.ConcurrentQueue<HardwareCategory>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new StaticPartsSession(() =>
        {
            if (Interlocked.Increment(ref count) == 1)
            {
                entered.SetResult();
                // Keep the synchronous reader in flight until the new generation has filled its cache.
                release.Task.GetAwaiter().GetResult();
            }

            return Raw(3, 8, Array(1));
        }, (category, _) =>
        {
            requests.Enqueue(category);
            return new StaticPartDetails([], []);
        });

        Assert.Equal(0, count);
        using var cancellation = new CancellationTokenSource();
        try
        {
            var old = session.GetAsync(HardwareCategory.Cpu, cancellation.Token);
            await entered.Task.WaitAsync(Pulse.SafetyNet);
            var coalesced = session.GetAsync(HardwareCategory.Cpu);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old.WaitAsync(Pulse.SafetyNet));
            session.Invalidate();
            var current = await session.GetAsync(HardwareCategory.Cpu).WaitAsync(Pulse.SafetyNet);
            Assert.Same(current, await session.GetAsync(HardwareCategory.Cpu).WaitAsync(Pulse.SafetyNet));
            Assert.Equal(2, count);
            release.SetResult();
            Assert.NotSame(current, await coalesced.WaitAsync(Pulse.SafetyNet));
            Assert.Same(current, await session.GetAsync(HardwareCategory.Cpu).WaitAsync(Pulse.SafetyNet));
            Assert.Equal([HardwareCategory.Cpu, HardwareCategory.Cpu], requests.ToArray());
            await session.GetAsync(HardwareCategory.Memory).WaitAsync(Pulse.SafetyNet);
            Assert.Equal([HardwareCategory.Cpu, HardwareCategory.Cpu, HardwareCategory.Memory], requests.ToArray());
            Assert.Equal(2, count);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static IReadOnlyList<StaticPartField> SlotFields(Value<SmbiosTable> fw) =>
        Assert.Single(FirmwareStaticDetails.Memory(fw).Sections).Fields;

    internal static Value<StaticPartData> Field(IReadOnlyList<StaticPartField> fields, string key) => Assert.Single(fields, f => f.Key == key).Value;

    private static Value<SmbiosTable> Raw(byte major, byte minor, params byte[][] structures)
    {
        var raw = new byte[8 + structures.Sum(s => s.Length)];
        raw[1] = major; raw[2] = minor;
        U32(raw, 4, (uint)(raw.Length - 8));
        var at = 8;
        foreach (var structure in structures)
        {
            structure.CopyTo(raw, at);
            at += structure.Length;
        }

        return Value.Ok(Assert.IsType<SmbiosTable>(SmbiosTable.ParseRaw(raw)), "fixture");
    }

    private static byte[] Header(byte type, byte handle, byte length)
    {
        var data = new byte[length + 2];
        data[0] = type; data[1] = length; data[2] = handle;
        return data;
    }

    private static byte[] Array(ushort slots)
    {
        var data = Header(16, 16, 0x0F);
        data[5] = 3;
        U16(data, 0x0D, slots);
        return data;
    }

    private static byte[] Slot(byte length, byte handle, ushort size, byte type)
    {
        var data = Header(17, handle, length);
        data[4] = 16;
        U16(data, 0x0C, size);
        data[0x0E] = 0x10;
        data[0x12] = type;
        return data;
    }

    private static byte[] Data(byte[] header, params string[] strings) =>
        [.. header.AsSpan(0, header[1]), .. Encoding.ASCII.GetBytes(string.Join('\0', strings)), 0, 0];

    private static void U16(byte[] bytes, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), value);
    private static void U32(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
}
