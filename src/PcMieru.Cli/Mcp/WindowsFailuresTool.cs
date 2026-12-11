using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;

namespace PcMieru.Cli.Mcp;

internal sealed class WindowsFailuresTool(IReadOnlyWindowsFailures? reader, IRedactor redactor)
{
    public const string Name = "get_windows_failures";

    public static JsonObject InputSchema() => JsonNode.Parse("""
        {"type":"object","additionalProperties":false,"required":["category"],
         "dependentRequired":{"startUtc":["endUtc"],"endUtc":["startUtc"]},
         "properties":{
           "startUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$"},
           "endUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$"},
           "category":{"type":"string","enum":["service","driver","update"]},
           "limit":{"type":"integer","minimum":1,"maximum":50,"default":20}
         }}
        """)!.AsObject();

    public Func<CancellationToken, Task<JsonNode?>> Prepare(JsonNode? arguments)
    {
        if (arguments is JsonObject obj && obj.Any(pair => pair.Value is null ||
            pair.Key is not ("startUtc" or "endUtc" or "limit" or "category")))
        {
            throw new ToolException("failure arguments contain an unknown key or a null value");
        }
        var args = new ToolArgs(arguments, "startUtc", "endUtc", "limit", "category");
        var now = DateTime.UtcNow;
        var start = args.Text("startUtc", 32);
        var end = args.Text("endUtc", 32);
        var limit = (int)(args.Integer("limit", 1, 50) ?? 20);
        var category = args.Text("category", 16);
        if (category is not ("service" or "driver" or "update"))
        {
            throw new ToolException("category must be service, driver or update");
        }
        var (from, to) = WindowsCrashTimelineTool.ReadWindow(now, start, end, 7, 30);
        return ct => Run(new(now, from, to, limit, category), start is null ? null : new(start, end!), ct);
    }

    private async Task<JsonNode?> Run(FailuresQuery query, TimelineWindow? window, CancellationToken ct)
    {
        if (reader is null)
        {
            throw new ToolException("the Windows failure reader is unavailable in this session");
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
        var safe = Project(report);
        if (WindowsCrashTimelineTool.Fits(safe))
        {
            return safe;
        }

        report = report with
        {
            Truncated = true,
            Warnings = report.Warnings.Any(row => row.Code == "resultLimit") ? report.Warnings
                : [.. report.Warnings, new("resultLimit", "The response size limit was reached.")],
        };
        var entries = report.Events.Data ?? [];
        JsonObject? result = null;
        var low = 0;
        var high = entries.Length - 1;
        while (low <= high)
        {
            ct.ThrowIfCancellationRequested();
            var count = (low + high) / 2;
            var kept = entries[..count];
            var refs = kept.Select(row => row.Ref).ToHashSet(StringComparer.Ordinal);
            var candidate = Project(report with
            {
                Events = report.Events.Map(_ => kept),
                Current = report.Current?.Map(rows => rows.Where(row => refs.Contains(row.EventRef)).ToArray()),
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
        return result ?? throw new ToolException(WindowsReliabilityTool.SizeError);
    }

    private JsonObject Project(WindowsFailures report)
    {
        var data = JsonSerializer.SerializeToNode(report, FailuresJson.Default.WindowsFailures)!.AsObject();
        var masked = redactor.RedactJson(data.DeepClone());
        foreach (var array in new[] { "events", "current" })
        {
            if (data[array]?["value"] is not JsonArray rows || masked?[array]?["value"] is not JsonArray copy)
            {
                continue;
            }
            for (var i = 0; i < rows.Count; i++)
            {
                foreach (var (key, field) in rows[i]!["fields"]!.AsObject())
                {
                    if (field?["value"] is JsonValue projected && projected.TryGetValue<string>(out var value) &&
                        copy[i]?["fields"]?[key]?["value"]?.GetValue<string>() != value)
                    {
                        field.AsObject().Remove("value");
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
[JsonSerializable(typeof(WindowsFailures))]
[JsonSerializable(typeof(TimelineEntry[]))]
[JsonSerializable(typeof(FailureState[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(uint))]
internal partial class FailuresJson : JsonSerializerContext;
