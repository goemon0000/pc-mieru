using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PcMieru.Update.Feed;

namespace PcMieru.Update.Bundle;

/// <summary>One base of a delta: a release the delta was made against (informational for the client; CI and the proof use it).</summary>
public readonly record struct DeltaBase(string Version, string BuildId);

/// <summary>
/// A <c>pcm-delta/1</c> descriptor, the <c>PCMieru-X.Y.Z-win-x64.app.json</c> next to a delta zip (WP5 design 2.1):
/// <c>{format, version, buildId, manifestSha256, bases:[{version, buildId}], files:[name]}</c>. It says which files of the release the delta zip carries, so a client
/// can decide before it downloads the zip whether its installed files cover the rest.
///
/// <see cref="TryParse"/> is STRICT, unlike the bundle manifest's reader which skips unknown keys, because nothing older reads a descriptor: an unknown key (at the top or in a
/// base), a duplicate key, a byte order mark, an unknown format, a name the bundle rules refuse, a duplicate name (ignoring case), names out of ordinal order, an empty list, a list without
/// PCMieru.bundle.json or with the gate file, and bases that are not one or two older releases are all refused. A descriptor that parses is still only well formed: <see cref="Validate"/>
/// says whether it is the descriptor of a given release (its version, build id and outer manifest hash, and every file spelled as the outer manifest spells it).
/// <see cref="ToUtf8Bytes"/> is stable: the same content gives the same bytes (UTF-8 without a BOM, LF, a fixed key order, files in ordinal order, bases as given).
/// </summary>
public sealed class DeltaDescriptor
{
    public DeltaDescriptor(string version, string buildId, string manifestSha256, IEnumerable<DeltaBase> bases, IEnumerable<string> files)
    {
        Version = version ?? throw new ArgumentNullException(nameof(version));
        BuildId = buildId ?? throw new ArgumentNullException(nameof(buildId));
        ManifestSha256 = manifestSha256 ?? throw new ArgumentNullException(nameof(manifestSha256));
        Bases = (bases ?? throw new ArgumentNullException(nameof(bases))).ToArray();
        Files = (files ?? throw new ArgumentNullException(nameof(files))).ToArray();
    }

    /// <summary>Always <see cref="BundleFormat.DeltaFormat"/>.</summary>
    public string Format => BundleFormat.DeltaFormat;

    /// <summary>"X.Y.Z" (no "v"): the release this descriptor belongs to.</summary>
    public string Version { get; }

    /// <summary>The build id of that release's outer manifest.</summary>
    public string BuildId { get; }

    /// <summary>The SHA-256 (64 lower-case hex digits) of that release's outer manifest file, as the bytes were published.</summary>
    public string ManifestSha256 { get; }

    /// <summary>The releases the delta was made against, as written (one or two; one when the publish fell back to the previous release only).</summary>
    public IReadOnlyList<DeltaBase> Bases { get; }

    /// <summary>The files the delta zip carries, as written by the parser (ordinal order); the writer sorts.</summary>
    public IReadOnlyList<string> Files { get; }

    // ---------------------------------------------------------------------------------------------------------------------- write

