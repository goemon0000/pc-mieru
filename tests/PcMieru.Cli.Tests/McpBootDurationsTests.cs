using System.Text.Json.Nodes;
using PcMieru.Checks;
using PcMieru.Checks.SystemInfo;
using PcMieru.Cli.Mcp;
using PcMieru.Core;
using PcMieru.Core.Reporting;
using PcMieru.Party.View;

namespace PcMieru.Cli.Tests;

public class McpBootDurationsTests
{
    private const string Stamp = "2000-01-01T00:00:00Z";
    private const string Source = "diagnosticsPerformance";
    private const string Provider = "Microsoft-Windows-Diagnostics-Performance";
    private const string Channel = Provider + "/Operational";

    [Theory]
    [InlineData("""{"category":"application"}""")]
    [InlineData("""{"category":null}""")]
    [InlineData("""{"limit":0}""")]
    [InlineData("""{"limit":51}""")]
    [InlineData("""{"limit":"1"}""")]
    [InlineData("""{"limit":1.5}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00Z","endUtc":"2000-02-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-02T00:00:00Z","endUtc":"2000-01-01T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"2000-01-01T00:00:00+00:00","endUtc":"2000-01-02T00:00:00Z"}""")]
    [InlineData("""{"startUtc":"9998-01-01T00:00:00Z","endUtc":"9998-01-02T00:00:00Z"}""")]
    [InlineData("""{"confirmed":true}""")]
    [InlineData("""{"command":"SECRET-HOST"}""")]
    public async Task Invalid_or_operating_arguments_do_not_reach_the_reader(string arguments)
    {
        var reader = new FakeReader(Report());
        var result = await Call(reader, arguments);
        Assert.True((bool)result["isError"]!);
        Assert.Null(reader.Query);
        Assert.DoesNotContain("SECRET-HOST", result.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_formats_keep_numeric_milliseconds_zero_UTC_and_only_the_category_fields()
    {
        var reader = new FakeReader(Report(new BootDurationEntry("e1", "boot", Channel, Provider, 100, 2, 2, Stamp,
            new(Value.Ok(41800u, Source), Value.Ok(41800u, Source), Value.Ok(0u, Source),
                StartUtc: Value.Ok(Stamp, Source), EndUtc: Value.NotCollected<string>(Source, "fieldMissing")))));
        var reply = await Call(reader,
            """{"startUtc":"2000-01-01T00:00:00.000000001Z","endUtc":"2000-01-02T00:00:00Z","category":"boot","limit":5}""");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse((string)reply["content"]![0]!["text"]!)));
        Assert.Equal("pcm-win-boot/1", (string)data["format"]!);
        Assert.True((bool)data["redacted"]!);
        Assert.Equal("2000-01-01T00:00:00.000000001Z", (string)data["window"]!["startUtc"]!);
        Assert.Equal(1, reader.Query!.StartUtc.Ticks % TimeSpan.TicksPerSecond);
        Assert.Equal("boot", reader.Query.Category);
        Assert.Equal(5, reader.Query.Limit);
        var fields = data["entries"]!["value"]![0]!["fields"]!;
        Assert.Equal(41800u, (uint)fields["bootTimeMs"]!["value"]!);
        Assert.Equal(0u, (uint)fields["bootPostBootTimeMs"]!["value"]!);
        Assert.Equal(Stamp, (string)fields["startUtc"]!["value"]!);
        Assert.Equal("notCollected", (string)fields["endUtc"]!["status"]!);
        Assert.Null(fields["endUtc"]!["value"]);
        Assert.Null(fields["shutdownTimeMs"]);
    }

