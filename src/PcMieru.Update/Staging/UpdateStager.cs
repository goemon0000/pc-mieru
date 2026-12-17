using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Staging;

/// <summary>How one stage run ended: the stage, or the reason there is none.</summary>
internal sealed record StageRun(StagedUpdate? Staged, UpdateRefusal Reason, string Detail)
{
    public static StageRun Done(StagedUpdate staged) => new(staged, UpdateRefusal.None, string.Empty);

    public static StageRun Fail(UpdateRefusal reason, string detail) => new(null, reason, detail);
}

/// <summary>
/// How one delta stage run ended (WP5 3.2): the stage, or the reason there is none. <see cref="Limited"/> is set only for <see cref="DeltaReason.RateLimited"/> (the service waits as long as the server asked).
/// A run that was cancelled by the caller's token does not throw: it is <see cref="DeltaReason.Cancelled"/>.
/// </summary>
internal sealed record DeltaRun(StagedUpdate? Staged, DeltaReason Reason, string Detail, RateLimitedException? Limited = null)
{
    public static DeltaRun Done(StagedUpdate staged) => new(staged, DeltaReason.None, string.Empty);

    public static DeltaRun Fail(DeltaReason reason, string detail) => new(null, reason, detail);

    public static DeltaRun RateLimit(RateLimitedException limited) => new(null, DeltaReason.RateLimited, "rate limited", limited);
}

/// <summary>Seams of the delta path for tests (the production stager has none): where a line for the log goes, how a file of the install is opened, and where a copy-forward file is written.</summary>
internal sealed class DeltaSeams
{
    /// <summary>Receives the one line of an <see cref="DeltaReason.Internal"/> failure. Null: <see cref="System.Diagnostics.Trace.TraceError(string)"/>.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>See <see cref="DeltaCompose.CopyForward"/>.</summary>
    public Func<string, Stream>? OpenSource { get; init; }

    /// <summary>See <see cref="DeltaCompose.CopyForward"/>.</summary>
    public Func<string, string>? DestinationOf { get; init; }

    /// <summary>
    /// Maps the name an entry of the delta zip is created under (step 5) to the name the create callback is given. A real zip cannot make a normalised target leave <c>files\</c> (every name was
    /// checked against the outer manifest first), so a test that must see the containment rule reach the classification of the stage forces one here.
    /// </summary>
    public Func<string, string>? ExtractTargetOf { get; init; }

    /// <summary>Opens the delta zip (step 5) given its path. Null opens it for read with <see cref="FileShare.Read"/>. A test makes the file system fail at an exact byte of the read here.</summary>
    public Func<string, Stream>? OpenZip { get; init; }
}

/// <summary>
/// Makes one stage (DESIGN-B 3.3): downloads the zip of a release that a check validated and unpacks it into <c>L\update\&lt;id&gt;\cache\&lt;tx&gt;</c>.
///
/// <code>
/// cache\&lt;tx&gt;\SHA256.txt  release.manifest.json     the two small files exactly as the check read them (their hashes were checked against each other and against the API's digests)
/// cache\&lt;tx&gt;\bundle.zip.part                       the download (counted and hashed on the bytes that arrive), then renamed to bundle.zip
/// cache\&lt;tx&gt;\files\...                             the unpacked bundle, every file made with CreateNew, its length and hash checked while it is written
/// </code>
/// then the zip is removed (the files are what the swap uses). The order of the checks, each of which removes the whole folder when it fails: the byte limit (256 MiB) on the real stream, the SHA-256
/// of the zip against SHA256.txt and the API's digest, the zip itself against the outer manifest (<see cref="BundleZip.Extract"/>: every rule of the bundle checker, then each file written is counted
/// and hashed again), and the Authenticode signature of every program file that is new or changed.
///
/// <see cref="RunDeltaAsync"/> makes the same stage from the delta (WP5 3.2): the changed files from the delta zip, the others copied from the install folder, the same tree in the end.
///
/// This class is the only code of the feed that writes files; the transaction (<c>Transaction/</c>) is the only code that changes the install, and does not live here.
/// </summary>
internal sealed class UpdateStager(IFeedTransport transport, ISignatureInspector inspector, Limits limits, IDiskSpace disk, DeltaSeams? seams = null, Func<Stream, Stream>? wrapZip = null)
{
    /// <summary>Room that is asked for beyond the zip and the unpacked files (the state file, the small files, the zip's rename).</summary>
    internal const long SpaceMargin = 32L * 1024 * 1024;

