using System.Globalization;
using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

public interface IReadOnlyWindowsBootDurations
{
    Task<WindowsBootDurations?> ReadAsync(BootDurationsQuery query, CancellationToken cancellationToken);
}

public sealed record BootDurationsQuery(DateTime TakenAtUtc, DateTime StartUtc, DateTime EndUtc, int Limit, string Category);
public sealed record BootDurationFields(Value<uint>? BootTimeMs = null, Value<uint>? MainPathBootTimeMs = null,
    Value<uint>? BootPostBootTimeMs = null, Value<uint>? ShutdownTimeMs = null, Value<uint>? ShutdownServicesTimeMs = null,
    Value<string>? StartUtc = null, Value<string>? EndUtc = null, Value<string>? Details = null);
public sealed record BootDurationEntry(string Ref, string Kind, string Channel, string Provider, int EventId, byte Version,
    byte Level, string TimeUtc, BootDurationFields Fields);
public sealed record WindowsBootDurations(string TakenAtUtc, TimelineWindow Window, Value<BootDurationEntry[]> Entries,
    FailureCoverage[] Coverage, bool Truncated, TimelineWarning[] Warnings, string? GuidanceId)
{
    public string Format => "pcm-win-boot/1";
    public bool Redacted => true;
}

internal static class BootDurationEvents
{
    internal const string Provider = "Microsoft-Windows-Diagnostics-Performance";
    internal const string Channel = Provider + "/Operational";
    internal const string Source = "diagnosticsPerformance";

    private static readonly EventDefinition Boot = Define(100, "boot", [1, 2],
        "BootTime", "MainPathBootTime", "BootPostBootTime", "BootStartTime", "BootEndTime");
    private static readonly EventDefinition Shutdown = Define(200, "shutdown", [1],
        "ShutdownTime", "ShutdownServicesTime", "ShutdownStartTime", "ShutdownEndTime");

    private static EventDefinition Define(int id, string kind, byte[] versions, params string[] names) =>
        new(Channel, Provider, id, kind, Source, TimelineCategory.All, versions,
            names.Select(name => $"Event/EventData/Data[@Name='{name}']").ToArray());

    public static EventSelection Select(string category) => new(Channel, category switch
    {
        "boot" => [[Boot]],
        "shutdown" => [[Shutdown]],
        _ => [[Boot], [Shutdown]],
    });

    public static BootDurationFields Project(EventDefinition definition, byte version, EventCell[] data, string? issue)
    {
        if (!definition.Supports(version))
        {
            return new(Details: Value.Unsupported<string>(Source, "schemaVersion"));
        }
        if (issue is not null)
        {
            return new(Details: Value.Missing<string>(DiagnosticEventReader.Status(issue), Source, issue));
        }

        var boot = definition.Id == 100;
        var start = Timestamp(data[^2]);
        var end = Timestamp(data[^1]);
        if (start.TryGet(out var from) && end.TryGet(out var to) && to < from)
        {
            end = Value.Failed<DateTime>(Source, "invalidField");
        }
        var startUtc = start.Map(TimelineFormat.Utc);
        var endUtc = end.Map(TimelineFormat.Utc);

        return boot
            ? new(Duration(data[0]), Duration(data[1]), Duration(data[2]), StartUtc: startUtc, EndUtc: endUtc)
            : new(ShutdownTimeMs: Duration(data[0]), ShutdownServicesTimeMs: Duration(data[1]), StartUtc: startUtc, EndUtc: endUtc);
    }

