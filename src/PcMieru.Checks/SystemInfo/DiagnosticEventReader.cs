using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

internal readonly record struct EventCell(string? Text, ulong? Number, bool Missing = false, int? NativeType = null);

internal interface IDiagnosticEventApi : IEventLogApi
{
    int CreateContext(string[] paths, out nint context);
    int Render(nint context, nint record, Span<EventCell> cells);
    int Enabled(string channel, out bool enabled);
}

internal sealed record ObservedEvent(EventDefinition Definition, ulong Number, byte Version, byte Level,
    DateTime Time, string Kind, Dictionary<string, Value<string>> Fields, string[]? NameKeys = null,
    BootDurationFields? BootFields = null, DefenderEventFields? DefenderFields = null);

internal readonly record struct EventWindow(DateTime StartUtc, DateTime EndUtc)
{
    public bool Contains(DateTime value) => value >= StartUtc && value < EndUtc;
}

internal sealed class EventReadProgress
{
    private readonly object _sync = new();
    private readonly List<ObservedEvent> _events = [];
    private readonly List<EventWindow> _windows = [];
    private readonly HashSet<string> _reasons = new(StringComparer.Ordinal);
    private DateTime? _oldest;
    private DateTime? _completeFrom;
    private bool _boundaryUnknown;
    private string? _oldestIssue;
    private bool _sealed;
    private int _consumed;

    public void Record(ObservedEvent row)
    {
        lock (_sync)
        {
            if (!_sealed)
            {
                _events.Add(row);
            }
        }
    }

    public void Queried(EventWindow window)
    {
        lock (_sync)
        {
            if (!_sealed && !_windows.Contains(window))
            {
                _windows.Add(window);
            }
        }
    }

    public void Charge(int count)
    {
        lock (_sync)
        {
            if (!_sealed)
            {
                _consumed += count;
            }
        }
    }

    public void Reason(string issue, bool boundaryUnknown = false)
    {
        lock (_sync)
        {
            if (!_sealed)
            {
                _reasons.Add(issue);
                _boundaryUnknown |= boundaryUnknown;
            }
        }
    }

    public void Oldest(DateTime? oldest, string? issue)
    {
        lock (_sync)
        {
            if (!_sealed)
            {
                _oldest = oldest;
                _oldestIssue = issue;
            }
        }
    }

    public void QuotaReached(DateTime? oldestScanned)
    {
        lock (_sync)
        {
            if (_sealed)
            {
                return;
            }
            _reasons.Add("scanLimit");
            _boundaryUnknown |= oldestScanned is null;
            // Rows at the cutoff may remain unread. Use the newest boundary across the channel's groups.
            var boundary = oldestScanned?.AddTicks(1);
            if (_completeFrom is null || boundary > _completeFrom)
            {
                _completeFrom = boundary;
            }
        }
    }

    public EventSourceResult Seal(string channel, string phase, DateTime requestedStart, string? stopped)
    {
        lock (_sync)
        {
            _sealed = true;
            if (stopped is not null)
            {
                _reasons.Add(stopped);
            }
            if (_oldestIssue is not null)
            {
                _reasons.Add(_oldestIssue);
            }
            if (_oldest > requestedStart)
            {
                _reasons.Add("retentionGap");
            }
            return new(channel, phase, [.. _events], [.. _windows], [.. _reasons], _oldest, _oldestIssue ?? stopped, _consumed,
                stopped is null && !_boundaryUnknown ? _completeFrom : null);
        }
    }
}

internal sealed record EventSourceResult(string Channel, string Phase, ObservedEvent[] Events, EventWindow[] Windows,
    string[] Reasons, DateTime? Oldest, string? OldestIssue, int Consumed, DateTime? CompleteFrom)
{
    public bool Complete => Reasons.Length == 0;
}

internal sealed class EventScan(EventSelection selection, int budget, bool matchScmNames = false)
{
    public EventSelection Selection { get; } = selection;
    public EventReadProgress Progress { get; } = new();
    public int Budget { get; } = budget;
    public bool MatchScmNames { get; } = matchScmNames;
    public int[]? Remaining { get; set; }
    public bool Finished { get; set; }
    // Narrows one group's window inside the current context window (null result: the group is not read there).
    public Func<EventDefinition[], EventWindow, EventWindow?>? GroupWindow { get; init; }
}

