using PcMieru.Update.Feed;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The hand-off of the update button (<see cref="UpdateHandOff.TryNowAsync"/>): it skips only the idle minute. Every fact that makes a swap unsafe (a recording, a UAC prompt, a running check, another program
/// holding the files, a folder that cannot be written to) still stops it, each with a sentence of its own, and a refusal never reaches the runner. No timed wait anywhere: the worker is held by a gate.
/// </summary>
public sealed class UpdateNowTests
{
    private static readonly StagedUpdate Stage = new()
    {
        Folder = "stage", Version = "1.2.3", BuildId = "build", ManifestSha256 = "sha", Tag = "v1.2.3",
    };

    // A user who has been typing (1001 is "just now" against the tick of 1002), with a dialog, a menu and a drag open: everything the idle wait asks about, and none of what the button must still honour.
    private static readonly UpdateIdleFacts Busy = new(1001, true, true, true, false, RecordingActivity.Idle, false, false);

    private sealed class Rig
    {
        public UpdateMode Mode { get; set; } = UpdateMode.Notify;

        public StagedUpdate? Staged { get; set; } = Stage;

        public UpdateIdleFacts Facts { get; set; } = Busy;

        public GateHolders Holders { get; set; } = GateHolders.Clear;

        public Func<UpdateIdleFacts>? FactsRead { get; set; }

        public Func<GateHolders>? HoldersRead { get; set; }

        public ApplyHandOffResult Reply { get; set; } = ApplyHandOffResult.Yes;

        public bool Closed { get; set; } = true;

        public IElevatedUpdateStarter? Elevated { get; set; }

        public bool HasPressedHandOff { get; set; } = true;

        public List<string> Order { get; } = [];

        public List<UpdateDeferral?> Deferrals { get; } = [];

        public int Automatic { get; private set; }

        public int Pressed { get; private set; }

        public int Closes { get; private set; }

        public int Applying { get; private set; }

        public UpdateHandOff Make() => new(
            () => (Mode, Staged),
            () => FactsRead?.Invoke() ?? Facts,
            () => HoldersRead?.Invoke() ?? Holders,
            (_, _) =>
            {
                Automatic++;
                return ApplyHandOffResult.Yes;
            },
            deferral => Deferrals.Add(deferral),
            () =>
            {
                Closes++;
                Order.Add("close");
            },
            () => 1002,
            handOffPressed: HasPressedHandOff
                ? (_, _) =>
                {
                    Pressed++;
                    Order.Add("runner");
                    return Reply;
                }
                : null,
            elevated: Elevated,
            closed: () => Closed,
            applying: () =>
            {
                Applying++;
                Order.Add("applying");
            });
    }

    [Fact]
    public async Task The_press_skips_the_idle_wait_and_goes_to_the_runner_with_the_page_told_first()
    {
        var rig = new Rig();

        var result = await rig.Make().TryNowAsync();

        Assert.Equal(UpdateNowResult.Done, result);
        Assert.Equal(["applying", "runner", "close"], rig.Order);
        Assert.Equal(0, rig.Automatic);
        Assert.Equal(1, rig.Pressed);
        Assert.Equal(1, rig.Closes);
        Assert.Equal(UpdateMode.Notify, rig.Mode);
    }

    [Theory]
    [InlineData(UpdateMode.Notify)]
    [InlineData(UpdateMode.Automatic)]
    public async Task The_press_goes_through_in_Notify_and_in_Automatic(UpdateMode mode)
    {
        var rig = new Rig { Mode = mode };

        Assert.True((await rig.Make().TryNowAsync()).Started);
        Assert.Equal(1, rig.Pressed);
    }

    [Theory]
    [InlineData(UpdateMode.Ask)]
    [InlineData(UpdateMode.Off)]
    public async Task Ask_and_Off_are_not_ready_and_say_so(UpdateMode mode)
    {
        var rig = new Rig { Mode = mode };

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.NotReady), await rig.Make().TryNowAsync());
        Assert.Equal(0, rig.Pressed);
    }

    [Fact]
    public async Task No_stage_is_not_ready_and_a_window_that_cannot_hand_over_says_so_too()
    {
        var none = new Rig { Staged = null };
        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.NotReady), await none.Make().TryNowAsync());

        var unwired = new Rig { HasPressedHandOff = false };
        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.NotReady), await unwired.Make().TryNowAsync());
        Assert.Equal(0, unwired.Pressed);
        Assert.Equal(0, unwired.Applying);
    }

    [Theory]
    [InlineData("recording", "Recording")]
    [InlineData("preparing", "Recording")]
    [InlineData("stopping", "Recording")]
    [InlineData("uac", "Uac")]
    [InlineData("check", "Busy")]
    [InlineData("pcmi", "Pcmi")]
    [InlineData("other", "Other")]
    [InlineData("unknown", "Unknown")]
    [InlineData("readonly", "ReadOnly")]
    public async Task Everything_that_makes_a_swap_unsafe_still_stops_the_press_with_its_own_sentence_and_the_runner_is_asked_for_nothing(string cause, string refusal)
    {
        var expected = Enum.Parse<UpdateNowRefusal>(refusal);
        var rig = new Rig();
        switch (cause)
        {
            case "recording": rig.Facts = Busy with { Recording = RecordingActivity.Recording }; break;
            case "preparing": rig.Facts = Busy with { Recording = RecordingActivity.Preparing }; break;
            case "stopping": rig.Facts = Busy with { Recording = RecordingActivity.Stopping }; break;
            case "uac": rig.Facts = Busy with { PendingUac = true }; break;
            case "check": rig.Facts = Busy with { Check = true }; break;
            case "pcmi": rig.Holders = GateHolders.Pcmi; break;
            case "other": rig.Holders = GateHolders.Other; break;
            case "unknown": rig.Holders = GateHolders.Unknown; break;
            default: rig.Holders = GateHolders.ReadOnly; break;
        }

        var result = await rig.Make().TryNowAsync();

        Assert.False(result.Started);
        Assert.Equal(expected, result.Refusal);
        Assert.Equal(0, rig.Pressed);
        Assert.Equal(0, rig.Applying);
        Assert.Equal(0, rig.Closes);
        using var _ = Harness.Locale(Language.Ja);
        Assert.False(SmokeText.IsPlaceholder(UpdateText.NowRefusalText(expected)));
    }

    [Fact]
    public async Task A_recording_that_starts_while_the_files_are_being_checked_still_stops_the_press_before_the_runner()
    {
        var rig = new Rig();
        var reads = 0;
        rig.FactsRead = () => ++reads == 1 ? Busy : Busy with { Recording = RecordingActivity.Preparing };

        var result = await rig.Make().TryNowAsync();

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.Recording), result);
        Assert.Equal(0, rig.Pressed);
        Assert.Equal(0, rig.Applying);
    }

    [Fact]
    public async Task A_stage_that_changed_while_the_files_were_being_checked_is_not_swapped()
    {
        var rig = new Rig();
        rig.HoldersRead = () =>
        {
            rig.Staged = Stage with { ManifestSha256 = "changed" };
            return GateHolders.Clear;
        };

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.NotReady), await rig.Make().TryNowAsync());
        Assert.Equal(0, rig.Pressed);
    }

    [Fact]
    public async Task A_second_press_while_the_first_is_still_looking_says_waiting_and_does_nothing()
    {
        var rig = new Rig();
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.HoldersRead = () =>
        {
            inside.TrySetResult();
            gate.Task.GetAwaiter().GetResult();
            return GateHolders.Clear;
        };
        var handOff = rig.Make();

        var first = handOff.TryNowAsync();
        await inside.Task;
        var second = await handOff.TryNowAsync();
        gate.SetResult();
        var done = await first;

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.Waiting), second);
        Assert.True(done.Started);
        Assert.Equal(1, rig.Pressed);
    }

    [Fact]
    public async Task A_refusal_of_the_runner_is_said_through_the_deferral_and_the_press_neither_closes_nor_fails()
    {
        var rig = new Rig { Reply = ApplyHandOffResult.No(ApplyRefusal.StageChanged, "test") };

        var result = await rig.Make().TryNowAsync();

        Assert.Equal(UpdateNowResult.Said, result);
        Assert.Equal(0, rig.Closes);
        Assert.Equal(new UpdateDeferral(GateHolders.Clear, ApplyRefusal.StageChanged), rig.Deferrals[^1]);
    }

    [Fact]
    public async Task A_window_that_stays_open_after_the_runner_accepted_says_so()
    {
        var rig = new Rig { Closed = false };

        var result = await rig.Make().TryNowAsync();

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.CloseFailed), result);
        Assert.Equal(1, rig.Pressed);
        Assert.Equal(1, rig.Closes);
    }

    [Fact]
    public async Task An_elevated_window_never_reaches_the_runner_and_says_so_until_the_helper_exists()
    {
        var rig = new Rig { Facts = Busy with { Elevated = true } };

        var result = await rig.Make().TryNowAsync();

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell), result);
        Assert.Equal(0, rig.Pressed);
        Assert.Equal(0, rig.Closes);
    }

    [Fact]
    public async Task An_elevated_window_hands_over_through_the_starter_it_was_given_and_still_honours_a_recording()
    {
        var started = new List<StagedUpdate?>();
        var rig = new Rig { Facts = Busy with { Elevated = true }, Staged = null, Elevated = new Starter(started, UpdateNowResult.Done) };

        Assert.Equal(UpdateNowResult.Done, await rig.Make().TryNowAsync());
        Assert.Single(started);
        Assert.Null(started[0]);
        Assert.Equal(1, rig.Closes);
        Assert.Equal(0, rig.Pressed);

        var recording = new Rig { Facts = Busy with { Elevated = true, Recording = RecordingActivity.Recording }, Elevated = new Starter(started, UpdateNowResult.Done) };
        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.Recording), await recording.Make().TryNowAsync());
        Assert.Single(started);
    }

    [Theory]
    [InlineData("Pcmi", "Pcmi")]
    [InlineData("Other", "Other")]
    [InlineData("ReadOnly", "ReadOnly")]
    [InlineData("Unknown", "Unknown")]
    public async Task An_elevated_window_whose_install_is_held_says_so_before_anything_is_closed_and_asks_nobody(string holders, string expectedName)
    {
        var started = new List<StagedUpdate?>();
        var rig = new Rig { Facts = Busy with { Elevated = true }, Holders = Enum.Parse<GateHolders>(holders), Elevated = new Starter(started, UpdateNowResult.Done) };

        var result = await rig.Make().TryNowAsync();

        Assert.Equal(UpdateNowResult.Refuse(Enum.Parse<UpdateNowRefusal>(expectedName)), result);
        Assert.Empty(started);
        Assert.Equal(0, rig.Closes);
        Assert.Equal(0, rig.Pressed);
    }

    [Fact]
    public async Task An_elevated_window_whose_install_is_free_asks_the_starter_after_looking_at_the_holders_once()
    {
        var looked = 0;
        var started = new List<StagedUpdate?>();
        var rig = new Rig { Facts = Busy with { Elevated = true }, HoldersRead = () => ++looked == 0 ? GateHolders.Other : GateHolders.Clear, Elevated = new Starter(started, UpdateNowResult.Done) };

        Assert.Equal(UpdateNowResult.Done, await rig.Make().TryNowAsync());

        Assert.Equal(1, looked);
        Assert.Single(started);
        Assert.Equal(1, rig.Closes);
    }

    [Fact]
    public async Task A_recording_in_an_elevated_window_is_said_before_the_holders_are_looked_at()
    {
        var looked = 0;
        var rig = new Rig { Facts = Busy with { Elevated = true, Recording = RecordingActivity.Recording }, HoldersRead = () => { looked++; return GateHolders.Other; } };

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.Recording), await rig.Make().TryNowAsync());
        Assert.Equal(0, looked);
    }

    [Fact]
    public void Every_refusal_has_a_sentence_in_Japanese_and_in_English_and_no_two_are_the_same()
    {
        var texts = new List<string>();
        foreach (var refusal in Enum.GetValues<UpdateNowRefusal>())
        {
            foreach (var language in new[] { Language.Ja, Language.En })
            {
                using var _ = Harness.Locale(language);
                var text = UpdateText.NowRefusalText(refusal);
                Assert.False(SmokeText.IsPlaceholder(text), refusal + " has no text in " + language);
                Assert.NotEmpty(text);
                texts.Add(language + ":" + text);
            }
        }

        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    // ---- the real wiring of the holders reader (UpdateHandOff.HoldersReader: what MainForm gives the hand-off), with a real folder and a fake Restart Manager ----

    private sealed class Wiring : IDisposable
    {
        public Wiring(bool elevated)
        {
            Elevated = elevated;
            Install = Path.Combine(Path.GetTempPath(), "pcmieru-gui-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Install);
            Reader = UpdateHandOff.HoldersReader(
                Install,
                Path.Combine(Install, "gate"),
                () => new HashSet<int>(),
                () => Elevated,
                folder =>
                {
                    PlacementAsked.Add(folder);

                    // The real placement rule with this window's elevation (the fake token is the same one the reader is given): in an elevated window it answers "elevated" before any probe.
                    return InstallPlacement.Check(folder, () => Elevated, _ => DriveType.Fixed, _ => "NTFS");
                },
                gate =>
                {
                    GateRead.Add(gate);
                    return Holders;
                });
        }

        public bool Elevated { get; }

        public string Install { get; }

        public Func<GateHolders> Reader { get; }

        public List<string> PlacementAsked { get; } = [];

        public List<string> GateRead { get; } = [];

        public IReadOnlyList<RestartManager.Holder>? Holders { get; set; } = [];

        public string[] FilesInInstall() => Directory.GetFileSystemEntries(Install);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Install, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task An_elevated_window_through_the_real_wiring_reads_only_the_holders_leaves_no_probe_in_the_install_and_reaches_the_starter()
    {
        using var wiring = new Wiring(elevated: true);
        var started = new List<StagedUpdate?>();
        var rig = new Rig { Facts = Busy with { Elevated = true }, HoldersRead = wiring.Reader, Elevated = new Starter(started, UpdateNowResult.Done) };

        var result = await rig.Make().TryNowAsync();

        Assert.Equal(UpdateNowResult.Done, result);
        Assert.Single(started);
        Assert.Empty(wiring.PlacementAsked);
        Assert.Single(wiring.GateRead);
        Assert.Empty(wiring.FilesInInstall());
    }

    [Fact]
    public async Task An_elevated_window_through_the_real_wiring_that_cannot_read_the_holders_says_unknown_and_asks_nobody()
    {
        using var wiring = new Wiring(elevated: true) { Holders = null };
        var started = new List<StagedUpdate?>();
        var rig = new Rig { Facts = Busy with { Elevated = true }, HoldersRead = wiring.Reader, Elevated = new Starter(started, UpdateNowResult.Done) };

        var result = await rig.Make().TryNowAsync();

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.Unknown), result);
        Assert.Empty(started);
        Assert.Equal(0, rig.Closes);
        Assert.Empty(wiring.FilesInInstall());
    }

    [Fact]
    public void An_elevated_window_through_the_real_wiring_reads_another_program_as_other_and_its_own_process_as_nobody()
    {
        using var wiring = new Wiring(elevated: true) { Holders = [new RestartManager.Holder(Environment.ProcessId, "PCMieru"), new RestartManager.Holder(int.MaxValue, "other")] };

        Assert.Equal(GateHolders.Other, wiring.Reader());

        wiring.Holders = [new RestartManager.Holder(Environment.ProcessId, "PCMieru")];
        Assert.Equal(GateHolders.Clear, wiring.Reader());
        Assert.Empty(wiring.FilesInInstall());
    }

    [Fact]
    public void A_normal_window_through_the_real_wiring_still_asks_the_placement_first_and_a_folder_it_cannot_swap_in_is_read_only()
    {
        using var wiring = new Wiring(elevated: false);

        Assert.Equal(GateHolders.Clear, wiring.Reader());
        Assert.Equal([wiring.Install], wiring.PlacementAsked);
        Assert.Single(wiring.GateRead);
        Assert.Empty(wiring.FilesInInstall()); // the probe cleans up after itself

        var unwritable = UpdateHandOff.HoldersReader(wiring.Install, "gate", () => [], () => false, _ => new Placement(PlacementKind.ReadOnly, "read-only"), _ => throw new InvalidOperationException("the holders are not read in a place that cannot swap"));
        Assert.Equal(GateHolders.ReadOnly, unwritable());
    }

    private sealed class Starter(List<StagedUpdate?> started, UpdateNowResult answer) : IElevatedUpdateStarter
    {
        public Task<UpdateNowResult> StartAsync(StagedUpdate? stage)
        {
            started.Add(stage);
            return Task.FromResult(answer);
        }
    }
}
