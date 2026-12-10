using System.Text.Json.Serialization;
using PcMieru.Wire;
namespace PcMieru.Core.Reporting;

/// <summary>The two kinds of part whose live values keep a history (SPEC-1208 §5.2).</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<HardwareHistoryCategory>))]
public enum HardwareHistoryCategory
{
    Cpu,
    Gpu,
}

/// <summary>The metrics a history may hold, by category. The names are the ones the MCP tool takes; nothing else is ever recorded.</summary>
public static class HardwareHistoryMetrics
{
    public static readonly IReadOnlyList<string> Cpu = ["effectiveClockMhz", "packagePowerWatts"];

    public static readonly IReadOnlyList<string> Gpu =
    [
        "graphicsClockMhz", "memoryClockMhz", "dedicatedUsedBytes", "fanTargetRpm", "fanActualRpm", "powerWatts", "temperatureCelsius", "hotspotCelsius",
    ];

    /// <summary>Every metric of either category, in the order the schema lists them.</summary>
    public static readonly IReadOnlyList<string> All = [.. Cpu, .. Gpu];

    /// <summary>The longest metric name accepted (an argument longer than this is not a metric).</summary>
    public const int MaxMetricChars = 32;

    public static IReadOnlyList<string> For(HardwareHistoryCategory category) => category == HardwareHistoryCategory.Cpu ? Cpu : Gpu;

    public static bool IsAllowed(HardwareHistoryCategory category, string? metric) =>
        metric is not null && For(category).Contains(metric, StringComparer.Ordinal);
}

/// <summary>
/// The ids a device goes by in one MCP session: at most 64 ASCII letters, digits and ":", "_", ".", "-". They are opaque session ids made by the
/// live source (SPEC-1208 §5.2); a raw LUID, PnP id or device path is never one, and an id of another process or session is never reused.
/// </summary>
public static class HardwareDeviceId
{
    public const int MaxChars = 64;

    public static bool IsValid(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxChars)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is ':' or '_' or '.' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>The fixed reason codes a series without points (or with a state other than ok) carries. No Windows or driver text is ever one.</summary>
public static class HardwareHistoryReasons
{
    /// <summary>Nothing of this series was observed in this session (nothing was ever recorded, or everything recorded has aged out).</summary>
    public const string NoObservation = "noObservation";

    /// <summary>Points exist but all of them are older than the window asked for.</summary>
    public const string OutsideWindow = "outsideWindow";

    /// <summary>The device id is not one of the current configuration and was never seen in this session.</summary>
    public const string UnknownDevice = "unknownDevice";

    /// <summary>The device id was seen in this session but is not in the current configuration.</summary>
    public const string DeviceGone = "deviceGone";

    /// <summary>The configuration changed since (or during) the observation: the points of the old one are not continued and not shown.</summary>
    public const string ConfigurationChanged = "configurationChanged";

    /// <summary>The live source of this category gives nothing in this process (sample data, or a sensor client without detail).</summary>
    public const string SourceUnavailable = "sourceUnavailable";
}

/// <summary>One series: the metric of one device of one category. Record equality makes it the key of the store.</summary>
public sealed record HardwareSeriesKey(HardwareHistoryCategory Category, string DeviceId, string Metric);

/// <summary>
/// One live value as the source gives it: when it was taken, over which interval, the value with its status and source, and a quality note
/// ("estimated", "delayed") or null. A reading with a status other than ok is still a reading: the history keeps it as a point.
/// </summary>
public sealed record HardwareLiveReading(DateTimeOffset TakenAtUtc, double IntervalMs, Value<double> Reading, string? Quality = null);

/// <summary>
/// One live sample of one device: the generation of the configuration it belongs to, the readings by metric name (only names in
/// <see cref="HardwareHistoryMetrics"/>), and whether the child that reads the sensors was restarted since the sample before (every series
/// is cut there).
/// </summary>
public sealed record HardwareLiveSample(string TopologyGeneration, IReadOnlyDictionary<string, HardwareLiveReading> Metrics, bool HostRestarted = false);

/// <summary>The devices of one category right now and the opaque generation text that changes whenever that set changes.</summary>
public sealed record HardwareTopology(string Generation, IReadOnlyList<string> DeviceIds);

/// <summary>Why a series starts a new segment at a point. Differences are never taken across a cut.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<HardwareSegmentCut>))]
public enum HardwareSegmentCut
{
    /// <summary>The first point of the series.</summary>
    Start,

