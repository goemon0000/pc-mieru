using PcMieru.Update.Feed;

namespace PcMieru.Update.Tests;

/// <summary>
/// The sentence that the start-up apply and the helper of an elevated window leave for the update page (<see cref="UserUpdateRefusal"/>): kept in state.json, shown only while it is about the release that is offered,
/// replaced by the next one, cleared by a press, and never a reason to fail (a state that cannot be written only means no sentence).
/// </summary>
public sealed class UserUpdateRefusalTests : IDisposable
{
    private readonly FeedRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private void Offer(string version)
    {
        var state = _rig.Store.Read();
        state.LatestVersion = version;
        state.LatestPageUrl = UpdateEndpoints.ReleasePageUrl("v" + version);
        Assert.True(_rig.Store.TryWrite(state));
    }

    [Fact]
    public void A_sentence_is_kept_with_its_reason_its_version_and_the_time_of_the_clock()
    {
        Offer("0.5.0");
        var service = _rig.Service();

        service.RecordUserUpdateRefusal("Busy", "0.5.0");

        var said = Assert.IsType<UserUpdateRefusal>(service.ReadStatus().LastUserUpdateRefusal);
        Assert.Equal("Busy", said.Reason);
        Assert.Equal("0.5.0", said.Version);
        Assert.Equal(_rig.Clock.GetUtcNow(), said.Utc);
        Assert.Equal("Busy", _rig.State().LastUserUpdateRefusal!.Reason);
    }

    [Fact]
    public void A_new_sentence_replaces_the_old_one_and_null_clears_it()
    {
        Offer("0.5.0");
        var service = _rig.Service();
        service.RecordUserUpdateRefusal("Busy", "0.5.0");

        service.RecordUserUpdateRefusal("Failed", "0.5.0");
        Assert.Equal("Failed", service.ReadStatus().LastUserUpdateRefusal!.Reason);

        service.RecordUserUpdateRefusal(null, null);
        Assert.Null(service.ReadStatus().LastUserUpdateRefusal);
        Assert.Null(_rig.State().LastUserUpdateRefusal);
    }

    [Fact]
    public void A_sentence_about_another_release_than_the_one_offered_is_not_shown()
    {
        Offer("0.6.0");
        var service = _rig.Service();

        service.RecordUserUpdateRefusal("Busy", "0.5.0");

        Assert.Null(service.ReadStatus().LastUserUpdateRefusal);
        Assert.NotNull(_rig.State().LastUserUpdateRefusal); // it is only not reported; the file keeps it until a press or a newer sentence
    }

    [Fact]
    public void A_sentence_without_a_version_is_shown_whichever_release_is_offered()
    {
        Offer("0.6.0");
        var service = _rig.Service();

        service.RecordUserUpdateRefusal("Mode", null);

        Assert.Equal("Mode", service.ReadStatus().LastUserUpdateRefusal!.Reason);
    }

    [Fact]
    public void Clearing_when_nothing_is_kept_writes_nothing()
    {
        var service = _rig.Service();

        service.RecordUserUpdateRefusal(null, null);

        Assert.False(File.Exists(_rig.Store.StatePath));
    }

    [Fact]
    public void While_another_run_holds_the_lock_nothing_is_written_and_nothing_is_thrown()
    {
        Offer("0.5.0");
        var service = _rig.Service();
        Assert.Equal(LockOutcome.Acquired, _rig.Store.TryLock(out var held));
        using (held)
        {
            service.RecordUserUpdateRefusal("Busy", "0.5.0");
        }

        Assert.Null(_rig.State().LastUserUpdateRefusal);
    }

    [Fact]
    public void A_state_written_before_this_field_existed_reads_with_no_sentence()
    {
        Offer("0.5.0");

        Assert.Null(_rig.Service().ReadStatus().LastUserUpdateRefusal);
    }
}
