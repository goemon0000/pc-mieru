using System.Text.Json.Nodes;
using PcMieru.Checks;
using PcMieru.Checks.SystemInfo;
using PcMieru.Cli.Mcp;
using PcMieru.Core;
using PcMieru.Core.Reporting;
using PcMieru.Party.View;

namespace PcMieru.Cli.Tests;

public class McpDefenderTests
{
    private const string Stamp = "2026-12-11T00:00:00Z";
    private const string Source = "testDefender";
    private const string PrivateText = @"SECRET-HOST C:\Users\Alice 1.2.3.4 [2001:db8::1] DO-NOT-EXECUTE";

    [Theory]
    [InlineData("""{"category":"status","limit":1}""")]
    [InlineData("""{"category":"status","startUtc":"2000-01-01T00:00:00Z","endUtc":"2000-01-02T00:00:00Z"}""")]
    [InlineData("""{"category":null}""")]
    [InlineData("""{"category":false}""")]
    [InlineData("""{"category":"unknown"}""")]
    [InlineData("""{"limit":0}""")]
    [InlineData("""{"limit":51}""")]
    [InlineData("""{"limit":"1"}""")]
    [InlineData("""{"limit":1.5}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-02T00:00:00Z","endUtc":"2000-01-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00Z","endUtc":"2000-02-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2999-01-01T00:00:00Z","endUtc":"2999-01-02T00:00:00Z"}""")]
    [InlineData("""{"confirmed":true,"command":"DO-NOT-EXECUTE"}""")]
    [InlineData("""{"query":"DO-NOT-EXECUTE"}""")]
    public async Task Rejects_invalid_arguments_and_any_execution_request_before_reading(string arguments)
    {
        var reader = new Reader();
        var reply = await Call(reader, arguments);
        Assert.True((bool)reply["isError"]!);
        Assert.Null(reader.Query);
        Assert.DoesNotContain("DO-NOT-EXECUTE", reply.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identical_result_forms_keep_false_zero_and_independent_sources_without_storing_anything()
    {
        using var folder = new TempFolder(create: true);
        var reader = new Reader();
        var reply = await Call(reader, "{}", folder);
        Assert.False((bool)reply["isError"]!);
        Assert.Equal("all", reader.Query!.Category);
        Assert.Equal(20, reader.Query.Limit);
        Assert.Equal(TimeSpan.FromDays(7), reader.Query.EndUtc - reader.Query.StartUtc);
        var data = reply["structuredContent"]!;
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse((string)reply["content"]![0]!["text"]!)));
        Assert.Equal("pcm-win-defender/1", (string)data["format"]!);
        Assert.True((bool)data["redacted"]!);
        Assert.False((bool)data["statusReadings"]!["antivirusEnabled"]!["value"]!);
        Assert.Equal(0, (int)data["statusReadings"]!["antivirusSignatureAge"]!["value"]!);
        Assert.Null(data["statusReadings"]!["antivirusSignatureLastUpdated"]!["value"]);
        var detection = Assert.Single(data["detections"]!["value"]!.AsArray())!;
        Assert.Equal(2147925201L, (long)detection["fields"]!["threatId"]!["value"]!);
        Assert.False((bool)detection["fields"]!["actionSuccess"]!["value"]!);
        Assert.Equal(0, (int)detection["fields"]!["threatStatusId"]!["value"]!);
        Assert.Equal("accessDenied", (string)data["detectionEvents"]!["detail"]!);
        Assert.Null(data["proposals"]);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
    }

    [Fact]
    public async Task Errors_hide_source_text_even_with_the_ordinary_redactor_disabled()
    {
        var reply = await Call(new Reader { Failure = new IOException(PrivateText) }, """{"category":"status"}""");
        Assert.True((bool)reply["isError"]!);
        Assert.Equal("Windows Defender could not be read", (string)reply["content"]![0]!["text"]!);
        Assert.Null(reply["structuredContent"]);
    }

