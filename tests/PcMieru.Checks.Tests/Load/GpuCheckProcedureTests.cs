using System.Text.Json;
using System.Text.Json.Nodes;
using PcMieru.Checks.Load;
using PcMieru.Checks.Tests.Run;
using PcMieru.Core.Hardware.Sensors;
using Xunit;

namespace PcMieru.Checks.Tests.Load;

/// <summary>
/// A device that is lost on the first dispatch after the first read-back came back (a failure of the compute itself, not of the clock or the card's
/// temperature). The point in the run is named by what the run has done, not by a count of dispatches: how many dispatches calibration takes depends
/// on how fast the machine is, but the read-back always comes after the first measured batch.
/// </summary>
internal sealed class FaultingCompute(IGpuCompute inner) : IGpuCompute
{
    private int _readBacks;

    public int Elements => inner.Elements;

    public GpuDeviceIdentity Identity => inner.Identity;

    public GpuCallResult Dispatch(uint seed, uint iters, TimeSpan deadline) =>
        Volatile.Read(ref _readBacks) >= 1
            ? new GpuCallResult(GpuCallStatus.DeviceLost, unchecked((int)0x887A0005), 6, "Dispatch")
            : inner.Dispatch(seed, iters, deadline);

    public GpuCallResult ReadBack(int count, TimeSpan deadline, out uint[] values)
    {
        var call = inner.ReadBack(count, deadline, out values);
        if (call.Ok)
        {
            Interlocked.Increment(ref _readBacks);
        }

        return call;
    }

    public void Dispose() => inner.Dispose();
}

/// <summary>The real clock, except that a wait between two readings or two batches is cut to a few milliseconds: the order of the events is made by the fakes, so the pauses need not be real.</summary>
internal sealed class QuickWaitClock : ILoadClock
{
    private readonly RealLoadClock _real = new();

    public long Timestamp => _real.Timestamp;

    public TimeSpan Elapsed(long since) => _real.Elapsed(since);

    public bool WaitCancelled(TimeSpan wait, CancellationToken ct) => _real.WaitCancelled(wait < TimeSpan.FromMilliseconds(20) ? wait : TimeSpan.FromMilliseconds(20), ct);

    public IDisposable CallAfter(TimeSpan delay, Action callback) => _real.CallAfter(delay, callback);
}

/// <summary>A target source that runs out of memory while it lists: the selection thread must not take the process down with it.</summary>
internal sealed class OutOfMemoryGpuTargets : IGpuTargetSource
{
    public GpuTargetListing List() => throw new OutOfMemoryException("pretend");

    public GpuTargetResult Select(GpuLuid luid) => throw new OutOfMemoryException("pretend");
}

/// <summary>The cards of a pretend machine: the candidates a listing gives, and the one target a selection of the first of them gives.</summary>
internal sealed class FakeGpuTargets(GpuLoadTarget target, GpuLuid targetLuid, IReadOnlyList<GpuTargetCandidate> candidates) : IGpuTargetSource
{
    public GpuTargetListing List() => new(candidates, null);

    public GpuTargetResult Select(GpuLuid luid) =>
        luid.Equals(targetLuid) ? GpuTargetResult.Of(target) : GpuTargetResult.Refuse(GpuTargetRefusal.NotACandidate, "not listed");
}

/// <summary>A target source whose listing never returns until the test lets it: NVML or DXGI stuck inside the selection.</summary>
internal sealed class HungGpuTargets(ManualResetEventSlim gate) : IGpuTargetSource
{
    public int Lists { get; private set; }

    public GpuTargetListing List()
    {
        Lists++;
        gate.Wait();
        return new GpuTargetListing([], null);
    }

    public GpuTargetResult Select(GpuLuid luid) => GpuTargetResult.Refuse(GpuTargetRefusal.NotACandidate, "never asked");
}

/// <summary>
/// The GPU check as a procedure of the run framework (DESIGN-D 4, 7 step 4b), over WARP and fakes: no card of the machine, no NVML. Each outcome pins
/// the JSON of the rows that carry the judgment, and the result is validated, saved and read back through the history like any other kind's.
/// </summary>
[Trait("Category", "Warp")]
[Collection("Warp")]
public sealed class GpuCheckProcedureTests
{
    // The hang guard of a test that waits for a hand-off: it is never what a test measures.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly string[] Rows = ["gpu.safety", "gpu.adapter", "gpu.start_temperature", "gpu.peak_temperature", "gpu.compute_errors"];