    private static Value<uint> Duration(EventCell cell)
    {
        if (cell.Number is <= uint.MaxValue && cell.NativeType is null or 8)
        {
            return Value.Ok((uint)cell.Number.Value, Source);
        }
        if (cell.Text is { Length: > 0 and <= 10 } text &&
            uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var ms))
        {
            return Value.Ok(ms, Source);
        }
        return Missing<uint>(cell);
    }

    private static Value<DateTime> Timestamp(EventCell cell)
    {
        if (cell.Number is > 0 && cell.NativeType is null or 17 && DiagnosticEventReader.Time(cell.Number) is { } fileTime)
        {
            return Value.Ok(fileTime, Source);
        }
        if (cell.Text is { Length: >= 20 and <= 28 } text &&
            DateTime.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
        {
            return Value.Ok(utc, Source);
        }
        return Missing<DateTime>(cell);
    }

    private static Value<T> Missing<T>(EventCell cell) => cell.Missing || cell.Text == ""
        ? Value.NotCollected<T>(Source, "fieldMissing")
        : Value.Failed<T>(Source, "invalidField");
}

internal sealed class BootDurationsReader(DiagnosticEventReader events, DiagnosticLane lane, TimeProvider time)
    : IReadOnlyWindowsBootDurations
{
    public static BootDurationsReader Local { get; } = new(new(new NativeEventLogApi()), QueryLanes.Diagnostics, TimeProvider.System);
    private const string EventLog = "windowsEventLog";
    private const int ChannelLimit = 128;

    public Task<WindowsBootDurations?> ReadAsync(BootDurationsQuery query, CancellationToken cancellationToken) =>
        lane.RunAsync(() => Read(query, cancellationToken));

    private async Task<WindowsBootDurations> Read(BootDurationsQuery query, CancellationToken ct)
    {
        var deadline = QueryDeadline.After(time, TimeSpan.FromSeconds(5));
        var window = new EventWindow(query.StartUtc, query.EndUtc);
        var scan = new EventScan(BootDurationEvents.Select(query.Category), ChannelLimit);
        ct.ThrowIfCancellationRequested();
        string? issue;
        if (!OperatingSystem.IsWindows() && ReferenceEquals(this, Local))
        {
            issue = "apiUnavailable";
        }
        else
        {
            var aliases = new EventAliases();
            var result = await lane.Worker.RunAsync(job => events.Read(scan, window, true,
                TimelineCategory.All, aliases, deadline, job, ct), deadline, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            issue = result.Reason == CheckReason.Timeout ? "deadlineExceeded" : result.HasValue ? null : "readFailed";
        }

        var source = scan.Progress.Seal(scan.Selection.Channel, "bootDurations", window.StartUtc, issue);
        var coverage = CrashTimelineReader.Coverage(source);
        var read = coverage.Read.Status == ValueStatus.NotCollected && coverage.Reasons.Contains("logDisabled", StringComparer.Ordinal)
            ? Value.NotCollected<int>(coverage.Source, "logDisabled") : coverage.Read;
        var candidates = CrashTimelineReader.Unique([source]).OrderByDescending(row => row.Time)
            .ThenBy(row => row, CrashTimelineReader.EventOrder).ToArray();
        var entries = candidates.Take(query.Limit).Select((row, index) => new BootDurationEntry(
            FormattableString.Invariant($"e{index + 1}"), row.Kind, row.Definition.Channel, row.Definition.Provider,
            row.Definition.Id, row.Version, row.Level, TimelineFormat.Utc(row.Time), row.BootFields!)).ToArray();
        var entryValue = entries.Length > 0 || coverage.Complete ? Value.Ok(entries, EventLog)
            : Value.Missing<BootDurationEntry[]>(read.Status, EventLog, read.Detail);
        var resultLimit = candidates.Length > entries.Length;
        var warningCodes = resultLimit ? [.. coverage.Reasons, "resultLimit"] : coverage.Reasons;
        return new(TimelineFormat.Utc(query.TakenAtUtc), TimelineFormat.Window(window), entryValue,
            [new(coverage.Source, read, coverage.OldestAvailableUtc, coverage.Complete, coverage.Reasons, coverage.PartialCount)
                { CompleteFromUtc = coverage.CompleteFromUtc }],
            resultLimit || coverage.Reasons.Any(reason => reason is "scanLimit" or "payloadTooLarge"),
            warningCodes.Select(CrashTimelineReader.Warning).ToArray(),
            coverage.Reasons.Contains("accessDenied", StringComparer.Ordinal) ? "boot_log_recent" : null);
    }
}
