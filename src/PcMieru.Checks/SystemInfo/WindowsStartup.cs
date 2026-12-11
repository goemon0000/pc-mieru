using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

public interface IReadOnlyWindowsStartup
{
    Task<WindowsStartup?> ReadAsync(StartupQuery query, CancellationToken cancellationToken);
}

public sealed record StartupQuery(DateTime TakenAtUtc, int Limit, string Category);
public sealed record StartupFields(string? Location = null, string? Scope = null, Value<string>? State = null,
    Value<bool>? Enabled = null, Value<string>? LastRunTimeUtc = null, Value<string>? NextRunTimeUtc = null,
    Value<int>? LastTaskResult = null);
public sealed record StartupEntry(string Ref, string Kind, StartupFields Fields);
public sealed record StartupCoverage(string Source, Value<int> Read, bool Complete, string[] Reasons, int? PartialCount);
public sealed record WindowsStartup(string TakenAtUtc, Value<StartupEntry[]> Entries, StartupCoverage[] Coverage,
    bool Truncated, TimelineWarning[] Warnings)
{
    public string Format => "pcm-win-startup/1";
    public bool Redacted => true;
}

internal sealed record StartupLocation(string Source, string Kind, string Scope, int? RegistryBits)
{
    public static readonly StartupLocation[] All =
    [
        new("runHkcu", "run", "user", 64), new("runOnceHkcu", "runOnce", "user", 64),
        new("runHklm64", "run", "machine", 64), new("runOnceHklm64", "runOnce", "machine", 64),
        new("runHklm32", "run", "machine", 32), new("runOnceHklm32", "runOnce", "machine", 32),
        new("startupFolderUser", "startupFolder", "user", null),
        new("startupFolderCommon", "startupFolder", "machine", null),
    ];
}

internal interface IWindowsStartupSource
{
    void ReadNames(StartupLocation location, int limit, StartupScan scan, Action check);
    IStartupTaskFolder OpenTasks(Action check);
}

internal interface IStartupTaskItems<out T> : IDisposable where T : IDisposable
{
    int Count { get; }
    T Item(int index);
}

internal interface IStartupTaskFolder : IDisposable
{
    string Path { get; }
    IStartupTaskItems<IStartupTask> GetTasks();
    IStartupTaskItems<IStartupTaskFolder> GetFolders();
}

internal interface IStartupTask : IDisposable
{
    string Name { get; }
    int State { get; }
    bool Enabled { get; }
    DateTime LastRunTime { get; }
    DateTime NextRunTime { get; }
    int LastTaskResult { get; }
}

internal sealed class StartupReadException(string reason) : Exception
{
    public string Reason => reason;
}

// Only completed projections cross the deadline boundary. Names are temporary sort keys on this call.
internal sealed class StartupScan(string source)
{
    private readonly Lock _gate = new();
    private List<(string Folder, string Name, string Kind, StartupFields Fields)>? _rows = [];
    private readonly List<string> _issues = [];
    public int Scanned { get; set; }

    public void Add(string folder, string name, string kind, StartupFields fields)
    {
        lock (_gate)
        {
            _rows?.Add((folder, name, kind, fields));
        }
    }

    public void Fail(string reason)
    {
        lock (_gate)
        {
            if (_rows is not null && !_issues.Contains(reason, StringComparer.Ordinal))
            {
                _issues.Add(reason);
            }
        }
    }

    public (StartupCoverage Coverage, StartupEntry[] Entries) Seal(string? failure, int offset)
    {
        lock (_gate)
        {
            if (failure is not null && !_issues.Contains(failure, StringComparer.Ordinal))
            {
                _issues.Insert(0, failure);
            }
            var rows = _rows!.OrderBy(row => row.Folder, StringComparer.Ordinal)
                .ThenBy(row => row.Name, StringComparer.Ordinal)
                .Select((row, index) => new StartupEntry(FormattableString.Invariant($"s{offset + index + 1}"), row.Kind, row.Fields))
                .ToArray();
            _rows = null;
            var issue = _issues.FirstOrDefault(reason => reason != "scanLimit") ?? _issues.FirstOrDefault();
            var read = issue is null ? Value.Ok(rows.Length, source) : StartupReader.Missing<int>(source, issue);
            return (new(source, read, issue is null, [.. _issues], issue is not null && rows.Length > 0 ? rows.Length : null), rows);
        }
    }
}

internal sealed class StartupReader(IWindowsStartupSource source, DiagnosticLane lane, TimeProvider time) : IReadOnlyWindowsStartup
{
    public static StartupReader Local { get; } = new(new SystemStartupDiagnostics(), QueryLanes.Diagnostics, TimeProvider.System);
    internal const string Tasks = "taskScheduler";
    private const int StartupLimit = 256;

