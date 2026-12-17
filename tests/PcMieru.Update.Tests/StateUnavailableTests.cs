// New (audit of the Update area, 12-17, finding 1): a state.json that is THERE but cannot be opened now (another program holds it, no rights) is not a corrupt one.
// A corrupt file starts again and is written over; one that is only unavailable may be good, and a fresh state written over it (or a stage folder cleared because the fresh state names none)
// would lose the hand-off attempts, the refusals and the stage. Nothing is written and nothing is tidied until the file can be read.
using PcMieru.Update.Feed;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Tests;

/// <summary>What <see cref="UpdateStateStore.TryRead"/> tells apart.</summary>
public sealed class StateReadTests : IDisposable
{
    private readonly TempFolder _temp = new();

    private UpdateStateStore Store() => new(_temp.Sub("update-state"));

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_good_file_is_Ok_and_no_file_is_Missing()
    {
        var store = Store();
        Assert.Equal(StateRead.Missing, store.TryRead(out var none));
        Assert.Null(none.LastCheckUtc);

        Assert.True(store.TryWrite(new UpdateState { LatestVersion = "0.5.0" }));
        Assert.Equal(StateRead.Ok, store.TryRead(out var state));
        Assert.Equal("0.5.0", state.LatestVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"LastCheckUtc\": \"yesterday\"}")]
    public void A_file_that_is_not_a_state_is_Corrupt_and_reads_as_a_fresh_one(string text)
    {
        var store = Store();
        Directory.CreateDirectory(store.Folder);
        File.WriteAllText(store.StatePath, text);

        Assert.Equal(StateRead.Corrupt, store.TryRead(out var state));
        Assert.Null(state.LastCheckUtc);
        Assert.Null(state.Staged);
    }

    [Fact]
    public void A_file_that_is_too_big_is_Corrupt()
    {
        var store = Store();
        Directory.CreateDirectory(store.Folder);
        File.WriteAllText(store.StatePath, new string(' ', 70_000) + "{}");

        Assert.Equal(StateRead.Corrupt, store.TryRead(out _));
    }

