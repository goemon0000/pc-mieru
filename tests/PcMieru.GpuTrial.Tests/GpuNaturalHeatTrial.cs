using PcMieru.Checks.Load;

namespace PcMieru.GpuTrial.Tests;

/// <summary>
/// DESIGN-D 6 step 8: the real temperature only, no injection, 30 s then 2 min then 5 min. The run stops at the first real reading of 83 C or more
/// and the log keeps the value before it, the value that reached it, and both times. Not reaching 83 is not a failure: it is recorded as
/// "natural 83 not reached" (DESIGN-D 9).
/// </summary>
[Trait("Category", "RealMachine")]
public sealed class GpuNaturalHeatTrial
{
    [TrialFact]
    public Task Natural_30Seconds() => Natural(nameof(Natural_30Seconds), TimeSpan.FromSeconds(30));

    [TrialFact]
    public Task Natural_2Minutes() => Natural(nameof(Natural_2Minutes), TimeSpan.FromMinutes(2));

    [TrialFact]
    public Task Natural_5Minutes() => Natural(nameof(Natural_5Minutes), TimeSpan.FromMinutes(5));

    private static async Task Natural(string name, TimeSpan duration)
    {
        using var r = await TrialRig.RunAsync($"{nameof(GpuNaturalHeatTrial)}.{name}", Injection.NoInjection, duration).ConfigureAwait(false);
        var load = r.Load;
        var reads = r.Probe.Reads().OrderBy(static x => x.ReturnMs).ToList();
        var index = reads.FindIndex(static x => x.RealCode == 0 && x.RealC >= 83);
        var reached = index >= 0;
        var first = reached ? reads[index] : null;
        var previous = reached && index > 0 ? reads[index - 1] : null;
        var maxReal = reads.Where(static x => x.RealCode == 0).Select(static x => x.RealC).DefaultIfEmpty(double.NaN).Max();

        var facts = reached
            ? TrialChecks.StopFacts(r, first!.ReturnMs)
            : new Dictionary<string, object?>
            {
                ["com_acquired"] = load.ComAcquired,
                ["com_released"] = load.ComReleased,
                ["end_confirmed"] = load.EndConfirmed,
                ["returned_to_idle_within_10s"] = r.ReturnedToIdle(),
            };
        facts["natural_83"] = reached ? "reached" : "natural 83 not reached";
        facts["previous_real_c"] = previous?.RealC;
        facts["previous_real_return_ms"] = previous?.ReturnMs;
        facts["first_reaching_real_c"] = first?.RealC;
        facts["first_reaching_return_ms"] = first?.ReturnMs;
        facts["max_real_c_read"] = maxReal;
        facts["start_c"] = load.StartCelsius;
        facts["max_c_in_result"] = load.MaxCelsius;
        facts["end"] = load.End?.ToString();
        facts["duty"] = load.Duty;
        r.Finish(facts);
        r.Log.Write("natural_83", ("outcome", facts["natural_83"]), ("previous_real_c", previous?.RealC), ("first_reaching_real_c", first?.RealC), ("max_real_c_read", maxReal));

        Assert.Null(r.Error);
        Assert.Equal(GpuStartRefusal.None, load.Refusal);
        Assert.Equal(0, load.Mismatches);
        Assert.True(load.ComAcquired > 0 && load.ComAcquired == load.ComReleased, $"COM acquired {load.ComAcquired}, released {load.ComReleased}");
        Assert.True(load.EndConfirmed && !load.Sealed, "the end of the run was not confirmed");
        if (reached)
        {
            Assert.Equal(GpuRunEnd.ThermalStop, load.End);
            TrialChecks.AssertStopped(r, first!.ReturnMs);
        }
        else
        {
            Assert.Equal(GpuRunEnd.Completed, load.End);
        }
    }
}
