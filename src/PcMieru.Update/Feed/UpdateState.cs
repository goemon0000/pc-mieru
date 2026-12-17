// Provenance: ported from the owner's pl-cloud src/PartsLife.Update/UpdateState.cs (Parts Life, MIT, same owner; see NOTICE.txt).
// What is new here: the folder is L\update\<id> (DESIGN-B 4), the file is replaced with File.Replace after a flush to disk, a check holds check.lock for its whole
// run, a refusal is remembered, and the comments are in English.
using System.Text.Json;
using System.Text.Json.Serialization;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Feed;

/// <summary>What the feed remembers between runs: when it last looked, until when it must leave GitHub alone, and what it found.</summary>
public sealed class UpdateState
{
    /// <summary>When the last check began (written before the request, so a crash does not make a loop).</summary>
    public DateTimeOffset? LastCheckUtc { get; set; }

    /// <summary>The identity of the last check, even when two checks started at the same wall clock time.</summary>
    public string? CheckGeneration { get; set; }

    /// <summary>The GUI's automatic hand-off history, by build id and outer manifest hash.</summary>
    public List<UpdateAttempt>? HandOffAttempts { get; set; }

    /// <summary>Until when a rate limit must be waited out.</summary>
    public DateTimeOffset? BackoffUntilUtc { get; set; }

    /// <summary>The last candidate: its version ("1.2.3"), or null when the last check found nothing newer.</summary>
    public string? LatestVersion { get; set; }

    /// <summary>The Release page of the last candidate.</summary>
    public string? LatestPageUrl { get; set; }

    /// <summary>The name of the <see cref="UpdateRefusal"/> the last check ended with, or null.</summary>
    public string? LastRefusal { get; set; }

    /// <summary>The version ("1.2.3") of the release that a rule of its own refused in the last check, when it was known; null otherwise.</summary>
    public string? RefusedVersion { get; set; }

    /// <summary>The update that is unpacked on this PC and waiting to be handed to the runner (written by the stage). Not trusted: <see cref="ToStatus"/> checks it.</summary>
    public StagedUpdate? Staged { get; set; }

    /// <summary>The tag ("v1.2.3") whose stage was refused by a rule of the release itself (a bundle that is not its manifest, an invalid signature). Not tried again until another tag, or another zip under it, is offered.</summary>
    public string? StageRefusedTag { get; set; }

    /// <summary>The name of the <see cref="UpdateRefusal"/> of <see cref="StageRefusedTag"/>.</summary>
    public string? StageRefusedReason { get; set; }

    /// <summary>The SHA-256 of the zip that was refused: a release whose zip was uploaded again is tried again.</summary>
    public string? StageRefusedZipSha256 { get; set; }

    /// <summary>The release whose download the person cancelled, and when. The background check does not stage that tag again for a day; a manual check, or an update the person asks for, clears it.</summary>
    public CancelledStage? UserCancelled { get; set; }

    /// <summary>The transaction id (12 hex) of the last result (last-result.json) the person has been shown; a result is shown once.</summary>
    public string? ShownResultTx { get; set; }

    /// <summary>The last update the person asked for that did not happen, and why (see <see cref="UserUpdateRefusal"/>). Cleared by the next press, and not reported once its release is no longer the candidate.</summary>
    public UserUpdateRefusal? LastUserUpdateRefusal { get; set; }

    /// <summary>
    /// The tag ("v1.2.3") whose delta zip was proven bad by the stage (WP5 I9: a complete download whose hash is not the named one, a container, descriptor or subset fault of bytes that hashed
    /// correctly, or a name that left the stage). With <see cref="DeltaBrokenSha"/> it keeps the delta from being downloaded again; the full zip is not affected. The ONLY delta failure that is remembered.
    /// </summary>
    public string? DeltaBrokenTag { get; set; }

    /// <summary>The SHA-256 of the delta zip that was proven bad: a release whose delta was uploaded again is tried again.</summary>
    public string? DeltaBrokenSha { get; set; }

    /// <summary>How the last stage got its files: "delta" or "full" (diagnostics only; written by the stage when the delta path is switched on, never read by a decision).</summary>
    public string? LastStageSource { get; set; }

    /// <summary>
    /// Why the last stage did not use the delta: the name of a <c>DeltaReason</c> (Broken, Transient, NotApplicable, Internal, NoSpace), or "None" when the release had no delta (diagnostics only; free text in a file the
    /// user can edit, so a reader maps it with Enum.TryParse and shows nothing for a name it does not know). Null after a stage that used the delta.
    /// </summary>
    public string? LastDeltaSkip { get; set; }

    /// <summary>
    /// What the delta stage said when it ended <c>Internal</c> (our own bug: a line of at most <see cref="DetailLimit"/> characters; diagnostics only, never read by a decision). Written only with
    /// <see cref="LastDeltaSkip"/> = "Internal" when the delta path is switched on; null for every other outcome and after a stage that used the delta.
    /// </summary>
    public string? LastDeltaSkipDetail { get; set; }

