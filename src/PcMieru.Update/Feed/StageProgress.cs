namespace PcMieru.Update.Feed;

/// <summary>Which part of a stage is running (<see cref="StageProgress.Phase"/>).</summary>
public enum StagePhase
{
    /// <summary>The zip is being downloaded (<see cref="StageProgress.Bytes"/> grows towards <see cref="StageProgress.Total"/>).</summary>
    Downloading,

    /// <summary>The zip is whole and is being checked: its hash, unpacking it against the manifest, and the signatures of the program files. The byte counts stay at the size of the zip.</summary>
    Verifying,
}

/// <summary>
/// One progress report of <see cref="IUpdateService.StageAsync"/>. The reports of one stage arrive in order: <see cref="StagePhase.Downloading"/> with <see cref="Bytes"/> that never go down
/// (the first one is 0, the last one equals the size that arrived), then one <see cref="StagePhase.Verifying"/>. A stage that reuses a stage already on this PC reports nothing.
/// </summary>
/// <param name="Phase">What is running.</param>
/// <param name="Bytes">How many bytes of the zip have arrived (all of them while verifying).</param>
/// <param name="Total">The size the release declares for the zip, always known (the API gives it); the real size is what is hashed, so a report is never "unknown".</param>
public readonly record struct StageProgress(StagePhase Phase, long Bytes, long Total);

/// <summary>Who asked for a stage (<see cref="IUpdateService.StageAsync"/>): the background check on its own, or the person pressing an update button.</summary>
public enum StageIntent
{
    /// <summary>The background check: stages only in <see cref="UpdateMode.Automatic"/>, and not again for a tag the person cancelled less than a day ago.</summary>
    Automatic,

    /// <summary>
    /// The person pressed the update button: stages in <see cref="UpdateMode.Notify"/> too (never in Ask or Off), and clears a cancel the person made earlier. Every other check stays: the sha, the
    /// manifest, the signatures, the blocked list, the install placement and the elevation refusal.
    /// </summary>
    UserPressed,
}

/// <summary>The tag of a release whose download the person cancelled, and when.</summary>
public sealed record CancelledStage(string Tag, DateTimeOffset Utc);

/// <summary>
/// The last update that the person asked for (a press of the button, or the start-up apply of Automatic mode) and that did not happen, with the reason as a word the GUI knows (an UpdateNowRefusal name, an ApplyRefusal name,
/// or one of Mode, NoCandidate, StageFailed, Failed), the version it was for, and when. It is shown on the update page until that release is installed or another press clears it; it is a remembered sentence, not a gate.
/// </summary>
public sealed record UserUpdateRefusal(string Reason, string? Version, DateTimeOffset Utc);