    /// <summary>
    /// The descriptor as bytes: UTF-8 without a byte order mark, LF line ends, a fixed key order, one line per base and per file, files in ordinal order.
    /// tools/publish.ps1 writes the same shape by hand (WP 5d); a test pins the bytes of this writer.
    /// </summary>
    public byte[] ToUtf8Bytes()
    {
        var text = new StringBuilder();
        text.Append("{\n");
        text.Append("  \"format\": ").Append(Quote(Format)).Append(",\n");
        text.Append("  \"version\": ").Append(Quote(Version)).Append(",\n");
        text.Append("  \"buildId\": ").Append(Quote(BuildId)).Append(",\n");
        text.Append("  \"manifestSha256\": ").Append(Quote(ManifestSha256)).Append(",\n");

        if (Bases.Count == 0)
        {
            text.Append("  \"bases\": [],\n");
        }
        else
        {
            text.Append("  \"bases\": [\n");
            for (var i = 0; i < Bases.Count; i++)
            {
                text.Append("    { \"version\": ").Append(Quote(Bases[i].Version))
                    .Append(", \"buildId\": ").Append(Quote(Bases[i].BuildId))
                    .Append(" }").Append(i + 1 < Bases.Count ? ",\n" : "\n");
            }

            text.Append("  ],\n");
        }

        var ordered = Files.OrderBy(f => f, StringComparer.Ordinal).ToArray();
        if (ordered.Length == 0)
        {
            text.Append("  \"files\": []\n");
        }
        else
        {
            text.Append("  \"files\": [\n");
            for (var i = 0; i < ordered.Length; i++)
            {
                text.Append("    ").Append(Quote(ordered[i])).Append(i + 1 < ordered.Length ? ",\n" : "\n");
            }

            text.Append("  ]\n");
        }

        text.Append("}\n");
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text.ToString());
    }

    private static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case < ' ': sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                default: sb.Append(c); break;
            }
        }

        return sb.Append('"').ToString();
    }

    // ----------------------------------------------------------------------------------------------------------------------- read

    /// <summary>Reads a descriptor from a stream, looking at no more than <see cref="Limits.DeltaDescriptorBytes"/> (a longer one is <see cref="BundleFault.ManifestTooLarge"/>).</summary>
    public static bool TryRead(Stream stream, Limits limits, [NotNullWhen(true)] out DeltaDescriptor? descriptor, out BundleVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(limits);
        descriptor = null;
        var bytes = BundleManifest.ReadAtMost(stream, limits.DeltaDescriptorBytes, out var tooLong);
        if (tooLong)
        {
            verdict = BundleVerdict.Refuse(BundleFault.ManifestTooLarge, $"the descriptor is longer than {limits.DeltaDescriptorBytes} bytes");
            return false;
        }

        return TryParse(bytes, limits, out descriptor, out verdict);
    }

    /// <summary>The strict reader. <paramref name="utf8Json"/> is the file as it is (a BOM is refused).</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Json, Limits limits, [NotNullWhen(true)] out DeltaDescriptor? descriptor, out BundleVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(limits);
        descriptor = null;
        if (utf8Json.Length > limits.DeltaDescriptorBytes)
        {
            verdict = BundleVerdict.Refuse(BundleFault.ManifestTooLarge, $"the descriptor is longer than {limits.DeltaDescriptorBytes} bytes");
            return false;
        }

        if (utf8Json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            verdict = BundleVerdict.Refuse(BundleFault.ManifestBom, "the descriptor starts with a byte order mark (UTF-8 without BOM is the form)");
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 8,
            });
        }
        catch (JsonException ex)
        {
            // Told apart from plain bad JSON: the same bytes read with duplicates allowed are valid JSON.
            verdict = DuplicatesOnly(utf8Json)
                ? BundleVerdict.Refuse(BundleFault.DuplicateKey, "a JSON key appears twice in one object")
                : BundleVerdict.Refuse(BundleFault.ManifestSyntax, "not valid JSON: " + ex.Message);
            return false;
        }
        catch (Exception ex) when (IsUnreadableText(ex))
        {
            verdict = BundleVerdict.Refuse(BundleFault.ManifestSyntax, "not valid JSON: " + ex.Message);
            return false;
        }

        using (document)
        {
            try
            {
                return Interpret(document.RootElement, limits, out descriptor, out verdict);
            }
            catch (Exception ex) when (IsUnreadableText(ex))
            {
                // Well-formed JSON can still hold text that is not text ("\ud800", half a surrogate pair): it throws only when the string is read.
                descriptor = null;
                verdict = BundleVerdict.Refuse(BundleFault.ManifestSyntax, "not valid JSON: a string in the descriptor is not valid text (" + ex.Message + ")");
                return false;
            }
        }
    }

    private static bool IsUnreadableText(Exception ex) => ex is InvalidOperationException or FormatException;

    private static bool DuplicatesOnly(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            using var _ = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions { AllowDuplicateProperties = true, MaxDepth = 8 });
            return true;
        }
        catch (Exception ex) when (ex is JsonException || IsUnreadableText(ex))
        {
            return false;
        }
    }

    private static bool Interpret(JsonElement root, Limits limits, [NotNullWhen(true)] out DeltaDescriptor? descriptor, out BundleVerdict verdict)
    {
        descriptor = null;
        if (root.ValueKind != JsonValueKind.Object)
        {
            verdict = BundleVerdict.Refuse(BundleFault.ManifestSyntax, "the descriptor is not a JSON object");
            return false;
        }

        // Unlike the bundle manifest, an unknown key is a refusal: the five known ones are looked up by name (duplicates are already refused by the parser).
        JsonElement? format = null, version = null, buildId = null, manifestSha256 = null, bases = null, files = null;
        foreach (var property in root.EnumerateObject())
        {
            switch (property.Name)
            {
                case "format": format = property.Value; break;
                case "version": version = property.Value; break;
                case "buildId": buildId = property.Value; break;
                case "manifestSha256": manifestSha256 = property.Value; break;
                case "bases": bases = property.Value; break;
                case "files": files = property.Value; break;
                default:
                    verdict = BundleVerdict.Refuse(BundleFault.DeltaUnknownKey, $"the key '{BundleNames.Show(property.Name)}' is not part of {BundleFormat.DeltaFormat}");
                    return false;
            }
        }

        foreach (var (key, value) in new[] { ("format", format), ("version", version), ("buildId", buildId), ("manifestSha256", manifestSha256), ("bases", bases), ("files", files) })
        {
            if (value is null)
            {
                verdict = BundleVerdict.Refuse(BundleFault.ManifestMissingField, $"the key '{key}' is missing");
                return false;
            }
        }

        if (format!.Value.ValueKind != JsonValueKind.String || format.Value.GetString() != BundleFormat.DeltaFormat)
        {
            verdict = BundleVerdict.Refuse(BundleFault.UnknownFormat, $"format is not '{BundleFormat.DeltaFormat}'");
            return false;
        }

        if (version!.Value.ValueKind != JsonValueKind.String || !IsPlainVersion(version.Value.GetString(), out var versionText, out var parsedVersion))
        {
            verdict = BundleVerdict.Refuse(BundleFault.BadVersion, "version is not a plain X.Y.Z");
            return false;
        }

        if (buildId!.Value.ValueKind != JsonValueKind.String || !BundleManifest.IsLowerGuid(buildId.Value.GetString()))
        {
            verdict = BundleVerdict.Refuse(BundleFault.BadBuildId, "buildId is not a lower-case GUID");
            return false;
        }

        if (manifestSha256!.Value.ValueKind != JsonValueKind.String || manifestSha256.Value.GetString() is not { } shaText || !BundleManifest.IsLowerHex64(shaText))
        {
            verdict = BundleVerdict.Refuse(BundleFault.BadHash, "manifestSha256 is not 64 lower-case hex digits");
            return false;
        }

        if (!TryReadBases(bases!.Value, parsedVersion, out var baseList, out verdict))
        {
            return false;
        }

        if (!TryReadFiles(files!.Value, limits, out var fileList, out verdict))
        {
            return false;
        }

        descriptor = new DeltaDescriptor(versionText, buildId.Value.GetString()!, shaText, baseList, fileList);
        verdict = BundleVerdict.Pass;
        return true;
    }

    private static bool TryReadBases(JsonElement element, AppVersion version, [NotNullWhen(true)] out List<DeltaBase>? bases, out BundleVerdict verdict)
    {
        bases = null;
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() is not (1 or 2))
        {
            verdict = BundleVerdict.Refuse(BundleFault.DeltaBadBases, "bases is not an array of one or two entries");
            return false;
        }

        var list = new List<DeltaBase>(2);
        foreach (var entry in element.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                verdict = BundleVerdict.Refuse(BundleFault.DeltaBadBases, "a bases entry is not an object");
                return false;
            }

            JsonElement? baseVersion = null, baseBuildId = null;
            foreach (var property in entry.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "version": baseVersion = property.Value; break;
                    case "buildId": baseBuildId = property.Value; break;
                    default:
                        verdict = BundleVerdict.Refuse(BundleFault.DeltaUnknownKey, $"the key '{BundleNames.Show(property.Name)}' is not part of a base");
                        return false;
                }
            }

            if (baseVersion is not { ValueKind: JsonValueKind.String } || !IsPlainVersion(baseVersion.Value.GetString(), out var baseText, out var parsedBase))
            {
                verdict = BundleVerdict.Refuse(BundleFault.DeltaBadBases, "a base has no plain X.Y.Z 'version'");
                return false;
            }

            if (baseBuildId is not { ValueKind: JsonValueKind.String } || !BundleManifest.IsLowerGuid(baseBuildId.Value.GetString()))
            {
                verdict = BundleVerdict.Refuse(BundleFault.DeltaBadBases, $"the base {baseText} has no lower-case GUID 'buildId'");
                return false;
            }

            // A delta is made against releases that came before it (the publish picks the bases by version, and a base is never the release itself).
            if (parsedBase >= version)
            {
                verdict = BundleVerdict.Refuse(BundleFault.DeltaBadBases, $"the base {baseText} is not older than the release");
                return false;
            }

            if (list.Any(b => b.Version == baseText))
            {
                verdict = BundleVerdict.Refuse(BundleFault.DeltaBadBases, $"the base {baseText} is listed twice");
                return false;
            }

            list.Add(new DeltaBase(baseText, baseBuildId.Value.GetString()!));
        }

        bases = list;
        verdict = BundleVerdict.Pass;
        return true;
    }

    private static bool TryReadFiles(JsonElement element, Limits limits, [NotNullWhen(true)] out List<string>? files, out BundleVerdict verdict)
    {
        files = null;
        if (element.ValueKind != JsonValueKind.Array)
        {
            verdict = BundleVerdict.Refuse(BundleFault.ManifestSyntax, "files is not an array");
            return false;
        }

        if (element.GetArrayLength() > limits.Files)
        {
            verdict = BundleVerdict.Refuse(BundleFault.TooManyFiles, $"more than {limits.Files} files");
            return false;
        }

        var list = new List<string>(element.GetArrayLength());
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } name)
            {
                verdict = BundleVerdict.Refuse(BundleFault.BadFileEntry, "a files entry is not a string");
                return false;
            }

            var checkedName = BundleNames.Check(name);
            if (!checkedName.Ok)
            {
                verdict = checkedName;
                return false;
            }

            if (!seen.Add(name))
            {
                verdict = BundleVerdict.Refuse(BundleFault.DuplicatePath, $"'{name}' is listed twice (ignoring case)");
                return false;
            }

            list.Add(name);
        }

        for (var i = 1; i < list.Count; i++)
        {
            if (string.CompareOrdinal(list[i - 1], list[i]) >= 0)
            {
                verdict = BundleVerdict.Refuse(BundleFault.DeltaNotSorted, $"'{list[i]}' comes after '{list[i - 1]}': the files are not in ordinal order");
                return false;
            }
        }

        if (list.Count == 0)
        {
            verdict = BundleVerdict.Refuse(BundleFault.DeltaBadFiles, "the list of files is empty");
            return false;
        }

        // The inner manifest is new at every publish (its build id), so a delta always carries it; the gate file is fixed and is never part of a delta.
        if (!list.Contains(BundleFormat.InnerManifestName, StringComparer.Ordinal))
        {
            verdict = BundleVerdict.Refuse(BundleFault.DeltaBadFiles, $"'{BundleFormat.InnerManifestName}' is not in the list of files");
            return false;
        }

        if (list.Any(f => f.Equals(BundleFormat.GateFileName, StringComparison.OrdinalIgnoreCase)))
        {
            verdict = BundleVerdict.Refuse(BundleFault.DeltaBadFiles, $"the gate file '{BundleFormat.GateFileName}' is never part of a delta");
            return false;
        }

        files = list;
        verdict = BundleVerdict.Pass;
        return true;
    }

    private static bool IsPlainVersion(string? text, [NotNullWhen(true)] out string? plain, out AppVersion parsed)
    {
        plain = null;
        if (text is null || !AppVersion.TryParse(text, out parsed) || parsed.ToString() != text)
        {
            parsed = default;
            return false;
        }

        plain = text;
        return true;
    }

    // -------------------------------------------------------------------------------------------------------------------- validate

    /// <summary>
    /// Whether this (well formed) descriptor is the one of the release that <paramref name="outer"/> describes: the same version and build id, the hash of the outer manifest's published
    /// bytes (<paramref name="outerManifestSha256"/>, 64 lower-case hex digits), every file spelled exactly as the outer manifest spells it, and fewer files than the release has (a delta of
    /// every file is no delta).
    /// </summary>
    public BundleVerdict Validate(BundleManifest outer, string outerManifestSha256)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(outerManifestSha256);

        if (Version != outer.Version)
        {
            return BundleVerdict.Refuse(BundleFault.DeltaReleaseMismatch, $"the descriptor is for {Version}, the release is {outer.Version}");
        }

        if (BuildId != outer.BuildId)
        {
            return BundleVerdict.Refuse(BundleFault.DeltaReleaseMismatch, "the build id of the descriptor is not the outer manifest's");
        }

        if (!string.Equals(ManifestSha256, outerManifestSha256, StringComparison.Ordinal))
        {
            return BundleVerdict.Refuse(BundleFault.DeltaReleaseMismatch, "the descriptor names another outer manifest (its SHA-256 differs)");
        }

        var outerPaths = new HashSet<string>(outer.Files.Select(f => f.Path), StringComparer.Ordinal);
        foreach (var name in Files)
        {
            if (!outerPaths.Contains(name))
            {
                var spelled = outer.Files.FirstOrDefault(f => f.Path.Equals(name, StringComparison.OrdinalIgnoreCase));
                return BundleVerdict.Refuse(
                    BundleFault.DeltaReleaseMismatch,
                    spelled is null
                        ? $"'{BundleNames.Show(name)}' is in the descriptor but not in the outer manifest"
                        : $"'{BundleNames.Show(name)}' in the descriptor is spelled '{BundleNames.Show(spelled.Path)}' in the outer manifest");
            }
        }

        if (Files.Count >= outer.Files.Count)
        {
            return BundleVerdict.Refuse(BundleFault.DeltaBadFiles, $"the descriptor lists {Files.Count} files and the release has {outer.Files.Count}: a delta must carry fewer");
        }

        return BundleVerdict.Pass;
    }
}
