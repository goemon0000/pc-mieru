using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

public interface IReadOnlyWindowsDefender
{
    Task<WindowsDefender?> ReadAsync(DefenderQuery query, CancellationToken cancellationToken);
}

public sealed record DefenderQuery(DateTime TakenAtUtc, DateTime StartUtc, DateTime EndUtc, int Limit, string Category);
public sealed record DefenderStatusReadings(Value<bool> AntivirusEnabled, Value<bool> RealTimeProtectionEnabled,
    Value<uint> AntivirusSignatureAge, Value<string> AntivirusSignatureLastUpdated);
public sealed record DefenderDetectionFields(Value<string> InitialDetectionTime, Value<long> ThreatId,
    Value<byte> ThreatStatusId, Value<bool> ActionSuccess);
public sealed record DefenderDetection(string Ref, string Kind, DefenderDetectionFields Fields);
public sealed record DefenderEventFields(Value<long>? ThreatId = null, Value<uint>? SeverityId = null,
    Value<uint>? ActionId = null, Value<uint>? StatusCode = null, Value<string>? ErrorCode = null, Value<string>? Details = null);
public sealed record DefenderEvent(string Ref, string Kind, string Channel, string Provider, int EventId, byte Version,
    string TimeUtc, DefenderEventFields Fields);
public sealed record WindowsDefender(string TakenAtUtc, TimelineWindow? Window, DefenderStatusReadings? StatusReadings,
    Value<DefenderDetection[]>? Detections, Value<DefenderEvent[]>? DetectionEvents, FailureCoverage[] Coverage,
    bool Truncated, TimelineWarning[] Warnings)
{
    public string Format => "pcm-win-defender/1";
    public bool Redacted => true;
}