    /// <param name="installed">What is installed now (the record, or the install's own manifest); null when it cannot be read, and then every program file is looked at.</param>
    /// <param name="progress">Told <see cref="StagePhase.Downloading"/> with the bytes that arrived (0 first, the whole zip last), then <see cref="StagePhase.Verifying"/> once the zip is whole. Called on the thread that reads the download.</param>
    public async Task<StageRun> RunAsync(ValidatedRelease release, string stateFolder, string localFolder, InstalledRecord? installed, string tx, CancellationToken ct, IProgress<StageProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(release);
        // A report is a courtesy to the screen: whatever the listener throws must not take the download down.
        progress = progress is null ? null : new GuardedProgress(progress);
        if (!TxPaths.IsValidTx(tx))
        {
            throw new ArgumentException("not a transaction id", nameof(tx));
        }

        using var state = StageDirectory.Open(localFolder, stateFolder);
        if (state is null)
        {
            return StageRun.Fail(UpdateRefusal.StageFailed, "the state path could not be opened safely");
        }

        var cache = StageLayout.CacheOf(stateFolder);
        var resolvedCache = Path.Combine(state.FullName, StageLayout.CacheFolderName);
        try
        {
            Directory.CreateDirectory(resolvedCache);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StageRun.Fail(UpdateRefusal.StageFailed, "the cache folder could not be made: " + ex.Message);
        }

        using var openedCache = StageDirectory.Open(localFolder, cache);
        if (openedCache is null || !openedCache.FullName.Equals(resolvedCache, StringComparison.OrdinalIgnoreCase))
        {
            return StageRun.Fail(UpdateRefusal.StageFailed, "the cache path could not be opened safely");
        }

        var folder = Path.Combine(openedCache.FullName, tx);
        var finished = false;
        try
        {
            Directory.CreateDirectory(folder);
            var stagedPath = Path.Combine(cache, tx);
            using var openedStage = StageDirectory.Open(localFolder, stagedPath);
            if (openedStage is null || !openedStage.FullName.Equals(folder, StringComparison.OrdinalIgnoreCase))
            {
                return StageRun.Fail(UpdateRefusal.StageFailed, "the stage path could not be opened safely");
            }

            var run = await StageAsync(release, folder, installed, ct, progress).ConfigureAwait(false);
            if (run.Staged is not { } staged)
            {
                return run;
            }

            using var files = StageDirectory.Open(localFolder, Path.Combine(stagedPath, StageLayout.FilesFolderName));
            if (files is null || !files.FullName.Equals(Path.Combine(folder, StageLayout.FilesFolderName), StringComparison.OrdinalIgnoreCase))
            {
                return StageRun.Fail(UpdateRefusal.StageFailed, "the unpacked stage path could not be opened safely");
            }

            finished = true;
            return StageRun.Done(staged with { Folder = stagedPath });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StageRun.Fail(UpdateRefusal.StageFailed, "the stage folder could not be made: " + ex.Message);
        }
        finally
        {
            if (!finished)
            {
                // Whatever went wrong, and a cancellation too: a half-made stage is never left behind (a folder that cannot be removed now is taken by the next stage).
                StageCache.Remove(folder);
            }
        }
    }

