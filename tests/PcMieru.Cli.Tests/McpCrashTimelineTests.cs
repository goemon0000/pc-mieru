using System.Text.Json.Nodes;
using PcMieru.Checks;
using PcMieru.Checks.SystemInfo;
using PcMieru.Cli.Mcp;
using PcMieru.Core;
using PcMieru.Core.Reporting;
using PcMieru.Party.View;

namespace PcMieru.Cli.Tests;

public class McpCrashTimelineTests
{
    private const string Name = "get_windows_crash_timeline";
    private const string Stamp = "2026-12-10T03:15:00Z";
    private static readonly TimelineOrigin App = new("Application", "Application Error");
    private static readonly TimelineOrigin Pnp = new("Microsoft-Windows-Kernel-PnP/Configuration", "Microsoft-Windows-Kernel-PnP");

    [Theory]
    [InlineData("""{"category":"driver"}""")]
    [InlineData("""{"limit":51}""")]
    [InlineData("""{"limit":1.5}""")]
    [InlineData("""{"limit":"1"}""")]
    [InlineData("""{"category":null}""")]
    [InlineData("""{"startUtc":"2026-12-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2026-11-01T00:00:00Z","endUtc":"2026-12-09T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00+00:00","endUtc":"2000-01-01T00:01:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00Z","endUtc":"2000-01-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00.00000000001Z","endUtc":"2000-01-31T00:00:00.00000000002Z"}""")]
    [InlineData("""{"startUtc":"9998-01-01T00:00:00Z","endUtc":"9998-01-02T00:00:00Z"}""")]
    [InlineData("""{"confirmed":true}""")]
    [InlineData("""{"xpath":"SECRET-HOST"}""")]
    public async Task Invalid_or_operating_arguments_never_reach_the_reader(string arguments)
    {
        var reader = new FakeTimeline();
        var result = await Call(reader, arguments);
        Assert.True((bool)result["isError"]!);
        Assert.Equal(0, reader.Calls);
        Assert.DoesNotContain("SECRET-HOST", result.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_formats_preserve_requested_precision_and_force_redaction()
    {
        var reader = new FakeTimeline
        {
            Result = Report([Entry("a", App), Entry("c", Pnp, new()
            {
                ["driverVersion"] = Value.Ok("10.20.30.40", "kernelPnp"),
                ["infName"] = Value.Ok("ALICE.inf", "kernelPnp"),
                ["status"] = Value.Ok("0x00000000", "kernelPnp"),
            })], [new("a", "c", 0, App, Pnp)]),
        };
        var reply = await Call(reader, """{"startUtc":"2000-01-01T00:00:00.00000000001Z","endUtc":"2000-01-01T00:01:00.00000000002Z","limit":5}""");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse((string)reply["content"]![0]!["text"]!)));
        Assert.True((bool)data["redacted"]!);
        Assert.Equal("2000-01-01T00:00:00.00000000001Z", (string)data["window"]!["startUtc"]!);
        Assert.Equal(1, reader.Query!.StartUtc.Ticks % TimeSpan.TicksPerSecond);
        Assert.Equal(1, reader.Query.EndUtc.Ticks % TimeSpan.TicksPerSecond);
        Assert.Equal(5, reader.Query.Limit);
        var fields = data["entries"]!["value"]![1]!["fields"]!;
        Assert.Equal("redacted", (string)fields["driverVersion"]!["detail"]!);
        Assert.Null(fields["driverVersion"]!["value"]);
        Assert.Equal("redacted", (string)fields["infName"]!["detail"]!);
        Assert.Equal("0x00000000", (string)fields["status"]!["value"]!);
        Assert.DoesNotContain("10.20.30.40", reply.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("ALICE", reply.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Power_loss_flags_and_WHEA_class_pass_through_redaction_unchanged()
    {
        var power = new TimelineOrigin("System", "Microsoft-Windows-Kernel-Power");
        var whea = new TimelineOrigin("System", "Microsoft-Windows-WHEA-Logger");
        var restart = new TimelineEntry("a", "unexpectedRestart", power.Channel, power.Provider, 41, 10, 2, Stamp, new()
        {
            ["bugcheckCode"] = Value.Ok("0x00000000", "kernelPower"),
            ["sleepInProgress"] = Value.Ok("false", "kernelPower"),
            ["powerButtonTimestampSet"] = Value.Ok("true", "kernelPower"),
            ["longPowerButtonPressDetected"] = Value.Ok("true", "kernelPower"),
        });
        var error = new TimelineEntry("c", "wheaHardwareError", whea.Channel, whea.Provider, 18, 0, 2, "2026-12-10T03:13:00Z", new()
        {
            ["errorClass"] = Value.Ok("processor", "wheaLogger"),
            ["severity"] = Value.Ok("uncorrected", "wheaLogger"),
            ["errorSource"] = Value.Ok("0", "wheaLogger"),
        });
        var reply = await Call(new FakeTimeline { Result = Report([restart, error], [new("a", "c", -120000, power, whea)]) }, "{}");
        Assert.False((bool)reply["isError"]!);
        var rows = reply["structuredContent"]!["entries"]!["value"]!.AsArray();
        var flags = rows[0]!["fields"]!;
        Assert.Equal("false", (string)flags["sleepInProgress"]!["value"]!);
        Assert.Equal("true", (string)flags["powerButtonTimestampSet"]!["value"]!);
        Assert.Equal("true", (string)flags["longPowerButtonPressDetected"]!["value"]!);
        var fields = rows[1]!["fields"]!;
        Assert.Equal("processor", (string)fields["errorClass"]!["value"]!);
        Assert.Equal("uncorrected", (string)fields["severity"]!["value"]!);
        Assert.Equal(-120000, (int)reply["structuredContent"]!["relations"]![0]!["deltaMs"]!);
    }

    [Fact]
    public async Task Response_budget_drops_low_priority_rows_and_their_relations_together()
    {
        var fields = Enumerable.Range(0, 9).ToDictionary(i => "field" + i, _ => Value.Ok(new string('x', 96), "eventLog"));
        var anchors = Enumerable.Range(1, 30).Select(i => Entry("a" + i, App, fields)).ToArray();
        var context = Enumerable.Range(1, 24).Select(i => Entry("c" + i, Pnp, fields)).ToArray();
        var links = context.Select((row, index) => new TimelineRelation(anchors[index].Ref, row.Ref, 0, App, Pnp)).ToArray();
        var reply = await Call(new FakeTimeline { Result = Report([.. anchors, .. context], links) }, "{}");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        Assert.True((bool)data["truncated"]!);
        Assert.True(((string)reply["content"]![0]!["text"]!).Length <= 32_768);
        var kept = data["entries"]!["value"]!.AsArray().Select(row => (string)row!["ref"]!).ToHashSet();
        Assert.NotEmpty(kept);
        Assert.True(kept.Count < anchors.Length + context.Length);
        foreach (var link in data["relations"]!.AsArray())
        {
            Assert.Contains((string)link!["contextRef"]!, kept);
            Assert.Contains((string)link["anchorRef"]!, kept);
        }
    }

    [Fact]
    public async Task Denied_sources_never_propose_or_run_commands_or_touch_the_test_stores()
    {
        using var folder = new TempFolder(create: true);
        using var services = McpRun.Services(redact: false);
        var original = Report([], []);
        var reader = new FakeTimeline { Result = original with
        {
            Entries = Value.Denied<TimelineEntry[]>("windowsEventLog", "accessDenied"),
            Warnings = [new("accessDenied", "Windows denied access to an event log.")],
        }};
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("c", Name));
        using var sink = new LineSink();
        var server = new McpServer(services.Insights, services.Redactor, "test", CheckHistory.OpenReadOnly(folder.Checks),
            new PartyViewReader(new(folder.Path)), crashTimeline: reader);
        await server.RunAsync(input, sink, CancellationToken.None);
        var data = McpRun.Reply(sink.Messages, "c")["result"]!["structuredContent"]!;
        Assert.Equal("denied", (string)data["entries"]!["status"]!);
        Assert.Null(data["proposals"]);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
    }

    [Fact]
    public async Task Reader_exceptions_and_busy_errors_are_fixed_and_safe()
    {
        var exception = await Call(new FakeTimeline { Failure = new IOException(@"C:\Users\ALICE\SECRET-HOST") }, "{}");
        Assert.True((bool)exception["isError"]!);
        Assert.DoesNotContain("SECRET-HOST", exception.ToJsonString(), StringComparison.Ordinal);
        var busy = await Call(new FakeTimeline { Result = null }, "{}");
        Assert.True((bool)busy["isError"]!);
        Assert.Contains("busy", busy.ToJsonString(), StringComparison.Ordinal);
    }

    private static TimelineEntry Entry(string reference, TimelineOrigin origin, Dictionary<string, Value<string>>? fields = null) =>
        new(reference, origin == App ? "applicationFault" : "deviceConfigured", origin.Channel, origin.Provider,
            origin == App ? 1000 : 400, 0, 2, Stamp, fields ?? []);

    private static WindowsCrashTimeline Report(TimelineEntry[] rows, TimelineRelation[] links) =>
        new(Stamp, new(Stamp, Stamp), Value.Ok(rows, "windowsEventLog"), links, [], false, []);

    private static async Task<JsonNode> Call(FakeTimeline reader, string arguments)
    {
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("c", Name, arguments));
        using var sink = new LineSink();
        var server = new McpServer(services.Insights, services.Redactor, "test", McpRun.EmptyHistory(), TimeSpan.FromSeconds(45),
            historyRedactor: new SimpleRedactor(new("Alice", "SECRET-HOST", @"C:\Users\ALICE"), true), crashTimeline: reader);
        await server.RunAsync(input, sink, CancellationToken.None);
        return McpRun.Reply(sink.Messages, "c")["result"]!;
    }

    private sealed class FakeTimeline : IReadOnlyWindowsCrashTimeline
    {
        public int Calls { get; private set; }
        public CrashTimelineQuery? Query { get; private set; }
        public WindowsCrashTimeline? Result { get; init; } = Report([], []);
        public Exception? Failure { get; init; }

        public Task<WindowsCrashTimeline?> ReadAsync(CrashTimelineQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            Query = query;
            return Failure is null ? Task.FromResult(Result) : Task.FromException<WindowsCrashTimeline?>(Failure);
        }
    }
}
