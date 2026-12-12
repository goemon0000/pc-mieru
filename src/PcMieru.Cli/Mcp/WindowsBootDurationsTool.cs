using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;

namespace PcMieru.Cli.Mcp;

internal sealed class WindowsBootDurationsTool(IReadOnlyWindowsBootDurations? reader, IRedactor redactor)
{
    // The reader has five seconds. Leave time for it to return partial results and for the envelope to be checked.
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(6);
    public const string Name = "get_windows_boot_durations";

    public static JsonObject InputSchema() => JsonNode.Parse("""
        {"type":"object","additionalProperties":false,
         "dependentRequired":{"startUtc":["endUtc"],"endUtc":["startUtc"]},
         "properties":{
           "startUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Inclusive UTC start (ISO 8601 with Z). Default 7 days before now; max window 30 days. Supply with endUtc."},
           "endUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Exclusive UTC end (ISO 8601 with Z). Defaults to now. Supply with startUtc."},
           "category":{"type":"string","enum":["boot","shutdown","all"],"default":"all","description":"Boot events, shutdown events, or both (default all)."},
           "limit":{"type":"integer","minimum":1,"maximum":50,"default":20,"description":"Maximum events. Default 20, range 1 to 50."}
         }}
        """)!.AsObject();

    public Func<CancellationToken, Task<JsonNode?>> Prepare(JsonNode? arguments)
    {
        if (arguments is JsonObject obj && obj.Any(pair => pair.Value is null ||
            pair.Key is not ("startUtc" or "endUtc" or "limit" or "category")))
        {
            throw new ToolException("boot duration arguments contain an unknown key or a null value");
        }
        var args = new ToolArgs(arguments, "startUtc", "endUtc", "limit", "category");
        var now = DateTime.UtcNow;
        var start = args.Text("startUtc", 32);
        var end = args.Text("endUtc", 32);
        var limit = (int)(args.Integer("limit", 1, 50) ?? 20);
        var category = args.Text("category", 16) ?? "all";
        if (category is not ("boot" or "shutdown" or "all"))
        {
            throw new ToolException("category must be boot, shutdown or all");
        }
        var (from, to) = WindowsCrashTimelineTool.ReadWindow(now, start, end, 7, 30);
        return ct => Run(new(now, from, to, limit, category), start is null ? null : new(start, end!), ct);
    }

    private async Task<JsonNode?> Run(BootDurationsQuery query, TimelineWindow? requested, CancellationToken ct)
    {
        if (reader is null)
        {
            throw new ToolException("the Windows boot duration reader is unavailable in this session");
        }
        var report = await reader.ReadAsync(query, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (report is null)
        {
            throw new ToolException("busy: a Windows diagnostic is already running");
        }
        if (requested is not null)
        {
            report = report with { Window = requested };
        }

        var safe = Project(report);
        if (WindowsCrashTimelineTool.Fits(safe))
        {
            return safe;
        }
        if (!report.Entries.TryGet(out var entries))
        {
            throw new ToolException(WindowsReliabilityTool.SizeError);
        }
        report = report with
        {
            Truncated = true,
            Warnings = report.Warnings.Any(warning => warning.Code == "resultLimit") ? report.Warnings
                : [.. report.Warnings, new("resultLimit", "The response size limit was reached.")],
        };
        JsonObject? best = null;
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
        return best ?? throw new ToolException(WindowsReliabilityTool.SizeError);
    }

    private JsonObject Project(WindowsBootDurations report) =>
        redactor.RedactJson(JsonSerializer.SerializeToNode(report, BootDurationJson.Default.WindowsBootDurations))!.AsObject();
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WindowsBootDurations))]
[JsonSerializable(typeof(BootDurationEntry[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(uint))]
internal partial class BootDurationJson : JsonSerializerContext;