    public Task<WindowsStartup?> ReadAsync(StartupQuery query, CancellationToken cancellationToken) =>
        lane.RunAsync(() => Read(query, cancellationToken));

    private async Task<WindowsStartup> Read(StartupQuery query, CancellationToken ct)
    {
        var deadline = QueryDeadline.After(time, TimeSpan.FromSeconds(8));
        var tasks = query.Category == "tasks";
        string[] sources = tasks ? [Tasks] : StartupLocation.All.Select(location => location.Source).ToArray();
        var entries = new List<StartupEntry>();
        var coverage = new List<StartupCoverage>(sources.Length);
        var remainingRows = StartupLimit;
        var stalled = false;
        for (var i = 0; i < sources.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var scan = new StartupScan(sources[i]);
            string? issue;
            if (stalled || deadline.IsExpired)
            {
                issue = "sourceNotReached";
            }
            else if (!tasks && remainingRows == 0)
            {
                issue = "scanLimit";
            }
            else
            {
                var location = tasks ? null : StartupLocation.All[i];
                var limit = Math.Min(128, remainingRows);
                var allotted = QueryDeadline.After(time, deadline.Remaining / (sources.Length - i));
                var read = await lane.Worker.RunAsync(job =>
                {
                    void Check()
                    {
                        ct.ThrowIfCancellationRequested();
                        if (job.IsAbandoned || deadline.IsExpired || allotted.IsExpired)
                        {
                            throw new StartupReadException("deadlineExceeded");
                        }
                    }

                    try
                    {
                        Check();
                        if (location is null)
                        {
                            new StartupTaskWalker(source, scan, time.LocalTimeZone, Check).Read();
                        }
                        else
                        {
                            source.ReadNames(location, limit, scan, Check);
                        }
                        Check();
                    }
                    catch (Exception ex) when (Issue(ex) is not null)
                    {
                        scan.Fail(Issue(ex)!);
                    }
                    return CheckReading<int>.Ok(scan.Scanned);
                }, allotted, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                stalled = lane.Worker.Held != 0;
                issue = read.Reason == CheckReason.Timeout ? "deadlineExceeded" : read.HasValue ? null : "readFailed";
                if (!stalled && !tasks)
                {
                    remainingRows -= scan.Scanned;
                }
            }
            var result = scan.Seal(issue, entries.Count);
            entries.AddRange(result.Entries);
            coverage.Add(result.Coverage);
        }

        var codes = coverage.SelectMany(item => item.Reasons).Distinct(StringComparer.Ordinal).ToList();
        var resultLimit = entries.Count > query.Limit;
        if (resultLimit)
        {
            codes.Add("resultLimit");
        }
        var aggregate = tasks ? Tasks : "windowsStartup";
        var value = entries.Count > 0 || codes.Count == 0 ? Value.Ok(entries.Take(query.Limit).ToArray(), aggregate)
            : codes.Count == 1 ? Missing<StartupEntry[]>(aggregate, codes[0])
            : Value.NotCollected<StartupEntry[]>(aggregate, "incompleteSources");
        return new(TimelineFormat.Utc(query.TakenAtUtc), value, [.. coverage],
            resultLimit || codes.Contains("scanLimit"), codes.Select(Warning).ToArray());
    }

    public static string? Issue(Exception error) => error switch
    {
        StartupReadException read => read.Reason,
        UnauthorizedAccessException or System.Security.SecurityException => "accessDenied",
        FileNotFoundException or DirectoryNotFoundException => "sourceChanged",
        System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80070005) } => "accessDenied",
        System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80070002) or unchecked((int)0x80070003) } => "sourceChanged",
        System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80040154) } => "apiUnavailable",
        System.Runtime.InteropServices.COMException or IOException => "readFailed",
        _ => null,
    };

    public static Value<T> Missing<T>(string source, string reason) => Value.Missing<T>(reason switch
    {
        "accessDenied" => ValueStatus.Denied,
        "apiUnavailable" or "nonLocalSource" => ValueStatus.Unsupported,
        "sourceChanged" => ValueStatus.Gone,
        "deadlineExceeded" => ValueStatus.Timeout,
        "readFailed" or "invalidField" => ValueStatus.Error,
        _ => ValueStatus.NotCollected,
    }, source, reason);

    private static TimelineWarning Warning(string code) => new(code, code switch
    {
        "accessDenied" => "Windows denied access to a startup location, task folder or task field.",
        "apiUnavailable" => "The startup source is unavailable.",
        "nonLocalSource" => "The startup folder could not be verified as local.",
        "sourceChanged" => "A startup location or task changed during the read.",
        "deadlineExceeded" => "A startup source exceeded its allotted read time.",
        "sourceNotReached" => "The allotted read time or reader was unavailable for this source.",
        "scanLimit" => "The startup scan limit was reached.",
        "resultLimit" => "The result limit was reached.",
        _ => "A startup source could not complete a read.",
    });
}
