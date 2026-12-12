using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

public interface IReadOnlyWindowsReliability
{
    // Null means the diagnostic lane is occupied.
    Task<WindowsReliability?> ReadAsync(ReliabilityQuery query, CancellationToken cancellationToken);
}

public sealed record ReliabilityQuery(DateTime TakenAtUtc, DateTime StartUtc, DateTime EndUtc, int Limit, string Category);
public sealed record ReliabilityRecordFields(Value<string> TimeGenerated, Value<string> SourceName, Value<string> Logfile,
    Value<uint> EventIdentifier);
public sealed record ReliabilityStabilityFields(Value<string> TimeGenerated, Value<double> SystemStabilityIndex);
public sealed record ReliabilityEntry<T>(string Ref, string Kind, T Fields);
public sealed record ReliabilityCoverage(string Source, Value<int> Read, Value<string> OldestAvailableUtc, bool Complete,
    string[] Reasons, int? PartialCount)
{
    public string? CompleteFromUtc { get; init; }
}
public sealed record WindowsReliability(string TakenAtUtc, TimelineWindow Window,
    Value<ReliabilityEntry<ReliabilityRecordFields>[]>? Records, Value<ReliabilityEntry<ReliabilityStabilityFields>[]>? Stability,
    ReliabilityCoverage[] Coverage, bool Truncated, TimelineWarning[] Warnings)
{
    public string Format => "pcm-win-reliability/1";
    public bool Redacted => true;
}

internal sealed class ReliabilityReader(ManagementWmiReader wmi, DiagnosticLane lane, TimeProvider time) : IReadOnlyWindowsReliability
{
    public static ReliabilityReader Local { get; } = new(new(new ManagementWmiExecutor(), QueryLanes.Diagnostics.Worker),
        QueryLanes.Diagnostics, TimeProvider.System);
    private const int MaxRowsPerSource = 256; // Two sources, hence at most 512 rows per call.
    private const string RecordsClass = "Win32_ReliabilityRecords";
    private const string StabilityClass = "Win32_ReliabilityStabilityMetrics";

    public Task<WindowsReliability?> ReadAsync(ReliabilityQuery query, CancellationToken cancellationToken) =>
        lane.RunAsync(() => ReadSources(query, cancellationToken));

