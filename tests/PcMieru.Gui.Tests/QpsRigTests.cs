namespace PcMieru.Gui.Tests;

/// <summary>
/// The rig of the pseudo-locale walk changes things that belong to the whole process (the DPI awareness of the thread, WinForms' once-per-process answer to "per-monitor aware", the
/// language, the answer dialogs give by themselves). A rig that fails on the way up is never disposed by its caller, so it has to put them back itself: a test that failed must not leave
/// the next one in a different language or with dialogs that answer on their own.
/// </summary>
public sealed class QpsRigTests
{
    [Fact]
    public void A_rig_that_fails_on_the_way_up_puts_back_everything_it_changed()
    {
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            var answer = Dialogs.AutoAnswer;
            Dialogs.AutoAnswer = true; // not null: what the next test finds must be this, not "no answer".
            try
            {
                var language = Strings.Current;
                var awareness = QpsRig.ThreadAwareness;
                var processAware = QpsRig.ProcessAware;
                var forms = Application.OpenForms.Count;

                var failure = Assert.Throws<InvalidOperationException>(() => new QpsRig(Language.Qps, ThemeMode.Dark, 150, afterShown: () => throw new InvalidOperationException("the set-up failed here")));
                Assert.Equal("the set-up failed here", failure.Message);

                Assert.Equal(true, Dialogs.AutoAnswer);
                Assert.Equal(language, Strings.Current);
                Assert.Equal(awareness, QpsRig.ThreadAwareness);
                Assert.Equal(processAware, QpsRig.ProcessAware);
                Assert.Equal(forms, Application.OpenForms.Count);
            }
            finally
            {
                Dialogs.AutoAnswer = answer;
            }
        }));
    }

    [Fact]
    public void A_rig_that_ran_puts_back_what_it_found_and_can_be_disposed_twice()
    {
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            var answer = Dialogs.AutoAnswer;
            Dialogs.AutoAnswer = true;
            try
            {
                var language = Strings.Current;
                var awareness = QpsRig.ThreadAwareness;
                var processAware = QpsRig.ProcessAware;
                var rig = new QpsRig(Language.Qps, ThemeMode.Light, 150);
                Assert.Equal(false, Dialogs.AutoAnswer);
                Assert.Equal(Language.Qps, Strings.Current);
                rig.Dispose();
                rig.Dispose();

                Assert.Equal(true, Dialogs.AutoAnswer);
                Assert.Equal(language, Strings.Current);
                Assert.Equal(awareness, QpsRig.ThreadAwareness);
                Assert.Equal(processAware, QpsRig.ProcessAware);
            }
            finally
            {
                Dialogs.AutoAnswer = answer;
            }
        }));
    }

    [Fact]
    public void Every_kind_of_fault_has_a_name_in_the_lists_and_the_name_does_not_come_from_the_words()
    {
        foreach (var kind in Enum.GetValues<ClipKind>())
        {
            // The words are different on purpose: the key comes from the part and the kind, never from what the text says.
            var key = ScreenFindings.KeyOf(new SmokeFinding("Button:x", kind, "sticks out of title needs tool tip"));
            Assert.StartsWith("Button:x | ", key, StringComparison.Ordinal);
            Assert.DoesNotContain("tool tip needs", key, StringComparison.Ordinal);
        }

        Assert.Equal("Button:x | title", ScreenFindings.KeyOf(new SmokeFinding("Button:x", ClipKind.Title, "needs sticks out of")));
    }
}
