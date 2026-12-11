using System.Text.Json.Nodes;
using PcMieru.Checks;
using PcMieru.Checks.SystemInfo;
using PcMieru.Cli.Mcp;
using PcMieru.Core;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Tests;

public sealed class McpReliabilityTests
{
    private const string Name = "get_windows_reliability";
    private const string Stamp = "2026-11-01T00:00:00Z";
    private const string Source = "wmi:Win32_ReliabilityRecords";

    [Theory]
    [InlineData("""{"category":"system"}""")]
    [InlineData("""{"category":null}""")]
    [InlineData("""{"limit":91}""")]
    [InlineData("""{"limit":"10"}""")]
    [InlineData("""{"limit":1.5}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00+00:00","endUtc":"2000-01-02T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-04-01T00:00:00Z","endUtc":"2000-01-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00Z","endUtc":"2000-04-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"9999-01-01T00:00:00Z","endUtc":"9999-01-02T00:00:00Z"}""")]
    [InlineData("""{"wql":"SELECT SECRET-HOST"}""")]
    [InlineData("""{"confirmed":true}""")]
    public async Task Invalid_arguments_never_reach_the_read_interface(string arguments)
    {
        var reader = new FakeReader();
        var result = await Call(reader, arguments);
        Assert.True((bool)result["isError"]!);
        Assert.Null(reader.Query);
        Assert.DoesNotContain("SECRET-HOST", result.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_wire_forms_keep_typed_values_and_apply_redaction_with_no_redact()
    {
        var reader = new FakeReader { Result = Report([Record("r1", "Alice")]) };
        var reply = await Call(reader, """{"startUtc":"2000-01-01T00:00:00.00000000001Z","endUtc":"2000-01-02T00:00:00Z","category":"records"}""");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse((string)reply["content"]![0]!["text"]!)));
        Assert.Equal("pcm-win-reliability/1", (string)data["format"]!);
        Assert.True((bool)data["redacted"]!);
        Assert.Null(data["stability"]);
        Assert.Equal("2000-01-01T00:00:00.00000000001Z", (string)data["window"]!["startUtc"]!);
        Assert.Equal("records", reader.Query!.Category);
        Assert.Equal(1, reader.Query.StartUtc.Ticks % TimeSpan.TicksPerSecond);
        var fields = data["records"]!["value"]![0]!["fields"]!;
        Assert.Equal(0u, fields["eventIdentifier"]!["value"]!.GetValue<uint>());
        Assert.Equal("redacted", (string)fields["sourceName"]!["detail"]!);
        Assert.Null(fields["sourceName"]!["value"]);
        Assert.DoesNotContain("Alice", reply.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Default_window_and_index_precision_survive_serialization()
    {
        const double exact = 7.123456789012345;
        const string source = "wmi:Win32_ReliabilityStabilityMetrics";
        var reader = new FakeReader
        {
            Result = Report([]) with
            {
                Stability = Value.Ok<ReliabilityEntry<ReliabilityStabilityFields>[]>(
                    [new("s1", "stabilityMetric", new(Value.Ok(Stamp, source), Value.Ok(exact, source)))], source),
            },
        };
        var reply = await Call(reader, "{}");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        Assert.Equal(exact, data["stability"]!["value"]![0]!["fields"]!["systemStabilityIndex"]!["value"]!.GetValue<double>());
        Assert.Equal(TimeSpan.FromDays(30), reader.Query!.EndUtc - reader.Query.StartUtc);
        Assert.Equal(reader.Query.TakenAtUtc, reader.Query.EndUtc);
        Assert.Equal(30, reader.Query.Limit);
    }

    [Fact]
    public async Task Size_reduction_keeps_newest_entries_and_is_reported()
    {
        var records = Enumerable.Range(1, 90).Select(i => Record($"r{i}", "Application Error",
            FormattableString.Invariant($"2026-11-01T00:{i / 60:D2}:{i % 60:D2}Z"))).ToArray();
        var reader = new FakeReader { Result = Report(records) };
        var reply = await Call(reader, """{"limit":90}""");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        var rows = data["records"]!["value"]!.AsArray();
        Assert.InRange(rows.Count, 1, 89);
        Assert.Equal("r90", (string)rows[^1]!["ref"]!);
        Assert.True((bool)data["truncated"]!);
        Assert.Contains(data["warnings"]!.AsArray(), warning => (string?)warning?["code"] == "resultLimit");
        Assert.InRange(((string)reply["content"]![0]!["text"]!).Length, 1, 32768);
    }

    [Fact]
    public async Task Errors_never_return_exception_text_and_the_reader_leaves_storage_empty()
    {
        using var folder = new TempFolder(create: true);
        var failure = await Call(new FakeReader { Error = new IOException(@"C:\Users\Alice\SECRET-HOST") }, "{}", folder.Path);
        Assert.True((bool)failure["isError"]!);
        Assert.DoesNotContain("SECRET-HOST", failure.ToJsonString(), StringComparison.Ordinal);
        var busy = await Call(new FakeReader { Result = null }, "{}", folder.Path);
        Assert.True((bool)busy["isError"]!);
        Assert.Contains("busy", busy.ToJsonString(), StringComparison.Ordinal);
        var ok = await Call(new FakeReader(), "{}", folder.Path);
        Assert.False((bool)ok["isError"]!);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
    }

    private static ReliabilityEntry<ReliabilityRecordFields> Record(string reference, string name, string stamp = Stamp) =>
        new(reference, "reliabilityRecord", new(Value.Ok(stamp, Source), Value.Ok(name, Source),
            Value.Ok("Application", Source), Value.Ok(0u, Source)));

    private static WindowsReliability Report(ReliabilityEntry<ReliabilityRecordFields>[] rows) =>
        new(Stamp, new(Stamp, Stamp), Value.Ok(rows, Source), null, [], false, []);

    private static async Task<JsonNode> Call(FakeReader reader, string arguments, string? folder = null)
    {
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("c", Name, arguments));
        using var sink = new LineSink();
        var history = folder is null ? McpRun.EmptyHistory() : CheckHistory.OpenReadOnly(Path.Combine(folder, "checks"));
        var server = new McpServer(services.Insights, services.Redactor, "test", history, TimeSpan.FromSeconds(45),
            historyRedactor: new SimpleRedactor(new("Alice", "SECRET-HOST", @"C:\Users\Alice"), true), reliability: reader);
        await server.RunAsync(input, sink, CancellationToken.None);
        return McpRun.Reply(sink.Messages, "c")["result"]!;
    }

    private sealed class FakeReader : IReadOnlyWindowsReliability
    {
        public ReliabilityQuery? Query { get; private set; }
        public WindowsReliability? Result { get; init; } = Report([]);
        public Exception? Error { get; init; }

        public Task<WindowsReliability?> ReadAsync(ReliabilityQuery query, CancellationToken cancellationToken)
        {
            Query = query;
            return Error is null ? Task.FromResult(Result) : Task.FromException<WindowsReliability?>(Error);
        }
    }
}
