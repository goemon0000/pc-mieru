namespace PcMieru.Core.Collection;

public interface ICpuLiveSession : IDisposable
{
    CpuLiveSample Sample(CancellationToken cancellationToken = default);
}

/// <summary>
/// A separate, on-demand CPU detail subscription. Sample immediately and then every two seconds.
/// Dispose at the end of the subscription or on suspension and use a fresh session to resume.
/// </summary>
public sealed class CpuLiveSession : ICpuLiveSession
{
    public static TimeSpan Period { get; } = TimeSpan.FromSeconds(2);
    private readonly object _gate = new();
    private readonly Func<ITimedPdhQuery> _openQuery;
    private readonly PdhArrayReader.ReadArray? _readArray;
    private ITimedPdhQuery? _query;
    private PdhArrayReader? _reader;
    private nint _performance;
    private nint _energy;
    private uint _clockAddStatus;
    private uint _energyAddStatus;
    private long _previousFileTime;
    private bool _disposed;
    private const int MaxInstanceNames = 1024;
    // Buffers for the rows of one sample, kept for the life of the session (used only under _gate).
    private readonly List<PdhValue> _rows = [];
    private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PdhValue> _unique = new(StringComparer.OrdinalIgnoreCase);
    // Instance name -> the target text built from it.
    private readonly Dictionary<string, string> _targets = new(StringComparer.OrdinalIgnoreCase);

    public CpuLiveSession() : this(static () => new PdhQuery()) { }

    internal CpuLiveSession(Func<ITimedPdhQuery> openQuery, PdhArrayReader.ReadArray? readArray = null)
    {
        _openQuery = openQuery;
        _readArray = readArray;
    }

    /// <summary>One PDH point on the caller's worker thread.</summary>
    public CpuLiveSample Sample(CancellationToken cancellationToken = default) => Sample(cancellationToken, null);

