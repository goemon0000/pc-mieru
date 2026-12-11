using System.Text.Json.Nodes;
using PcMieru.Checks;
using PcMieru.Checks.SystemInfo;
using PcMieru.Cli.Mcp;
using PcMieru.Core;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Tests;

public sealed class McpFailuresTests
{
    private const string Stamp = "2025-12-10T01:00:00Z";
    private const string EventLog = "windowsEventLog";
    private const string Scm = "serviceControlManager";
    private const string Wmi = "wmi:Win32_Service";

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"category":"all"}""")]
    [InlineData("""{"category":null}""")]
    [InlineData("""{"category":"update","limit":51}""")]
    [InlineData("""{"category":"update","limit":"1"}""")]
    [InlineData("""{"category":"driver","limit":0}""")]
    [InlineData("""{"category":"driver","startUtc":"2000-01-01T00:00:00Z"}""")]
    [InlineData("""{"category":"service","startUtc":"2000-01-01T00:00:00Z","endUtc":"2000-02-01T00:00:00Z"}""")]
    [InlineData("""{"category":"service","startUtc":"2000-01-01T00:00:00Z","endUtc":"9999-01-01T00:00:00Z"}""")]
    [InlineData("""{"category":"service","startUtc":"2000-01-02T00:00:00Z","endUtc":"2000-01-01T00:00:00Z"}""")]
    [InlineData("""{"category":"service","startUtc":"2000-01-01T00:00:00+00:00","endUtc":"2000-01-02T00:00:00Z"}""")]
    [InlineData("""{"category":"update","confirmed":true}""")]
    [InlineData("""{"category":"service","wql":"SELECT *"}""")]
    [InlineData("""{"category":"service","xpath":"*"}""")]
    [InlineData("""{"category":"service","SECRET-HOST":true}""")]
    [InlineData("""{"category":"service","minDriverAgeDays":0}""")]
    [InlineData("""{"category":"update","minDriverAgeDays":365}""")]
    [InlineData("""{"category":"driver","minDriverAgeDays":null}""")]
    [InlineData("""{"category":"driver","minDriverAgeDays":-1}""")]
    [InlineData("""{"category":"driver","minDriverAgeDays":36501}""")]
    [InlineData("""{"category":"driver","minDriverAgeDays":1.5}""")]
    [InlineData("""{"category":"driver","minDriverAgeDays":"0"}""")]
    public async Task Rejected_arguments_do_not_reach_the_reader(string arguments)
    {
        var reader = new FakeReader(Report([], []));
        var reply = await Call(reader, arguments);
        Assert.True((bool)reply["isError"]!);
        Assert.Null(reader.Query);
        Assert.DoesNotContain("SECRET-HOST", reply.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("""{"category":"driver"}""", 365)]
    [InlineData("""{"category":"driver","minDriverAgeDays":0}""", 0)]
    [InlineData("""{"category":"driver","minDriverAgeDays":36500}""", 36500)]
    public async Task Driver_dates_use_the_driver_only_argument_and_are_always_redacted(string arguments, int age)
    {
        using var folder = new TempFolder(create: true);
        const string source = "wmi:Win32_PnPSignedDriver";
        var row = new DriverDateEntry("d1", "driverDate", new(Value.Ok("2025-12-10", source), Value.Ok(0, source),
            Value.Ok("192.0.2.1", source), Value.Ok("driver-provider-1", source), Value.Ok("Alice.inf", source),
            Value.Ok(@"\\SECRET-HOST\private", source)));
        var reader = new FakeReader(Report([], []) with { DriverDates = Value.Ok(new[] { row }, source) });
        var reply = await Call(reader, arguments, folder.Path);
        Assert.False((bool)reply["isError"]!);
        Assert.Equal(age, reader.Query!.MinDriverAgeDays);
        var data = reply["structuredContent"]!;
        Assert.Null(data["proposals"]);
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse((string)reply["content"]![0]!["text"]!)));
        var fields = data["driverDates"]!["value"]![0]!["fields"]!;
        Assert.Equal(0, (int)fields["ageDays"]!["value"]!);
        foreach (var key in new[] { "driverVersion", "infName", "deviceClass" })
        {
            Assert.Equal("redacted", (string?)fields[key]!["detail"]);
            Assert.Null(fields[key]!["value"]);
        }
        var wire = reply.ToJsonString();
        Assert.DoesNotContain("192.0.2.1", wire);
        Assert.DoesNotContain("Alice", wire, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SECRET-HOST", wire, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
    }

    [Fact]
    public async Task Size_reduction_can_trim_driver_dates_when_there_are_no_events()
    {
        const string source = "wmi:Win32_PnPSignedDriver";
        var longValue = new string('\u754c', 96);
        var text = Value.Ok(longValue, source);
        var dates = Enumerable.Range(1, 50).Select(i => new DriverDateEntry($"d{i}", "driverDate",
            new(text, Value.Ok(365, source), text, text, text, text))).ToArray();
        var report = Report([], []) with { DriverDates = Value.Ok(dates, source) };
        var reply = await Call(new FakeReader(report), """{"category":"driver","limit":50}""");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        var kept = data["driverDates"]!["value"]!.AsArray();
        Assert.InRange(kept.Count, 1, 49);
        Assert.Equal("d1", (string?)kept[0]?["ref"]);
        Assert.True((bool)data["truncated"]!);
        Assert.Contains(data["warnings"]!.AsArray(), row => (string?)row?["code"] == "resultLimit");
    }

    [Fact]
    public async Task Wire_forms_preserve_numeric_zero_and_redact_observed_data_even_with_no_redact()
    {
        var reader = new FakeReader(Report([Event(1, "192.0.2.1"), Event(2, "2001:db8::2")],
            [State(1, @"\\SECRET-HOST\share\Alice"), State(2, @"C:\Users\Alice\private")]));
        var reply = await Call(reader, """{"category":"service"}""");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse((string)reply["content"]![0]!["text"]!)));
        Assert.Equal("pcm-win-failures/1", (string)data["format"]!);
        Assert.True((bool)data["redacted"]!);
        Assert.Null(data["proposals"]);
        Assert.Null(data["driverDates"]);
        var events = data["events"]!["value"]!.AsArray();
        Assert.All(events, row => Assert.Equal("redacted", (string?)row?["fields"]?["service"]?["detail"]));
        var current = data["current"]!["value"]!.AsArray();
        Assert.All(current, row =>
        {
            Assert.Equal(0u, row!["fields"]!["exitCode"]!["value"]!.GetValue<uint>());
            Assert.Equal("redacted", (string?)row["fields"]!["name"]!["detail"]);
        });
        var wire = reply.ToJsonString();
        foreach (var raw in new[] { "192.0.2.1", "2001:db8::2", "SECRET-HOST", "Alice", "private" })
        {
            Assert.DoesNotContain(raw, wire, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(TimeSpan.FromDays(7), reader.Query!.EndUtc - reader.Query.StartUtc);
        Assert.Equal(reader.Query.TakenAtUtc, reader.Query.EndUtc);
        Assert.Equal(20, reader.Query.Limit);
    }

    [Fact]
    public async Task Size_reduction_keeps_the_newest_events_and_their_current_links()
    {
        var longValue = new string('あ', 96);
        var entries = Enumerable.Range(1, 50).Select(i => Event(i, longValue)).ToArray();
        var states = Enumerable.Range(1, 50).Select(i => State(i, longValue)).ToArray();
        var reply = await Call(new FakeReader(Report(entries, states)), """{"category":"service","limit":50}""");
        Assert.False((bool)reply["isError"]!);
        var data = reply["structuredContent"]!;
        var kept = data["events"]!["value"]!.AsArray();
        Assert.InRange(kept.Count, 1, 49);
        Assert.Equal("e1", (string?)kept[0]?["ref"]);
        var refs = kept.Select(row => (string?)row?["ref"]).ToHashSet();
        var current = data["current"]!["value"]!.AsArray();
        Assert.Equal(kept.Count, current.Count);
        Assert.All(current, row => Assert.Contains((string?)row?["eventRef"], refs));
        Assert.True((bool)data["truncated"]!);
        Assert.Contains(data["warnings"]!.AsArray(), row => (string?)row?["code"] == "resultLimit");
        Assert.InRange(((string)reply["content"]![0]!["text"]!).Length, 1, 32768);
    }

    [Fact]
    public async Task Success_busy_and_exception_leave_no_storage_or_proposals_and_hide_exception_data()
    {
        using var folder = new TempFolder(create: true);
        var ok = await Call(new FakeReader(Report([], []) with { Current = null }), """{"category":"update"}""", folder.Path);
        Assert.False((bool)ok["isError"]!);
        Assert.Null(ok["structuredContent"]!["current"]);
        Assert.Null(ok["structuredContent"]!["proposals"]);
        var busy = await Call(new FakeReader(null), """{"category":"update"}""", folder.Path);
        Assert.True((bool)busy["isError"]!);
        Assert.Contains("busy", busy.ToJsonString(), StringComparison.Ordinal);
        var error = await Call(new FakeReader(null) { Error = new IOException(@"C:\Users\Alice\SECRET-HOST") },
            """{"category":"update"}""", folder.Path);
        Assert.True((bool)error["isError"]!);
        Assert.DoesNotContain("SECRET-HOST", error.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
    }

    private static async Task<JsonNode> Call(FakeReader reader, string arguments, string? folder = null)
    {
        using var services = McpRun.Services(redact: false);
        using var input = new StringReader(McpRun.Initialize + "\n" + McpRun.Call("c", WindowsFailuresTool.Name, arguments));
        using var sink = new LineSink();
        var history = folder is null ? McpRun.EmptyHistory() : CheckHistory.OpenReadOnly(Path.Combine(folder, "checks"));
        var server = new McpServer(services.Insights, services.Redactor, "test", history, TimeSpan.FromSeconds(45),
            historyRedactor: new SimpleRedactor(new("Alice", "SECRET-HOST", @"C:\Users\Alice"), true), failures: reader);
        await server.RunAsync(input, sink, CancellationToken.None);
        return McpRun.Reply(sink.Messages, "c")["result"]!;
    }

    private static TimelineEntry Event(int index, string name) => new($"e{index}", "serviceStartFailed", "System",
        "Service Control Manager", 7000, 0, 2, Stamp, new() { ["service"] = Value.Ok(name, Scm) });

    private static FailureState State(int index, string name) => new($"c{index}", "serviceState", $"e{index}",
        new(Value.Ok(name, Wmi), Value.Ok("stopped", Wmi), Value.Ok("manual", Wmi), Value.Ok(0u, Wmi)));

    private static WindowsFailures Report(TimelineEntry[] events, FailureState[] current) =>
        new(Stamp, new(Stamp, Stamp), Value.Ok(events, EventLog), Value.Ok(current, Wmi), [], false, []);

    private sealed class FakeReader(WindowsFailures? result) : IReadOnlyWindowsFailures
    {
        public FailuresQuery? Query { get; private set; }
        public Exception? Error { get; init; }

        public Task<WindowsFailures?> ReadAsync(FailuresQuery query, CancellationToken cancellationToken)
        {
            Query = query;
            return Error is null ? Task.FromResult(result) : Task.FromException<WindowsFailures?>(Error);
        }
    }
}