internal sealed class DefenderReader(ManagementWmiReader wmi, DiagnosticEventReader events, DiagnosticLane lane, TimeProvider time)
    : IReadOnlyWindowsDefender
{
    internal const string Scope = @"root\Microsoft\Windows\Defender";
    internal const string StatusClass = "MSFT_MpComputerStatus";
    internal const string DetectionClass = "MSFT_MpThreatDetection";
    internal const string StatusSelect = "SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge, AntivirusSignatureLastUpdated FROM " + StatusClass;
    internal const string DetectionSelect = "SELECT InitialDetectionTime, ThreatID, ThreatStatusID, ActionSuccess FROM " + DetectionClass;
    private const string StatusSource = "wmi:" + StatusClass;
    private const string DetectionSource = "wmi:" + DetectionClass;
    private const string EventLog = "windowsEventLog";
    private const int RowLimit = 256;
    private const int EventLimit = 128;

    public static DefenderReader Local { get; } = new(new(new ManagementWmiExecutor(), QueryLanes.Diagnostics.Worker),
        new(new NativeEventLogApi()), QueryLanes.Diagnostics, TimeProvider.System);

    public Task<WindowsDefender?> ReadAsync(DefenderQuery query, CancellationToken cancellationToken) =>
        lane.RunAsync(() => Read(query, cancellationToken));

    private async Task<WindowsDefender> Read(DefenderQuery query, CancellationToken ct)
    {
        var deadline = QueryDeadline.After(time, TimeSpan.FromSeconds(8));
        var window = new EventWindow(query.StartUtc, query.EndUtc);
        var readStatus = query.Category != "detections";
        var readHistory = query.Category != "status";
        var coverage = new List<FailureCoverage>(3);
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        var stalled = false;
        var unavailable = !OperatingSystem.IsWindows() && ReferenceEquals(this, Local);
        DefenderStatusReadings? status = null;
        Value<DefenderDetection[]>? detections = null;
        Value<DefenderEvent[]>? detectionEvents = null;

        async Task<string?> ReadSource(int remainingSources, Func<QueryDeadline, LaneJob, CheckReading<bool>> read)
        {
            ct.ThrowIfCancellationRequested();
            var slice = QueryDeadline.After(time, deadline.Remaining / remainingSources);
            if (stalled || slice.IsExpired)
            {
                return "sourceNotReached";
            }
            if (unavailable)
            {
                return "apiUnavailable";
            }

            var result = await lane.Worker.RunAsync(job => read(slice, job), slice, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            stalled = result.Reason == CheckReason.Timeout;
            return result.Reason switch
            {
                null => result.Value ? null : "scanLimit",
                CheckReason.Timeout => "deadlineExceeded",
                CheckReason.Denied => "accessDenied",
                CheckReason.Unsupported => "apiUnavailable",
                _ => "readFailed",
            };
        }

        if (readStatus)
        {
            // The status class is a singleton. Stop on a second row instead of choosing
            // an arbitrary status if a provider returns an ambiguous result.
            var scan = new WmiScan<DefenderStatusReadings>(2, 2);
            var issue = await ReadSource(readHistory ? 3 : 1, (slice, job) => wmi.VisitOnThisThread(
                Scope, StatusSelect, slice, job, ct, row => scan.Add(ProjectStatus(row), slice, job, ct))).ConfigureAwait(false);
            var (rows, _, _) = scan.Seal();
            issue = rows.Length switch
            {
                0 => issue ?? "fieldMissing",
                2 => "invalidField",
                _ => issue,
            };
            status = rows.Length == 1 ? rows[0] : new(Missing<bool>(StatusSource, issue!),
                Missing<bool>(StatusSource, issue!), Missing<uint>(StatusSource, issue!), Missing<string>(StatusSource, issue!));
            coverage.Add(WmiCoverage(StatusSource, issue, rows.Length, history: false));
        }
        if (readHistory)
        {
            var history = new WmiScan<DetectionRow>(RowLimit, query.Limit, DetectionOrder);
            var wql = DetectionSelect + $" WHERE InitialDetectionTime >= '{WmiUtc.Literal(window.StartUtc)}'" +
                $" AND InitialDetectionTime < '{WmiUtc.Literal(window.EndUtc)}'";
            var issue = await ReadSource(2, (slice, job) => wmi.VisitOnThisThread(Scope, wql, slice, job, ct, row =>
            {
                var timestamp = WmiUtc.Parse(row["InitialDetectionTime"]);
                var projected = timestamp is { } utc && window.Contains(utc) ? new DetectionRow(utc, new(
                    Value.Ok(TimelineFormat.Utc(utc), DetectionSource), Field<long>(row["ThreatID"], DetectionSource),
                    Field<byte>(row["ThreatStatusID"], DetectionSource), Field<bool>(row["ActionSuccess"], DetectionSource))) : null;
                return history.Add(projected, slice, job, ct, invalidTime: timestamp is null);
            })).ConfigureAwait(false);
            var (rows, count, invalidTime) = history.Seal();
            issue ??= invalidTime ? "invalidField" : null;
            var entries = rows.Select((row, index) => new DefenderDetection(FormattableString.Invariant($"d{index + 1}"),
                "defenderDetectionHistory", row.Fields)).ToArray();
            detections = entries.Length > 0 || issue is null ? Value.Ok(entries, DetectionSource)
                : Missing<DefenderDetection[]>(DetectionSource, issue);
            coverage.Add(WmiCoverage(DetectionSource, issue, count, history: true));

            var eventScan = new EventScan(DefenderEvents.Selection, EventLimit);
            var eventIssue = await ReadSource(1, (slice, job) => events.Read(eventScan, window, true,
                TimelineCategory.All, new EventAliases(), slice, job, ct)).ConfigureAwait(false);
            var observed = eventScan.Progress.Seal(eventScan.Selection.Channel, "defenderDetectionEvents", window.StartUtc, eventIssue);
            var eventCoverage = CrashTimelineReader.Coverage(observed);
            var read = eventCoverage.Read;
            if (read.Status == ValueStatus.NotCollected && eventCoverage.Reasons.Contains("logDisabled", StringComparer.Ordinal))
            {
                read = Value.NotCollected<int>(eventCoverage.Source, "logDisabled");
            }
            coverage.Add(new(eventCoverage.Source, read, eventCoverage.OldestAvailableUtc, eventCoverage.Complete,
                eventCoverage.Reasons, eventCoverage.PartialCount) { CompleteFromUtc = eventCoverage.CompleteFromUtc });
            var candidates = CrashTimelineReader.Unique([observed]).OrderByDescending(row => row.Time)
                .ThenBy(row => row, CrashTimelineReader.EventOrder).ToArray();
            var eventRows = candidates.Take(query.Limit).Select((row, index) => new DefenderEvent(
                FormattableString.Invariant($"e{index + 1}"), row.Kind, row.Definition.Channel, row.Definition.Provider,
                row.Definition.Id, row.Version, TimelineFormat.Utc(row.Time), row.DefenderFields!)).ToArray();
            detectionEvents = eventRows.Length > 0 || eventCoverage.Complete ? Value.Ok(eventRows, EventLog)
                : Value.Missing<DefenderEvent[]>(read.Status, EventLog, read.Detail);
            if (count > entries.Length || candidates.Length > eventRows.Length)
            {
                warnings.Add("resultLimit");
            }
        }

        foreach (var source in coverage)
        {
            warnings.UnionWith(source.Reasons);
        }
        return new(TimelineFormat.Utc(query.TakenAtUtc), readHistory ? TimelineFormat.Window(window) : null,
            status, detections, detectionEvents, [.. coverage],
            warnings.Any(code => code is "scanLimit" or "resultLimit" or "payloadTooLarge"),
            warnings.Order(StringComparer.Ordinal).Select(Warning).ToArray());
    }

    private static DefenderStatusReadings ProjectStatus(IWmiRow row)
    {
        var age = Field<uint>(row["AntivirusSignatureAge"], StatusSource);
        var updated = row["AntivirusSignatureLastUpdated"];
        var neverUpdated = age.TryGet(out var days) && days == 65535;
        return new(Field<bool>(row["AntivirusEnabled"], StatusSource), Field<bool>(row["RealTimeProtectionEnabled"], StatusSource),
            neverUpdated ? Missing<uint>(StatusSource, "neverUpdated") : age,
            WmiUtc.Parse(updated) is { } utc ? Value.Ok(TimelineFormat.Utc(utc), StatusSource)
                : Missing<string>(StatusSource, updated is null or "" ? (neverUpdated ? "neverUpdated" : "fieldMissing") : "invalidField"));
    }

    private static FailureCoverage WmiCoverage(string source, string? issue, int count, bool history)
    {
        // The filtered history query can exhaust its matches without exposing retention metadata.
        var oldestIssue = issue is "accessDenied" or "apiUnavailable" or "deadlineExceeded" or "sourceNotReached" or "readFailed"
            ? issue : "coverageUnknown";
        string[] reasons = issue is null ? [] : [issue];
        if (history && oldestIssue != issue)
        {
            reasons = [.. reasons, oldestIssue];
        }
        return new(source, issue is null ? Value.Ok(count, source) : Missing<int>(source, issue),
            history ? Missing<string>(source, oldestIssue) : null, issue is null, reasons,
            issue is null or "sourceNotReached" or "apiUnavailable" or "accessDenied" ? null : count);
    }

    private static Value<T> Field<T>(object? raw, string source) where T : struct =>
        raw is T value ? Value.Ok(value, source) : Missing<T>(source, raw is null ? "fieldMissing" : "invalidField");

    private static Value<T> Missing<T>(string source, string reason) =>
        Value.Missing<T>(DiagnosticEventReader.Status(reason), source, reason);

    private static TimelineWarning Warning(string code) => code switch
    {
        "accessDenied" => new(code, "Windows denied access to a Defender source."),
        "apiUnavailable" => new(code, "A Defender source is unavailable."),
        "coverageUnknown" => new(code, "The oldest available Defender history or log record could not be established."),
        "deadlineExceeded" => new(code, "A Defender source exceeded its allotted time."),
        "fieldMissing" => new(code, "A Defender source returned no usable data."),
        "invalidField" => new(code, "A Defender source returned an invalid row or event header."),
        "readFailed" => new(code, "A Defender source could not complete a read."),
        "scanLimit" => new(code, "The Defender read limit was reached. Results reflect the scanned portion."),
        "sourceNotReached" => new(code, "The allotted time or reader was unavailable for a Defender source."),
        _ => CrashTimelineReader.Warning(code),
    };

    private sealed record DetectionRow(DateTime Time, DefenderDetectionFields Fields);

    private static readonly IComparer<DetectionRow> DetectionOrder = Comparer<DetectionRow>.Create((left, right) =>
    {
        var a = left.Fields;
        var b = right.Fields;
        return (right.Time.CompareTo(left.Time), Compare(a.ThreatId, b.ThreatId), Compare(a.ThreatStatusId, b.ThreatStatusId),
            Compare(a.ActionSuccess, b.ActionSuccess)).CompareTo((0, 0, 0, 0));
    });

    private static int Compare<T>(Value<T> left, Value<T> right) =>
        (left.Status.CompareTo(right.Status), Comparer<T>.Default.Compare(left.Data!, right.Data!),
            string.CompareOrdinal(left.Detail, right.Detail)).CompareTo((0, 0, 0));

    // A timed-out callback may still be in WMI. Seal the published snapshot and discard late rows.
    private sealed class WmiScan<T>(int cap, int limit, IComparer<T>? order = null) where T : class
    {
        private readonly object _gate = new();
        private readonly PriorityQueue<T, T> _rows = new(Comparer<T>.Create((left, right) => order?.Compare(right, left) ?? 0));
        private int _visited;
        private int _accepted;
        private bool _invalidTime;
        private bool _sealed;

        public bool Add(T? row, QueryDeadline slice, LaneJob job, CancellationToken ct, bool invalidTime = false)
        {
            lock (_gate)
            {
                if (_sealed || job.IsAbandoned || slice.IsExpired || ct.IsCancellationRequested)
                {
                    return false;
                }
                _invalidTime |= invalidTime;
                if (row is not null)
                {
                    _accepted++;
                    if (_rows.Count < limit)
                    {
                        _rows.Enqueue(row, row);
                    }
                    else
                    {
                        _rows.EnqueueDequeue(row, row);
                    }
                }
                return ++_visited < cap;
            }
        }

        public (T[] Rows, int Count, bool InvalidTime) Seal()
        {
            lock (_gate)
            {
                _sealed = true;
            }
            var rows = _rows.UnorderedItems.Select(row => row.Element).ToArray();
            if (order is not null)
            {
                Array.Sort(rows, order);
            }
            return (rows, _accepted, _invalidTime);
        }
    }
}
