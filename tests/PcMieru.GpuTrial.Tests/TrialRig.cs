using System.Globalization;
using System.Text;
using System.Text.Json;
using PcMieru.Checks;
using PcMieru.Checks.Load;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.GpuTrial.Tests;

/// <summary>What the "during the run" part of a case can do: look at the probe, and press Stop the way the Stop button does (it cancels the token the runner was given).</summary>
internal sealed class RunHandle(TrialProbe probe, EventLog log, CancellationTokenSource cts)
{
    public TrialProbe Probe => probe;

    public double? CancelMs { get; private set; }

    public void Cancel()
    {
        CancelMs = Mono.Ms;
        log.Write("stop_requested", ("by", "test cancel (the token the Stop button cancels)"), ("batches", probe.BatchesCompleted), ("answer_checks", probe.ReadBacksOk));
        cts.Cancel();
    }

    /// <summary>Waits until <paramref name="condition"/> holds, the run is over (<paramref name="runOver"/>), or the time is up. Returns whether the condition held.</summary>
    public static async Task<bool> WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var until = Mono.Ms + timeout.TotalMilliseconds;
        while (Mono.Ms < until)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(20).ConfigureAwait(false);
        }

        return condition();
    }
}

internal sealed record CooldownRecord(bool Below70, double WaitedSeconds, double StartC, double EndC, string Note);

/// <summary>
/// The GPU procedure of the product, run by the product's own <see cref="CheckRunner"/> from this assembly. <see cref="GpuCheckProcedure"/> keeps its
/// <see cref="GpuLoadResult"/> to itself and is sealed, so this one repeats its flow with the product's own parts (the resolver, the selection by the
/// request's adapter, <see cref="GpuLoadTest"/>, <see cref="GpuJudge"/>, the collector, the failure exception), swapping only the session for the
/// decorated one. The one simplification: the selection is called on the run's thread, without the 5 s bound thread (that bound is not under trial).
/// </summary>
internal sealed class TrialProcedure(TrialTarget target, Injection injection, TrialProbe probe, EventLog log) : ICheckProcedure
{
    public CheckKind Kind => CheckKind.Gpu;

    public GpuLoadResult? Load { get; private set; }

    public GpuJudgement? Judgement { get; private set; }

    /// <summary>When the load test returned to the procedure (the moment "the procedure returns" is measured at, before judging and saving).</summary>
    public double? ProcedureReturnMs { get; private set; }

    public double? LoadStartMs { get; private set; }

