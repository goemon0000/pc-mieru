using System.Diagnostics;
using PcMieru.Checks.Load;
using Xunit;

namespace PcMieru.Checks.Tests.Load;

/// <summary>
/// The wait of the GPU poll. It needs no device, so it is not a WARP test. How short a wait really is depends on the machine's timer, not on the
/// code: a CI virtual machine took 10.6 ms for a median 0.5 ms wait (run 46299779115) with the timer open. So the run here holds what the code
/// decides (the high-resolution timer is opened, and only for a real wait), and the length of the wait is measured on a real machine.
/// </summary>
public sealed class PreciseWaitTests
{
    [Fact]
    public void A_wait_opens_the_high_resolution_timer()
    {
        using var wait = new PreciseWait();
        wait.Wait(TimeSpan.FromMilliseconds(0.5));
        Assert.True(wait.IsPrecise, "the high-resolution waitable timer exists on Windows 10 1803 and later");
    }

    [Fact]
    public void A_wait_that_is_zero_or_negative_does_not_open_a_timer()
    {
        using var wait = new PreciseWait();
        wait.Wait(TimeSpan.Zero);
        wait.Wait(TimeSpan.FromMilliseconds(-3));
        Assert.False(wait.IsPrecise);
    }

    [Fact]
    [Trait("Category", "RealMachine")]
    public void The_poll_waits_a_fraction_of_a_millisecond_and_not_a_whole_timer_tick()
    {
        // Thread.Sleep(1) on a machine at the default timer resolution takes 15.6 ms. The median of many waits, not one of them, is what is compared.
        using var wait = new PreciseWait();
        var span = TimeSpan.FromMilliseconds(0.5);
        wait.Wait(span);
        Assert.True(wait.IsPrecise, "the high-resolution waitable timer exists on Windows 10 1803 and later");

        var took = new List<double>();
        for (var i = 0; i < 40; i++)
        {
            var started = Stopwatch.GetTimestamp();
            wait.Wait(span);
            took.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        took.Sort();
        Assert.True(took[took.Count / 2] < 8.0, $"the median of a 0.5 ms wait was {took[took.Count / 2]:F2} ms");
    }
}
