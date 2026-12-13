using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Cli.Mcp;
using PcMieru.Core;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Reporting;
using PcMieru.Party.View;

namespace PcMieru.Cli.Tests;

public class McpHardwareDetailsTests
{
    private const string Tool = "get_hardware_details";
    private static readonly DateTimeOffset Stamp = new(2026, 12, 10, 1, 2, 3, TimeSpan.Zero);

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"category":null}""")]
    [InlineData("""{"category":true}""")]
    [InlineData("""{"category":"all"}""")]
    [InlineData("""{"category":"CPU"}""")]
    [InlineData("""{"category":"gpu","view":"other"}""")]
    [InlineData("""{"category":"gpu","view":1}""")]
    [InlineData("""{"category":"gpu","view":null}""")]
    [InlineData("""{"category":"memory","view":"live"}""")]
    [InlineData("""{"category":"board","view":"live"}""")]
    [InlineData("""{"category":"cpu","offset":-1}""")]
    [InlineData("""{"category":"cpu","offset":4097}""")]
    [InlineData("""{"category":"cpu","offset":1.5}""")]
    [InlineData("""{"category":"cpu","limit":0}""")]
    [InlineData("""{"category":"cpu","limit":33}""")]
    [InlineData("""{"category":"cpu","limit":"8"}""")]
    [InlineData("""{"category":"cpu","limit":null}""")]
    [InlineData("""{"category":"cpu","deviceId":false}""")]
    [InlineData("""{"category":"cpu","deviceId":""}""")]
    [InlineData("""{"category":"cpu","deviceId":"\u3042"}""")]
    [InlineData("""{"category":"cpu","deviceId":"abc","offset":0}""")]
    [InlineData("""{"category":"cpu","deviceId":"abc","limit":8}""")]
    [InlineData("""{"category":"gpu","confirmed":true}""")]
    [InlineData("""{"category":"gpu","redact":false}""")]
    public async Task Invalid_arguments_do_not_reach_the_reader(string arguments)
    {
        var reader = new Reader((_, _) => throw new InvalidOperationException("invalid arguments reached the reader"));
        var result = (await CallAsync(arguments, reader))["result"]!;
        Assert.True((bool)result["isError"]!);
        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task Defaults_bounds_and_schema_are_fixed()
    {
        var reader = new Reader((_, _) => Task.FromResult(EmptyPage()));
        await CallAsync("""{"category":"cpu"}""", reader);
        Assert.Equal(new HardwareDetailQuery(HardwareCategory.Cpu, HardwareDetailView.Static, null, 0, 8), reader.LastQuery);
        await CallAsync("""{"category":"gpu","view":"live","offset":4096,"limit":32}""", reader);
        Assert.Equal(new HardwareDetailQuery(HardwareCategory.Gpu, HardwareDetailView.Live, null, 4096, 32), reader.LastQuery);
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Request("tools", "tools/list"));
        var tool = McpRun.Reply(messages, "tools")["result"]!["tools"]!.AsArray().Single(t => (string?)t!["name"] == Tool)!;
        Assert.True((bool)tool["annotations"]!["readOnlyHint"]!);
        var expectedSchema = JsonNode.Parse("""
            {
              "type":"object",
              "properties":{
                "category":{"type":"string","enum":["cpu","memory","board","gpu"],"description":"Required hardware category."},
                "view":{"type":"string","enum":["static","live"],"default":"static","description":"Static data (default) or one live CPU or GPU observation."},
                "deviceId":{"type":"string","minLength":1,"maxLength":64,"pattern":"^[!-~]+$","description":"Device ID from this connection. Omit for a paged list."},
                "offset":{"type":"integer","minimum":0,"maximum":4096,"default":0,"description":"First index in the paged list. Default 0; omit with deviceId."},
                "limit":{"type":"integer","minimum":1,"maximum":32,"default":8,"description":"Maximum devices per page. Default 8; omit with deviceId."}
              },
              "required":["category"],
              "additionalProperties":false,
              "allOf":[
                {"if":{"required":["view"],"properties":{"view":{"const":"live"}}},"then":{"properties":{"category":{"enum":["cpu","gpu"]}}}},
                {"if":{"required":["deviceId"]},"then":{"not":{"anyOf":[{"required":["offset"]},{"required":["limit"]}]}}}
              ]
            }
            """);
        Assert.True(JsonNode.DeepEquals(expectedSchema, tool["inputSchema"]), tool["inputSchema"]!.ToJsonString());
    }

    [Fact]
    public async Task One_session_pages_slots_and_resolves_its_own_ids_only()
    {
        using var services = McpRun.Services();
        using var input = new LiveInput();
        using var sink = new LineSink();
        var run = new McpServer(services.Insights, services.Redactor, "test", McpRun.EmptyHistory(), new NoPartyView(), services.OpenHardwareDetails())
            .RunAsync(input, sink, CancellationToken.None);
        input.Send(McpRun.Initialize);
        input.Send(McpRun.Call("first", Tool, """{"category":"memory","limit":2}"""));
        await sink.WaitForLinesAsync(2);
        var first = Data(McpRun.Reply(sink.Messages, "first"));
        var firstId = (string)first["items"]![0]!["deviceId"]!;
        Assert.Matches("^[0-9A-F]{64}$", firstId);
        Assert.Equal(2, (int)first["nextOffset"]!);
        Assert.Equal("ok", (string?)first["itemsState"]);
        var empty = first["items"]![0]!["fields"]!;
        Assert.False((bool)empty["memoryOccupied"]!["reading"]!["value"]!);
        Assert.Equal(0L, (long)empty["capacityBytes"]!["reading"]!["value"]!);
        Assert.Null(empty["spdTimings"]!["reading"]!["value"]);
        Assert.Equal("unsupported", (string?)empty["spdTimings"]!["reading"]!["status"]);
        foreach (var key in new[] { "spdTimings", "xmpProfiles", "expoProfiles", "activeTimings", "activeMemoryProfile" })
        {
            var reading = empty[key]!["reading"]!;
            Assert.Equal("unsupported", (string?)reading["status"]);
            Assert.Null(reading["value"]);
            var detail = (string)reading["detail"]!;
            Assert.Contains(key.StartsWith("active", StringComparison.Ordinal) ? "Windows WMI" : "SMBus requires a driver", detail);
        }

        input.Send(McpRun.Call("second", Tool, """{"category":"memory","offset":2,"limit":2}"""));
        await sink.WaitForLinesAsync(3);
        var second = Data(McpRun.Reply(sink.Messages, "second"));
        Assert.Equal((long)first["topologyGeneration"]!, (long)second["topologyGeneration"]!);
        Assert.NotEqual(firstId, (string?)second["items"]![0]!["deviceId"]);
        Assert.Null(second["nextOffset"]);

        var byId = $$"""{"category":"memory","deviceId":"{{firstId}}"}""";
        input.Send(McpRun.Call("byId", Tool, byId));
        await sink.WaitForLinesAsync(4);
        Assert.True(JsonNode.DeepEquals(first["items"]![0], Data(McpRun.Reply(sink.Messages, "byId"))["items"]![0]));
        input.Finish();
        await run.WaitAsync(TimeSpan.FromSeconds(15));
        var foreign = (await CallAsync(byId))["result"]!;
        Assert.True((bool)foreign["isError"]!);
        Assert.Contains("gone", (string)foreign["content"]![0]!["text"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_topology_change_rejects_continuations_until_the_list_restarts()
    {
        using var services = McpRun.Services();
        using var input = new LiveInput();
        using var sink = new LineSink();
        var reader = services.OpenHardwareDetails();
        var run = new McpServer(services.Insights, services.Redactor, "test", McpRun.EmptyHistory(), new NoPartyView(), reader)
            .RunAsync(input, sink, CancellationToken.None);
        const string start = """{"category":"memory","limit":2}""";
        const string continuation = """{"category":"memory","offset":2,"limit":2}""";
        input.Send(McpRun.Initialize);
        input.Send(McpRun.Call("first", Tool, start));
        await sink.WaitForLinesAsync(2);
        var first = Data(McpRun.Reply(sink.Messages, "first"));
        Assert.Equal(2, (int)first["nextOffset"]!);

        // Simulate a different previous hardware signature without changing the host's inventory.
        var track = typeof(HardwareDetailReader).GetMethod("Track", BindingFlags.Instance | BindingFlags.NonPublic)!;
        track.Invoke(reader, [HardwareCategory.Memory, "previous-memory-layout"]);

        for (var i = 0; i < 2; i++)
        {
            var id = $"stale-{i}";
            input.Send(McpRun.Call(id, Tool, continuation));
            await sink.WaitForLinesAsync(3 + i);
            var stale = McpRun.Reply(sink.Messages, id);
            Assert.True((bool)stale["result"]!["isError"]!);
            Assert.Contains("gone:", ContentText(stale), StringComparison.Ordinal);
            Assert.Contains("offset 0", ContentText(stale), StringComparison.Ordinal);
            Assert.Null(stale["result"]!["structuredContent"]);
        }

        input.Send(McpRun.Call("restart", Tool, start));
        await sink.WaitForLinesAsync(5);
        var restart = Data(McpRun.Reply(sink.Messages, "restart"));
        Assert.True((long)restart["topologyGeneration"]! > (long)first["topologyGeneration"]!);
        Assert.Equal(2, (int)restart["nextOffset"]!);
        Assert.NotEqual((string?)first["items"]![0]!["deviceId"], (string?)restart["items"]![0]!["deviceId"]);

        input.Send(McpRun.Call("next", Tool, continuation));
        await sink.WaitForLinesAsync(6);
        var next = Data(McpRun.Reply(sink.Messages, "next"));
        Assert.Equal((long)restart["topologyGeneration"]!, (long)next["topologyGeneration"]!);
        Assert.NotEqual((string?)restart["items"]![0]!["deviceId"], (string?)next["items"]![0]!["deviceId"]);
        Assert.Null(next["nextOffset"]);
        input.Finish();
        await run.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Theory]
    [InlineData("cpu", "static", "cpuSocket", "cpuidBaseMhz")]
    [InlineData("cpu", "live", "cpuAggregate", "packagePowerWatts")]
    [InlineData("gpu", "static", "gpu", "dedicatedBytes")]
    [InlineData("gpu", "live", "gpu", "fanActualRpm")]
    [InlineData("board", "static", "board", "uefiBoot")]
    public async Task Static_and_live_responses_keep_values_and_missing_states(string category, string view, string kind, string field)
    {
        var data = Data(await CallAsync($$"""{"category":"{{category}}","view":"{{view}}","limit":1}"""));
        Assert.Equal("pcm-hardware-detail/1", (string?)data["schemaVersion"]);
        Assert.True((bool)data["redacted"]!);
        Assert.Equal(category, (string?)data["category"]);
        Assert.Equal(view, (string?)data["view"]);
        Assert.NotNull(data["takenAtUtc"]);
        Assert.Equal("ok", (string?)data["itemsState"]);
        var item = Assert.Single(data["items"]!.AsArray())!;
        Assert.Equal(kind, (string?)item["kind"]);
        var measurement = item["fields"]![field]!;
        Assert.NotNull(measurement["reading"]!["source"]);
        if (category == "gpu" && view == "static")
        {
            var vramType = item["fields"]!["vramType"]!["reading"]!;
            Assert.Equal("unsupported", (string?)vramType["status"]);
            Assert.Equal("sensorhost", (string?)vramType["source"]);
            Assert.Equal("liveOnly", (string?)vramType["detail"]);
            Assert.Null(vramType["value"]);
        }
        if (field == "packagePowerWatts")
        {
            Assert.Equal(0d, (double)measurement["reading"]!["value"]!);
            Assert.Equal(2000d, (double)measurement["intervalMs"]!);
            Assert.NotNull(measurement["takenAtUtc"]);
        }
        if (field == "fanActualRpm")
        {
            Assert.Equal("unsupported", (string?)measurement["reading"]!["status"]);
            Assert.Null(measurement["reading"]!["value"]);
        }
    }

    [Theory]
    [InlineData("Discrete", GpuCollector.HybridDiscreteKindSource)]
    [InlineData("Integrated", GpuCollector.HybridIntegratedKindSource)]
    [InlineData("Discrete", GpuCollector.InferredKindSource)]
    [InlineData("Software", GpuCollector.SoftwareKindSource)]
    public async Task Static_gpu_kind_preserves_its_source_and_redacts_identifiers(string kind, string source)
    {
        var details = new GpuDetails(Value.Ok(kind, source), default, default, default, default, default, default, default);
        var redactor = new SimpleRedactor(new RedactionContext(kind, "PRIVATE-HOST", @"C:\Users\Private"), true);
        var data = Data(await CallAsync("""{"category":"gpu"}""", GpuReader(details), redactor));
        var item = Assert.Single(data["items"]!.AsArray())!;
        Assert.Equal("gpu", (string?)item["kind"]);
        var reading = item["fields"]!["kind"]!["reading"]!;
        Assert.Equal(kind, (string?)reading["value"]);
        Assert.Equal(source, (string?)reading["source"]);
        Assert.Equal("ok", (string?)reading["status"]);
        Assert.Equal("<user> on <host>", (string?)item["fields"]!["name"]!["reading"]!["value"]);
        Assert.DoesNotContain("luid", data.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PRIVATE-HOST", data.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0x0400u, true)]
    [InlineData(0x0A00u, false)]
    [InlineData(null, null)]
    public async Task Static_gpu_detachable_reports_the_bit_or_an_explicit_missing_state(uint? flags, bool? expected)
    {
        var kmt = new KmtAdapterInfo(1, 0, 0, null, null, flags);
        var details = new GpuDetails(Value.Ok("Discrete", "fake"), default, default, default, default, default, default, default)
        {
            Detachable = KmtAdapterInfo.ReadDetachable(kmt),
        };
        var data = Data(await CallAsync("""{"category":"gpu"}""", GpuReader(details)));
        var reading = data["items"]![0]!["fields"]!["detachable"]!["reading"]!.AsObject();
        Assert.Equal("d3dkmt", (string?)reading["source"]);
        Assert.Equal(expected.HasValue ? "ok" : "unsupported", (string?)reading["status"]);
        Assert.Equal(expected, (bool?)reading["value"]);
        Assert.Equal(expected.HasValue ? null : "adapterTypeFlagsUnavailable", (string?)reading["detail"]);
        Assert.Equal(expected.HasValue, reading.ContainsKey("value"));
    }

    [Fact]
    public async Task Projection_and_always_on_redactor_remove_private_data_before_both_outputs()
    {
        var details = new StaticPartDetails(
        [
            StaticPartField.From("product", Value.Ok("Model owned by Alice on MYHOST", "smbios:type2")),
            StaticPartField.From("serialNumber", Value.Ok("SERIAL-ONLY", "smbios:type2")),
            StaticPartField.From("uuid", Value.Ok("DIRECT-UUID", "smbios:type2")),
            StaticPartField.From("assetTag", Value.Ok("PRIVATE-ASSET", "smbios:type2")),
            StaticPartField.From("revision", Value.Ok(@"PCI\VEN_1234&DEV_5678\DEVICE-PNP", "smbios:type2")),
            StaticPartField.From("biosVendor", Value.Ok(@"C:\Windows\PRIVATE-PATH", "smbios:type0")),
            StaticPartField.From("manufacturer", Value.Ok("9c3544d5-b81d-450d-81b3-f667e4b4be13", "smbios:type2")),
            StaticPartField.From("biosDate", Value.Denied<string>("foreign:PRIVATE-SOURCE", "PRIVATE-ERROR")),
            StaticPartField.From("biosVersion", Value.Ok("1.2.3.4", "smbios:type0")),
        ], []);
        var fields = HardwareDetailFields.StaticParts(HardwareCategory.Board, details).Fields;
        var reader = new Reader((_, _) => Task.FromResult(Page(fields)));
        var always = new SimpleRedactor(new RedactionContext("Alice", "MYHOST", @"C:\Users\Alice"), true);
        var reply = await CallAsync("""{"category":"board"}""", reader, always);
        var data = Data(reply);
        var json = data.ToJsonString();
        foreach (var secret in new[] { "Alice", "MYHOST", "SERIAL-ONLY", "DIRECT-UUID", "PRIVATE-ASSET", "DEVICE-PNP",
            "PRIVATE-PATH", "PRIVATE-SOURCE", "PRIVATE-ERROR", "9c3544d5-b81d-450d-81b3-f667e4b4be13" })
        {
            Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("1.2.3.4", json, StringComparison.Ordinal);
        Assert.Equal("Model owned by <user> on <host>", (string?)data["items"]![0]!["fields"]!["product"]!["reading"]!["value"]);
        Assert.Equal("denied", (string?)data["items"]![0]!["fields"]!["biosDate"]!["reading"]!["status"]);
    }

    [Fact]
    public async Task A_model_name_does_not_appear_in_an_error_when_the_reader_throws()
    {
        var reader = new Reader((_, _) => throw new IOException(@"C:\private\DO-NOT-PRINT"));
        var result = (await CallAsync("""{"category":"board"}""", reader))["result"]!;
        Assert.True((bool)result["isError"]!);
        Assert.DoesNotContain("DO-NOT-PRINT", result.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Size_limits_count_utf8_and_redaction_expansion_and_the_full_envelope()
    {
        var unicode = new string('\u754c', 34_000);
        var expansion = string.Concat(Enumerable.Repeat("Alice ", 15_000));
        var escaped = new string('"', 45_000);
        var always = new SimpleRedactor(new RedactionContext("Alice", "MYHOST", ""), true);
        foreach (var text in new[] { unicode, expansion, escaped })
        {
            var reader = new Reader((_, _) => Task.FromResult(TextPage(text)));
            var reply = await CallAsync("""{"category":"memory"}""", reader, always);
            var result = reply["result"]!;
            Assert.True((bool)result["isError"]!);
            Assert.Contains("lower limit", (string)result["content"]![0]!["text"]!, StringComparison.Ordinal);
            Assert.Null(result["structuredContent"]);
        }

        var smallReader = new Reader((_, _) => Task.FromResult(TextPage(new string('\u754c', 30_000))));
        var accepted = await CallAsync("""{"category":"memory"}""", smallReader, always);
        _ = Data(accepted);
        Assert.InRange(Encoding.UTF8.GetByteCount(ContentText(accepted)), 90_000, 96 * 1024);
        Assert.InRange(Encoding.UTF8.GetByteCount(accepted.ToJsonString(PcMieruJson.Compact)), 180_000, 256 * 1024);
    }

    [Theory]
    [InlineData("static")]
    [InlineData("live")]
    public async Task Hardware_details_shares_the_observation_slot_and_honors_cancellation(string view)
    {
        using var services = McpRun.Services();
        using var input = new LiveInput();
        using var sink = new LineSink();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Reader(async (_, ct) =>
        {
            entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
                return EmptyPage();
            }
            finally
            {
                cancelled.TrySetResult();
            }
        });
        var run = new McpServer(services.Insights, services.Redactor, "test", McpRun.EmptyHistory(), new NoPartyView(), reader)
            .RunAsync(input, sink, CancellationToken.None);
        input.Send(McpRun.Initialize);
        input.Send(McpRun.Call("detail", Tool, $$"""{"category":"cpu","view":"{{view}}"}"""));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        input.Send(McpRun.Call("busy", "list_processes"));
        await sink.WaitForLinesAsync(2);
        var busy = McpRun.Reply(sink.Messages, "busy");
        Assert.True((bool)busy["result"]!["isError"]!);
        Assert.Contains("call again", ContentText(busy), StringComparison.Ordinal);
        input.Send("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"detail"}}""");
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        input.Finish();
        await run.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.DoesNotContain(sink.Messages, n => (string?)n["id"] == "detail");
    }

    [Fact]
    public async Task An_existing_observation_blocks_details_and_the_next_details_call_can_succeed()
    {
        using var services = McpRun.Services();
        using var input = new LiveInput();
        using var sink = new LineSink();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var insights = new StubInsights(services.Insights)
        {
            OnList = async (_, ct) =>
            {
                entered.SetResult();
                await release.Task.WaitAsync(ct);
                return Samples.List();
            },
        };
        var reader = new Reader((_, _) => Task.FromResult(EmptyPage()));
        var run = new McpServer(insights, services.Redactor, "test", McpRun.EmptyHistory(), new NoPartyView(), reader)
            .RunAsync(input, sink, CancellationToken.None);
        input.Send(McpRun.Initialize);
        input.Send(McpRun.Call("existing", "list_processes"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        input.Send(McpRun.Call("busy", Tool, """{"category":"cpu"}"""));
        await sink.WaitForLinesAsync(2);
        var busy = McpRun.Reply(sink.Messages, "busy");
        Assert.True((bool)busy["result"]!["isError"]!);
        Assert.Contains("call again", ContentText(busy), StringComparison.Ordinal);

        input.Send(McpRun.Call("invalid", Tool, """{"category":"cpu","offset":4097}"""));
        await sink.WaitForLinesAsync(3);
        var invalid = McpRun.Reply(sink.Messages, "invalid");
        Assert.True((bool)invalid["result"]!["isError"]!);
        Assert.Equal("argument 'offset' must be from 0 to 4096", ContentText(invalid));
        Assert.Equal(0, reader.Calls);

        release.SetResult();
        await sink.WaitForLinesAsync(4);
        input.Send(McpRun.Call("retry", Tool, """{"category":"cpu"}"""));
        await sink.WaitForLinesAsync(5);
        Assert.Empty(Data(McpRun.Reply(sink.Messages, "retry"))["items"]!.AsArray());
        input.Finish();
        await run.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static async Task<JsonNode> CallAsync(string arguments, IReadOnlyHardwareDetails? reader = null, IRedactor? always = null)
    {
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("c", Tool, arguments) + "\n");
        using var sink = new LineSink();
        var server = new McpServer(services.Insights, services.Redactor, "test", McpRun.EmptyHistory(), TimeSpan.FromSeconds(45),
            historyRedactor: always, hardwareDetails: reader ?? services.OpenHardwareDetails());
        await server.RunAsync(input, sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        return McpRun.Reply(sink.Messages, "c");
    }

    private static string ContentText(JsonNode reply) => (string)reply["result"]!["content"]![0]!["text"]!;

    private static JsonNode Data(JsonNode reply)
    {
        var result = reply["result"]!;
        Assert.False((bool)result["isError"]!, result.ToJsonString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ContentText(reply)), result["structuredContent"]));
        return result["structuredContent"]!;
    }

    private static HardwareDetailPage EmptyPage() => new(Stamp, 1, ValueStatus.Ok, []);

    private static HardwareDetailReader GpuReader(GpuDetails details) =>
        new(new GpuProvider(details), new FakeSensorClient(), new PcMieruOptions { ForceFakes = true });

    private static HardwareDetailPage Page(JsonObject fields) =>
        new(Stamp, 1, ValueStatus.Ok, [new(new string('A', 64), "board", fields)]);

    private static HardwareDetailPage TextPage(string text)
    {
        var fields = new HardwareDetailFields();
        fields.Add("product", Value.Ok(text, "fake"));
        return Page(fields.Fields);
    }

    private sealed class GpuProvider(GpuDetails details) : IHardwareProvider
    {
        public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct)
        {
            var hardware = FakeHardwareData.Create(Stamp.UtcDateTime, category);
            var gpu = Assert.Single(hardware.Gpus.Data!) with
            {
                Name = Value.Ok($"{details.Kind.Data} on PRIVATE-HOST", "fake"),
                Details = details,
            };
            return Task.FromResult(hardware with { Gpus = hardware.Gpus with { Data = [gpu] } });
        }

        public void Invalidate() { }
    }

    private sealed class Reader(Func<HardwareDetailQuery, CancellationToken, Task<HardwareDetailPage>> read) : IReadOnlyHardwareDetails
    {
        public int Calls { get; private set; }
        public HardwareDetailQuery? LastQuery { get; private set; }

        public Task<HardwareDetailPage> ReadAsync(HardwareDetailQuery query, CancellationToken ct)
        {
            Calls++;
            LastQuery = query;
            return read(query, ct);
        }
    }
}
