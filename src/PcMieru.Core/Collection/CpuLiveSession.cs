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
    private PdhQuery? _query;
    private PdhArrayReader? _reader;
    private int? _nominalMhz;
    private nint _frequency;
    private nint _performance;
    private nint _energy;
    private uint _clockAddStatus;
    private uint _energyAddStatus;
    private long _previousFileTime;
    private Dictionary<string, PdhValue> _previousFrequencies = [];
    private bool _disposed;

    /// <summary>One PDH point on the caller's worker thread.</summary>
    public CpuLiveSample Sample(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_query is null)
            {
                Open();
            }

            long fileTime = 0;
            var status = _query!.IsOpen ? _query.Collect(out fileTime) : _query.OpenStatus;
            cancellationToken.ThrowIfCancellationRequested();
            var utc = fileTime > 0 ? DateTimeOffset.FromFileTime(fileTime).ToUniversalTime() : DateTimeOffset.UtcNow;
            var intervalMs = status == Pdh.Success ? IntervalMs(_previousFileTime, fileTime) : 0;
            var noBaseline = _previousFileTime <= 0 || (status == Pdh.Success && intervalMs == 0);
            uint frequencyStatus = Pdh.Success;
            uint performanceStatus = Pdh.Success;
            var frequencies = status == Pdh.Success ? ReadRows(_frequency, out frequencyStatus) : [];
            cancellationToken.ThrowIfCancellationRequested();
            var performance = status == Pdh.Success ? ReadRows(_performance, out performanceStatus) : [];
            cancellationToken.ThrowIfCancellationRequested();
            var state = ClockReadingState(_query.IsOpen ? _clockAddStatus : Pdh.Success,
                status, frequencyStatus, performanceStatus, noBaseline);
            var instances = CpuLiveRules.InstanceClocks(_nominalMhz, _previousFrequencies, frequencies,
                performance, state, utc, intervalMs);
            _previousFileTime = status == Pdh.Success ? fileTime : 0;
            _previousFrequencies = frequencies;

            var power = ReadPower(status, intervalMs, noBaseline);
            return new CpuLiveSample([], new("cpu:logical", utc, intervalMs, CpuLiveRules.LogicalClockState(state)),
                new("cpu:packages", utc, intervalMs, power), [],
                new("acpi:zones", utc, 0, Value.NotCollected<double>(CpuThermalZones.Source)))
            {
                InstanceClocks = instances,
            };
        }
    }

    internal static Value<double> ClockReadingState(
        uint addStatus, uint collectStatus, uint frequencyStatus, uint performanceStatus, bool noBaseline)
    {
        const string source = CpuLiveRules.ClockSource;
        if (addStatus != Pdh.Success)
        {
            return CounterUnavailable(addStatus, source);
        }

        if (collectStatus != Pdh.Success)
        {
            return PdhFailure(collectStatus, source, noBaseline);
        }

        if (frequencyStatus != Pdh.Success)
        {
            return PdhFailure(frequencyStatus, source, noBaseline);
        }

        if (performanceStatus != Pdh.Success)
        {
            return PdhFailure(performanceStatus, source, noBaseline);
        }

        return noBaseline ? Value.NotCollected<double>(source, "baseline") : Value.Ok(0.0, source);
    }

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

    private void Open()
    {
        _nominalMhz = CpuLiveRules.ReadNominalMhz();
        _query = new PdhQuery();
        if (_query.IsOpen)
        {
            _reader = new PdhArrayReader();
            _frequency = _query.Add(@"\Processor Information(*)\Processor Frequency", out var frequencyStatus);
            _performance = _query.Add(@"\Processor Information(*)\% Processor Performance", out var performanceStatus);
            frequencyStatus = _frequency == 0 ? frequencyStatus : Pdh.Success;
            performanceStatus = _performance == 0 ? performanceStatus : Pdh.Success;
            _clockAddStatus = IsDenied(performanceStatus) || frequencyStatus == Pdh.Success ? performanceStatus : frequencyStatus;
            _energy = _query.Add(@"\Energy Meter(*)\Power", out _energyAddStatus);
        }
    }

    private Dictionary<string, PdhValue> ReadRows(nint counter, out uint status)
    {
        var rows = new List<PdhValue>();
        status = Pdh.NoInstance;
        if (counter == 0 || _reader is null)
        {
            return [];
        }

        _reader.Read(counter);
        status = _reader.Status;
        for (var i = 0; i < _reader.Count; i++)
        {
            if (PdhArray.TryGetItem(_reader.Bytes, _reader.BaseAddress, i, _reader.Count, out var name, out var value, out var cstatus))
            {
                rows.Add(new PdhValue(name.ToString(), value, cstatus));
            }
        }

        return CpuLiveRules.UniqueValues(rows);
    }

    private Value<double> ReadPower(uint queryStatus, double intervalMs, bool noBaseline)
    {
        if (_energy == 0 || _reader is null)
        {
            return _query!.IsOpen
                ? CounterUnavailable(_energyAddStatus, CpuLiveRules.PowerSource)
                : PdhFailure(queryStatus, CpuLiveRules.PowerSource, noBaseline);
        }

        if (queryStatus != Pdh.Success)
        {
            return PdhFailure(queryStatus, CpuLiveRules.PowerSource, noBaseline);
        }

        if (!_reader.Read(_energy))
        {
            return PdhFailure(_reader.Status, CpuLiveRules.PowerSource, noBaseline);
        }

        return CpuLiveRules.PackagePower(PdhReadRule.PackagePower(_reader.Bytes, _reader.BaseAddress, _reader.Count), intervalMs);
    }

    private static bool IsDenied(uint status) => status is 5 or 0x80070005 or 0xC0000BDB;

    private static Value<double> CounterUnavailable(uint status, string source) =>
        IsDenied(status) ? PdhFailure(status, source, false)
        : Value.Unsupported<double>(source, status == Pdh.NoInstance ? "instanceMissing" : "counterMissing");

    // https://learn.microsoft.com/en-us/windows/win32/perfctrs/pdh-error-codes
    private static Value<double> PdhFailure(uint status, string source, bool noBaseline) => status switch
    {
        _ when IsDenied(status) => Value.Denied<double>(source, $"PDH 0x{status:X8}"),
        0xC0000BFE or 1460 or 0x800705B4 => Value.Missing<double>(ValueStatus.Timeout, source, $"PDH 0x{status:X8}"),
        Pdh.NoInstance => Value.Unsupported<double>(source, "instanceMissing"),
        0xC0000BB8 or 0xC0000BB9 => Value.Unsupported<double>(source, "counterMissing"),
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
            _previousFrequencies.Clear();
        }
    }
}
