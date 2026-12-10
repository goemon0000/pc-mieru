namespace PcMieru.Gui;

internal enum CpuLiveTimerStep
{
    /// <summary>Nothing to wait for (or sampling is driven by hand): the timer must not run.</summary>
    Stop,

    /// <summary>The armed due time is close enough to the wanted one: leave the timer alone.</summary>
    Keep,

    /// <summary>Assign <see cref="CpuLiveTimerPlan.IntervalMs"/> (and start the timer if it is not running).</summary>
    Arm,
}

/// <summary>
/// Decides what the sampling timer has to do for the next due time. Re-arming a WinForms timer is not free
/// (Stop destroys its message window, Interval kills and re-creates the OS timer), so the timer keeps running
/// and is touched only when the wanted due time has moved by <see cref="ToleranceMs"/> or more.
/// </summary>
internal readonly record struct CpuLiveTimerPlan(CpuLiveTimerStep Step, int IntervalMs, long DueMs)
{
    internal const int ToleranceMs = 16;

    /// <param name="next">Tick-clock time of the next thing to look at, or <see cref="long.MaxValue"/> for none.</param>
    /// <param name="now">Current tick-clock time.</param>
    /// <param name="armed">Whether the timer is running.</param>
    /// <param name="armedDue">When the running timer will fire next (ignored when not armed).</param>
    internal static CpuLiveTimerPlan Decide(long next, long now, int periodMs, bool manual, bool armed, long armedDue)
    {
        if (manual || next == long.MaxValue)
        {
            return new(CpuLiveTimerStep.Stop, 0, 0);
        }

        var interval = (int)Math.Clamp(next - now, 1, periodMs);
        var due = now + interval;
        return armed && Math.Abs(due - armedDue) < ToleranceMs
            ? new(CpuLiveTimerStep.Keep, interval, armedDue)
            : new(CpuLiveTimerStep.Arm, interval, due);
    }
}
