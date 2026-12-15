namespace PcMieru.Update.Feed;

/// <summary>How <see cref="IUpdateService.StageAsync"/> ended.</summary>
public enum UpdateStageKind
{
    /// <summary>Nothing was done and nothing was asked: the mode does not allow it (not Automatic, or for <see cref="StageIntent.UserPressed"/> not Notify or Automatic), the candidate is not one a check validated, or this install cannot take a swap.</summary>
    NotAttempted,

    /// <summary>The update is on this PC, unpacked and checked (<see cref="UpdateStageResult.Staged"/>).</summary>
    Staged,

    /// <summary>The stage was tried (or was known to be refused) and did not end in a stage (<see cref="UpdateStageResult.Reason"/>).</summary>
    Refused,

    /// <summary>
    /// The caller's token was cancelled while the zip was being downloaded or checked (the person pressed cancel, or the mode changed). Nothing is left on disk, it is NOT a refusal (no
    /// <see cref="UpdateStageResult.Reason"/>, nothing remembered as a refusal, no wait is set), and the tag is remembered as cancelled so that the background check does not start the same download
    /// again at once (<see cref="StageIntent.Automatic"/> skips it for a day; a manual check or <see cref="StageIntent.UserPressed"/> clears it).
    /// </summary>
    Cancelled,
}

/// <summary>What <see cref="IUpdateService.StageAsync"/> did (DESIGN-B 3.3).</summary>
public sealed record UpdateStageResult
{
    private UpdateStageResult(UpdateStageKind kind) => Kind = kind;

    public UpdateStageKind Kind { get; }

    /// <summary>Refused: which rule held (the same enum as a check's, so the settings page says it in the same words).</summary>
    public UpdateRefusal Reason { get; private init; }

    /// <summary>A short text for a log (never shown as the reason: the reason is the enum).</summary>
    public string Detail { get; private init; } = string.Empty;

    /// <summary>Staged: the stage.</summary>
    public StagedUpdate? Staged { get; private init; }

    /// <summary>Staged: true when a stage that was already on this PC (and was checked again in full) was kept, so nothing was downloaded.</summary>
    public bool Reused { get; private init; }

    public static UpdateStageResult NotAttempted(string detail) => new(UpdateStageKind.NotAttempted) { Detail = detail };

    public static UpdateStageResult Done(StagedUpdate staged, bool reused) => new(UpdateStageKind.Staged) { Staged = staged, Reused = reused };

    public static UpdateStageResult Refuse(UpdateRefusal reason, string detail) => new(UpdateStageKind.Refused) { Reason = reason, Detail = detail };

    public static UpdateStageResult Cancelled(string detail) => new(UpdateStageKind.Cancelled) { Detail = detail };

    public override string ToString() => Kind switch
    {
        UpdateStageKind.Staged => $"staged {Staged!.Version}{(Reused ? " (kept)" : string.Empty)}",
        UpdateStageKind.Refused => $"refused: {Reason} ({Detail})",
        UpdateStageKind.Cancelled => $"cancelled ({Detail})",
        _ => $"not attempted ({Detail})",
    };
}
