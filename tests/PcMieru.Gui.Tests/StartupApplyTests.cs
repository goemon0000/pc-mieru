using PcMieru.Update.Feed;
using PcMieru.Update.Launch;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The start-up apply (<see cref="StartupApply"/>): an update that is on this PC and that Automatic mode would apply, applied before the main window opens. A table of every start it must NOT apply, the order in which it
/// asks (cheapest first, so a start with nothing to apply reads almost nothing), and what each way of ending leaves behind. Every outside thing is a fake: nothing is started, elevated or waited for.
/// </summary>
public sealed class StartupApplyTests
{
    private static readonly StagedUpdate Newer = new()
    {
        Folder = "stage", Version = "1.2.3", BuildId = "build", ManifestSha256 = "sha", Tag = "v1.2.3",
    };

    private static readonly StartupKind Normal = new(false, false, false, false, false);

    [Theory]
    [InlineData(false, false, false, false, false, true)]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(false, true, false, false, false, false)]
    [InlineData(false, false, true, false, false, false)]
    [InlineData(false, false, false, true, false, false)]
    [InlineData(false, false, false, false, true, false)]
    public void Only_a_plain_real_start_may_try(bool smoke, bool measure, bool fakes, bool taskManager, bool helperFellThrough, bool expected)
    {
        var kind = new StartupKind(smoke, measure, fakes, taskManager, helperFellThrough);

        Assert.Equal(expected, StartupApply.MayTry(kind));

        // And a kind that may not try touches nothing at all.
        if (!expected)
        {
            var rig = new Rig();
            Assert.Equal(StartupApplyOutcome.StartNormally, StartupApply.Run(kind, rig.Seams));
            Assert.Empty(rig.Order);
        }
    }

    [Fact]
    public void A_staged_newer_version_in_Automatic_with_clear_holders_is_handed_over_and_the_process_ends()
    {
        var rig = new Rig();

        var outcome = StartupApply.Run(Normal, rig.Seams);

        Assert.Equal(StartupApplyOutcome.Accepted, outcome);
        Assert.Equal(["elevated", "mode", "status", "inspect", "holders", "begin", "show 1.2.3", "runner lease-1"], rig.Order);
        Assert.Equal([(null, null)], rig.Service.Recorded);
        Assert.True(rig.Service.LeaseDisposed);
    }

    [Fact]
    public void The_hand_off_is_the_automatic_one_not_the_pressed_one()
    {
        var rig = new Rig();

        StartupApply.Run(Normal, rig.Seams);

        Assert.False(rig.Service.InspectPressed);
        Assert.False(rig.Service.BeginPressed);
        Assert.Equal([("lease-1", Newer)], rig.RunnerSeen);
    }

    [Fact]
    public void An_elevated_start_never_applies_and_reads_nothing_else()
    {
        var rig = new Rig { Elevated = true };

        Assert.Equal(StartupApplyOutcome.StartNormally, StartupApply.Run(Normal, rig.Seams));
        Assert.Equal(["elevated"], rig.Order);
        Assert.Empty(rig.Service.Recorded);
    }

    [Theory]
    [InlineData(UpdateMode.Notify)]
    [InlineData(UpdateMode.Ask)]
    [InlineData(UpdateMode.Off)]
    public void Only_Automatic_applies_by_itself(UpdateMode mode)
    {
        var rig = new Rig { Mode = mode };

        Assert.Equal(StartupApplyOutcome.StartNormally, StartupApply.Run(Normal, rig.Seams));
        Assert.Equal(["elevated", "mode"], rig.Order);
        Assert.Empty(rig.Service.Recorded);
    }

    [Fact]
    public void Nothing_staged_reads_no_holders_and_remembers_nothing()
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty;

        Assert.Equal(StartupApplyOutcome.StartNormally, StartupApply.Run(Normal, rig.Seams));
        Assert.Equal(["elevated", "mode", "status"], rig.Order);
        Assert.Empty(rig.Service.Recorded);
    }

    [Theory]
    [InlineData("0.4.0")]
    [InlineData("0.3.9")]
    [InlineData("not a version")]
    public void A_stage_that_is_not_newer_than_the_running_version_is_left_for_tidy(string version)
    {
        var rig = new Rig();
        rig.Service.Status = UpdateStatus.Empty with { Staged = Newer with { Version = version } };

        Assert.Equal(StartupApplyOutcome.StartNormally, StartupApply.Run(Normal, rig.Seams));
        Assert.Equal(["elevated", "mode", "status"], rig.Order);
        Assert.Empty(rig.Service.Recorded);
    }

    [Fact]
    public void A_wait_after_a_failed_attempt_ends_quietly_before_the_holders_are_read()
    {
        var rig = new Rig();
        rig.Service.Decision = new HandOffDecision(false);

        Assert.Equal(StartupApplyOutcome.StartNormally, StartupApply.Run(Normal, rig.Seams));
        Assert.Equal(["elevated", "mode", "status", "inspect"], rig.Order);
        Assert.Empty(rig.Service.Recorded);
    }

    [Theory]
    [InlineData("Pcmi")]
    [InlineData("Other")]
    [InlineData("Unknown")]
    [InlineData("ReadOnly")]
    public void Another_holder_of_the_install_ends_quietly_before_an_attempt_is_counted(string holders)
    {
        var rig = new Rig { Holders = Enum.Parse<GateHolders>(holders) };

        Assert.Equal(StartupApplyOutcome.StartNormally, StartupApply.Run(Normal, rig.Seams));
        Assert.Equal(["elevated", "mode", "status", "inspect", "holders"], rig.Order);
        Assert.Empty(rig.Service.Recorded);
    }

    [Fact]
    public void No_attempt_record_ends_quietly_and_no_window_is_shown()
    {
        var rig = new Rig();
        rig.Service.GiveLease = false;

        Assert.Equal(StartupApplyOutcome.StartNormally, StartupApply.Run(Normal, rig.Seams));
        Assert.DoesNotContain(rig.Order, line => line.StartsWith("show", StringComparison.Ordinal));
        Assert.Empty(rig.Service.Recorded);
    }

    [Theory]
    [InlineData(ApplyRefusal.Elevated)]
    [InlineData(ApplyRefusal.NotAutomatic)]
    [InlineData(ApplyRefusal.NoAnswer)]
    [InlineData(ApplyRefusal.StageChanged)]
    public void A_refusal_is_told_to_the_attempt_record_remembered_for_the_update_page_and_the_start_goes_on(ApplyRefusal refusal)
    {
        var rig = new Rig { Answer = ApplyHandOffResult.No(refusal, "no") };

        var outcome = StartupApply.Run(Normal, rig.Seams);

        Assert.Equal(StartupApplyOutcome.StartNormally, outcome);
        Assert.Equal([refusal], rig.Service.LeaseRefusals);
        Assert.Equal([(refusal.ToString(), (string?)"1.2.3")], rig.Service.Recorded);
        Assert.True(rig.Service.LeaseDisposedWhenRecorded, "the sentence needs the check lock, which the lease holds");
    }

    [Fact]
    public void An_exception_in_the_hand_off_is_logged_and_remembered_and_the_start_goes_on()
    {
        var rig = new Rig { Throws = new InvalidOperationException("boom") };

        var outcome = StartupApply.Run(Normal, rig.Seams);

        Assert.Equal(StartupApplyOutcome.StartNormally, outcome);
        Assert.Equal([(UpdateNowReasons.Failed, (string?)"1.2.3")], rig.Service.Recorded);
        Assert.Contains(rig.Logged, line => line.Contains("boom", StringComparison.Ordinal));
        Assert.True(rig.Service.LeaseDisposed);
    }

    [Fact]
    public void An_exception_in_the_first_read_is_logged_and_the_start_goes_on_even_when_it_cannot_be_remembered()
    {
        var rig = new Rig();
        rig.Service.StatusThrows = new IOException("disk");
        rig.Service.RecordThrows = new IOException("disk again");

        Assert.Equal(StartupApplyOutcome.StartNormally, StartupApply.Run(Normal, rig.Seams));
        Assert.Contains(rig.Logged, line => line.Contains("disk", StringComparison.Ordinal));
        Assert.Contains(rig.Logged, line => line.Contains("could not be remembered", StringComparison.Ordinal));
    }

    [Fact]
    public void The_hand_off_runs_under_the_window_and_the_window_is_told_the_version()
    {
        var rig = new Rig();

        StartupApply.Run(Normal, rig.Seams);

        Assert.Equal(["1.2.3"], rig.Shown);
        Assert.Equal(["show 1.2.3", "runner lease-1"], rig.Order.Skip(rig.Order.IndexOf("show 1.2.3")).ToArray());
    }

    [Fact]
    public void The_window_says_which_version_in_both_languages()
    {
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            using var _ = Harness.Locale(language);
            var text = Strings.Format("gui.update.state.startupapply", Fmt.Dict(("version", "1.2.3")));

            Assert.False(SmokeText.IsPlaceholder(text));
            Assert.Contains("1.2.3", text, StringComparison.Ordinal);
        }
    }

    private sealed class Rig
    {
        public Rig() => Service = new RecordingService(this);

        public bool Elevated { get; set; }

        public UpdateMode Mode { get; set; } = UpdateMode.Automatic;

        public GateHolders Holders { get; set; } = GateHolders.Clear;

        public ApplyHandOffResult Answer { get; set; } = ApplyHandOffResult.Yes;

        public Exception? Throws { get; set; }

        public List<string> Order { get; } = [];

        public List<string> Logged { get; } = [];

        public List<string> Shown { get; } = [];

        public List<(string? Id, StagedUpdate Stage)> RunnerSeen { get; } = [];

        public RecordingService Service { get; }

        public StartupApplySeams Seams => new()
        {
            IsElevated = () =>
            {
                Order.Add("elevated");
                return Elevated;
            },
            Mode = () =>
            {
                Order.Add("mode");
                return Mode;
            },
            Service = Service,
            Running = UpdateKit.Running,
            Holders = () =>
            {
                Order.Add("holders");
                return Holders;
            },
            HandOff = (stage, id) =>
            {
                Order.Add("runner " + id);
                RunnerSeen.Add((id, stage));
                return Throws is null ? Answer : throw Throws;
            },
            WhileShowing = (version, work) =>
            {
                Order.Add("show " + version);
                Shown.Add(version);
                return work();
            },
            Log = Logged.Add,
        };
    }

    private sealed class RecordingService(Rig rig) : IUpdateService
    {
        private bool _leaseOpen;

        public UpdateStatus Status { get; set; } = UpdateStatus.Empty with { Staged = Newer };

        public Exception? StatusThrows { get; set; }

        public Exception? RecordThrows { get; set; }

        public HandOffDecision Decision { get; set; } = new(true);

        public bool GiveLease { get; set; } = true;

        public bool InspectPressed { get; private set; }

        public bool BeginPressed { get; private set; }

        public bool LeaseDisposed { get; private set; }

        public bool LeaseDisposedWhenRecorded { get; private set; }

        public List<ApplyRefusal> LeaseRefusals { get; } = [];

        public List<(string? Reason, string? Version)> Recorded { get; } = [];

        public Task<UpdateCheck> CheckAsync(UpdateMode mode, bool manual, CancellationToken ct) => throw new InvalidOperationException("the start-up apply never checks");

        public UpdateStatus ReadStatus()
        {
            rig.Order.Add("status");
            return StatusThrows is null ? Status : throw StatusThrows;
        }

        public HandOffDecision InspectHandOff()
        {
            rig.Order.Add("inspect");
            return Decision;
        }

        public HandOffDecision InspectHandOff(bool userPressed)
        {
            InspectPressed |= userPressed;
            return InspectHandOff();
        }

        public UpdateAttemptLease? BeginHandOff(StagedUpdate stage, bool userPressed)
        {
            BeginPressed |= userPressed;
            return BeginHandOff(stage);
        }

        public UpdateAttemptLease? BeginHandOff(StagedUpdate stage)
        {
            rig.Order.Add("begin");
            if (!GiveLease)
            {
                return null;
            }

            _leaseOpen = true;
            return new UpdateAttemptLease("lease-1", new Release(this), LeaseRefusals.Add);
        }

        public void RecordUserUpdateRefusal(string? reason, string? version)
        {
            if (RecordThrows is not null)
            {
                throw RecordThrows;
            }

            LeaseDisposedWhenRecorded = !_leaseOpen && LeaseDisposed;
            Recorded.Add((reason, version));
        }

        private sealed class Release(RecordingService owner) : IDisposable
        {
            public void Dispose()
            {
                owner._leaseOpen = false;
                owner.LeaseDisposed = true;
            }
        }
    }
}
