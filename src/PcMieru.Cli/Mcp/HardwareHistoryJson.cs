using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Core;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Mcp;

/// <summary>
/// The result of <c>get_hardware_history</c> as the tool returns it: the fixed shape <c>pcm-hardware-history/1</c> (SPEC-1208 §5.2), built by
/// hand so that it cannot grow a field by accident. The series state and every reading use the same camel-case status names as every
/// other value of this app; a reading carries <c>value</c> only when it is ok. Points are oldest first; <c>segment</c> numbers the run of
/// comparable points and <c>cut</c> says why a new one starts there, so a reader never takes a difference across a gap or a source change.
/// </summary>
internal static class HardwareHistoryJson
{
    public const string Format = "pcm-hardware-history/1";
    public const string SchemaVersion = "1";

    /// <summary>The most UTF-8 bytes a result may hold after redaction (SPEC-1208 §5.2: the content cap of this tool).</summary>
    public const int MaxContentBytes = 64 * 1024;

    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public static JsonObject ToNode(HardwareHistorySeries series)
    {
        var points = new JsonArray();
        foreach (var p in series.Points)
        {
            var point = new JsonObject
            {
                ["takenAtUtc"] = Time(p.TakenAtUtc),
                ["intervalMs"] = Finite(p.IntervalMs),
                ["reading"] = Reading(p.Reading),
            };
            if (p.Quality is not null)
            {
                point["quality"] = p.Quality;
            }

            point["segment"] = p.Segment;
            if (p.Cut is { } cut)
            {
                point["cut"] = Camel(cut.ToString());
            }

            points.Add(point);
        }

        var node = new JsonObject
        {
            ["format"] = Format,
            ["schemaVersion"] = SchemaVersion,
            ["redacted"] = true,
            ["category"] = Camel(series.Key.Category.ToString()),
            ["deviceId"] = series.Key.DeviceId,
            ["metric"] = series.Key.Metric,
            ["topologyGeneration"] = series.TopologyGeneration,
            ["fromUtc"] = Time(series.FromUtc),
            ["toUtc"] = Time(series.ToUtc),
            ["periodMs"] = series.PeriodMs,
            ["seriesState"] = Camel(series.State.ToString()),
        };
        if (series.Reason is not null)
        {
            node["reason"] = series.Reason;
        }

        node["points"] = points;
        node["truncated"] = series.Truncated;
        node["droppedCount"] = series.DroppedCount;
        return node;
    }

    /// <summary>The UTF-8 size of a result as it would be written, for the content cap.</summary>
    public static int Utf8Bytes(JsonNode node) => Encoding.UTF8.GetByteCount(node.ToJsonString());

    private static JsonObject Reading(Value<double> reading)
    {
        var node = new JsonObject();
        if (reading.IsOk)
        {
            node["value"] = Finite(reading.Data);
        }

        node["status"] = Camel(reading.Status.ToString());
        node["source"] = reading.Source;
        if (reading.Detail is not null)
        {
            node["detail"] = reading.Detail;
        }

        return node;
    }

    private static string Time(DateTimeOffset at) => at.ToUniversalTime().ToString(TimeFormat, CultureInfo.InvariantCulture);

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

/// <summary>
/// A history with nothing in it: what the server holds when no history was given (tests that do not ask for one). Never the real one, and
/// nothing can be recorded into it: it only knows the read interface, like everything else under Mcp/.
/// </summary>
internal sealed class NoHardwareHistory : IReadOnlyHardwareHistory
{
    // The beat of the live view (SPEC-1208 §5.2), repeated here rather than taken from the store this folder may not name.
    private const int PeriodMs = 2000;
    private static readonly TimeSpan MaxWindow = TimeSpan.FromSeconds(McpTools.MaxHistoryWindowSec);

    public Task<HardwareHistorySeries> ReadAsync(HardwareHistoryQuery query, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var window = query.Window <= TimeSpan.Zero || query.Window > MaxWindow ? MaxWindow : query.Window;
        return Task.FromResult(new HardwareHistorySeries(
            query.Key, null, now - window, now, PeriodMs, ValueStatus.NotCollected, HardwareHistoryReasons.NoObservation, [], Truncated: false, DroppedCount: 0));
    }

    public Task<HardwareHistorySeries> ObserveAsync(HardwareHistoryQuery query, TimeSpan observeFor, CancellationToken ct) => ReadAsync(query, ct);
}
