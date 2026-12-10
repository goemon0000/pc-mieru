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
    public void A_steady_two_second_cadence_arms_twice_per_period()
    {
        // The real sequence of one period with a PDH and a thermal read:
        //   timer fires -> both reads start, so both are in flight and the next look is 100 ms away  -> Arm(100)
        //   PDH completes, thermal still in flight (look again at +100, a few ms later than armed)    -> Keep
        //   thermal completes, nothing left but the next period                                       -> Arm(~2000)
        long fired = 2000;
        var interval = 2000;
        int arms = 0, keeps = 0;
        for (var period = 0; period < 5; period++)
        {
            long armedDue = fired + interval; // the repeating timer's own next fire
            var tick = CpuLiveTimerPlan.Decide(fired + 100, fired, Period, false, armed: true, armedDue);
            Assert.Equal(CpuLiveTimerStep.Arm, tick.Step);
            Assert.Equal(100, tick.IntervalMs);
            arms++;
            armedDue = tick.DueMs;

            var pdhDone = CpuLiveTimerPlan.Decide(fired + 5 + 100, fired + 5, Period, false, armed: true, armedDue);
            Assert.Equal(CpuLiveTimerStep.Keep, pdhDone.Step);
            keeps++;

            var thermalDone = CpuLiveTimerPlan.Decide(fired + 2000, fired + 40, Period, false, armed: true, armedDue);
            Assert.Equal(CpuLiveTimerStep.Arm, thermalDone.Step);
            Assert.Equal(1960, thermalDone.IntervalMs);
            arms++;
            interval = thermalDone.IntervalMs;

            // A late look at the same wanted time (a wake or a refresh) must not touch the timer again.
            var later = CpuLiveTimerPlan.Decide(fired + 2000, fired + 41, Period, false, armed: true, thermalDone.DueMs);
            Assert.Equal(CpuLiveTimerStep.Keep, later.Step);
            keeps++;

            fired += 2000 + 9; // WM_TIMER arrives a few ms late; the next period starts from there
        }

        Assert.Equal(10, arms);
        Assert.Equal(10, keeps);
    }
}
