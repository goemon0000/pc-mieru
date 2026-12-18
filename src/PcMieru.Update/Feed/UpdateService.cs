// Provenance: the flow of Updater.CheckAsync of the owner's pl-cloud src/PartsLife.Update/Updater.cs (Parts Life, MIT, same owner; see NOTICE.txt), rebuilt for this
// repo: it asks for the release, SHA256.txt and the outer manifest and stops there (no zip). What is new here: the mode gate is the first line; the check is serialised
// by check.lock; a refusal says which rule held (UpdateRefusal); the candidate must be newer than both the running and the installed version; the comments are in English.
using System.Security.Cryptography;
using System.Text;
using PcMieru.Update.Bundle;
using PcMieru.Update.Staging;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Feed;

/// <summary>What the rest of the app asks of the update feed (DESIGN-B 2). The GUI holds this; a smoke run holds a fake.</summary>
public interface IUpdateService
{
    /// <summary>
    /// One check. In <see cref="UpdateMode.Ask"/> and <see cref="UpdateMode.Off"/> it returns "not allowed" without touching anything (no client, no file, no
    /// network). <paramref name="manual"/> skips "not due yet" but not a rate limit. A cancelled <paramref name="ct"/> throws OperationCanceledException.
    /// </summary>
    Task<UpdateCheck> CheckAsync(UpdateMode mode, bool manual, CancellationToken ct);

    /// <summary>What the state file says (last check, wait, last candidate, the staged update). Reads a local file; asks nobody.</summary>
    UpdateStatus ReadStatus();

    /// <summary>The background stage (<see cref="StageIntent.Automatic"/>, no progress): the form every earlier caller and wrapper knows. See the overload with progress and intent.</summary>
    Task<UpdateStageResult> StageAsync(UpdateMode mode, UpdateCheck candidate, CancellationToken ct) =>
        Task.FromResult(UpdateStageResult.NotAttempted("this service does not stage"));

    /// <summary>
    /// Downloads and unpacks the zip of <paramref name="candidate"/> into this install's cache (DESIGN-B 3.3), and checks it in full. It does something ONLY when <paramref name="mode"/> is
    /// <see cref="UpdateMode.Automatic"/> (or <see cref="UpdateMode.Notify"/> when <paramref name="intent"/> is <see cref="StageIntent.UserPressed"/>; never Ask or Off), this install can take a swap, and the candidate is one <see cref="CheckAsync"/> validated; in every other case it returns
    /// <see cref="UpdateStageKind.NotAttempted"/> and sends nothing. A fake service never stages.
    /// <para>
    /// <paramref name="progress"/> (optional) hears <see cref="StageProgress"/>: <see cref="StagePhase.Downloading"/> with growing byte counts (the first is 0), then <see cref="StagePhase.Verifying"/>. It is
    /// called on a worker thread, in order; wrap a <see cref="Progress{T}"/> made on the UI thread to get the reports there. <paramref name="intent"/> says who asked (see <see cref="StageIntent"/>).
    /// </para>
    /// <para>
    /// A cancelled <paramref name="ct"/> during the download or the checks ends in <see cref="UpdateStageKind.Cancelled"/> (the half-made stage is removed, no refusal and no wait is remembered); a
    /// cancel that came before the download began (the lock, the reuse check) throws OperationCanceledException instead, and so does a token that was cancelled on entry.
    /// </para>
    /// </summary>
    Task<UpdateStageResult> StageAsync(UpdateMode mode, UpdateCheck candidate, CancellationToken ct, IProgress<StageProgress>? progress, StageIntent intent = StageIntent.Automatic) =>
        // A service that only knows the three-argument form (a wrapper written before progress existed) is still asked for the background stage; it cannot be asked for a pressed one, and says so.
        intent == StageIntent.Automatic ? StageAsync(mode, candidate, ct) : Task.FromResult(UpdateStageResult.NotAttempted("this service does not stage on request"));

    /// <summary>
    /// After a start: forgets what the install has outgrown (a candidate, a stage or a refusal that is not newer than <paramref name="installed"/>) and removes the stage folders that are no longer wanted
    /// (the one a commit just used, the ones an earlier stage left). Asks nobody; does nothing when another check holds the lock.
    /// </summary>
    void Tidy(AppVersion installed)
    {
    }

    /// <summary>Remembers that the result with this transaction id (12 hex) has been shown, so that it is shown once.</summary>
    void MarkResultShown(string tx)
    {
    }

    /// <summary>Reconciles the persisted attempt with the running version and the runner's last result.</summary>
    HandOffDecision InspectHandOff() => new(true);

    /// <summary>
    /// The same for a press of the update button: <paramref name="userPressed"/> skips the 1 h / 6 h wait after a failed attempt (it never un-rejects a build that failed three times, for a reason that is not
    /// transient, or is blocked). A wrapper written before this overload falls back to <see cref="InspectHandOff()"/>, so the wait applies: it fails safe.
    /// </summary>
    HandOffDecision InspectHandOff(bool userPressed) => InspectHandOff();