    private static (GpuLoadTarget Target, GpuLuid Luid, GpuPciLocation Pci) Warp()
    {
        var ledger = new ComLedger();
        using var probe = D3D11Compute.Create(new WarpDeviceSource(), 4, ledger);
        var luid = probe.Identity.Luid;
        Assert.True(probe.Identity.IsSoftware, "WARP reports itself as a software adapter");
        var pci = new GpuPciLocation(0, 0, 0);
        return (new GpuLoadTarget("WARP", luid, pci, new NvmlHandle(IntPtr.Zero, 0), "WARP", "test"), luid, pci);
    }

    private static FakeGpuTargets OneCard(int candidates = 1)
    {
        var (target, luid, pci) = Warp();
        var list = new List<GpuTargetCandidate>();
        for (var i = 0; i < candidates; i++)
        {
            list.Add(new GpuTargetCandidate("WARP", new GpuLuid(luid.Low + (uint)i, luid.High), pci));
        }

        return new FakeGpuTargets(target, luid, list);
    }

    private static GpuLoadOptions Short(GpuLimits? limits = null) => new(TimeSpan.FromSeconds(20))
    {
        Groups = 16,
        TargetBatch = TimeSpan.FromMilliseconds(8),
        VerifyEvery = TimeSpan.FromMilliseconds(100),
        ExpectSoftware = true,
        Limits = limits ?? new GpuLoadOptions(TimeSpan.FromSeconds(20)).Limits,
    };

    private static GpuTemperatureSample Cool(int call) => GpuTemperatureSample.Of(50);

    private static GpuCheckSeams Seams(IGpuSession session, IGpuTargetSource targets, GpuLimits? limits = null, ILoadClock? clock = null) =>
        new(session, clock ?? new RealLoadClock(), targets, new GpuRetryLatch()) { Options = _ => Short(limits) };

    private static Task<CheckRun> Go(RunRig rig, GpuCheckSeams seams, CancellationToken ct = default, string? adapter = null) =>
        new CheckRunner(rig.Services, [new GpuCheckProcedure(seams)]).RunAsync(new CheckRequest(CheckKind.Gpu, TimeSpan.FromSeconds(30), false, adapter), null, ct);

    /// <summary>The outcome, the failure code, the notes and the judged rows of a run, as the compact JSON they are saved as.</summary>
    private static string Pin(CheckRun run)
    {
        using var document = JsonDocument.Parse(CheckJson.Serialize(run.Result));
        var root = document.RootElement;
        var items = root.GetProperty("items").EnumerateArray().Where(i => Rows.Contains(i.GetProperty("id").GetString())).Select(static i => i.GetRawText());
        return $"outcome={root.GetProperty("outcome").GetString()} failure={run.FailureCode ?? "-"} notes={root.GetProperty("notes").GetRawText()} items=[{string.Join(",", items)}]";
    }

    private static void Same(string expected, string actual) => Assert.True(expected == actual, "ACTUAL<<" + actual + ">>");

    private static async Task<CheckRun> Saved(RunRig rig, CheckRun run)
    {
        Assert.True(run.IsSaved, "the run is saved whatever its outcome");
        Assert.Empty(CheckResultValidator.Validate(run.Result));
        var back = await rig.ReadBackAsync(run.Result.RunId);
        Assert.NotNull(back);
        Assert.Equal(CheckKind.Gpu, back.Kind);
        Assert.Equal(run.Result.Items.Select(static i => i.Id), back.Items.Select(static i => i.Id));
        Assert.Equal(CheckJson.Serialize(run.Result), CheckJson.Serialize(back));
        return run;
    }

    // ---- a start that is refused is a completed run with a reason, never a pass ----

    [Fact]
    public async Task Too_hot_at_the_start_is_a_completed_run_that_says_so_and_is_saved()
    {
        using var rig = new RunRig();
        var run = await Saved(rig, await Go(rig, Seams(new WarpSession(_ => GpuTemperatureSample.Of(78)), OneCard())));

        Assert.Equal(CheckOutcome.Completed, run.Result.Outcome);
        Same("""outcome=completed failure=- notes=[] items=[{"id":"gpu.safety","value":false,"unit":null,"verdict":"caution","source":"load","reason":null,"evidence":{"code":"gpu_start_hot"}},{"id":"gpu.adapter","value":"WARP","unit":null,"verdict":"info","source":"dxgi","reason":null},{"id":"gpu.compute_errors","value":null,"unit":"count","verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.start_temperature","value":78,"unit":"°C","verdict":"info","source":"nvml","reason":null},{"id":"gpu.peak_temperature","value":null,"unit":"°C","verdict":"unavailable","source":"nvml","reason":"partial"}]""", Pin(run));
    }