    public async Task ExecuteAsync(CheckContext context, CancellationToken ct)
    {
        var duration = context.Request.Duration ?? GpuCheckProcedure.DefaultDuration;
        context.Stage(CheckStage.Collecting);
        var result = await Task.Factory.StartNew(() => RunLoad(context, duration, ct), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
        ProcedureReturnMs = Mono.Ms;
        log.Write("procedure_returned", ("end", result.End?.ToString()), ("refusal", result.Refusal.ToString()));

        context.Stage(CheckStage.Judging);
        var judged = GpuJudge.Judge(result, target.GpuName);
        Judgement = judged;
        context.Collector.AddRange(judged.Items);
        foreach (var note in judged.Notes)
        {
            context.Collector.Note(note);
        }

        if (judged.Outcome == CheckOutcome.Stopped)
        {
            context.Collector.MarkStopped();
        }

        if (judged.FailureCode is { } code)
        {
            throw new CheckRunFailedException(code, judged.FailureDetail);
        }
    }

    private GpuLoadResult RunLoad(CheckContext context, TimeSpan duration, CancellationToken ct)
    {
        var session = new TrialSession(new RealGpuSession(), injection, probe, log);
        var clock = new RealLoadClock();
        var latch = new GpuRetryLatch(); // the trial's own: a run that is sealed here does not retire anything else
        var seams = new GpuCheckSeams(session, clock, GpuTargetResolver.CreateDefault(), latch);
        var options = seams.Options(duration);

        GpuTargetResult selected;
        try
        {
            selected = GpuLuid.TryParse(context.Request.GpuAdapter, out var luid)
                ? seams.Targets.Select(luid)
                : GpuTargetResult.Refuse(GpuTargetRefusal.NotACandidate, "the adapter ID is not one this check writes");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            selected = GpuTargetResult.Refuse(GpuTargetRefusal.EnumerationIncomplete, ex.GetType().Name);
        }

        if (selected.Target is not { } resolved)
        {
            return new GpuLoadResult { Refusal = GpuStartRefusal.TargetRefused, TargetRefusal = selected.Refusal, Detail = selected.Detail, EndConfirmed = true };
        }

        log.Write("run_begin", ("duration_s", duration.TotalSeconds), ("target", resolved.Name), ("luid", resolved.Luid.Text), ("injection", injection.Name));
        LoadStartMs = Mono.Ms;
        var observer = new GpuLoadObserver
        {
            Started = () => log.Write("first_permit", ("batches", probe.BatchesCompleted)),
            Tick = (elapsed, rate) => log.Write("tick", ("elapsed_s", elapsed), ("giter_per_s", rate), ("batches", probe.BatchesCompleted)),
        };
        var result = new GpuLoadTest(session, clock, latch).Run(resolved, options, ct, observer);
        log.Write(
            "load_result",
            ("end", result.End?.ToString()),
            ("refusal", result.Refusal.ToString()),
            ("detail", result.Detail),
            ("timed_out", result.TimedOut),
            ("started", result.Started),
            ("permitted_dispatches", result.PermittedDispatches),
            ("batches", result.Batches),
            ("checked_values", result.CheckedValues),
            ("mismatches", result.Mismatches),
            ("start_c", result.StartCelsius),
            ("max_c", result.MaxCelsius),
            ("heat_c", result.Heat?.Celsius),
            ("duty", result.Duty),
            ("busy_seconds", result.BusySeconds),
            ("measured_seconds", result.MeasuredSeconds),
            ("run_seconds", result.RunSeconds),
            ("stop_took_ms", result.StopTook.TotalMilliseconds),
            ("com_acquired", result.ComAcquired),
            ("com_released", result.ComReleased),
            ("end_confirmed", result.EndConfirmed),
            ("sealed", result.Sealed),
            ("abandoned_temperature_reads", result.AbandonedTemperatureReads),
            ("ran_on_software", result.RanOnSoftware));
        var entries = probe.Entries();
        log.Write(
            "dispatch_entries",
            ("count", entries.Count),
            ("first_ms", entries.Count > 0 ? entries[0] : null),
            ("last_ms", entries.Count > 0 ? entries[^1] : null));
        log.Write("com", ("acquired", result.ComAcquired), ("released", result.ComReleased));
        log.Write("duty", ("duty", result.Duty), ("busy_seconds", result.BusySeconds), ("measured_seconds", result.MeasuredSeconds));
        Load = result;
        return result;
    }
}

/// <summary>Everything a case measured. The test reads it, writes <see cref="Finish"/>, then asserts; the log files are closed when it is disposed.</summary>
internal sealed class TrialResult : IDisposable
{
    private readonly EventLog _log;

    public TrialResult(
        TrialTarget target,
        string folder,
        string injectionName,
        EventLog log,
        TrialProbe probe,
        TrialProcedure procedure,
        CheckRun? run,
        Exception? error,
        RunHandle handle,
        CooldownRecord cooldown,
        IdleBand band,
        IReadOnlyList<SecondRow> rows,
        double runStartMs,
        double runEndMs)
    {
        Target = target;
        Folder = folder;
        InjectionName = injectionName;
        _log = log;
        Probe = probe;
        Procedure = procedure;
        Run = run;
        Error = error;
        Handle = handle;
        Cooldown = cooldown;
        Band = band;
        Rows = rows;
        RunStartMs = runStartMs;
        RunEndMs = runEndMs;
    }

    public TrialTarget Target { get; }

    public string Folder { get; }

    public string InjectionName { get; }

    public EventLog Log => _log;

    public TrialProbe Probe { get; }

    public TrialProcedure Procedure { get; }

    public CheckRun? Run { get; }

    public Exception? Error { get; }

    public RunHandle Handle { get; }

    public CooldownRecord Cooldown { get; }

    public IdleBand Band { get; }

    public IReadOnlyList<SecondRow> Rows { get; }

    public double RunStartMs { get; }