    /// <summary>Records a hand-off before the runner can start, holding the check lock until its answer.</summary>
    UpdateAttemptLease? BeginHandOff(StagedUpdate stage) => null;

    /// <summary>The same for a press of the update button (see <see cref="InspectHandOff(bool)"/>); the attempt is counted all the same, so three failures still reject the build.</summary>
    UpdateAttemptLease? BeginHandOff(StagedUpdate stage, bool userPressed) => BeginHandOff(stage);

    /// <summary>Acknowledges the permanent failure when the settings page displays it.</summary>
    void MarkHandOffFailureShown(string attemptId)
    {
    }

    /// <summary>Forgets the staged update and removes its folder (the runner refused it, or it can no longer be trusted): the next check stages it again.</summary>
    void DiscardStage()
    {
    }

    /// <summary>Remembers why an update the person asked for (or the start-up apply) did not happen, for the update page (<see cref="UpdateStatus.LastUserUpdateRefusal"/>). Null <paramref name="reason"/> clears it. Never throws.</summary>
    void RecordUserUpdateRefusal(string? reason, string? version)
    {
    }
}

/// <summary>What <see cref="UpdateService"/> needs to know.</summary>
public sealed class UpdateServiceOptions
{
    /// <summary>The version of this program.</summary>
    public required AppVersion Running { get; init; }

    /// <summary>
    /// The version of the install (step 4 passes installed.json's). A candidate must be newer than this one too. Null: the running version (nothing is installed
    /// apart from what runs).
    /// </summary>
    public AppVersion? Installed { get; init; }

    /// <summary>L\update\&lt;id&gt; (see <see cref="InstallId.StateFolder"/>).</summary>
    public required string StateFolder { get; init; }

    /// <summary>L, the root below which staging refuses reparse points. Standalone callers can use the state folder as their root.</summary>
    public string? LocalFolder { get; init; }

    /// <summary>Tags that must not be offered again (step 4 reads them from its blocked list). Compared to the tag as written, "v1.2.3".</summary>
    public IReadOnlyCollection<string> BlockedTags { get; init; } = [];

    /// <summary>Makes the transport of one check (disposed after it). Null: the real HTTP client, made only when a check really goes out.</summary>
    public Func<IFeedTransport>? TransportFactory { get; init; }

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// The install folder (<c>I</c>): where installed.json is and what <see cref="UpdateService.StageAsync"/> asks <see cref="PlacementOf"/> about. Null: no stage (nothing can be swapped in).
    /// </summary>
    public string? InstallFolder { get; init; }

    /// <summary>Whether <see cref="InstallFolder"/> can take a swap. Null: <see cref="InstallPlacement.Check(string)"/>. A test gives its own answer.</summary>
    public Func<string, Placement>? PlacementOf { get; init; }

    /// <summary>What looks at the signature of a staged program file. Null: <see cref="WindowsSignatureInspector"/>.</summary>
    public ISignatureInspector? SignatureInspector { get; init; }

    /// <summary>What says how much room the volume has. Null: the real one.</summary>
    public IDiskSpace? DiskSpace { get; init; }

    /// <summary>Test seam: wraps the stream of the downloaded zip that the stage reads (a read that fails part-way). Null in the product.</summary>
    internal Func<Stream, Stream>? ZipStreamWrapper { get; init; }

    /// <summary>
    /// How long a MANUAL check waits for check.lock when another check holds it (the one that Off just cancelled has not let go yet, or another window is just
    /// finishing). A scheduled tick never waits: it gives way at once. Zero: do not wait.
    /// </summary>
    public TimeSpan ManualLockWait { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Whether <see cref="UpdateService.StageAsync"/> tries the delta of a release that has one before the full zip (WP5 3.2). Internal on purpose: the app cannot turn it on, a test can. It is
    /// <see cref="UpdateService.DeltaEnabledByDefault"/>, which ships ON from 0.8.6: a release without a delta (or any delta failure) is staged from the full zip exactly as before.
    /// </summary>
    internal bool DeltaEnabled { get; init; } = UpdateService.DeltaEnabledByDefault;

    /// <summary>Seams of the delta path for tests (the log line, the copy-forward's source and destination). Null in the app.</summary>
    internal DeltaSeams? DeltaSeams { get; init; }
}

/// <summary>
/// The check of the feed (DESIGN-B 3.1). Order of the rules: the mode first (nothing else is looked at in Ask / Off), then check.lock, then the wait after a rate limit
/// (a manual check waits too), then "not due yet" (a scheduled check only), then the one write that says "I looked now", then the requests: the API, SHA256.txt and the
/// outer manifest. <see cref="CheckAsync"/> never asks for the zip; <see cref="StageAsync"/> does, in Automatic mode (and in Notify when the person pressed the button; DESIGN-B 3.3).
/// </summary>
public sealed partial class UpdateService : IUpdateService
{
    /// <summary>
    /// The shipped state of the delta (WP5 5g): ON from 0.8.6 (0.8.5 and earlier shipped OFF). The switch ships alone in its release, the full zip is published for every version, the client checks every
    /// hash of the delta and any failure falls back to the full zip (proven on a real v0.8.4 to 0.8.5 pair). Turning it off again is this one value (false) in the next release. A constant, not a setting:
    /// nothing a user or a file can change.
    /// </summary>
    internal const bool DeltaEnabledByDefault = true;

