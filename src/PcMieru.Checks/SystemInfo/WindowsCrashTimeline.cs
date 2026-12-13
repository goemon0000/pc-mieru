using System.Globalization;
using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

public interface IReadOnlyWindowsCrashTimeline
{
    // Null means the one diagnostic lane is occupied.
    Task<WindowsCrashTimeline?> ReadAsync(CrashTimelineQuery query, CancellationToken cancellationToken);
}

public sealed record CrashTimelineQuery(DateTime TakenAtUtc, DateTime StartUtc, DateTime EndUtc, int Limit, string Category);
public sealed record TimelineWindow(string StartUtc, string EndUtc);
public sealed record TimelineOrigin(string Channel, string Provider);
public sealed record TimelineEntry(string Ref, string Kind, string Channel, string Provider, int EventId, byte Version, byte Level,
    string TimeUtc, Dictionary<string, Value<string>> Fields);
public sealed record TimelineRelation(string AnchorRef, string ContextRef, decimal DeltaMs, TimelineOrigin AnchorSource, TimelineOrigin ContextSource)
{
    public string Basis => "timeProximity";
}
public sealed record TimelineCoverage(string Source, string Phase, Value<int> Read, Value<string> OldestAvailableUtc, bool Complete,
    string[] Reasons, int? PartialCount, TimelineWindow[]? QueriedWindows)
{
    public string? CompleteFromUtc { get; init; }
}
public sealed record TimelineWarning(string Code, string Message);
public sealed record WindowsCrashTimeline(string TakenAtUtc, TimelineWindow Window, Value<TimelineEntry[]> Entries,
    TimelineRelation[] Relations, TimelineCoverage[] Coverage, bool Truncated, TimelineWarning[] Warnings)
{
    public string Format => "pcm-win-timeline/1";
    public bool Redacted => true;
}

internal static class TimelineFormat
{
    public static string Utc(DateTime value) => value.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
    public static TimelineWindow Window(EventWindow window) => new(Utc(window.StartUtc), Utc(window.EndUtc));
}

public static class WindowsDiagnostics
{
    public static IReadOnlyWindowsBootDurations OpenBootDurations() => BootDurationsReader.Local;
    public static IReadOnlyWindowsCrashTimeline OpenCrashTimeline() => CrashTimelineReader.Local;
    public static IReadOnlyWindowsReliability OpenReliability() => ReliabilityReader.Local;
    public static IReadOnlyWindowsFailures OpenFailures() => FailuresReader.Local;
    public static IReadOnlyWindowsStartup OpenStartup() => StartupReader.Local;

    public static IReadOnlyWindowsDefender OpenDefender() => DefenderReader.Local;
}