    [Fact]
    public async Task Denied_returns_only_the_manual_guidance_id_and_leaves_the_test_stores_untouched()
    {
        using var folder = new TempFolder(create: true);
        var reader = new FakeReader(Report() with
        {
            Entries = Value.Denied<BootDurationEntry[]>("windowsEventLog", "accessDenied"),
            GuidanceId = "boot_log_recent",
        });
        var reply = await Call(reader, "{}", folder);
        Assert.False((bool)reply["isError"]!);
        Assert.Equal("all", reader.Query!.Category);
        Assert.Equal(20, reader.Query.Limit);
        Assert.Equal(TimeSpan.FromDays(7), reader.Query.EndUtc - reader.Query.StartUtc);
        var data = reply["structuredContent"]!;
        Assert.Equal("denied", (string)data["entries"]!["status"]!);
        Assert.Equal("boot_log_recent", (string)data["guidanceId"]!);
        Assert.Null(data["proposals"]);
        Assert.DoesNotContain("wevtutil", reply.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
    }

    [Fact]
    public async Task Both_formats_apply_always_on_redaction_and_hide_exception_text()
    {
        var report = Report() with
        {
            Warnings = [new("test", @"C:\Users\Alice SECRET-HOST 10.1.2.3 2001:db8::1")],
        };
        var reply = await Call(new FakeReader(report), "{}");
        Assert.False((bool)reply["isError"]!);
        var message = (string)reply["structuredContent"]!["warnings"]![0]!["message"]!;
        Assert.Contains("%USERPROFILE%", message, StringComparison.Ordinal);
        Assert.Contains("<host>", message, StringComparison.Ordinal);
        Assert.Contains("<ip>", message, StringComparison.Ordinal);
        Assert.True(JsonNode.DeepEquals(reply["structuredContent"], JsonNode.Parse((string)reply["content"]![0]!["text"]!)));

        var error = await Call(new FakeReader(null) { Failure = new IOException(@"C:\Users\Alice\SECRET-HOST") }, "{}");
        Assert.True((bool)error["isError"]!);
        Assert.DoesNotContain("SECRET-HOST", error.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Response_budget_keeps_the_latest_prefix_and_reports_truncation()
    {
        var rows = Enumerable.Range(1, 50).Select(i => new BootDurationEntry($"e{i}", "boot", Channel, Provider, 100, 2, 2, Stamp,
            new(Value.Ok(41800u, Source), Value.Ok(40000u, Source), Value.Ok(1800u, Source),
                StartUtc: Value.Ok(Stamp, Source), EndUtc: Value.Ok(Stamp, Source)))).ToArray();
        var reply = await Call(new FakeReader(Report(rows)), """{"limit":50}""");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        var kept = data["entries"]!["value"]!.AsArray();
        Assert.InRange(kept.Count, 1, 49);
        Assert.Equal(rows.Take(kept.Count).Select(row => row.Ref), kept.Select(row => (string)row!["ref"]!));
        Assert.True((bool)data["truncated"]!);
        Assert.Equal("resultLimit", (string)Assert.Single(data["warnings"]!.AsArray())!["code"]!);
    }

    private static WindowsBootDurations Report(params BootDurationEntry[] rows) =>
        new(Stamp, new(Stamp, Stamp), Value.Ok(rows, "windowsEventLog"), [], false, [], null);

    private static async Task<JsonNode> Call(FakeReader reader, string arguments, TempFolder? folder = null)
    {
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("boot", WindowsBootDurationsTool.Name, arguments));
        using var sink = new LineSink();
        var server = new McpServer(services.Insights, services.Redactor, "test",
            folder is null ? McpRun.EmptyHistory() : CheckHistory.OpenReadOnly(folder.Checks),
            TimeSpan.FromSeconds(45), historyRedactor: new SimpleRedactor(new("Alice", "SECRET-HOST", @"C:\Users\Alice"), true),
            partyView: folder is null ? new NoPartyView() : new PartyViewReader(new(folder.Path)), bootDurations: reader);
        await server.RunAsync(input, sink, CancellationToken.None);
        return McpRun.Reply(sink.Messages, "boot")["result"]!;
    }

    private sealed class FakeReader(WindowsBootDurations? report) : IReadOnlyWindowsBootDurations
    {
        public BootDurationsQuery? Query { get; private set; }
        public Exception? Failure { get; init; }

        public Task<WindowsBootDurations?> ReadAsync(BootDurationsQuery query, CancellationToken cancellationToken)
        {
            Query = query;
            return Failure is null ? Task.FromResult(report) : Task.FromException<WindowsBootDurations?>(Failure);
        }
    }
}
