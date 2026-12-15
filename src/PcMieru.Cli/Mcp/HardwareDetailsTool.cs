using System.Text.Json;
using System.Text.Json.Nodes;
using PcMieru.Core;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Mcp;

internal static class HardwareDetailsTool
{
    public const string Name = "get_hardware_details";
    public const int MaxContentBytes = 96 * 1024;
    public const int MaxEnvelopeBytes = 256 * 1024;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    public static JsonObject InputSchema() => JsonNode.Parse("""
        {
          "type":"object",
          "properties":{
            "category":{"type":"string","enum":["cpu","memory","board","gpu"],"description":"Required hardware category."},
            "view":{"type":"string","enum":["static","live"],"default":"static","description":"Static data (default) or one live CPU or GPU observation."},
            "deviceId":{"type":"string","minLength":1,"maxLength":64,"pattern":"^[!-~]+$","description":"Device ID from this connection. Omit for a paged list."},
            "offset":{"type":"integer","minimum":0,"maximum":4096,"default":0,"description":"First index in the paged list. Default 0; omit with deviceId."},
            "limit":{"type":"integer","minimum":1,"maximum":32,"default":8,"description":"Maximum devices per page. Default 8; omit with deviceId."}
          },
          "required":["category"],
          "additionalProperties":false,
          "allOf":[
            {"if":{"required":["view"],"properties":{"view":{"const":"live"}}},"then":{"properties":{"category":{"enum":["cpu","gpu"]}}}},
            {"if":{"required":["deviceId"]},"then":{"not":{"anyOf":[{"required":["offset"]},{"required":["limit"]}]}}}
          ]
        }
        """)!.AsObject();

    public static Func<CancellationToken, Task<JsonNode?>> Prepare(IReadOnlyHardwareDetails? reader, JsonNode? args)
    {
        var query = Parse(args);
        return ct => RunAsync(reader, query, ct);
    }

    private static async Task<JsonNode?> RunAsync(IReadOnlyHardwareDetails? reader, HardwareDetailQuery query, CancellationToken ct)
    {
        if (reader is null)
        {
            throw new ToolException("hardware details are unavailable in this session");
        }
        var page = await reader.ReadAsync(query, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (page.ItemsState == ValueStatus.Gone)
        {
            throw new ToolException(query.DeviceId is not null
                ? "gone: deviceId is unavailable in this topology or view; request the current list without deviceId"
                : "gone: hardware topology changed; request the current list from offset 0");
        }
        if (page.ItemsState == ValueStatus.Timeout && page.Items.Count == 0)
        {
            throw new ToolException("hardware observation timed out; call again or request a smaller page");
        }

        var items = new JsonArray();
        foreach (var item in page.Items)
        {
            items.Add(new JsonObject
            {
                ["deviceId"] = item.DeviceId,
                ["kind"] = item.Kind,
                ["fields"] = Scrub(item.Fields.DeepClone(), page.Serials, JsonName(query.Category)),
            });
        }

        var result = new JsonObject
        {
            ["schemaVersion"] = "pcm-hardware-detail/1",
            ["redacted"] = true,
            ["category"] = JsonName(query.Category),
            ["view"] = JsonName(query.View),
            ["takenAtUtc"] = page.TakenAtUtc.UtcDateTime,
            ["topologyGeneration"] = page.TopologyGeneration,
            ["itemsState"] = JsonName(page.ItemsState),
            ["items"] = items,
        };
        if (page.NextOffset is { } next)
        {
            result["nextOffset"] = next;
        }
        return result;
    }

    /// <summary>
    /// The fields with every copy of a serial number of this hardware replaced (deviceId and kind are not text of the hardware and stay).
    /// Every text reading goes through <see cref="SerialMatcher.ScrubField"/> with the path the report uses for it (<c>board.product</c>), so
    /// the whole-value rule and the echo rule are the report's; any other string of the fields (a detail, a source) has the echo only.
    /// </summary>
    private static JsonNode Scrub(JsonNode fields, SerialMatcher? serials, string category)
    {
        if (serials is null || serials.IsEmpty)
        {
            return fields;
        }

        if (fields is JsonObject members)
        {
            foreach (var (key, field) in members)
            {
                if (field is JsonObject { } holder && holder["reading"] is JsonObject reading
                    && reading["value"] is JsonValue value && value.TryGetValue<string>(out var text))
                {
                    reading["value"] = serials.ScrubField(category + "." + key, text, SimpleRedactor.Placeholder);
                }
            }
        }

        serials.ScrubStrings(fields, SimpleRedactor.Placeholder);
        return fields;
    }

    private static HardwareDetailQuery Parse(JsonNode? args)
    {
        if (args is not JsonObject obj)
        {
            throw new ToolException("arguments must be an object with a category");
        }
        foreach (var (key, node) in obj)
        {
            if (key is not ("category" or "view" or "deviceId" or "offset" or "limit"))
            {
                throw new ToolException("unknown argument; use category, view, deviceId, offset or limit");
            }
            if (node is null)
            {
                throw new ToolException($"argument '{key}' must not be null");
            }
        }

        var read = new ToolArgs(obj, "category", "view", "deviceId", "offset", "limit");
        var category = read.Text("category", 6) switch
        {
            "cpu" => HardwareCategory.Cpu,
            "memory" => HardwareCategory.Memory,
            "board" => HardwareCategory.Board,
            "gpu" => HardwareCategory.Gpu,
            _ => throw new ToolException("argument 'category' must be one of cpu, memory, board or gpu"),
        };
        var view = read.Text("view", 6) switch
        {
            null or "static" => HardwareDetailView.Static,
            "live" when category is HardwareCategory.Cpu or HardwareCategory.Gpu => HardwareDetailView.Live,
            _ => throw new ToolException("argument 'view' must be static, or live for cpu and gpu"),
        };
        var id = read.Text("deviceId", 64);
        if (id is not null)
        {
            if (id.Length == 0 || id.Any(c => c is < '!' or > '~'))
            {
                throw new ToolException("argument 'deviceId' must be a non-empty ASCII ID from the current list");
            }
            if (obj.ContainsKey("offset") || obj.ContainsKey("limit"))
            {
                throw new ToolException("argument 'deviceId' cannot be combined with 'offset' or 'limit'");
            }
        }
        return new(category, view, id, (int)(read.Integer("offset", 0, 4096) ?? 0), (int)(read.Integer("limit", 1, 32) ?? 8));
    }

    private static string JsonName<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
