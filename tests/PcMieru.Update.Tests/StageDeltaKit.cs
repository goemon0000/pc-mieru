using System.Security.Cryptography;
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;
using PcMieru.Update.Staging;
using PcMieru.Update.Transaction;

namespace PcMieru.Update.Tests;

/// <summary>A body that delivers the first <c>deliver</c> bytes and then fails as a dropped connection does (an IOException on the next read).</summary>
internal sealed class DropStream(byte[] body, int deliver) : Stream
{
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(Span<byte> buffer)
    {
        if (_position >= deliver)
        {
            throw new IOException("the connection was reset");
        }

        var n = Math.Min(buffer.Length, deliver - _position);
        body.AsSpan(_position, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// A seekable stream over a file that fails as a disk does: a read that STARTS where <c>fails</c> says (by position) throws <c>failure</c>. With <c>partial</c> above 0 the first failing read delivers that many bytes
/// first (a header cut in the middle), and the next read throws.
/// </summary>
internal sealed class FaultStream(Stream inner, Func<long, bool> fails, Func<Exception>? failure = null, int partial = 0, Action? afterClose = null) : Stream
{
    private bool _partialDone;

    public int Reads { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
        set => inner.Position = value;
    }

    public override int Read(Span<byte> buffer)
    {
        Reads++;
        if (fails(inner.Position))
        {
            if (partial > 0 && !_partialDone)
            {
                _partialDone = true;
                return inner.Read(buffer[..Math.Min(partial, buffer.Length)]);
            }

            throw failure?.Invoke() ?? new IOException("the disk failed");
        }

        return inner.Read(buffer);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            afterClose?.Invoke(); // what a test does to the file the moment the stager has let go of it
        }

        base.Dispose(disposing);
    }
}

/// <summary>A progress listener that records the reports and runs <c>then</c> once, on the first report that <c>when</c> accepts (a test acts at an exact moment of the stage).</summary>
internal sealed class ProgressHook(Func<StageProgress, bool> when, Action then) : IProgress<StageProgress>
{
    private readonly object _gate = new();
    private readonly List<StageProgress> _seen = [];
    private bool _done;

    public IReadOnlyList<StageProgress> Seen
    {
        get
        {
            lock (_gate)
            {
                return [.. _seen];
            }
        }
    }

    public void Report(StageProgress value)
    {
        var run = false;
        lock (_gate)
        {
            _seen.Add(value);
            if (!_done && when(value))
            {
                _done = run = true;
            }
        }

        if (run)
        {
            then();
        }
    }
}

/// <summary>Free space that runs an action the first time it is asked (a test acts at the space check).</summary>
internal sealed class HookDisk(Action onFirstAsk) : IDiskSpace
{
    private int _asked;

    public long FreeBytes(string folder)
    {
        if (Interlocked.Increment(ref _asked) == 1)
        {
            onFirstAsk();
        }

        return long.MaxValue / 4;
    }
}

/// <summary>
/// A release 0.5.0 that carries a delta against 0.4.0 (<see cref="Carried"/> are the files that differ; everything else is the same bytes in both), the install folder with 0.4.0 in it, and a service that
/// stages with the delta switched on. A test changes what it wants before <see cref="Found"/> (the bytes that are published: SHA256.txt and the API's digest are made from them) or after it (the bytes a request
/// gets), and says what must follow.
/// </summary>
internal sealed class DeltaRig : IDisposable
{
    public const string Version = "0.5.0";

    public static readonly string[] Carried = ["NOTICE.txt", BundleFormat.InnerManifestName, "System.Runtime.dll", "ja/PcMieru.Core.resources.dll"];

    private readonly List<string> _log = [];

    public DeltaRig()
    {
        S = new StageRig();
        Feed.DeltaEnabled = true;
        Seams();
        Release = new FakeRelease(Version);
        Base = new TestBundle("0.4.0") { BuildId = "11111111-2222-4333-8444-555555555555" };
        foreach (var (name, data) in Release.Bundle.Files)
        {
            if (!Carried.Contains(name))
            {
                Base.Files[name] = data;
            }
        }

        Base.Files["System.Runtime.dll"] = System.Text.Encoding.ASCII.GetBytes(new string('q', 3000));
        Base.Files["NOTICE.txt"] = System.Text.Encoding.ASCII.GetBytes("old notice");
        Base.Files["ja/PcMieru.Core.resources.dll"] = System.Text.Encoding.ASCII.GetBytes("old ja satellite");
        foreach (var (name, data) in Base.Files)
        {
            Put(name, data);
        }

        Put(BundleFormat.InnerManifestName, Base.InnerBytes());
        DeltaZip = ZipOf(Carried);
        Descriptor = DescriptorOf(Carried);
    }

    public StageRig S { get; }

    public FeedRig Feed => S.Feed;

    public FakeGitHub Gh => S.Gh;

    public FakeRelease Release { get; }

    public TestBundle Base { get; }

    /// <summary>The bytes of the delta zip that are published.</summary>
    public byte[] DeltaZip { get; set; }

    /// <summary>The bytes of app.json that are published.</summary>
    public byte[] Descriptor { get; set; }

    public string ZipName => BundleFormat.DeltaZipName(Version);

    public string JsonName => BundleFormat.DeltaDescriptorName(Version);

    public string DeltaZipUrl => Release.AssetUrl(ZipName);

    public string JsonUrl => Release.AssetUrl(JsonName);

    public string FullZipUrl => Release.AssetUrl(Release.ZipName);

    public string Install => S.Install;

    /// <summary>The lines the delta stage logged as internal problems.</summary>
    public IReadOnlyList<string> LogLines
    {
        get
        {
            lock (_log)
            {
                return [.. _log];
            }
        }
    }

    /// <summary>The bytes the unchanged files add up to (the total of the copy-forward reports).</summary>
    public long CopyTotal => Release.Bundle.Outer().Files.Where(f => !Carried.Contains(f.Path)).Sum(f => f.Bytes);

    /// <summary>The seams of the stage (the log goes to <see cref="LogLines"/>); a test passes the ones it forces.</summary>
    public DeltaSeams Seams(Func<string, Stream>? open = null, Func<string, string>? destination = null, Func<string, string>? extract = null, Func<string, Stream>? openZip = null) =>
        Feed.DeltaSeams = new DeltaSeams
        {
            Log = line =>
            {
                lock (_log)
                {
                    _log.Add(line);
                }
            },
            OpenSource = open,
            DestinationOf = destination,
            ExtractTargetOf = extract,
            OpenZip = openZip,
        };

    public string PathOf(string name) => TxPaths.Under(S.Install, name);

    public void Put(string name, byte[] data)
    {
        var full = PathOf(name);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, data);
    }

    /// <summary>A delta zip of the release with these files.</summary>
    public byte[] ZipOf(IEnumerable<string> names)
    {
        var set = names.ToHashSet(StringComparer.Ordinal);
        return TestBundle.Write(Release.Bundle.Entries().Where(e => set.Contains(e.Name[(Release.Bundle.Root.Length + 1)..])).ToList());
    }

    /// <summary>An app.json for the release, from the 0.4.0 of this rig, listing these files.</summary>
    public byte[] DescriptorOf(IEnumerable<string> files, string? manifestSha256 = null) =>
        new DeltaDescriptor(Version, Release.Bundle.BuildId, manifestSha256 ?? FakeRelease.Hex(Release.ManifestBytes), [new DeltaBase(Base.Version, Base.BuildId)], files.Order(StringComparer.Ordinal)).ToUtf8Bytes();

    /// <summary>Publishes the release with its delta (SHA256.txt and the digests are made from <see cref="DeltaZip"/> and <see cref="Descriptor"/> as they are now) and checks it.</summary>
    public async Task<UpdateCheck> Found()
    {
        Release.ShaText = null;
        Release.ShaText = Release.ShaFile() + $"{FakeRelease.Hex(DeltaZip)}  {ZipName}\n{FakeRelease.Hex(Descriptor)}  {JsonName}\n";
        Release.EditAssets = list =>
        {
            list.Add(new FakeAsset(ZipName, DeltaZip.Length, "uploaded", DeltaZipUrl, "sha256:" + FakeRelease.Hex(DeltaZip)));
            list.Add(new FakeAsset(JsonName, Descriptor.Length, "uploaded", JsonUrl, "sha256:" + FakeRelease.Hex(Descriptor)));
        };
        Release.PublishTo(Gh);
        Gh.Bytes(DeltaZipUrl, DeltaZip);
        Gh.Bytes(JsonUrl, Descriptor);
        var check = await Feed.Check(UpdateMode.Automatic, manual: true);
        Assert.Equal(UpdateCheckKind.Candidate, check.Kind);
        Assert.NotNull(check.Validated!.Delta);
        return check;
    }

    public Task<UpdateStageResult> Stage(UpdateCheck check, IProgress<StageProgress>? progress = null, CancellationToken ct = default) =>
        S.Stage(check, UpdateMode.Automatic, StageIntent.Automatic, progress, ct);

    public UpdateState State() => Feed.State();

    public int Requests(string url) => Gh.Urls.Count(u => u == url);

    public string FilesOf(StagedUpdate staged) => Path.Combine(staged.Folder, StageLayout.FilesFolderName);

    /// <summary>The files of a folder by name (with / ) and the SHA-256 of each.</summary>
    public static SortedDictionary<string, string> Tree(string root)
    {
        var tree = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            tree[Path.GetRelativePath(root, file).Replace('\\', '/')] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
        }

        return tree;
    }

