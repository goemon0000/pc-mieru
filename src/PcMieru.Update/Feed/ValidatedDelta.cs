namespace PcMieru.Update.Feed;

/// <summary>
/// The two extra files of a release that carries a delta (<c>PCMieru-X.Y.Z-win-x64.app.zip</c> and <c>.app.json</c>) as a check validated them (WP5 3.1): both finished, at this repo's
/// address, within their limits, each named by one value in SHA256.txt (a name listed with two different values does not count), and each digest of the API in agreement with that value. Built only by <see cref="ReleaseParser.TrySelectDelta"/>.
/// Nothing is downloaded for it at check time; the stage decides whether to use it.
/// </summary>
internal sealed record ValidatedDelta
{
    public required Uri ZipUrl { get; init; }

    /// <summary>The delta zip's SHA-256 as SHA256.txt names it (lower-case hex).</summary>
    public required string ZipSha256 { get; init; }

    /// <summary>What the release says the delta zip weighs (the API's size).</summary>
    public required long ZipDeclaredBytes { get; init; }

    /// <summary>The API's "digest" of the delta zip ("sha256:..."), or null when the API gave none.</summary>
    public string? ZipApiDigest { get; init; }

    public required Uri DescriptorUrl { get; init; }

    /// <summary>The descriptor's SHA-256 as SHA256.txt names it (lower-case hex).</summary>
    public required string DescriptorSha256 { get; init; }

    /// <summary>What the release says the descriptor weighs (the API's size).</summary>
    public required long DescriptorDeclaredBytes { get; init; }

    /// <summary>The API's "digest" of the descriptor ("sha256:..."), or null when the API gave none.</summary>
    public string? DescriptorApiDigest { get; init; }
}

/// <summary>Why a check did not offer a delta for a release (diagnostics only: it is never a refusal, the full zip is offered as before).</summary>
internal enum DeltaSkipReason
{
    /// <summary>No reason: a delta was selected, or none was looked for.</summary>
    None = 0,

    /// <summary>Neither the delta zip nor the descriptor is on the release (the usual case).</summary>
    Missing,

    /// <summary>One of the two is on the release and the other is not.</summary>
    OnlyOne,

    /// <summary>One of them is on the release more than once.</summary>
    Duplicate,

    /// <summary>One of them is not finished uploading, or is empty.</summary>
    NotReady,

    /// <summary>One of them is not at this repo's address of the tag.</summary>
    UrlMismatch,

    /// <summary>One of them is over its size limit.</summary>
    TooBig,

    /// <summary>SHA256.txt has no single line for one of them.</summary>
    NoListLine,

    /// <summary>The API's digest of one of them differs from SHA256.txt.</summary>
    DigestMismatch,

    /// <summary>The selection itself failed unexpectedly (a defect, not a property of the release); the full zip is still offered.</summary>
    Internal,
}
