using PcMieru.Checks.Load;

namespace PcMieru.GpuTrial.Tests;

internal enum AnswerKind
{
    /// <summary>The value NVML gave, unchanged.</summary>
    Real,

    /// <summary>A number put in its place.</summary>
    Fixed,

    /// <summary>"No reading": the sample comes back failed.</summary>
    Missing,

    /// <summary>The read does not return until the trial lets it (far past its 500 ms deadline).</summary>
    Hang,
}

internal readonly record struct Answer(AnswerKind Kind, double Celsius = double.NaN)
{
    public static Answer Real => new(AnswerKind.Real);

    public static Answer Of(double celsius) => new(AnswerKind.Fixed, celsius);

    public static Answer Missing => new(AnswerKind.Missing);

    public static Answer Hang => new(AnswerKind.Hang);
}

/// <summary>
/// What the judged temperature is, decided at each read from what the run has done so far (DESIGN-D 9: the injection lives in this test assembly
/// and never in the product). The real NVML value is read at every call whatever the plan says, and logged beside the judged one.
/// </summary>
internal sealed class Injection
{
    private readonly Func<TrialProbe, Answer> _plan;

    private Injection(string name, Func<TrialProbe, Answer> plan)
    {
        Name = name;
        _plan = plan;
    }

    public string Name { get; }

    public Answer Decide(TrialProbe probe) => _plan(probe);

    public static Injection NoInjection { get; } = new("real", static _ => Answer.Real);

    public static Injection FixedValue(double celsius) => new($"fixed-{celsius:0}", _ => Answer.Of(celsius));

    public static Injection NoReading { get; } = new("no-reading", static _ => Answer.Missing);

    public static Injection HangPastDeadline { get; } = new("hang-past-deadline", static _ => Answer.Hang);

    /// <summary>Real until the device exists (the start reading is a real one), then <paramref name="celsius"/>: the check right before the first dispatch.</summary>
    public static Injection FixedAfterDeviceCreated(double celsius) => new($"real-then-fixed-{celsius:0}-after-device", p => p.DeviceCreated ? Answer.Of(celsius) : Answer.Real);

    /// <summary>Real until <paramref name="batches"/> dispatches have returned, then no reading at every read.</summary>
    public static Injection MissingAfterBatches(int batches) => new($"real-then-no-reading-after-{batches}-batches", p => p.BatchesCompleted >= batches ? Answer.Missing : Answer.Real);

    /// <summary>Real until <paramref name="batches"/> dispatches have returned, then 82 for <paramref name="holdReads"/> reads, then 83 for every read after.</summary>
    public static Injection StepAfterBatches(int batches, int holdReads)
    {
        var stepReads = -1; // -1 until the step starts, then the count of reads since
        var gate = new Lock();
        return new Injection($"real-then-82-then-83-after-{batches}-batches", p =>
        {
            lock (gate)
            {
                if (stepReads < 0 && p.BatchesCompleted < batches)
                {
                    return Answer.Real;
                }

                stepReads++;
                return Answer.Of(stepReads < holdReads ? 82 : 83);
            }
        });
    }
}

/// <summary>One read of the temperature source, as the product's reader saw it and as NVML really was.</summary>
internal sealed record ReadRecord(int Index, double EntryMs, double ReturnMs, double RealC, int RealCode, double JudgedC, string State, int Batches);

/// <summary>The judged value now, for the per-second log.</summary>
internal sealed record JudgedValue(double Celsius, string State);

/// <summary>What the trial watches of a run from inside the seams: the phase, the dispatch entries, the reads, the device. Written by the run's threads, read by the log and the asserts.</summary>
internal sealed class TrialProbe
{
    private readonly Lock _gate = new();
    private readonly List<double> _entries = [];
    private readonly List<ReadRecord> _reads = [];
    private string _phase = "idle_before";
    private JudgedValue _judged = new(double.NaN, "none");
    private int _batches;
    private int _readBacksOk;
    private bool _deviceCreated;

    public ManualResetEventSlim HangRelease { get; } = new(false);

    public string Phase
    {
        get { lock (_gate) { return _phase; } }
        set { lock (_gate) { _phase = value; } }
    }

    public JudgedValue LastJudged
    {
        get { lock (_gate) { return _judged; } }
    }

    public int BatchesCompleted
    {
        get { lock (_gate) { return _batches; } }
    }

    public int ReadBacksOk
    {
        get { lock (_gate) { return _readBacksOk; } }
    }

    public bool DeviceCreated
    {
        get { lock (_gate) { return _deviceCreated; } }
        set { lock (_gate) { _deviceCreated = value; } }
    }

    public string? DeviceLuid { get; set; }

    public void DispatchEntered(double ms)
    {
        lock (_gate)
        {
            _entries.Add(ms);
        }
    }

    public void DispatchReturned()
    {
        lock (_gate)
        {
            _batches++;
        }
    }

    public void ReadBackReturned(bool ok)
    {
        if (ok)
        {
            lock (_gate)
            {
                _readBacksOk++;
            }
        }
    }

    public void Judged(ReadRecord record)
    {
        lock (_gate)
        {
            _reads.Add(record);
            _judged = new JudgedValue(record.JudgedC, record.State);
        }
    }

