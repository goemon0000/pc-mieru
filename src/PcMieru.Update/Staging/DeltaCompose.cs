using System.Security.Cryptography;
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Staging;

/// <summary>Why a delta stage did not happen (WP5 design 3.2, I9). Only <see cref="Broken"/> is remembered for a release; every other reason is planned again on the next attempt.</summary>
internal enum DeltaReason
{
    /// <summary>It did not fail (the step passed).</summary>
    None = 0,

    /// <summary>The cause is proven to be in the delta's own bytes: remembered for (tag, delta zip sha).</summary>
    Broken,

    /// <summary>A stall, a dropped connection, a file system error (a lock, a sharing violation): not remembered.</summary>
    Transient,

    /// <summary>The installed files are not the base (a mixed or modified install), or a source path is not under the install folder: not remembered, planned again.</summary>
    NotApplicable,

    /// <summary>Our own bug: a destination path outside the stage, a composed tree that is not the release, a count that is wrong. Logged, not remembered.</summary>
    Internal,

    /// <summary>The person stopped it.</summary>
    Cancelled,

    /// <summary>The network said wait (<see cref="RateLimitedException"/>): as today, no fallback to a full download.</summary>
    RateLimited,

    /// <summary>The volume has not the room the delta stage needs (the delta zip, the whole unpacked release and the margin): not remembered, planned again.</summary>
    NoSpace,
}

/// <summary>The result of one step of the delta path: it passed, or why it did not.</summary>
internal readonly record struct DeltaStep(bool Ok, DeltaReason Reason, string Detail)
{
    public static DeltaStep Pass { get; } = new(true, DeltaReason.None, string.Empty);

    public static DeltaStep Fail(DeltaReason reason, string detail) => new(false, reason, detail);
}

/// <summary>A file the delta does not carry: it is copied from the installed folder. The length and hash are the OUTER manifest's, the only thing the copy is judged against.</summary>
internal sealed record DeltaCopy(string Path, long Bytes, string Sha256);

/// <summary>What the planning step found: <see cref="Verdict"/> passes when every file the delta does not carry is in the installed record with the outer manifest's bytes.</summary>
internal sealed record DeltaPlan(DeltaStep Verdict, IReadOnlyList<DeltaCopy> CopyForward);

/// <summary>
/// Raised by the delta path's create callback when an entry name of the delta ZIP would be written outside the stage folder (I8). It derives from <see cref="Exception"/> and NOT from
/// <see cref="IOException"/>, so that no generic I/O clause can reclassify it as a transient error (V21): <see cref="DeltaCompose.Classify"/> answers <see cref="DeltaReason.Broken"/>,
/// because the name came from the zip's own bytes.
/// </summary>
internal sealed class StageContainmentException(string message) : Exception(message);

/// <summary>
/// The library part of the delta stage (WP5 design 3.2, steps 1, 5, 6 and 7): the plan, the create callback of the subset extraction, the copy-forward of the unchanged files from the
/// installed folder, the check of the composed tree, and the classification of what went wrong. It does not download and does not touch the feed state; <see cref="UpdateStager.RunDeltaAsync"/>
/// calls it (WP 5g). The delta path's code is its own on purpose, so that <see cref="UpdateStager.Unpack"/>'s create callback needs no change.
/// </summary>
internal static class DeltaCompose
{
    private const int Chunk = 80 * 1024;

    /// <summary>
    /// Step 1, the part that needs the installed record: for every file of <paramref name="outer"/> that <paramref name="descriptor"/> does not carry, the record must have the SAME ordinal
    /// path with the same length and hash (the record itself looks paths up ignoring case, so the spelling is compared here). Otherwise <see cref="DeltaReason.NotApplicable"/>, before anything is downloaded.
    /// </summary>
    public static DeltaPlan Plan(BundleManifest outer, DeltaDescriptor descriptor, InstalledRecord? installed)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(descriptor);

        if (installed is null)
        {
            return new DeltaPlan(DeltaStep.Fail(DeltaReason.NotApplicable, "nothing is recorded as installed"), []);
        }

