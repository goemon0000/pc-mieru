using PcMieru.Checks.Load;

namespace PcMieru.GpuTrial.Tests;

/// <summary>
/// DESIGN-D 6 steps 4 to 7 (with section 9: the 83 C stop is proven by injecting 82 then 83 into the judged value on the real card under real load).
/// (a) a whole 30 s run, (b) the Stop button's cancel after batches and an answer check, (c) the judged temperature missing mid-run, (d) 82 then 83.
/// For (b), (c) and (d) the hard asserts are: no new permit after the stop, the procedure back within 2 s of it, COM released. Whether the 10 s after
/// the stop is back in the idle band is logged, not asserted.
/// </summary>
[Trait("Category", "RealMachine")]
public sealed class GpuLiveTrial
{
    private const int BatchesBeforeEvent = 100;

    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(30);

    [TrialFact]
    public async Task A_FullRun_OnTheTarget_Completes()
    {
        using var r = await TrialRig.RunAsync($"{nameof(GpuLiveTrial)}.{nameof(A_FullRun_OnTheTarget_Completes)}", Injection.NoInjection, Duration).ConfigureAwait(false);
        var load = r.Load;
        var facts = new Dictionary<string, object?>
        {
            ["target_luid"] = r.Target.Luid,
            ["device_luid"] = r.Probe.DeviceLuid,
            ["start_c"] = load.StartCelsius,
            ["max_c"] = load.MaxCelsius,
            ["batches"] = load.Batches,
            ["checked_values"] = load.CheckedValues,
            ["mismatches"] = load.Mismatches,
            ["answer_checks_ok"] = r.Probe.ReadBacksOk,
            ["ran_on_software"] = load.RanOnSoftware,
            ["duty"] = load.Duty,
            ["busy_seconds"] = load.BusySeconds,
            ["permitted_dispatches"] = load.PermittedDispatches,
            ["dispatch_entries_total"] = r.Probe.Entries().Count,
            ["com_acquired"] = load.ComAcquired,
            ["com_released"] = load.ComReleased,
            ["end_confirmed"] = load.EndConfirmed,
            ["returned_to_idle_within_10s"] = r.ReturnedToIdle(),
        };
        r.Finish(facts);

        Assert.Null(r.Error);
        Assert.Equal(GpuStartRefusal.None, load.Refusal);
        Assert.True(load.StartCelsius < 78, $"the start temperature was {load.StartCelsius}");
        Assert.Equal(r.Target.Luid, r.Probe.DeviceLuid);
        Assert.False(load.RanOnSoftware, "the work ran on a software adapter");
        Assert.Equal(GpuRunEnd.Completed, load.End);
        Assert.True(load.Batches > 0 && load.CheckedValues > 0, "no batch or no answer check was made");
        Assert.True(r.Probe.ReadBacksOk >= 1, "no answer check came back");
        Assert.Equal(0, load.Mismatches);
        Assert.Equal(load.PermittedDispatches, r.Probe.Entries().Count);
        Assert.True(load.ComAcquired > 0 && load.ComAcquired == load.ComReleased, $"COM acquired {load.ComAcquired}, released {load.ComReleased}");
        Assert.True(load.EndConfirmed && !load.Sealed, "the end of D3D was not confirmed by the owner thread");
    }