    public IReadOnlyList<double> Entries()
    {
        lock (_gate)
        {
            return [.. _entries];
        }
    }

    public IReadOnlyList<ReadRecord> Reads()
    {
        lock (_gate)
        {
            return [.. _reads];
        }
    }

    /// <summary>Dispatch calls that began more than <paramref name="graceMs"/> after <paramref name="stopMs"/>: the permits given after the stop.</summary>
    public int EntriesAfter(double stopMs, double graceMs) => Entries().Count(t => t > stopMs + graceMs);
}

/// <summary>The decorator over the real temperature source of the product (the one <see cref="RealGpuSession"/> opens). Every call reads NVML first.</summary>
internal sealed class InjectedTemperatureSource(IGpuTemperatureSource real, Injection injection, TrialProbe probe, EventLog log) : IGpuTemperatureSource
{
    private static readonly TimeSpan HangCap = TimeSpan.FromSeconds(60);

    private int _reads;

    public GpuTemperatureSample Read()
    {
        var index = Interlocked.Increment(ref _reads) - 1;
        var entry = Mono.Ms;
        var truth = real.Read();
        var answer = injection.Decide(probe);
        GpuTemperatureSample judged;
        string state;
        switch (answer.Kind)
        {
            case AnswerKind.Fixed:
                judged = GpuTemperatureSample.Of(answer.Celsius);
                state = "fixed";
                break;
            case AnswerKind.Missing:
                judged = GpuTemperatureSample.Failed(-1);
                state = "missing";
                break;
            case AnswerKind.Hang:
                log.Write("temp_read_hang", ("index", index), ("real_c", truth.Celsius));
                probe.HangRelease.Wait(HangCap);
                judged = truth; // a late answer: the reader has given up on this read long ago
                state = "hang_released";
                break;
            default:
                judged = truth;
                state = "real";
                break;
        }

        var record = new ReadRecord(index, entry, Mono.Ms, truth.Celsius, truth.Code, judged.Celsius, state, probe.BatchesCompleted);
        probe.Judged(record);
        log.Write(
            "temp_read",
            ("index", record.Index),
            ("entry_ms", record.EntryMs),
            ("return_ms", record.ReturnMs),
            ("real_c", record.RealC),
            ("real_code", record.RealCode),
            ("judged_c", record.JudgedC),
            ("state", record.State),
            ("batches", record.Batches));
        return judged;
    }
}

/// <summary>The product's real session with the temperature source decorated and the compute watched. Nothing else is changed: the match, the device and the calls are the product's.</summary>
internal sealed class TrialSession(IGpuSession inner, Injection injection, TrialProbe probe, EventLog log) : IGpuSession
{
    public IGpuTemperatureSource? OpenTemperature(GpuLoadTarget target)
    {
        var real = inner.OpenTemperature(target);
        log.Write("open_temperature", ("available", real is not null), ("injection", injection.Name));
        return real is null ? null : new InjectedTemperatureSource(real, injection, probe, log);
    }

    public GpuTargetResult Verify(GpuLoadTarget target)
    {
        var result = inner.Verify(target);
        log.Write("verify", ("ok", result.Ok), ("detail", result.Detail));
        return result;
    }

    public GpuComputeCreation CreateCompute(GpuLoadTarget target, int groups, ComLedger ledger)
    {
        var created = inner.CreateCompute(target, groups, ledger);
        log.Write("device_created", ("ok", created.Compute is not null), ("refusal", created.Refusal?.ToString()), ("detail", created.Detail));
        probe.DeviceCreated = true;
        if (created.Compute is not { } compute)
        {
            return created;
        }

        probe.DeviceLuid = compute.Identity.Luid.Text;
        log.Write("device_identity", ("luid", compute.Identity.Luid.Text), ("software", compute.Identity.IsSoftware), ("name", compute.Identity.Name));
        return created with { Compute = new ProbedCompute(compute, probe, log) };
    }
}

/// <summary>The product's compute, watched: when each dispatch is entered (a permit has been given just before), what returned, and when the device is given back.</summary>
internal sealed class ProbedCompute(IGpuCompute inner, TrialProbe probe, EventLog log) : IGpuCompute
{
    public int Elements => inner.Elements;

    public GpuDeviceIdentity Identity => inner.Identity;

    public GpuCallResult Dispatch(uint seed, uint iters, TimeSpan deadline)
    {
        probe.DispatchEntered(Mono.Ms);
        var result = inner.Dispatch(seed, iters, deadline);
        if (result.Ok)
        {
            probe.DispatchReturned();
        }
        else
        {
            log.Write("dispatch_failed", ("result", result.ToString()));
        }

        return result;
    }

    public GpuCallResult ReadBack(int count, TimeSpan deadline, out uint[] values)
    {
        var result = inner.ReadBack(count, deadline, out values);
        probe.ReadBackReturned(result.Ok);
        log.Write("answer_check", ("ok", result.Ok), ("values", count), ("batches", probe.BatchesCompleted));
        return result;
    }

    public void Dispose()
    {
        inner.Dispose();
        log.Write("compute_disposed", ("batches", probe.BatchesCompleted));
    }
}
