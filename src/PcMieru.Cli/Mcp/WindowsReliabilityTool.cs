using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Mcp;

internal sealed class WindowsReliabilityTool(IReadOnlyWindowsReliability? reader, IRedactor redactor)
{
    public const string Name = "get_windows_reliability";
    public const string SizeError = "the diagnostic response is too large; narrow the time window or use a lower limit";

    public static JsonObject InputSchema() => JsonNode.Parse("""
        {"type":"object","additionalProperties":false,
         "dependentRequired":{"startUtc":["endUtc"],"endUtc":["startUtc"]},
         "properties":{
           "startUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Inclusive UTC start (ISO 8601 with Z). Default 30 days before now; max window 90 days. Supply with endUtc."},
           "endUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Exclusive UTC end (ISO 8601 with Z). Defaults to now. Supply with startUtc."},
           "category":{"type":"string","enum":["records","stability","all"],"default":"all","description":"Reliability records, stability metrics, or both (default all)."},
           "limit":{"type":"integer","minimum":1,"maximum":90,"default":30,"description":"Maximum rows per category. Default 30, range 1 to 90."}
         }}
        """)!.AsObject();

    public Func<CancellationToken, Task<JsonNode?>> Prepare(JsonNode? arguments)
    {
        if (arguments is JsonObject obj && obj.Any(pair => pair.Value is null ||
            pair.Key is not ("startUtc" or "endUtc" or "limit" or "category")))
        {
            throw new ToolException("reliability arguments contain an unknown key or a null value");
        }
        var args = new ToolArgs(arguments, "startUtc", "endUtc", "limit", "category");
        var now = DateTime.UtcNow;
        var start = args.Text("startUtc", 32);
        var end = args.Text("endUtc", 32);
        var limit = (int)(args.Integer("limit", 1, 90) ?? 30);
        var category = args.Text("category", 16) ?? "all";
        if (category is not ("records" or "stability" or "all"))
        {
            throw new ToolException("category must be records, stability or all");
        }
        var (from, to) = WindowsCrashTimelineTool.ReadWindow(now, start, end, 30, 90);
        var query = new ReliabilityQuery(now, from, to, limit, category);
        return ct => Run(query, start is null ? null : new(start, end!), ct);
    }

    private async Task<JsonNode?> Run(ReliabilityQuery query, TimelineWindow? window, CancellationToken ct)
    {
        if (reader is null)
        {
            throw new ToolException("the Windows reliability reader is unavailable in this session");
        }
        var report = await reader.ReadAsync(query, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (report is null)
        {
            throw new ToolException("busy: a Windows diagnostic is already running");
        }
        if (window is not null)
        {
            report = report with { Window = window };
        }
        // The observed text is limited to these two projected fields. UTC, references, statuses and sources are fixed wire values.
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
        var records = report.Records?.Data ?? [];
        var stability = report.Stability?.Data ?? [];
        var priority = records.Select(row => (row.Ref, Time: row.Fields.TimeGenerated.Data))
            .Concat(stability.Select(row => (row.Ref, Time: row.Fields.TimeGenerated.Data)))
            .OrderByDescending(row => row.Time?.TrimEnd('Z'), StringComparer.Ordinal)
            .ThenBy(row => row.Ref, StringComparer.Ordinal).Select(row => row.Ref).ToArray();
        JsonObject? result = null;
        var low = 0;
        var high = priority.Length - 1;
        while (low <= high)
        {
            ct.ThrowIfCancellationRequested();
            var count = (low + high) / 2;
            var keep = priority.Take(count).ToHashSet(StringComparer.Ordinal);
            var candidate = Project(report with
            {
                Records = report.Records?.Map(rows => rows.Where(row => keep.Contains(row.Ref)).ToArray()),
                Stability = report.Stability?.Map(rows => rows.Where(row => keep.Contains(row.Ref)).ToArray()),
            });
            if (WindowsCrashTimelineTool.Fits(candidate))
            {
                result = candidate;
                low = count + 1;
            }
            else
            {
                high = count - 1;
            }
        }
        return result ?? throw new ToolException(SizeError);
    }

    private JsonObject Project(WindowsReliability report)
    {
        var data = JsonSerializer.SerializeToNode(report, ReliabilityJson.Default.WindowsReliability)!.AsObject();
        if (data["records"]?["value"] is JsonArray records &&
            redactor.RedactJson(data.DeepClone())?["records"]?["value"] is JsonArray masked)
        {
            for (var i = 0; i < records.Count; i++)
            {
                foreach (var key in new[] { "sourceName", "logfile" })
                {
                    var field = records[i]!["fields"]![key]!.AsObject();
                    if (field["value"]?.GetValue<string>() is { } value &&
                        masked[i]?["fields"]?[key]?["value"]?.GetValue<string>() != value)
                    {
                        field.Remove("value");
                        field["status"] = "notCollected";
                        field["detail"] = "redacted";
                    }
                }
            }
        }
        return data;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WindowsReliability))]
[JsonSerializable(typeof(ReliabilityEntry<ReliabilityRecordFields>[]))]
[JsonSerializable(typeof(ReliabilityEntry<ReliabilityStabilityFields>[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(uint))]
[JsonSerializable(typeof(double))]
internal partial class ReliabilityJson : JsonSerializerContext;
