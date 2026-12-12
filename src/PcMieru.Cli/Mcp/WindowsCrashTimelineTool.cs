using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Mcp;

internal sealed class WindowsCrashTimelineTool(IReadOnlyWindowsCrashTimeline? reader, IRedactor redactor)
{
    public const string Name = "get_windows_crash_timeline";
    public const string SizeError = "the timeline response is too large; narrow the time window or use a lower limit";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(9);
    private const int MaxBytes = 64 * 1024;
    private const int MaxChars = 32_768;

    private static readonly string[] TimestampFormats = Enumerable.Range(0, 8)
        .Select(digits => "yyyy-MM-dd'T'HH:mm:ss" + (digits == 0 ? "" : "." + new string('f', digits)) + "'Z'").ToArray();

    public static JsonObject InputSchema() => JsonNode.Parse("""
        {"type":"object","additionalProperties":false,
         "dependentRequired":{"startUtc":["endUtc"],"endUtc":["startUtc"]},
         "properties":{
           "startUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Inclusive UTC start (ISO 8601 with Z). Default 7 days before now; max window 30 days. Supply with endUtc."},
           "endUtc":{"type":"string","format":"date-time","maxLength":32,"pattern":"Z$","description":"Exclusive UTC end (ISO 8601 with Z). Defaults to now. Supply with startUtc."},
           "category":{"type":"string","enum":["all","application","system","display"],"default":"all","description":"Event category. Default all."},
           "limit":{"type":"integer","minimum":1,"maximum":50,"default":20,"description":"Maximum anchor events. Default 20, range 1 to 50. Nearby events have a separate cap of min(limit, 24)."}
         }}
        """)!.AsObject();

    public Func<CancellationToken, Task<JsonNode?>> Prepare(JsonNode? arguments)
    {
        if (arguments is JsonObject obj && obj.Any(pair => pair.Value is null ||
            pair.Key is not ("startUtc" or "endUtc" or "limit" or "category")))
        {
            throw new ToolException("timeline arguments contain an unknown key or a null value");
        }
        var args = new ToolArgs(arguments, "startUtc", "endUtc", "limit", "category");
        var now = DateTime.UtcNow;
        var start = args.Text("startUtc", 32);
        var end = args.Text("endUtc", 32);
        var limit = (int)(args.Integer("limit", 1, 50) ?? 20);
        var category = args.Text("category", 16) ?? "all";
        if (category is not ("all" or "application" or "system" or "display"))
        {
            throw new ToolException("category must be all, application, system or display");
        }
        var (from, to) = ReadWindow(now, start, end, 7, 30);
        var query = new CrashTimelineQuery(now, from, to, limit, category);
        return ct => Run(query, start is null ? null : new(start, end!), ct);
    }

    internal static (DateTime From, DateTime To) ReadWindow(DateTime now, string? start, string? end, int defaultDays, int maxDays)
    {
        if ((start is null) != (end is null))
        {
            throw new ToolException("supply both startUtc and endUtc, or omit both");
        }
        var from = start is null ? now.AddDays(-defaultDays).Ticks : Timestamp(start);
        var to = end is null ? now.Ticks : Timestamp(end);
        if (from >= to || to > now.Ticks || to - from > TimeSpan.FromDays(maxDays).Ticks)
        {
            throw new ToolException(FormattableString.Invariant($"use an increasing UTC window of at most {maxDays} days ending by now"));
        }
        // Event log timestamps have 100 ns resolution. Rounding either exclusive end or inclusive start
        // upward preserves membership for every event tick while keeping the requested literals for display.
        return (new((long)decimal.Ceiling(from), DateTimeKind.Utc), new((long)decimal.Ceiling(to), DateTimeKind.Utc));
    }

    private static decimal Timestamp(string text)
    {
        var extra = 0m;
        if (text.Length > 28 && text[^1] == 'Z')
        {
            var rest = text.AsSpan(27, text.Length - 28);
            if (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var fraction))
            {
                throw new ToolException("timestamps must use ISO 8601 UTC with seconds and a trailing Z");
            }
            extra = fraction / (decimal)Math.Pow(10, rest.Length);
            text = text[..27] + "Z";
        }
        return DateTime.TryParseExact(text, TimestampFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date.Ticks + extra
            : throw new ToolException("timestamps must use ISO 8601 UTC with seconds and a trailing Z");
    }

    private async Task<JsonNode?> Run(CrashTimelineQuery query, TimelineWindow? requested, CancellationToken ct)
    {
        if (reader is null)
        {
            throw new ToolException("the Windows event reader is unavailable in this session");
        }
        var timeline = await reader.ReadAsync(query, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (timeline is null)
        {
            throw new ToolException("busy: a Windows diagnostic is already running");
        }
        if (requested is not null)
        {
            timeline = timeline with { Window = requested };
        }
        var safe = Project(timeline);
        if (Fits(safe))
        {
            return safe;
        }
        if (!timeline.Entries.TryGet(out var entries))
        {
            throw new ToolException(SizeError);
        }

        var context = timeline.Relations.Select(link => link.ContextRef).Distinct(StringComparer.Ordinal).ToArray();
        var priority = entries.GroupBy(row => row.TimeUtc).Reverse().SelectMany(group => group)
            .Where(row => !context.Contains(row.Ref, StringComparer.Ordinal))
            .Select(row => row.Ref).Concat(context).ToArray();
        JsonObject? result = null;
        var low = 0;
        var high = priority.Length - 1;
        while (low <= high)
        {
            ct.ThrowIfCancellationRequested();
            var count = (low + high) / 2;
            var keep = priority.Take(count).ToHashSet(StringComparer.Ordinal);
            var candidate = Project(timeline with
            {
                Entries = Value.Ok(entries.Where(row => keep.Contains(row.Ref)).ToArray(), timeline.Entries.Source),
                Relations = timeline.Relations.Where(link => keep.Contains(link.AnchorRef) && keep.Contains(link.ContextRef)).ToArray(),
                Truncated = true,
                Warnings = timeline.Warnings.Any(warning => warning.Code == "resultLimit") ? timeline.Warnings
                    : [.. timeline.Warnings, new("resultLimit", "The response size limit was reached.")],
            });
            if (Fits(candidate))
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

    private JsonObject Project(WindowsCrashTimeline timeline)
    {
        var data = JsonSerializer.SerializeToNode(timeline, CrashTimelineJson.Default.WindowsCrashTimeline)!.AsObject();
        var masked = redactor.RedactJson(data.DeepClone());
        if (data["entries"]?["value"] is JsonArray original && masked?["entries"]?["value"] is JsonArray copy)
        {
            // Wire enums, UTC times, generated references and fixed source labels can coincide with a user name.
            // Keep those validated values and mark any projected field the redactor had to hide.
            for (var i = 0; i < original.Count; i++)
            {
                foreach (var (key, field) in original[i]!["fields"]!.AsObject())
                {
                    if (field?["value"]?.GetValue<string>() is { } value &&
                        (copy[i]?["fields"]?[key]?["value"]?.GetValue<string>() != value ||
                            (key == "driverVersion" && redactor.RedactText(value) != value)))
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

    internal static bool Fits(JsonObject data)
    {
        var text = data.ToJsonString(PcMieruJson.Compact);
        return text.Length <= MaxChars && Encoding.UTF8.GetByteCount(text) <= MaxBytes;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WindowsCrashTimeline))]
[JsonSerializable(typeof(TimelineEntry[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
internal partial class CrashTimelineJson : JsonSerializerContext;