    /// <summary>What the delta zip of the last stage weighed, in bytes, as the release declared it: written with <see cref="LastStageSource"/> = "delta" (the page shows the size of what was downloaded); null for every other outcome (diagnostics only).</summary>
    public long? LastStageDeltaBytes { get; set; }

    /// <summary>The longest <see cref="LastDeltaSkipDetail"/>.</summary>
    internal const int DetailLimit = 200;

    /// <summary>A detail line cut to <see cref="DetailLimit"/> characters (never in the middle of a surrogate pair).</summary>
    internal static string CutDetail(string? detail)
    {
        if (string.IsNullOrEmpty(detail) || detail.Length <= DetailLimit)
        {
            return detail ?? string.Empty;
        }

        var length = char.IsHighSurrogate(detail[DetailLimit - 1]) ? DetailLimit - 1 : DetailLimit;
        return detail[..length];
    }

    /// <summary>Whether the delta of this release is remembered as bad (<see cref="DeltaBrokenTag"/>, <see cref="DeltaBrokenSha"/>): the same tag AND the same delta zip.</summary>
    internal bool DeltaBroken(string tag, string deltaZipSha256) =>
        DeltaBrokenTag is not null && DeltaBrokenSha is not null
        && string.Equals(DeltaBrokenTag, tag, StringComparison.Ordinal) && string.Equals(DeltaBrokenSha, deltaZipSha256, StringComparison.Ordinal);

    /// <param name="stateFolder">The folder of this install's state (<c>L\update\&lt;id&gt;</c>), to check <see cref="Staged"/> against. Null: a staged update is not reported.</param>
    internal UpdateStatus ToStatus(string? stateFolder = null)
    {
        AppVersion? candidate = AppVersion.TryParse(LatestVersion, out var v) && LatestVersion == v.ToString() ? v : null;
        var page = candidate is { } c && UpdateEndpoints.IsReleasePage(LatestPageUrl) && LatestPageUrl == UpdateEndpoints.ReleasePageUrl(c.Tag) ? LatestPageUrl : null;
        var refusal = Enum.TryParse<UpdateRefusal>(LastRefusal, ignoreCase: false, out var r) && Enum.IsDefined(r) ? r : UpdateRefusal.None;
        AppVersion? refused = AppVersion.TryParse(RefusedVersion, out var rv) && RefusedVersion == rv.ToString() ? rv : null;

        // A stage that a rule of the release refused is still the reason the candidate is not used, so the page says it (the check clears LastRefusal on every run).
        if (candidate is { } now && StageRefusedTag == now.Tag
            && Enum.TryParse<UpdateRefusal>(StageRefusedReason, ignoreCase: false, out var stageRefusal) && Enum.IsDefined(stageRefusal) && UpdateService.IsRemembered(stageRefusal))
        {
            refusal = stageRefusal;
            refused = now;
        }

        // A staged update is reported only while the candidate is still that release (a release that is no longer offered is not applied) and the record names a folder of this install.
        var staged = stateFolder is not null && candidate is { } offered && Staged is { } s && s.Tag == offered.Tag && s.IsWellFormedFor(stateFolder) ? s : null;
        var shown = ShownResultTx is { } tx && TxPaths.IsValidTx(tx) ? tx : null;

        // A cancel is reported only for the release that is offered now.
        var cancelled = candidate is { } current && UserCancelled is { } held && held.Tag == current.Tag ? held : null;

        // A refusal of a press is reported while the release it was for is still the candidate (or it did not know one); once that release is installed or replaced the sentence is stale and is not shown.
        var userRefusal = LastUserUpdateRefusal is { } said && (said.Version is null || (candidate is { } named && said.Version == named.ToString())) ? said : null;

        // The stage diagnostics are in a file a person can edit: a word that is not one of ours, or a size that is not a size, is not shown. The size is only meaningful with a delta stage.
        var source = StageDiagnostics.KnownSource(LastStageSource);
        var deltaBytes = source == StageDiagnostics.Delta && LastStageDeltaBytes is > 0 ? LastStageDeltaBytes : null;
        return new UpdateStatus(LastCheckUtc, BackoffUntilUtc, candidate, page, refusal, refused, staged, shown, cancelled, userRefusal, LastStageSource: source, LastDeltaSkip: StageDiagnostics.KnownSkip(LastDeltaSkip), LastStageDeltaBytes: deltaBytes);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(UpdateState))]
[JsonSerializable(typeof(StagedUpdate))]
[JsonSerializable(typeof(UserUpdateRefusal))]
internal sealed partial class UpdateStateJson : JsonSerializerContext;

/// <summary>What <see cref="UpdateStateStore.TryRead"/> found.</summary>
internal enum StateRead
{
    /// <summary>The file was read.</summary>
    Ok,

    /// <summary>There is no file (a first run).</summary>
    Missing,

    /// <summary>There is a file that is not a state (damaged, cut off, too big): it starts again.</summary>
    Corrupt,

