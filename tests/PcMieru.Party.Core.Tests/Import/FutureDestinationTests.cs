using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Party.Game;
using PcMieru.Party.Import;

namespace PcMieru.Party.Core.Tests.Import;

/// <summary>
/// Opus audit of Party (finding 1): a state.json with SaveVersion above the one this program knows is a save the program can read but must not write.
/// Every path leaves the file as it is: the bytes (hash) do not change, also after the save writer is called. Same line as PartyViewReader (party_future_format).
/// </summary>
public class FutureDestinationTests
{
    private sealed class Script : IFirstStartPrompts
    {
        public Queue<ProblemChoice> Problems { get; } = new();
        public List<ProblemView> Shown { get; } = [];
        public ContinueChoice AskContinue(ImportPlan plan) => throw new InvalidOperationException("not asked");
        public bool ConfirmStartFresh() => throw new InvalidOperationException("not asked");

        public ProblemChoice ShowProblem(ProblemView problem)
        {
            Shown.Add(problem);
            return Problems.Dequeue();
        }
    }

    /// <summary>A real v1 save with the version raised and a field only the newer version has.</summary>
    private static byte[] FutureSave(int version)
    {
        var node = ImportRig.V1();
        node["SaveVersion"] = version;
        node["OnlyInTheNewerVersion"] = JsonNode.Parse("""{ "kept": [1, 2, 3] }""");
        return Encoding.UTF8.GetBytes(node.ToJsonString());
    }

    private static byte[] FutureSave() => FutureSave(PartyState.CurrentVersion + 1);

    private static void AssertUntouched(ImportBed bed, byte[] before)
    {
        Assert.Equal(before, bed.DestinationBytes());
        Assert.Equal(ImportRig.Sha(before), ImportRig.Sha(bed.DestinationBytes()));
        Assert.Equal(new[] { "state.json" }, bed.DestinationFiles());   // no .bad-, no .tmp, no copy
    }

    [Fact]
    public void Prepare_says_blocked_for_a_save_of_a_newer_version_and_writes_nothing()
    {
        using var bed = new ImportBed();
        byte[] before = FutureSave();
        bed.WriteDestination(before);

        var plan = bed.Engine.Prepare();

        Assert.Equal(ImportOutcome.DestinationBlocked, plan.Status);
        Assert.Equal(ImportReason.DestinationFuture, plan.Reason);
        AssertUntouched(bed, before);
    }

    [Fact]
    public void A_save_of_exactly_the_current_version_is_still_a_save_that_can_be_used()
    {
        using var bed = new ImportBed();
        bed.WriteDestination(FutureSave(PartyState.CurrentVersion));

        Assert.Equal(ImportOutcome.AlreadyHave, bed.Engine.Prepare().Status);
    }

    [Fact]
    public void A_far_future_version_is_blocked_too()
    {
        using var bed = new ImportBed();
        byte[] before = FutureSave(PartyState.CurrentVersion + 1000);
        bed.WriteDestination(before);

        Assert.Equal(ImportReason.DestinationFuture, bed.Engine.Prepare().Reason);
        AssertUntouched(bed, before);
    }

    [Fact]
    public void StartFresh_and_StartFreshIfStillNone_never_replace_it()
    {
        using var bed = new ImportBed();
        byte[] before = FutureSave();
        bed.WriteDestination(before);

        var a = bed.Engine.StartFresh();
        var b = bed.Engine.StartFreshIfStillNone();

        Assert.Equal(ImportOutcome.DestinationBlocked, a.Outcome);
        Assert.Equal(ImportReason.DestinationFuture, a.Reason);
        Assert.Equal(ImportOutcome.DestinationBlocked, b.Outcome);
        AssertUntouched(bed, before);
    }

    [Fact]
    public void Commit_of_an_old_save_never_replaces_it()
    {
        using var bed = new ImportBed();
        bed.WriteSource(ImportOrigin.PartsLife, ImportEnginePrepareTests.Save(111.5));
        byte[] before = FutureSave();
        bed.WriteDestination(before);

        var plan = bed.Engine.Prepare();
        var result = bed.Engine.Commit(plan, consentToRepair: false);

        Assert.Equal(ImportOutcome.DestinationBlocked, plan.Status);
        Assert.NotEqual(ImportOutcome.Imported, result.Outcome);
        AssertUntouched(bed, before);
    }

