using PcMieru.Core.Collection;
using PcMieru.Core.Reporting;

namespace PcMieru.Core.Tests.Collection;

/// <summary>
/// One sampler, two consumers (B.md section 7): while the front end's loop is running a report reads the loop's history and
/// never samples the source itself, because two callers on one source shorten each other's deltas. Without a running loop
/// (pcmi, MCP, a paused window) the window samples for itself, as before.
/// </summary>
public sealed class ReportFromLoopTests
{
    private static readonly IObservationEngine Engine = new ObservationEngine();

    private static bool InLoop(SamplerLoop loop, Snapshot snapshot) => loop.History.Any(h => ReferenceEquals(h, snapshot));

    [Fact]
    public void Observation_and_report_use_historical_rates_and_the_latest_process_identity()
    {
        var start = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
        var baseline = FakeSnapshots.Create(start, tick: 0);
        var template = FakeSnapshots.Create(start, tick: 1);
        var oldProcess = template.Processes.First(p => p.Key.Pid != 0) with
        {
            Name = "old.exe",
            CpuPercent = Value.Ok(90.0, "test"),
            IoReadBytesPerSec = Value.Ok(99_000.0, "test"),
        };
        var latestProcess = oldProcess with
        {
            Key = new ProcessKey(oldProcess.Key.Pid, oldProcess.Key.CreateTime + 1),
            Name = "new.exe",
            CpuPercent = Value.Ok(40.0, "test"),
            IoReadBytesPerSec = Value.Ok(10_000.0, "test"),
        };

        Snapshot Frame(int n, ProcessInfo process) => template with
        {
            TakenAtUtc = start.AddSeconds(n),
            WindowStartUtc = start.AddSeconds(n - 1),
            System = template.System with
            {
                Cpu = template.System.Cpu with
                {
                    TotalPercent = Value.Ok(10.0 + n, "test"),
                    PerLogicalPercent = [Value.Ok(99.0, "test"), Value.Ok(5.0, "test")],
                },
                Disks = [new DiskInfo("x", "x", Value.Ok(95.0, "test"), Value.Ok(n * 100.0, "test"),
                    Value.Ok(0.0, "test"), Value.Ok(n * 10.0, "test"))],
            },
            Processes = [process],
        };

        var latest = Frame(5, latestProcess);
        var history = new[] { baseline, Frame(1, oldProcess), Frame(2, oldProcess), Frame(3, oldProcess), Frame(4, oldProcess), latest };
        var report = ObservationRun.Summarize(latest, history, Engine, null);
        Assert.Equal([latestProcess], report.TopProcesses);
        var core = Assert.Single(report.Observations, o => o.Id == "cpu.singleCoreSaturated");
        Assert.Equal([latestProcess.Key], core.Processes);
        Assert.Contains(core.Evidence, e => e.Metric == "cpu.total" && e.Value == "13");
        var disk = Assert.Single(report.Observations, o => o.Id == "disk.busy:x");
        Assert.Equal("new.exe", disk.Args["top"]);
        Assert.Contains(disk.Evidence, e => e.Metric == "disk.readBytesPerSec" && e.Value == "300");
        Assert.Contains(disk.Evidence, e => e.Metric == "disk.responseMs" && e.Value == "30");
    }

    [Fact]
    public async Task A_running_loop_supplies_the_window_and_nobody_else_samples_the_source()
    {
        using var rig = new LoopRig(); // a 40 ms beat
        var taken = 0;
        rig.Loop.Sampled += _ => Interlocked.Increment(ref taken);
        rig.Loop.Start();
        await rig.ParkedAsync(1, 40);

        var run = ObservationRun.RunAsync(rig.Source, Engine, TimeSpan.FromMilliseconds(300), null, CancellationToken.None, rig.Loop);
        await rig.ParkedAsync(1, 40, 300); // the window's own timer (300) beside the loop's beat (40)
        for (var call = 2; call <= 7; call++)
        {
            await rig.StepAsync(call, call * 40, 300);
        }

        await rig.StepAsync(8, 300, 320); // the last beat inside the window is at 280; the loop's next one (320) is after it ends
        rig.Clock.AdvanceToNextTimer(); // 300: the window ends
        var (history, summary) = await run.WaitAsync(Pulse.SafetyNet);
        await rig.Loop.StopAsync();

        Assert.Equal(8, history.Count); // the samples at 0, 40, ... 280 of a 300 ms window at a 40 ms beat
        Assert.All(history, s => Assert.True(InLoop(rig.Loop, s), "a snapshot that did not come from the loop"));
        Assert.Equal(taken, rig.Source.Calls); // every call on the source was the loop's own
        Assert.Equal(1, rig.Source.PeakConcurrency);
        Assert.True(history.Zip(history.Skip(1)).All(pair => pair.Second.IntervalMs == pair.First.IntervalMs + 1), "the window is a run of consecutive samples");
        Assert.Equal(history[^1].IntervalMs, summary.IntervalMs); // the summary describes the newest sample
    }

