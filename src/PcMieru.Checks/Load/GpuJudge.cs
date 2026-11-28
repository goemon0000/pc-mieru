namespace PcMieru.Checks.Load;

/// <summary>What a GPU run says as a result: the rows, the fixed notes, and how the run ended (DESIGN-D 4.2).</summary>
/// <param name="FailureCode">Set when the run is <see cref="CheckOutcome.Failed"/>: the code the procedure throws, <c>gpu_compute_failed</c>.</param>
internal sealed record GpuJudgement(IReadOnlyList<CheckItem> Items, IReadOnlyList<string> Notes, CheckOutcome Outcome, string? FailureCode, string? FailureDetail);

/// <summary>
/// The GPU check's rows and verdicts (DESIGN-D 4.2) from what <see cref="GpuLoadTest"/> measured. A pure function: no clock, no thread, no GPU.
/// <list type="bullet">
/// <item>Every gpu row is always written (the missing ones as a missing value with a reason, never 0).</item>
/// <item>The outcome: the time asked for passing, or a start that was refused, is <c>completed</c>. A stop (the user's, a temperature of 83 C, a lost
/// reading, a wrong value) is <c>stopped</c>. A device that could not be made, was lost, did not answer, or was not confirmed to have ended is
/// <c>failed</c> with <c>gpu_compute_failed</c>; what was found before is kept.</item>
/// <item>A run that ended before its time is partial: a row that would have been ok is unavailable then, and a finding that was made stays.</item>
/// <item>A wrong computed value is a verified finding, not a crash: <c>gpu.compute_errors</c> is <c>check</c> with the evidence
/// <c>compute_mismatch</c> and the run is <c>stopped</c>; <c>gpu.safety</c> says nothing about it (unavailable, partial).</item>
/// <item>No driver text, HRESULT, LUID or PCI address goes into the rows: only the fixed codes and the model name.</item>
/// </list>
/// </summary>
internal static class GpuJudge
{
    /// <summary>A peak temperature at or above this (and below the stop temperature) is a caution.</summary>
    public const double PeakCautionAtC = 80;

    public static GpuJudgement Judge(GpuLoadResult r, string? adapterName)
    {
        ArgumentNullException.ThrowIfNull(r);

        // A stop that came before the first dispatch beats whatever the start was doing at that moment (a read that was cut by the stop is no "missing reading").
        var stoppedBeforeStart = r.End == GpuRunEnd.UserStopped && !r.Started;
        var failed = r.Sealed || (!stoppedBeforeStart && (r.End == GpuRunEnd.DeviceFault || r.Refusal == GpuStartRefusal.DeviceCreateFailed));
        var stopped = !failed && (stoppedBeforeStart || (r.Refusal == GpuStartRefusal.None && (r.End != GpuRunEnd.Completed || r.Heat is not null)));

        // Values that rest on the whole run are partial when the run did not get to its end by its own time.
        var incomplete = stopped || (failed && r.Started);
        var items = new List<CheckItem>
        {
            Safety(r, stoppedBeforeStart),
            string.IsNullOrEmpty(adapterName)
                ? CheckItem.Create("gpu.adapter", null, ItemVerdict.Info, CheckSource.Dxgi, CheckReason.Unsupported)
                : CheckItem.Create("gpu.adapter", CheckValue.Text(adapterName), ItemVerdict.Info, CheckSource.Dxgi),
            Info("gpu.duration", r.Started ? r.RunSeconds : 0, CheckSource.Load, incomplete),
            Info("gpu.batches", r.Batches, CheckSource.Load, incomplete),
            Info("gpu.checked_values", r.CheckedValues, CheckSource.Load, incomplete),
            ComputeErrors(r, incomplete),
            Temperature("gpu.start_temperature", r.StartCelsius),
            PeakTemperature(r, incomplete, stoppedBeforeStart),
            Info("gpu.throughput", r.MeasuredWork > 0 && r.MeasuredSeconds > 0 ? r.MeasuredWork / r.MeasuredSeconds : null, CheckSource.Load, incomplete),
        };
        AddSteadiness(items, r, incomplete);

        IReadOnlyList<string> notes = r.Sealed ? [CheckNotes.GpuShutdownUnconfirmed] : [];
        var outcome = failed ? CheckOutcome.Failed : stopped ? CheckOutcome.Stopped : CheckOutcome.Completed;
        return new GpuJudgement(items, notes, outcome, failed ? CheckRunFailureCodes.GpuComputeFailed : null, failed ? FailureDetail(r) : null);
    }