    /// <summary>There is a file that could not be opened or read now (another program holds it, no rights, an I/O error): nothing may be written over it.</summary>
    Unavailable,
}

/// <summary>How <see cref="UpdateStateStore.TryLock"/> ended.</summary>
public enum LockOutcome
{
    /// <summary>The lock is held.</summary>
    Acquired,

    /// <summary>Another check of this install holds it.</summary>
    Busy,

    /// <summary>The folder or the file cannot be used (read-only, no rights, no such drive).</summary>
    Unavailable,
}

/// <summary>
/// L\update\&lt;id&gt;\state.json and check.lock (DESIGN-B 4). The state is written to a .tmp in the same folder, flushed to disk and put in place with
/// File.Replace, so a reader sees the old file or the new one and a crash leaves one of them. The lock serialises the checks of one install (two
/// windows, two users of one folder): the one that cannot get it does not ask GitHub.
/// </summary>
public sealed class UpdateStateStore
{
    public const string StateFileName = "state.json";
    public const string LockFileName = "check.lock";

    /// <summary>A state file is a few hundred bytes; a bigger one is not read.</summary>
    private const int MaxStateBytes = 64 * 1024;

    private readonly string _folder;

    public UpdateStateStore(string folder) => _folder = folder;

    public string Folder => _folder;

    public string StatePath => Path.Combine(_folder, StateFileName);

    public string LockPath => Path.Combine(_folder, LockFileName);

    /// <summary>
    /// The saved state; a fresh one when there is none or it cannot be read (a broken file must not stop the app). For a reader that only LOOKS (the status). Whoever reads the state to change it
    /// and write it back uses <see cref="TryRead"/>: a fresh state that is written over a file that merely could not be opened at this moment loses what the file held.
    /// </summary>
    public UpdateState Read()
    {
        TryRead(out var state);
        return state;
    }

    /// <summary>
    /// Reads the state and says what it found. <paramref name="state"/> is the saved state only for <see cref="StateRead.Ok"/>; for every other outcome it is a fresh one.
    /// <see cref="StateRead.Missing"/> (no file: a first run) and <see cref="StateRead.Corrupt"/> (the bytes are not a state: damaged, cut off, too big) are states that start again and are written over;
    /// <see cref="StateRead.Unavailable"/> (the file is there but cannot be opened now: another program holds it, no rights) is NOT: the file may be good, so the caller writes nothing and tidies nothing
    /// (a fresh state written over it would lose the hand-off attempts, the refusals and the stage that it names) and tries again at the next call.
    /// </summary>
    internal StateRead TryRead(out UpdateState state)
    {
        state = new UpdateState();
        try
        {
            using var stream = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxStateBytes)
            {
                return StateRead.Corrupt;
            }

            if (JsonSerializer.Deserialize(stream, UpdateStateJson.Default.UpdateState) is not { } read)
            {
                return StateRead.Corrupt;
            }

            state = read;
            return StateRead.Ok;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return StateRead.Missing;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // A damaged or cut-off file reads as a fresh one: the app must run without it. The price is small and known: the last-check time and the remembered candidate are lost, so the next tick
            // asks once more (one check, three small requests at most) and writes a good file again. It is one check, never a loop: the write before the request sets the time.
            return StateRead.Corrupt;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StateRead.Unavailable;
        }
    }

    /// <summary>Writes the state (temp file, flush to disk, replace). False when it could not be written.</summary>
    public bool TryWrite(UpdateState state)
    {
        var tmp = StatePath + ".tmp";
        try
        {
            Directory.CreateDirectory(_folder);
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state, UpdateStateJson.Default.UpdateState);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(StatePath))
            {
                File.Replace(tmp, StatePath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tmp, StatePath);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(tmp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }
    }

    /// <summary>
    /// Takes check.lock, waiting up to <paramref name="wait"/> (polling every 50 ms) while somebody else holds it; zero is "do not wait". Used by a manual check,
    /// which must not fail only because the check of a moment ago (cancelled by Off, say) has not let go yet; a scheduled tick does not wait.
    /// </summary>
    public async Task<(LockOutcome Outcome, IDisposable? Held)> TryLockAsync(TimeSpan wait, CancellationToken ct)
    {
        var started = Environment.TickCount64;
        while (true)
        {
            var outcome = TryLock(out var held);
            if (outcome != LockOutcome.Busy || Environment.TickCount64 - started >= wait.TotalMilliseconds)
            {
                return (outcome, held);
            }

            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Takes check.lock. <paramref name="held"/> is null unless the outcome is <see cref="LockOutcome.Acquired"/>; dispose it to let go.</summary>
    public LockOutcome TryLock(out IDisposable? held)
    {
        held = null;
        try
        {
            Directory.CreateDirectory(_folder);
            held = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return LockOutcome.Acquired;
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return LockOutcome.Busy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return LockOutcome.Unavailable;
        }
    }

    /// <summary>ERROR_SHARING_VIOLATION (32) or ERROR_LOCK_VIOLATION (33): somebody else has the file open.</summary>
    internal static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;
}