    [Fact]
    public async Task No_NVIDIA_card_is_a_refusal_with_no_load()
    {
        using var rig = new RunRig();
        var session = new WarpSession(Cool);
        var run = await Saved(rig, await Go(rig, Seams(session, OneCard(0))));

        Assert.Equal(0, session.Creates);
        Same("""outcome=completed failure=- notes=[] items=[{"id":"gpu.safety","value":null,"unit":null,"verdict":"unavailable","source":"load","reason":"unsupported","evidence":{"code":"gpu_target_unavailable"}},{"id":"gpu.adapter","value":null,"unit":null,"verdict":"info","source":"dxgi","reason":"unsupported"},{"id":"gpu.compute_errors","value":null,"unit":"count","verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.start_temperature","value":null,"unit":"°C","verdict":"info","source":"nvml","reason":"partial"},{"id":"gpu.peak_temperature","value":null,"unit":"°C","verdict":"unavailable","source":"nvml","reason":"partial"}]""", Pin(run));
    }

    [Fact]
    public async Task Two_cards_and_no_choice_is_a_refusal_and_a_named_card_is_run()
    {
        using var rig = new RunRig();
        var session = new WarpSession(Cool);
        var run = await Saved(rig, await Go(rig, Seams(session, OneCard(2))));
        Assert.Equal(0, session.Creates);
        Same("""outcome=completed failure=- notes=[] items=[{"id":"gpu.safety","value":null,"unit":null,"verdict":"unavailable","source":"load","reason":"error","evidence":{"code":"gpu_target_mismatch"}},{"id":"gpu.adapter","value":null,"unit":null,"verdict":"info","source":"dxgi","reason":"unsupported"},{"id":"gpu.compute_errors","value":null,"unit":"count","verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.start_temperature","value":null,"unit":"°C","verdict":"info","source":"nvml","reason":"partial"},{"id":"gpu.peak_temperature","value":null,"unit":"°C","verdict":"unavailable","source":"nvml","reason":"partial"}]""", Pin(run));

        // The same two cards with the card named: the named one is run (a stop of the caller ends it at once; only the choice is under test).
        var (_, luid, _) = Warp();
        using var cts = new CancellationTokenSource();
        var chosen = new WarpSession(Cool, c => new DecoratedCompute(c) { OnDispatch = n => { if (n == 3) { cts.Cancel(); } } });
        var named = await Go(rig, Seams(chosen, OneCard(2)), cts.Token, luid.Text);
        Assert.Equal(1, chosen.Creates);
        Assert.Equal(CheckOutcome.Stopped, named.Result.Outcome);
    }

    // ---- a run that was stopped keeps what it found, and none of it is whole ----

    [Fact]
    public async Task A_stop_by_the_user_is_a_stopped_run_with_partial_rows()
    {
        using var rig = new RunRig();
        using var cts = new CancellationTokenSource();

        // The stop comes with the first read-back: values were checked by then (compute_errors is 0, not "none"), however many dispatches calibration took.
        var session = new WarpSession(Cool, c => new DecoratedCompute(c) { OnReadBack = n => { if (n == 1) { cts.Cancel(); } } });
        var run = await Saved(rig, await Go(rig, Seams(session, OneCard()), cts.Token));

        Assert.Equal(CheckOutcome.Stopped, run.Result.Outcome);
        Assert.Null(run.FailureCode);
        Assert.Equal(session.Ledger!.Acquired, session.Ledger.Released);
        Same("""outcome=stopped failure=- notes=[] items=[{"id":"gpu.safety","value":null,"unit":null,"verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.adapter","value":"WARP","unit":null,"verdict":"info","source":"dxgi","reason":null},{"id":"gpu.compute_errors","value":0,"unit":"count","verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.start_temperature","value":50,"unit":"°C","verdict":"info","source":"nvml","reason":null},{"id":"gpu.peak_temperature","value":50,"unit":"°C","verdict":"unavailable","source":"nvml","reason":"partial"}]""", Pin(run));
    }

