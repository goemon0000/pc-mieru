namespace PcMieru.Checks.Tests;

public class ConditionHistoryTests
{
    [Fact]
    public void Only_a_record_that_can_be_stated_truthfully_is_converted()
    {
        var end = new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero);
        var result = CheckResult.Create("PCMieru 0.8.1", Guid.NewGuid(), CheckKind.Cpu, end.AddMinutes(-10), end, CheckOutcome.Completed, []);
        var check = ConditionHistory.Convert(result)!;
        Assert.Equal(("cpu", "completed", 600d, "0.8.1"), (check.Kind, check.Outcome, check.DurationSec, check.AppVersion));
        Assert.Null(ConditionHistory.Convert(result with { StartedAtUtc = end.AddMinutes(1) }));
        Assert.Null(ConditionHistory.Convert(result with { App = "Other 1.0.0" }));
    }
}
