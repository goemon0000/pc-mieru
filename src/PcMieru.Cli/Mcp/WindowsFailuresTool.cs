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
         "if":{"required":["minDriverAgeDays"]},"then":{"properties":{"category":{"const":"driver"}}},
         "properties":{
           "startUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Inclusive UTC start (ISO 8601 with Z). Default 7 days before now; max window 30 days. Supply with endUtc."},
           "endUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Exclusive UTC end (ISO 8601 with Z). Defaults to now. Supply with startUtc."},
           "category":{"type":"string","enum":["service","driver","update"],"description":"Required failure category: service, driver, or update."},
           "limit":{"type":"integer","minimum":1,"maximum":50,"default":20,"description":"Maximum rows per list. Default 20, range 1 to 50."},
           "minDriverAgeDays":{"type":"integer","minimum":0,"maximum":36500,"default":365,"description":"Minimum INF date age in UTC calendar days. Driver category only. Default 365, range 0 to 36500."}
         }}
        """)!.AsObject();

    public Func<CancellationToken, Task<JsonNode?>> Prepare(JsonNode? arguments)
    {
        if (arguments is JsonObject obj && obj.Any(pair => pair.Value is null ||
            pair.Key is not ("startUtc" or "endUtc" or "limit" or "category" or "minDriverAgeDays")))
        {
            throw new ToolException("failure arguments contain an unknown key or a null value");
        }
        var args = new ToolArgs(arguments, "startUtc", "endUtc", "limit", "category", "minDriverAgeDays");
        var now = DateTime.UtcNow;
        var start = args.Text("startUtc", 32);
        var end = args.Text("endUtc", 32);
        var limit = (int)(args.Integer("limit", 1, 50) ?? 20);
        var category = args.Text("category", 16);
        if (category is not ("service" or "driver" or "update"))
        {
            throw new ToolException("category must be service, driver or update");
        }
        var minAge = args.Integer("minDriverAgeDays", 0, 36500);
        if (minAge.HasValue && category != "driver")
        {
            throw new ToolException("minDriverAgeDays requires the driver category");
        }
        var (from, to) = WindowsCrashTimelineTool.ReadWindow(now, start, end, 7, 30);
        return ct => Run(new(now, from, to, limit, category, (int)(minAge ?? 365)),
            start is null ? null : new(start, end!), ct);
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
        // Keep the failure timeline and its linked states together. Trim the independent date list first.
        if (report.DriverDates?.Data is { Length: > 0 } dates)
        {
            var dateFit = FitPrefix(dates.Length, count => report with
            {
                DriverDates = report.DriverDates?.Map(_ => dates[..count]),
            }, ct);
            if (dateFit is not null)
            {
                return dateFit;
            }
            report = report with { DriverDates = report.DriverDates?.Map<DriverDateEntry[]>(_ => []) };
        }
        var entries = report.Events.Data ?? [];
        return FitPrefix(entries.Length, count =>
        {
            var kept = entries[..count];
            var refs = kept.Select(row => row.Ref).ToHashSet(StringComparer.Ordinal);
            return report with
            {
                Events = report.Events.Map(_ => kept),
                Current = report.Current?.Map(rows => rows.Where(row => refs.Contains(row.EventRef)).ToArray()),
            };
        }, ct) ?? throw new ToolException(WindowsReliabilityTool.SizeError);
    }

    private JsonObject? FitPrefix(int length, Func<int, WindowsFailures> keep, CancellationToken ct)
    {
        JsonObject? result = null;
        var low = 0;
        var high = length - 1;
        while (low <= high)
        {
            ct.ThrowIfCancellationRequested();
            var count = (low + high) / 2;
            var candidate = Project(keep(count));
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
        return result;
    }

    private JsonObject Project(WindowsFailures report)
    {
        var data = JsonSerializer.SerializeToNode(report, FailuresJson.Default.WindowsFailures)!.AsObject();
        var masked = redactor.RedactJson(data.DeepClone());
        foreach (var array in new[] { "events", "current", "driverDates" })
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
                        (copy[i]?["fields"]?[key]?["value"]?.GetValue<string>() != value ||
                            (array == "driverDates" && key == "driverVersion" && redactor.RedactText(value) != value)))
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
[JsonSerializable(typeof(DriverDateEntry[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(uint))]
internal partial class FailuresJson : JsonSerializerContext;
