using System.Globalization;
using System.Text;
using System.Text.Json;
using PcMieru.Wire;

namespace PcMieru.Core.Resale;

[System.Text.Json.Serialization.JsonConverter(typeof(CamelCaseEnumConverter<ResaleErrorCode>))]
public enum ResaleErrorCode
{
    Size, Encoding, DuplicateKey, Depth, Format, FutureFormat, Shape, StatusValue, Text, Range, ListLimit, Read
}

public sealed class ResaleImportException(ResaleErrorCode code) : Exception(ResaleStrings.Error(code, Language.En))
{
    public ResaleErrorCode Code { get; } = code;
    public string Reason(Language language) => ResaleStrings.Error(Code, language);
}

/// <summary>
/// Validates the entire untrusted document before constructing any result. The checks themselves are shared with the monthly record
/// (<see cref="Karte.KarteImporter"/>), which wraps this document.
/// </summary>
public static class ConditionImporter
{
    public const int MaxBytes = 256 * 1024;
    private const long CapacityLimit = 1L << 53;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static async Task<byte[]> ReadFileAsync(string path, CancellationToken ct = default)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            if (stream.Length > MaxBytes)
            {
                throw Error(ResaleErrorCode.Size);
            }

            var buffer = new byte[MaxBytes + 1];
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, ct).ConfigureAwait(false);
            if (count > MaxBytes)
            {
                throw Error(ResaleErrorCode.Size);
            }

            return buffer[..count];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Error(ResaleErrorCode.Read);
        }
    }

    public static ConditionDocument Import(ReadOnlyMemory<byte> bytes, DateTimeOffset? now = null)
    {
        using var json = Parse(bytes, 128);
        var root = json.RootElement;
        try
        {
            Format(root, ConditionDocument.FormatId);
            Object(root,
                ("producer", e => Object(e, ("app", Enum("PCMieru", "PCMieruUsb")), ("version", Version),
                    ("environment", Enum("windows", "usbLive")))),
                ("measuredAtUtc", Instant), ("clockTrusted", Boolean),
                ("system", e => Object(e, ("manufacturer", Wrapped(Text)), ("product", Wrapped(Text)),
                    ("chassis", Wrapped(Enum("notebook", "desktop", "allInOne", "tablet", "mini", "server", "other"))),
                    ("boardManufacturer", Wrapped(Text)), ("boardProduct", Wrapped(Text)),
                    ("biosVersion", Wrapped(Text)), ("biosDate", Wrapped(Date)), ("secureBoot", Wrapped(Boolean)),
                    ("tpmVersion", Wrapped(Text)))),
                ("cpu", e => Object(e, ("name", Wrapped(Text)), ("cores", Wrapped(Integer)),
                    ("threads", Wrapped(Integer)), ("maxClockMhz", Wrapped(Integer)))),
                ("memory", e => Object(e, ("totalBytes", Wrapped(Capacity)), ("slotsTotal", Wrapped(Integer)),
                    ("modules", Wrapped(Array(Module))))),
                ("gpus", Wrapped(Array(Gpu))), ("storage", Wrapped(Array(Storage))),
                ("battery", Wrapped(Battery)), ("displays", Wrapped(Array(Display))),
                ("network", Wrapped(Array(Network))), ("thermal", Wrapped(Array(Thermal))),
                ("os", e => Object(e, ("name", Wrapped(Text)), ("edition", Wrapped(Text)), ("displayVersion", Wrapped(Text)))),
                ("checks", Array(Check)));
            var result = root.Deserialize(ConditionJsonContext.Default.ConditionDocument)!;
            if (result.Producer.Environment == "usbLive" ||
                DateTimeOffset.Parse(result.MeasuredAtUtc, CultureInfo.InvariantCulture) > (now ?? DateTimeOffset.UtcNow).AddDays(1))
            {
                result = result with { ClockTrusted = false };
            }

            return ConditionPrivacy.AnyPc.Clean(result);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            throw Error(ResaleErrorCode.Shape);
        }
    }

    public static byte[] Export(ConditionDocument document)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, ConditionJsonContext.Default.ConditionDocument);
        // The producer must obey the same wire limits as the importer.
        Import(bytes);
        return bytes;
    }

    public static ListingDocument ImportListing(ReadOnlyMemory<byte> bytes, DateTimeOffset? now = null)
    {
        using var json = Parse(bytes, 400);
        var root = json.RootElement;
        Format(root, ListingDocument.FormatId);
        Optional(root, "purchasedAt", e =>
        {
            Text(e);
            var value = e.GetString()!;
            if (ValidateListingDate("purchasedAt", value, now) is not null)
            {
                throw Error(ResaleErrorCode.Range);
            }
        });
        Optional(root, "purchasedAs", Enum("new", "used", "built", "unknown"));
        Optional(root, "warrantyUntil", e =>
        {
            Text(e);
            if (ValidateListingDate("warrantyUntil", e.GetString()!, now) is not null)
            {
                throw Error(ResaleErrorCode.Range);
            }
        });
        Optional(root, "smoking", Enum("yes", "no"));
        Optional(root, "pets", Enum("yes", "no"));
        Optional(root, "wiped", Enum("done", "willDo"));
        foreach (var name in new[] { "usage", "osIncluded", "cosmetic", "defects", "repairs", "accessories", "wipeMethod" })
        {
            Optional(root, name, e =>
            {
                Text(e);
                if (ValidateListingText(name, e.GetString()!) is not null)
                {
                    throw Error(ResaleErrorCode.Text);
                }
            });
        }

        return root.Deserialize(ConditionJsonContext.Default.ListingDocument)!;
    }

    public static byte[] ExportListing(ListingDocument listing)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(listing, ConditionJsonContext.Default.ListingDocument);
        ImportListing(bytes);
        return bytes;
    }

    private static bool TryMonth(string value, bool allowYear, out DateTime date) =>
        DateTime.TryParseExact(value, allowYear ? ["yyyy-MM", "yyyy"] : ["yyyy-MM"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static int ListingTextLimit(string field) => field switch
    {
        "wipeMethod" => 100,
        "usage" or "osIncluded" => 200,
        _ => 400
    };

    public static ResaleErrorCode? ValidateListingText(string field, string value) =>
        SafeText(value, ListingTextLimit(field)) ? null : ResaleErrorCode.Text;

    public static ResaleErrorCode? ValidateListingDate(string field, string value, DateTimeOffset? now = null)
    {
        if (!SafeText(value, 400))
        {
            return ResaleErrorCode.Text;
        }

        // The seller writes the month of the calendar on the wall: just after midnight in Japan, UTC is still in the month before.
        var purchase = field == "purchasedAt";
        return TryMonth(value, purchase, out var date) &&
            (!purchase || date <= (now ?? DateTimeOffset.Now).DateTime.Date)
            ? null : ResaleErrorCode.Range;
    }

    public static string NormalizeListingText(string value) => value.ReplaceLineEndings(" ");

    internal static JsonDocument Parse(ReadOnlyMemory<byte> bytes, int maxText, int maxBytes = MaxBytes)
    {
        if (bytes.Length > maxBytes)
        {
            throw Error(ResaleErrorCode.Size);
        }

        try
        {
            if (bytes.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            {
                throw Error(ResaleErrorCode.Encoding);
            }

            Utf8.GetCharCount(bytes.Span);
        }
        catch (DecoderFallbackException)
        {
            throw Error(ResaleErrorCode.Encoding);
        }

        try
        {
            var reader = new Utf8JsonReader(bytes.Span, new JsonReaderOptions { MaxDepth = 17 });
            while (reader.Read())
            {
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray && reader.CurrentDepth >= 16)
                {
                    throw Error(ResaleErrorCode.Depth);
                }
            }

            var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            try
            {
                Inspect(document.RootElement, maxText);
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw Error(ResaleErrorCode.Shape);
        }
    }

    internal static bool SafeText(string value, int limit = 128) =>
        value.Length <= limit && !value.EnumerateRunes().Any(r =>
            Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator || r.Value == 0xFFFD);

    private static void Inspect(JsonElement element, int maxText)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!names.Add(property.Name))
                    {
                        throw Error(ResaleErrorCode.DuplicateKey);
                    }

                    if (!SafeText(property.Name, maxText))
                    {
                        throw Error(ResaleErrorCode.Text);
                    }

                    Inspect(property.Value, maxText);
                }

                break;
            case JsonValueKind.Array:
                if (element.GetArrayLength() > 64)
                {
                    throw Error(ResaleErrorCode.ListLimit);
                }

                foreach (var item in element.EnumerateArray())
                {
                    Inspect(item, maxText);
                }

                break;
            case JsonValueKind.String:
                if (!SafeText(element.GetString()!, maxText))
                {
                    throw Error(ResaleErrorCode.Text);
                }

                break;
        }
    }

    internal static void Format(JsonElement root, string expected)
    {
        var element = Required(root, "format");
        Text(element);
        var actual = element.GetString()!;
        if (actual == expected)
        {
            return;
        }

        var prefix = expected[..^1];
        throw Error(actual.StartsWith(prefix, StringComparison.Ordinal)
            && System.Numerics.BigInteger.TryParse(actual.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            && version > 1 ? ResaleErrorCode.FutureFormat : ResaleErrorCode.Format);
    }

    internal static JsonElement Required(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var property)
            ? property : throw Error(ResaleErrorCode.Shape);

    internal static void Object(JsonElement root, params (string Name, Action<JsonElement> Validate)[] fields)
    {
        foreach (var field in fields)
        {
            field.Validate(Required(root, field.Name));
        }
    }

    private static void Optional(JsonElement root, string name, Action<JsonElement> validate)
    {
        if (root.TryGetProperty(name, out var value))
        {
            validate(value);
        }
    }

    internal static Action<JsonElement> Wrapped(Action<JsonElement> validate) => root =>
    {
        var status = Required(root, "status");
        Enum("ok", "unsupported", "denied", "timeout", "error", "gone", "notCollected")(status);
        var source = Required(root, "source");
        Text(source);
        if (!ValidSource(source.GetString()!))
        {
            throw Error(ResaleErrorCode.Shape);
        }

        var present = root.TryGetProperty("value", out var value);
        if (present != (status.GetString() == "ok") || (present && value.ValueKind == JsonValueKind.Null))
        {
            throw Error(ResaleErrorCode.StatusValue);
        }

        if (present)
        {
            validate(value);
        }
    };

    internal static bool ValidSource(string source) => source.Length is > 0 and <= 32 &&
        source.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-');

    internal static Action<JsonElement> Array(Action<JsonElement> validate) => root =>
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw Error(ResaleErrorCode.Shape);
        }

        foreach (var item in root.EnumerateArray())
        {
            validate(item);
        }
    };

    internal static void Text(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.String)
        {
            throw Error(ResaleErrorCode.Shape);
        }
    }

    private static Action<JsonElement> Enum(params string[] allowed) => e =>
    {
        Text(e);
        if (!allowed.Contains(e.GetString(), StringComparer.Ordinal))
        {
            throw Error(ResaleErrorCode.Shape);
        }
    };

    private static void Boolean(JsonElement e)
    {
        if (e.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw Error(ResaleErrorCode.Shape);
        }
    }

    private static void Integer(JsonElement e) => Long(e, int.MaxValue);
    private static void Capacity(JsonElement e) => Long(e, CapacityLimit - 1);
    internal static void Long(JsonElement e, long maximum)
    {
        if (e.ValueKind != JsonValueKind.Number)
        {
            throw Error(ResaleErrorCode.Shape);
        }

        if (!e.TryGetInt64(out var value) || value < 0 || value > maximum)
        {
            throw Error(ResaleErrorCode.Range);
        }
    }

    internal static void Number(JsonElement e, double minimum = 0, double maximum = double.MaxValue)
    {
        if (e.ValueKind != JsonValueKind.Number)
        {
            throw Error(ResaleErrorCode.Shape);
        }

        if (!e.TryGetDouble(out var value) || !double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw Error(ResaleErrorCode.Range);
        }
    }

    private static void Big(JsonElement e)
    {
        Text(e);
        var text = e.GetString()!;
        if (text.Length == 0 || text.Any(c => c is < '0' or > '9') ||
            !UInt128.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            throw Error(ResaleErrorCode.Range);
        }
    }

    private static void Date(JsonElement e)
    {
        Text(e);
        if (!DateOnly.TryParseExact(e.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw Error(ResaleErrorCode.Shape);
        }
    }

    // A version and a PCI id have one known form. Anything else would put free text into the listing.
    private static void Version(JsonElement e)
    {
        Text(e);
        var text = e.GetString()!;
        if (text.Length is 0 or > 64 || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+') ||
            ConditionPrivacy.AnyPc.Identifies(text, version: true))
        {
            throw Error(ResaleErrorCode.Shape);
        }
    }

    private static void PciId(JsonElement e)
    {
        Text(e);
        if (!IsPciId(e.GetString()!))
        {
            throw Error(ResaleErrorCode.Shape);
        }
    }

    internal static bool IsPciId(string text) =>
        text.Length == 9 && text[4] == ':' && text.Remove(4, 1).All(char.IsAsciiHexDigit);

    private static void Instant(JsonElement e)
    {
        Text(e);
        if (!e.TryGetDateTimeOffset(out var date) || date.Offset != TimeSpan.Zero ||
            !(e.GetString()!.EndsWith('Z') || e.GetString()!.EndsWith("+00:00", StringComparison.Ordinal)))
        {
            throw Error(ResaleErrorCode.Shape);
        }
    }

    private static void Module(JsonElement e) => Object(e, ("slot", Wrapped(Text)), ("capacityBytes", Wrapped(Capacity)),
        ("type", Wrapped(Enum("ddr3", "ddr4", "ddr5", "lpddr4", "lpddr5", "other"))),
        ("speedMtPerSec", Wrapped(Integer)), ("manufacturer", Wrapped(Text)), ("partNumber", Wrapped(Text)));
    private static void Gpu(JsonElement e) => Object(e, ("name", Wrapped(Text)), ("vendor", Wrapped(Text)),
        ("pciId", Wrapped(PciId)), ("dedicatedBytes", Wrapped(Capacity)));
    private static void Storage(JsonElement e) => Object(e, ("index", v => Long(v, 1023)), ("model", Wrapped(Text)),
        ("firmware", Wrapped(Text)), ("bus", Wrapped(Enum("nvme", "sata", "usb", "emmc", "raid", "other"))),
        ("mediaType", Wrapped(Enum("ssd", "hdd", "emmc", "other"))), ("capacityBytes", Wrapped(Capacity)), ("health", Wrapped(Health)));
    private static void Health(JsonElement e) => Object(e, ("kind", Enum("nvme", "ata")),
        ("temperatureC", Wrapped(v => Number(v, -60, 200))), ("powerOnHours", Wrapped(Big)), ("powerCycles", Wrapped(Big)),
        ("unsafeShutdowns", Wrapped(Big)), ("dataWrittenBytes", Wrapped(Big)), ("dataReadBytes", Wrapped(Big)),
        ("percentageUsed", Wrapped(v => Number(v))), ("availableSparePercent", Wrapped(v => Number(v, 0, 100))),
        ("availableSpareThresholdPercent", Wrapped(v => Number(v, 0, 100))), ("criticalWarning", Wrapped(v => Long(v, 255))),
        ("mediaErrors", Wrapped(Big)), ("smartPassed", Wrapped(Boolean)), ("reallocatedSectors", Wrapped(Big)),
        ("pendingSectors", Wrapped(Big)), ("offlineUncorrectable", Wrapped(Big)), ("crcErrors", Wrapped(Big)));
    private static void Battery(JsonElement e) => Object(e, ("present", Wrapped(Boolean)), ("designMwh", Wrapped(Capacity)),
        ("fullMwh", Wrapped(Capacity)), ("cycleCount", Wrapped(Integer)), ("chemistry", Wrapped(Text)));
    private static void Display(JsonElement e) => Object(e, ("widthPx", Wrapped(Integer)), ("heightPx", Wrapped(Integer)),
        ("diagonalInches", Wrapped(v => Number(v))), ("internal", Wrapped(Boolean)));
    private static void Network(JsonElement e) => Object(e, ("kind", Wrapped(Enum("ethernet", "wifi", "bluetooth"))),
        ("linkSpeedBitsPerSec", Wrapped(v => Long(v, long.MaxValue))), ("wifiStandard", Wrapped(Text)));
    private static void Thermal(JsonElement e) => Object(e, ("part", Enum("cpu", "gpu", "storage", "board")),
        ("index", v => Long(v, 1023)), ("celsius", Wrapped(v => Number(v, -60, 200))));
    private static void Check(JsonElement e) => Object(e, ("kind", Enum("system", "cpu", "memory", "storage", "gpu")),
        ("outcome", Enum("completed", "stopped", "failed")), ("verdict", Enum("ok", "caution", "check", "unavailable")),
        ("finishedAtUtc", Instant), ("durationSec", v => Number(v)), ("appVersion", Version));

    private static ResaleImportException Error(ResaleErrorCode code) => new(code);
}