    /// <summary>The tree of the release as the full zip unpacks it.</summary>
    public SortedDictionary<string, string> ExpectedTree()
    {
        var tree = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in Release.Bundle.Entries())
        {
            tree[entry.Name[(Release.Bundle.Root.Length + 1)..]] = TestBundle.Sha(entry.Data);
        }

        return tree;
    }

    /// <summary>Name, length, hash and last write time of every file below the install folder: what "nothing in it was touched" is compared with.</summary>
    public SortedDictionary<string, string> InstallSnapshot()
    {
        var snapshot = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Install, "*", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            snapshot[Path.GetRelativePath(Install, file).Replace('\\', '/')] = $"{info.Length}:{info.LastWriteTimeUtc.Ticks}:{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)))}";
        }

        return snapshot;
    }

    /// <summary>The stage was made by the full zip after the delta did not work: the state says why, nothing is refused, and the tree is the release.</summary>
    public void AssertFellBack(UpdateStageResult result, string skip, bool remembered, int fullRequests = 1, int cacheFolders = 1)
    {
        Assert.Equal(UpdateStageKind.Staged, result.Kind);
        var state = State();
        Assert.Equal(skip, state.LastDeltaSkip);
        Assert.Equal("full", state.LastStageSource);
        Assert.Null(state.LastStageDeltaBytes); // a full stage has no delta size to show
        Assert.Null(state.StageRefusedTag);
        Assert.Null(state.StageRefusedReason);
        Assert.Null(state.StageRefusedZipSha256);
        Assert.Equal(remembered, state.DeltaBrokenTag is not null);
        Assert.Equal(remembered, state.DeltaBrokenSha is not null);
        Assert.Equal(fullRequests, Requests(FullZipUrl));
        Assert.Equal(cacheFolders, S.CacheFolders().Count());
        Assert.Equal(ExpectedTree(), Tree(FilesOf(result.Staged!)));
    }

    public void Dispose() => S.Dispose();
}
