using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Cli.Mcp;
using PcMieru.Core;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Smbios;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Tests;

/// <summary>
/// get_hardware_details through the real reader and the real MCP server. The detail pages carry no serial number of their own (only the
/// whitelisted model fields), so the echo match takes the serials from the firmware snapshot the page is made from: SMBIOS type 1, 2, 3 and
/// 17, one different serial for each (a source that is dropped leaves its copy visible, and that test turns red). Nothing else is read for it,
/// so a slow or failing hardware provider cannot change the page; and when the serials cannot be had, the text values are hidden whole.
/// The serials are made up.
/// </summary>
public class McpHardwareDetailsEchoTests
{
    private const string SystemSerial = "SYSA7K1QX";
    private const string BoardSerial = "BRDB3M9ZT";
    private const string ChassisSerial = "CHSC5P2WV";
    private const string MemorySerial = "MEMD8R4YU";
    private const string CpuSerial = "CPUE6N2VQ";

    // Each category's page has a model field that holds the copy of one serial, as an OEM that writes the serial into it does.
    [Theory]
    [InlineData("board", "biosVersion", SystemSerial)] // SMBIOS type 1
    [InlineData("board", "product", BoardSerial)] // type 2
    [InlineData("board", "revision", ChassisSerial)] // type 3
    [InlineData("memory", "partNumber", MemorySerial)] // type 17 (the serial of the first module, copied into the part number of the second)
    [InlineData("cpu", "socket", CpuSerial)] // type 4
    public async Task A_serial_copied_into_a_model_field_is_hidden_whichever_structure_it_came_from(string category, string field, string serial)
    {
        var json = Data(await CallAsync(category, Table())).ToJsonString();

        Assert.DoesNotContain(serial, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("redacted", json, StringComparison.Ordinal); // "<redacted>" is written with escapes in JSON text
        Assert.Contains(field, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_other_model_fields_and_the_other_modules_stay()
    {
        var board = Data(await CallAsync("board", Table())).ToJsonString();
        Assert.Contains("Fake Computer Co.", board, StringComparison.Ordinal);
        Assert.Contains("Fake BIOS Vendor", board, StringComparison.Ordinal);
        Assert.Contains("2025-10-01", board, StringComparison.Ordinal);

        var memory = Data(await CallAsync("memory", Table())).ToJsonString();
        Assert.Contains("FK5600-32G-01", memory, StringComparison.Ordinal);
        Assert.Contains("Fake Memory Inc.", memory, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_matching_serial_the_page_is_unchanged()
    {
        var table = Firmware("Fake X670", "F31", "X670 PRO", "rev 1.xx", "FK5600-32G-01", "FK5600-32G-02");
        var board = Data(await CallAsync("board", table)).ToJsonString();
        Assert.Contains("X670 PRO", board, StringComparison.Ordinal);
        Assert.Contains("rev 1.xx", board, StringComparison.Ordinal);
        Assert.Contains("F31", board, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gpu_page_reads_no_firmware()
    {
        // the GPU page does not use the firmware snapshot: a table that cannot be read does not touch it
        var gpu = Data(await CallAsync("gpu", Value.Failed<SmbiosTable>("smbios", "no table"))).ToJsonString();
        Assert.Contains("\"items\"", gpu, StringComparison.Ordinal);
    }

    // A hardware provider that never answers or throws is not asked for the page, so the page comes back the same as with a quick provider:
    // this is the guard against reading anything beside the page for the echo match. It counts the asks instead of timing the page, so no
    // real-time limit decides it (a provider that was asked would never answer, and the 30 s wait in CallAsync would end the test).
    [Theory]
    [InlineData("board", "biosVersion", SystemSerial)]
    [InlineData("memory", "partNumber", MemorySerial)]
    public async Task A_slow_or_failing_hardware_provider_does_not_change_the_time_or_the_shape_of_the_page(string category, string field, string serial)
    {
        var quick = Data(await CallAsync(category, Table(), new QuickProvider())).ToJsonString();
        foreach (var provider in new QuickProvider[] { new SleepingProvider(), new ThrowingProvider(), new AsyncThrowingProvider() })
        {
            var json = Data(await CallAsync(category, Table(), provider)).ToJsonString();

            Assert.Equal(0, provider.Asked);
            Assert.DoesNotContain(serial, json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(field, json, StringComparison.Ordinal);
            Assert.Equal(Shape(quick), Shape(json));
        }
    }

    // The page keeps its time and shape; what cannot be checked is not shown.
    [Theory]
    [InlineData("board", new[] { "Fake Computer Co.", "X670 BRDB3M9ZT", "rev CHSC5P2WV", "F31 SYSA7K1QX", "Fake BIOS Vendor", "2025-10-01" })]
    [InlineData("memory", new[] { "Fake Memory Inc.", "FK5600-32G-01", "FK5600 MEMD8R4YU" })]
    public async Task When_the_serials_cannot_be_had_the_text_values_are_hidden_whole(string category, string[] shown)
    {
        var reply = await CallAsync(category, Table(), serialsOf: _ => throw new InvalidOperationException("cannot read"));
        var json = Data(reply).ToJsonString();

        foreach (var text in shown)
        {
            Assert.DoesNotContain(text, json, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("redacted", json, StringComparison.Ordinal);
        Assert.Contains("\"status\"", json, StringComparison.Ordinal);
        if (category == "memory")
        {
            Assert.Contains("capacityBytes", json, StringComparison.Ordinal); // a number is not text
        }
    }

    [Fact]
    public async Task A_firmware_table_that_cannot_be_read_gives_a_page_with_no_text_and_no_error()
    {
        var json = Data(await CallAsync("board", Value.Failed<SmbiosTable>("smbios", "no table"))).ToJsonString();
        Assert.DoesNotContain("Fake Computer Co.", json, StringComparison.Ordinal);
        Assert.Contains("\"items\"", json, StringComparison.Ordinal);
    }

    // the time of the reading and the device ids (a secret of each reader) are the only things that differ between two reads
    private static string Shape(string json) =>
        System.Text.RegularExpressions.Regex.Replace(json, "\"(takenAtUtc|deviceId)\":\"[^\"]*\"", "\"$1\":\"\"");

    internal static async Task<JsonNode> CallAsync(string category, Value<SmbiosTable> table, IHardwareProvider? provider = null,
        Func<Value<SmbiosTable>, SerialMatcher>? serialsOf = null)
    {
        var reader = new HardwareDetailReader(provider ?? new QuickProvider(), new FakeSensorClient(), new PcMieruOptions { ForceFakes = true },
            () => new StaticPartsSession(() => table), serialsOf);
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("c", "get_hardware_details", $$"""{"category":"{{category}}"}""") + "\n");
        using var sink = new LineSink();
        var always = new SimpleRedactor(new RedactionContext("Alice", "MYHOST", @"C:\Users\Alice"), true);
        var server = new McpServer(services.Insights, services.Redactor, "test", McpRun.EmptyHistory(), TimeSpan.FromSeconds(45),
            historyRedactor: always, hardwareDetails: reader);
        await server.RunAsync(input, sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        return McpRun.Reply(sink.Messages, "c");
    }

    internal static JsonNode Data(JsonNode reply)
    {
        var result = reply["result"]!;
        Assert.False((bool)result["isError"]!, result.ToJsonString());
        return result["structuredContent"]!;
    }

    private static Value<SmbiosTable> Table() =>
        Firmware("Fake Computer Co.", "F31 " + SystemSerial, "X670 " + BoardSerial, "rev " + ChassisSerial, "FK5600-32G-01", "FK5600 " + MemorySerial, "AM5 " + CpuSerial);

    /// <summary>
    /// A made-up SMBIOS table: BIOS (vendor, version), system, board and chassis (each with its own serial), and two memory modules. The
    /// serial of the first module is <see cref="MemorySerial"/>, the others are the constants above whatever the text of the fields says.
    /// </summary>
    internal static Value<SmbiosTable> Firmware(string boardMaker, string biosVersion, string product, string revision, string part1, string part2, string socket = "AM5",
        string systemSerial = SystemSerial, string boardSerial = BoardSerial, string memorySerial = MemorySerial)
    {
        var bios = new byte[9];
        bios[4] = 1; bios[5] = 2; bios[8] = 3;
        var system = new byte[8];
        system[4] = 1; system[5] = 2; system[7] = 3;
        var board = new byte[8];
        board[4] = 1; board[5] = 2; board[6] = 3; board[7] = 4;
        var chassis = new byte[9];
        chassis[4] = 1; chassis[5] = 3; chassis[7] = 2;
        var cpu = new byte[0x30];
        cpu[4] = 1; cpu[0x18] = 0x41; cpu[0x20] = 2;
        var array = new byte[0x0F];
        array[5] = 3; array[0x0D] = 2;

        return Value.Ok(SmbiosTable.ParseStructures(
        [
            .. Structure(0, 0, bios, "Fake BIOS Vendor", biosVersion, "2025-10-01"),
            .. Structure(1, 1, system, "Fake Computer Co.", "Fake System", systemSerial),
            .. Structure(2, 2, board, boardMaker, product, revision, boardSerial),
            .. Structure(3, 3, chassis, "Fake Computer Co.", ChassisSerial),
            .. Structure(4, 4, cpu, socket, CpuSerial),
            .. Structure(16, 16, array),
            .. Slot(18, "DIMM_A1", part1, memorySerial),
            .. Slot(19, "DIMM_A2", part2, "ZQ1X2Y3Z4"),
        ], 3, 5), "fake");
    }

    private static byte[] Slot(byte handle, string locator, string part, string serial)
    {
        var device = new byte[0x28];
        device[4] = 16;
        device[0x10] = 1;
        device[0x0C] = 0xFF; device[0x0D] = 0x7F;
        device[0x0E] = 9; device[0x12] = 0x22;
        device[0x15] = 0xE0; device[0x16] = 0x15;
        device[0x17] = 2; device[0x1A] = 3; device[0x18] = 4; device[0x1B] = 2;
        device[0x1D] = 0x80;
        device[0x20] = 0xC0; device[0x21] = 0x12;
        device[0x22] = 0x4C; device[0x23] = 0x04;
        device[0x24] = 0xE2; device[0x25] = 0x04;
        device[0x26] = 0x4C; device[0x27] = 0x04;
        return Structure(17, handle, device, locator, "Fake Memory Inc.", part, serial);
    }

    private static byte[] Structure(byte type, byte handle, byte[] bytes, params string[] strings)
    {
        bytes[0] = type;
        bytes[1] = (byte)bytes.Length;
        bytes[2] = handle;
        return [.. bytes, .. Encoding.ASCII.GetBytes(string.Join('\0', strings)), 0, 0];
    }

    private class QuickProvider : IHardwareProvider
    {
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);

        public virtual Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _asked);
            return Task.FromResult(FakeHardwareData.Create(new DateTime(2026, 12, 10, 1, 2, 3, DateTimeKind.Utc)));
        }

        public void Invalidate() { }
    }

    /// <summary>A collector that is stuck in a native call: it never answers, and no thread is held while it does not.</summary>
    private sealed class SleepingProvider : QuickProvider
    {
        public override Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default)
        {
            base.GetAsync(category, ct);
            return new TaskCompletionSource<HardwareInfo>().Task;
        }
    }

    private sealed class ThrowingProvider : QuickProvider
    {
        public override Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default)
        {
            base.GetAsync(category, ct);
            throw new InvalidOperationException("the collector failed");
        }
    }

    private sealed class AsyncThrowingProvider : QuickProvider
    {
        public override Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default)
        {
            base.GetAsync(category, ct);
            return Task.FromException<HardwareInfo>(new InvalidOperationException("the collector failed"));
        }
    }
}