    private readonly UpdateServiceOptions _options;
    private readonly UpdateStateStore _store;

    public UpdateService(UpdateServiceOptions options)
    {
        _options = options;
        _store = new UpdateStateStore(options.StateFolder);
    }

    public UpdateStatus ReadStatus()
    {
        var status = _store.Read().ToStatus(_options.StateFolder);
        if (status.CandidateVersion is { } candidate && IsBlocked(candidate))
        {
            status = status with { CandidateVersion = null, CandidatePageUrl = null, Staged = null, LastRefusal = UpdateRefusal.BlockedTag, RefusedVersion = candidate };
        }

        // The page words a blocked version by why it was blocked (it did not start, or the installed set did not match), which only blocked.json knows.
        return status.LastRefusal == UpdateRefusal.BlockedTag && status.RefusedVersion is { } blocked
            ? status with { BlockedReason = BlockedReasonOf(blocked) }
            : status;
    }

    public async Task<UpdateCheck> CheckAsync(UpdateMode mode, bool manual, CancellationToken ct)
    {
        if (!UpdateModes.MayUseNetwork(mode))
        {
            return UpdateCheck.NotAllowed(mode);
        }

        ct.ThrowIfCancellationRequested();

        // A manual check waits a moment for the lock (Off, then Notify, then "check now" in quick succession: the cancelled check is still unwinding); a tick does not.
        var (taken, held) = await _store.TryLockAsync(manual ? _options.ManualLockWait : TimeSpan.Zero, ct).ConfigureAwait(false);
        switch (taken)
        {
            case LockOutcome.Busy:
                return UpdateCheck.Refuse(UpdateRefusal.AnotherCheckRunning, "check.lock is held", fetched: false);
            case LockOutcome.Unavailable:
                return UpdateCheck.Refuse(UpdateRefusal.StateUnavailable, "check.lock cannot be taken", fetched: false);
        }

        using (held)
        {
            var now = _options.Clock.GetUtcNow();
            if (_store.TryRead(out var state) == StateRead.Unavailable)
            {
                // The file may be good and only held at this moment: a fresh state written over it would lose the record, and a check without a record to write is a check that cannot stop itself looping.
                return UpdateCheck.Refuse(UpdateRefusal.StateUnavailable, "state.json cannot be read", fetched: false);
            }

            if (UpdateSchedule.InBackoff(state, now))
            {
                return UpdateCheck.Wait(state.BackoffUntilUtc!.Value, fetched: false);
            }

            if (!manual && !UpdateSchedule.IsDue(state, now))
            {
                return UpdateCheck.NoCandidate(fetched: false);
            }

            // "I looked now" is written before the request: a crash or a hang in the request must not make the next start look again at once.
            state.LastCheckUtc = now;
            state.CheckGeneration = Guid.NewGuid().ToString("N");
            state.LastRefusal = null;
            if (manual)
            {
                state.UserCancelled = null; // the person asks again: a cancel from earlier no longer holds the background check back
            }

            if (!_store.TryWrite(state))
            {
                return UpdateCheck.Refuse(UpdateRefusal.StateUnavailable, "state.json cannot be written", fetched: false);
            }

            UpdateCheck result;
            AppVersion? read = null; // the version of the release once its answer was parsed, for a refusal that comes from a later request
            try
            {
                result = await FetchAsync(ct, v => read = v).ConfigureAwait(false);
            }
            catch (RateLimitedException limited)
            {
                var until = UpdateSchedule.BackoffUntil(now, limited.RetryAfter, limited.Reset);
                state.BackoffUntilUtc = until;
                _store.TryWrite(state);
                return UpdateCheck.Wait(until, fetched: true);
            }
            catch (UpdateHttpException refused)
            {
                result = UpdateCheck.Refuse(refused.Reason, refused.Message, fetched: true, UpdateRefusals.JudgedARelease(refused.Reason) ? read : null);
            }

            // What is remembered. A failure that judged no release (UpdateRefusals.IsOperational: no answer, an unreadable or cut-off answer, a redirect somewhere else,
            // this PC's own state) learned nothing about the release, so the candidate an earlier check found STAYS. Only an outcome that did judge one replaces it:
            // a candidate, "nothing newer" after the answer was parsed, or a refusal of the release's own rules.
            var operational = result is { Kind: UpdateCheckKind.Refused } && UpdateRefusals.IsOperational(result.Refusal);
            state.BackoffUntilUtc = null;
            if (!operational)
            {
                state.LatestVersion = result.Kind == UpdateCheckKind.Candidate ? result.Version!.Value.ToString() : null;
                state.LatestPageUrl = result.Kind == UpdateCheckKind.Candidate ? result.PageUrl : null;
            }

            state.LastRefusal = result.Kind == UpdateCheckKind.Refused ? result.Refusal.ToString() : null;
            state.RefusedVersion = result is { Kind: UpdateCheckKind.Refused, RefusedVersion: { } refusedVersion } ? refusedVersion.ToString() : null;

            // A release that is no longer offered (withdrawn, blocked, replaced by "nothing newer") is not applied: its stage goes. An operational failure learned nothing, so a stage stays.
            // state.json stops naming it FIRST, but the folder is cleared whether or not that write succeeded: a withdrawn release (possibly one pulled for safety) must fail CLOSED. If the write failed
            // the file still names it (the status may still say "prepared"), but the folder is gone, so the apply finds no stage and nothing is installed; the next start's tidy drops the record (a recorded stage whose folder is missing).
            var dropStage = !operational && state.Staged is { } stale && !(result.Kind == UpdateCheckKind.Candidate && result.Version is { } offered && stale.Tag == offered.Tag);
            if (dropStage)
            {
                state.Staged = null;
            }

            _store.TryWrite(state);
            if (dropStage)
            {
                StageCache.Clear(_options.StateFolder, localFolder: _options.LocalFolder);
            }

            return result;
        }
    }

