// New (audit of the Update area, 12-18): a stage is cleared only AFTER state.json stopped naming it. A check that withdraws a release and a tidy that drops a stage used to clear the folder first and write
// after, ignoring the result; if that last write failed (another program holds the temporary file), the folder was gone and state.json still named it, and the status said "prepared".
// A tidy whose write fails clears nothing (record and folder agree, the next start tidies); a check that withdraws a release clears the folder EVEN IF the write failed (a withdrawn release fails closed), and a
// later tidy drops the record that names a folder that is gone; with the write succeeding both go.
using PcMieru.Update.Feed;
using PcMieru.Update.Staging;

namespace PcMieru.Update.Tests;

[Collection(FeedCollection.Name)]
public sealed class StateWriteOrderTests : IDisposable
{
    private readonly StageRig _r = new();

    public void Dispose() => _r.Dispose();

    private string Tmp => Path.Combine(_r.Feed.StateFolder, UpdateStateStore.StateFileName + ".tmp");

    private async Task<StagedUpdate> AStage()
    {
        var (_, check) = await _r.Found(version: "0.5.0");
        Assert.Equal(UpdateStageKind.Staged, (await _r.Stage(check)).Kind);
        var staged = _r.Feed.State().Staged;
        Assert.NotNull(staged);
        Assert.True(Directory.Exists(staged.Folder));
        return staged;
    }

    /// <summary>A check that finds nothing newer (the release that was staged is withdrawn). With <paramref name="failFinalWrite"/> the temporary file is held from the moment the answer is asked for,
    /// so the write before the request went through and the final one cannot.</summary>
    private async Task<UpdateCheck> AWithdrawingCheck(bool failFinalWrite)
    {
        _r.Feed.Release("0.4.0");
        FileStream? hold = null;
        if (failFinalWrite)
        {
            _r.Gh.OnRequest = seen =>
            {
                if (seen.Url == FakeRelease.Api)
                {
                    hold = File.Create(Tmp);
                }
            };
        }

        try
        {
            return await _r.Feed.Check(UpdateMode.Automatic, manual: true);
        }
        finally
        {
            hold?.Dispose();
        }
    }

    [Fact]
    public async Task A_check_that_withdraws_the_release_with_the_final_write_failing_still_clears_the_folder_so_it_can_no_longer_be_applied()
    {
        var staged = await AStage();

        var result = await AWithdrawingCheck(failFinalWrite: true);

        Assert.Equal(UpdateCheckKind.NoCandidate, result.Kind); // the result is what the check found, whatever happened to the record
        // A withdrawn release (it may have been pulled for safety) fails closed: the file may still name it, but the folder is gone, so nothing can be handed off.
        Assert.False(Directory.Exists(staged.Folder));
        Assert.Empty(_r.CacheFolders());
        Assert.False(StageCache.IsIntact(_r.Feed.StateFolder, staged));
    }

    [Fact]
    public async Task A_tidy_drops_a_record_whose_folder_is_gone_so_a_failed_write_after_a_withdrawal_heals_at_the_next_start()
    {
        var staged = await AStage();
        var installed = new AppVersion(0, 4, 0);

        _r.Feed.Service().Tidy(installed); // the folder is there: the record stays (the newer, well-formed stage is kept)
        Assert.Equal(staged, _r.Feed.State().Staged);
        Assert.True(Directory.Exists(staged.Folder));

        Assert.True(StageCache.Remove(staged.Folder)); // what a withdrawal whose write failed leaves: the file names it, the folder is gone
        Assert.Equal(staged, _r.Feed.State().Staged);

        _r.Feed.Service().Tidy(installed);

        Assert.Null(_r.Feed.State().Staged);
    }

    [Fact]
    public async Task A_check_that_withdraws_the_release_with_the_write_succeeding_drops_the_stage_and_its_folder()
    {
        var staged = await AStage();

        var result = await AWithdrawingCheck(failFinalWrite: false);

        Assert.Equal(UpdateCheckKind.NoCandidate, result.Kind);
        Assert.Null(_r.Feed.State().Staged);
        Assert.False(Directory.Exists(staged.Folder));
        Assert.Empty(_r.CacheFolders());
    }

    [Fact]
    public async Task A_tidy_of_an_outgrown_stage_with_the_write_failing_clears_nothing_and_the_record_still_names_the_stage()
    {
        var staged = await AStage();

        using (File.Create(Tmp)) // the temporary file of the write is held open: the write cannot be made
        {
            _r.Feed.Service().Tidy(new AppVersion(0, 5, 0));
        }

        Assert.True(Directory.Exists(staged.Folder));
        Assert.Equal(staged, _r.Feed.State().Staged);
    }

    [Fact]
    public async Task A_tidy_of_an_outgrown_stage_with_the_write_succeeding_drops_the_stage_and_its_folder()
    {
        var staged = await AStage();

        _r.Feed.Service().Tidy(new AppVersion(0, 5, 0));

        Assert.Null(_r.Feed.State().Staged);
        Assert.False(Directory.Exists(staged.Folder));
        Assert.Empty(_r.CacheFolders());
    }

    [Fact]
    public async Task A_full_stage_whose_state_cannot_be_written_afterwards_leaves_no_folder_and_no_record_of_the_stage()
    {
        // The first state has no stage, so the first write is the one after the stage; the temporary file of the write is held open so it fails.
        var (_, check) = await _r.Found(version: "0.5.0");
        UpdateStageResult result;
        using (File.Create(Tmp))
        {
            result = await _r.Stage(check);
        }

        Assert.Equal(UpdateStageKind.Refused, result.Kind);
        Assert.Equal(UpdateRefusal.StateUnavailable, result.Reason);
        Assert.Null(_r.Feed.State().Staged);
        Assert.Empty(_r.CacheFolders());
    }
}
