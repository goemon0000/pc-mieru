using System.Text.Json.Nodes;
using PcMieru.Cli.Mcp;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Tests;

/// <summary>
/// The MCP tool <c>get_hardware_history</c> (SPEC-1208 §5.2): a fixed schema, every argument outside it refused before the history is
/// touched, the defaults, the fixed <c>pcm-hardware-history/1</c> shape with the text and the structured content the same redacted data,
/// the content cap that asks for a smaller call instead of cutting an item, the one observation slot and the server's deadline. The
/// history is a stub: what the store and the observer do is tested in Core.
/// </summary>
public class McpHardwareHistoryTests
{
    private const string CpuClock = """{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz"}""";

    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 3, 0, 0, TimeSpan.Zero);

    private static readonly SimpleRedactor Alice = new(new RedactionContext("alice", "PCNAME", @"C:\Users\alice"), enabled: true);

    [Fact]
    public async Task Tools_list_describes_the_tool_with_a_fixed_schema()
    {
        using var services = McpRun.Services();
        var messages = await McpRun.RunWithHardwareHistoryAsync(
            new StubHardwareHistory(), null, services.Insights, services.Redactor,
            McpRun.InitializeWith("2025-06-18"), McpRun.Initialized, McpRun.Request("l", "tools/list"));
        var tool = McpRun.Reply(messages, "l")["result"]!["tools"]!.AsArray().Single(t => (string?)t!["name"] == "get_hardware_history")!;

        Assert.True((bool)tool["annotations"]!["readOnlyHint"]!);
        Assert.False((bool)tool["annotations"]!["destructiveHint"]!);
        Assert.Contains("nothing is written", (string)tool["description"]!, StringComparison.Ordinal);

        var schema = tool["inputSchema"]!;
        Assert.Equal("object", (string?)schema["type"]);
        Assert.False((bool)schema["additionalProperties"]!);
        Assert.Equal(["category", "deviceId", "metric"], schema["required"]!.AsArray().Select(r => (string)r!).ToArray());
        var properties = schema["properties"]!.AsObject();
        Assert.Equal(["category", "deviceId", "metric", "windowSec", "limit", "observeSec"], properties.Select(p => p.Key).ToArray());
        Assert.Equal(["cpu", "gpu"], properties["category"]!["enum"]!.AsArray().Select(e => (string)e!).ToArray());
        Assert.Equal(64, (int)properties["deviceId"]!["maxLength"]!);
        Assert.Equal(HardwareHistoryMetrics.All, properties["metric"]!["enum"]!.AsArray().Select(e => (string)e!).ToArray());
        Assert.Equal((1, 120, 120), Range(properties["windowSec"]!));
        Assert.Equal((1, 60, 30), Range(properties["limit"]!));
        Assert.Equal((0, 30, 0), Range(properties["observeSec"]!));

        static (int Min, int Max, int Default) Range(JsonNode property) =>
            ((int)property["minimum"]!, (int)property["maximum"]!, (int)property["default"]!);
    }

    [Theory]
    [InlineData("{}", "category")]
    [InlineData("""{"category":"cpu"}""", "deviceId")]
    [InlineData("""{"category":"cpu","deviceId":"cpu"}""", "metric")]
    public async Task A_missing_required_argument_is_refused(string arguments, string missing)
    {
        var stub = new StubHardwareHistory();
        var result = await McpRun.HardwareHistoryToolAsync(stub, arguments);

        Assert.True(IsError(result));
        Assert.Contains($"argument '{missing}' is required", Text(result), StringComparison.Ordinal);
        Assert.Empty(stub.Reads);
        Assert.Empty(stub.Observes);
    }

    [Theory]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","extra":1}""", "unknown argument 'extra'")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","windowSec":"5"}""", "argument 'windowSec' must be an integer")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","windowSec":2.5}""", "argument 'windowSec' must be an integer")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","windowSec":0}""", "argument 'windowSec' must be from 1 to 120")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","windowSec":121}""", "argument 'windowSec' must be from 1 to 120")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","limit":0}""", "argument 'limit' must be from 1 to 60")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","limit":61}""", "argument 'limit' must be from 1 to 60")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","observeSec":-1}""", "argument 'observeSec' must be from 0 to 30")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","observeSec":31}""", "argument 'observeSec' must be from 0 to 30")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","observeSec":true}""", "argument 'observeSec' must be an integer")]
    [InlineData("""{"category":"disk","deviceId":"disk-1","metric":"temperatureCelsius"}""", "argument 'category' must be one of cpu, gpu")]
    [InlineData("""{"category":1,"deviceId":"cpu","metric":"effectiveClockMhz"}""", "argument 'category' must be a string")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":"powerWatts"}""", "argument 'metric' must be one of effectiveClockMhz, packagePowerWatts for category cpu")]
    [InlineData("""{"category":"gpu","deviceId":"gpu-1","metric":"effectiveClockMhz"}""", "for category gpu")]
    [InlineData("""{"category":"gpu","deviceId":"gpu-1","metric":"FanActualRpm"}""", "argument 'metric' must be one of")]
    [InlineData("""{"category":"cpu","deviceId":"cpu","metric":5}""", "argument 'metric' must be a string")]
    [InlineData("""{"category":"cpu","deviceId":"cpu 1","metric":"effectiveClockMhz"}""", "argument 'deviceId' must be 1 to 64 ASCII")]
    [InlineData("""{"category":"gpu","deviceId":"PCI/VEN_10DE","metric":"powerWatts"}""", "argument 'deviceId' must be 1 to 64 ASCII")]
    [InlineData("""{"category":"gpu","deviceId":"","metric":"powerWatts"}""", "argument 'deviceId' must be 1 to 64 ASCII")]
    [InlineData("""{"category":"gpu","deviceId":7,"metric":"powerWatts"}""", "argument 'deviceId' must be a string")]
    public async Task An_argument_outside_the_contract_is_refused_before_the_history_is_touched(string arguments, string expected)
    {
        var stub = new StubHardwareHistory();
        var result = await McpRun.HardwareHistoryToolAsync(stub, arguments);

        Assert.True(IsError(result), Text(result));
        Assert.Contains(expected, Text(result), StringComparison.Ordinal);
        Assert.Empty(stub.Reads);
        Assert.Empty(stub.Observes);
    }

    [Fact]
    public async Task A_device_id_longer_than_sixty_four_characters_is_refused_before_the_history_is_touched()
    {
        var stub = new StubHardwareHistory();
        var id = new string('g', 65);
        var result = await McpRun.HardwareHistoryToolAsync(stub, $$$"""{"category":"gpu","deviceId":"{{{id}}}","metric":"powerWatts"}""");

        Assert.True(IsError(result));
        Assert.Contains("argument 'deviceId' is longer than 64 characters", Text(result), StringComparison.Ordinal);
        Assert.Empty(stub.Reads);
    }

    [Fact]
    public async Task The_defaults_are_the_whole_window_thirty_points_and_no_observation()
    {
        var stub = new StubHardwareHistory();
        var result = await McpRun.HardwareHistoryToolAsync(stub, CpuClock);

        Assert.False(IsError(result));
        var query = Assert.Single(stub.Reads);
        Assert.Equal(new HardwareSeriesKey(HardwareHistoryCategory.Cpu, "cpu", "effectiveClockMhz"), query.Key);
        Assert.Equal(TimeSpan.FromSeconds(120), query.Window);
        Assert.Equal(30, query.Limit);
        Assert.Empty(stub.Observes);
    }

    [Fact]
    public async Task observeSec_asks_the_history_to_observe_that_long_with_the_window_and_limit_given()
    {
        var stub = new StubHardwareHistory();
        var result = await McpRun.HardwareHistoryToolAsync(
            stub, """{"category":"gpu","deviceId":"gpu-1","metric":"hotspotCelsius","windowSec":30,"limit":5,"observeSec":10}""");

        Assert.False(IsError(result));
        Assert.Empty(stub.Reads);
        var (query, observeFor) = Assert.Single(stub.Observes);
        Assert.Equal(new HardwareSeriesKey(HardwareHistoryCategory.Gpu, "gpu-1", "hotspotCelsius"), query.Key);
        Assert.Equal(TimeSpan.FromSeconds(30), query.Window);
        Assert.Equal(5, query.Limit);
        Assert.Equal(TimeSpan.FromSeconds(10), observeFor);
    }

    [Fact]
    public async Task The_category_is_read_without_regard_to_case_and_observeSec_zero_is_a_plain_read()
    {
        var stub = new StubHardwareHistory();
        var result = await McpRun.HardwareHistoryToolAsync(stub, """{"category":"GPU","deviceId":"gpu-1","metric":"powerWatts","observeSec":0}""");

        Assert.False(IsError(result));
        Assert.Equal(HardwareHistoryCategory.Gpu, Assert.Single(stub.Reads).Key.Category);
        Assert.Empty(stub.Observes);
        Assert.Equal("gpu", (string?)result["structuredContent"]!["category"]);
    }

    [Fact]
    public async Task The_answer_has_the_fixed_shape_and_the_text_is_the_structured_content()
    {
        var stub = new StubHardwareHistory
        {
            OnRead = (q, _) => Task.FromResult(Series(q, Point(0, 4200, cut: HardwareSegmentCut.Start), Point(2, 4300), Point(10, 4100, segment: 1, cut: HardwareSegmentCut.Gap, quality: "delayed"))),
        };
        var result = await McpRun.HardwareHistoryToolAsync(stub, CpuClock);

        Assert.False(IsError(result));
        var content = Assert.Single(result["content"]!.AsArray())!;
        Assert.Equal("text", (string?)content["type"]);
        var structured = result["structuredContent"]!.AsObject();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse((string)content["text"]!), structured), "the text and the structured content differ");

        Assert.Equal(
            ["format", "schemaVersion", "redacted", "category", "deviceId", "metric", "topologyGeneration", "fromUtc", "toUtc", "periodMs", "seriesState", "points", "truncated", "droppedCount"],
            structured.Select(p => p.Key).ToArray());
        Assert.Equal("pcm-hardware-history/1", (string?)structured["format"]);
        Assert.Equal("1", (string?)structured["schemaVersion"]);
        Assert.True((bool)structured["redacted"]!);
        Assert.Equal("cpu", (string?)structured["category"]);
        Assert.Equal("cpu", (string?)structured["deviceId"]);
        Assert.Equal("effectiveClockMhz", (string?)structured["metric"]);
        Assert.Equal("cpu:8", (string?)structured["topologyGeneration"]);
        Assert.Equal("2026-11-30T02:58:00.000Z", (string?)structured["fromUtc"]);
        Assert.Equal("2026-11-30T03:00:00.000Z", (string?)structured["toUtc"]);
        Assert.Equal(2000, (int)structured["periodMs"]!);
        Assert.Equal("ok", (string?)structured["seriesState"]);
        Assert.False((bool)structured["truncated"]!);
        Assert.Equal(0, (int)structured["droppedCount"]!);

        var points = structured["points"]!.AsArray();
        Assert.Equal(3, points.Count);
        Assert.Equal(["2026-11-30T03:00:00.000Z", "2026-11-30T03:00:02.000Z", "2026-11-30T03:00:10.000Z"], points.Select(p => (string)p!["takenAtUtc"]!).ToArray());
        var first = points[0]!.AsObject();
        Assert.Equal(["takenAtUtc", "intervalMs", "reading", "segment", "cut"], first.Select(p => p.Key).ToArray());
        Assert.Equal(2000, (int)first["intervalMs"]!);
        Assert.Equal(["value", "status", "source"], first["reading"]!.AsObject().Select(p => p.Key).ToArray());
        Assert.Equal(4200, (double)first["reading"]!["value"]!);
        Assert.Equal("ok", (string?)first["reading"]!["status"]);
        Assert.Equal("pdh", (string?)first["reading"]!["source"]);
        Assert.Equal("start", (string?)first["cut"]);
        Assert.Equal(0, (int)first["segment"]!);
        Assert.Null(points[1]!["cut"]);
        Assert.Null(points[1]!["quality"]);
        Assert.Equal("gap", (string?)points[2]!["cut"]);
        Assert.Equal(1, (int)points[2]!["segment"]!);
        Assert.Equal("delayed", (string?)points[2]!["quality"]);
    }

    [Fact]
    public async Task A_point_without_a_value_keeps_its_status_and_detail_and_an_empty_series_keeps_its_reason()
    {
        var stub = new StubHardwareHistory
        {
            OnRead = (q, _) => Task.FromResult(new HardwareHistorySeries(
                q.Key, "cpu:8", T0.AddSeconds(-120), T0, 2000, ValueStatus.NotCollected, "counterGap",
                [new HardwareHistoryPoint(T0, 2000, Value.NotCollected<double>("pdh", "counterGap"), null, 0, HardwareSegmentCut.Start)], Truncated: false, DroppedCount: 0)),
        };
        var result = await McpRun.HardwareHistoryToolAsync(stub, CpuClock);

        var structured = result["structuredContent"]!;
        Assert.Equal("notCollected", (string?)structured["seriesState"]);
        Assert.Equal("counterGap", (string?)structured["reason"]);
        var reading = structured["points"]![0]!["reading"]!.AsObject();
        Assert.False(reading.ContainsKey("value"));
        Assert.Equal("notCollected", (string?)reading["status"]);
        Assert.Equal("pdh", (string?)reading["source"]);
        Assert.Equal("counterGap", (string?)reading["detail"]);

        var empty = await McpRun.HardwareHistoryToolAsync(new StubHardwareHistory(), CpuClock);
        var emptyStructured = empty["structuredContent"]!.AsObject();
        Assert.Equal("notCollected", (string?)emptyStructured["seriesState"]);
        Assert.Equal("noObservation", (string?)emptyStructured["reason"]);
        Assert.True(emptyStructured.ContainsKey("topologyGeneration"));
        Assert.Null(emptyStructured["topologyGeneration"]);
        Assert.Empty(emptyStructured["points"]!.AsArray());
        Assert.False((bool)emptyStructured["truncated"]!);
    }

    [Fact]
    public async Task A_gone_series_says_so_with_its_reason_and_what_was_dropped()
    {
        var stub = new StubHardwareHistory
        {
            OnRead = (q, _) => Task.FromResult(new HardwareHistorySeries(
                q.Key, "gpu:2", T0.AddSeconds(-120), T0, 2000, ValueStatus.Gone, HardwareHistoryReasons.DeviceGone, [], Truncated: true, DroppedCount: 7)),
        };
        var result = await McpRun.HardwareHistoryToolAsync(stub, """{"category":"gpu","deviceId":"gpu-1","metric":"powerWatts"}""");

        Assert.False(IsError(result));
        var structured = result["structuredContent"]!;
        Assert.Equal("gone", (string?)structured["seriesState"]);
        Assert.Equal("deviceGone", (string?)structured["reason"]);
        Assert.Equal("gpu:2", (string?)structured["topologyGeneration"]);
        Assert.True((bool)structured["truncated"]!);
        Assert.Equal(7, (int)structured["droppedCount"]!);
        Assert.Empty(structured["points"]!.AsArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_answer_is_redacted_whatever_the_server_was_started_with_and_both_copies_are_the_same(bool serverRedacts)
    {
        var stub = new StubHardwareHistory
        {
            OnRead = (q, _) => Task.FromResult(Series(q, new HardwareHistoryPoint(
                T0, 2000, new Value<double>(1, ValueStatus.Ok, "pdh", @"counter log at C:\Users\alice\pdh.log on \\PCNAME\share"), @"C:\Users\alice", 0, HardwareSegmentCut.Start))),
        };
        var result = await McpRun.HardwareHistoryToolAsync(stub, CpuClock, redact: serverRedacts, historyRedactor: Alice);

        Assert.False(IsError(result));
        var text = Text(result);
        Assert.DoesNotContain("alice", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PCNAME", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%", text, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", result["structuredContent"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(text), result["structuredContent"]), "the text and the structured content differ");
        Assert.True((bool)result["structuredContent"]!["redacted"]!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_exception_of_the_history_is_an_error_with_its_type_and_a_redacted_message(bool serverRedacts)
    {
        var stub = new StubHardwareHistory
        {
            OnRead = (_, _) => throw new InvalidOperationException(@"the counter file C:\Users\alice\boom.blg is in use"),
        };
        var result = await McpRun.HardwareHistoryToolAsync(stub, CpuClock, redact: serverRedacts, historyRedactor: Alice);

        Assert.True(IsError(result));
        // 12-15: the type of the exception only (one rule for every tool); the message, with its path, is dropped whole.
        Assert.Equal("InvalidOperationException", Text(result));
        Assert.DoesNotContain("alice", Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Null(result["structuredContent"]);
    }

    [Fact]
    public async Task An_observing_call_shares_the_one_observation_slot()
    {
        // 12-10 CI: with a timed 500 ms observation the second call could come after it had ended (a starved runner). The first
        // observation now holds the slot until the second call has been answered, so the order does not depend on the clock.
        using var services = McpRun.Services();
        using var input = new LiveInput();
        using var sink = new LineSink();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stub = new StubHardwareHistory
        {
            OnObserve = async (q, _, ct) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ct);
                return Series(q, Point(0, 1, cut: HardwareSegmentCut.Start));
            },
        };
        var server = new McpServer(services.Insights, services.Redactor, "9.9.9", McpRun.EmptyHistory(), TimeSpan.FromSeconds(45), null,
            partyView: null, gpuOffered: null, hardwareHistory: stub);
        var run = server.RunAsync(input, sink, CancellationToken.None);
        input.Send(McpRun.Initialize);
        input.Send(McpRun.Initialized);
        input.Send(McpRun.Call("one", "get_hardware_history", """{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","observeSec":5}"""));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        input.Send(McpRun.Call("two", "list_processes"));
        await sink.WaitForLinesAsync(2);
        release.SetResult();
        input.Finish();
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        var messages = sink.Messages;
        var results = new[] { McpRun.Reply(messages, "one")["result"]!, McpRun.Reply(messages, "two")["result"]! };
        Assert.Equal(1, results.Count(IsError));
        Assert.Contains("another observation", Text(results.Single(IsError)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_over_the_content_cap_is_an_error_that_names_the_arguments_to_shrink()
    {
        var detail = new string('d', 2000);
        var stub = new StubHardwareHistory
        {
            OnRead = (q, _) => Task.FromResult(Series(
                q,
                Enumerable.Range(0, 60).Select(i => new HardwareHistoryPoint(
                    T0.AddSeconds(2 * i), 2000, new Value<double>(i, ValueStatus.Ok, "pdh", detail), null, 0, i == 0 ? HardwareSegmentCut.Start : null)).ToArray())),
        };
        var result = await McpRun.HardwareHistoryToolAsync(stub, """{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","limit":60,"windowSec":120}""");

        Assert.True(IsError(result));
        var text = Text(result);
        Assert.Contains("'limit'", text, StringComparison.Ordinal);
        Assert.Contains("(it was 60)", text, StringComparison.Ordinal);
        Assert.Contains("'windowSec'", text, StringComparison.Ordinal);
        Assert.Contains("(it was 120)", text, StringComparison.Ordinal);
        Assert.Contains("65536", text, StringComparison.Ordinal);
        Assert.DoesNotContain("dddd", text, StringComparison.Ordinal);
        Assert.Null(result["structuredContent"]);
    }

    [Fact]
    public async Task An_observation_that_outlives_the_deadline_is_an_error_not_a_hang()
    {
        using var services = McpRun.Services();
        var stub = new StubHardwareHistory
        {
            OnObserve = async (_, _, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("unreachable");
            },
        };
        var sink = new LineSink();
        var server = new McpServer(services.Insights, services.Redactor, "9.9.9", McpRun.EmptyHistory(), TimeSpan.FromMilliseconds(200), hardwareHistory: stub);
        var lines = new[] { McpRun.Initialize, McpRun.Initialized, McpRun.Call("c", "get_hardware_history", """{"category":"cpu","deviceId":"cpu","metric":"effectiveClockMhz","observeSec":30}""") };

        await server.RunAsync(new StringReader(string.Join("\n", lines) + "\n"), sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        var result = McpRun.Reply(sink.Messages, "c")["result"]!;
        Assert.True(IsError(result));
        Assert.Contains("took too long", Text(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_old_protocol_version_gets_the_text_only()
    {
        var stub = new StubHardwareHistory
        {
            OnRead = (q, _) => Task.FromResult(Series(q, Point(0, 1, cut: HardwareSegmentCut.Start))),
        };
        var result = await McpRun.HardwareHistoryToolAsync(stub, CpuClock, version: "2024-11-05");

        Assert.False(IsError(result));
        Assert.Null(result["structuredContent"]);
        Assert.Equal("pcm-hardware-history/1", (string?)JsonNode.Parse(Text(result))!["format"]);
    }

    private static bool IsError(JsonNode result) => result["isError"] is JsonNode flag && (bool)flag;

    private static string Text(JsonNode result) => (string)result["content"]![0]!["text"]!;

    private static HardwareHistorySeries Series(HardwareHistoryQuery query, params HardwareHistoryPoint[] points) =>
        new(query.Key, "cpu:8", T0 - query.Window, T0, 2000, ValueStatus.Ok, null, points, Truncated: false, DroppedCount: 0);

    private static HardwareHistoryPoint Point(int atSec, double value, int segment = 0, HardwareSegmentCut? cut = null, string? quality = null) =>
        new(T0.AddSeconds(atSec), 2000, Value.Ok(value, "pdh"), quality, segment, cut);

    /// <summary>A history that answers from the test's functions and keeps every query it was asked.</summary>
    private sealed class StubHardwareHistory : IReadOnlyHardwareHistory
    {
        public Func<HardwareHistoryQuery, CancellationToken, Task<HardwareHistorySeries>> OnRead { get; init; } = (q, _) => Task.FromResult(Empty(q));

        public Func<HardwareHistoryQuery, TimeSpan, CancellationToken, Task<HardwareHistorySeries>> OnObserve { get; init; } = (q, _, _) => Task.FromResult(Empty(q));

        public List<HardwareHistoryQuery> Reads { get; } = [];

        public List<(HardwareHistoryQuery Query, TimeSpan ObserveFor)> Observes { get; } = [];

        public Task<HardwareHistorySeries> ReadAsync(HardwareHistoryQuery query, CancellationToken ct)
        {
            lock (Reads)
            {
                Reads.Add(query);
            }

            return OnRead(query, ct);
        }

        public Task<HardwareHistorySeries> ObserveAsync(HardwareHistoryQuery query, TimeSpan observeFor, CancellationToken ct)
        {
            lock (Observes)
            {
                Observes.Add((query, observeFor));
            }

            return OnObserve(query, observeFor, ct);
        }

        private static HardwareHistorySeries Empty(HardwareHistoryQuery query) =>
            new(query.Key, null, T0 - query.Window, T0, 2000, ValueStatus.NotCollected, HardwareHistoryReasons.NoObservation, [], Truncated: false, DroppedCount: 0);
    }
}