    /// <summary>
    /// The delta stage (WP5 3.2, steps 1 to 9): fetches the descriptor (app.json) and plans from the installed record before anything large is downloaded, downloads the delta zip, unpacks its entries
    /// (<see cref="BundleZip.ExtractSubset"/>), copies the other files of the release from <paramref name="installFolder"/> (read only), checks that the composed tree is the release and the signatures, and
    /// returns the same <see cref="StagedUpdate"/> as <see cref="RunAsync"/>. It never judges the release (I6): every failure is a <see cref="DeltaReason"/>, and the caller goes on with the full zip. Only
    /// <see cref="DeltaReason.Broken"/> is a cause that is proven to be in the delta's own bytes. The reason is chosen in a fixed order (<see cref="DeltaCompose.Classify"/>): the caller's cancellation, the rate limit,
    /// a name that left the stage (Broken, tested before the generic I/O clause), the network and the file system (Transient), anything else (Internal, logged). Whatever fails, <c>cache\&lt;tx&gt;</c> is removed.
    /// </summary>
    /// <param name="installFolder">The install folder (<c>I</c>) the unchanged files are copied from. Nothing in it is opened for write.</param>
    /// <param name="installed">What is installed now (the record, or the install's own manifest); null is <see cref="DeltaReason.NotApplicable"/>, before anything is fetched.</param>
    /// <param name="progress">As <see cref="RunAsync"/>, with <see cref="StageProgress.Source"/> = <see cref="StageSource.Delta"/>; the copy of the unchanged files is reported as <see cref="StagePhase.Verifying"/> with the bytes copied.</param>
    public async Task<DeltaRun> RunDeltaAsync(ValidatedRelease release, string stateFolder, string localFolder, string installFolder, InstalledRecord? installed, string tx, CancellationToken ct, IProgress<StageProgress>? progress = null)
    {
        progress = progress is null ? null : new GuardedProgress(progress);
        try
        {
            // The guards are inside the try: a delta that cannot even start is Internal (logged), and the caller goes on with the full path, which judges; it must never throw out of an attempt that is only an optimisation.
            ArgumentNullException.ThrowIfNull(release);
            ArgumentException.ThrowIfNullOrEmpty(installFolder);
            if (!TxPaths.IsValidTx(tx))
            {
                throw new ArgumentException("not a transaction id", nameof(tx));
            }

            if (release.Delta is not { } delta)
            {
                return DeltaRun.Fail(DeltaReason.NotApplicable, "the release carries no delta");
            }

            return await RunDeltaInStage(release, delta, stateFolder, localFolder, installFolder, installed, tx, ct, progress).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The order that matters is in Classify; this is only what the reason is made into.
            // A failure that arrives after the caller said stop is the stop (what Classify says of an OperationCanceledException, and also of a StageContainmentException or an I/O failure that raced it): a cancel remembers nothing.
            var reason = ct.IsCancellationRequested ? DeltaReason.Cancelled : DeltaCompose.Classify(ex, ct);
            return reason switch
            {
                DeltaReason.Cancelled => DeltaRun.Fail(DeltaReason.Cancelled, "the stage was cancelled"),
                DeltaReason.RateLimited when ex is RateLimitedException limited => DeltaRun.RateLimit(limited),
                _ => Lost(reason, $"{ex.GetType().Name}: {ex.Message}"),
            };
        }
    }