        var carried = new HashSet<string>(descriptor.Files, StringComparer.Ordinal);
        var copy = new List<DeltaCopy>();
        foreach (var file in outer.Files)
        {
            if (carried.Contains(file.Path))
            {
                continue;
            }

            if (!installed.TryGet(file.Path, out var have) || !string.Equals(have.Path, file.Path, StringComparison.Ordinal))
            {
                return new DeltaPlan(DeltaStep.Fail(DeltaReason.NotApplicable, $"'{BundleNames.Show(file.Path)}' is not in the installed record under that name"), []);
            }

            if (have.Bytes != file.Bytes || !string.Equals(have.Sha256, file.Sha256, StringComparison.Ordinal))
            {
                return new DeltaPlan(DeltaStep.Fail(DeltaReason.NotApplicable, $"'{BundleNames.Show(file.Path)}' is not the file the delta expects"), []);
            }

            copy.Add(new DeltaCopy(file.Path, file.Bytes, file.Sha256));
        }

        return new DeltaPlan(DeltaStep.Pass, copy);
    }

    /// <summary>
    /// The create callback of <see cref="BundleZip.ExtractSubset"/> (step 5): the target is normalised with <see cref="Path.GetFullPath(string)"/> and must lie under <paramref name="files"/>;
    /// a name that does not throws <see cref="StageContainmentException"/>. The file is created new, never over something.
    /// </summary>
    public static Func<string, Stream> CreateInto(string files, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(files);
        var root = Root(files);
        var plainRoot = Root(Plain(files));
        return name =>
        {
            ct.ThrowIfCancellationRequested();
            string target;
            string plainTarget;
            try
            {
                var joined = TxPaths.Under(files, name);
                target = Path.GetFullPath(joined);
                plainTarget = Path.GetFullPath(Plain(joined)); // ".." is folded here; on an extended-length path (what a stage folder is) the OS would not fold it
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                throw new StageContainmentException($"'{BundleNames.Show(name)}' is not a path under the stage");
            }

            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !plainTarget.StartsWith(plainRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new StageContainmentException($"'{BundleNames.Show(name)}' would be written outside the stage");
            }

            // Whatever a zip entry is called, only a name a bundle may have is written (a drive, a stream, a device, a trailing dot or a dot segment is not): the check of the paths above is textual.
            var named = BundleNames.Check(name);
            if (!named.Ok)
            {
                throw new StageContainmentException($"'{BundleNames.Show(name)}' is not a name a bundle may have: {named}");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            return new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, Chunk);
        };
    }

    /// <summary>
    /// Step 6: copies every item from <paramref name="installedRoot"/> into <paramref name="files"/>, hashing the bytes AS THEY ARE WRITTEN (not before: a hash taken first and a copy after would leave a gap in which the
    /// source could change), and judging them against the outer manifest's length and hash. Nothing is opened until the names of ALL items are contained: the source under the install folder (a violation is
    /// <see cref="DeltaReason.NotApplicable"/>), the destination under the stage (a violation is <see cref="DeltaReason.Internal"/>, our own bug). A source file or any folder between it and the install folder that
    /// is a link is refused (NotApplicable); a file that is missing, longer, shorter or of another hash is NotApplicable; an I/O error is <see cref="DeltaReason.Transient"/>. Cancellation throws per chunk.
    /// </summary>
    /// <param name="progress">Receives the number of bytes of each chunk copied.</param>
    /// <param name="openSource">A seam for tests: opens the source. Null opens the file with <see cref="FileShare.Read"/> | <see cref="FileShare.Delete"/>.</param>
    /// <param name="destinationOf">A seam for tests: the path a name is copied to. Null is the name under the stage folder. With the default, a destination that is outside the stage
    /// cannot happen when the source is inside the install folder (the same name is applied to both roots), so the check of the destination is only reachable through this seam.</param>
    public static DeltaStep CopyForward(
        IReadOnlyList<DeltaCopy> items,
        string installedRoot,
        string files,
        CancellationToken ct,
        IProgress<long>? progress = null,
        Func<string, Stream>? openSource = null,
        Func<string, string>? destinationOf = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentException.ThrowIfNullOrEmpty(installedRoot);
        ArgumentException.ThrowIfNullOrEmpty(files);

        var sourceRoot = Root(installedRoot);
        var destinationRoot = Root(files);
        var plainSourceRoot = Root(Plain(installedRoot));
        var plainDestinationRoot = Root(Plain(files));
        var targets = new List<(DeltaCopy Item, string Source, string Destination)>(items.Count);
        foreach (var item in items)
        {
            string source;
            string plainSource;
            string destination;
            string plainDestination;
            try
            {
                var sourcePath = TxPaths.Under(installedRoot, item.Path);
                source = Path.GetFullPath(sourcePath);
                plainSource = Path.GetFullPath(Plain(sourcePath)); // ".." is folded here even where the root is an extended-length path (the OS does not fold it there)
                if (!source.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase) || !plainSource.StartsWith(plainSourceRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return DeltaStep.Fail(DeltaReason.NotApplicable, $"'{BundleNames.Show(item.Path)}' is outside the installed folder");
                }

                var destinationPath = destinationOf is null ? TxPaths.Under(files, item.Path) : destinationOf(item.Path);
                destination = Path.GetFullPath(destinationPath);
                plainDestination = Path.GetFullPath(Plain(destinationPath));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                return DeltaStep.Fail(DeltaReason.Internal, $"'{BundleNames.Show(item.Path)}' is not a path: {ex.GetType().Name}");
            }

            if (!destination.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase) || !plainDestination.StartsWith(plainDestinationRoot, StringComparison.OrdinalIgnoreCase))
            {
                return DeltaStep.Fail(DeltaReason.Internal, $"'{BundleNames.Show(item.Path)}' would be copied outside the stage");
            }

            // The paths above are compared as text; a name that a bundle may not have (a stream, a device, a trailing dot, a dot segment) is our own bug whatever the text says.
            var named = BundleNames.Check(item.Path);
            if (!named.Ok)
            {
                return DeltaStep.Fail(DeltaReason.Internal, $"'{BundleNames.Show(item.Path)}' is not a name a bundle may have: {named}");
            }

            targets.Add((item, source, destination));
        }

        foreach (var (item, source, destination) in targets)
        {
            ct.ThrowIfCancellationRequested();
            var name = BundleNames.Show(item.Path);
            try
            {
                if (LinkBetween(source, sourceRoot))
                {
                    return DeltaStep.Fail(DeltaReason.NotApplicable, $"'{name}' is, or is under, a link");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = openSource is null
                    ? new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, Chunk)
                    : openSource(source);
                using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, Chunk);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[Chunk];
                long written = 0;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var want = (int)Math.Min(buffer.Length, item.Bytes - written + 1);
                    var read = input.Read(buffer, 0, want);
                    if (read <= 0)
                    {
                        break;
                    }

                    written += read;
                    if (written > item.Bytes)
                    {
                        return DeltaStep.Fail(DeltaReason.NotApplicable, $"'{name}' is longer than the {item.Bytes} bytes it should be");
                    }

                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                    progress?.Report(read);
                }

                if (written != item.Bytes)
                {
                    return DeltaStep.Fail(DeltaReason.NotApplicable, $"'{name}' is {written} bytes, it should be {item.Bytes}");
                }

                if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), item.Sha256, StringComparison.Ordinal))
                {
                    return DeltaStep.Fail(DeltaReason.NotApplicable, $"'{name}' is not the file of the installed version (its hash differs)");
                }

                output.Flush();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return DeltaStep.Fail(DeltaReason.NotApplicable, $"'{name}' is not in the installed folder");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return DeltaStep.Fail(DeltaReason.Transient, $"'{name}' could not be copied: {ex.Message}");
            }
        }

        return DeltaStep.Pass;
    }

    /// <summary>
    /// Step 7 (I4): the composed tree must be the release. No link anywhere in it; then <see cref="BundleFolder.Validate"/> against the outer manifest with <see cref="BundleFloor.Full"/> (every byte matched
    /// one by one already, so a failure here means the compose dropped or added a file); then the count of the files must be the outer manifest's. Every failure is <see cref="DeltaReason.Internal"/>
    /// (our own bug); a file system error while looking is Transient.
    /// </summary>
    public static DeltaStep CheckComposed(string files, string version, BundleManifest outer)
    {
        ArgumentException.ThrowIfNullOrEmpty(files);
        ArgumentNullException.ThrowIfNull(outer);

        try
        {
            var count = 0;
            foreach (var entry in Directory.EnumerateFileSystemEntries(files, "*", SearchOption.AllDirectories))
            {
                var info = new FileInfo(entry);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null)
                {
                    return DeltaStep.Fail(DeltaReason.Internal, $"the composed tree has a link at '{BundleNames.Show(Path.GetRelativePath(files, entry))}'");
                }

                if (!info.Attributes.HasFlag(FileAttributes.Directory))
                {
                    count++;
                }
            }

            var judged = BundleFolder.Validate(files, version, outer, Limits.Default, BundleFloor.Full);
            if (!judged.Ok)
            {
                return DeltaStep.Fail(DeltaReason.Internal, $"the composed tree is not the release: {judged.Fault}: {judged.Detail}");
            }

            return count == outer.Files.Count
                ? DeltaStep.Pass
                : DeltaStep.Fail(DeltaReason.Internal, $"the composed tree has {count} files, the release has {outer.Files.Count}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DeltaStep.Fail(DeltaReason.Transient, "the composed tree could not be read: " + ex.Message);
        }
    }

    /// <summary>
    /// What an exception that escaped a step of the delta path means, by the fixed order of the design (3.2): stopped by the caller's token, then <see cref="StageContainmentException"/> (the zip's own names: Broken),
    /// then the network and the file system (Transient; an <see cref="OperationCanceledException"/> that is NOT the caller's token is a stall timer), and anything else is our own bug (Internal).
    /// The transport (<c>UpdateHttp</c>) turns every failure of the HTTP library into an <see cref="UpdateHttpException"/> (NoNetworkTests keeps that library's types out of every other file, so this
    /// class cannot name them: the design's request exception of the library is that exception here); its rate limit is <see cref="RateLimitedException"/>, answered before the generic clause.
    /// </summary>
    public static DeltaReason Classify(Exception exception, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            OperationCanceledException when ct.IsCancellationRequested => DeltaReason.Cancelled,
            StageContainmentException => DeltaReason.Broken,
            RateLimitedException => DeltaReason.RateLimited,
            OperationCanceledException or UpdateHttpException or TimeoutException => DeltaReason.Transient,
            IOException or UnauthorizedAccessException => DeltaReason.Transient,
            _ => DeltaReason.Internal,
        };
    }

    /// <summary>A refusal of the subset extraction is a fault of the delta's bytes (<see cref="DeltaReason.Broken"/>: a container, descriptor or subset fault, or an entry whose length or hash is not the outer manifest's), except <see cref="BundleFault.ReadFailed"/>: the bundle code raises that from an IOException or UnauthorizedAccessException while reading, which is the file system and not the delta (I9: <see cref="DeltaReason.Transient"/>, not remembered).</summary>
    public static DeltaStep FromExtraction(BundleResult result) =>
        result.Ok ? DeltaStep.Pass
        : result.Fault == BundleFault.ReadFailed ? DeltaStep.Fail(DeltaReason.Transient, $"{result.Fault}: {result.Detail}")
        : DeltaStep.Fail(DeltaReason.Broken, $"{result.Fault}: {result.Detail}");

    /// <summary>
    /// The decision the stager makes, which knows what the file system did (<paramref name="ioFailureSeen"/>: the stream the zip was read through raised an <see cref="IOException"/> or an
    /// <see cref="UnauthorizedAccessException"/> at any point). The fault kind alone cannot say: the bundle code turns an I/O failure of the directory or a local header into <see cref="BundleFault.NotZip"/>
    /// as well as <see cref="BundleFault.ReadFailed"/>. So a refusal that came with an I/O failure is <see cref="DeltaReason.Transient"/> whatever its kind (I9: not remembered); a refusal without one is the
    /// delta's own bytes, <see cref="DeltaReason.Broken"/>, and that includes <see cref="BundleFault.ReadFailed"/> (a corrupt deflate body of bytes whose hash was right is a container fault, design I9-2).
    /// </summary>
    public static DeltaStep FromExtraction(BundleResult result, bool ioFailureSeen) =>
        result.Ok ? DeltaStep.Pass
        : ioFailureSeen ? DeltaStep.Fail(DeltaReason.Transient, $"{result.Fault} after an I/O failure: {result.Detail}")
        : DeltaStep.Fail(DeltaReason.Broken, $"{result.Fault}: {result.Detail}");

    /// <summary>The path without the extended-length prefix (<c>\\?\</c>, and <c>\\?\UNC\</c> as <c>\\</c>), so that a text comparison and <see cref="Path.GetFullPath(string)"/> fold ".." as they do for any other path.</summary>
    private static string Plain(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path[8..]
        : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
        : path;

    private static string Root(string folder) => Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

    /// <summary>Whether the file, or a folder between it and the install folder (the folder itself is not asked), is a link.</summary>
    private static bool LinkBetween(string source, string root)
    {
        if (TxPaths.IsLink(source))
        {
            return true;
        }

        for (var directory = Path.GetDirectoryName(source); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if ((directory + Path.DirectorySeparatorChar).Length <= root.Length)
            {
                break;
            }

            if (TxPaths.IsLink(directory))
            {
                return true;
            }
        }

        return false;
    }
}
