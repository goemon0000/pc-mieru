using System.Runtime.InteropServices;
using System.Security.Cryptography;
using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

public interface IReadOnlyWindowsFailures
{
    Task<WindowsFailures?> ReadAsync(FailuresQuery query, CancellationToken cancellationToken);
}

public sealed record FailuresQuery(DateTime TakenAtUtc, DateTime StartUtc, DateTime EndUtc, int Limit, string Category,
    int MinDriverAgeDays = 365);
public sealed record FailureStateFields(Value<string> Name, Value<string> State, Value<string> StartMode, Value<uint> ExitCode);
public sealed record FailureState(string Ref, string Kind, string EventRef, FailureStateFields Fields);
public sealed record FailureCoverage(string Source, Value<int> Read, Value<string>? OldestAvailableUtc, bool Complete,
    string[] Reasons, int? PartialCount)
{
    public string? CompleteFromUtc { get; init; }
}
public sealed record WindowsFailures(string TakenAtUtc, TimelineWindow Window, Value<TimelineEntry[]> Events,
    Value<FailureState[]>? Current, FailureCoverage[] Coverage, bool Truncated, TimelineWarning[] Warnings)
{
    public string Format => "pcm-win-failures/1";
    public bool Redacted => true;
    public Value<DriverDateEntry[]>? DriverDates { get; init; }
}