    private async Task<UpdateCheck> FetchAsync(CancellationToken ct, Action<AppVersion> onVersionRead)
    {
        using var transport = _options.TransportFactory?.Invoke() ?? new UpdateHttp(_options.Running.ToString(), clock: _options.Clock);

        var json = await transport.GetLatestReleaseJsonAsync(ct).ConfigureAwait(false);
        if (!ReleaseParser.TryParse(json, out var release, out var why, out var detail))
        {
            return Refused(why, detail);
        }

        onVersionRead(release!.Version);

        // Newer than BOTH the running and the installed version. Same or older is not an error: there is just nothing to offer.
        var floor = _options.Installed is { } installed && installed > _options.Running ? installed : _options.Running;
        if (release.Version <= floor)
        {
            return UpdateCheck.NoCandidate(fetched: true);
        }

        // From here on the release has been read, so a refusal says which version it is about.
        UpdateCheck RefusedV(UpdateRefusal reason, string text) => UpdateCheck.Refuse(reason, text, fetched: true, release.Version);

        if (IsBlocked(release.Version))
        {
            return RefusedV(UpdateRefusal.BlockedTag, release.Tag + " is on the blocked list");
        }

        if (!ReleaseParser.TrySelect(release, out var assets, out why, out detail))
        {
            return RefusedV(why, detail);
        }

        var version = release.Version.ToString();

        // SHA256.txt first: it names the hashes of the other two. Its own API digest (if any) is checked against the bytes that came.
        var listBytes = await transport.GetSmallAssetAsync(
            UpdateEndpoints.AssetUrl(release.Tag, assets!.HashList.Name), assets.HashList.Size, Sha256List.MaxBytes, ct).ConfigureAwait(false);
        if (!ReleaseParser.DigestAgrees(assets.HashList.Digest, Hex(listBytes)))
        {
            return RefusedV(UpdateRefusal.DigestMismatch, "SHA256.txt is not what the release's digest says");
        }

        var list = Sha256List.Parse(Encoding.UTF8.GetString(listBytes));
        if (list.For(assets.Zip.Name) is not { } zipHash || list.For(assets.Manifest.Name) is not { } manifestHash)
        {
            return RefusedV(UpdateRefusal.HashListLine, "SHA256.txt has no single line for the zip and for the manifest");
        }

        if (!ReleaseParser.DigestAgrees(assets.Zip.Digest, zipHash) || !ReleaseParser.DigestAgrees(assets.Manifest.Digest, manifestHash))
        {
            return RefusedV(UpdateRefusal.DigestMismatch, "a digest of the release differs from SHA256.txt");
        }

        var manifestBytes = await transport.GetSmallAssetAsync(
            UpdateEndpoints.AssetUrl(release.Tag, assets.Manifest.Name), assets.Manifest.Size, Limits.Default.ManifestBytes, ct).ConfigureAwait(false);
        if (!string.Equals(Hex(manifestBytes), manifestHash, StringComparison.Ordinal))
        {
            return RefusedV(UpdateRefusal.ManifestHashMismatch, "the manifest is not the one SHA256.txt names");
        }

        if (!BundleManifest.TryParse(manifestBytes, out var manifest, out var verdict))
        {
            return RefusedV(UpdateRefusal.ManifestInvalid, verdict.ToString());
        }

        if (!string.Equals(manifest.Version, version, StringComparison.Ordinal))
        {
            return RefusedV(UpdateRefusal.ManifestVersionMismatch, $"the manifest is for {manifest.Version}, the tag for {version}");
        }

        // The delta assets, if the release has them and every rule holds. Never a refusal: without them the full zip below is the way (WP5 I6). No request: it reads what is already here.
        ValidatedDelta? delta;
        DeltaSkipReason deltaSkip;
        try
        {
            delta = ReleaseParser.TrySelectDelta(release, list, out deltaSkip);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A defect in the selection must not cost the person the update either.
            delta = null;
            deltaSkip = DeltaSkipReason.Internal;
        }

        // Everything the stage needs and nothing it must take on trust: the two small files as they were read and the numbers the zip is checked against. Only this code makes one.
        var validated = new ValidatedRelease
        {
            Tag = release.Tag,
            Version = release.Version,
            ZipUrl = UpdateEndpoints.AssetUrl(release.Tag, assets.Zip.Name),
            ZipSha256 = zipHash,
            ZipDeclaredBytes = assets.Zip.Size,
            ZipApiDigest = assets.Zip.Digest,
            HashListBytes = listBytes,
            HashListSha256 = Hex(listBytes),
            ManifestBytes = manifestBytes,
            ManifestSha256 = manifestHash,
            Manifest = manifest,
            Delta = delta,
            DeltaSkip = deltaSkip,
        };
        return UpdateCheck.FoundValidated(validated, release.PageUrl);
    }

