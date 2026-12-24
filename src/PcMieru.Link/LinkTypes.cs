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
    NotAllowed,

    /// <summary>The erase request may have reached the device and no answer came back: it may or may not be erasing.</summary>
    StartUnknown,

    /// <summary>The device began what was asked and it went wrong there: how much of it was done is not known.</summary>
    Failed,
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

/// <summary>What the PC was started for.</summary>
public enum LinkMode { Check, Erase }

public sealed record LinkInfo(string Version, string? Vendor, string? Product, IReadOnlyList<LinkModule> Modules, LinkMode Mode);

public sealed record LinkJob(string What, double? Fraction, string Text);

public sealed record LinkStatus(
    LinkJob? Job,
    bool Busy,
    bool Measured,
    bool Saved,
    IReadOnlyDictionary<string, LinkRecordStatus> Records,
    long Revision,
    LinkErase? Erase = null)
{
    internal bool SameAs(LinkStatus other) =>
        Job == other.Job && Busy == other.Busy && Measured == other.Measured && Saved == other.Saved && Revision == other.Revision
        && Records.Count == other.Records.Count
        && Records.All(p => other.Records.TryGetValue(p.Key, out var v) && v == p.Value)
        && (Erase is null ? other.Erase is null : other.Erase is not null && Erase.SameAs(other.Erase));
}

/// <param name="Method">One of the method names of the specification (section 5). Null, like the others, when the device does not know.</param>
public sealed record LinkDrive(string? Model, double? Gb, string? SerialLast4, string? Method);

/// <summary>Leave, given at the PC itself, to start erasing one drive.</summary>
public sealed record LinkPermit(string Id, LinkDrive Drive, int Seconds);

public enum LinkVerdict { Completed, Incomplete, Failed, Refused, Cancelled }

/// <summary>What the person has to know or do besides the verdict.</summary>
[Flags]
public enum LinkEraseWarnings
{
    None = 0,

    /// <summary>The drive may still be erasing by itself: its PC must stay on.</summary>
    StillRunning = 1,
    PasswordLeft = 2,
    ReadOnlyNotRestored = 4,
}

/// <param name="At">When it started, by the clock of that PC. Tells two erasures of one drive apart.</param>
public sealed record LinkErased(LinkDrive Drive, LinkVerdict Verdict, string? At = null, LinkEraseWarnings Warnings = LinkEraseWarnings.None);

/// <param name="Done">In the order they were started.</param>
public sealed record LinkErase(LinkPermit? Permit, LinkDrive? Running, IReadOnlyList<LinkErased> Done)
{
    // The seconds left change on every poll and are not a change.
    internal bool SameAs(LinkErase other) =>
        Permit?.Id == other.Permit?.Id && Permit?.Drive == other.Permit?.Drive && Running == other.Running && Done.SequenceEqual(other.Done);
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

    // The device holds a dead connection for up to 15 s and answers "inUse" meanwhile, so the waits add up to more than that.
    public IReadOnlyList<TimeSpan> ReconnectWaits { get; init; } =
        [.. new[] { 1, 2, 4, 8, 8, 8 }.Select(s => TimeSpan.FromSeconds(s))];

    /// <summary>A connection that lived this long gets the full set of tries again.</summary>
    public TimeSpan Stable { get; init; } = TimeSpan.FromSeconds(30);

    public bool AllowLoopback { get; init; }
}