    [Fact]
    public async Task A_loop_that_was_never_started_leaves_the_window_to_sample_for_itself()
    {
        using var rig = new LoopRig();

        var run = ObservationRun.RunAsync(rig.Source, Engine, TimeSpan.FromMilliseconds(100), null, CancellationToken.None, rig.Loop);
        await rig.ParkedAsync(1, 100); // the window took its first sample and now waits its 100 ms
        rig.Clock.AdvanceToNextTimer();
        var (history, _) = await run.WaitAsync(Pulse.SafetyNet);

        Assert.Equal(2, history.Count);
        Assert.Equal(rig.Source.Calls, history.Count);
        Assert.Empty(rig.Loop.History);
    }

    [Fact]
    public async Task Without_any_loop_the_window_samples_for_itself_as_before()
    {
        using var rig = new LoopRig();

        var run = ObservationRun.RunAsync(rig.Source, Engine, TimeSpan.FromMilliseconds(100), null, CancellationToken.None, time: rig.Clock);
        await rig.ParkedAsync(1, 100);
        rig.Clock.AdvanceToNextTimer();
        var (history, _) = await run.WaitAsync(Pulse.SafetyNet);

        Assert.Equal(2, history.Count);
        Assert.Equal(rig.Source.Calls, history.Count);
    }

    [Fact]
    public async Task A_paused_loop_takes_nothing_new_so_the_window_samples_for_itself()
    {
        using var rig = new LoopRig();
        rig.Loop.Start();
        await rig.ParkedAsync(1, 40);
        rig.Control.Paused = true;
        await rig.StepAsync(1, 290); // at the end of its 40 ms wait the loop sees the pause and rests one 250 ms slice
        var before = rig.Source.Calls;

        var run = ObservationRun.RunAsync(rig.Source, Engine, TimeSpan.FromMilliseconds(100), null, CancellationToken.None, rig.Loop);
        await rig.ParkedAsync(before + 1, 140, 290); // the window took its first sample itself and waits its 100 ms beside the loop's slice
        rig.Clock.AdvanceToNextTimer();
        var (history, _) = await run.WaitAsync(Pulse.SafetyNet);

        Assert.Equal(2, history.Count);
        Assert.Equal(history.Count, rig.Source.Calls - before);
        Assert.All(history, s => Assert.False(InLoop(rig.Loop, s)));
    }

    [Fact]
    public async Task A_beat_longer_than_the_window_gets_one_sample_asked_for_instead_of_a_long_wait()
    {
        using var rig = new LoopRig(interval: TimeSpan.FromSeconds(30));
        rig.Loop.Start();
        await rig.ParkedAsync(1, 250);

        var run = ObservationRun.RunAsync(rig.Source, Engine, TimeSpan.FromMilliseconds(100), null, CancellationToken.None, rig.Loop);
        await rig.ParkedAsync(1, 100, 250); // the window's 100 ms beside the loop's slice
        rig.Clock.AdvanceToNextTimer(); // the window is up and the next beat is 30 s away: it asks for a sample instead of waiting for it
        var (history, _) = await run.WaitAsync(Pulse.SafetyNet);

        Assert.Equal(TimeSpan.FromMilliseconds(100), rig.Clock.Elapsed); // only the window's own 100 ms went by
        Assert.Equal(2, history.Count); // the one that was latest, and the one that was asked for
        Assert.Equal(2, rig.Source.Calls);
        Assert.All(history, s => Assert.True(InLoop(rig.Loop, s)));
    }