    /// <summary>Whether a stage of this <paramref name="intent"/> may download in <paramref name="mode"/>: Automatic always, <see cref="StageIntent.UserPressed"/> also in Notify; never in Ask or Off.</summary>
    public static bool StageAllowed(UpdateMode mode, StageIntent intent) =>
        mode == UpdateMode.Automatic || (intent == StageIntent.UserPressed && mode == UpdateMode.Notify);

    /// <inheritdoc />
    public Task<UpdateStageResult> StageAsync(UpdateMode mode, UpdateCheck candidate, CancellationToken ct) => StageAsync(mode, candidate, ct, null, StageIntent.Automatic);

    /// <inheritdoc />
    public async Task<UpdateStageResult> StageAsync(UpdateMode mode, UpdateCheck candidate, CancellationToken ct, IProgress<StageProgress>? progress, StageIntent intent = StageIntent.Automatic)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        // The background check downloads the zip only in Automatic. A press of the update button is the person's consent, so it also downloads in Notify; Ask and Off refuse it too.
        if (!StageAllowed(mode, intent))
        {
            return UpdateStageResult.NotAttempted($"the mode is {mode}");
        }

        if (candidate.Kind != UpdateCheckKind.Candidate || candidate.Validated is not { } release)
        {
            return UpdateStageResult.NotAttempted("the candidate is not one a check validated");
        }

        if (_options.InstallFolder is not { } install)
        {
            return UpdateStageResult.NotAttempted("no install folder");
        }

        var placement = (_options.PlacementOf ?? InstallPlacement.Check)(install);
        if (!placement.CanSwap)
        {
            return UpdateStageResult.NotAttempted($"this install cannot take a swap: {placement.Kind}");
        }

        ct.ThrowIfCancellationRequested();

        // One stage at a time per install, and not while a check runs: the same lock (check.lock). A stage does not wait for it.
        var (taken, held) = await _store.TryLockAsync(TimeSpan.Zero, ct).ConfigureAwait(false);
        switch (taken)
        {
            case LockOutcome.Busy:
                return UpdateStageResult.Refuse(UpdateRefusal.AnotherCheckRunning, "check.lock is held");
            case LockOutcome.Unavailable:
                return UpdateStageResult.Refuse(UpdateRefusal.StateUnavailable, "check.lock cannot be taken");
        }

