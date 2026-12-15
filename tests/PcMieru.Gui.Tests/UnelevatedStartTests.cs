using PcMieru.Update.Feed;
using PcMieru.Update.Launch;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The elevated window's way to an update (<see cref="UnelevatedUpdateStarter"/>): it asks the desktop shell to start this program with a fixed command line, and when that cannot be done it says so and closes nothing.
/// The shell is a fake here, so no explorer is asked, nothing is started and nothing is elevated.
/// </summary>
public sealed class UnelevatedStartTests
{
    private const string Program = "C:\\Fake\\Install\\PCMieru.exe";

    private static readonly StagedUpdate Stage = new()
    {
        Folder = "stage", Version = "1.2.3", BuildId = "build", ManifestSha256 = "sha", Tag = "v1.2.3",
    };

    [Fact]
    public async Task The_shell_is_asked_for_this_program_with_exactly_the_switch_and_this_process_id()
    {
        var shell = new FakeShell();
        var starter = new UnelevatedUpdateStarter(shell, () => Program, () => 4242);

        var result = await starter.StartAsync(null);

        Assert.Equal(UpdateNowResult.Done, result);
        var asked = Assert.Single(shell.Asked);
        Assert.Equal(Program, asked.Exe);
        Assert.Equal("--update-now 4242", asked.Arguments);
        Assert.Equal("C:\\Fake\\Install", asked.Directory);
        Assert.True(UpdateNowEntry.TryParse(asked.Arguments.Split(' '), out var pid));
        Assert.Equal(4242, pid);
    }

    [Fact]
    public async Task Nothing_of_the_stage_reaches_the_command_line()
    {
        var shell = new FakeShell();

        await new UnelevatedUpdateStarter(shell, () => Program, () => 7).StartAsync(Stage);

        var asked = Assert.Single(shell.Asked);
        Assert.DoesNotContain("stage", asked.Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("1.2.3", asked.Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("sha", asked.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shell_that_will_not_start_it_is_the_no_shell_refusal_and_is_logged()
    {
        var logged = new List<string>();
        var shell = new FakeShell { Answer = false, Detail = "no explorer window" };

        var result = await new UnelevatedUpdateStarter(shell, () => Program, () => 7, logged.Add).StartAsync(null);

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell), result);
        Assert.Contains(logged, line => line.Contains("no explorer window", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_shell_that_throws_is_the_no_shell_refusal_and_is_logged()
    {
        var logged = new List<string>();
        var shell = new FakeShell { Throws = new InvalidOperationException("com broke") };

        var result = await new UnelevatedUpdateStarter(shell, () => Program, () => 7, logged.Add).StartAsync(null);

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell), result);
        Assert.Contains(logged, line => line.Contains("com broke", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task An_unknown_program_path_asks_nobody_and_is_the_no_shell_refusal(string? path)
    {
        var shell = new FakeShell();

        var result = await new UnelevatedUpdateStarter(shell, () => path, () => 7).StartAsync(null);

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell), result);
        Assert.Empty(shell.Asked);
    }

    [Fact]
    public async Task A_path_that_cannot_be_read_is_the_no_shell_refusal_and_not_an_exception()
    {
        var shell = new FakeShell();

        var result = await new UnelevatedUpdateStarter(shell, () => throw new InvalidOperationException("no path"), () => 7).StartAsync(null);

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell), result);
        Assert.Empty(shell.Asked);
    }

    [Fact]
    public async Task An_elevated_window_whose_shell_could_not_be_asked_closes_nothing_and_says_so()
    {
        var closes = 0;
        var runner = 0;
        var hand = Make(new UnelevatedUpdateStarter(new FakeShell { Answer = false, Detail = "none" }, () => Program, () => 7), () => closes++, () => runner++);

        var result = await hand.TryNowAsync();

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell), result);
        Assert.Equal(0, closes);
        Assert.Equal(0, runner);
    }

    [Fact]
    public async Task An_elevated_window_whose_shell_took_the_request_closes_and_never_reaches_the_runner_itself()
    {
        var closes = 0;
        var runner = 0;
        var shell = new FakeShell();
        var hand = Make(new UnelevatedUpdateStarter(shell, () => Program, () => 7), () => closes++, () => runner++);

        var result = await hand.TryNowAsync();

        Assert.Equal(UpdateNowResult.Done, result);
        Assert.Equal(1, closes);
        Assert.Equal(0, runner);
        Assert.Single(shell.Asked);
    }

    [Fact]
    public async Task A_recording_in_an_elevated_window_still_stops_it_before_the_shell_is_asked()
    {
        var shell = new FakeShell();
        var hand = Make(new UnelevatedUpdateStarter(shell, () => Program, () => 7), () => { }, () => { }, RecordingActivity.Recording);

        Assert.Equal(UpdateNowResult.Refuse(UpdateNowRefusal.Recording), await hand.TryNowAsync());
        Assert.Empty(shell.Asked);
    }