    [Fact]
    public async Task Oversized_response_preserves_coverage_and_trims_the_oldest_rows()
    {
        var reply = await Call(new Reader { Large = true }, """{"category":"detections","limit":50}""");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!.AsObject();
        Assert.True(WindowsCrashTimelineTool.Fits(data));
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse((string)reply["content"]![0]!["text"]!)));
        Assert.True((bool)data["truncated"]!);
        Assert.Equal(50, (int)data["coverage"]![0]!["read"]!["value"]!);
        Assert.Equal(50, (int)data["coverage"]![1]!["read"]!["value"]!);
        Assert.Equal("resultLimit", (string)data["warnings"]![0]!["code"]!);
        var events = data["detectionEvents"]!["value"]!.AsArray();
        var history = data["detections"]!["value"]!.AsArray();
        Assert.InRange(events.Count + history.Count, 1, 99);
        Assert.Equal(Enumerable.Range(1, events.Count).Select(n => $"e{n}"), events.Select(row => (string)row!["ref"]!));
        Assert.Equal(Enumerable.Range(1, history.Count).Select(n => $"d{n}"), history.Select(row => (string)row!["ref"]!));
    }

    private static async Task<JsonNode> Call(Reader reader, string arguments, TempFolder? folder = null)
    {
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("defender", WindowsDefenderTool.Name, arguments));
        using var sink = new LineSink();
        var server = new McpServer(services.Insights, services.Redactor, "test",
            folder is null ? McpRun.EmptyHistory() : CheckHistory.OpenReadOnly(folder.Checks),
            TimeSpan.FromSeconds(45), historyRedactor: new SimpleRedactor(new("Alice", "SECRET-HOST", @"C:\Users\Alice"), true),
            partyView: folder is null ? new NoPartyView() : new PartyViewReader(new(folder.Path)), defender: reader);
        await server.RunAsync(input, sink, CancellationToken.None);
        return McpRun.Reply(sink.Messages, "defender")["result"]!;
    }

    private sealed class Reader : IReadOnlyWindowsDefender
    {
        public DefenderQuery? Query { get; private set; }
        public Exception? Failure { get; init; }
        public bool Large { get; init; }

        public Task<WindowsDefender?> ReadAsync(DefenderQuery query, CancellationToken cancellationToken)
        {
            Query = query;
            if (Failure is not null)
            {
                return Task.FromException<WindowsDefender?>(Failure);
            }
            var status = new DefenderStatusReadings(Value.Ok(false, Source), Value.Ok(false, Source),
                Value.Ok(0u, Source), Value.NotCollected<string>(Source, "fieldMissing"));
            var fields = new DefenderDetectionFields(Value.Ok(Stamp, Source), Value.Ok(2147925201L, Source),
                Value.Ok((byte)0, Source), Value.Ok(false, Source));
            if (Large)
            {
                const string channel = "Microsoft-Windows-Windows Defender/Operational";
                const string provider = "Microsoft-Windows-Windows Defender";
                var eventFields = new DefenderEventFields(Value.Failed<long>(Source, "invalidField"),
                    Value.Failed<uint>(Source, "invalidField"), Value.Failed<uint>(Source, "invalidField"),
                    Value.NotCollected<uint>(Source, "fieldMissing"), Value.Failed<string>(Source, "invalidField"));
                var eventRows = Enumerable.Range(1, 50).Select(n => new DefenderEvent($"e{n}", "defenderDetection",
                    channel, provider, 1116, 0, Stamp, eventFields)).ToArray();
                var historyRows = Enumerable.Range(1, 50).Select(n => new DefenderDetection($"d{n}", "defenderDetectionHistory", fields)).ToArray();
                FailureCoverage[] coverage = [new(Source, Value.Ok(50, Source), null, true, [], null),
                    new("eventLog:" + channel, Value.Ok(50, Source), null, true, [], null)];
                return Task.FromResult<WindowsDefender?>(new(Stamp, new(Stamp, Stamp), null, Value.Ok(historyRows, Source),
                    Value.Ok(eventRows, Source), coverage, false, []));
            }
            DefenderDetection[] detections = [new("d1", "defenderDetectionHistory", fields)];
            return Task.FromResult<WindowsDefender?>(new(Stamp, new(Stamp, Stamp), status, Value.Ok(detections, Source),
                Value.Denied<DefenderEvent[]>(Source, "accessDenied"), [], false, []));
        }
    }
}