    [Fact]
    public void A_file_that_cannot_be_read_but_can_be_replaced_is_Unavailable_and_that_is_a_state_a_write_would_get_through()
    {
        // The premise of the service tests below: here a write over the file WOULD work, so a store that took "cannot read" for "corrupt" would lose the file; only its own rule keeps it.
        var store = Store();
        Assert.True(store.TryWrite(new UpdateState { LatestVersion = "0.5.0" }));
        using (new FileStream(store.StatePath, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            Assert.Equal(StateRead.Unavailable, store.TryRead(out _));
            Assert.True(store.TryWrite(new UpdateState { LatestVersion = "0.6.0" }));
        }

        Assert.Equal("0.6.0", store.Read().LatestVersion);
    }

    [Fact]
    public void A_file_that_another_program_holds_is_Unavailable_and_so_is_one_that_is_a_folder()
    {
        var store = Store();
        Assert.True(store.TryWrite(new UpdateState { LatestVersion = "0.5.0" }));
        using (new FileStream(store.StatePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(StateRead.Unavailable, store.TryRead(out var held));
            Assert.Null(held.LatestVersion); // never the half of a file
            Assert.Null(store.Read().LatestVersion); // the public Read keeps its shape: a fresh state, for a reader that only looks
        }

        Assert.Equal(StateRead.Ok, store.TryRead(out var released)); // and it is the same file again once the other program lets go
        Assert.Equal("0.5.0", released.LatestVersion);

        var folder = Path.Combine(_temp.Sub("as-folder"), UpdateStateStore.StateFileName);
        Directory.CreateDirectory(folder);
        Assert.Equal(StateRead.Unavailable, new UpdateStateStore(Path.GetDirectoryName(folder)!).TryRead(out _));
    }
}

/// <summary>The service with a state.json that cannot be read now: nothing is asked, written or cleared.</summary>
[Collection(FeedCollection.Name)]
public sealed class StateUnavailableServiceTests : IDisposable
{
    private readonly StageRig _r = new();

    public void Dispose() => _r.Dispose();

    private string StatePath => _r.Feed.Store.StatePath;

    /// <summary>A staged update and one counted hand-off attempt, as a person's install has them after a day of use.</summary>
    private async Task<StagedUpdate> StagedWithAnAttempt()
    {
        var (_, check) = await _r.Found();
        Assert.Equal(UpdateStageKind.Staged, (await _r.Stage(check)).Kind);
        var stage = _r.Feed.Service().ReadStatus().Staged;
        Assert.NotNull(stage);
        using (var lease = _r.Feed.Service().BeginHandOff(stage))
        {
            Assert.NotNull(lease);
        }

        var state = _r.Feed.State();
        Assert.NotNull(state.Staged);
        Assert.NotEmpty(state.HandOffAttempts!);
        Assert.NotEmpty(_r.CacheFolders());
        return stage;
    }

    /// <summary>
    /// The file is held so that it cannot be READ but can still be replaced (the share allows only delete/rename): the state a program that scans or locks the file for reading leaves. A hold with FileShare.None
    /// would block the write as well, and a store that wrote over an unreadable file (the old behaviour: "cannot read" = "corrupt") would be stopped by the hold, not by its own rule.
    /// </summary>
    private static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Delete);

    [Fact]
    public async Task A_check_while_the_file_is_held_asks_nobody_and_leaves_the_file_as_it_was()
    {
        var stage = await StagedWithAnAttempt();
        var before = File.ReadAllBytes(StatePath);
        var asked = _r.Gh.Urls.Length;
        UpdateCheck result;
        using (Hold(StatePath))
        {
            result = await _r.Feed.Check(UpdateMode.Automatic, manual: true);
        }

        Assert.Equal(UpdateCheckKind.Refused, result.Kind);
        Assert.Equal(UpdateRefusal.StateUnavailable, result.Refusal);
        Assert.False(result.Fetched);
        Assert.Equal(asked, _r.Gh.Urls.Length);
        Assert.Equal(before, File.ReadAllBytes(StatePath));
        Assert.Equal(stage, _r.Feed.Service().ReadStatus().Staged);
    }

    [Fact]
    public async Task A_stage_while_the_file_is_held_downloads_nothing_and_clears_nothing()
    {
        var (_, check) = await _r.Found();
        Assert.Equal(UpdateStageKind.Staged, (await _r.Stage(check)).Kind);
        var before = File.ReadAllBytes(StatePath);
        var folders = _r.CacheFolders();
        var asked = _r.Gh.Urls.Length;
        UpdateStageResult result;
        using (Hold(StatePath))
        {
            result = await _r.Stage(check);
        }

        Assert.Equal(UpdateStageKind.Refused, result.Kind);
        Assert.Equal(UpdateRefusal.StateUnavailable, result.Reason);
        Assert.Equal(asked, _r.Gh.Urls.Length);
        Assert.Equal(folders, _r.CacheFolders());
        Assert.Equal(before, File.ReadAllBytes(StatePath));
    }

    [Fact]
    public async Task Tidy_while_the_file_is_held_clears_no_stage_and_writes_nothing()
    {
        var stage = await StagedWithAnAttempt();
        var before = File.ReadAllBytes(StatePath);
        var folders = _r.CacheFolders();
        using (Hold(StatePath))
        {
            _r.Feed.Service().Tidy(new AppVersion(0, 4, 0));
        }

        Assert.Equal(folders, _r.CacheFolders()); // a fresh state names no stage, so a tidy that went on would clear the folder of a good one
        Assert.True(Directory.Exists(stage.Folder));
        Assert.Equal(before, File.ReadAllBytes(StatePath));
        Assert.Equal(stage, _r.Feed.Service().ReadStatus().Staged);
    }

    [Fact]
    public async Task DiscardStage_while_the_file_is_held_keeps_the_stage()
    {
        var stage = await StagedWithAnAttempt();
        var folders = _r.CacheFolders();
        using (Hold(StatePath))
        {
            _r.Feed.Service().DiscardStage();
        }

        Assert.Equal(folders, _r.CacheFolders());
        Assert.Equal(stage, _r.Feed.Service().ReadStatus().Staged);
    }

    [Fact]
    public async Task MarkResultShown_and_a_refusal_note_while_the_file_is_held_write_nothing()
    {
        await StagedWithAnAttempt();
        var before = File.ReadAllBytes(StatePath);
        using (Hold(StatePath))
        {
            _r.Feed.Service().MarkResultShown(TxPaths.NewTx());
            _r.Feed.Service().RecordUserUpdateRefusal("StageFailed", "0.5.0");
        }

        Assert.Equal(before, File.ReadAllBytes(StatePath));
        Assert.Null(_r.Feed.State().ShownResultTx);
        Assert.Null(_r.Feed.State().LastUserUpdateRefusal);
    }

    [Fact]
    public async Task A_hand_off_while_the_file_is_held_does_not_start_and_does_not_forget_the_attempts()
    {
        var stage = await StagedWithAnAttempt();
        var before = File.ReadAllBytes(StatePath);
        var attempts = _r.Feed.State().HandOffAttempts!.ToArray();
        using (Hold(StatePath))
        {
            Assert.False(_r.Feed.Service().InspectHandOff(userPressed: true).MayStart); // a fresh state says "no stage, no attempts: go"
            Assert.False(_r.Feed.Service().InspectHandOff().MayStart);
            Assert.Null(_r.Feed.Service().BeginHandOff(stage, userPressed: true));
            _r.Feed.Service().MarkHandOffFailureShown(attempts[0].Id);
        }

        Assert.Equal(before, File.ReadAllBytes(StatePath));
        Assert.Equal(attempts, _r.Feed.State().HandOffAttempts);
        Assert.Equal(stage, _r.Feed.Service().ReadStatus().Staged);
    }

    [Fact]
    public async Task Everything_goes_on_as_before_once_the_file_is_free_again()
    {
        var stage = await StagedWithAnAttempt();
        using (Hold(StatePath))
        {
            _r.Feed.Service().Tidy(new AppVersion(0, 4, 0));
        }

        _r.Feed.Service().Tidy(new AppVersion(0, 4, 0));

        Assert.Equal(stage, _r.Feed.Service().ReadStatus().Staged); // still staged: 0.5.0 is newer than 0.4.0
        Assert.True(Directory.Exists(stage.Folder));
    }

    [Fact]
    public async Task A_corrupt_file_still_starts_again_and_is_written_over()
    {
        // The other side of the line: a file whose bytes are not a state is not "unavailable"; the check goes on and writes a good one.
        _r.Feed.Release();
        Directory.CreateDirectory(_r.Feed.StateFolder);
        File.WriteAllText(StatePath, "{ not json");

        var result = await _r.Feed.Check(UpdateMode.Notify, manual: true);

        Assert.Equal(UpdateCheckKind.Candidate, result.Kind);
        Assert.Equal(StateRead.Ok, _r.Feed.Store.TryRead(out var state));
        Assert.NotNull(state.LastCheckUtc);
    }
}
