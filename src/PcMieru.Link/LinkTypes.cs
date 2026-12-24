namespace PcMieru.Link;

/// <summary>Why something did not work. The screen owns the words.</summary>
public enum LinkError
{
    BadAddress,
    NotPrivateAddress,
    BadPort,
    BadCode,
    Unreachable,
    Timeout,
    Disconnected,
    Tls,
    WrongCode,
    NotTheDevice,
    Version,
    InUse,
    Protocol,
    Mismatch,
    Busy,
    NotMeasured,
    NotFound,
    Private,
    Refused,
    Folder,
    Closed,
}

/// <summary>The message is the name of the reason only: nothing that was typed or received goes into it.</summary>
public sealed class LinkException(LinkError error) : Exception(error.ToString())
{
    public LinkError Error { get; } = error;
}

public enum LinkLanguage { Japanese, English }

public enum LinkState { Connected, Reconnecting, Closed }

public enum LinkRecordStatus { Passed, Attention, Failed, Unsupported, Cancelled, Error }

public sealed record LinkModule(string Key, string Title, bool Auto);

public sealed record LinkInfo(string Version, string? Vendor, string? Product, IReadOnlyList<LinkModule> Modules);

public sealed record LinkJob(string What, double? Fraction, string Text);

public sealed record LinkStatus(
    LinkJob? Job,
    bool Busy,
    bool Measured,
    bool Saved,
    IReadOnlyDictionary<string, LinkRecordStatus> Records,
    long Revision)
{
    internal bool SameAs(LinkStatus other) =>
        Job == other.Job && Busy == other.Busy && Measured == other.Measured && Saved == other.Saved && Revision == other.Revision
        && Records.Count == other.Records.Count
        && Records.All(p => other.Records.TryGetValue(p.Key, out var v) && v == p.Value);
}

public sealed record LinkFile(string Name, int Bytes, string Sha256);

public sealed record LinkPicture(string Name, byte[] Png);

/// <summary>Timing, and the one door the tests need. The product entry points always use <see cref="Product"/>.</summary>
internal sealed record LinkSettings
{
    public static readonly LinkSettings Product = new();

    public TimeSpan Connect { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan Request { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan Transfer { get; init; } = TimeSpan.FromSeconds(120);

    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan Bye { get; init; } = TimeSpan.FromSeconds(2);

    // The device holds a dead connection for up to 15 s and answers "inUse" meanwhile, so the waits add up to more than that.
    public IReadOnlyList<TimeSpan> ReconnectWaits { get; init; } =
        [.. new[] { 1, 2, 4, 8, 8, 8 }.Select(s => TimeSpan.FromSeconds(s))];

    /// <summary>A connection that lived this long gets the full set of tries again.</summary>
    public TimeSpan Stable { get; init; } = TimeSpan.FromSeconds(30);

    public bool AllowLoopback { get; init; }
}
