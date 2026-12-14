using System.Text.Json.Nodes;
using PcMieru.Cli.Mcp;
using PcMieru.Core;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Tests;

/// <summary>
/// get_hardware_details through the real reader and the real MCP server. The detail pages carry no serial number of their own (only the
/// whitelisted model fields), so the echo match has to come from the hardware the page is made from. The serials are made up; they are
/// set equal to what the sample data writes as the board product and a memory part number, which is what an OEM copy looks like.
/// </summary>
public class McpHardwareDetailsEchoTests
{
    private static readonly DateTimeOffset Stamp = new(2026, 12, 10, 1, 2, 3, TimeSpan.Zero);

    [Theory]
    [InlineData("board", "FAKE-X670 PRO", "FAKE-X670", "product")]
    [InlineData("memory", "FK5600-32G-01", "FK5600-32G-01", "partNumber")]
    public async Task A_serial_copied_into_a_model_field_is_hidden_in_the_detail_page(string category, string serial, string leaked, string field)
    {
        var reply = await CallAsync(category, serial);

        var json = Data(reply).ToJsonString();
        Assert.DoesNotContain(leaked, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("redacted", json, StringComparison.Ordinal); // "<redacted>" is written with escapes in JSON text
        Assert.Contains(field, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_other_model_fields_and_the_other_modules_stay()
    {
        var board = Data(await CallAsync("board", "FAKE-X670 PRO")).ToJsonString();
        Assert.Contains("Fake Computer Co.", board, StringComparison.Ordinal);
        Assert.Contains("F31", board, StringComparison.Ordinal);

        var memory = Data(await CallAsync("memory", "FK5600-32G-01")).ToJsonString();
        Assert.Contains("FK5600-32G-02", memory, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_matching_serial_the_page_is_unchanged()
    {
        var board = Data(await CallAsync("board", "ZQ7KMXPWRTV")).ToJsonString();
        Assert.Contains("FAKE-X670 PRO", board, StringComparison.Ordinal);
    }

    private static async Task<JsonNode> CallAsync(string category, string serial)
    {
        var reader = new HardwareDetailReader(new SerialProvider(serial), new FakeSensorClient(), new PcMieruOptions { ForceFakes = true });
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("c", "get_hardware_details", $$"""{"category":"{{category}}"}""") + "\n");
        using var sink = new LineSink();
        var always = new SimpleRedactor(new RedactionContext("Alice", "MYHOST", @"C:\Users\Alice"), true);
        var server = new McpServer(services.Insights, services.Redactor, "test", McpRun.EmptyHistory(), TimeSpan.FromSeconds(45),
            historyRedactor: always, hardwareDetails: reader);
        await server.RunAsync(input, sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        return McpRun.Reply(sink.Messages, "c");
    }

    private static JsonNode Data(JsonNode reply)
    {
        var result = reply["result"]!;
        Assert.False((bool)result["isError"]!, result.ToJsonString());
        return result["structuredContent"]!;
    }

    /// <summary>The sample hardware, with <paramref name="serial"/> as the serial number of the board and of the first memory module.</summary>
    private sealed class SerialProvider(string serial) : IHardwareProvider
    {
        public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default)
        {
            var info = FakeHardwareData.Create(Stamp.UtcDateTime);
            var board = info.Board.Data! with { SerialNumber = Value.Ok(serial, "fake") };
            var modules = info.Memory.Data!.Modules.ToArray();
            modules[0] = modules[0] with { SerialNumber = Value.Ok(serial, "fake") };
            return Task.FromResult(info with
            {
                Board = info.Board with { Data = board },
                Memory = info.Memory with { Data = info.Memory.Data with { Modules = modules } },
            });
        }

        public void Invalidate() { }
    }
}