    [Fact]
    public async Task Eighty_three_degrees_stops_the_run_and_the_peak_is_kept_as_a_check()
    {
        using var rig = new RunRig();

        // The order is made by the fakes, not by the clock. Readings 1 and 2 are the start checks (50). The watch's first reading (3) is held until the
        // first dispatch has started, and is a missing one: that holds back every new dispatch, so no second batch and no answer check can begin. The
        // watch then reads again (4); the owner thread, held inside the first dispatch until that read is asked for, is let go, and the answer is 84.
        // So the stop always comes with exactly one dispatch made (the peak is kept) and no value checked (compute_errors is none).
        using var firstDispatch = new ManualResetEventSlim(false);
        using var secondReading = new ManualResetEventSlim(false);
        var session = new WarpSession(
            call =>
            {
                if (call <= 2)
                {
                    return GpuTemperatureSample.Of(50);
                }

                if (call == 3)
                {
                    firstDispatch.Wait(TimeSpan.FromSeconds(20));
                    return GpuTemperatureSample.Failed(3);
                }

                secondReading.Set();
                return GpuTemperatureSample.Of(84);
            },
            c => new DecoratedCompute(c) { OnDispatch = n => { if (n == 1) { firstDispatch.Set(); secondReading.Wait(TimeSpan.FromSeconds(20)); } } });
        var generous = new GpuLimits(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1.5), TimeSpan.FromMilliseconds(250));
        var run = await Saved(rig, await Go(rig, Seams(session, OneCard(), generous, new QuickWaitClock())));

