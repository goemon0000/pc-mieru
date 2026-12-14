namespace PcMieru.Gui.Tests;

/// <summary>
/// Self-tests of Ui.Run: an exception thrown by a window's handler must fail the test that owns the window, also after a nested Ui.Run (WinForms keeps
/// ONE Application.ThreadException handler per thread, so a handler removed by the inner Run left the outer one with the modal "Unhandled exception" box).
/// A scenario that hangs is cut by a watchdog and fails.
/// </summary>
public class UiRunTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(20);

    /// <summary>Runs the scenario on its own STA thread (so each starts without a handler) and returns what it threw. A hang fails the test.</summary>
    private static Exception? RunWatched(Action scenario)
    {
        Exception? thrown = null;
        var thread = new Thread(() =>
        {
            try
            {
                scenario();
            }
            catch (Exception ex)
            {
                thrown = ex;
            }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(Watchdog), "Ui.Run hung: an exception of a handler was left to the modal box of WinForms.");
        return thrown;
    }

    private static void ThrowFromAHandlerAndPump()
    {
        using var form = new Form
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-24000, -24000),
            Size = new Size(200, 100),
            ShowInTaskbar = false,
        };
        form.Show();
        form.BeginInvoke(new Action(() => throw new InvalidOperationException("boom from a handler")));
        Ui.PumpUntil(() => false, 3_000);
    }

    [Fact]
    public void A_handler_that_throws_fails_the_run()
    {
        var thrown = RunWatched(() => Ui.Run(_ => ThrowFromAHandlerAndPump()));

        var failure = Assert.IsType<Ui.UiHandlerException>(thrown);
        Assert.IsType<InvalidOperationException>(failure.InnerException);
    }

    [Fact]
    public void A_handler_that_throws_after_a_nested_run_still_fails_the_run()
    {
        var thrown = RunWatched(() => Ui.Run(_ =>
        {
            Ui.Run(_ => { });
            ThrowFromAHandlerAndPump();
        }));

        var failure = Assert.IsType<Ui.UiHandlerException>(thrown);
        Assert.IsType<InvalidOperationException>(failure.InnerException);
    }

    [Fact]
    public void A_handler_that_throws_in_a_nested_run_fails_the_inner_run_and_the_outer_one_stays_guarded()
    {
        var thrown = RunWatched(() => Ui.Run(_ =>
        {
            Assert.Throws<Ui.UiHandlerException>(() => Ui.Run(_ => ThrowFromAHandlerAndPump()));
            ThrowFromAHandlerAndPump();
        }));

        Assert.IsType<Ui.UiHandlerException>(thrown);
    }

    [Fact]
    public void Settle_also_fails_when_a_handler_threw()
    {
        var thrown = RunWatched(() => Ui.Run(_ =>
        {
            using var form = new Form
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-24000, -24000),
                Size = new Size(200, 100),
                ShowInTaskbar = false,
            };
            form.Show();
            form.BeginInvoke(new Action(() => throw new InvalidOperationException("boom from a handler")));
            Ui.Settle(() => "steady", 3_000);
        }));

        Assert.IsType<Ui.UiHandlerException>(thrown);
    }
}
