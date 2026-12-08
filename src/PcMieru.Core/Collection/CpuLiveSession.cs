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
    private CpuLiveProcessor[] _processors = [];
    private nint _frequency;
    private nint _performance;
    private nint _energy;
    private uint _clockAddStatus;
    private uint _energyAddStatus;
    private long _previousFileTime;
    private Dictionary<string, PdhValue> _previousFrequencies = [];
    private bool _disposed;

    /// <summary>One point. PDH and WMI are read on the caller's worker thread.</summary>
    public CpuLiveSample Sample(CancellationToken cancellationToken = default)
    {
        var (clocks, clockState, power) = ReadPdh(cancellationToken);
        var (thermalState, zones) = CpuThermalZones.Read(cancellationToken);
        return new CpuLiveSample(clocks, clockState, power, zones, thermalState);
    }

    private (IReadOnlyList<LogicalCpuClock>, CpuLiveValue, CpuLiveValue) ReadPdh(CancellationToken cancellationToken)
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
            var utc = fileTime > 0 ? DateTimeOffset.FromFileTime(fileTime).ToUniversalTime() : DateTimeOffset.UtcNow;
            var intervalMs = status == Pdh.Success ? IntervalMs(_previousFileTime, fileTime) : 0;
            var frequencyRows = ReadRows(_frequency, out var frequencyStatus);
            var performanceRows = ReadRows(_performance, out var performanceStatus);
            var names = CpuLiveRules.MapInstances(_processors, frequencyRows.Select(row => row.Name));
            var frequencies = CpuLiveRules.UniqueValues(frequencyRows);
            var performance = CpuLiveRules.UniqueValues(performanceRows);
            var clockState = status != Pdh.Success ? PdhFailure(status, CpuLiveRules.ClockSource)
                : _frequency == 0 || _performance == 0 ? PdhFailure(_clockAddStatus, CpuLiveRules.ClockSource)
                : intervalMs == 0 ? Value.NotCollected<double>(CpuLiveRules.ClockSource, "baseline")
                : frequencyStatus != Pdh.Success ? PdhFailure(frequencyStatus, CpuLiveRules.ClockSource)
                : IsDenied(performanceStatus) ? PdhFailure(performanceStatus, CpuLiveRules.ClockSource)
                : names.Count == 0 ? Value.Unsupported<double>(CpuLiveRules.ClockSource, "mapping")
                : Value.Ok((double)names.Count, CpuLiveRules.ClockSource);
            var clocks = _processors.Select(processor =>
            {
                var cpu = processor.Cpu;
                var instance = names.GetValueOrDefault(cpu);
                var measurement = clockState.IsOk
                    ? CpuLiveRules.Estimate(instance, processor.NominalMhz, _previousFrequencies, frequencies, performance, intervalMs)
                    : clockState;
                var target = FormattableString.Invariant($"cpu:{cpu.Group}:{cpu.Number}");
                return new LogicalCpuClock(cpu.Core, cpu.Group, cpu.Number, cpu.EfficiencyClass, instance,
                    new CpuLiveValue(target, utc, intervalMs, measurement, measurement.IsOk ? "estimated" : null));
            }).ToArray();
            _previousFileTime = status == Pdh.Success ? fileTime : 0;
            _previousFrequencies = frequencies;

            // A missing Energy Meter registration or package instance is known even at the first point.
            var power = ReadPower(status, intervalMs);
            return (clocks, new CpuLiveValue("cpu:logical", utc, intervalMs, clockState),
                new CpuLiveValue("cpu:packages", utc, intervalMs, power));
        }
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
        _processors = CpuLiveRules.ReadProcessors();
        _query = new PdhQuery();
        if (_query.IsOpen)
        {
            _reader = new PdhArrayReader();
            _frequency = _query.Add(@"\Processor Information(*)\Processor Frequency", out var frequencyStatus);
            _performance = _query.Add(@"\Processor Information(*)\% Processor Performance", out var performanceStatus);
            _clockAddStatus = _frequency == 0 ? frequencyStatus : performanceStatus;
            _energy = _query.Add(@"\Energy Meter(*)\Power", out _energyAddStatus);
        }
    }

    private List<PdhValue> ReadRows(nint counter, out uint status)
    {
        var rows = new List<PdhValue>();
        status = Pdh.NoInstance;
        if (counter == 0 || _reader is null)
        {
            return rows;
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

        return rows;
    }

    private Value<double> ReadPower(uint queryStatus, double intervalMs)
    {
        if (_energy == 0 || _reader is null)
        {
            return PdhFailure(_query!.IsOpen ? _energyAddStatus : queryStatus, CpuLiveRules.PowerSource);
        }

        if (queryStatus != Pdh.Success)
        {
            return PdhFailure(queryStatus, CpuLiveRules.PowerSource);
        }

        if (!_reader.Read(_energy))
        {
            return PdhFailure(_reader.Status, CpuLiveRules.PowerSource);
        }

        return CpuLiveRules.PackagePower(PdhReadRule.PackagePower(_reader.Bytes, _reader.BaseAddress, _reader.Count), intervalMs);
    }

    private static bool IsDenied(uint status) => status is 5 or 0x80070005 or 0xC0000BDB;

    private static Value<double> PdhFailure(uint status, string source) => status switch
    {
        _ when IsDenied(status) => Value.Denied<double>(source, $"PDH 0x{status:X8}"),
        Pdh.NoInstance => Value.Unsupported<double>(source, "instanceMissing"),
        0xC0000BB8 or 0xC0000BB9 => Value.Unsupported<double>(source, "counterMissing"),
        0x800007D3 or 0x800007D5 or 0xC0000BBA or 0xC0000BC6 => Value.NotCollected<double>(source, "invalidSample"),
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
            _processors = [];
            _previousFrequencies.Clear();
        }
    }
}