    /// <summary>More than <see cref="HardwareHistoryStore.GapAfter"/> passed since the point before.</summary>
    Gap,

    /// <summary>The value comes from another source than the point before (another library, another counter).</summary>
    SourceChanged,

    /// <summary>The sensor child was restarted between the two points.</summary>
    HostRestarted,
}

/// <summary>
/// One point of a series. <see cref="Segment"/> numbers the run of comparable points it belongs to (it grows by one at every cut);
/// <see cref="Cut"/> says why a new segment begins here, and is null inside a segment.
/// </summary>
public sealed record HardwareHistoryPoint(
    DateTimeOffset TakenAtUtc,
    double IntervalMs,
    Value<double> Reading,
    string? Quality,
    int Segment,
    HardwareSegmentCut? Cut);

/// <summary>What is asked of a series: the newest <paramref name="Limit"/> points of the last <paramref name="Window"/>.</summary>
public sealed record HardwareHistoryQuery(HardwareSeriesKey Key, TimeSpan Window, int Limit);

/// <summary>
/// The answer of a read: the points oldest first, the generation the points belong to (null when it is not known), the state of the
/// series as a whole and, when it is not ok, a fixed reason code. <see cref="Truncated"/> is true when the window holds more points than
/// were returned or points of this series were dropped; <see cref="DroppedCount"/> says how many were dropped.
/// </summary>
public sealed record HardwareHistorySeries(
    HardwareSeriesKey Key,
    string? TopologyGeneration,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    int PeriodMs,
    ValueStatus State,
    string? Reason,
    IReadOnlyList<HardwareHistoryPoint> Points,
    bool Truncated,
    int DroppedCount);

/// <summary>
/// The in-memory history of live values an MCP session has observed (SPEC-1208 §5.2): what to hand to anything that may only read it. Reading
/// never samples; observing samples ONE series for a bounded time and then reads. Nothing here writes to disk, and the history ends with
/// the process.
/// </summary>
public interface IReadOnlyHardwareHistory
{
    /// <summary>The points already observed, without sampling anything.</summary>
    Task<HardwareHistorySeries> ReadAsync(HardwareHistoryQuery query, CancellationToken ct);

    /// <summary>
    /// Observes the one series of <paramref name="query"/> for about <paramref name="observeFor"/> (one reading every two seconds, the first at
    /// once), records what was read and returns the series as <see cref="ReadAsync"/> would. A non-positive <paramref name="observeFor"/>
    /// is a plain read. Cancelling throws <see cref="OperationCanceledException"/> and records nothing.
    /// </summary>
    Task<HardwareHistorySeries> ObserveAsync(HardwareHistoryQuery query, TimeSpan observeFor, CancellationToken ct);
}

/// <summary>
/// The hook for the live view of stage 7 (<c>get_hardware_details(view=live)</c>): every sample it shows is also recorded here, so the
/// history is what the session has already seen. Only metrics in <see cref="HardwareHistoryMetrics"/> are kept.
/// </summary>
public interface IHardwareHistoryRecorder
{
    void Record(HardwareHistoryCategory category, string deviceId, HardwareLiveSample sample);
}

/// <summary>
/// Where live values come from, behind one small door so that the history can be tested without PDH or SensorHost and so that stage 7's live
/// view and this history share one id scheme. A topology read never waits on a native call for long; a subscription is opened for one
/// observation and disposed at its end (nothing stays resident).
/// </summary>
public interface IHardwareLiveSource
{
    /// <summary>The devices of a category and the generation of that set, or why they cannot be listed right now.</summary>
    Task<Value<HardwareTopology>> GetTopologyAsync(HardwareHistoryCategory category, CancellationToken ct);

    /// <summary>Opens the live reading of one device. Reading it at a two-second beat gives one <see cref="HardwareLiveSample"/> per beat.</summary>
    IHardwareLiveSubscription Open(HardwareHistoryCategory category, string deviceId);
}

public interface IHardwareLiveSubscription : IDisposable
{
    Task<HardwareLiveSample> ReadAsync(CancellationToken ct);
}
