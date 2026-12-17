// New (audit of the Update area, 12-18): a stage is cleared only AFTER state.json stopped naming it. A check that withdraws a release and a tidy that drops a stage used to clear the folder first and write
// after, ignoring the result; if that last write failed (another program holds the temporary file), the folder was gone and state.json still named it, and the status said "prepared".
// With the write failing nothing is cleared (record and folder agree, the next check or start tidies); with the write succeeding both go.
using PcMieru.Update.Feed;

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
    public async Task A_check_that_withdraws_the_release_with_the_final_write_failing_clears_nothing_and_the_record_still_names_the_stage()
    {
        var staged = await AStage();

        var result = await AWithdrawingCheck(failFinalWrite: true);

        Assert.Equal(UpdateCheckKind.NoCandidate, result.Kind); // the result is what the check found, whatever happened to the record
        Assert.True(Directory.Exists(staged.Folder));
        Assert.Equal(staged, _r.Feed.State().Staged); // the file still names it, and the folder is there: they agree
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
}