        using (held)
        {
            if (_store.TryRead(out var state) == StateRead.Unavailable)
            {
                return UpdateStageResult.Refuse(UpdateRefusal.StateUnavailable, "state.json cannot be read");
            }

            if (IsBlocked(release.Version))
            {
                return UpdateStageResult.Refuse(UpdateRefusal.BlockedTag, "this version is on the blocked list");
            }

            if (FindAttempt(state, release.Manifest.BuildId, release.ManifestSha256) is { Permanent: true })
            {
                return UpdateStageResult.NotAttempted("an earlier hand-off permanently refused this build");
            }

            // A stage that is already here is checked again in full (every file, length and hash); if it is whole it is kept and nothing is downloaded.
            if (state.Staged is { } existing && existing.Tag == release.Tag && existing.BuildId == release.Manifest.BuildId
                && string.Equals(existing.ManifestSha256, release.ManifestSha256, StringComparison.Ordinal)
                && await Task.Run(() => StageCache.IsIntact(_options.StateFolder, existing, ct, _options.LocalFolder), ct).ConfigureAwait(false))
            {
                StageCache.Clear(_options.StateFolder, keep: existing.Folder, localFolder: _options.LocalFolder);
                return UpdateStageResult.Done(existing, reused: true);
            }

            // The person cancelled this very download less than a day ago: the background check leaves it alone (a press of the button, or a manual check, does not).
            if (intent == StageIntent.UserPressed)
            {
                state.UserCancelled = null;
            }
            else if (state.UserCancelled is { } cancelledBefore && cancelledBefore.Tag == release.Tag
                && _options.Clock.GetUtcNow() - cancelledBefore.Utc is { } sinceCancel && sinceCancel >= TimeSpan.Zero && sinceCancel < CancelHold) // a clock set back does not extend the hold
            {
                return UpdateStageResult.NotAttempted("the download of this release was cancelled less than a day ago");
            }

            // A zip that the release itself published and that is bad (its contents are not its manifest, a program file has a broken signature) is bad every time: it is not downloaded again until
            // another release, or another zip under the same tag (a changed SHA256.txt), is offered. A zip that is not the one SHA256.txt names may be a transfer that was cut or a release that is still
            // being uploaded, so that one is asked again at the next check (a day later), and so is every failure of this PC or the network.
            if (state.StageRefusedTag == release.Tag && state.StageRefusedZipSha256 == release.ZipSha256
                && Enum.TryParse<UpdateRefusal>(state.StageRefusedReason, ignoreCase: false, out var before) && IsRemembered(before))
            {
                return UpdateStageResult.Refuse(before, "refused by an earlier stage of this release");
            }

            // Old stage folders go before a new one is made (and a stage that is not wanted any more with them). state.json stops naming the old stage FIRST and on disk: a stage that then ends with an
            // exception that nobody catches here (the inspector, a disk, anything unexpected) must not leave state.json pointing at a folder that is gone, which the status would report as "prepared".
            // If the record cannot be written, nothing is cleared: the record and the folder still agree.
            if (state.Staged is not null)
            {
                state.Staged = null;
                if (!_store.TryWrite(state))
                {
                    return UpdateStageResult.Refuse(UpdateRefusal.StateUnavailable, "state.json cannot be written");
                }
            }

            StageCache.Clear(_options.StateFolder, localFolder: _options.LocalFolder);

            using var transport = _options.TransportFactory?.Invoke() ?? new UpdateHttp(_options.Running.ToString(), clock: _options.Clock);
            var stager = new UpdateStager(
                transport,
                _options.SignatureInspector ?? new WindowsSignatureInspector(),
                Limits.Default,
                _options.DiskSpace ?? SystemDiskSpace.Instance,
                _options.DeltaSeams,
                _options.ZipStreamWrapper);

            var installed = RunnerHandOff.CurrentRecord(new TxPaths(install));
            StageRun? run = null;
            var viaDelta = false;
            long deltaBytes = 0;
            string? skip = null; // why the delta was not used: kept here and written with LastStageSource only when this stage succeeds (a failed or cancelled stage leaves the last good record as it was)
            string? skipDetail = null;
            try
            {
                // The delta first, when the release has one, it is switched on and this release's delta is not remembered as bad. It is never a judge (I6): whatever it does not stage, the full zip below does,
                // from the start, with a transaction of its own. A person's cancel and a rate limit end the stage as they do on the full path (no second download the person did not want, none the server said to wait for).
                if (_options.DeltaEnabled)
                {
                    if (release.Delta is not { } delta)
                    {
                        skip = nameof(DeltaReason.None);
                        skipDetail = null;
                    }
                    else if (state.DeltaBroken(release.Tag, delta.ZipSha256))
                    {
                        skip = nameof(DeltaReason.Broken);
                        skipDetail = null;
                    }
                    else
                    {
                        var attempt = await stager.RunDeltaAsync(release, _options.StateFolder, _options.LocalFolder ?? _options.StateFolder, install, installed, TxPaths.NewTx(), ct, progress).ConfigureAwait(false);
                        if (attempt.Staged is { } deltaStaged)
                        {
                            run = StageRun.Done(deltaStaged);
                            viaDelta = true;
                            deltaBytes = delta.ZipDeclaredBytes;
                            skip = null;
                            skipDetail = null;
                        }
                        else if (attempt.Reason == DeltaReason.Cancelled || ct.IsCancellationRequested)
                        {
                            // The person cancelled: whatever the delta ended with (a failure that raced the cancel is not a reason to download the full zip the person no longer wants), nothing is recorded about it.
                            return StageCancelled(state, release);
                        }
                        else if (attempt.Reason == DeltaReason.RateLimited && attempt.Limited is { } limitedDelta)
                        {
                            return StageRateLimited(state, limitedDelta);
                        }
                        else
                        {
                            // Diagnostics, and the ONE thing that is remembered: a delta that is proven bad (I9). Not a StageRefused*: the release is not refused, its delta is not used.
                            skip = attempt.Reason.ToString();

                            // An Internal failure is our own bug and the only record of it a user can send is here: what the stage said, cut short (diagnostics only, never read by a decision).
                            skipDetail = attempt.Reason == DeltaReason.Internal ? UpdateState.CutDetail(attempt.Detail) : null;
                            if (attempt.Reason == DeltaReason.Broken)
                            {
                                state.DeltaBrokenTag = release.Tag;
                                state.DeltaBrokenSha = delta.ZipSha256;
                                // Written NOW: the full stage below can end with an exception nobody catches here (a signature checker that throws), which would lose the memory and the next stage would
                                // download the same broken delta again. Staged is already null on disk (above), so this writes nothing that is not true; a failed write costs only that download.
                                _ = _store.TryWrite(state);
                            }
                        }
                    }
                }

                run ??= await stager.RunAsync(release, _options.StateFolder, _options.LocalFolder ?? _options.StateFolder, installed, TxPaths.NewTx(), ct, progress).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Not a refusal and not a failure: no StageRefused*, no backoff. The stager has removed what it made; the old stage was cleared above, so state.json must not name it any more.
                return StageCancelled(state, release);
            }
            catch (RateLimitedException limited)
            {
                return StageRateLimited(state, limited);
            }
            catch (UpdateHttpException refused)
            {
                run = StageRun.Fail(refused.Reason, refused.Message);
            }

            if (run.Staged is { } staged)
            {
                state.Staged = staged;
                state.StageRefusedTag = state.StageRefusedReason = state.StageRefusedZipSha256 = null;
                if (_options.DeltaEnabled)
                {
                    // The record of how THIS stage got its files, written together and only now that it has succeeded (a stage that failed, was cancelled or was told to wait leaves the last one as it was).
                    state.LastStageSource = viaDelta ? StageDiagnostics.Delta : StageDiagnostics.Full;
                    state.LastStageDeltaBytes = viaDelta ? deltaBytes : null;
                    state.LastDeltaSkip = skip;
                    state.LastDeltaSkipDetail = skipDetail;
                }
                else if (state.LastStageSource is not null || state.LastDeltaSkip is not null || state.LastDeltaSkipDetail is not null || state.LastStageDeltaBytes is not null)
                {
                    // The delta is off: a record left by an earlier stage with it on does not describe this one (a state that never had the delta on is not touched, byte for byte).
                    state.LastStageSource = null;
                    state.LastDeltaSkip = null;
                    state.LastDeltaSkipDetail = null;
                    state.LastStageDeltaBytes = null;
                }

                if (!_store.TryWrite(state))
                {
                    StageCache.Remove(staged.Folder);
                    return UpdateStageResult.Refuse(UpdateRefusal.StateUnavailable, "state.json cannot be written");
                }

                return UpdateStageResult.Done(staged, reused: false);
            }

            if (IsRemembered(run.Reason))
            {
                state.StageRefusedTag = release.Tag;
                state.StageRefusedReason = run.Reason.ToString();
                state.StageRefusedZipSha256 = release.ZipSha256;
            }

            _store.TryWrite(state);
            return UpdateStageResult.Refuse(run.Reason, run.Detail);
        }
    }

