using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;

namespace PcMieru.Cli.Mcp;

internal sealed class WindowsStartupTool(IReadOnlyWindowsStartup? reader, IRedactor redactor)
{
    public const string Name = "get_windows_startup";
    public const string SizeError = "the startup response is too large; use a smaller limit";

    public static JsonObject InputSchema() => JsonNode.Parse("""
        {"type":"object","additionalProperties":false,"required":["category"],
         "properties":{
           "category":{"type":"string","enum":["startup","tasks"],"description":"Required. Select startup entries or scheduled tasks."},
           "limit":{"type":"integer","minimum":1,"maximum":64,"default":20,"description":"Maximum entries. Default 20, range 1 to 64."}
         }}
        """)!.AsObject();

    public Func<CancellationToken, Task<JsonNode?>> Prepare(JsonNode? arguments)
    {
        if (arguments is JsonObject obj && obj.Any(pair => pair.Value is null || pair.Key is not ("category" or "limit")))
        {
            throw new ToolException("startup arguments contain an unknown key or a null value");
        }
        var args = new ToolArgs(arguments, "category", "limit");
        var category = args.Text("category", 7);
        if (category is not ("startup" or "tasks"))
        {
            throw new ToolException("category must be startup or tasks");
        }
        var query = new StartupQuery(DateTime.UtcNow, (int)(args.Integer("limit", 1, 64) ?? 20), category);
        return ct => ReadAsync(query, ct);
    }

    private async Task<JsonNode?> ReadAsync(StartupQuery query, CancellationToken ct)
    {
        if (reader is null)
        {
            throw new ToolException("the Windows startup reader is unavailable in this session");
        }
        var report = await reader.ReadAsync(query, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (report is null)
        {
            throw new ToolException("busy: a Windows diagnostic is already running");
        }
        var result = Project(report);
        if (WindowsCrashTimelineTool.Fits(result))
        {
            return result;
        }
        if (!report.Entries.TryGet(out var entries))
        {
            throw new ToolException(SizeError);
        }
        report = report with
        {
            Truncated = true,
            Warnings = report.Warnings.Any(warning => warning.Code == "resultLimit") ? report.Warnings
                : [.. report.Warnings, new("resultLimit", "The response size limit was reached.")],
        };
        JsonNode? best = null;
        var low = 0;
        var high = entries.Length - 1;
        while (low <= high)
        {
            ct.ThrowIfCancellationRequested();
            var count = low + (high - low) / 2;
            var candidate = Project(report with { Entries = report.Entries.Map(_ => entries[..count]) });
            if (WindowsCrashTimelineTool.Fits(candidate))
            {
                best = candidate;
                low = count + 1;
            }
            else
            {
                high = count - 1;
            }
        }
        return best ?? throw new ToolException(SizeError);
    }

    private JsonObject Project(WindowsStartup report) =>
        redactor.RedactJson(JsonSerializer.SerializeToNode(report, WindowsStartupJson.Default.WindowsStartup))!.AsObject();
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WindowsStartup))]
[JsonSerializable(typeof(StartupEntry[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
internal partial class WindowsStartupJson : JsonSerializerContext;