    /// <summary>The folders of the delta stage, opened as <see cref="RunAsync"/> opens them; whatever does not end in a stage removes <c>cache\&lt;tx&gt;</c>.</summary>
    private async Task<DeltaRun> RunDeltaInStage(ValidatedRelease release, ValidatedDelta delta, string stateFolder, string localFolder, string installFolder, InstalledRecord? installed, string tx, CancellationToken ct, IProgress<StageProgress>? progress)
    {
        using var state = StageDirectory.Open(localFolder, stateFolder);
        if (state is null)
        {
            return Lost(DeltaReason.Transient, "the state path could not be opened safely");
        }

        var cache = StageLayout.CacheOf(stateFolder);
        var resolvedCache = Path.Combine(state.FullName, StageLayout.CacheFolderName);
        Directory.CreateDirectory(resolvedCache);

        using var openedCache = StageDirectory.Open(localFolder, cache);
        if (openedCache is null || !openedCache.FullName.Equals(resolvedCache, StringComparison.OrdinalIgnoreCase))
        {
            return Lost(DeltaReason.Transient, "the cache path could not be opened safely");
        }

        var folder = Path.Combine(openedCache.FullName, tx);
        var finished = false;
        try
        {
            Directory.CreateDirectory(folder);
            var stagedPath = Path.Combine(cache, tx);
            using var openedStage = StageDirectory.Open(localFolder, stagedPath);
            if (openedStage is null || !openedStage.FullName.Equals(folder, StringComparison.OrdinalIgnoreCase))
            {
                return Lost(DeltaReason.Transient, "the stage path could not be opened safely");
            }

            var run = await DeltaAsync(release, delta, folder, installFolder, installed, ct, progress).ConfigureAwait(false);
            if (run.Staged is not { } staged)
            {
                return run;
            }

            using var files = StageDirectory.Open(localFolder, Path.Combine(stagedPath, StageLayout.FilesFolderName));
            if (files is null || !files.FullName.Equals(Path.Combine(folder, StageLayout.FilesFolderName), StringComparison.OrdinalIgnoreCase))
            {
                return Lost(DeltaReason.Transient, "the unpacked stage path could not be opened safely");
            }

            finished = true;
            return DeltaRun.Done(staged with { Folder = stagedPath });
        }
        finally
        {
            if (!finished)
            {
                // Whatever went wrong, and a cancellation too: a half-made stage is never left behind (a folder that cannot be removed now is taken by the next stage).
                StageCache.Remove(folder);
            }
        }
    }

    private async Task<DeltaRun> DeltaAsync(ValidatedRelease release, ValidatedDelta delta, string folder, string installFolder, InstalledRecord? installed, CancellationToken ct, IProgress<StageProgress>? progress)
    {
        // The two small files and the numbers must be what the check made them, as for the full path. Nothing but our own code can break this: Internal, and the full path judges.
        if (!string.Equals(Sha256Of(release.HashListBytes), release.HashListSha256, StringComparison.Ordinal)
            || !string.Equals(Sha256Of(release.ManifestBytes), release.ManifestSha256, StringComparison.Ordinal)
            || release.Manifest.Version != release.Version.ToString())
        {
            return Lost(DeltaReason.Internal, "the held small files are not what the check validated");
        }

        // Step 1, plan before any download. Nothing recorded as installed: nothing to copy from.
        if (installed is null)
        {
            return Lost(DeltaReason.NotApplicable, "nothing is recorded as installed");
        }

        // app.json: a fetch that failed or came back short is Transient (the transport throws for the first, the length is ours to compare); a COMPLETE body that is not the named one is the release's fault (I2).
        var descriptorBytes = await transport.GetSmallAssetAsync(delta.DescriptorUrl, delta.DescriptorDeclaredBytes, limits.DeltaDescriptorBytes, ct).ConfigureAwait(false);
        if (descriptorBytes.LongLength != delta.DescriptorDeclaredBytes)
        {
            return Lost(DeltaReason.Transient, $"the descriptor is {descriptorBytes.LongLength} bytes, the release says {delta.DescriptorDeclaredBytes}");
        }

        var descriptorSha = Sha256Of(descriptorBytes);
        if (!string.Equals(descriptorSha, delta.DescriptorSha256, StringComparison.Ordinal) || !ReleaseParser.DigestAgrees(delta.DescriptorApiDigest, descriptorSha))
        {
            return Lost(DeltaReason.Broken, "the descriptor is not the one SHA256.txt (or the release's digest) names");
        }

        if (!DeltaDescriptor.TryParse(descriptorBytes, limits, out var descriptor, out var parsed))
        {
            return Lost(DeltaReason.Broken, $"the descriptor does not parse: {parsed}");
        }

        var judged = descriptor.Validate(release.Manifest, release.ManifestSha256);
        if (!judged.Ok)
        {
            return Lost(DeltaReason.Broken, $"the descriptor is not the release's: {judged}");
        }

        var plan = DeltaCompose.Plan(release.Manifest, descriptor, installed);
        if (!plan.Verdict.Ok)
        {
            return Lost(plan.Verdict.Reason, plan.Verdict.Detail);
        }

        // Step 2, room for the delta zip, the whole unpacked release and the margin.
        ct.ThrowIfCancellationRequested();
        var need = checked(delta.ZipDeclaredBytes + release.Manifest.Files.Sum(f => f.Bytes) + SpaceMargin);
        var free = disk.FreeBytes(folder);
        if (free < need)
        {
            return Lost(DeltaReason.NoSpace, $"not enough room: {free} bytes are free, {need} are needed");
        }

        // Step 3, the two small files exactly as the full path writes them.
        WriteNew(Path.Combine(folder, StageLayout.HashListFileName), release.HashListBytes);
        WriteNew(Path.Combine(folder, StageLayout.ManifestFileName), release.ManifestBytes);

        // Step 4, the delta zip into a .part file, with the transport, the byte limit, the stall timer and the progress of the full zip.
        var part = Path.Combine(folder, StageLayout.DeltaZipPartName);
        var zip = Path.Combine(folder, StageLayout.DeltaZipFileName);
        AssetDownload download;
        await using (var destination = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 80 * 1024, FileOptions.Asynchronous))
        {
            progress?.Report(new StageProgress(StagePhase.Downloading, 0, delta.ZipDeclaredBytes, StageSource.Delta));
            var forward = progress is null ? null : new DownloadForward(progress, delta.ZipDeclaredBytes, StageSource.Delta);
            download = await transport.DownloadAssetAsync(delta.ZipUrl, delta.ZipDeclaredBytes, limits.ZipBytes, destination, ct, forward).ConfigureAwait(false);
        }