internal sealed class FailuresReader(DiagnosticEventReader events, ManagementWmiReader wmi, DiagnosticLane lane, TimeProvider time)
    : IReadOnlyWindowsFailures
{
    public static FailuresReader Local { get; } = new(new(new NativeEventLogApi()),
        new(new ManagementWmiExecutor(), QueryLanes.Diagnostics.Worker), QueryLanes.Diagnostics, TimeProvider.System);

    private const string EventLog = "windowsEventLog";
    private const int ChannelLimit = 128;
    internal const int WmiLimit = 256;

    // The driver dates are read from every signed driver (the query cannot be narrowed by age), and an ordinary PC has more than WmiLimit of them:
    // this query has its own, larger bound, so that a normal machine is not reported as an incomplete read.
    internal const int DriverScanLimit = 4096;
    private const int StateScanLimit = 1024;

    public Task<WindowsFailures?> ReadAsync(FailuresQuery query, CancellationToken cancellationToken) =>
        lane.RunAsync(() => Read(query, cancellationToken));

    private async Task<WindowsFailures> Read(FailuresQuery query, CancellationToken ct)
    {
        var deadline = QueryDeadline.After(time, TimeSpan.FromSeconds(8));
        var window = new EventWindow(query.StartUtc, query.EndUtc);
        var selections = DiagnosticEventFields.Failures(query.Category);
        var hasCurrent = query.Category != "update";
        var driver = query.Category == "driver";
        var wmiSources = driver ? 2 : hasCurrent ? 1 : 0;
        var aliases = new EventAliases();
        var sources = new EventSourceResult[selections.Length];
        var localUnavailable = !OperatingSystem.IsWindows() && ReferenceEquals(this, Local);
        var stalled = false;
        for (var i = 0; i < selections.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var slice = QueryDeadline.After(time, deadline.Remaining / (selections.Length - i + wmiSources));
            var scan = new EventScan(selections[i], ChannelLimit, hasCurrent);
            string? issue;
            if (stalled || slice.IsExpired)
            {
                issue = "sourceNotReached";
            }
            else if (localUnavailable)
            {
                issue = "apiUnavailable";
            }
            else
            {
                var reading = await lane.Worker.RunAsync(job => events.Read(scan, window, true,
                    TimelineCategory.All, aliases, slice, job, ct), slice, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                stalled = reading.Reason == CheckReason.Timeout;
                issue = stalled ? "deadlineExceeded" : reading.HasValue ? null : "readFailed";
            }
            sources[i] = scan.Progress.Seal(scan.Selection.Channel, "failures", window.StartUtc, issue);
        }

        var candidates = CrashTimelineReader.Unique(sources).OrderByDescending(row => row.Time)
            .ThenBy(row => row, CrashTimelineReader.EventOrder).ToArray();
        var selected = candidates.Take(query.Limit).ToArray();
        var entries = selected.Select((row, index) => new TimelineEntry(FormattableString.Invariant($"e{index + 1}"),
            row.Kind, row.Definition.Channel, row.Definition.Provider, row.Definition.Id, row.Version, row.Level,
            TimelineFormat.Utc(row.Time), row.Fields)).ToArray();
        var coverage = sources.Select(result =>
        {
            var item = CrashTimelineReader.Coverage(result);
            return new FailureCoverage(item.Source, item.Read, item.OldestAvailableUtc, item.Complete, item.Reasons, item.PartialCount)
            {
                CompleteFromUtc = item.CompleteFromUtc,
            };
        }).ToList();
        var eventReasons = sources.SelectMany(source => source.Reasons).ToArray();
        var eventValue = entries.Length > 0 || eventReasons.Length == 0 ? Value.Ok(entries, EventLog)
            : CrashTimelineReader.Missing<TimelineEntry[]>(EventLog, eventReasons);
        var atResultLimit = candidates.Length > entries.Length;
        Value<FailureState[]>? current = null;
        if (hasCurrent)
        {
            var className = driver ? "Win32_SystemDriver" : "Win32_Service";
            var source = "wmi:" + className;
            var nameColumn = driver ? FailureNames.KeyName : FailureNames.DisplayName;
            var matches = BuildMatches(selected, entries, nameColumn);
            StateScan? scan = null;
            string? issue = null;
            if (stalled || deadline.IsExpired)
            {
                issue = "sourceNotReached";
            }
            else if (localUnavailable)
            {
                issue = "apiUnavailable";
            }
            else if (matches.Count > 0)
            {
                var slice = QueryDeadline.After(time, deadline.Remaining / wmiSources);
                scan = new StateScan(matches, source, nameColumn);
                var columns = driver ? "Name" : "Name, DisplayName";
                var reading = await lane.Worker.RunAsync(job => wmi.VisitOnThisThread(WmiScopes.Cimv2,
                    $"SELECT {columns}, State, StartMode, ExitCode FROM {className}", slice, job, ct,
                    row => scan.Add(row, job, slice, ct)), slice, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                stalled = reading.Reason == CheckReason.Timeout;
                issue = WmiIssue(reading);
            }
            var found = scan?.Seal() ?? [];
            if (issue == "scanLimit" && found.Length == matches.Count)
            {
                issue = null;
            }
            if (scan is not null || issue is not null)
            {
                coverage.Add(new(source, issue is null ? Value.Ok(found.Length, source) : Missing<int>(source, issue),
                    null, issue is null, issue is null ? [] : [issue], issue is null ? null : found.Length));
            }
            var type = driver ? "driver" : "service";
            var states = found.Take(query.Limit).Select((item, index) =>
            {
                var match = matches[item.Key];
                var name = match.Name ?? aliases.Name(DiagnosticEventFields.System, source, type, item.Key);
                return new FailureState(FormattableString.Invariant($"c{index + 1}"), type + "State", match.EventRef,
                    new(Value.Ok(name, source), item.State, item.StartMode, item.ExitCode));
            }).ToArray();
            var reasons = issue is null ? eventReasons : [.. eventReasons, issue];
            if (states.Length == 0)
            {
                if (matches.Count > 0 && issue is null)
                {
                    reasons = ["noMatch"];
                }
                else if (selected.Any(row => row.NameKeys is not { Length: > 0 }))
                {
                    reasons = [.. reasons, "fieldMissing"];
                }
            }
            current = states.Length > 0 || reasons.Length == 0 ? Value.Ok(states, source)
                : CrashTimelineReader.Missing<FailureState[]>(source, reasons);
            atResultLimit |= states.Length < found.Length;
        }

        Value<DriverDateEntry[]>? driverDates = null;
        if (driver)
        {
            var scan = new DriverDateScan(DateOnly.FromDateTime(query.TakenAtUtc), query.MinDriverAgeDays);
            string? issue;
            if (stalled || deadline.IsExpired)
            {
                issue = "sourceNotReached";
            }
            else if (localUnavailable)
            {
                issue = "apiUnavailable";
            }
            else
            {
                var reading = await lane.Worker.RunAsync(job => wmi.VisitOnThisThread(WmiScopes.Cimv2,
                    DriverDateScan.Select, deadline, job, ct, row => scan.Add(row, job, deadline, ct)), deadline, ct)
                    .ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                issue = WmiIssue(reading);
            }
            var (dates, count) = scan.Seal(query.Limit, aliases);
            const string source = DriverDateScan.Source;
            coverage.Add(new(source, issue is null ? Value.Ok(count, source) : DriverDateScan.Missing<int>(issue),
                null, issue is null, issue is null ? [] : [issue], issue is null or "sourceNotReached" || localUnavailable ? null : count));
            driverDates = dates.Length > 0 || issue is null ? Value.Ok(dates, source) : DriverDateScan.Missing<DriverDateEntry[]>(issue);
            atResultLimit |= dates.Length < count;
        }

        var warnings = coverage.SelectMany(row => row.Reasons).Distinct(StringComparer.Ordinal).ToList();
        if (atResultLimit)
        {
            warnings.Add("resultLimit");
        }
        if (current?.Detail is ("fieldMissing" or "noMatch") and var currentIssue && !warnings.Contains(currentIssue))
        {
            warnings.Add(currentIssue);
        }
        return new(TimelineFormat.Utc(query.TakenAtUtc), TimelineFormat.Window(window), eventValue, current,
            [.. coverage], atResultLimit || warnings.Any(code => code is "scanLimit" or "payloadTooLarge"),
            warnings.Order(StringComparer.Ordinal).Select(Warning).ToArray()) { DriverDates = driverDates };
    }

    private static string? WmiIssue(CheckReading<bool> reading) => reading.Reason switch
    {
        null => reading.Value ? null : "scanLimit",
        CheckReason.Timeout => "deadlineExceeded",
        CheckReason.Denied => "accessDenied",
        CheckReason.Unsupported => "apiUnavailable",
        _ => "readFailed",
    };

    private sealed record Match(int Rank, string EventRef, string? Name);

    private static Dictionary<string, Match> BuildMatches(ObservedEvent[] selected, TimelineEntry[] entries, string nameColumn)
    {
        var matches = new Dictionary<string, Match>(StringComparer.Ordinal);
        for (var i = 0; i < selected.Length; i++)
        {
            var row = selected[i];
            if (FailureNames.WmiNameColumn(row.Definition.Id) != nameColumn ||
                row.NameKeys is not { Length: > 0 } keys)
            {
                continue;
            }
            var field = row.Definition.Id == 7026 ? "driver" : "service";
            var name = keys.Length == 1 ? row.Fields[field].Data : null;
            foreach (var key in keys)
            {
                matches.TryAdd(key, new(i, entries[i].Ref, name));
            }
        }
        return matches;
    }

    private static Value<T> Missing<T>(string source, string issue) =>
        Value.Missing<T>(DiagnosticEventReader.Status(issue), source, issue);

    private static TimelineWarning Warning(string code) => new(code, code switch
    {
        "accessDenied" => "Windows denied access to a diagnostic source.",
        "apiUnavailable" => "A Windows diagnostic source is unavailable.",
        "scanLimit" => "A read limit was reached. Results reflect the scanned portion.",
        "deadlineExceeded" => "A diagnostic source exceeded its allotted time.",
        "sourceNotReached" => "The allotted read time or worker was unavailable for this source.",
        "readFailed" => "A Windows diagnostic read could not be completed.",
        "fieldMissing" => "A failure record lacked a comparable service or driver name.",
        "noMatch" => "No current service or driver matched the failure records.",
        _ => CrashTimelineReader.Warning(code).Message,
    });

    private sealed record StateRow(string Key, Value<string> State, Value<string> StartMode, Value<uint> ExitCode);

    private sealed class StateScan(Dictionary<string, Match> matches, string source, string nameColumn)
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, StateRow> _rows = new(StringComparer.Ordinal);
        private int _scanned;
        private bool _sealed;

        public bool Add(IWmiRow row, LaneJob job, QueryDeadline deadline, CancellationToken ct)
        {
            var key = FailureNames.Key(row[nameColumn] as string);
            var projected = key is not null && matches.ContainsKey(key) ? Project(row, key, source) : null;
            lock (_gate)
            {
                if (_sealed || job.IsAbandoned || deadline.IsExpired || ct.IsCancellationRequested)
                {
                    return false;
                }
                if (projected is not null)
                {
                    _rows.TryAdd(projected.Key, projected);
                }
                return ++_scanned < StateScanLimit && _rows.Count < matches.Count;
            }
        }

        public StateRow[] Seal()
        {
            lock (_gate)
            {
                _sealed = true;
                return _rows.Values.OrderBy(row => matches[row.Key].Rank).ThenBy(row => row.Key, StringComparer.Ordinal).ToArray();
            }
        }

        private static StateRow Project(IWmiRow row, string key, string source)
        {
            var state = row["State"];
            var mode = row["StartMode"];
            var code = row["ExitCode"];
            return new(key, state switch
            {
                "Stopped" => Value.Ok("stopped", source),
                "Start Pending" => Value.Ok("startPending", source),
                "Stop Pending" => Value.Ok("stopPending", source),
                "Running" => Value.Ok("running", source),
                "Continue Pending" => Value.Ok("continuePending", source),
                "Pause Pending" => Value.Ok("pausePending", source),
                "Paused" => Value.Ok("paused", source),
                "Unknown" => Value.Ok("unknown", source),
                _ => Missing<string>(source, state is null or "" ? "fieldMissing" : "invalidField"),
            }, mode switch
            {
                "Boot" => Value.Ok("boot", source),
                "System" => Value.Ok("system", source),
                "Auto" => Value.Ok("automatic", source),
                "Manual" => Value.Ok("manual", source),
                "Disabled" => Value.Ok("disabled", source),
                _ => Missing<string>(source, mode is null or "" ? "fieldMissing" : "invalidField"),
            }, code is uint number ? Value.Ok(number, source)
                : Missing<uint>(source, code is null ? "fieldMissing" : "invalidField"));
        }
    }
}

internal static class FailureNames
{
    public const string KeyName = "Name";
    public const string DisplayName = "DisplayName";
    private const int MaxNames = 16;
    private static readonly char[] LineBreaks = ['\r', '\n'];

    // The timeout events project param2. The other failures here project param1.
    public static string? WmiNameColumn(int eventId) => eventId switch
    {
        7000 or 7001 or 7009 or 7011 or 7023 or 7024 or 7031 or 7034 => DisplayName,
        7026 => KeyName,
        _ => null,
    };

    public static string[] Project(int eventId, EventCell[] payload, EventReadProgress progress)
    {
        var raw = payload[0].Text;
        var nameColumn = WmiNameColumn(eventId);
        if (raw is null || nameColumn is null)
        {
            return [];
        }
        if (nameColumn == DisplayName)
        {
            return Key(raw) is { } key ? [key] : [];
        }
        // SCM 7026 is the one insertion that may hold a list of driver names, one per line.
        var names = raw.Split(LineBreaks, MaxNames + 1, StringSplitOptions.RemoveEmptyEntries);
        if (names.Length > MaxNames)
        {
            progress.Reason("scanLimit");
        }
        return names.Take(MaxNames).Select(Key).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
    }

    public static string? Key(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256 ||
            name.Any(ch => char.IsControl(ch) || ch is '/' or '\\'))
        {
            return null;
        }
        var normalized = name.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(normalized.AsSpan())));
    }
}
