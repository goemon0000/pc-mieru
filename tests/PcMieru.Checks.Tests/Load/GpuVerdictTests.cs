using PcMieru.Checks.Load;
using Xunit;

namespace PcMieru.Checks.Tests.Load;

/// <summary>What the judge says of a run that did not end well (DESIGN-D 4.2), from results made by hand: a pure function, no GPU, no clock.</summary>
public sealed class GpuVerdictTests
{
    private static CheckItem SafetyRow(GpuJudgement judged) => judged.Items.Single(static i => i.Id == "gpu.safety");

    private static GpuLoadResult Faulted(GpuCallStatus status, int hresult) => new()
    {
        End = GpuRunEnd.DeviceFault,
        Fault = new GpuCallResult(status, hresult, 0, "Dispatch"),
        Started = true,
        EndConfirmed = true,
        PermittedDispatches = 3,
        StartCelsius = 50,
        MaxCelsius = 55,
    };

    [Fact]
    public void An_error_that_is_not_a_lost_device_has_no_evidence_code_and_the_run_still_failed()
    {
        var result = Faulted(GpuCallStatus.Failed, unchecked((int)0x80070057));
        Assert.Null(result.Evidence);
        var judged = GpuJudge.Judge(result, "A");
        Assert.Equal(CheckOutcome.Failed, judged.Outcome);
        Assert.Equal(CheckRunFailureCodes.GpuComputeFailed, judged.FailureCode);
        var safety = SafetyRow(judged);
        Assert.Equal(ItemVerdict.Unavailable, safety.Verdict);
        Assert.Equal(CheckReason.Error, safety.Reason);
        Assert.Null(safety.Evidence);
        Assert.Null(safety.Value);
    }

    [Fact]
    public void A_removed_reset_or_hung_device_is_a_check_with_the_lost_code_and_a_call_that_timed_out_is_a_caution()
    {
        foreach (var hr in new[] { 0x887A0005, 0x887A0006, 0x887A0007, 0x887A0020 })
        {
            Assert.True(D3D11Compute.IsDeviceLost(unchecked((int)hr)));
        }

        Assert.False(D3D11Compute.IsDeviceLost(unchecked((int)0x80070057)));

        var lost = SafetyRow(GpuJudge.Judge(Faulted(GpuCallStatus.DeviceLost, unchecked((int)0x887A0005)), "A"));
        Assert.Equal(ItemVerdict.Check, lost.Verdict);
        Assert.Equal(CheckReason.Partial, lost.Reason);
        Assert.Equal(CheckEvidenceCode.GpuDeviceLost, lost.Evidence?.Code);

        var slow = SafetyRow(GpuJudge.Judge(Faulted(GpuCallStatus.TimedOut, 0), "A"));
        Assert.Equal(ItemVerdict.Caution, slow.Verdict);
        Assert.Equal(CheckEvidenceCode.GpuDeviceTimeout, slow.Evidence?.Code);
    }

    [Fact]
    public void A_device_that_could_not_be_made_has_the_lost_code_only_when_it_was_lost()
    {
        var plain = GpuJudge.Judge(new GpuLoadResult { Refusal = GpuStartRefusal.DeviceCreateFailed, EndConfirmed = true }, "A");
        Assert.Equal(CheckOutcome.Failed, plain.Outcome);
        Assert.Equal(ItemVerdict.Unavailable, SafetyRow(plain).Verdict);
        Assert.Null(SafetyRow(plain).Evidence);

        var lost = GpuJudge.Judge(new GpuLoadResult { Refusal = GpuStartRefusal.DeviceCreateFailed, EndConfirmed = true, Fault = new GpuCallResult(GpuCallStatus.DeviceLost, unchecked((int)0x887A0005), 0, "Create") }, "A");
        Assert.Equal(CheckOutcome.Failed, lost.Outcome);
        Assert.Equal(ItemVerdict.Check, SafetyRow(lost).Verdict);
        Assert.Equal(CheckEvidenceCode.GpuDeviceLost, SafetyRow(lost).Evidence?.Code);
    }

    [Theory]
    [InlineData((int)GpuRunEnd.Completed, true)]
    [InlineData((int)GpuRunEnd.UserStopped, true)]
    [InlineData((int)GpuRunEnd.UserStopped, false)]
    [InlineData((int)GpuRunEnd.DeviceFault, true)]
    [InlineData((int)GpuRunEnd.ComputeMismatch, true)]
    [InlineData((int)GpuRunEnd.TemperatureUnavailable, true)]
    public void A_run_whose_end_was_not_confirmed_is_always_failed_with_the_timeout_caution_and_the_note(int endValue, bool started)
    {
        var result = new GpuLoadResult { End = (GpuRunEnd)endValue, Started = started, EndConfirmed = false };
        Assert.True(result.Sealed);
        Assert.Equal(CheckEvidenceCode.GpuDeviceTimeout, result.Evidence);
        var judged = GpuJudge.Judge(result, "A");
        Assert.Equal(CheckOutcome.Failed, judged.Outcome);
        Assert.Equal(CheckRunFailureCodes.GpuComputeFailed, judged.FailureCode);
        Assert.Contains(CheckNotes.GpuShutdownUnconfirmed, judged.Notes);
        var safety = SafetyRow(judged);
        Assert.Equal(ItemVerdict.Caution, safety.Verdict);
        Assert.Equal(CheckReason.Partial, safety.Reason);
        Assert.Equal(CheckEvidenceCode.GpuDeviceTimeout, safety.Evidence?.Code);
    }

    [Fact]
    public void A_refusal_that_was_not_confirmed_to_end_is_sealed_but_a_retired_one_never_ran_and_is_not()
    {
        var refused = new GpuLoadResult { Refusal = GpuStartRefusal.TooHotBeforeDevice, EndConfirmed = false };
        Assert.True(refused.Sealed);
        Assert.Equal(CheckOutcome.Failed, GpuJudge.Judge(refused, "A").Outcome);

        var retired = new GpuLoadResult { Refusal = GpuStartRefusal.Retired };
        Assert.False(retired.Sealed);
        var judged = GpuJudge.Judge(retired, "A");
        Assert.Equal(CheckOutcome.Completed, judged.Outcome);
        Assert.Empty(judged.Notes);
        Assert.Equal(CheckEvidenceCode.GpuDeviceTimeout, SafetyRow(judged).Evidence?.Code);
    }

    [Fact]
    public void A_reading_at_the_stop_temperature_outranks_the_seal_in_the_safety_row_but_not_in_the_outcome()
    {
        var result = new GpuLoadResult { End = GpuRunEnd.ThermalStop, Heat = new GpuHeatFinding(84, 1), Started = true, EndConfirmed = false, PermittedDispatches = 4, MaxCelsius = 84 };
        Assert.True(result.Sealed);
        Assert.Equal(CheckEvidenceCode.GpuThermalStop, result.Evidence);
        var judged = GpuJudge.Judge(result, "A");
        Assert.Equal(CheckOutcome.Failed, judged.Outcome);
        Assert.Contains(CheckNotes.GpuShutdownUnconfirmed, judged.Notes);
        Assert.Equal(ItemVerdict.Check, SafetyRow(judged).Verdict);
        Assert.Equal(CheckEvidenceCode.GpuThermalStop, SafetyRow(judged).Evidence?.Code);
    }
}
