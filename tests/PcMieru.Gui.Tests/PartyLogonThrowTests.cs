using PcMieru.Core.Siblings;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The sign-in box when something under the worker thread throws (a launcher that cannot say whether the exe is there, a store call): the busy flag must not stay set (the box would stay gray until the
/// app restarts, the page's re-read being refused while it is set), the task must not end faulted unseen, and the owner sees a line. The store and the launcher here are fakes; nothing real is touched.
/// </summary>
public sealed class PartyLogonThrowTests
{
    private static readonly string ExePath = Path.Combine(Path.GetTempPath(), "pcmieru-logon-throw-test", "PCMieru.Party.exe");

    private sealed class Rig : IDisposable
    {
        private readonly IDisposable _locale;

        public Rig()
        {
            _locale = Harness.Locale(Language.En);
            Services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            Pump = new SnapshotPump(Services);
            Theme = new ThemeService(ThemeMode.Light);
            Context = new GuiContext(Services, Pump, Theme, new GuiSettings())
            {
                LogonStore = Store,
                PartyExePath = ExePath,
                PartyLauncherOverride = new PartyLauncher(() => false, _ => ExistsThrows ? throw new InvalidOperationException("injected: exists") : true, (_, _) => true),
            };
            Page = new SettingsPage(Context);
        }

        public MemoryRunStore Store { get; } = new();

        /// <summary>Read by the worker thread; set before the click or the refresh.</summary>
        public volatile bool ExistsThrows;

        public PcMieruServices Services { get; }

        public SnapshotPump Pump { get; }

        public ThemeService Theme { get; }

        public GuiContext Context { get; }

        public SettingsPage Page { get; }

        public void Refresh()
        {
            var task = Page.RefreshPartyLogon();
            Assert.True(Ui.PumpUntil(() => task.IsCompleted), "the read of the sign-in setting never ended");
        }

        public void Click(bool on)
        {
            Page.PartyLogonBox.Checked = on;
            var task = Page.PartyLogonPending;
            Assert.True(Ui.PumpUntil(() => task.IsCompleted), "the change of the sign-in setting never ended");
        }

        public void Dispose()
        {
            Page.Dispose();
            Pump.Dispose();
            Theme.Dispose();
            Services.Dispose();
            _locale.Dispose();
        }
    }

    [Fact]
    public void A_throw_while_the_change_runs_leaves_the_box_usable_and_says_it_failed()
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig();
            rig.Refresh();
            Assert.True(rig.Page.PartyLogonBox.Enabled);

            rig.ExistsThrows = true;
            rig.Click(true);

            Assert.False(rig.Page.PartyLogonPending.IsFaulted, "the exception reached nobody");
            Assert.Equal("Could not change the sign-in setting", rig.Page.PartyLogonLineText);
            // The worker threw only at the launcher's check, after the change was written: the box shows what the store says now (on), not what it showed before the click.
            Assert.Equal(PartyLogonState.On, rig.Page.PartyLogonShown);
            Assert.True(rig.Page.PartyLogonBox.Checked, "the box shows the state from before the click although the store was changed");
            Assert.True(rig.Page.PartyLogonBox.Enabled, "the box stayed gray after the failure");

            // and the next click goes through
            rig.ExistsThrows = false;
            rig.Click(false);
            Assert.False(rig.Page.PartyLogonBox.Checked);
            Assert.Equal(PartyLogonState.Off, rig.Page.PartyLogonShown);
            Assert.Equal(string.Empty, rig.Page.PartyLogonLineText);
        });
    }

    [Fact]
    public void A_throw_after_which_the_store_cannot_be_read_either_shows_unknown_with_the_failed_line()
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig();
            rig.Refresh();
            rig.ExistsThrows = true;
            rig.Store.FailOn(RunStoreCall.ReadRun, new InvalidOperationException("injected: ReadRun"));
            rig.Click(true);

            Assert.False(rig.Page.PartyLogonPending.IsFaulted, "the exception reached nobody");
            Assert.Equal("Could not change the sign-in setting", rig.Page.PartyLogonLineText);
            Assert.Equal(PartyLogonState.Unknown, rig.Page.PartyLogonShown);
            Assert.False(rig.Page.PartyLogonBox.Enabled);   // an unreadable state is never rewritten blind

            rig.ExistsThrows = false;
            rig.Store.Heal();
            rig.Refresh();
            Assert.True(rig.Page.PartyLogonBox.Enabled, "the next read did not recover the box");
        });
    }

    [Fact]
    public void A_throw_while_the_change_runs_does_not_stop_the_re_read_when_the_page_opens_again()
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig();
            rig.Refresh();
            rig.ExistsThrows = true;
            rig.Click(true);

            rig.ExistsThrows = false;
            rig.Refresh();   // refused while the busy flag is still set

            Assert.True(rig.Page.PartyLogonBox.Enabled);
            Assert.Equal(string.Empty, rig.Page.PartyLogonLineText);
        });
    }

    [Fact]
    public void A_throw_while_the_box_is_read_shows_that_it_could_not_be_read_and_the_next_read_recovers()
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig();
            rig.ExistsThrows = true;
            rig.Refresh();

            Assert.False(rig.Page.PartyLogonPending.IsFaulted, "the exception reached nobody");
            Assert.Equal("Could not read the sign-in setting. Open another page and come back to try again", rig.Page.PartyLogonLineText);
            Assert.False(rig.Page.PartyLogonBox.Enabled);

            rig.ExistsThrows = false;
            rig.Refresh();
            Assert.True(rig.Page.PartyLogonBox.Enabled);
            Assert.Equal(string.Empty, rig.Page.PartyLogonLineText);
        });
    }

    [Theory]
    [InlineData(RunStoreCall.ReadRun)]
    [InlineData(RunStoreCall.WriteRun)]
    [InlineData(RunStoreCall.DeleteRun)]
    [InlineData(RunStoreCall.ReadApproval)]
    [InlineData(RunStoreCall.WriteApproval)]
    [InlineData(RunStoreCall.DeleteApproval)]
    [InlineData(RunStoreCall.Flush)]
    public void A_store_call_that_throws_never_leaves_the_box_gray(RunStoreCall call)
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig();
            rig.Refresh();
            rig.Store.FailOn(call, new InvalidOperationException("injected: " + call));
            rig.Click(true);
            rig.Store.Heal();

            Assert.False(rig.Page.PartyLogonPending.IsFaulted);
            // (a read that threw shows "unknown" and a gray box on purpose: the state is never rewritten blind) the next read, when the page opens again, must not be refused
            rig.Refresh();
            Assert.True(rig.Page.PartyLogonBox.Enabled, "the box stayed gray after the failure of " + call);
        });
    }
}