    /// <summary>The person cancelled the stage (the full path's or the delta's): remembered for a day against the background check; no StageRefused*, no backoff. The stager has removed what it made.</summary>
    private UpdateStageResult StageCancelled(UpdateState state, ValidatedRelease release)
    {
        state.UserCancelled = new CancelledStage(release.Tag, _options.Clock.GetUtcNow());
        _store.TryWrite(state);
        return UpdateStageResult.Cancelled("the download was cancelled");
    }

    /// <summary>The server said wait (the full path's request or the delta's): the schedule waits as long as it asked, and the stage is a refusal that is not remembered.</summary>
    private UpdateStageResult StageRateLimited(UpdateState state, RateLimitedException limited)
    {
        state.BackoffUntilUtc = UpdateSchedule.BackoffUntil(_options.Clock.GetUtcNow(), limited.RetryAfter, limited.Reset);
        _store.TryWrite(state);
        return UpdateStageResult.Refuse(UpdateRefusal.HttpError, "rate limited");
    }

    /// <inheritdoc />
    public void Tidy(AppVersion installed)
    {
        if (_store.TryLock(out var held) != LockOutcome.Acquired)
        {
            return; // somebody is checking or staging; the next start tidies
        }

        using (held)
        {
            if (_store.TryRead(out var state) == StateRead.Unavailable)
            {
                return; // the file is there and cannot be read now: nothing is written and no stage is cleared (the stage it names may be a good one); the next start tidies
            }

            var changed = false;
            if (AppVersion.TryParse(state.LatestVersion, out var candidate) && candidate <= installed)
            {
                state.LatestVersion = state.LatestPageUrl = null;
                changed = true;
            }

            // A record is dropped when it is not newer, is malformed, or names a folder that is no longer there (the check cleared it when the write that stopped naming it failed): it heals itself.
            if (state.Staged is { } staged && !(AppVersion.TryParse(staged.Version, out var stagedVersion) && stagedVersion > installed && staged.IsWellFormedFor(_options.StateFolder) && StageFolderExists(staged)))
            {
                state.Staged = null;
                changed = true;
            }

            if (state.StageRefusedTag is not null && !(AppVersion.TryParse(state.StageRefusedTag, out var refusedVersion) && refusedVersion > installed))
            {
                state.StageRefusedTag = state.StageRefusedReason = state.StageRefusedZipSha256 = null;
                changed = true;
            }

            if (state.DeltaBrokenTag is not null && !(AppVersion.TryParse(state.DeltaBrokenTag, out var brokenVersion) && brokenVersion > installed))
            {
                state.DeltaBrokenTag = state.DeltaBrokenSha = null;
                changed = true;
            }

            // Write first, clear after: if the record cannot be written, nothing is cleared (it still names the stage and the folder is still there); the next start tidies.
            if (!changed || _store.TryWrite(state))
            {
                StageCache.Clear(_options.StateFolder, keep: state.Staged?.Folder, localFolder: _options.LocalFolder);
            }
        }
    }

