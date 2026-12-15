using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json.Nodes;
using PcMieru.Cli.Mcp;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.TestSupport;

namespace PcMieru.Cli.Tests;

/// <summary>
/// get_hardware asked for one category also reads the other categories that hold a serial, to know the serials it must hide. This is what
/// happens when one of those reads fails, hangs, or is not needed: a failed or slow read hides every text value of the answer and says so
/// (never an error with the exception's own text, never the answer with the serial), the reads start together with the asked one, and
/// --no-redact reads nothing extra. Synthetic values only; nothing here waits for a clock: a hang is a task the test releases, and the
/// limit is the injected zero.
/// </summary>
public class McpHardwareSerialReadTests
{
    private const string ExceptionSerial = "STG9X7K2M4P";
    private const string CaseName = "storage serial with digits inside the product";
    private static readonly DateTime Taken = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>The fake machine with the case written in, answering every category with that category only. A test overrides what it needs.</summary>
    private sealed class SerialReadInsights(IReadOnlyInsights inner, HardwareInfo whole) : DelegatingInsights(inner)
    {
        public ConcurrentDictionary<HardwareCategory, int> Reads { get; } = new();

        /// <summary>The answer of one category; null from it means the normal one.</summary>
        public Func<HardwareCategory, Task<HardwareInfo>?>? Override { get; init; }

        public HardwareInfo Normal(HardwareCategory category) => RedactionCases.Narrow(whole, category);

        public override Task<HardwareInfo> GetHardwareAsync(HardwareCategory category, CancellationToken ct = default)
        {
            Reads.AddOrUpdate(category, 1, static (_, n) => n + 1);
            return Override?.Invoke(category) ?? Task.FromResult(Normal(category));
        }
    }

    private static SerialReadInsights Insights(IReadOnlyInsights inner, Func<HardwareCategory, Task<HardwareInfo>?>? over = null) =>
        new(inner, RedactionCases.Apply(FakeHardwareData.Create(Taken), RedactionCases.Get(CaseName), null)) { Override = over };

    private static async Task<JsonNode> CallAsync(PcMieruServices services, IReadOnlyInsights insights, string category, TimeSpan? limit = null, string tool = "get_hardware")
    {
        var sink = new LineSink();
        var server = new McpServer(insights, services.Redactor, "9.9.9", McpRun.EmptyHistory(), TimeSpan.FromSeconds(45), historyRedactor: null, partyView: null,
            serialReadLimit: limit);
        var lines = string.Join("\n", McpRun.InitializeWith("2025-06-18"), McpRun.Initialized, McpRun.Call("c", tool, "{\"category\":\"" + category + "\"}")) + "\n";
        await server.RunAsync(new StringReader(lines), sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        return McpRun.Reply(sink.Messages, "c")["result"]!;
    }

    private static Exception Failure(HardwareCategory category) => category == HardwareCategory.Display
        ? new Win32Exception(5, "display read failed " + ExceptionSerial)
        : new InvalidOperationException("storage read failed " + ExceptionSerial);

    private static IEnumerable<string> Strings(JsonNode? node, string path = "")
    {
        switch (node)
        {
            case JsonObject members:
                foreach (var (key, child) in members)
                {
                    foreach (var text in Strings(child, path + "/" + key))
                    {
                        yield return text;
                    }
                }

                break;
            case JsonArray items:
                for (var i = 0; i < items.Count; i++)
                {
                    foreach (var text in Strings(items[i], path + "/" + i))
                    {
                        yield return text;
                    }
                }

                break;
            case JsonValue value when value.TryGetValue<string>(out var s):
                yield return path + "=" + s;
                break;
        }
    }

    private static IEnumerable<string> Paths(JsonNode? node, string path = "")
    {
        yield return path;
        switch (node)
        {
            case JsonObject members:
                foreach (var (key, child) in members)
                {
                    foreach (var p in Paths(child, path + "/" + key))
                    {
                        yield return p;
                    }
                }

                break;
            case JsonArray items:
                for (var i = 0; i < items.Count; i++)
                {
                    foreach (var p in Paths(items[i], path + "/" + i))
                    {
                        yield return p;
                    }
                }

                break;
        }
    }

    public static IEnumerable<object[]> Asked =>
        new[] { "board", "memory", "cpu", "gpu" }.SelectMany(asked => new[] { "storage", "display" }.Select(failing => new object[] { asked, failing }));

    private static HardwareCategory Parse(string name) => Enum.Parse<HardwareCategory>(name, ignoreCase: true);

    /// <summary>
    /// A read of another category that throws (a Storage exception, a Win32Exception of the display, the serial in the message of both) does not
    /// fail the call and does not let the serial through: the answer keeps its shape and has `&lt;redacted&gt;` for every text, plus one note that
    /// names the category and not the exception.
    /// </summary>
    [Theory]
    [MemberData(nameof(Asked))]
    public async Task A_failed_read_of_another_category_hides_every_text_value_and_says_so_without_the_exception(string asked, string failing)
    {
        using var services = McpRun.Services();
        var failingCategory = Parse(failing);
        var normal = await CallAsync(services, Insights(services.Insights), asked);
        var result = await CallAsync(services, Insights(services.Insights, c => c == failingCategory ? Task.FromException<HardwareInfo>(Failure(c)) : null), asked);

        Assert.NotEqual(true, (bool?)result["isError"]);
        var text = result.ToJsonString();
        Assert.DoesNotContain(ExceptionSerial, text, StringComparison.Ordinal);
        Assert.DoesNotContain("read failed", text, StringComparison.Ordinal);

        var data = result["structuredContent"]!.AsObject();
        var note = Assert.IsType<string>((string?)data[McpTools.SerialNoteKey]);
        Assert.Contains(failing, note, StringComparison.Ordinal);
        Assert.Equal(1, RedactionCases.Count((string?)result["content"]![0]!["text"] ?? string.Empty, McpTools.SerialNoteKey)); // one note, not one per category

        var others = data.Where(p => p.Key != McpTools.SerialNoteKey).ToDictionary(p => p.Key, p => p.Value);
        var texts = Strings(new JsonObject(others.Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())))).ToArray();
        Assert.NotEmpty(texts);
        Assert.All(texts, t => Assert.EndsWith("=<redacted>", t, StringComparison.Ordinal));