    private async Task<WindowsReliability> ReadSources(ReliabilityQuery query, CancellationToken ct)
    {
        var deadline = QueryDeadline.After(time, TimeSpan.FromSeconds(8));
        var both = query.Category == "all";
        var readRecords = query.Category is "all" or "records";
        var readStability = query.Category is "all" or "stability";
        var window = $"WHERE TimeGenerated >= '{WmiUtc.Literal(query.StartUtc)}' AND TimeGenerated < '{WmiUtc.Literal(query.EndUtc)}'";
        var coverage = new List<ReliabilityCoverage>(2);
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        Value<ReliabilityEntry<ReliabilityRecordFields>[]>? records = null;
        Value<ReliabilityEntry<ReliabilityStabilityFields>[]>? stability = null;
        var stalled = false;

        async Task<Value<ReliabilityEntry<T>[]>> Read<T>(string className, string columns, string kind, string prefix,
            Func<IWmiRow, Value<string>, (T Fields, RowOrder Order)> project, TimeSpan allotted)
        {
            ct.ThrowIfCancellationRequested();
            var source = "wmi:" + className;
            var progress = new Scan<T>(query.Limit);
            var slice = QueryDeadline.After(time, allotted);
            string? issue;
            if (stalled || slice.IsExpired)
            {
                issue = "sourceNotReached";
            }
            else if (!OperatingSystem.IsWindows() && ReferenceEquals(this, Local))
            {
                issue = "apiUnavailable";
            }
            else
            {
                var outcome = await lane.Worker.RunAsync(job => wmi.VisitOnThisThread(WmiScopes.Cimv2,
                    $"SELECT TimeGenerated, {columns} FROM {className} {window}", slice, job, ct, row =>
                    {
                        var timestamp = WmiUtc.Parse(row["TimeGenerated"]);
                        var accepted = timestamp >= query.StartUtc && timestamp < query.EndUtc;
                        var projection = accepted ? project(row, Value.Ok(TimelineFormat.Utc(timestamp!.Value), source)) : default;
                        return progress.Add(timestamp, accepted, projection, job, slice, ct);
                    }), slice, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                issue = outcome.Reason switch
                {
                    null => outcome.Value ? null : "scanLimit",
                    CheckReason.Timeout => "deadlineExceeded",
                    CheckReason.Denied => "accessDenied",
                    CheckReason.Unsupported => "apiUnavailable",
                    _ => "readFailed",
                };
                stalled = outcome.Reason == CheckReason.Timeout;
            }
            var result = progress.Seal();
            issue ??= result.InvalidTime ? "invalidField" : result.Count == 0 ? "coverageUnknown" : null;
            // The filtered WMI enumeration has no separate retention metadata.
            var oldestIssue = issue is "accessDenied" or "apiUnavailable" or "deadlineExceeded" or "sourceNotReached" or "readFailed"
                ? issue : "coverageUnknown";
            string[] reasons = issue is null || issue == oldestIssue ? [oldestIssue] : [issue, oldestIssue];
            string? completeFromUtc = null;
            if (issue == "scanLimit")
            {
                if (result.OrderVerified && result.LastScanned is { } cutoff)
                {
                    // The scan may have stopped in the middle of rows sharing this timestamp.
                    completeFromUtc = TimelineFormat.Utc(cutoff.AddTicks(1));
                }
                else
                {
                    reasons = [.. reasons, "orderUnverified"];
                }
            }
            var complete = issue is null;
            coverage.Add(new(source, complete ? Value.Ok(result.Count, source) : Missing<int>(source, issue!),
                Missing<string>(source, oldestIssue), complete, reasons, complete ? null : result.Count)
            {
                CompleteFromUtc = completeFromUtc,
            });
            warnings.UnionWith(reasons);
            if (result.Count > query.Limit)
            {
                warnings.Add("resultLimit");
            }
            var entries = result.Rows.Select((fields, index) =>
                new ReliabilityEntry<T>(FormattableString.Invariant($"{prefix}{index + 1}"), kind, fields)).ToArray();
            return entries.Length > 0 || complete ? Value.Ok(entries, source) : Missing<ReliabilityEntry<T>[]>(source, issue!);
        }

        if (readRecords)
        {
            records = await Read(RecordsClass, "SourceName, Logfile, EventIdentifier, RecordNumber",
                "reliabilityRecord", "r", ProjectRecord, deadline.Remaining / (both ? 2 : 1)).ConfigureAwait(false);
        }
        if (readStability)
        {
            stability = await Read(StabilityClass, "SystemStabilityIndex",
                "stabilityMetric", "s", ProjectStability, deadline.Remaining).ConfigureAwait(false);
        }
        return new(TimelineFormat.Utc(query.TakenAtUtc), new(TimelineFormat.Utc(query.StartUtc), TimelineFormat.Utc(query.EndUtc)),
            records, stability, [.. coverage], warnings.Contains("scanLimit") || warnings.Contains("resultLimit"),
            warnings.Order(StringComparer.Ordinal).Select(Warning).ToArray());
    }

    private static readonly string[] PublicSources =
    [
        "Application Error", "Application Hang", ".NET Runtime", "Windows Error Reporting", "Microsoft-Windows-WER-SystemErrorReporting",
        "Microsoft-Windows-Kernel-Power", "Display", "nvlddmkm", "Service Control Manager",
        "Microsoft-Windows-WindowsUpdateClient", "Microsoft-Windows-Kernel-PnP", "MsiInstaller",
        "EventLog", "Microsoft-Windows-UserPnp",
    ];

    private static (ReliabilityRecordFields, RowOrder) ProjectRecord(IWmiRow row, Value<string> time)
    {
        var source = PublicName(row["SourceName"], PublicSources, time.Source);
        var log = PublicName(row["Logfile"], [DiagnosticEventFields.Application, DiagnosticEventFields.System, "Setup"], time.Source);
        var eventId = Number(row["EventIdentifier"], time.Source);
        var record = Number(row["RecordNumber"], time.Source);
        return (new(time, source, log, eventId), new(log, source, eventId, record.Data, default));
    }

    private static (ReliabilityStabilityFields, RowOrder) ProjectStability(IWmiRow row, Value<string> time)
    {
        var raw = row["SystemStabilityIndex"];
        var index = raw switch { double real => real, float real => real, _ => double.NaN };
        var value = double.IsFinite(index) ? Value.Ok(index, time.Source)
            : Missing<double>(time.Source, raw is null ? "fieldMissing" : "invalidField");
        return (new(time, value), new(default, default, default, 0, value));
    }

    private static Value<string> PublicName(object? raw, string[] known, string source) => raw switch
    {
        string text when known.FirstOrDefault(label => label.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } label
            => Value.Ok(label, source),
        null or "" => Missing<string>(source, "fieldMissing"),
        string => Missing<string>(source, "redacted"),
        _ => Missing<string>(source, "invalidField"),
    };

    private static Value<uint> Number(object? raw, string source) => raw switch
    {
        uint n => Value.Ok(n, source),
        null => Missing<uint>(source, "fieldMissing"),
        _ => Missing<uint>(source, "invalidField"),
    };

    private static Value<T> Missing<T>(string source, string reason) =>
        Value.Missing<T>(DiagnosticEventReader.Status(reason), source, reason);

    private static TimelineWarning Warning(string code) => new(code, code switch
    {
        "accessDenied" => "Windows denied access to a reliability source.",
        "apiUnavailable" => "The WMI reliability source is unavailable.",
        "coverageUnknown" => "The oldest available reliability record could not be established. RAC may have generated no data.",
        "scanLimit" => "The row limit was reached. The returned rows reflect only the scanned portion.",
        "orderUnverified" => "Scanned reliability timestamps did not establish newest-first order.",
        "deadlineExceeded" => "A reliability source exceeded its allotted time.",
        "sourceNotReached" => "The allotted read time or worker was unavailable for this source.",
        "invalidField" => "A reliability row lacked a usable timestamp.",
        "readFailed" => "The WMI reliability read could not be completed.",
        _ => CrashTimelineReader.Warning(code).Message,
    });

    private readonly record struct RowOrder(Value<string> Log, Value<string> Source, Value<uint> Event, uint Record, Value<double> Index)
        : IComparable<RowOrder>
    {
        public int CompareTo(RowOrder other)
        {
            var comparison = Compare(Log, other.Log);
            if (comparison == 0)
            {
                comparison = Compare(Source, other.Source);
            }
            if (comparison == 0)
            {
                comparison = Event.Status.CompareTo(other.Event.Status);
            }
            if (comparison == 0)
            {
                comparison = Event.Data.CompareTo(other.Event.Data);
            }
            if (comparison == 0)
            {
                comparison = Record.CompareTo(other.Record);
            }
            if (comparison == 0)
            {
                comparison = Index.Status.CompareTo(other.Index.Status);
            }
            return comparison == 0 ? Index.Data.CompareTo(other.Index.Data) : comparison;
        }

        private static int Compare(Value<string> left, Value<string> right)
        {
            var comparison = string.CompareOrdinal(left.Data, right.Data);
            return comparison != 0 ? comparison : string.CompareOrdinal(left.Detail, right.Detail);
        }
    }

    private sealed class Scan<T>(int limit)
    {
        private readonly object _gate = new();
        private readonly PriorityQueue<T, (DateTime Time, RowOrder Order)> _top = new(
            Comparer<(DateTime Time, RowOrder Order)>.Create((left, right) =>
                left.Time == right.Time ? right.Order.CompareTo(left.Order) : left.Time.CompareTo(right.Time)));
        private int _scanned;
        private int _count;
        private bool _invalidTime;
        private bool _newestFirst = true;
        private DateTime? _lastScanned;
        private bool _sealed;

        public bool Add(DateTime? timestamp, bool accepted, (T Fields, RowOrder Order) projection, LaneJob job,
            QueryDeadline deadline, CancellationToken ct)
        {
            lock (_gate)
            {
                if (_sealed || job.IsAbandoned || ct.IsCancellationRequested || deadline.IsExpired)
                {
                    return false;
                }
                _scanned++;
                _invalidTime |= timestamp is null;
                _newestFirst &= timestamp is not null && !(timestamp > _lastScanned);
                _lastScanned = timestamp;
                if (accepted)
                {
                    _count++;
                    var key = (timestamp!.Value, projection.Order);
                    if (_top.Count < limit)
                    {
                        _top.Enqueue(projection.Fields, key);
                    }
                    else
                    {
                        _top.EnqueueDequeue(projection.Fields, key);
                    }
                }
                return _scanned < MaxRowsPerSource;
            }
        }

        public (int Count, bool InvalidTime, T[] Rows, bool OrderVerified, DateTime? LastScanned) Seal()
        {
            lock (_gate)
            {
                _sealed = true;
                return (_count, _invalidTime, _top.UnorderedItems.OrderBy(row => row.Priority.Time)
                    .ThenBy(row => row.Priority.Order).Select(row => row.Element).ToArray(), _newestFirst, _lastScanned);
            }
        }
    }
}
