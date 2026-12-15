namespace PcMieru.Gui.Tests;

/// <summary>
/// The small window of the update entries. The person closing it (Alt+F4, the taskbar) is the cancel button, never the end of the window: if it closed, the message loop would end with the helper's outcome still
/// undecided. Only <see cref="UpdateNowForm.Finish"/> (the owner) ends it. A handle is made, nothing is shown, no waiting.
/// </summary>
public sealed class UpdateNowFormTests
{
    [Fact]
    public void The_person_closing_the_window_gives_up_the_update_and_the_window_stays()
    {
        Ui.Run(ui =>
        {
            using var locale = Harness.Locale(Language.Ja);
            using var form = new UpdateNowForm(withCancel: true);
            GC.KeepAlive(form.Handle);

            form.Close(); // Form.Close() carries the same reason as the person's Alt+F4

            Assert.False(form.IsDisposed);
            Assert.True(form.Cancelled.IsCancellationRequested);

            form.Finish();
            Assert.True(form.IsDisposed);
        });
    }

    [Fact]
    public void A_window_without_a_cancel_button_does_not_close_for_the_person_either_and_closes_for_its_owner()
    {
        Ui.Run(ui =>
        {
            using var locale = Harness.Locale(Language.En);
            using var form = new UpdateNowForm();
            GC.KeepAlive(form.Handle);

            form.Close();
            Assert.False(form.IsDisposed);

            form.Finish();
            Assert.True(form.IsDisposed);
        });
    }

    [Fact]
    public void A_window_after_the_point_of_no_return_does_not_close_for_the_person_and_does_not_report_a_cancel()
    {
        Ui.Run(ui =>
        {
            using var locale = Harness.Locale(Language.Ja);
            using var form = new UpdateNowForm(withCancel: true);
            GC.KeepAlive(form.Handle);
            form.NoMoreCancel();

            form.Close();

            Assert.False(form.IsDisposed);
            Assert.False(form.Cancelled.IsCancellationRequested);

            form.Finish();
            Assert.True(form.IsDisposed);
        });
    }
}
