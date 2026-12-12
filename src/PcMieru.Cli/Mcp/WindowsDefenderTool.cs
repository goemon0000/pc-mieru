using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;

namespace PcMieru.Cli.Mcp;

internal sealed class WindowsDefenderTool(IReadOnlyWindowsDefender? reader, IRedactor redactor)
{
    public const string Name = "get_windows_defender";

    public static JsonObject InputSchema() => JsonNode.Parse("""
        {"type":"object","additionalProperties":false,
         "dependentRequired":{"startUtc":["endUtc"],"endUtc":["startUtc"]},
         "if":{"required":["category"],"properties":{"category":{"const":"status"}}},
         "then":{"properties":{"startUtc":false,"endUtc":false,"limit":false}},
         "properties":{
           "category":{"type":"string","enum":["status","detections","all"],"default":"all","description":"Protection status, detection history, or both (default all)."},
           "startUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Inclusive UTC start (ISO 8601 with Z). Default 7 days before now; max window 30 days. Supply with endUtc. Omit for status."},
           "endUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Exclusive UTC end (ISO 8601 with Z). Defaults to now. Supply with startUtc. Omit for status."},
           "limit":{"type":"integer","minimum":1,"maximum":50,"default":20,"description":"Maximum rows per history list. Default 20, range 1 to 50. Omit for status."}
         }}
        """)!.AsObject();

    public Func<CancellationToken, Task<JsonNode?>> Prepare(JsonNode? arguments)
    {
        if (arguments is JsonObject obj && obj.Any(pair => pair.Value is null ||
            pair.Key is not ("startUtc" or "endUtc" or "limit" or "category")))
        {
            throw new ToolException("Defender arguments contain an unknown key or a null value");
        }
        var args = new ToolArgs(arguments, "startUtc", "endUtc", "limit", "category");
        var now = DateTime.UtcNow;
        var start = args.Text("startUtc", 32);
        var end = args.Text("endUtc", 32);
        var limit = args.Integer("limit", 1, 50);
        var category = args.Text("category", 16) ?? "all";
        if (category is not ("status" or "detections" or "all"))
        {
            throw new ToolException("category must be status, detections or all");
        }
        if (category == "status" && (start is not null || end is not null || limit is not null))
        {
            throw new ToolException("status does not accept time window or limit arguments");
        }
        var (from, to) = WindowsCrashTimelineTool.ReadWindow(now, start, end, 7, 30);
        return ct => Run(new(now, from, to, (int)(limit ?? 20), category), start is null ? null : new(start, end!), ct);
    }

    private async Task<JsonNode?> Run(DefenderQuery query, TimelineWindow? requested, CancellationToken ct)
    {
        if (reader is null)
        {
            throw new ToolException("the Windows Defender reader is unavailable in this session");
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

        report = report with
        {
            Truncated = true,
            Warnings = report.Warnings.Any(warning => warning.Code == "resultLimit") ? report.Warnings
                : [.. report.Warnings, new("resultLimit", "The response size limit was reached.")],
        };
        var history = report.Detections?.Data ?? [];
        var events = report.DetectionEvents?.Data ?? [];
        var priority = history.Select(row => (History: true, Time: row.Fields.InitialDetectionTime.Data))
            .Concat(events.Select(row => (History: false, Time: (string?)row.TimeUtc)))
            .OrderByDescending(row => row.Time?.TrimEnd('Z'), StringComparer.Ordinal).ToArray();
        JsonObject? best = null;
        var low = 0;
        var high = priority.Length - 1;
        while (low <= high)
        {
            ct.ThrowIfCancellationRequested();
            var count = low + (high - low) / 2;
            var historyCount = priority.Take(count).Count(row => row.History);
            var candidate = Project(report with
            {
                Detections = report.Detections?.Map(rows => rows[..historyCount]),
                DetectionEvents = report.DetectionEvents?.Map(rows => rows[..(count - historyCount)]),
            });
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
        ct.ThrowIfCancellationRequested();
        return best ?? throw new ToolException(WindowsReliabilityTool.SizeError);
    }

    private JsonObject Project(WindowsDefender report) =>
        redactor.RedactJson(JsonSerializer.SerializeToNode(report, DefenderJson.Default.WindowsDefender))!.AsObject();
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WindowsDefender))]
[JsonSerializable(typeof(DefenderDetection[]))]
[JsonSerializable(typeof(DefenderEvent[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(uint))]
[JsonSerializable(typeof(byte))]
[JsonSerializable(typeof(bool))]
internal partial class DefenderJson : JsonSerializerContext;
