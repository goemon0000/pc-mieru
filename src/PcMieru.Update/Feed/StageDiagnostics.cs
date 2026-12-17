namespace PcMieru.Update.Feed;

/// <summary>
/// The words of the stage diagnostics that <see cref="UpdateStatus"/> carries for the update page (WP5 3.4): how the last stage got its files, and why it did not use the delta. They are the strings
/// <see cref="UpdateState.LastStageSource"/> and <see cref="UpdateState.LastDeltaSkip"/> hold; the page cannot see the internal reason enum, so it asks for these.
/// </summary>
public static class StageDiagnostics
{
    /// <summary>The last stage was made from the delta (<see cref="UpdateStatus.LastStageSource"/>).</summary>
    public const string Delta = "delta";

    /// <summary>The last stage was made from the full zip (<see cref="UpdateStatus.LastStageSource"/>).</summary>
    public const string Full = "full";

    /// <summary>
    /// Every value <see cref="UpdateStatus.LastDeltaSkip"/> can have: the name of a reason a full stage was made when the delta path was switched on. A test keeps the list in step with the internal reasons
    /// (every one except the person's cancel and the rate limit, which end the stage and write nothing), and the page has one sentence for each.
    /// </summary>
    public static readonly IReadOnlyList<string> SkipReasons = ["None", "NotApplicable", "Broken", "Transient", "Internal", "NoSpace"];

    /// <summary>The value if it is one of <see cref="SkipReasons"/> (the state file is a file a person can edit), otherwise null.</summary>
    internal static string? KnownSkip(string? value) => value is not null && SkipReasons.Contains(value, StringComparer.Ordinal) ? value : null;

    /// <summary>The value if it is <see cref="Delta"/> or <see cref="Full"/>, otherwise null.</summary>
    internal static string? KnownSource(string? value) => value is Delta or Full ? value : null;
}
