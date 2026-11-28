using PcMieru.Checks;
using PcMieru.Checks.Load;

namespace PcMieru.GpuTrial.Tests;

/// <summary>The measurements and asserts the cases share. What is measured is written to summary.json first; only then does an assert get to fail the case.</summary>
internal static class TrialChecks
{
    /// <summary>The hard bound of DESIGN-D 6: from the stop to the procedure's return.</summary>
    public const double ReturnBoundMs = 2000;

    public static Dictionary<string, object?> StopFacts(TrialResult r, double stopMs, double graceMs = 100)
    {
        var load = r.Load;
        return new Dictionary<string, object?>
        {
            ["stop_ms"] = stopMs,
            ["grace_ms"] = graceMs,
            ["permits_after_stop"] = r.PermitsAfter(stopMs, graceMs),
            ["dispatch_entries_total"] = r.Probe.Entries().Count,
            ["permitted_dispatches"] = load.PermittedDispatches,
            ["stop_to_procedure_return_ms"] = r.ProcedureReturnAfterMs(stopMs),
            ["product_stop_took_ms"] = load.StopTook.TotalMilliseconds,
            ["com_acquired"] = load.ComAcquired,
            ["com_released"] = load.ComReleased,
            ["end_confirmed"] = load.EndConfirmed,
            ["sealed"] = load.Sealed,
            ["returned_to_idle_within_10s"] = r.ReturnedToIdle(),
        };
    }

    /// <summary>The three hard asserts of a stop (no new permit after it, the procedure back inside 2 s, COM released) and that the end was confirmed.</summary>
    public static void AssertStopped(TrialResult r, double stopMs, double graceMs = 100)
    {
        var load = r.Load;
        var entries = r.Probe.Entries().Count;
        Assert.True(r.PermitsAfter(stopMs, graceMs) == 0, $"{r.PermitsAfter(stopMs, graceMs)} dispatch(es) began more than {graceMs} ms after the stop");
        Assert.True(load.PermittedDispatches == entries, $"permits {load.PermittedDispatches} but dispatch calls {entries}");
        var back = r.ProcedureReturnAfterMs(stopMs);
        Assert.True(back is not null && back <= ReturnBoundMs, $"stop to procedure return took {back} ms (bound {ReturnBoundMs} ms)");
        Assert.True(load.ComAcquired > 0, "no COM object was acquired: the device was never made");
        Assert.True(load.ComAcquired == load.ComReleased, $"COM acquired {load.ComAcquired}, released {load.ComReleased}");
        Assert.True(load.EndConfirmed && !load.Sealed, "the end of the run was not confirmed by the owner thread");
    }

    /// <summary>A start that is refused: nothing was dispatched (calibration included), nothing rose beyond the idle band, and the run is a completed, saved one.</summary>
    public static Dictionary<string, object?> RefusalFacts(TrialResult r)
    {
        var rise = r.RiseRows();
        var facts = new Dictionary<string, object?>
        {
            ["dispatch_entries_total"] = r.Probe.Entries().Count,
            ["permitted_dispatches"] = r.Load.PermittedDispatches,
            ["batches"] = r.Load.Batches,
            ["device_created"] = r.Probe.DeviceCreated,
            ["rise_seconds_beyond_band"] = rise.Count,
            ["rise_attribution"] = rise.Count == 0
                ? "none: no second of the run or the 10 s after it was above the idle band"
                : "UNCLEAR: a second rose above the idle band; the load of this check was not started, so another program on the desktop may be the cause. The host judges (see seconds.csv)",
            ["com_acquired"] = r.Load.ComAcquired,
            ["com_released"] = r.Load.ComReleased,
            ["timed_out"] = r.Load.TimedOut,
            ["abandoned_temperature_reads"] = r.Load.AbandonedTemperatureReads,
            ["sealed"] = r.Load.Sealed,
            ["evidence"] = r.Load.Evidence?.ToString(),
        };
        r.Log.Write("refusal_facts", facts.Select(static p => (p.Key, p.Value)).ToArray());
        return facts;
    }

    public static void AssertRefused(TrialResult r, GpuStartRefusal expected)
    {
        Assert.Null(r.Error);
        var load = r.Load;
        Assert.Equal(expected, load.Refusal);
        Assert.False(load.Started, "the load started");
        Assert.Equal(0, load.PermittedDispatches);
        Assert.Empty(r.Probe.Entries());
        Assert.Equal(0, load.Batches);
        Assert.Equal(CheckOutcome.Completed, r.Procedure.Judgement?.Outcome);
        Assert.Empty(r.RiseRows());
        Assert.Equal(load.ComAcquired, load.ComReleased);
    }
}