    /// <summary>Whether the files folder of a well-formed stage can still be opened the way <see cref="StageCache.IsIntact"/> opens it. A folder that is missing is not there; one that merely cannot be opened right now stays (the next start tries again).</summary>
    private bool StageFolderExists(StagedUpdate staged)
    {
        try
        {
            using var files = StageDirectory.Open(_options.LocalFolder ?? _options.StateFolder, staged.FilesFolder());
            return files is not null || Directory.Exists(staged.FilesFolder()) || File.Exists(staged.FilesFolder());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <inheritdoc />
    public void MarkResultShown(string tx)
    {
        if (!TxPaths.IsValidTx(tx) || _store.TryLock(out var held) != LockOutcome.Acquired)
        {
            return;
        }

        using (held)
        {
            if (_store.TryRead(out var state) == StateRead.Unavailable)
            {
                return; // not marked: the person is shown the result once more, and nothing else in the file is lost
            }

            if (state.ShownResultTx != tx)
            {
                state.ShownResultTx = tx;
                _store.TryWrite(state);
            }
        }
    }

    /// <inheritdoc />
    public void DiscardStage()
    {
        if (_store.TryLock(out var held) != LockOutcome.Acquired)
        {
            return;
        }

        using (held)
        {
            if (_store.TryRead(out var state) != StateRead.Unavailable)
            {
                DiscardStage(state);
            }
        }
    }

    /// <inheritdoc />
    public void RecordUserUpdateRefusal(string? reason, string? version)
    {
        try
        {
            if (_store.TryLock(out var held) != LockOutcome.Acquired)
            {
                return; // somebody is checking or staging; a sentence that cannot be kept is only not shown
            }

            using (held)
            {
                if (_store.TryRead(out var state) == StateRead.Unavailable)
                {
                    return; // a sentence that cannot be kept is only not shown
                }

                var next = reason is null ? null : new UserUpdateRefusal(reason, version, _options.Clock.GetUtcNow());
                if (state.LastUserUpdateRefusal is null && next is null)
                {
                    return;
                }

                state.LastUserUpdateRefusal = next;
                _store.TryWrite(state);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the sentence is a convenience: the state file that cannot be written is the case TryWrite already answers with false
        }
    }

    private void DiscardStage(UpdateState state)
    {
        state.Staged = null;
        if (_store.TryWrite(state))
        {
            StageCache.Clear(_options.StateFolder, localFolder: _options.LocalFolder);
        }
    }

    /// <summary>How long the background check leaves a release alone after the person cancelled its download.</summary>
    internal static readonly TimeSpan CancelHold = TimeSpan.FromHours(24);

    /// <summary>The stage refusals that are remembered by tag and zip hash: the zip is what was published and is bad in itself.</summary>
    internal static bool IsRemembered(UpdateRefusal reason) => reason is UpdateRefusal.BundleInvalid or UpdateRefusal.SignatureInvalid;

    private static UpdateCheck Refused(UpdateRefusal reason, string detail) => UpdateCheck.Refuse(reason, detail, fetched: true);

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