        Assert.Equal(CheckOutcome.Stopped, run.Result.Outcome);
        Assert.Null(run.FailureCode);
        Same("""outcome=stopped failure=- notes=[] items=[{"id":"gpu.safety","value":false,"unit":null,"verdict":"check","source":"load","reason":"partial","evidence":{"code":"gpu_thermal_stop"}},{"id":"gpu.adapter","value":"WARP","unit":null,"verdict":"info","source":"dxgi","reason":null},{"id":"gpu.compute_errors","value":null,"unit":"count","verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.start_temperature","value":50,"unit":"°C","verdict":"info","source":"nvml","reason":null},{"id":"gpu.peak_temperature","value":84,"unit":"°C","verdict":"check","source":"nvml","reason":"partial"}]""", Pin(run));
    }

    [Fact]
    public async Task A_value_the_card_got_wrong_is_found_and_the_run_is_stopped_with_the_count()
    {
        using var rig = new RunRig();
        var session = new WarpSession(Cool, c => new DecoratedCompute(c) { OnValues = v => { v[3] ^= 1; return v; } });
        var run = await Saved(rig, await Go(rig, Seams(session, OneCard())));

        Assert.Equal(CheckOutcome.Stopped, run.Result.Outcome);
        Assert.Null(run.FailureCode);
        Same("""outcome=stopped failure=- notes=[] items=[{"id":"gpu.safety","value":null,"unit":null,"verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.adapter","value":"WARP","unit":null,"verdict":"info","source":"dxgi","reason":null},{"id":"gpu.compute_errors","value":1,"unit":"count","verdict":"check","source":"load","reason":"partial","evidence":{"code":"compute_mismatch"}},{"id":"gpu.start_temperature","value":50,"unit":"°C","verdict":"info","source":"nvml","reason":null},{"id":"gpu.peak_temperature","value":50,"unit":"°C","verdict":"unavailable","source":"nvml","reason":"partial"}]""", Pin(run));
    }

    // ---- a failure of the compute is a failed run that still keeps its rows ----

    [Fact]
    public async Task A_device_that_is_lost_is_a_failed_run_with_the_code_and_the_rows_it_had()
    {
        using var rig = new RunRig();
        var session = new WarpSession(Cool, c => new FaultingCompute(c));
        var run = await Saved(rig, await Go(rig, Seams(session, OneCard())));

        Assert.Equal(CheckOutcome.Failed, run.Result.Outcome);
        Assert.Equal(CheckRunFailureCodes.GpuComputeFailed, run.FailureCode);
        Same("""outcome=failed failure=gpu_compute_failed notes=[] items=[{"id":"gpu.safety","value":false,"unit":null,"verdict":"check","source":"load","reason":"partial","evidence":{"code":"gpu_device_lost"}},{"id":"gpu.adapter","value":"WARP","unit":null,"verdict":"info","source":"dxgi","reason":null},{"id":"gpu.compute_errors","value":0,"unit":"count","verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.start_temperature","value":50,"unit":"°C","verdict":"info","source":"nvml","reason":null},{"id":"gpu.peak_temperature","value":50,"unit":"°C","verdict":"unavailable","source":"nvml","reason":"partial"}]""", Pin(run));
    }

    [Fact]
    public async Task A_shutdown_that_is_not_confirmed_is_a_failed_run_with_the_fixed_note()
    {
        using var rig = new RunRig();
        using var hang = new ManualResetEventSlim(false);

        // The call that never returns is the first dispatch after the first read-back, so values were checked before it (compute_errors is 0) on any machine.
        using var verified = new ManualResetEventSlim(false);
        var session = new WarpSession(Cool, c => new DecoratedCompute(c) { OnReadBack = _ => verified.Set(), OnDispatch = _ => { if (verified.IsSet) { hang.Wait(); } } });
        var limits = new GpuLimits(TimeSpan.FromMilliseconds(600), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50));
        try
        {
            var run = await Saved(rig, await Go(rig, Seams(session, OneCard(), limits)));

            Assert.Equal(CheckOutcome.Failed, run.Result.Outcome);
            Assert.Equal(CheckRunFailureCodes.GpuComputeFailed, run.FailureCode);
            Assert.Contains(CheckNotes.GpuShutdownUnconfirmed, run.Result.Notes);
            Same("""outcome=failed failure=gpu_compute_failed notes=["gpu.shutdown_unconfirmed"] items=[{"id":"gpu.safety","value":false,"unit":null,"verdict":"caution","source":"load","reason":"partial","evidence":{"code":"gpu_device_timeout"}},{"id":"gpu.adapter","value":"WARP","unit":null,"verdict":"info","source":"dxgi","reason":null},{"id":"gpu.compute_errors","value":0,"unit":"count","verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.start_temperature","value":50,"unit":"°C","verdict":"info","source":"nvml","reason":null},{"id":"gpu.peak_temperature","value":50,"unit":"°C","verdict":"unavailable","source":"nvml","reason":"partial"}]""", Pin(run));
        }
        finally
        {
            hang.Set();
        }

        Assert.True(SpinWait.SpinUntil(() => session.Ledger!.Acquired == session.Ledger.Released, TimeSpan.FromSeconds(5)), "the owner thread released everything once the call came back");
    }

    // ---- a save that fails does not lose the result ----

    [Fact]
    public async Task A_save_that_fails_keeps_the_result_and_says_it_was_not_saved()
    {
        using var rig = new RunRig();
        rig.HistoryFaults.CreateNewFault = _ => new IOException("disk full");
        var run = await Go(rig, Seams(new WarpSession(_ => GpuTemperatureSample.Of(78)), OneCard()));

        Assert.False(run.IsSaved);
        Assert.NotEqual(CheckSaveStatus.Saved, run.Save.Status);
        Assert.Equal(CheckOutcome.Completed, run.Result.Outcome);
        Assert.Empty(CheckResultValidator.Validate(run.Result));
        Assert.Null(await rig.ReadBackAsync(run.Result.RunId));
        Same("""outcome=completed failure=- notes=[] items=[{"id":"gpu.safety","value":false,"unit":null,"verdict":"caution","source":"load","reason":null,"evidence":{"code":"gpu_start_hot"}},{"id":"gpu.adapter","value":"WARP","unit":null,"verdict":"info","source":"dxgi","reason":null},{"id":"gpu.compute_errors","value":null,"unit":"count","verdict":"unavailable","source":"load","reason":"partial"},{"id":"gpu.start_temperature","value":78,"unit":"°C","verdict":"info","source":"nvml","reason":null},{"id":"gpu.peak_temperature","value":null,"unit":"°C","verdict":"unavailable","source":"nvml","reason":"partial"}]""", Pin(run));
    }

    // ---- the gate ----

    [Fact]
    public void The_public_runner_has_the_check_while_the_gate_is_open_a_closed_one_does_not_and_a_runner_given_the_procedure_does()
    {
        using var rig = new RunRig();

        Assert.True(CheckFeatures.GpuLoadOpen);
        Assert.Contains(CheckKind.Gpu, new CheckRunner(rig.Services).SupportedKinds);
        Assert.DoesNotContain(CheckKind.Gpu, CheckRunner.ForGate(rig.Services, gpuOpen: false).SupportedKinds);
        Assert.Contains(CheckKind.Gpu, new CheckRunner(rig.Services, [new GpuCheckProcedure(Seams(new WarpSession(Cool), OneCard()))]).SupportedKinds);
    }

    // ---- the request names a card only in the spelling of the list ----

    [Fact]
    public void An_adapter_ID_round_trips_and_belongs_to_the_gpu_check_only()
    {
        var (_, luid, _) = Warp();

        Assert.True(GpuLuid.TryParse(luid.Text, out var back));
        Assert.Equal(luid, back);
        Assert.False(GpuLuid.TryParse("WARP", out _));
        Assert.False(GpuLuid.TryParse(null, out _));
        Assert.Null(new CheckRequest(CheckKind.Gpu, null, false, luid.Text).Problem);
        Assert.NotNull(new CheckRequest(CheckKind.Gpu, null, false, "WARP").Problem);
        Assert.NotNull(new CheckRequest(CheckKind.Cpu, null, false, luid.Text).Problem);
    }

    // ---- histories read both ways ----

    [Fact]
    public async Task The_v06_histories_still_read_next_to_the_gpu_runs_that_are_saved_now()
    {
        using var rig = new RunRig();
        foreach (var (_, sample) in Samples.All)
        {
            Kit.Put(rig.HistoryRoot, sample);
        }

        await Saved(rig, await Go(rig, Seams(new WarpSession(_ => GpuTemperatureSample.Of(78)), OneCard())));

        var page = await CheckHistory.OpenReadOnly(rig.HistoryRoot).ListAsync(Kit.All, CancellationToken.None);

        Assert.Equal(5, page.Entries.Count);
        Assert.Empty(page.Warnings);
        Assert.Contains(CheckKind.Gpu, page.Entries.Select(static e => e.Kind));
    }

    [Fact]
    public async Task A_reader_that_does_not_know_a_row_or_the_kind_skips_it_and_the_reader_that_does_reads_it()
    {
        using var rig = new RunRig();
        var run = await Saved(rig, await Go(rig, Seams(new WarpSession(_ => GpuTemperatureSample.Of(78)), OneCard())));
        var json = CheckJson.Serialize(run.Result);

        // A newer reader: the strict and the tolerant read give the same result.
        Assert.Equal(json, CheckJson.Serialize(CheckJson.Deserialize(json)));
        Assert.Equal(json, CheckJson.Serialize(CheckJson.Read(json, CheckReadMode.Tolerant).Result));

        // An older reader that meets a row it does not know (a later version's) skips that row and reads the rest.
        var node = JsonNode.Parse(json)!;
        var items = node["items"]!.AsArray();
        var template = items.First(static i => i!["verdict"]!.GetValue<string>() == "info")!;
        var extra = JsonNode.Parse(template.ToJsonString())!;
        extra["id"] = "gpu.future_row";
        items.Add(extra);
        node["counts"]!["info"] = node["counts"]!["info"]!.GetValue<int>() + 1;
        var withFuture = CheckJson.Read(node.ToJsonString(), CheckReadMode.Tolerant);
        Assert.Equal(run.Result.Items.Select(static i => i.Id), withFuture.Result.Items.Select(static i => i.Id));

        // An older reader that does not know the kind at all does not read the result, and says so (the history lists it as a warning, not as a crash).
        var future = JsonNode.Parse(json)!;
        future["kind"] = "gpu_future";
        Assert.False(CheckJson.TryRead(future.ToJsonString(), CheckReadMode.Tolerant, out _, out var error));
        Assert.NotNull(error);
    }

    // ---- the selection of the card is bounded too ----

    [Fact]
    public async Task A_selection_that_never_returns_is_a_refusal_after_the_bound_and_the_process_is_retired()
    {
        using var rig = new RunRig();
        using var gate = new ManualResetEventSlim(false);
        var hung = new HungGpuTargets(gate);
        var session = new WarpSession(Cool);
        var seams = Seams(session, hung) with { SelectBound = TimeSpan.FromMilliseconds(100) };
        try
        {
            var run = await Saved(rig, await Go(rig, seams));
            Assert.Equal(CheckOutcome.Completed, run.Result.Outcome);
            Assert.Equal(0, session.Creates);
            Assert.True(seams.Latch.Retired);
            var safety = run.Result.Items.Single(static i => i.Id == "gpu.safety");
            Assert.Equal(ItemVerdict.Unavailable, safety.Verdict);
            Assert.Equal(CheckReason.Timeout, safety.Reason);
            Assert.Equal(CheckEvidenceCode.GpuTargetUnavailable, safety.Evidence?.Code);

            // The next run in this process is not tried: the library that did not answer is not asked again.
            var second = await Saved(rig, await Go(rig, seams));
            Assert.Equal(1, hung.Lists);
            Assert.Equal(CheckEvidenceCode.GpuDeviceTimeout, second.Result.Items.Single(static i => i.Id == "gpu.safety").Evidence?.Code);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task A_stop_while_the_card_is_being_looked_for_waits_for_the_selection_until_the_bound_runs_out_and_retires_one_that_is_still_inside_the_library()
    {
        using var rig = new RunRig();
        using var gate = new ManualResetEventSlim(false);
        using var cts = new CancellationTokenSource();
        var hung = new HungGpuTargets(gate);
        var seams = Seams(new WarpSession(Cool), hung) with { SelectBound = TimeSpan.FromSeconds(2) };
        try
        {
            var running = Go(rig, seams, cts.Token);
            Assert.True(SpinWait.SpinUntil(() => hung.Lists == 1, TimeSpan.FromSeconds(10)), "the selection began");
            cts.Cancel();
            var run = await running.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(CheckOutcome.Stopped, run.Result.Outcome);
            Assert.True(seams.Latch.Retired, "the stop waited out the bound and the selection thread is still in the library, so no second one may enter it");
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task A_stop_while_the_card_is_being_looked_for_does_not_retire_a_selection_that_comes_back_at_once()
    {
        using var rig = new RunRig();
        using var gate = new ManualResetEventSlim(false);
        using var cts = new CancellationTokenSource();
        var hung = new HungGpuTargets(gate);
        var seams = Seams(new WarpSession(Cool), hung) with { SelectBound = TimeSpan.FromSeconds(20) };
        var running = Go(rig, seams, cts.Token);
        Assert.True(SpinWait.SpinUntil(() => hung.Lists == 1, Patience), "the selection began");
        cts.Cancel();
        gate.Set(); // it answers while the stop is still waiting for the rest of the bound
        var run = await running.WaitAsync(Patience);
        Assert.Equal(CheckOutcome.Stopped, run.Result.Outcome);
        Assert.False(seams.Latch.Retired, "a stop that met a selection that was only slow is not a hung library");
    }

    [Fact]
    public async Task A_stop_while_the_card_is_being_looked_for_does_not_retire_a_selection_that_is_slow_but_still_inside_the_bound()
    {
        using var rig = new RunRig();
        using var gate = new ManualResetEventSlim(false);
        using var cts = new CancellationTokenSource();
        var hung = new HungGpuTargets(gate);

        // The selection is "hung" only after the bound (from its own start): one that answers at 1.5 s of a 5 s bound is a slow library, not a hung one.
        var seams = Seams(new WarpSession(Cool), hung) with { SelectBound = TimeSpan.FromSeconds(5) };
        var running = Go(rig, seams, cts.Token);
        Assert.True(SpinWait.SpinUntil(() => hung.Lists == 1, Patience), "the selection began");
        cts.Cancel();
        var release = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1500));
            gate.Set();
        });
        try
        {
            var run = await running.WaitAsync(Patience);
            Assert.Equal(CheckOutcome.Stopped, run.Result.Outcome);
            Assert.False(seams.Latch.Retired, "a selection that comes back inside the bound is only slow, however soon after the stop it does");
        }
        finally
        {
            await release; // the release task touches the gate: it ends before the gate is disposed
        }
    }

    [Fact]
    public async Task A_selection_that_runs_out_of_memory_is_thrown_on_the_callers_thread_and_does_not_end_the_process()
    {
        using var rig = new RunRig();
        var seams = Seams(new WarpSession(Cool), new OutOfMemoryGpuTargets());

        await Assert.ThrowsAsync<OutOfMemoryException>(() => Go(rig, seams).WaitAsync(Patience));
    }
}