    internal CpuLiveSample Sample(CancellationToken cancellationToken, CpuLiveRead? read)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_query is null)
            {
                Open(cancellationToken, read);
            }

            cancellationToken.ThrowIfCancellationRequested();
            long fileTime = 0;
            uint status;
            if (_query!.IsOpen)
            {
                using var operation = CpuLiveRead.Begin(read, cancellationToken);
                status = _query.Collect(out fileTime);
            }
            else
            {
                status = _query.OpenStatus;
            }

            var previousFileTime = _previousFileTime;
            // A successful collect advances PDH's baseline even if its arrays are never read.
            if (status == Pdh.Success)
            {
                _previousFileTime = fileTime;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var utc = PdhTimeToUtc(fileTime, TimeZoneInfo.Local, DateTimeOffset.UtcNow);
            var intervalMs = status == Pdh.Success ? IntervalMs(previousFileTime, fileTime) : 0;
            var noBaseline = previousFileTime <= 0 || (status == Pdh.Success && intervalMs == 0);
            uint performanceStatus = Pdh.Success;
            var performance = status == Pdh.Success && _performance != 0
                ? ReadRows(_performance, cancellationToken, read, out performanceStatus) : NoRows();
            cancellationToken.ThrowIfCancellationRequested();
            var state = ClockReadingState(_query.IsOpen ? _clockAddStatus : Pdh.Success,
                status, performanceStatus, noBaseline);
            // The rows are the session's buffers, rewritten by the next sample: the sample gets its own records here.
            var instances = CpuLiveRules.InstanceClocks(performance, state, utc, intervalMs, _targets);
            if (status != Pdh.Success)
            {
                _previousFileTime = 0;
            }

            var power = ReadPower(status, intervalMs, noBaseline, cancellationToken, read);
            cancellationToken.ThrowIfCancellationRequested();
            return new CpuLiveSample([], new("cpu:logical", utc, intervalMs, CpuLiveRules.LogicalClockState(state)),
                new("cpu:packages", utc, intervalMs, power), [],
                new("acpi:zones", utc, 0, Value.NotCollected<double>(CpuThermalZones.Source)))
            {
                InstanceClocks = instances,
            };
        }
    }

    internal static Value<double> ClockReadingState(
        uint addStatus, uint collectStatus, uint performanceStatus, bool noBaseline)
    {
        const string source = CpuLiveRules.ClockSource;
        if (addStatus != Pdh.Success)
        {
            return PdhFailure(addStatus, source, false);
        }

        if (collectStatus != Pdh.Success)
        {
            return PdhFailure(collectStatus, source, noBaseline);
        }

        if (performanceStatus != Pdh.Success)
        {
            return PdhFailure(performanceStatus, source, noBaseline);
        }

        return noBaseline ? Value.NotCollected<double>(source, "baseline") : Value.Ok(0.0, source);
    }

    /// <summary>
    /// PdhCollectQueryDataWithTime reports a FILETIME in the machine's local time, not in UTC (measured on a UTC+9
    /// machine: +9 h from UtcNow; the docs only say "FILETIME"). Reading it as a UTC FILETIME put the sample 9 h
    /// in the future. The sample was just taken, so the zone's offset at <paramref name="now"/> is the one that
    /// applies (this also avoids the ambiguous hour when clocks go back). Across a daylight-saving switch the
    /// local value jumps, so <see cref="IntervalMs"/> is affected: +1 h is above its upper limit and -1 h is
    /// not after the previous value; both give no interval, i.e. one sample without a baseline.
    /// </summary>
    internal static DateTimeOffset PdhTimeToUtc(long fileTime, TimeZoneInfo zone, DateTimeOffset now)
    {
        if (fileTime <= 0 || fileTime > DateTime.MaxValue.ToFileTimeUtc())
        {
            return now.ToUniversalTime();
        }

        var ticks = fileTime + FileTimeEpochTicks - zone.GetUtcOffset(now).Ticks;
        return ticks >= 0 && ticks <= DateTime.MaxValue.Ticks
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : now.ToUniversalTime();
    }

    private static readonly long FileTimeEpochTicks = DateTime.FromFileTimeUtc(0).Ticks;

    internal static double IntervalMs(long previousFileTime, long fileTime)
    {
        // Also discard long gaps when a suspend or resume notification could not be delivered.
        if (previousFileTime <= 0 || fileTime <= previousFileTime)
        {
            return 0;
        }

        var elapsed = (fileTime - previousFileTime) / (double)TimeSpan.TicksPerMillisecond;
        return elapsed <= Period.TotalMilliseconds * 2 ? elapsed : 0;
    }

    private void Open(CancellationToken cancellationToken, CpuLiveRead? read)
    {
        ITimedPdhQuery query;
        using (CpuLiveRead.Begin(read, cancellationToken))
        {
            query = _openQuery();
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (query.IsOpen)
            {
                using (CpuLiveRead.Begin(read, cancellationToken))
                {
                    _performance = query.Add(@"\Processor Information(*)\% Processor Performance", out _clockAddStatus);
                }

                using (CpuLiveRead.Begin(read, cancellationToken))
                {
                    _energy = query.Add(@"\Energy Meter(*)\Power", out _energyAddStatus);
                }

                cancellationToken.ThrowIfCancellationRequested();
                // One reader and its pinned buffer for the life of the session; Dispose lets go of it.
                _reader ??= new PdhArrayReader(_readArray);
            }

            _query = query;
        }
        finally
        {
            if (_query is null)
            {
                query.Dispose();
            }
        }
    }

    private Dictionary<string, PdhValue> NoRows()
    {
        _unique.Clear();
        return _unique;
    }

    /// <summary>
    /// The rows of one sample, in buffers the session keeps: they are valid until the next call and the caller
    /// must copy what it publishes. Instance names and their target texts are created once per instance.
    /// </summary>
    private Dictionary<string, PdhValue> ReadRows(nint counter, CancellationToken token, CpuLiveRead? read, out uint status)
    {
        _rows.Clear();
        status = Pdh.NoInstance;
        if (counter == 0 || _reader is null)
        {
            return NoRows();
        }

        _reader.Read(counter, token, read);
        status = _reader.Status;
        for (var i = 0; i < _reader.Count; i++)
        {
            if (PdhArray.TryGetItem(_reader.Bytes, _reader.BaseAddress, i, _reader.Count, out var name, out var value, out var cstatus))
            {
                _rows.Add(new PdhValue(InstanceName(name), value, cstatus));
            }
        }

        CpuLiveRules.UniqueValues(_rows, _counts, _unique);
        return _unique;
    }

    private string InstanceName(ReadOnlySpan<char> name)
    {
        var lookup = _targets.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(name, out var known, out _))
        {
            return known;
        }

        // Instances come and go with hot-plug; do not let a long session collect names without end.
        if (_targets.Count >= MaxInstanceNames)
        {
            _targets.Clear();
        }

        var text = name.ToString();
        _targets[text] = "pdh:processor:" + text;
        return text;
    }

    private Value<double> ReadPower(uint queryStatus, double intervalMs, bool noBaseline, CancellationToken token, CpuLiveRead? read)
    {
        if (_energy == 0 || _reader is null)
        {
            return _query!.IsOpen
                ? PdhFailure(_energyAddStatus, CpuLiveRules.PowerSource, false)
                : PdhFailure(queryStatus, CpuLiveRules.PowerSource, noBaseline);
        }

        if (queryStatus != Pdh.Success)
        {
            return PdhFailure(queryStatus, CpuLiveRules.PowerSource, noBaseline);
        }

        if (!_reader.Read(_energy, token, read))
        {
            return PdhFailure(_reader.Status, CpuLiveRules.PowerSource, noBaseline);
        }

        return CpuLiveRules.PackagePower(PdhReadRule.PackagePower(_reader.Bytes, _reader.BaseAddress, _reader.Count), intervalMs);
    }

    private static bool IsDenied(uint status) => status is 5 or 0x80070005 or 0xC0000BDB;

    // https://learn.microsoft.com/en-us/windows/win32/perfctrs/pdh-error-codes
    private static Value<double> PdhFailure(uint status, string source, bool noBaseline) => status switch
    {
        _ when IsDenied(status) => Value.Denied<double>(source, $"PDH 0x{status:X8}"),
        0xC0000BFE or 0x800007DB or 1460 or 0x800705B4 => Value.Missing<double>(ValueStatus.Timeout, source, $"PDH 0x{status:X8}"),
        Pdh.NoInstance => Value.Unsupported<double>(source, "instanceMissing"),
        0xC0000BB8 or 0xC0000BB9 or 0xC0000BDF => Value.Unsupported<double>(source, "counterMissing"),
        0x800007D5 or 0xC0000BBA or 0xC0000BC6 when noBaseline => Value.NotCollected<double>(source, "baseline"),
        _ => Value.Failed<double>(source, $"PDH 0x{status:X8}"),
    };

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _query?.Dispose();
            _query = null;
            _reader = null;
        }
    }
}