    // Fixed words only: the HRESULT and the driver's text go to the trial log, not here (DESIGN-D 4.2).
    private static string FailureDetail(GpuLoadResult r) =>
        r.Sealed ? "shutdown-unconfirmed" : r.Refusal == GpuStartRefusal.DeviceCreateFailed ? "device-create-failed" : "device-fault";

    private static CheckItem Safety(GpuLoadResult r, bool stoppedBeforeStart)
    {
        const string id = "gpu.safety";

        // Not confirmed to have ended: the answer is the timeout, whatever stopped the run. Only a reading at or above the stop temperature outranks it.
        if (r.Sealed && !r.TimedOut && r.Heat is null && r.End != GpuRunEnd.ThermalStop)
        {
            return Stopped(id, false, ItemVerdict.Caution, CheckEvidenceCode.GpuDeviceTimeout);
        }

        if (stoppedBeforeStart)
        {
            return Unknown(id, CheckReason.Partial, null);
        }

        switch (r.Refusal)
        {
            case GpuStartRefusal.None:
                break;
            case GpuStartRefusal.Retired:
                return Unknown(id, CheckReason.Timeout, CheckEvidenceCode.GpuDeviceTimeout);
            case GpuStartRefusal.TargetRefused:
                return Unknown(id, r.TimedOut ? CheckReason.Timeout : r.Evidence == CheckEvidenceCode.GpuTargetMismatch ? CheckReason.Error : CheckReason.Unsupported, r.Evidence);
            case GpuStartRefusal.NoStartReading:
                return Unknown(id, r.TimedOut || r.AbandonedTemperatureReads > 0 ? CheckReason.Timeout : CheckReason.Error, CheckEvidenceCode.GpuTemperatureUnavailable);
            case GpuStartRefusal.TooHotBeforeDevice:
            case GpuStartRefusal.TooHotBeforeFirstDispatch:
                return CheckItem.Create(id, CheckValue.Bool(false), ItemVerdict.Caution, CheckSource.Load, evidence: CheckEvidence.OfCode(CheckEvidenceCode.GpuStartHot));
            case GpuStartRefusal.DeviceMismatch:
                return Unknown(id, CheckReason.Error, CheckEvidenceCode.GpuTargetMismatch);
            default: // DeviceCreateFailed: no dispatch was made. Only a device that was lost has a code; any other error says nothing about the card.
                return r.Evidence == CheckEvidenceCode.GpuDeviceLost
                    ? Stopped(id, false, ItemVerdict.Check, CheckEvidenceCode.GpuDeviceLost)
                    : Unknown(id, CheckReason.Error, null);
        }

        // The reading that was at or above the stop temperature is kept whichever end was decided first.
        if (r.Heat is not null || r.End == GpuRunEnd.ThermalStop)
        {
            return Stopped(id, false, ItemVerdict.Check, CheckEvidenceCode.GpuThermalStop);
        }

        return r.End switch
        {
            GpuRunEnd.Completed => CheckItem.Create(id, CheckValue.Bool(true), ItemVerdict.Ok, CheckSource.Load),
            GpuRunEnd.TemperatureUnavailable => Stopped(id, false, ItemVerdict.Caution, CheckEvidenceCode.GpuTemperatureUnavailable),
            GpuRunEnd.DeviceFault when r.Evidence == CheckEvidenceCode.GpuDeviceTimeout => Stopped(id, false, ItemVerdict.Caution, CheckEvidenceCode.GpuDeviceTimeout),
            GpuRunEnd.DeviceFault when r.Evidence == CheckEvidenceCode.GpuDeviceLost => Stopped(id, false, ItemVerdict.Check, CheckEvidenceCode.GpuDeviceLost),
            GpuRunEnd.DeviceFault => Unknown(id, CheckReason.Error, null), // a call failed with an error that is not a lost device: the run failed, no statement about the card
            _ => Unknown(id, CheckReason.Partial, null), // the user's stop or a wrong value with no anomaly of the card found, or a run whose end was not confirmed
        };
    }

    // A finding that came with the run cut short: kept, partial.
    private static CheckItem Stopped(string id, bool value, ItemVerdict verdict, CheckEvidenceCode code) =>
        CheckItem.Create(id, CheckValue.Bool(value), verdict, CheckSource.Load, CheckReason.Partial, evidence: CheckEvidence.OfCode(code));

    // No statement: a judged row with no value is unavailable, with the reason and (when there is one) the fixed code.
    private static CheckItem Unknown(string id, CheckReason reason, CheckEvidenceCode? code) =>
        CheckItem.Create(id, null, ItemVerdict.Unavailable, CheckSource.Load, reason, evidence: code is { } c ? CheckEvidence.OfCode(c) : null);

