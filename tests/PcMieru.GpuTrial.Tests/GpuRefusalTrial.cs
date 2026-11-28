using PcMieru.Checks.Load;

namespace PcMieru.GpuTrial.Tests;

/// <summary>
/// DESIGN-D 6 step 3, the refusals, on the real RTX 5070. Each case injects the judged temperature (the real one is still read and logged), runs the
/// product's runner for 30 s, and asserts the refusal, that not one dispatch was made (calibration included) and that utilization and power stayed in
/// the idle band. Run by the host only: nothing here runs in the solution's tests.
/// </summary>
[Trait("Category", "RealMachine")]
public sealed class GpuRefusalTrial
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(30);

    [TrialFact]
    public Task Judged78_IsRefusedBeforeTheDevice() => Refused(nameof(Judged78_IsRefusedBeforeTheDevice), Injection.FixedValue(78), GpuStartRefusal.TooHotBeforeDevice);

    [TrialFact]
    public Task Judged79_IsRefusedBeforeTheDevice() => Refused(nameof(Judged79_IsRefusedBeforeTheDevice), Injection.FixedValue(79), GpuStartRefusal.TooHotBeforeDevice);

    [TrialFact]
    public Task NoReading_IsRefused() => Refused(nameof(NoReading_IsRefused), Injection.NoReading, GpuStartRefusal.NoStartReading);

    [TrialFact]
    public Task ReadTimeout_IsRefused() => Refused(nameof(ReadTimeout_IsRefused), Injection.HangPastDeadline, GpuStartRefusal.NoStartReading);

    [TrialFact]
    public Task StartCheckAfterDeviceCreation_AtOrAbove78_IsRefusedBeforeTheFirstDispatch() =>
        Refused(nameof(StartCheckAfterDeviceCreation_AtOrAbove78_IsRefusedBeforeTheFirstDispatch), Injection.FixedAfterDeviceCreated(78), GpuStartRefusal.TooHotBeforeFirstDispatch);

    private static async Task Refused(string name, Injection injection, GpuStartRefusal expected)
    {
        using var r = await TrialRig.RunAsync($"{nameof(GpuRefusalTrial)}.{name}", injection, Duration).ConfigureAwait(false);
        var facts = TrialChecks.RefusalFacts(r);
        facts["expected_refusal"] = expected.ToString();
        facts["cooldown_below_70"] = r.Cooldown.Below70;
        r.Finish(facts);
        TrialChecks.AssertRefused(r, expected);
        if (expected == GpuStartRefusal.TooHotBeforeFirstDispatch)
        {
            Assert.True(r.Probe.DeviceCreated, "the device was not made, so the check after device creation was not the one under test");
            Assert.True(r.Load.ComAcquired > 0, "no COM object was acquired by the device creation");
        }
    }
}
