namespace PcMieru.Gui.Tests;

// The sampling timer is only re-armed when the wanted due time moved; these cases need no window.
public class CpuLiveTimerPlanTests
{
    private const int Period = 2000;

    [Fact]
    public void Nothing_to_wait_for_stops_the_timer()
    {
        var plan = CpuLiveTimerPlan.Decide(long.MaxValue, 1000, Period, manual: false, armed: true, armedDue: 3000);
        Assert.Equal(CpuLiveTimerStep.Stop, plan.Step);
    }

    [Fact]
    public void Manual_sampling_never_runs_the_timer()
    {
        var plan = CpuLiveTimerPlan.Decide(1500, 1000, Period, manual: true, armed: false, armedDue: 0);
        Assert.Equal(CpuLiveTimerStep.Stop, plan.Step);
    }

    [Fact]
    public void A_stopped_timer_is_armed_for_the_wanted_due_time()
    {
        var plan = CpuLiveTimerPlan.Decide(3000, 1000, Period, manual: false, armed: false, armedDue: 0);
        Assert.Equal(new CpuLiveTimerPlan(CpuLiveTimerStep.Arm, 2000, 3000), plan);
    }

    [Theory]
    [InlineData(3000, 3000)]
    [InlineData(3000, 3015)]
    [InlineData(3000, 2985)]
    [InlineData(3010, 3000)]
    public void A_due_time_that_barely_moved_leaves_the_timer_alone(long wanted, long armedDue)
    {
        var plan = CpuLiveTimerPlan.Decide(wanted, 1000, Period, manual: false, armed: true, armedDue);
        Assert.Equal(CpuLiveTimerStep.Keep, plan.Step);
        Assert.Equal(armedDue, plan.DueMs);
    }

    [Theory]
    [InlineData(3000, 3016)]
    [InlineData(3000, 2984)]
    [InlineData(1100, 3000)]
    public void A_due_time_that_moved_by_the_tolerance_or_more_re_arms(long wanted, long armedDue)
    {
        var plan = CpuLiveTimerPlan.Decide(wanted, 1000, Period, manual: false, armed: true, armedDue);
        Assert.Equal(CpuLiveTimerStep.Arm, plan.Step);
        Assert.Equal(wanted, plan.DueMs);
        Assert.Equal((int)(wanted - 1000), plan.IntervalMs);
    }

    [Theory]
    [InlineData(900, 1)]
    [InlineData(1000, 1)]
    [InlineData(1_000_000, Period)]
    public void The_interval_stays_between_one_millisecond_and_one_period(long next, int interval)
    {
        var plan = CpuLiveTimerPlan.Decide(next, 1000, Period, manual: false, armed: false, armedDue: 0);
        Assert.Equal(CpuLiveTimerStep.Arm, plan.Step);
        Assert.Equal(interval, plan.IntervalMs);
        Assert.Equal(1000 + interval, plan.DueMs);
    }

    [Fact]
    public void A_steady_two_second_cadence_never_re_arms_after_the_first_arm()
    {
        // Mirrors the panel: the repeating timer fires on its own, the read starts, completes and asks again.
        long now = 0;
        var step = CpuLiveTimerPlan.Decide(2000, now, Period, false, armed: false, 0);
        Assert.Equal(CpuLiveTimerStep.Arm, step.Step);
        var armedDue = step.DueMs;
        for (var i = 0; i < 5; i++)
        {
            now = armedDue; // WM_TIMER; next fire is one Interval later
            armedDue = now + step.IntervalMs;
            var again = CpuLiveTimerPlan.Decide(now + Period, now + 3, Period, false, armed: true, armedDue);
            Assert.Equal(CpuLiveTimerStep.Keep, again.Step);
        }
    }
}
