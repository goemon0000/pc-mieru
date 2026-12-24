using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PcMieru.Link;

/// <summary>Reads what the other side sent. It may be hostile: every value has a type, a size and a shape, or the answer is refused.</summary>
internal static partial class LinkReplies
{
    public const int MaxFile = 8 * 1024 * 1024;
    public const int MaxFiles = 200;
    public const long MaxTotal = 256L * 1024 * 1024;
    private const int MaxPictureSide = 8192;
    private const long MaxPicturePixels = 40_000_000;

    [GeneratedRegex(@"\Apcm-[a-z]{1,32}-[0-9]{8}-[0-9]{6}\.(json|txt|png)\z", RegexOptions.CultureInvariant)]
    private static partial Regex FileName();

    [GeneratedRegex(@"\A[A-Za-z0-9._-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    private static LinkException Bad() => new(LinkError.Protocol);

    private static JsonElement Get(JsonElement o, string name, JsonValueKind kind) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == kind ? v : throw Bad();

    public static bool Bool(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw Bad();

    public static long Long(JsonElement o, string name) =>
        Get(o, name, JsonValueKind.Number).TryGetInt64(out var n) ? n : throw Bad();

    private static string Raw(JsonElement value, int max)
    {
        var s = value.GetString()!;
        return s.Length <= max ? s : throw Bad();
    }

    public static string Token(JsonElement o, string name, int max) => Raw(Get(o, name, JsonValueKind.String), max);

    private static string Key(string s) => Word().IsMatch(s) ? s : throw Bad();

    /// <summary>Text for the screen. A control or direction mark from the firmware becomes a space rather than ending the connection.</summary>
    private static string Shown(JsonElement value, int max)
    {
        var clean = new StringBuilder();
        foreach (var rune in Raw(value, max).EnumerateRunes())
        {
            var bad = rune.Value == 0xFFFD || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            clean.Append(bad ? " " : rune.ToString());
        }

        return clean.ToString().Trim();
    }

    private static string? ShownOrNull(JsonElement o, string name)
    {
        if (!o.TryGetProperty(name, out var v))
        {
            throw Bad();
        }

        if (v.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var s = v.ValueKind == JsonValueKind.String ? Shown(v, 200) : throw Bad();
        return s.Length == 0 ? null : s;
    }

    public static byte[] Hex(JsonElement o, string name, int bytes)
    {
        var s = Token(o, name, bytes * 2);
        return s.Length == bytes * 2 && s.All(char.IsAsciiHexDigit) ? Convert.FromHexString(s) : throw Bad();
    }

    public static LinkInfo Info(JsonElement o)
    {
        var list = Get(o, "modules", JsonValueKind.Array);
        if (list.GetArrayLength() > 64)
        {
            throw Bad();
        }

        var modules = list.EnumerateArray()
            .Select(m => new LinkModule(
                Key(Token(m, "key", 64)), Shown(Get(m, "title", JsonValueKind.String), 200), Bool(m, "auto")))
            .ToArray();
        var mode = Token(o, "mode", 8) switch
        {
            "check" => LinkMode.Check,
            "erase" => LinkMode.Erase,
            _ => throw Bad(),
        };
        return new LinkInfo(Shown(Get(o, "version", JsonValueKind.String), 64), ShownOrNull(o, "vendor"), ShownOrNull(o, "product"), modules, mode);
    }

    public static LinkStatus Status(JsonElement o, LinkMode mode)
    {
        LinkJob? job = null;
        if (!o.TryGetProperty("job", out var j))
        {
            throw Bad();
        }

        if (j.ValueKind != JsonValueKind.Null)
        {
            if (j.ValueKind != JsonValueKind.Object || !j.TryGetProperty("fraction", out var f))
            {
                throw Bad();
            }

            double? fraction = null;
            if (f.ValueKind != JsonValueKind.Null)
            {
                fraction = f.ValueKind == JsonValueKind.Number && f.TryGetDouble(out var d) && d is >= 0 and <= 1 ? d : throw Bad();
            }

            job = new LinkJob(Key(Token(j, "what", 64)), fraction, Shown(Get(j, "text", JsonValueKind.String), 500));
        }

        var records = new Dictionary<string, LinkRecordStatus>(StringComparer.Ordinal);
        foreach (var p in Get(o, "records", JsonValueKind.Object).EnumerateObject())
        {
            if (records.Count >= 64 || p.Value.ValueKind != JsonValueKind.String)
            {
                throw Bad();
            }

            records[Key(p.Name)] = Raw(p.Value, 16) switch
            {
                "passed" => LinkRecordStatus.Passed,
                "attention" => LinkRecordStatus.Attention,
                "failed" => LinkRecordStatus.Failed,
                "unsupported" => LinkRecordStatus.Unsupported,
                "cancelled" => LinkRecordStatus.Cancelled,
                "error" => LinkRecordStatus.Error,
                _ => throw Bad(),
            };
        }

        LinkErase? erase = null;
        if (mode == LinkMode.Erase)
        {
            erase = Erase(Get(o, "erase", JsonValueKind.Object));
        }
        else if (o.TryGetProperty("erase", out _))
        {
            throw Bad();
        }

        var revision = Long(o, "revision");
        return new LinkStatus(
            job, Bool(o, "busy"), Bool(o, "measured"), Bool(o, "saved"), records, revision >= 0 ? revision : throw Bad(), erase);
    }

    private static JsonElement? ObjectOrNull(JsonElement o, string name) =>
        !o.TryGetProperty(name, out var v) ? throw Bad()
        : v.ValueKind == JsonValueKind.Null ? null
        : v.ValueKind == JsonValueKind.Object ? v : throw Bad();

    private static LinkErase Erase(JsonElement o)
    {
        LinkPermit? permit = null;
        if (ObjectOrNull(o, "permit") is { } p)
        {
            var id = Token(p, "id", 32);
            var seconds = Long(p, "seconds");
            permit = id.Length == 32 && id.All(char.IsAsciiHexDigitLower) && seconds is >= 0 and <= 86400
                ? new LinkPermit(id, Drive(Get(p, "drive", JsonValueKind.Object)), (int)seconds)
                : throw Bad();
        }

        var running = ObjectOrNull(o, "running") is { } r ? Drive(r) : null;
        var list = Get(o, "done", JsonValueKind.Array);
        if (list.GetArrayLength() > 32)
        {
            throw Bad();
        }

        var done = list.EnumerateArray().Select(d =>
        {
            var drive = Drive(Get(d, "drive", JsonValueKind.Object));
            var verdict = Token(d, "verdict", 16) switch
            {
                "completed" => LinkVerdict.Completed,
                "incomplete" => LinkVerdict.Incomplete,
                "failed" => LinkVerdict.Failed,
                "refused" => LinkVerdict.Refused,
                "cancelled" => LinkVerdict.Cancelled,
                _ => throw Bad(),
            };
            var warnings = LinkEraseWarnings.None;
            foreach (var word in Get(d, "warnings", JsonValueKind.Array).EnumerateArray())
            {
                warnings |= (word.ValueKind == JsonValueKind.String ? word.GetString() : null) switch
                {
                    "stillRunning" => LinkEraseWarnings.StillRunning,
                    "passwordLeft" => LinkEraseWarnings.PasswordLeft,
                    "readOnlyNotRestored" => LinkEraseWarnings.ReadOnlyNotRestored,
                    _ => throw Bad(),
                };
            }

            return new LinkErased(drive, verdict, ShownOrNull(d, "at"), warnings);
        }).ToArray();
        return new LinkErase(permit, running, done);
    }

    private static LinkDrive Drive(JsonElement o)
    {
        double? gb = null;
        if (!o.TryGetProperty("gb", out var g))
        {
            throw Bad();
        }

        if (g.ValueKind != JsonValueKind.Null)
        {
            gb = g.ValueKind == JsonValueKind.Number && g.TryGetDouble(out var d) && d is >= 0 and <= 1_000_000 ? d : throw Bad();
        }

        var method = ShownOrNull(o, "method");
        if (method is not (null or "nvme-sanitize-block" or "nvme-sanitize-crypto" or "nvme-format" or "ata-sanitize-block"
            or "ata-sanitize-crypto" or "ata-sanitize-overwrite" or "ata-secure-erase" or "emmc-secure-erase" or "overwrite"))
        {
            throw Bad();
        }

        var serial = ShownOrNull(o, "serialLast4");
        return serial is { Length: > 4 } ? throw Bad() : new LinkDrive(ShownOrNull(o, "model"), gb, serial, method);
    }

    public static int FileLength(JsonElement o)
    {
        var n = Long(o, "bytes");
        return n is >= 0 and <= MaxFile ? (int)n : throw Bad();
    }

    private static string Name(JsonElement o)
    {
        var name = Token(o, "name", 64);
        return FileName().IsMatch(name) ? name : throw Bad();
    }

    private static string Sha(JsonElement o) => Convert.ToHexStringLower(Hex(o, "sha256", 32));

    public static IReadOnlyList<LinkFile> Files(JsonElement o)
    {
        var list = Get(o, "files", JsonValueKind.Array);
        if (list.GetArrayLength() > MaxFiles)
        {
            throw Bad();
        }

        var files = list.EnumerateArray().Select(f => new LinkFile(Name(f), FileLength(f), Sha(f))).ToArray();
        return files.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() == files.Length
            && files.Sum(f => (long)f.Bytes) <= MaxTotal
            ? files
            : throw Bad();
    }

    /// <summary>The bytes are the ones that results announced, and a picture is a picture.</summary>
    public static byte[] Content(LinkReply reply, string name, int bytes, string sha256)
    {
        if (reply.Content.Length != bytes || Sha(reply.Body) != sha256
            || Convert.ToHexStringLower(SHA256.HashData(reply.Content)) != sha256)
        {
            throw new LinkException(LinkError.Mismatch);
        }

        if (name.EndsWith(".png", StringComparison.Ordinal) && !IsPng(reply.Content))
        {
            throw Bad();
        }

        return reply.Content;
    }

    public static LinkPicture Picture(LinkReply reply)
    {
        var name = Name(reply.Body);
        if (!name.EndsWith(".png", StringComparison.Ordinal))
        {
            throw Bad();
        }

        return new LinkPicture(name, Content(reply, name, FileLength(reply.Body), Sha(reply.Body)));
    }

    /// <summary>Signature, a header whose size a screen can have, whole chunks, and the end chunk as the last bytes.</summary>
    public static bool IsPng(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return false;
        }

        var rest = data[8..];
        var first = true;
        while (rest.Length >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(rest);
            if (length > rest.Length - 12)
            {
                return false;
            }

            var type = rest.Slice(4, 4);
            if (first)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13)
                {
                    return false;
                }

                long width = BinaryPrimitives.ReadUInt32BigEndian(rest[8..]);
                long height = BinaryPrimitives.ReadUInt32BigEndian(rest[12..]);
                if (width is < 1 or > MaxPictureSide || height is < 1 or > MaxPictureSide || width * height > MaxPicturePixels)
                {
                    return false;
                }

                first = false;
            }
            else if (type.SequenceEqual("IHDR"u8))
            {
                return false;
            }

            rest = rest[(12 + (int)length)..];
            if (type.SequenceEqual("IEND"u8))
            {
                return rest.IsEmpty;
            }
        }

        return false;
    }
}