internal sealed class DiagnosticEventReader(IDiagnosticEventApi api)
{
    private const int Reverse = 0x200;
    private const int Forward = 0x100;
    private const int InsufficientBuffer = 122;
    private const int BatchSize = 8;
    // A channel that answers every wait with ERROR_TIMEOUT is given up this long before its deadline, not at it: the read then returns its own
    // (incomplete) answer instead of racing the lane's timer, which would turn it into a timeout of the whole read and leave the channels after it unread.
    private static readonly TimeSpan GiveUpMargin = TimeSpan.FromMilliseconds(50);
    private static readonly string[] TimePath = ["Event/System/TimeCreated/@SystemTime"];
    private static readonly string[] HeaderPaths =
    [
        "Event/System/Provider/@Name", "Event/System/Channel", "Event/System/EventID", "Event/System/Version",
        "Event/System/Level", "Event/System/EventRecordID", TimePath[0],
    ];

    public CheckReading<bool> Read(EventScan scan, EventWindow window, bool lastWindow, TimelineCategory category,
        EventAliases aliases, QueryDeadline deadline, LaneJob job, CancellationToken ct)
    {
        var selection = scan.Selection;
        var progress = scan.Progress;
        bool Stopped() => job.IsAbandoned || ct.IsCancellationRequested || deadline.IsExpired;
        // The caller stopped waiting or the user stopped: the only stops that are a timeout of the read. The deadline running out on a channel that
        // only ever times out is not one (the read says what it got and the next channel still has its own share).
        bool Dropped() => job.IsAbandoned || ct.IsCancellationRequested;
        var renderers = new Dictionary<string[], nint>();
        try
        {
            int Context(string[] paths, out nint context)
            {
                if (renderers.TryGetValue(paths, out context))
                {
                    return 0;
                }
                var error = api.CreateContext(paths, out context);
                if (error == 0)
                {
                    renderers.Add(paths, context);
                }
                return error;
            }

            if (scan.Remaining is null)
            {
                var oldestIssue = ReadOldest(selection.Channel, Context, deadline, Stopped, progress, out var oldest, out var oldestCharge,
                    out var oldestLastWaitHitDeadline);
                if (Dropped() || Stopped() && !oldestLastWaitHitDeadline)
                {
                    return CheckReading<bool>.TimedOut();
                }
                if (oldestLastWaitHitDeadline)
                {
                    GiveUp(scan, progress);
                    return CheckReading<bool>.Ok(true);
                }
                progress.Oldest(oldest, oldestIssue);
                if (oldestIssue is "accessDenied" or "channelMissing" or "apiUnavailable" or "sourceChanged")
                {
                    scan.Finished = true;
                    return CheckReading<bool>.Ok(true);
                }
                var enabledError = api.Enabled(selection.Channel, out var enabled);
                if (Stopped())
                {
                    return CheckReading<bool>.TimedOut();
                }
                if (enabledError != 0)
                {
                    progress.Reason("channelStateUnknown");
                }
                else if (!enabled)
                {
                    progress.Reason("logDisabled");
                }
                var budget = scan.Budget - oldestCharge;
                scan.Remaining = Allocate(selection, budget);
            }

            var headerError = Context(HeaderPaths, out var header);
            if (headerError != 0)
            {
                progress.Reason(Reason(headerError));
                scan.Finished = true;
                return CheckReading<bool>.Ok(true);
            }

            var cells = new EventCell[HeaderPaths.Length];
            var handles = new nint[BatchSize];
            var spare = 0;
            for (var groupIndex = 0; groupIndex < selection.Groups.Length; groupIndex++)
            {
                var group = selection.Groups[groupIndex];
                var quota = scan.Remaining[groupIndex];
                if (quota <= 0)
                {
                    continue;
                }
                if (Stopped())
                {
                    return CheckReading<bool>.TimedOut();
                }
                var groupWindow = scan.GroupWindow is null ? window : scan.GroupWindow(group, window);
                if (groupWindow is not { } narrowed)
                {
                    continue;
                }
                quota += spare;
                spare = 0;
                DateTime? oldestScanned = null;
                var timestampMissing = false;
                var lastWaitHitDeadline = false;
                var error = api.Query(selection.Channel, BuildXPath(group, narrowed, category), EventLogFlags.QueryChannelPath | Reverse, out var cursor);
                try
                {
                    if (Stopped())
                    {
                        return CheckReading<bool>.TimedOut();
                    }
                    if (error == 0)
                    {
                        progress.Queried(window);
                        while (quota > 0 && !Stopped())
                        {
                            error = api.Next(cursor, WaitMilliseconds(deadline), handles.AsSpan(0, Math.Min(quota, BatchSize)), out var count);
                            try
                            {
                                if (error == EventLogFlags.ErrorTimeout && count == 0 && !Stopped() && !NearDeadline(deadline))
                                {
                                    continue; // one 250 ms wait with nothing in it is not the end: the deadline of the whole read is what ends it
                                }
                                if (error != 0 || count == 0)
                                {
                                    lastWaitHitDeadline = error == EventLogFlags.ErrorTimeout && count == 0 && !Dropped();
                                    error = error == 0 ? -1 : error;
                                    break;
                                }
                                progress.Charge(count);
                                quota -= count;
                                for (var i = 0; i < count && !Stopped(); i++)
                                {
                                    var row = ReadEvent(handles[i], header, cells, group, narrowed, Context, category, aliases, Stopped, scan,
                                        out var timestamp);
                                    timestampMissing |= timestamp is null;
                                    if (oldestScanned is null || timestamp < oldestScanned)
                                    {
                                        oldestScanned = timestamp;
                                    }
                                    if (row is not null && !Stopped())
                                    {
                                        progress.Record(row);
                                    }
                                }
                            }
                            finally
                            {
                                for (var i = 0; i < count; i++)
                                {
                                    api.Close(handles[i]);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    api.Close(cursor);
                }
                if (Dropped() || Stopped() && !lastWaitHitDeadline)
                {
                    return CheckReading<bool>.TimedOut();
                }
                if (lastWaitHitDeadline)
                {
                    // Every wait of this channel ended in ERROR_TIMEOUT until its time was up: what was read stands, the rest of it is not known.
                    GiveUp(scan, progress);
                    return CheckReading<bool>.Ok(true);
                }
                if (error == EventLogFlags.ErrorNoMoreItems)
                {
                    scan.Remaining[groupIndex] = quota;
                    if (lastWindow)
                    {
                        spare = quota;
                    }
                }
                else
                {
                    if (error == 0)
                    {
                        progress.QuotaReached(timestampMissing ? null : oldestScanned);
                    }
                    else
                    {
                        progress.Reason(Reason(error), boundaryUnknown: true);
                    }
                    scan.Remaining[groupIndex] = 0;
                }
            }
            scan.Finished = lastWindow || scan.Remaining.All(quota => quota == 0);
            return CheckReading<bool>.Ok(true);
        }
        finally
        {
            foreach (var context in renderers.Values)
            {
                api.Close(context);
            }
        }
    }

    private static void GiveUp(EventScan scan, EventReadProgress progress)
    {
        progress.Reason("deadlineExceeded", boundaryUnknown: true);
        scan.Finished = true;
    }

    private static bool NearDeadline(QueryDeadline deadline) => deadline.Remaining <= GiveUpMargin;

    // One wait of at most 250 ms that ends GiveUpMargin before the deadline (when there is that much left), so a quiet channel is given up before the
    // deadline and not at it.
    private static int WaitMilliseconds(QueryDeadline deadline)
    {
        var ms = deadline.RemainingMilliseconds();
        var margin = (int)GiveUpMargin.TotalMilliseconds;
        return Math.Min(250, ms > margin ? ms - margin : ms);
    }

    // Reserved groups take their fixed reads first. The other groups split what is left evenly, as before.
    internal static int[] Allocate(EventSelection selection, int budget)
    {
        var groups = selection.Groups.Length;
        var result = new int[groups];
        var shared = new List<int>();
        for (var i = 0; i < groups; i++)
        {
            if (selection.Reserved is { } reserved && reserved[i] > 0)
            {
                result[i] = Math.Max(0, Math.Min(reserved[i], budget));
                budget -= result[i];
            }
            else
            {
                shared.Add(i);
            }
        }
        for (var k = 0; k < shared.Count; k++)
        {
            result[shared[k]] = budget / shared.Count + (k < budget % shared.Count ? 1 : 0);
        }
        return result;
    }

    private delegate int OpenContext(string[] paths, out nint context);

    private string? ReadOldest(string channel, OpenContext getContext, QueryDeadline deadline, Func<bool> stopped,
        EventReadProgress progress, out DateTime? oldest, out int charged, out bool lastWaitHitDeadline)
    {
        oldest = null;
        charged = 0;
        lastWaitHitDeadline = false;
        var error = api.Query(channel, "*", EventLogFlags.QueryChannelPath | Forward, out var cursor);
        try
        {
            if (error != 0 || stopped())
            {
                return Reason(error);
            }
            Span<nint> handles = stackalloc nint[1];
            int count;
            do
            {
                error = api.Next(cursor, WaitMilliseconds(deadline), handles, out count);
            }
            while (error == EventLogFlags.ErrorTimeout && count == 0 && !stopped() && !NearDeadline(deadline)); // a quiet 250 ms is not the end of the time
            try
            {
                lastWaitHitDeadline = error == EventLogFlags.ErrorTimeout && count == 0;
                if (error != 0 || count != 1)
                {
                    return error == EventLogFlags.ErrorNoMoreItems ? "logEmpty" : Reason(error);
                }
                charged = count;
                progress.Charge(count);
                if (stopped())
                {
                    return "deadlineExceeded";
                }
                var cell = new EventCell[1];
                if (getContext(TimePath, out var context) == 0 && !stopped() && api.Render(context, handles[0], cell) == 0)
                {
                    oldest = Time(cell[0].Number);
                }
                return oldest is null ? "coverageUnknown" : null;
            }
            finally
            {
                if (count == 1)
                {
                    api.Close(handles[0]);
                }
            }
        }
        finally
        {
            api.Close(cursor);
        }
    }

    private ObservedEvent? ReadEvent(nint record, nint header, EventCell[] cells, EventDefinition[] group, EventWindow window,
        OpenContext getContext, TimelineCategory category, EventAliases aliases, Func<bool> stopped, EventScan scan,
        out DateTime? timestamp)
    {
        timestamp = null;
        var progress = scan.Progress;
        var error = api.Render(header, record, cells);
        if (stopped())
        {
            return null;
        }
        if (error != 0)
        {
            progress.Reason(Reason(error));
            return null;
        }
        var time = Time(cells[6].Number);
        timestamp = time is { } stamp && window.Contains(stamp) ? stamp : null;
        var definition = Array.Find(group, row => row.Provider == cells[0].Text && row.Channel == cells[1].Text && (ulong)row.Id == cells[2].Number);
        if (definition is null)
        {
            return null;
        }
        if (time is null || cells[5].Number is not { } number ||
            cells[3].Number is not (<= byte.MaxValue) || cells[4].Number is not (<= byte.MaxValue))
        {
            progress.Reason("invalidField");
            return null;
        }
        if (!window.Contains(time.Value))
        {
            return null;
        }
        var version = (byte)cells[3].Number!.Value;
        var payload = Array.Empty<EventCell>();
        if (definition.Supports(version) && definition.Paths.Length != 0)
        {
            error = getContext(definition.Paths, out var renderer);
            if (error == 0 && !stopped())
            {
                payload = new EventCell[definition.Paths.Length];
                error = api.Render(renderer, record, payload);
            }
            if (stopped())
            {
                return null;
            }
            if (error != 0)
            {
                progress.Reason(Reason(error));
            }
        }
        if (definition.Kind == "werReport" && (!definition.Supports(version) ||
            error == 0 && payload[0].Text is null))
        {
            progress.Reason(!definition.Supports(version) ? "schemaVersion" : "fieldMissing");
            if (error == 0 && definition.Supports(version))
            {
                return null;
            }
        }
        var renderIssue = error == 0 ? null : Reason(error);
        if (definition.Source == BootDurationEvents.Source)
        {
            return new(definition, number, version, (byte)cells[4].Number!.Value, time.Value, definition.Kind, [],
                BootFields: BootDurationEvents.Project(definition, version, payload, renderIssue));
        }
        if (definition.Source == DefenderEvents.Source)
        {
            return new(definition, number, version, (byte)cells[4].Number!.Value, time.Value, definition.Kind, [],
                DefenderFields: DefenderEvents.Project(definition, version, payload, renderIssue));
        }
        var projected = DiagnosticEventFields.Project(definition, version, payload, renderIssue, category, aliases);
        if (projected is not { } value)
        {
            return null;
        }
        string[]? nameKeys = null;
        if (scan.MatchScmNames && error == 0 && payload.Length > 0)
        {
            nameKeys = FailureNames.Project(definition.Id, payload, progress);
            if (value.Fields.TryGetValue("errorCode", out var code) && code.Status == ValueStatus.Error &&
                payload[1].Text is not null)
            {
                value.Fields["errorCode"] = Value.NotCollected<string>(definition.Source, "fieldMissing");
            }
        }
        return new(definition, number, version, (byte)cells[4].Number!.Value, time.Value, value.Kind, value.Fields, nameKeys);
    }

    internal static DateTime? Time(ulong? fileTime)
    {
        // FILETIME ticks are 100 ns since 1601-01-01.
        var maxFileTime = (ulong)DateTime.MaxValue.ToFileTimeUtc();
        return fileTime is { } ticks && ticks <= maxFileTime ? DateTime.FromFileTimeUtc((long)ticks) : null;
    }

    // The Windows event log refuses a filter with more than about 21 EventID comparisons ("the query is invalid").
    // Four or more ids in a row become one range, so a long run of ids stays far under that limit.
    internal const int MinRange = 4;

    internal static string IdTerms(IEnumerable<EventDefinition> rows)
    {
        var ids = rows.Select(row => row.Id).ToArray();
        var terms = new List<string>();
        for (var start = 0; start < ids.Length;)
        {
            var end = start;
            while (end + 1 < ids.Length && ids[end + 1] == ids[end] + 1)
            {
                end++;
            }
            if (end - start + 1 >= MinRange)
            {
                terms.Add(FormattableString.Invariant($"(EventID>={ids[start]} and EventID<={ids[end]})"));
            }
            else
            {
                terms.AddRange(ids[start..(end + 1)].Select(id => FormattableString.Invariant($"EventID={id}")));
            }
            start = end + 1;
        }
        return string.Join(" or ", terms);
    }

    internal static string BuildXPath(EventDefinition[] group, EventWindow window, TimelineCategory category)
    {
        var filters = group.GroupBy(rule => rule.Provider).Select(provider =>
            $"(Provider[@Name='{provider.Key}'] and ({IdTerms(provider)}))");
        var system = $"System[({string.Join(" or ", filters)}) and TimeCreated[@SystemTime >= '{TimelineFormat.Utc(window.StartUtc)}' and @SystemTime < '{TimelineFormat.Utc(window.EndUtc)}']]";
        if (group is [{ Kind: "werReport" }])
        {
            var names = DiagnosticEventFields.WerNames(category).Select(name => $"Data[@Name='EventName']='{name}'");
            return $"*[{system} and EventData[{string.Join(" or ", names)}]]";
        }
        return $"*[{system}]";
    }

    internal static string Reason(int error) => error switch
    {
        5 => "accessDenied",
        15007 => "channelMissing",
        15011 or 15012 => "sourceChanged",
        EventLogFlags.ErrorTimeout => "deadlineExceeded",
        InsufficientBuffer => "payloadTooLarge",
        _ => "readFailed",
    };

    internal static ValueStatus Status(string reason) => reason switch
    {
        "accessDenied" => ValueStatus.Denied,
        "apiUnavailable" or "channelMissing" or "schemaVersion" => ValueStatus.Unsupported,
        "sourceChanged" => ValueStatus.Gone,
        "deadlineExceeded" => ValueStatus.Timeout,
        "readFailed" or "invalidField" => ValueStatus.Error,
        _ => ValueStatus.NotCollected,
    };
}