        // the shape and the keys are the answer's own, only the texts are gone
        var shape = Paths(normal["structuredContent"]).Order().ToArray();
        var hidden = Paths(new JsonObject(others.Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())))).Order().ToArray();
        Assert.Equal(shape, hidden);
    }

    /// <summary>A read of another category that does not come back inside the limit is the same fail-closed, and nobody waits for it.</summary>
    [Theory]
    [InlineData("board", "storage")]
    [InlineData("memory", "display")]
    [InlineData("cpu", "storage")]
    [InlineData("gpu", "display")]
    public async Task A_read_that_does_not_come_back_hides_every_text_value_and_says_so(string asked, string hanging)
    {
        using var services = McpRun.Services();
        var hangingCategory = Parse(hanging);
        var never = new TaskCompletionSource<HardwareInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var insights = Insights(services.Insights, c => c == hangingCategory ? never.Task : null);
        try
        {
            // the injected limit is zero: any read that has not already finished is past it, with no clock involved
            var result = await CallAsync(services, insights, asked, limit: TimeSpan.Zero);
            Assert.NotEqual(true, (bool?)result["isError"]);
            var data = result["structuredContent"]!.AsObject();
            Assert.Contains(hanging, (string?)data[McpTools.SerialNoteKey], StringComparison.Ordinal);
            Assert.All(Strings(new JsonObject(data.Where(p => p.Key != McpTools.SerialNoteKey).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())))),
                t => Assert.EndsWith("=<redacted>", t, StringComparison.Ordinal));
        }
        finally
        {
            never.TrySetResult(insights.Normal(hangingCategory));
        }
    }

    /// <summary>
    /// The reads of the other categories start while the asked one is still being read (they used to start after it): the asked read is held
    /// until the other three have begun, so a server that starts them afterwards never gets there and the hang guard fails the test.
    /// </summary>
    [Theory]
    [InlineData("board")]
    [InlineData("memory")]
    [InlineData("gpu")]
    public async Task The_other_reads_start_together_with_the_asked_one(string asked)
    {
        using var services = McpRun.Services();
        var askedCategory = Parse(asked);
        var gate = new TaskCompletionSource<HardwareInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var begun = Enum.GetValues<HardwareCategory>().ToDictionary(c => c, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var insights = Insights(services.Insights, c =>
        {
            begun[c].TrySetResult();
            return c == askedCategory ? gate.Task : null;
        });
        var others = SerialMatcherCategories().Where(c => c != askedCategory).ToArray();
        var run = CallAsync(services, insights, asked);
        try
        {
            await Task.WhenAll(others.Select(c => begun[c].Task)).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(gate.Task.IsCompleted);
        }
        finally
        {
            gate.TrySetResult(insights.Normal(askedCategory));
        }

        var result = await run;
        Assert.NotEqual(true, (bool?)result["isError"]);
        Assert.False(result["structuredContent"]!.AsObject().ContainsKey(McpTools.SerialNoteKey));
    }

    private static IReadOnlyList<HardwareCategory> SerialMatcherCategories() => PcMieru.Core.Reporting.SerialMatcher.HardwareSerialCategories;

    /// <summary>--no-redact hides nothing, so it has nothing to learn: it reads the asked category and no other, and a failure elsewhere cannot touch it. category all reads once.</summary>
    [Theory]
    [InlineData("board")]
    [InlineData("memory")]
    [InlineData("cpu")]
    [InlineData("gpu")]
    public async Task With_no_redact_only_the_asked_category_is_read(string asked)
    {
        using var services = McpRun.Services(redact: false);
        var insights = Insights(services.Insights, c => c is HardwareCategory.Storage or HardwareCategory.Display ? Task.FromException<HardwareInfo>(Failure(c)) : null);
        var result = await CallAsync(services, insights, asked);

        Assert.NotEqual(true, (bool?)result["isError"]);
        Assert.False(result["structuredContent"]!.AsObject().ContainsKey(McpTools.SerialNoteKey));
        Assert.Equal([Parse(asked)], insights.Reads.Keys.ToArray());
        Assert.Equal(1, insights.Reads[Parse(asked)]);
    }

    [Theory]
    [InlineData("board")]
    [InlineData("gpu")]
    public async Task With_redaction_on_the_asked_category_is_read_once_and_each_other_serial_category_once(string asked)
    {
        using var services = McpRun.Services();
        var insights = Insights(services.Insights);
        await CallAsync(services, insights, asked);

        var expected = SerialMatcherCategories().Append(Parse(asked)).Distinct().Order().ToArray();
        Assert.Equal(expected, insights.Reads.Keys.Order().ToArray());
        Assert.All(insights.Reads.Values, n => Assert.Equal(1, n));
    }

    [Fact]
    public async Task Category_all_reads_nothing_extra()
    {
        using var services = McpRun.Services();
        var insights = Insights(services.Insights);
        var result = await CallAsync(services, insights, "all");

        Assert.NotEqual(true, (bool?)result["isError"]);
        Assert.Equal([HardwareCategory.All], insights.Reads.Keys.ToArray());
    }

    /// <summary>The text of an error is the type of the exception and nothing else: the message of a read can hold a serial, a path or a driver's text.</summary>
    [Fact]
    public async Task An_error_of_the_asked_read_says_the_type_of_the_exception_only()
    {
        using var services = McpRun.Services();
        var insights = Insights(services.Insights, c => c == HardwareCategory.Board ? Task.FromException<HardwareInfo>(Failure(HardwareCategory.Storage)) : null);
        var result = await CallAsync(services, insights, "board");

        Assert.Equal(true, (bool?)result["isError"]);
        Assert.Equal("InvalidOperationException", (string?)result["content"]![0]!["text"]);
    }

    [Fact]
    public async Task An_error_of_another_tool_says_the_type_of_the_exception_only()
    {
        using var services = McpRun.Services();
        var stub = new StubInsights(services.Insights) { OnProcess = (_, _) => throw new InvalidOperationException("process read failed " + ExceptionSerial) };
        var sink = new LineSink();
        var server = new McpServer(stub, services.Redactor, "9.9.9", McpRun.EmptyHistory(), TimeSpan.FromSeconds(45), historyRedactor: null, partyView: null);
        var lines = string.Join("\n", McpRun.InitializeWith("2025-06-18"), McpRun.Initialized, McpRun.Call("c", "get_process", "{\"pid\":4}")) + "\n";
        await server.RunAsync(new StringReader(lines), sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        var result = McpRun.Reply(sink.Messages, "c")["result"]!;

        Assert.Equal(true, (bool?)result["isError"]);
        Assert.Equal("InvalidOperationException", (string?)result["content"]![0]!["text"]);
    }
}