    [Fact]
    public void The_start_shows_the_reason_offers_read_only_and_opens_it_without_writing_even_when_saved()
    {
        using var bed = new ImportBed();
        byte[] before = FutureSave();
        bed.WriteDestination(before);
        var script = new Script();
        script.Problems.Enqueue(ProblemChoice.OpenReadOnly);

        var state = StartupLoad.Run(bed.Engine, script, bed.DestinationDir);

        var shown = Assert.Single(script.Shown);
        Assert.Equal(ImportOutcome.DestinationBlocked, shown.Outcome);
        Assert.Equal(ImportReason.DestinationFuture, shown.Reason);
        Assert.True(shown.CanOpenReadOnly);
        Assert.False(shown.CanStartFresh);
        Assert.NotNull(state);
        Assert.True(state!.SaveBlocked);
        AssertSaveWritersWriteNothing(bed, state, before);
    }

    [Fact]
    public void Close_on_it_ends_without_touching_the_file()
    {
        using var bed = new ImportBed();
        byte[] before = FutureSave();
        bed.WriteDestination(before);
        var script = new Script();
        script.Problems.Enqueue(ProblemChoice.Close);

        Assert.Null(StartupLoad.Run(bed.Engine, script, bed.DestinationDir));

        AssertUntouched(bed, before);
    }

    [Fact]
    public void A_save_that_turns_newer_after_the_flow_looked_is_loaded_with_saving_off()
    {
        // The flow said "a save is there" (an ordinary one); the file is replaced by a newer one before the load. The load itself keeps the guard.
        using var bed = new ImportBed();
        Assert.Equal(ImportOutcome.StartedFresh, bed.Engine.StartFresh().Outcome);
        byte[] future = FutureSave();

        var state = StartupLoad.Run(bed.Engine, new Script(), bed.DestinationDir, n =>
        {
            if (n == 1) File.WriteAllBytes(bed.Destination, future);
        });

        Assert.NotNull(state);
        Assert.True(state!.SaveBlocked);
        AssertSaveWritersWriteNothing(bed, state, future);
    }

    [Fact]
    public void PartyState_Load_of_a_newer_save_blocks_saving_and_keeps_the_bytes()
    {
        using var bed = new ImportBed();
        byte[] before = FutureSave();
        bed.WriteDestination(before);

        var state = PartyState.Load(bed.DestinationDir);

        Assert.True(state.SaveBlocked);
        Assert.Equal(PartyState.CurrentVersion + 1, state.SaveVersion);
        AssertSaveWritersWriteNothing(bed, state, before);
    }

    [Fact]
    public void A_newer_save_that_also_needs_repair_makes_no_copy_either()
    {
        using var bed = new ImportBed();
        var node = JsonNode.Parse(Encoding.UTF8.GetString(FutureSave()))!.AsObject();
        node["Adventure"] = JsonNode.Parse("""{ "Town": 2, "Gold": 1.5 }""");   // a field that does not read: the lenient path
        byte[] before = Encoding.UTF8.GetBytes(node.ToJsonString());
        bed.WriteDestination(before);

        var state = PartyState.Load(bed.DestinationDir);

        Assert.True(state.SaveBlocked);
        AssertUntouched(bed, before);   // no state.json.bad-<UTC>
    }

    [Fact]
    public void An_ordinary_save_is_still_written_by_the_same_calls()
    {
        // The control of the tests above: the guard is the version, not the way the calls are made.
        using var bed = new ImportBed();
        Assert.Equal(ImportOutcome.StartedFresh, bed.Engine.StartFresh().Outcome);

        var state = PartyState.Load(bed.DestinationDir);
        state.Journey += 12345;
        var writer = new PartySaveWriter(state.SaveBlocked);
        Assert.True(writer.Submit(state.ToJson(), Path.Combine(bed.DestinationDir, "state.json")).Ok);
        Assert.True(writer.Flush(TimeSpan.FromSeconds(10)).Ok);

        Assert.False(state.SaveBlocked);
        Assert.Contains("12345", Encoding.UTF8.GetString(bed.DestinationBytes()));
    }

    /// <summary>Both ways the app saves: <see cref="PartyState.Save"/> and the background writer (Submit + Flush). Neither writes; the hash does not change.</summary>
    private static void AssertSaveWritersWriteNothing(ImportBed bed, PartyState state, byte[] before)
    {
        state.Journey += 99999;
        state.Save();
        AssertUntouched(bed, before);

        var writer = new PartySaveWriter(state.SaveBlocked);
        var submitted = writer.Submit(state.ToJson(), Path.Combine(bed.DestinationDir, "state.json"));
        var flushed = writer.Flush(TimeSpan.FromSeconds(10));
        Assert.True(submitted.Blocked);
        Assert.True(flushed.Blocked);
        AssertUntouched(bed, before);
    }
}