        progress?.Report(new StageProgress(StagePhase.Verifying, download.Bytes, delta.ZipDeclaredBytes, StageSource.Delta));

        // A body of another length than the release declared (cut short, or longer: a proxy, a truncation) cannot be blamed on the delta; only a complete body of the declared length whose hash is wrong is Broken (I9).
        if (download.Bytes != delta.ZipDeclaredBytes)
        {
            return Lost(DeltaReason.Transient, $"the delta zip is {download.Bytes} bytes, the release says {delta.ZipDeclaredBytes}");
        }

        if (!string.Equals(download.Sha256, delta.ZipSha256, StringComparison.Ordinal) || !ReleaseParser.DigestAgrees(delta.ZipApiDigest, download.Sha256))
        {
            return Lost(DeltaReason.Broken, "the delta zip is not the one SHA256.txt (or the release's digest) names");
        }

        File.Move(part, zip);

        // Steps 5 to 8 are file work and CPU: off the caller's thread, as the unpacking of the full path.
        var refused = await Task.Run(() => Compose(release, descriptor, plan, folder, zip, installFolder, installed, ct, progress), ct).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        // Step 9, the same StagedUpdate as the full path makes.
        return DeltaRun.Done(new StagedUpdate
        {
            Version = release.Version.ToString(),
            BuildId = release.Manifest.BuildId,
            Tag = release.Tag,
            Folder = folder,
            ManifestSha256 = release.ManifestSha256,
        });
    }

    /// <summary>Steps 5 to 8 of <see cref="RunDeltaAsync"/>. Null when the tree is composed and checked; otherwise why not.</summary>
    private DeltaRun? Compose(ValidatedRelease release, DeltaDescriptor descriptor, DeltaPlan plan, string folder, string zip, string installFolder, InstalledRecord installed, CancellationToken ct, IProgress<StageProgress>? progress)
    {
        var version = release.Version.ToString();
        var files = Path.Combine(folder, StageLayout.FilesFolderName);
        Directory.CreateDirectory(files);
        using var opened = StageDirectory.Open(folder, files);
        if (opened is null)
        {
            return Lost(DeltaReason.Transient, "the files folder could not be opened safely");
        }

        // Step 5, the subset of the zip, with the delta path's own create callback (a name that leaves the stage is a StageContainmentException, not an IOException).
        var createInto = DeltaCompose.CreateInto(files, ct);
        Func<string, Stream> create = seams?.ExtractTargetOf is { } retarget ? name => createInto(retarget(name)) : createInto;
        BundleResult extracted;
        bool ioFailureSeen;
        using (var file = seams?.OpenZip is { } open ? open(zip) : new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var source = new WatchingStream(file))
        {
            extracted = BundleZip.ExtractSubset(source, version, release.Manifest, descriptor.Files, limits, create);
            ioFailureSeen = source.Failure is not null;
        }

        // The bundle code turns an I/O failure of the directory or a local header into a fault of the zip, so the verdict is made here, from what the file system did (I9): a refusal that came with an I/O failure
        // is Transient; one that did not is the delta's own bytes (Broken), unless the file is no longer the bytes whose hash was checked (a file that changed or was cut under us is not the delta's fault).
        var step = DeltaCompose.FromExtraction(extracted, ioFailureSeen);
        if (!step.Ok && step.Reason == DeltaReason.Broken && !IsStillTheDownload(zip, release.Delta!.ZipSha256))
        {
            step = DeltaStep.Fail(DeltaReason.Transient, $"the delta zip is no longer the downloaded bytes ({extracted.Fault})");
        }

        if (!step.Ok)
        {
            return Lost(step.Reason, "the delta zip: " + step.Detail);
        }

        File.Delete(zip); // the unpacked files are what the swap takes; the zip is not kept

        // Step 6, the unchanged files from the install, read only. Reported as Verifying with the bytes copied (the zip's own bytes are done).
        ct.ThrowIfCancellationRequested();
        var total = plan.CopyForward.Sum(c => c.Bytes);
        progress?.Report(new StageProgress(StagePhase.Verifying, 0, total, StageSource.Delta));
        step = DeltaCompose.CopyForward(plan.CopyForward, installFolder, files, ct, progress is null ? null : new CopyForwardProgress(progress, total), seams?.OpenSource, seams?.DestinationOf);
        if (!step.Ok)
        {
            return Lost(step.Reason, "copy-forward: " + step.Detail);
        }

        // Step 7, the tree is the release (I4).
        ct.ThrowIfCancellationRequested();
        step = DeltaCompose.CheckComposed(files, version, release.Manifest);
        if (!step.Ok)
        {
            return Lost(step.Reason, "the composed tree: " + step.Detail);
        }

        // Step 8, the signatures as the full path looks at them. A tree that is the release's, byte for byte, and is refused here is refused by the full path too; the full path is the judge and says so,
        // so the delta does not blame itself or the release: Internal (logged, not remembered).
        ct.ThrowIfCancellationRequested();
        if (CheckSignatures(release, files, installed, ct) is { } signature)
        {
            return Lost(DeltaReason.Internal, "a signature refused the composed tree: " + signature.Detail);
        }

        return null;
    }

    /// <summary>A failed run with its reason. An <see cref="DeltaReason.Internal"/> failure is our own bug: it is logged, with what it names (the only record of it besides the diagnostics).</summary>
    private DeltaRun Lost(DeltaReason reason, string detail)
    {
        if (reason == DeltaReason.Internal)
        {
            try
            {
                (seams?.Log ?? DefaultLog)("PC Mieru delta stage, internal problem: " + detail);
            }
            catch (Exception)
            {
                // a log that cannot be written is not a reason to stop
            }
        }

        return DeltaRun.Fail(reason, detail);
    }

    private static void DefaultLog(string line) => System.Diagnostics.Trace.TraceError(line);

    private async Task<StageRun> StageAsync(ValidatedRelease release, string folder, InstalledRecord? installed, CancellationToken ct, IProgress<StageProgress>? progress)
    {
        // The two small files and the numbers must be what the check made them (a ValidatedRelease is built in one place, but a stage does not rest on that).
        if (!string.Equals(Sha256Of(release.HashListBytes), release.HashListSha256, StringComparison.Ordinal)
            || !string.Equals(Sha256Of(release.ManifestBytes), release.ManifestSha256, StringComparison.Ordinal)
            || release.Manifest.Version != release.Version.ToString())
        {
            return StageRun.Fail(UpdateRefusal.ManifestHashMismatch, "the held small files are not what the check validated");
        }

        try
        {
            var need = checked(release.ZipDeclaredBytes + release.Manifest.Files.Sum(f => f.Bytes) + SpaceMargin);
            var free = disk.FreeBytes(folder);
            if (free < need)
            {
                return StageRun.Fail(UpdateRefusal.StageFailed, $"not enough room: {free} bytes are free, {need} are needed");
            }

            WriteNew(Path.Combine(folder, StageLayout.HashListFileName), release.HashListBytes);
            WriteNew(Path.Combine(folder, StageLayout.ManifestFileName), release.ManifestBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StageRun.Fail(UpdateRefusal.StageFailed, "the stage folder could not be made: " + ex.Message);
        }

        // The zip: the only request of the stage. It goes into a .part file, is counted and hashed as it arrives, and is renamed only when it is whole and is the one that was named.
        var part = Path.Combine(folder, StageLayout.ZipPartName);
        var zip = Path.Combine(folder, StageLayout.ZipFileName);
        AssetDownload download;
        try
        {
            await using (var destination = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 80 * 1024, FileOptions.Asynchronous))
            {
                progress?.Report(new StageProgress(StagePhase.Downloading, 0, release.ZipDeclaredBytes));
                var forward = progress is null ? null : new DownloadForward(progress, release.ZipDeclaredBytes);
                download = await transport.DownloadAssetAsync(release.ZipUrl, release.ZipDeclaredBytes, limits.ZipBytes, destination, ct, forward).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StageRun.Fail(UpdateRefusal.StageFailed, "the download could not be written: " + ex.Message);
        }

        // The zip is whole: from here the time goes on hashing, unpacking and signatures, not on the network.
        progress?.Report(new StageProgress(StagePhase.Verifying, download.Bytes, release.ZipDeclaredBytes));

        if (!string.Equals(download.Sha256, release.ZipSha256, StringComparison.Ordinal)
            || !ReleaseParser.DigestAgrees(release.ZipApiDigest, download.Sha256))
        {
            return StageRun.Fail(UpdateRefusal.ZipHashMismatch, "the zip is not the one SHA256.txt (or the release's digest) names");
        }

        try
        {
            File.Move(part, zip);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StageRun.Fail(UpdateRefusal.StageFailed, "the download could not be renamed: " + ex.Message);
        }

        // Unpacking and the signatures are file work and CPU: off the caller's thread (the caller may be the window's).
        var unpacked = await Task.Run(() => Unpack(release, folder, zip, installed, ct), ct).ConfigureAwait(false);
        if (unpacked is not null)
        {
            return unpacked;
        }

        return StageRun.Done(new StagedUpdate
        {
            Version = release.Version.ToString(),
            BuildId = release.Manifest.BuildId,
            Tag = release.Tag,
            Folder = folder,
            ManifestSha256 = release.ManifestSha256,
        });
    }

    /// <returns>Null when the files are unpacked and their signatures are acceptable; otherwise why not.</returns>
    private StageRun? Unpack(ValidatedRelease release, string folder, string zip, InstalledRecord? installed, CancellationToken ct)
    {
        var files = Path.Combine(folder, StageLayout.FilesFolderName);
        try
        {
            Directory.CreateDirectory(files);
            using var opened = StageDirectory.Open(folder, files);
            if (opened is null)
            {
                return StageRun.Fail(UpdateRefusal.StageFailed, "the files folder could not be opened safely");
            }

            var root = Path.GetFullPath(files) + Path.DirectorySeparatorChar;

            using (var file = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var source = wrapZip is null ? file : wrapZip(file); // the test seam (a read that fails part-way); the product reads the file itself
                var result = BundleZip.Extract(source, release.Version.ToString(), release.Manifest, limits, name =>
                {
                    ct.ThrowIfCancellationRequested();
                    var target = Path.GetFullPath(TxPaths.Under(files, name));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException($"'{name}' would be written outside the stage");
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    return new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 80 * 1024);
                }, BundleFloor.ForThisBuild);
                if (!result.Ok)
                {
                    // A zip that could not be READ (the disk, a lock, a scanner holding it) says nothing about the release: it is not remembered as bad (StageFailed), so the next check tries again.
                    // Anything else is a judgement of what the zip IS (BundleInvalid, remembered by tag and zip hash), a deflate stream that is broken included.
                    return StageRun.Fail(result.Fault == BundleFault.ReadFailed && result.IoFailure ? UpdateRefusal.StageFailed : UpdateRefusal.BundleInvalid, $"{result.Fault}: {result.Detail}");
                }
            }

            File.Delete(zip); // the unpacked files are what the swap takes; the zip is not kept
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StageRun.Fail(UpdateRefusal.StageFailed, "the files could not be written: " + ex.Message);
        }

        // A link anywhere in what was just written would be a way out of the stage folder: refuse, as the check of an old stage does.
        if (Directory.EnumerateFileSystemEntries(files, "*", SearchOption.AllDirectories).Any(e => new FileInfo(e).Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            return StageRun.Fail(UpdateRefusal.StageFailed, "the unpacked folder contains a link");
        }

        return CheckSignatures(release, files, installed, ct);
    }

    /// <summary>
    /// Authenticode of every program file whose hash differs from the installed record (a file that did not change is the one that is installed). Valid and Unsigned pass; one Invalid refuses the whole
    /// candidate. The identity of a signer is not compared yet: see <see cref="SignaturePolicy"/> (DESIGN-B 12).
    /// </summary>
    private StageRun? CheckSignatures(ValidatedRelease release, string files, InstalledRecord? installed, CancellationToken ct)
    {
        foreach (var file in release.Manifest.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (!SignaturePolicy.IsProgramFile(file.Path) || (installed is not null && installed.TryGet(file.Path, out var current) && string.Equals(current.Sha256, file.Sha256, StringComparison.Ordinal)))
            {
                continue;
            }

            var signature = inspector.Inspect(TxPaths.Under(files, file.Path));
            if (SignaturePolicy.Check(file.Path, signature) is { } why)
            {
                // A check that did not finish stops the candidate too, but is not remembered against the release.
                return StageRun.Fail(SignaturePolicy.IsUnverifiable(signature) ? UpdateRefusal.StageFailed : UpdateRefusal.SignatureInvalid, why);
            }
        }

        return null;
    }

    /// <summary>Passes the reports on and swallows what the listener throws (a screen part touched from the wrong thread, a closed window).</summary>
    private sealed class GuardedProgress(IProgress<StageProgress> target) : IProgress<StageProgress>
    {
        public void Report(StageProgress value)
        {
            try
            {
                target.Report(value);
            }
            catch (Exception)
            {
                // the download does not depend on who is listening
            }
        }
    }

    /// <summary>Turns the transport's byte count into a <see cref="StageProgress"/>, on the spot (not posted: the order of the reports is the order of the bytes).</summary>
    private sealed class DownloadForward(IProgress<StageProgress> target, long total, StageSource source = StageSource.Full) : IProgress<long>
    {
        public void Report(long value) => target.Report(new StageProgress(StagePhase.Downloading, value, total, source));
    }

    /// <summary>
    /// Turns the number of bytes of each chunk the copy-forward wrote into a running count, reported as <see cref="StagePhase.Verifying"/> of the delta: about every <see cref="Step"/> bytes, and once more when
    /// the count reaches the total. Called on the thread that copies (one at a time).
    /// </summary>
    private sealed class CopyForwardProgress(IProgress<StageProgress> target, long total) : IProgress<long>
    {
        private const long Step = 1024 * 1024;
        private long _done;
        private long _reported;

        public void Report(long chunk)
        {
            _done += chunk;
            if (_done - _reported >= Step || (_done >= total && _reported < _done))
            {
                _reported = _done;
                target.Report(new StageProgress(StagePhase.Verifying, _done, total, StageSource.Delta));
            }
        }
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static string Sha256Of(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    /// <summary>Whether the file on disk still has the hash the download had. A file that cannot be read now is not the download either.</summary>
    private static bool IsStillTheDownload(string zip, string sha256)
    {
        try
        {
            using var stream = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read);
            return string.Equals(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)), sha256, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
