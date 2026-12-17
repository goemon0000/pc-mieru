// New (audit of the Update area, 12-17, finding 3): a stage that ends with an exception nobody catches (the inspector, a disk, anything unexpected) must not leave state.json naming a folder that
// the stage cleared before it started; the status would report that update as "prepared" and the hand-off would go to a folder that is not there.
//
// The case that reaches the clearing with a stage still named: the stage of THIS release is there but is not whole any more (a file changed or cut), so it is not reused and not kept. (A check that offers
// ANOTHER release already drops the stage it replaces, so that case never gets this far.)
using PcMieru.Update.Feed;
using PcMieru.Update.Staging;

namespace PcMieru.Update.Tests;

[Collection(FeedCollection.Name)]
public sealed class StageExceptionStateTests : IDisposable
{
    private readonly StageRig _r = new();

    public void Dispose() => _r.Dispose();

    /// <summary>A stage that is named in state.json and is on disk but is not whole: one byte more in one of its files.</summary>
    private async Task<(UpdateCheck Check, StagedUpdate Old)> ABrokenStage()
    {
        var (_, check) = await _r.Found(version: "0.5.0");
        Assert.Equal(UpdateStageKind.Staged, (await _r.Stage(check)).Kind);
        var old = _r.Feed.State().Staged;
        Assert.NotNull(old);
        var file = Directory.EnumerateFiles(old.FilesFolder(), "*", SearchOption.AllDirectories).First();
        File.AppendAllText(file, "x");
        Assert.False(StageCache.IsIntact(_r.Feed.StateFolder, old, CancellationToken.None, null));
        Assert.Equal(old, _r.Feed.State().Staged); // the file still names it
        return (check, old);
    }

    [Fact]
    public async Task A_stage_that_throws_after_the_old_stage_was_cleared_does_not_leave_it_named_as_prepared()
    {
        var (check, old) = await ABrokenStage();
        _r.Inspector.Answer = _ => throw new InvalidOperationException("an unexpected fault of the inspector");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _r.Stage(check));

        Assert.False(Directory.Exists(old.Folder)); // the old stage is gone (that is what the stage does before it starts)...
        Assert.Null(_r.Feed.State().Staged); // ...so the file must not name it
        Assert.Null(_r.Feed.Service().ReadStatus().Staged); // and the status must not report "prepared"
        Assert.Empty(_r.CacheFolders());
    }

    [Fact]
    public async Task The_next_stage_after_such_an_exception_stages_again_and_nothing_was_remembered_against_the_release()
    {
        var (check, _) = await ABrokenStage();
        _r.Inspector.Answer = _ => throw new InvalidOperationException("an unexpected fault of the inspector");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _r.Stage(check));
        Assert.Null(_r.Feed.State().StageRefusedTag); // an exception is nothing to remember against the release

        _r.Inspector.Answer = _ => SignatureInfo.Unsigned;
        var again = await _r.Stage(check);

        Assert.Equal(UpdateStageKind.Staged, again.Kind);
        Assert.Equal("0.5.0", _r.Feed.State().Staged?.Version);
        Assert.True(Directory.Exists(_r.Feed.State().Staged!.Folder));
    }

    [Fact]
    public async Task A_stage_whose_state_cannot_be_written_clears_nothing()
    {
        // The record and the folder must agree: if state.json cannot say "no stage", the old folder is not cleared.
        var (check, old) = await ABrokenStage();

        var tmp = Path.Combine(_r.Feed.StateFolder, UpdateStateStore.StateFileName + ".tmp");
        UpdateStageResult result;
        using (File.Create(tmp)) // the temporary file of the write is held open: the write cannot be made
        {
            result = await _r.Stage(check);
        }

        Assert.Equal(UpdateStageKind.Refused, result.Kind);
        Assert.Equal(UpdateRefusal.StateUnavailable, result.Reason);
        Assert.True(Directory.Exists(old.Folder));
        Assert.Equal(old, _r.Feed.State().Staged);
    }
}