internal sealed class CrashTimelineReader(DiagnosticEventReader eventReader, QueryLane lane, TimeProvider time, DiagnosticLane? shared = null)
    : IReadOnlyWindowsCrashTimeline
{
    public static CrashTimelineReader Local { get; } = new(new(new NativeEventLogApi()), QueryLanes.Diagnostics.Worker,
        TimeProvider.System, QueryLanes.Diagnostics);
    private const int PerChannel = 128;
    private const int Total = 512;
    private const int MaxRelations = 48;
    private const string EventLog = "windowsEventLog";
    private static readonly TimeSpan Near = TimeSpan.FromMinutes(15);
    private readonly DiagnosticLane _diagnostics = shared ?? new(lane);

    public Task<WindowsCrashTimeline?> ReadAsync(CrashTimelineQuery query, CancellationToken cancellationToken) =>
        _diagnostics.RunAsync(() => ReadTimeline(query, cancellationToken));

    private async Task<WindowsCrashTimeline> ReadTimeline(CrashTimelineQuery query, CancellationToken ct)
    {
        var deadline = QueryDeadline.After(time, TimeSpan.FromSeconds(8));
        var anchorDeadline = QueryDeadline.After(time, TimeSpan.FromSeconds(3));
        var window = new EventWindow(query.StartUtc, query.EndUtc);
        var category = query.Category switch
        {
            "application" => TimelineCategory.Application, "system" => TimelineCategory.System,
            "display" => TimelineCategory.Display, _ => TimelineCategory.All,
        };
        var aliases = new EventAliases();
        var (anchorSources, stalled) = await ReadSources(DiagnosticEventFields.Anchors(category), [window], Total / 2,
            category, "anchor", aliases, anchorDeadline, ct).ConfigureAwait(false);
        var allAnchors = Unique(anchorSources).OrderByDescending(row => row.Time).ThenBy(row => row, EventOrder).ToArray();
        var anchors = allAnchors.Take(query.Limit).ToArray();
        var contextSources = anchors.Length == 0 ? [] :
            (await ReadSources(DiagnosticEventFields.ContextFor(anchors), ContextWindows(anchors, window), Total - anchorSources.Sum(s => s.Consumed),
                category, "context", aliases, deadline, ct, stalled, PowerLossWindow(anchors)).ConfigureAwait(false)).Sources;
        var candidates = Nearest(anchors, Unique(contextSources));
        var selected = new HashSet<ObservedEvent>();
        var relations = new List<(ObservedEvent Anchor, ObservedEvent Context)>();
        var truncated = anchors.Length < allAnchors.Length;
        foreach (var candidate in candidates)
        {
            if (relations.Count == MaxRelations || (!selected.Contains(candidate.Context) && selected.Count == Math.Min(query.Limit, 24)))
            {
                truncated = true;
                continue;
            }
            selected.Add(candidate.Context);
            relations.Add(candidate);
        }

        ct.ThrowIfCancellationRequested();
        var sources = anchorSources.Concat(contextSources).ToArray();
        var warnings = sources.SelectMany(s => s.Reasons).Distinct(StringComparer.Ordinal).Select(Warning).ToList();
        if (truncated)
        {
            warnings.Add(Warning("resultLimit"));
        }
        if (anchors.Length == 0 && anchorSources.All(source => source.Complete))
        {
            warnings.Add(Warning("noAnchors"));
        }
        if (contextSources.Length > 0)
        {
            if (contextSources.Any(source => !source.Complete))
            {
                warnings.Add(Warning("contextIncomplete"));
            }
            else if (relations.Count == 0)
            {
                warnings.Add(Warning("noNearbyContext"));
            }
            if (anchors.Length > relations.Select(r => r.Anchor).Distinct().Count())
            {
                warnings.Add(Warning("anchorsWithoutContext"));
            }
        }

        var ordered = anchors.Concat(selected).OrderBy(row => row.Time).ThenBy(row => row, EventOrder).ToArray();
        var refs = ordered.Select((row, index) => (row, Ref: FormattableString.Invariant($"e{index + 1}")))
            .ToDictionary(pair => pair.row, pair => pair.Ref);
        var entries = ordered.Select(row => new TimelineEntry(refs[row], row.Kind, row.Definition.Channel,
            row.Definition.Provider, row.Definition.Id, row.Version, row.Level, TimelineFormat.Utc(row.Time), row.Fields)).ToArray();
        var links = relations.Select(link => new TimelineRelation(refs[link.Anchor], refs[link.Context],
            (decimal)(link.Context.Time - link.Anchor.Time).Ticks / TimeSpan.TicksPerMillisecond,
            new(link.Anchor.Definition.Channel, link.Anchor.Definition.Provider),
            new(link.Context.Definition.Channel, link.Context.Definition.Provider))).ToArray();
        var value = entries.Length > 0 || anchorSources.All(row => row.Complete)
            ? Value.Ok(entries, EventLog) : Missing<TimelineEntry[]>(EventLog, anchorSources.SelectMany(row => row.Reasons));
        return new(TimelineFormat.Utc(query.TakenAtUtc), TimelineFormat.Window(window), value, links,
            sources.Select(Coverage).ToArray(), truncated || sources.Any(s => s.Reasons.Any(reason => reason is "scanLimit" or "payloadTooLarge")),
            [.. warnings]);
    }

    private async Task<(EventSourceResult[] Sources, bool Stalled)> ReadSources(IReadOnlyList<EventSelection> selections,
        EventWindow[] windows, int budget, TimelineCategory category, string phase, EventAliases aliases, QueryDeadline deadline,
        CancellationToken ct, bool stalled = false, Func<EventDefinition[], EventWindow, EventWindow?>? groupWindow = null)
    {
        var scans = selections.Select((selection, index) => new EventScan(selection,
            Math.Min(PerChannel, budget / selections.Count + (index < budget % selections.Count ? 1 : 0)))
            { GroupWindow = groupWindow }).ToArray();
        var issues = new string?[scans.Length];
        for (var windowIndex = 0; windowIndex < windows.Length && !stalled; windowIndex++)
        {
            var next = windows[windowIndex];
            var last = windowIndex == windows.Length - 1;
            for (var i = 0; i < scans.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var scan = scans[i];
                if (scan.Finished)
                {
                    continue;
                }
                var left = scans.Skip(i).Count(source => !source.Finished);
                var slice = QueryDeadline.After(time, deadline.Remaining / left);
                if (slice.IsExpired || lane.Held != 0)
                {
                    stalled = true;
                    break;
                }
                if (scan.Budget < 2 || !OperatingSystem.IsWindows() && ReferenceEquals(this, Local))
                {
                    issues[i] = scan.Budget < 2 ? "scanLimit" : "apiUnavailable";
                    scan.Finished = true;
                    continue;
                }
                var reading = await lane.RunAsync(job => eventReader.Read(scan, next, last, category,
                    aliases, slice, job, ct), slice, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (reading.Reason == CheckReason.Timeout)
                {
                    issues[i] = "deadlineExceeded";
                    stalled = true;
                    break;
                }
                if (!reading.HasValue)
                {
                    issues[i] = "readFailed";
                    scan.Finished = true;
                }
            }
        }
        return (scans.Select((scan, i) => scan.Progress.Seal(scan.Selection.Channel, phase, windows[^1].StartUtc,
            issues[i] ?? (scan.Finished ? null : "sourceNotReached"))).ToArray(), stalled);
    }

    internal static IEnumerable<ObservedEvent> Unique(EventSourceResult[] sources) =>
        sources.SelectMany(source => source.Events).DistinctBy(row => (row.Definition.Channel, row.Number));

    private static EventWindow[] ContextWindows(ObservedEvent[] anchors, EventWindow request)
    {
        var merged = new List<EventWindow>();
        foreach (var row in anchors.Reverse())
        {
            var start = row.Time - request.StartUtc > Near ? row.Time - Near : request.StartUtc;
            var end = request.EndUtc - row.Time > Near ? row.Time.Add(Near).AddTicks(1) : request.EndUtc;
            if (merged.Count > 0 && start <= merged[^1].EndUtc)
            {
                var previous = merged[^1];
                if (previous.EndUtc < end)
                {
                    merged[^1] = previous with { EndUtc = end };
                }
            }
            else
            {
                merged.Add(new(start, end));
            }
        }
        merged.Reverse();
        return [.. merged];
    }

    // The WHEA group reads only the stretch that can be related: from 15 minutes before a Kernel-Power 41 up to the 41 itself.
    // Inside one context window that is one range from the earliest such start to the latest 41 (the end is exclusive, so +1 tick).
    // Other groups keep the whole window. Without it a burst of corrected errors after the restart would use up the 16 reads.
    internal static Func<EventDefinition[], EventWindow, EventWindow?> PowerLossWindow(ObservedEvent[] anchors) => (group, window) =>
    {
        if (DiagnosticEventFields.Group(group[0]) != EventGroup.Whea)
        {
            return window;
        }
        DateTime? start = null;
        DateTime? end = null;
        foreach (var row in anchors.Where(DiagnosticEventFields.IsPowerLoss))
        {
            var from = row.Time - Near > window.StartUtc ? row.Time - Near : window.StartUtc;
            var to = row.Time.AddTicks(1) < window.EndUtc ? row.Time.AddTicks(1) : window.EndUtc;
            if (from < to)
            {
                start = start is { } s0 && s0 < from ? s0 : from;
                end = end is { } e0 && e0 > to ? e0 : to;
            }
        }
        return start is { } a && end is { } b ? new EventWindow(a, b) : null;
    };

    // A WHEA record is related only to a Kernel-Power 41 that was logged after it (up to the same window as the others).
    private static bool IsNear(EventGroup kind, ObservedEvent anchor, ObservedEvent row) => kind == EventGroup.Whea
        ? DiagnosticEventFields.IsPowerLoss(anchor) && anchor.Time - row.Time is { } before && before >= TimeSpan.Zero && before <= Near
        : (row.Time - anchor.Time).Duration() <= Near;

    private static IEnumerable<(ObservedEvent Anchor, ObservedEvent Context)> Nearest(ObservedEvent[] anchors,
        IEnumerable<ObservedEvent> context)
    {
        var grouped = context.ToLookup(row => DiagnosticEventFields.Group(row.Definition));
        var choices = from anchor in anchors
                      from kind in new[] { EventGroup.Update, EventGroup.Device, EventGroup.Service, EventGroup.Whea }
                      let closest = grouped[kind].Where(row => IsNear(kind, anchor, row))
                          .OrderBy(row => (row.Time - anchor.Time).Duration()).ThenBy(row => row.Time).ThenBy(row => row, EventOrder)
                          .FirstOrDefault()
                      where closest is not null
                      select (anchor, closest);
        return choices.OrderBy(link => (link.closest.Time - link.anchor.Time).Duration())
            .ThenByDescending(link => link.anchor.Time).ThenBy(link => DiagnosticEventFields.Group(link.closest.Definition))
            .ThenBy(link => link.anchor, EventOrder).ThenBy(link => link.closest, EventOrder);
    }

    internal static readonly IComparer<ObservedEvent> EventOrder = Comparer<ObservedEvent>.Create((left, right) =>
    {
        var sort = string.CompareOrdinal(left.Definition.Channel, right.Definition.Channel);
        if (sort == 0)
        {
            sort = string.CompareOrdinal(left.Definition.Provider, right.Definition.Provider);
        }
        return sort == 0 ? left.Number.CompareTo(right.Number) : sort;
    });

    internal static TimelineCoverage Coverage(EventSourceResult result)
    {
        var source = "eventLog:" + result.Channel;
        var reasons = result.Reasons.Order(StringComparer.Ordinal).ToArray();
        var oldest = result.Oldest is { } time ? Value.Ok(TimelineFormat.Utc(time), source)
            : Missing<string>(source, [result.OldestIssue ?? "coverageUnknown"]);
        var knownCount = result.Events.DistinctBy(row => row.Number).Count();
        var issue = reasons.FirstOrDefault(reason => DiagnosticEventReader.Status(reason) != ValueStatus.NotCollected);
        return new(source, result.Phase, result.Complete ? Value.Ok(knownCount, source) : Missing<int>(source, issue is null ? reasons : [issue]),
            oldest, result.Complete, reasons, result.Complete ? null : knownCount,
            result.Phase == "context" ? result.Windows.Select(TimelineFormat.Window).ToArray() : null)
        {
            CompleteFromUtc = result.CompleteFrom is { } cutoff ? TimelineFormat.Utc(cutoff) : null,
        };
    }

    internal static Value<T> Missing<T>(string source, IEnumerable<string> reasons)
    {
        var codes = reasons.Distinct(StringComparer.Ordinal).ToArray();
        var reason = codes.Length == 1 ? codes[0] : "incompleteSources";
        return Value.Missing<T>(DiagnosticEventReader.Status(reason), source, reason);
    }

    internal static TimelineWarning Warning(string code) => new(code, code switch
    {
        "accessDenied" => "Windows denied access to an event log.",
        "apiUnavailable" => "Windows Event Log is unavailable.",
        "channelMissing" => "The event channel is unavailable.",
        "channelStateUnknown" => "The channel's enabled state could not be checked.",
        "logDisabled" => "The channel is disabled. Retained entries may still be visible.",
        "logEmpty" => "The channel has no retained records.",
        "coverageUnknown" => "The oldest retained record could not be established.",
        "retentionGap" => "The oldest retained record is newer than the start of the requested range.",
        "scanLimit" => "The event read limit was reached.",
        "resultLimit" => "The result limit was reached. Use a smaller limit or a narrower window.",
        "payloadTooLarge" => "Event data exceeded the projection buffer.",
        "deadlineExceeded" => "An event source exceeded its allotted time.",
        "sourceNotReached" => "The allotted read time or event reader was unavailable for this source.",
        "sourceChanged" => "Windows reported an invalidated event query.",
        "invalidField" => "An event header had an invalid field.",
        "schemaVersion" => "An event used an unrecognized schema version.",
        "fieldMissing" => "An event lacked a field needed for classification.",
        "contextIncomplete" => "Nearby events are the closest within the observed range.",
        "anchorsWithoutContext" => "Some crash records have no nearby event in the returned evidence.",
        "noNearbyContext" => "No matching nearby event was found in the observed range.",
        "noAnchors" => "No matching crash record was found in the observed range.",
        _ => "Windows Event Log could not complete a read.",
    });
}
