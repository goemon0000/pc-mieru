using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Cli.Mcp;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Reporting;
using PcMieru.Party.View;

namespace PcMieru.Cli.Tests;

public class McpDisplayProtectionTests
{
    private const string Tool = "get_display_protection";
    private const string Private = @"MYHOST Alice C:\Users\Alice\monitor PCI\VEN_1234&DEV_5678\PRIVATE-SERIAL LUID-AABB EDID-123";
    private static readonly DateTime Stamp = new(2026, 12, 10, 1, 2, 3, DateTimeKind.Utc);

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"displayId":null}""")]
    [InlineData("""{"displayId":9}""")]
    [InlineData("""{"displayId":true}""")]
    [InlineData("""{"displayId":{}}""")]
    [InlineData("""{"displayId":""}""")]
    [InlineData("""{"displayId":"a b"}""")]
    [InlineData("""{"displayId":"id\n"}""")]
    [InlineData("""{"displayId":"\u3042"}""")]
    [InlineData("""{"displayId":"12345678901234567890123456789012345678901234567890123456789012345"}""")]
    [InlineData("""{"redact":false}""")]
    [InlineData("""{"displayId":"id","confirmed":true}""")]
    public async Task Invalid_arguments_fail_before_calling_the_reader(string arguments)
    {
        var reader = new Reader(_ => throw new InvalidOperationException());
        var call = await CallAsync(reader, McpRun.Call("c", Tool, arguments));
        Assert.True((bool)call["result"]!["isError"]!);
        Assert.Equal(0, reader.Calls);
    }

    [Theory]
    [InlineData("2024-11-05", false, false)]
    [InlineData("2025-03-26", true, false)]
    [InlineData("2025-06-18", true, true)]
    public async Task Protocol_versions_advertise_the_fixed_schema_and_share_the_same_redacted_payload(
        string version, bool annotations, bool structured)
    {
        using var services = McpRun.Services(redact: false);
        using var sink = new LineSink();
        var reader = new Reader(_ => Task.FromResult(Report()));
        // Collisions with fixed wire values must leave the contract intact.
        var always = new SimpleRedactor(new RedactionContext("ok", "HDMI", ""), true);
        var server = Server(services, reader, always);
        using var input = new StringReader(string.Join('\n', McpRun.InitializeWith(version),
            McpRun.Request("tools", "tools/list"),
            """{"jsonrpc":"2.0","id":"c","method":"tools/call","params":{"name":"get_display_protection"}}"""));
        await server.RunAsync(input, sink, CancellationToken.None);

        var tool = McpRun.Reply(sink.Messages, "tools")["result"]!["tools"]!.AsArray().Single(t => (string?)t!["name"] == Tool)!;
        var schema = JsonNode.Parse("""
            {"type":"object","properties":{"displayId":{"type":"string","minLength":1,"maxLength":64,"pattern":"^[!-~]+$","description":"Display route ID from this connection. Omit for all routes."}},
             "additionalProperties":false}
            """);
        Assert.True(JsonNode.DeepEquals(schema, tool["inputSchema"]));
        Assert.Equal(annotations, (bool?)tool["annotations"]?["readOnlyHint"] ?? false);
        Assert.Equal(structured, tool["title"] is not null);

        var call = McpRun.Reply(sink.Messages, "c");
        var data = Data(call, structured);
        Assert.Equal(new[] { "displays", "displaysState", "omittedCount", "opmCertificateRevocation", "playReadyHardwareDrm", "redacted",
            "schemaVersion", "takenAtUtc", "topologyGeneration" }, data.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("証明書の失効状況は確認していません", (string?)data["opmCertificateRevocation"]!["ja"]);
        Assert.Equal("Certificate revocation status has not been checked", (string?)data["opmCertificateRevocation"]!["en"]);
        Assert.Equal("pcm-display-protection/1", (string?)data["schemaVersion"]);
        Assert.True((bool)data["redacted"]!);
        Assert.Equal("ok", (string?)data["displaysState"]);
        Assert.Equal("2026-12-10T01:02:03Z", (string?)data["takenAtUtc"]);
        Assert.Equal(1L, (long)data["topologyGeneration"]!);
        Assert.Equal(0, (int)data["omittedCount"]!);
        var row = Assert.Single(data["displays"]!.AsArray())!;
        Assert.Equal(new[] { "adapterVendor", "connectorType", "displayId", "hdcpActual", "hdcpCapability", "label",
            "outputTechnology", "reasonCodes", "verdict" }, row.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("unknown", (string?)row["adapterVendor"]);
        Assert.Matches("^[0-9A-F]{64}$", (string)row["displayId"]!);
        Assert.Equal("Screen 1", (string?)row["label"]);
        Assert.Equal("HDMI", (string?)row["outputTechnology"]!["value"]);
        Assert.Equal("DISPLAYPORT_EXTERNAL", (string?)row["connectorType"]!["value"]);
        Assert.Equal("connectorDiffersFromOutputTechnology", (string?)row["connectorType"]!["detail"]);
        Assert.Equal("ok", (string?)row["hdcpCapability"]!["status"]);
        Assert.True((bool)row["hdcpCapability"]!["value"]!);
        Assert.False((bool)row["hdcpActual"]!["value"]!);
        Assert.Equal("indeterminate", (string?)row["verdict"]);
        Assert.Equal("hdcpInactive", (string?)Assert.Single(row["reasonCodes"]!.AsArray()));
        Assert.Equal("unsupported", (string?)data["playReadyHardwareDrm"]!["status"]);
        Assert.Null(data["playReadyHardwareDrm"]!["value"]);
        Assert.Equal(1, reader.Calls);
        AssertPrivateDataAbsent(call);
    }

    [Fact]
    public async Task The_list_is_bounded_and_an_id_selects_one_route_in_its_current_generation()
    {
        using var services = McpRun.Services();
        using var input = new LiveInput();
        using var sink = new LineSink();
        var report = Report(18);
        var reader = new Reader(_ => Task.FromResult(report));
        var server = Server(services, reader);
        var run = server.RunAsync(input, sink, CancellationToken.None);
        input.Send(McpRun.Initialize);
        input.Send(McpRun.Call("first", Tool));
        await sink.WaitForLinesAsync(2);
        var listed = Data(McpRun.Reply(sink.Messages, "first"));
        Assert.Equal(16, listed["displays"]!.AsArray().Count);
        Assert.Equal(2, (int)listed["omittedCount"]!);
        var selected = listed["displays"]![1]!;
        var id = (string)selected["displayId"]!;
        var arguments = $$"""{"displayId":"{{id}}"}""";
        input.Send(McpRun.Call("one", Tool, arguments));
        await sink.WaitForLinesAsync(3);
        Assert.True(JsonNode.DeepEquals(selected, Assert.Single(Data(McpRun.Reply(sink.Messages, "one"))["displays"]!.AsArray())));
        Assert.Equal("Screen 2", (string?)selected["label"]);

        var foreign = await CallAsync(reader, McpRun.Call("c", Tool, arguments));
        Assert.Contains("gone", Text(foreign), StringComparison.Ordinal);
        Assert.True((bool)foreign["result"]!["isError"]!);

        var current = report;
        report = report with { DisplaysState = ValueStatus.Gone, TopologyGeneration = 2 };
        input.Send(McpRun.Call("changing", Tool));
        await sink.WaitForLinesAsync(4);
        var changing = McpRun.Reply(sink.Messages, "changing");
        Assert.True((bool)changing["result"]!["isError"]!);
        Assert.Contains("topologyChanged", Text(changing), StringComparison.Ordinal);
        Assert.Null(changing["result"]!["structuredContent"]);

        // The Core IDs can recur when the native topology returns to an earlier configuration.
        report = current with { TopologyGeneration = 3 };
        input.Send(McpRun.Call("old", Tool, arguments));
        await sink.WaitForLinesAsync(5);
        var stale = McpRun.Reply(sink.Messages, "old");
        Assert.True((bool)stale["result"]!["isError"]!);
        Assert.Contains("gone", Text(stale), StringComparison.Ordinal);
        Assert.DoesNotContain(id, Text(stale), StringComparison.Ordinal);

        report = report with { Detail = "deadlineExceeded" };
        input.Send(McpRun.Call("incomplete", Tool, arguments));
        await sink.WaitForLinesAsync(6);
        var incomplete = McpRun.Reply(sink.Messages, "incomplete");
        Assert.True((bool)incomplete["result"]!["isError"]!);
        Assert.Contains("timed out", Text(incomplete), StringComparison.Ordinal);

        report = report with { Detail = null };
        input.Send(McpRun.Call("current", Tool));
        await sink.WaitForLinesAsync(7);
        var now = Data(McpRun.Reply(sink.Messages, "current"));
        Assert.Equal(3L, (long)now["topologyGeneration"]!);
        Assert.NotEqual(id, (string?)now["displays"]![1]!["displayId"]);
        input.Finish();
        await run.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Theory]
    [InlineData("indirectOutput", "indirectOutput", "unsupported")]
    [InlineData("ambiguousOutput", "ambiguousOutput", "indeterminate")]
    [InlineData("aReasonFromAFutureSensorHost", "apiUnavailable", "indeterminate")]
    public async Task The_indirectOutput_reason_is_kept_and_unknown_reasons_fold_to_apiUnavailable(string reason, string expected, string verdict)
    {
        var report = Report();
        report.Displays[0] = report.Displays[0] with { Verdict = verdict, ReasonCodes = [reason] };
        var row = Data(await CallAsync(new Reader(_ => Task.FromResult(report)), McpRun.Call("c", Tool)))["displays"]![0]!;
        Assert.Equal(expected, (string?)Assert.Single(row["reasonCodes"]!.AsArray()));
    }

    [Fact]
    public async Task A_row_mixing_known_and_unknown_reasons_returns_only_the_known_ones()
    {
        var report = Report();
        report.Displays[0] = report.Displays[0] with { Verdict = "indeterminate", ReasonCodes = ["indirectOutput", "aReasonFromAFutureSensorHost"] };
        var row = Data(await CallAsync(new Reader(_ => Task.FromResult(report)), McpRun.Call("c", Tool)))["displays"]![0]!;
        Assert.Equal("indeterminate", (string?)row["verdict"]);
        Assert.Equal("indirectOutput", (string?)Assert.Single(row["reasonCodes"]!.AsArray()));
    }

    [Fact]
    public async Task A_row_without_any_reason_from_an_older_SensorHost_is_still_served_as_apiUnavailable()
    {
        var report = Report();
        report.Displays[0] = report.Displays[0] with { Verdict = "supported", ReasonCodes = [] };
        var row = Data(await CallAsync(new Reader(_ => Task.FromResult(report)), McpRun.Call("c", Tool)))["displays"]![0]!;
        Assert.Equal("indeterminate", (string?)row["verdict"]);
        Assert.Equal("apiUnavailable", (string?)Assert.Single(row["reasonCodes"]!.AsArray()));
    }

    [Fact]
    public async Task Unrecognized_strings_and_exceptions_cannot_leak_through_a_success_or_error()
    {
        var report = Report();
        report.Displays[0] = report.Displays[0] with
        {
            OutputTechnology = Value.Ok(Private, Private),
            ConnectorType = Value.Ok(Private, Private),
            Verdict = Private,
            ReasonCodes = [Private],
            AdapterVendor = Private,
        };
        var success = await CallAsync(new Reader(_ => Task.FromResult(report)), McpRun.Call("c", Tool));
        var row = Data(success)["displays"]![0]!;
        Assert.Equal("unsupported", (string?)row["outputTechnology"]!["status"]);
        Assert.Equal("unsupported", (string?)row["connectorType"]!["status"]);
        Assert.Equal("indeterminate", (string?)row["verdict"]);
        Assert.Equal("apiUnavailable", (string?)Assert.Single(row["reasonCodes"]!.AsArray()));
        Assert.Equal("unknown", (string?)row["adapterVendor"]);
        AssertPrivateDataAbsent(success);

        var failure = await CallAsync(new Reader(_ => throw new IOException(Private)), McpRun.Call("c", Tool));
        Assert.True((bool)failure["result"]!["isError"]!);
        AssertPrivateDataAbsent(failure);
    }

    [Theory]
    [InlineData("nvidia")]
    [InlineData("amd")]
    [InlineData("intel")]
    [InlineData("other")]
    [InlineData("unknown")]
    public async Task Adapter_vendor_is_a_fixed_wire_value_and_the_route_id_is_opaque(string vendor)
    {
        const string luid = "luid_0x12345678_0xabcdef01";
        var report = Report();
        report.Displays[0] = report.Displays[0] with { AdapterVendor = vendor, DisplayId = luid };
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("c", Tool));
        using var sink = new LineSink();
        var redactor = new SimpleRedactor(new RedactionContext(vendor, "", ""), true);
        var reader = new Reader(_ => Task.FromResult(report));
        await Server(services, reader, redactor).RunAsync(input, sink, CancellationToken.None);
        var reply = McpRun.Reply(sink.Messages, "c");
        Assert.Equal(vendor, (string?)Data(reply)["displays"]![0]!["adapterVendor"]);
        Assert.DoesNotContain("luid", reply.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_unknown_technology_stays_ok_and_a_not_collected_field_carries_no_detail()
    {
        // Core's Technology() returns UNKNOWN for a value it does not map and the GUI shows it, so MCP keeps it ok (SPEC-1208 5.3).
        // SPEC-1208 3.1: notCollected means out of range / omitted, so it must not be told as apiUnavailable.
        var report = Report();
        report.Displays[0] = report.Displays[0] with
        {
            OutputTechnology = Value.Ok("UNKNOWN", Private),
            ConnectorType = Value.Ok("UNKNOWN", Private),
            HdcpCapability = Value.NotCollected<bool>(Private, Private),
            HdcpActual = Value.Unsupported<bool>(Private, Private),
        };
        var response = await CallAsync(new Reader(_ => Task.FromResult(report)), McpRun.Call("c", Tool));
        var row = Data(response)["displays"]![0]!;
        Assert.Equal("ok", (string?)row["outputTechnology"]!["status"]);
        Assert.Equal("UNKNOWN", (string?)row["outputTechnology"]!["value"]);
        Assert.Equal("ok", (string?)row["connectorType"]!["status"]);
        Assert.Equal("UNKNOWN", (string?)row["connectorType"]!["value"]);
        Assert.Null(row["connectorType"]!["detail"]);
        Assert.Equal("notCollected", (string?)row["hdcpCapability"]!["status"]);
        Assert.Null(row["hdcpCapability"]!["detail"]);
        Assert.Equal("unsupported", (string?)row["hdcpActual"]!["status"]);
        Assert.Equal("apiUnavailable", (string?)row["hdcpActual"]!["detail"]);
        AssertPrivateDataAbsent(response);
    }

    [Theory]
    [InlineData("apiUnavailable", "OPMGetVideoOutputsFromHMONITOR: HRESULT 0xC0262500")]
    [InlineData("authenticationFailed", "StartInitialization: certificate verification failed (3998 bytes); Base chain policy 0x800B0109")]
    [InlineData("authenticationFailed", "StartInitialization: certificate verification failed (3998 bytes); driver certificate chain has a certificate outside its validity period (0x800B0101)")]
    public async Task Native_diagnostics_preserve_the_stage_and_code_without_forwarding_free_text(string reason, string detail)
    {
        var report = Report() with
        {
            PlayReadyHardwareDrm = Value.Unsupported<bool>(Private, "RoGetActivationFactory: HRESULT 0x80073D54"),
        };
        report.Displays[0] = report.Displays[0] with
        {
            ConnectorType = Value.Unsupported<string>(Private, detail),
            HdcpCapability = Value.Unsupported<bool>(Private, detail + " " + Private),
            HdcpActual = Value.Unsupported<bool>(Private, detail),
            Verdict = "indeterminate",
            ReasonCodes = [reason],
        };
        var response = await CallAsync(new Reader(_ => Task.FromResult(report)), McpRun.Call("c", Tool));
        var data = Data(response);
        var row = data["displays"]![0]!;
        Assert.Equal(reason, (string?)Assert.Single(row["reasonCodes"]!.AsArray()));
        Assert.Equal(detail, (string?)row["connectorType"]!["detail"]);
        Assert.Equal(detail, (string?)row["hdcpActual"]!["detail"]);
        Assert.Equal("apiUnavailable", (string?)row["hdcpCapability"]!["detail"]);
        Assert.Equal("RoGetActivationFactory: HRESULT 0x80073D54", (string?)data["playReadyHardwareDrm"]!["detail"]);
        AssertPrivateDataAbsent(response);
    }

    [Fact]
    public async Task A_route_timeout_preserves_the_baseline_but_a_baseline_timeout_is_an_error()
    {
        var report = Report();
        report.Displays[0] = report.Displays[0] with
        {
            HdcpActual = Value.Missing<bool>(ValueStatus.Timeout, Private, Private),
            ReasonCodes = ["deadlineExceeded"],
        };
        var partial = await CallAsync(new Reader(_ => Task.FromResult(report)), McpRun.Call("c", Tool));
        var row = Data(partial)["displays"]![0]!;
        Assert.Equal("HDMI", (string?)row["outputTechnology"]!["value"]);
        Assert.Equal("timeout", (string?)row["hdcpActual"]!["status"]);
        Assert.Null(row["hdcpActual"]!["value"]);
        Assert.Equal("deadlineExceeded", (string?)Assert.Single(row["reasonCodes"]!.AsArray()));
        AssertPrivateDataAbsent(partial);

        var missing = report with { DisplaysState = ValueStatus.Timeout, Displays = [] };
        var failure = await CallAsync(new Reader(_ => Task.FromResult(missing)), McpRun.Call("c", Tool));
        Assert.True((bool)failure["result"]!["isError"]!);
        Assert.Contains("timed out", Text(failure), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(15_000, false)]
    [InlineData(17_000, true)]
    public async Task Content_cap_counts_utf8_bytes_after_the_always_on_redactor(int length, bool tooLarge)
    {
        var call = await CallAsync(new Reader(_ => Task.FromResult(Report())), McpRun.Call("c", Tool), new ExpandedDetail(length));
        Assert.Equal(tooLarge, (bool)call["result"]!["isError"]!);
        if (tooLarge)
        {
            Assert.Equal(DisplayProtectionTool.SizeError, Text(call));
            Assert.Null(call["result"]!["structuredContent"]);
        }
        else
        {
            _ = Data(call);
            Assert.InRange(Encoding.UTF8.GetByteCount(Text(call)), 45_000, 48 * 1024);
        }
    }

    [Fact]
    public async Task Full_envelope_limit_rejects_an_oversized_result_and_the_connection_stays_open()
    {
        using var services = McpRun.Services();
        using var input = new LiveInput();
        using var sink = new LineSink();
        var run = Server(services, new Reader(_ => Task.FromResult(Report(16)))).RunAsync(input, sink, CancellationToken.None);
        var longId = new string('x', McpServer.MaxLineChars - 1024);
        input.Send(McpRun.Initialize);
        input.Send(McpRun.Call(longId, Tool));
        await sink.WaitForLinesAsync(2);
        var large = McpRun.Reply(sink.Messages, longId);
        Assert.True((bool)large["result"]!["isError"]!);
        Assert.Contains("select one displayId", Text(large), StringComparison.Ordinal);

        input.Send(McpRun.Call("retry", Tool));
        await sink.WaitForLinesAsync(3);
        var retry = McpRun.Reply(sink.Messages, "retry");
        Assert.Equal(16, Data(retry)["displays"]!.AsArray().Count);
        foreach (var line in sink.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.InRange(Encoding.UTF8.GetByteCount(line), 1, 256 * 1024);
        }
        input.Finish();
        await run.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Display_observation_shares_the_details_slot_and_cancellation_allows_a_retry()
    {
        using var services = McpRun.Services(redact: false);
        using var input = new LiveInput();
        using var sink = new LineSink();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Reader(async ct =>
        {
            if (!entered.TrySetResult())
            {
                return Report();
            }
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Report();
            }
            finally
            {
                cancelled.TrySetResult();
            }
        });
        var server = Server(services, reader);
        var run = server.RunAsync(input, sink, CancellationToken.None);
        input.Send(McpRun.Initialize);
        input.Send(McpRun.Call("observe", Tool));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        input.Send(McpRun.Call("busy", "get_hardware_details", """{"category":"memory"}"""));
        await sink.WaitForLinesAsync(2);
        var busy = McpRun.Reply(sink.Messages, "busy");
        Assert.True((bool)busy["result"]!["isError"]!);
        Assert.Contains("call again", Text(busy), StringComparison.Ordinal);

        input.Send(McpRun.Call("invalid", Tool, """{"displayId":0}"""));
        await sink.WaitForLinesAsync(3);
        var invalid = McpRun.Reply(sink.Messages, "invalid");
        Assert.True((bool)invalid["result"]!["isError"]!);
        Assert.Contains("must be a string", Text(invalid), StringComparison.Ordinal);
        input.Send(McpRun.Call("secondDisplay", Tool));
        await sink.WaitForLinesAsync(4);
        Assert.Contains("call again", Text(McpRun.Reply(sink.Messages, "secondDisplay")), StringComparison.Ordinal);
        Assert.Equal(1, reader.Calls);

        input.Send("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"observe"}}""");
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        input.Finish();
        await run.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.DoesNotContain(sink.Messages, n => (string?)n["id"] == "observe");

        // EOF waits for the cancelled call's finally block, so the next call sees the released slot.
        using var retryInput = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("retry", Tool));
        await server.RunAsync(retryInput, sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        _ = Data(McpRun.Reply(sink.Messages, "retry"));
        Assert.Equal(2, reader.Calls);
    }

    private static McpServer Server(PcMieruServices services, Reader reader, IRedactor? always = null) =>
        new(services.Insights, services.Redactor, "test", McpRun.EmptyHistory(), TimeSpan.FromSeconds(45),
            historyRedactor: always ?? new SimpleRedactor(new RedactionContext("Alice", "MYHOST", ""), true),
            partyView: new NoPartyView(), hardwareDetails: services.OpenHardwareDetails(), displayProtection: reader);

    private static async Task<JsonNode> CallAsync(Reader reader, string request, IRedactor? always = null)
    {
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + request);
        using var sink = new LineSink();
        await Server(services, reader, always).RunAsync(input, sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        return McpRun.Reply(sink.Messages, "c");
    }

    private static string Text(JsonNode call) => (string)call["result"]!["content"]![0]!["text"]!;

    private static JsonNode Data(JsonNode call, bool structured = true)
    {
        var result = call["result"]!;
        Assert.False((bool)result["isError"]!, result.ToJsonString());
        var data = JsonNode.Parse(Text(call))!;
        if (structured)
        {
            Assert.True(JsonNode.DeepEquals(data, result["structuredContent"]));
        }
        else
        {
            Assert.Null(result["structuredContent"]);
        }
        return data;
    }

    private static void AssertPrivateDataAbsent(JsonNode call)
    {
        foreach (var secret in new[] { "MYHOST", "Alice", "PRIVATE-SERIAL", "VEN_1234", "LUID-AABB", "EDID-123", "pipe-id" })
        {
            Assert.DoesNotContain(secret, call.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static DisplayProtectionReport Report(int count = 1) =>
        new(Stamp, 1, ValueStatus.Ok, Enumerable.Range(1, count).Select(i => new DisplayProtectionRow(
            "pipe-id-" + i, Private, Stamp, Value.Ok("HDMI", Private),
            Value.Ok("DISPLAYPORT_EXTERNAL", Private) with { Detail = Private },
            Value.Ok(true, Private) with { Detail = Private }, Value.Ok(false, Private),
            "indeterminate", ["hdcpInactive"])).ToArray(), Value.Unsupported<bool>(Private, Private), 0, Private);

    private sealed class Reader(Func<CancellationToken, Task<DisplayProtectionReport>> read) : IReadOnlyDisplayProtection
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<DisplayProtectionReport> ReadAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return read(cancellationToken);
        }
    }

    private sealed class ExpandedDetail(int length) : IRedactor
    {
        public bool Enabled => true;
        public string RedactText(string text) => text;
        public JsonNode? RedactJson(JsonNode? node)
        {
            node!["playReadyHardwareDrm"]!["detail"] = new string('\u754c', length);
            return node;
        }
    }
}