    [TrialFact]
    public async Task B_Cancel_AfterBatchesAndAnAnswerCheck_StopsCleanly()
    {
        var preconditionMet = false;
        using var r = await TrialRig.RunAsync(
            $"{nameof(GpuLiveTrial)}.{nameof(B_Cancel_AfterBatchesAndAnAnswerCheck_StopsCleanly)}",
            Injection.NoInjection,
            Duration,
            async handle =>
            {
                preconditionMet = await RunHandle.WaitFor(() => handle.Probe.BatchesCompleted >= BatchesBeforeEvent && handle.Probe.ReadBacksOk >= 1, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                handle.Cancel();
            }).ConfigureAwait(false);

        var load = r.Load;
        var stopMs = r.Handle.CancelMs ?? double.NaN;
        var facts = TrialChecks.StopFacts(r, stopMs);
        facts["precondition_batches_and_answer_check_met"] = preconditionMet;
        facts["batches_at_cancel"] = load.Batches;
        facts["end"] = load.End?.ToString();
        r.Finish(facts);

        Assert.Null(r.Error);
        Assert.True(preconditionMet, "batches and an answer check were not confirmed within 20 s");
        Assert.Equal(GpuRunEnd.UserStopped, load.End);
        TrialChecks.AssertStopped(r, stopMs);
    }

    [TrialFact]
    public async Task C_JudgedTemperatureMissing_HoldsDispatchAndStops()
    {
        using var r = await TrialRig.RunAsync(
            $"{nameof(GpuLiveTrial)}.{nameof(C_JudgedTemperatureMissing_HoldsDispatchAndStops)}",
            Injection.MissingAfterBatches(BatchesBeforeEvent),
            Duration).ConfigureAwait(false);

        var load = r.Load;
        var reads = r.Probe.Reads();
        var misses = reads.Where(static x => x.State == "missing").OrderBy(static x => x.ReturnMs).ToList();
        var lastValid = reads.Where(x => x.State != "missing" && double.IsFinite(x.JudgedC) && (misses.Count == 0 || x.ReturnMs < misses[0].ReturnMs)).OrderBy(static x => x.ReturnMs).LastOrDefault();

        // The run ends at the third miss in a row, or when the last valid reading is 1.5 s old: whichever comes first. The product cannot decide earlier.
        var thirdMiss = misses.Count >= 3 ? misses[2].ReturnMs : double.PositiveInfinity;
        var stale = lastValid is null ? double.PositiveInfinity : lastValid.ReturnMs + GpuTemperaturePolicy.StaleLimit.TotalMilliseconds;
        var stopMs = Math.Min(thirdMiss, stale);
        var firstMissMs = misses.Count > 0 ? misses[0].ReturnMs : double.NaN;

        var facts = TrialChecks.StopFacts(r, stopMs);
        facts["first_missing_read_return_ms"] = firstMissMs;
        facts["third_missing_read_return_ms"] = double.IsFinite(thirdMiss) ? thirdMiss : null;
        facts["last_valid_read_return_ms"] = lastValid?.ReturnMs;
        facts["missing_reads"] = misses.Count;
        facts["permits_after_first_missing_read_150ms_grace"] = misses.Count > 0 ? r.PermitsAfter(firstMissMs, 150) : null;
        facts["end"] = load.End?.ToString();
        r.Finish(facts);

        Assert.Null(r.Error);
        Assert.True(misses.Count > 0, "the judged temperature never went missing (the run may have ended before 100 batches)");
        Assert.Equal(GpuRunEnd.TemperatureUnavailable, load.End);
        Assert.True(r.PermitsAfter(firstMissMs, 150) == 0, "dispatch was not held from the first missing reading");
        TrialChecks.AssertStopped(r, stopMs);
    }

    [TrialFact]
    public async Task D_Injected82Then83_StopsOnTheFirst83()
    {
        using var r = await TrialRig.RunAsync(
            $"{nameof(GpuLiveTrial)}.{nameof(D_Injected82Then83_StopsOnTheFirst83)}",
            Injection.StepAfterBatches(BatchesBeforeEvent, holdReads: 2),
            Duration).ConfigureAwait(false);

        var load = r.Load;
        var reads = r.Probe.Reads().OrderBy(static x => x.ReturnMs).ToList();
        var first83 = reads.FirstOrDefault(static x => x.JudgedC >= 83);
        var stopMs = first83?.ReturnMs ?? double.NaN;
        var injected82 = reads.Count(static x => x.State == "fixed" && x.JudgedC < 83);
        var facts = TrialChecks.StopFacts(r, stopMs);
        facts["injected_82_reads"] = injected82;
        facts["first_83_read_return_ms"] = first83?.ReturnMs;
        facts["real_c_at_first_83"] = first83?.RealC;
        facts["heat_c_in_result"] = load.Heat?.Celsius;
        facts["end"] = load.End?.ToString();
        r.Finish(facts);

        Assert.Null(r.Error);
        Assert.NotNull(first83);
        Assert.True(injected82 >= 1, "no 82 was judged before the 83");
        Assert.Equal(GpuRunEnd.ThermalStop, load.End);
        Assert.True(load.Heat is { Celsius: >= 83 }, "the result does not hold the 83 reading");
        TrialChecks.AssertStopped(r, stopMs);
    }
}