    public double RunEndMs { get; }

    public GpuLoadResult Load => Procedure.Load ?? throw new InvalidOperationException("the procedure did not produce a result" + (Error is null ? string.Empty : $" ({Error.GetType().Name}: {Error.Message})"));

    /// <summary>Seconds of the log, from the start of the run to 10 s after it, that rose above the idle band (utilization or power).</summary>
    public IReadOnlyList<SecondRow> RiseRows() => [.. Rows.Where(r => r.Phase is "run" or "idle_after").Where(r => !Band.Allows(r))];

    /// <summary>The last three seconds of the post-stop window are inside the idle band. False also when there were fewer than three.</summary>
    public bool ReturnedToIdle()
    {
        var after = Rows.Where(r => r.Phase == "idle_after").ToList();
        return after.Count >= 3 && after.TakeLast(3).All(Band.Allows);
    }

    public int PermitsAfter(double stopMs, double graceMs = 100) => Probe.EntriesAfter(stopMs, graceMs);

    public double? ProcedureReturnAfterMs(double stopMs) => Procedure.ProcedureReturnMs is { } ret ? Math.Round(ret - stopMs, 1) : null;

    /// <summary>Writes summary.json beside the logs: the facts of the machine and the run, then what the case measured.</summary>
    public void Finish(IReadOnlyDictionary<string, object?> measured)
    {
        var load = Procedure.Load;
        var summary = new Dictionary<string, object?>
        {
            ["commit"] = Target.Commit,
            ["os_build"] = Target.OsBuild,
            ["driver_version"] = Target.DriverVersion,
            ["gpu"] = Target.GpuName,
            ["nvml_name"] = Target.NvmlName,
            ["dxgi_luid"] = Target.Luid,
            ["nvml_pci"] = Target.Pci,
            ["gate_open"] = CheckFeatures.GpuLoadOpen,
            ["injection"] = InjectionName,
            ["cooldown"] = new { Cooldown.Below70, Cooldown.WaitedSeconds, Cooldown.StartC, Cooldown.EndC, Cooldown.Note },
            ["idle_band"] = new { Band.MaxUtil, Band.MaxPower, Band.Seconds, UtilMarginPoints = IdleBand.UtilMarginPoints, PowerMarginW = IdleBand.PowerMarginW },
            ["run_error"] = Error is null ? null : $"{Error.GetType().Name}: {Error.Message}",
            ["end"] = load?.End?.ToString(),
            ["refusal"] = load?.Refusal.ToString(),
            ["outcome"] = Procedure.Judgement?.Outcome.ToString(),
            ["failure_code"] = Procedure.Judgement?.FailureCode,
            ["duty"] = load?.Duty,
            ["busy_seconds"] = load?.BusySeconds,
            ["permitted_dispatches"] = load?.PermittedDispatches,
            ["dispatch_entries"] = Probe.Entries().Count,
            ["rise_seconds_beyond_idle_band"] = RiseRows().Count,
            ["returned_to_idle"] = ReturnedToIdle(),
            ["measured"] = measured,
        };
        File.WriteAllText(Path.Combine(Folder, "summary.json"), JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    public void Dispose() => _log.Dispose();
}

internal static class TrialRig
{
    private static readonly TimeSpan IdleWindow = TimeSpan.FromSeconds(10);

    /// <summary>One case: skip if there is no single RTX 5070, wait for the card to cool, log 10 s of idle, run the product's runner with the decorated session, log 10 s after, save the files.</summary>
    public static async Task<TrialResult> RunAsync(string testName, Injection injection, TimeSpan duration, Func<RunHandle, Task>? during = null)
    {
        var target = TrialTarget.Require();
        // The trial of 2026-11-29 ran on a build whose gate was closed; the gate was opened afterwards (v0.7.0). The runner below is built from an explicit
        // procedure list, so what it runs does not depend on the gate: this only says that a re-run is of the build as released.
        Assert.True(CheckFeatures.GpuLoadOpen, "the build under trial is the released one: the GPU gate is open");

        var folder = TrialOutput.ForTest(testName);
        var log = new EventLog(Path.Combine(folder, "events.jsonl"));
        var probe = new TrialProbe();
        log.Write(
            "target",
            ("commit", target.Commit),
            ("os_build", target.OsBuild),
            ("driver", target.DriverVersion),
            ("gpu", target.GpuName),
            ("nvml_name", target.NvmlName),
            ("dxgi_luid", target.Luid),
            ("nvml_pci", target.Pci),
            ("gate_open", CheckFeatures.GpuLoadOpen),
            ("injection", injection.Name),
            ("duration_s", duration.TotalSeconds),
            ("output", folder));

        var cooldown = await CoolDownAsync(target, log).ConfigureAwait(false);
        IReadOnlyList<SecondRow> rows;
        IdleBand band;
        CheckRun? run = null;
        Exception? error = null;
        RunHandle handle;
        TrialProcedure procedure;
        double runStart;
        double runEnd;
        using (var sampler = new SecondSampler(target, Path.Combine(folder, "seconds.csv"), probe, log))
        {
            sampler.Start();
            await Task.Delay(IdleWindow).ConfigureAwait(false);
            band = sampler.Baseline();
            log.Write("idle_band", ("max_util_pct", band.MaxUtil), ("max_power_w", band.MaxPower), ("seconds", band.Seconds));

            probe.Phase = "run";
            procedure = new TrialProcedure(target, injection, probe, log);
            var services = CheckServices.CreateLive(Path.Combine(folder, "store"), null);
            var runner = new CheckRunner(services, [procedure]);
            using var cts = new CancellationTokenSource();
            handle = new RunHandle(probe, log, cts);
            var request = new CheckRequest(CheckKind.Gpu, duration, GpuAdapter: target.Luid);
            runStart = Mono.Ms;
            var runTask = Task.Run(() => runner.RunAsync(request, null, cts.Token));
            var duringTask = during is null ? Task.CompletedTask : Task.Run(() => during(handle));
            try
            {
                run = await runTask.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = ex;
                log.Write("run_error", ("type", ex.GetType().Name), ("message", ex.Message));
            }

            runEnd = Mono.Ms;
            probe.Phase = "idle_after";
            probe.HangRelease.Set(); // a read that was made to hang is let go: it has long been given up on
            try
            {
                await duringTask.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log.Write("during_error", ("type", ex.GetType().Name), ("message", ex.Message));
                error ??= ex;
            }

            await Task.Delay(IdleWindow).ConfigureAwait(false);
            log.Write("post_window_end");
            rows = sampler.Rows();
        }

        if (run is not null)
        {
            File.WriteAllText(Path.Combine(folder, "pcm-check.json"), CheckJson.Serialize(run.Result, indented: true), new UTF8Encoding(false));
        }

        return new TrialResult(target, folder, injection.Name, log, probe, procedure, run, error, handle, cooldown, band, rows, runStart, runEnd);
    }

    // Waits until the real temperature is below 70 C or 120 s have passed, and says which of the two it was.
    private static async Task<CooldownRecord> CoolDownAsync(TrialTarget target, EventLog log)
    {
        var nvml = NvmlReader.OpenShared(out _);
        var begin = Mono.Ms;
        double first = double.NaN;
        double last = double.NaN;
        var below = false;
        var note = string.Empty;
        if (nvml is null)
        {
            note = "NVML not available for the cool-down read";
        }
        else
        {
            while (true)
            {
                var read = nvml.ReadTemperature(target.Target.NvmlHandle);
                last = read.Ok ? read.Number : double.NaN;
                if (double.IsNaN(first))
                {
                    first = last;
                }

                if (read.Ok && read.Number < 70)
                {
                    below = true;
                    break;
                }

                if (Mono.Ms - begin >= 120_000)
                {
                    note = read.Ok ? "120 s passed with the card still at 70 C or more" : "120 s passed and the temperature could not be read";
                    break;
                }

                await Task.Delay(1000).ConfigureAwait(false);
            }
        }

        var record = new CooldownRecord(below, Math.Round((Mono.Ms - begin) / 1000, 1), first, last, note);
        log.Write("cooldown", ("below_70", record.Below70), ("waited_s", record.WaitedSeconds), ("start_c", record.StartC), ("end_c", record.EndC), ("note", record.Note));
        return record;
    }

    public static string F(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
}