    private static CheckItem ComputeErrors(GpuLoadResult r, bool incomplete)
    {
        const string id = "gpu.compute_errors";
        if (r.Mismatches >= 1)
        {
            // A wrong value that was found stays a finding, whatever happened to the rest of the run.
            return CheckItem.Create(id, CheckValue.Int(r.Mismatches), ItemVerdict.Check, CheckSource.Load, incomplete ? CheckReason.Partial : null,
                evidence: CheckEvidence.OfCode(CheckEvidenceCode.ComputeMismatch));
        }

        if (r.CheckedValues <= 0)
        {
            return CheckItem.Create(id, null, ItemVerdict.Unavailable, CheckSource.Load, CheckReason.Partial);
        }

        return incomplete
            ? CheckItem.Create(id, CheckValue.Int(0), ItemVerdict.Unavailable, CheckSource.Load, CheckReason.Partial)
            : CheckItem.Create(id, CheckValue.Int(0), ItemVerdict.Ok, CheckSource.Load);
    }

    // The temperature the start decision used. An observation.
    private static CheckItem Temperature(string id, double? celsius) =>
        celsius is { } c
            ? CheckItem.Create(id, CheckValue.Int((long)Math.Round(c)), ItemVerdict.Info, CheckSource.Nvml)
            : CheckItem.Create(id, null, ItemVerdict.Info, CheckSource.Nvml, CheckReason.Partial);

    /// <summary>The highest reading while the load was on. A run refused before its first dispatch has none: its temperature is in gpu.start_temperature.</summary>
    private static CheckItem PeakTemperature(GpuLoadResult r, bool incomplete, bool stoppedBeforeStart)
    {
        const string id = "gpu.peak_temperature";
        if (stoppedBeforeStart || r.Refusal != GpuStartRefusal.None || r.PermittedDispatches == 0 || r.MaxCelsius is not { } max)
        {
            return CheckItem.Create(id, null, ItemVerdict.Unavailable, CheckSource.Nvml, CheckReason.Partial);
        }

        var verdict = r.Heat is not null || max >= GpuTemperaturePolicy.StopAtC ? ItemVerdict.Check
            : max >= PeakCautionAtC ? ItemVerdict.Caution
            : ItemVerdict.Ok;
        return Judged(id, CheckValue.Int((long)Math.Round(max)), verdict, CheckSource.Nvml, incomplete);
    }

    private static void AddSteadiness(List<CheckItem> items, GpuLoadResult r, bool incomplete)
    {
        if (Steadiness.Compute(r.Samples) is not { } s)
        {
            // Under 8 seconds of load (the first 2 are dropped, 6 are needed): too short to say anything. A run that never started has no reason to say so.
            items.Add(CheckItem.Create("gpu.steadiness", null, ItemVerdict.Unavailable, CheckSource.Load, CheckReason.Partial,
                evidence: r.Started ? CheckEvidence.OfCode(CheckEvidenceCode.TooShort) : null));
            items.Add(Info("gpu.variation", null, CheckSource.Load, incomplete));
            return;
        }

        var cv = Math.Abs(s.Cv * 100);
        items.Add(Judged("gpu.steadiness", CheckValue.Number(s.Score), Steadiness.Judge(s), CheckSource.Load, incomplete, new CheckEvidence { Cv = cv }));
        items.Add(Info("gpu.variation", cv, CheckSource.Load, incomplete));
    }

    // An observation. A value that is not there is "partial" (not enough was measured).
    private static CheckItem Info(string id, double? value, CheckSource source, bool partial) =>
        value is { } v
            ? CheckItem.Create(id, CheckValue.Number(v), ItemVerdict.Info, source, partial ? CheckReason.Partial : null)
            : CheckItem.Create(id, null, ItemVerdict.Info, source, CheckReason.Partial);

    private static CheckItem Info(string id, long value, CheckSource source, bool partial) =>
        CheckItem.Create(id, CheckValue.Int(value), ItemVerdict.Info, source, partial ? CheckReason.Partial : null);

    // A judged row with a value. Partial: kept, never ok.
    private static CheckItem Judged(string id, CheckValue value, ItemVerdict verdict, CheckSource source, bool partial, CheckEvidence? evidence = null) =>
        partial
            ? CheckItem.Create(id, value, verdict == ItemVerdict.Ok ? ItemVerdict.Unavailable : verdict, source, CheckReason.Partial, evidence: evidence)
            : CheckItem.Create(id, value, verdict, source, null, evidence: evidence);
}
