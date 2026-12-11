using System.Text.Json.Nodes;
using PcMieru.Checks;
using PcMieru.Checks.SystemInfo;
using PcMieru.Cli.Mcp;
using PcMieru.Core;
using PcMieru.Core.Reporting;
using PcMieru.Party.View;

namespace PcMieru.Cli.Tests;

public class McpStartupTests
{
    private const string Stamp = "2026-12-11T00:00:00Z";
    private const string Source = "taskScheduler";

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"category":null}""")]
    [InlineData("""{"category":"all"}""")]
    [InlineData("""{"category":false}""")]
    [InlineData("""{"category":"tasks","limit":0}""")]
    [InlineData("""{"category":"tasks","limit":65}""")]
    [InlineData("""{"category":"tasks","limit":null}""")]
    [InlineData("""{"category":"tasks","limit":1.5}""")]
    [InlineData("""{"category":"tasks","limit":"1"}""")]
    [InlineData("""{"category":"tasks","startUtc":"2026-12-11T00:00:00Z"}""")]
    [InlineData("""{"category":"startup","endUtc":"2026-12-11T00:00:00Z"}""")]
    [InlineData("""{"category":"tasks","confirmed":true,"command":"DO-NOT-EXECUTE"}""")]
    [InlineData("""{"category":"tasks","DO-NOT-EXECUTE":true}""")]
    public async Task Invalid_and_operating_arguments_cannot_reach_the_read_interface(string arguments)
    {
        var reader = new Reader();
        var reply = await Call(reader, arguments);
        Assert.True((bool)reply["isError"]!);
        Assert.Null(reader.Query);
        Assert.DoesNotContain("DO-NOT-EXECUTE", reply.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reply_has_identical_JSON_forms_and_preserves_false_and_zero_without_a_window_or_proposals()
    {
        var reader = new Reader();
        using var folder = new TempFolder(create: true);
        var reply = await Call(reader, """{"category":"tasks"}""", folder);
        Assert.False((bool)reply["isError"]!);
        Assert.Equal(20, reader.Query!.Limit);
        Assert.Equal("tasks", reader.Query.Category);
        var data = reply["structuredContent"]!;
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse((string)reply["content"]![0]!["text"]!)));
        Assert.Equal("pcm-win-startup/1", (string)data["format"]!);
        Assert.True((bool)data["redacted"]!);
        Assert.Null(data["window"]);
        Assert.Null(data["proposals"]);
        var row = Assert.Single(data["entries"]!["value"]!.AsArray())!;
        Assert.Equal("s1", (string)row["ref"]!);
        Assert.Equal("scheduledTask", (string)row["kind"]!);
        Assert.False((bool)row["fields"]!["enabled"]!["value"]!);
        Assert.Equal(0, (int)row["fields"]!["lastTaskResult"]!["value"]!);
        Assert.Null(row["fields"]!["lastRunTimeUtc"]!["value"]);
        Assert.Null(data["coverage"]![0]!["oldestAvailableUtc"]);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
    }

    [Fact]
    public async Task Reader_failure_and_busy_remain_bounded_and_hide_exception_details()
    {
        using var folder = new TempFolder(create: true);
        var reader = new Reader { Failure = new IOException(@"SECRET-HOST C:\Users\Alice [::1] DO-NOT-EXECUTE") };
        var reply = await Call(reader, """{"category":"startup","limit":64}""", folder);
        Assert.Equal(64, reader.Query!.Limit);
        Assert.True((bool)reply["isError"]!);
        var text = (string)reply["content"]![0]!["text"]!;
        Assert.Equal("Windows startup could not be read", text);
        Assert.Null(reply["structuredContent"]);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));

        reply = await Call(new Reader { Busy = true }, """{"category":"tasks"}""");
        Assert.True((bool)reply["isError"]!);
        Assert.StartsWith("busy:", (string)reply["content"]![0]!["text"]!);
    }

    private static async Task<JsonNode> Call(Reader reader, string arguments, TempFolder? folder = null)
    {
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("startup", WindowsStartupTool.Name, arguments));
        using var sink = new LineSink();
        var server = new McpServer(services.Insights, services.Redactor, "test",
            folder is null ? McpRun.EmptyHistory() : CheckHistory.OpenReadOnly(folder.Checks),
            TimeSpan.FromSeconds(45), historyRedactor: new SimpleRedactor(new("Alice", "SECRET-HOST", @"C:\Users\Alice"), true),
            partyView: folder is null ? new NoPartyView() : new PartyViewReader(new(folder.Path)), startup: reader);
        await server.RunAsync(input, sink, CancellationToken.None);
        return McpRun.Reply(sink.Messages, "startup")["result"]!;
    }

    private sealed class Reader : IReadOnlyWindowsStartup
    {
        public StartupQuery? Query { get; private set; }
        public Exception? Failure { get; init; }
        public bool Busy { get; init; }

        public Task<WindowsStartup?> ReadAsync(StartupQuery query, CancellationToken cancellationToken)
        {
            Query = query;
            if (Failure is not null)
            {
                return Task.FromException<WindowsStartup?>(Failure);
            }
            if (Busy)
            {
                return Task.FromResult<WindowsStartup?>(null);
            }
            var fields = new StartupFields(State: Value.Ok("disabled", Source), Enabled: Value.Ok(false, Source),
                LastRunTimeUtc: Value.NotCollected<string>(Source, "fieldMissing"), LastTaskResult: Value.Ok(0, Source));
            StartupEntry[] rows = [new("s1", "scheduledTask", fields)];
            return Task.FromResult<WindowsStartup?>(new(Stamp, Value.Ok(rows, Source),
                [new(Source, Value.Ok(1, Source), true, [], null)], false, []));
        }
    }
}