    [Fact]
    public async Task A_stuck_loop_is_given_the_timeout_and_then_the_window_samples_for_itself()
    {
        using var rig = new LoopRig();
        rig.Loop.Start();
        await rig.ParkedAsync(1, 40);
        rig.Source.Hold = new TaskCompletionSource();
        rig.Clock.AdvanceToNextTimer(); // 40: the loop's next sample starts and blocks
        await rig.UntilAsync(() => rig.Source.Held == 1, "the loop's next sample to block");
        rig.Source.Hold = null; // what the window samples itself must not block

        var run = ObservationRun.RunAsync(rig.Source, Engine, TimeSpan.FromMilliseconds(50), null, CancellationToken.None, rig.Loop, TimeSpan.FromMilliseconds(300));
        await rig.ParkedAsync(2, 90); // the window waits its 50 ms (from 40) on a loop that is stuck
        rig.Clock.AdvanceToNextTimer();
        await rig.ParkedAsync(2, 390); // it asked for a sample and gives the loop 300 ms; it has not sampled for itself
        rig.Clock.AdvanceToNextTimer();
        await rig.ParkedAsync(3, 440); // the loop did not answer: the window takes a sample itself and waits its 50 ms
        rig.Clock.AdvanceToNextTimer();
        var (history, _) = await run.WaitAsync(Pulse.SafetyNet);

        Assert.Equal(TimeSpan.FromMilliseconds(440), rig.Clock.Elapsed); // 40 to the stuck sample, 50 + 300 waiting on the loop, 50 on its own
        Assert.Equal(2, history.Count);
        Assert.All(history, s => Assert.False(InLoop(rig.Loop, s)));
    }

    [Fact]
    public async Task The_report_builder_and_insights_hand_the_loop_to_the_window()
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        using var rig = new LoopRig(interval: TimeSpan.FromMilliseconds(200));
        var taken = 0;
        rig.Loop.Sampled += _ => Interlocked.Increment(ref taken);
        var reports = new ReportBuilder(rig.Source, services.Observations, services.Hardware, services.StorageHealth, services.Redactor, () => rig.Clock.GetUtcNow().UtcDateTime, rig.Loop);
        var insights = new Insights(rig.Source, services.ProcessDetails, services.Hardware, services.StorageHealth, services.Observations, reports, TimeSpan.FromSeconds(1), rig.Loop);
        rig.Loop.Start();
        await rig.ParkedAsync(1, 200);

        // The zero-length report asks for a fresh sample at the current clock time.
        var report = await reports.BuildAsync(new ReportOptions(DurationSec: 0, IncludeHardware: false, IncludeStorageHealth: false))
            .WaitAsync(Pulse.SafetyNet);
        await rig.ParkedAsync(2, 200);

        var run = insights.DiagnoseAsync(TimeSpan.FromMilliseconds(150));
        await rig.ParkedAsync(2, 150, 200);
        rig.Clock.AdvanceToNextTimer(); // the diagnosis ends before the next beat and asks for a fresh sample
        var diagnosis = await run.WaitAsync(Pulse.SafetyNet);
        await rig.Loop.StopAsync().WaitAsync(Pulse.SafetyNet);

        Assert.NotNull(report.Summary);
        Assert.NotNull(diagnosis.Summary);
        Assert.Equal(taken, rig.Source.Calls);
        Assert.Equal(1, rig.Source.PeakConcurrency);
    }

    [Fact]
    public async Task The_services_own_one_loop_on_the_shared_settings_and_stop_it_when_they_go()
    {
        SamplerLoop loop;
        Task completion;
        using (var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }))
        {
            loop = services.Sampler;
            Assert.Same(services.Get<ISamplerControl>(), loop.Control);
            Assert.False(loop.Running); // creating the services starts nothing; the GUI starts it

            loop.Start();
            Assert.True(loop.Running);
            completion = loop.Completion;
        }

        // Disposal requests cancellation; the worker can exit after Dispose's bounded wait.
        await completion.WaitAsync(Pulse.SafetyNet);
        Assert.False(loop.Running);
    }
}