    [Fact]
    public void The_no_shell_sentence_exists_in_both_languages_and_says_what_to_do()
    {
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            using var _ = Harness.Locale(language);
            var text = UpdateText.NowRefusalText(UpdateNowRefusal.ElevatedNoShell);

            Assert.False(SmokeText.IsPlaceholder(text));
            Assert.NotEmpty(text);
        }
    }

    // ---- the real shell wrapper with a fake COM part: the limit and the gate ----

    [Fact]
    public void A_start_that_ends_within_the_limit_is_reported_as_it_came_out()
    {
        var shell = new ExplorerUnelevatedShell(TimeSpan.FromMinutes(5), (_, _, _, gate) => gate.TryBeginExecute() ? (true, null) : (false, "abandoned"));

        Assert.True(shell.TryStart(Program, "--update-now 7", "C:\\Fake\\Install", out var detail));
        Assert.Equal(string.Empty, detail);

        var failing = new ExplorerUnelevatedShell(TimeSpan.FromMinutes(5), (_, _, _, _) => (false, "no desktop"));
        Assert.False(failing.TryStart(Program, "--update-now 7", "C:\\Fake\\Install", out var why));
        Assert.Equal("no desktop", why);

        var throwing = new ExplorerUnelevatedShell(TimeSpan.FromMinutes(5), (_, _, _, _) => throw new InvalidOperationException("com broke"));
        Assert.False(throwing.TryStart(Program, "--update-now 7", "C:\\Fake\\Install", out var thrown));
        Assert.Contains("com broke", thrown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_start_that_is_late_is_not_reported_as_made_and_never_goes_on_to_start_the_program()
    {
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var executed = false;
        var gateAnswer = true;
        var shell = new ExplorerUnelevatedShell(TimeSpan.Zero, (_, _, _, gate) =>
        {
            try
            {
                Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
                gateAnswer = gate.TryBeginExecute();
                if (gateAnswer)
                {
                    executed = true;
                }

                return (gateAnswer, gateAnswer ? null : "abandoned");
            }
            finally
            {
                finished.Set();
            }
        });

        Assert.False(shell.TryStart(Program, "--update-now 7", "C:\\Fake\\Install", out var detail));
        Assert.Equal("explorer-timeout", detail);

        // The slow explorer answers only now: the thread comes to the gate, finds the caller gone and does not ask explorer to start anything.
        release.Set();
        Assert.True(finished.Wait(TimeSpan.FromSeconds(30)));
        Assert.False(gateAnswer);
        Assert.False(executed);
    }

    [Fact]
    public void A_start_that_had_begun_and_is_still_not_over_after_the_second_limit_is_said_apart_from_the_first_timeout()
    {
        using var release = new ManualResetEventSlim();
        var gate = new ShellStartGate();
        Assert.True(gate.TryBeginExecute()); // the start has begun before the limit is looked at: no race with the thread
        var shell = new ExplorerUnelevatedShell(TimeSpan.Zero, (_, _, _, _) =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return (true, null);
        }, () => gate);

        Assert.False(shell.TryStart(Program, "--update-now 7", "C:\\Fake\\Install", out var detail));
        Assert.Equal("explorer-late", detail);
        release.Set();
    }

    [Fact]
    public async Task A_start_that_began_in_time_is_reported_as_made_even_when_explorer_is_slow_to_return()
    {
        using var begun = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var shell = new ExplorerUnelevatedShell(TimeSpan.FromSeconds(30), (_, _, _, gate) =>
        {
            Assert.True(gate.TryBeginExecute());
            begun.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
            return (true, null);
        });
        var answer = Task.Run(() => (Started: shell.TryStart(Program, "--update-now 7", "C:\\Fake\\Install", out var detail), Detail: detail));

        Assert.True(begun.Wait(TimeSpan.FromSeconds(30)));
        release.Set();

        Assert.True((await answer.WaitAsync(TimeSpan.FromSeconds(30))).Started);
    }

    [Fact]
    public void The_gate_gives_the_start_to_exactly_one_of_the_two_sides()
    {
        var first = new ShellStartGate();
        Assert.True(first.TryAbandon());
        Assert.False(first.TryBeginExecute());
        Assert.False(first.TryAbandon());

        var second = new ShellStartGate();
        Assert.True(second.TryBeginExecute());
        Assert.False(second.TryAbandon());
        Assert.False(second.TryBeginExecute());
    }

    private static UpdateHandOff Make(IElevatedUpdateStarter starter, Action close, Action runner, RecordingActivity recording = RecordingActivity.Idle) => new(
        () => (UpdateMode.Notify, Stage),
        () => new UpdateIdleFacts(1001, true, true, true, false, recording, false, true),
        () => GateHolders.Clear,
        (_, _) =>
        {
            runner();
            return ApplyHandOffResult.Yes;
        },
        _ => { },
        close,
        () => 1002,
        handOffPressed: (_, _) =>
        {
            runner();
            return ApplyHandOffResult.Yes;
        },
        elevated: starter,
        closed: () => true);

    private sealed class FakeShell : IUnelevatedShell
    {
        public bool Answer { get; set; } = true;

        public string Detail { get; set; } = string.Empty;

        public Exception? Throws { get; set; }

        public List<(string Exe, string Arguments, string Directory)> Asked { get; } = [];

        public bool TryStart(string exePath, string arguments, string workingDirectory, out string detail)
        {
            Asked.Add((exePath, arguments, workingDirectory));
            detail = Detail;
            return Throws is null ? Answer : throw Throws;
        }
    }
}
