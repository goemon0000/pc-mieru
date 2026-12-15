using System.Globalization;

namespace PcMieru.Core;

/// <summary>
/// The language-dependent part of "a number and its unit" and of the date, time and size patterns a person reads (0.8.0 unit 0-E). The NUMBER is written by the caller
/// (the OS region decides the decimal mark and the digit groups, see <c>Fmt</c> in the Gui); what a language may decide is the unit symbol, the order of number and unit, the space
/// between them and the little patterns around them ("{text} - {detail}", "{value}/s"). Ja and En read the same today; a translation of another language may differ.
/// Machine-readable output (reports, MCP JSON, CSV, the wire) never goes through here: it keeps its own invariant text.
/// </summary>
public static class UnitText
{
    /// <summary>"62.4 °C", "1.4 GB": the template of <paramref name="unitKey"/> (a <c>core.unit.*</c> key) with the already formatted number in it.</summary>
    public static string With(string unitKey, string number, Language? language = null) =>
        Strings.Format(unitKey, new Dictionary<string, string>(1) { ["value"] = number }, language);

    /// <summary>"3 MB" for an unit the table does not know (a unit name that comes from data, such as a check's own unit).</summary>
    public static string Generic(string number, string unit, Language? language = null) =>
        Strings.Format("core.fmt.qty", new Dictionary<string, string>(2) { ["value"] = number, ["unit"] = unit }, language);

    /// <summary>"12.5 MB" plus "/s": a rate written from the text of a size.</summary>
    public static string PerSecond(string size, Language? language = null) =>
        Strings.Format("core.fmt.perSec", new Dictionary<string, string>(1) { ["value"] = size }, language);

    /// <summary>"&lt;0.01": a value too small for the digits that are shown.</summary>
    public static string LessThan(string number, Language? language = null) =>
        Strings.Format("core.fmt.lessThan", new Dictionary<string, string>(1) { ["value"] = number }, language);

    /// <summary>"Not collected - why": a text with its detail after it.</summary>
    public static string WithDetail(string text, string detail, Language? language = null) =>
        Strings.Format("core.fmt.withDetail", new Dictionary<string, string>(2) { ["text"] = text, ["detail"] = detail }, language);

    /// <summary>" (Denied)" or " (Denied: reason)": the state of a value written after it (a leading space is part of the pattern, so a language may write it without one).</summary>
    public static string StatusAfter(string status, string? detail, Language? language = null) =>
        string.IsNullOrWhiteSpace(detail)
            ? Strings.Format("core.fmt.statusOnly", new Dictionary<string, string>(1) { ["status"] = status }, language)
            : Strings.Format("core.fmt.statusDetail", new Dictionary<string, string>(2) { ["status"] = status, ["detail"] = detail }, language);

    /// <summary>
    /// The pattern of a local date and time ("yyyy/MM/dd HH:mm:ss"), applied with the invariant culture so the order is the language's and not the region's. The pseudo-locale and a
    /// translation that is not a valid pattern use the English one (a pattern is machinery; a garbled one would throw or print nonsense).
    /// </summary>
    public static string DateTimePattern(Language? language = null)
    {
        var chosen = language ?? Strings.Current;
        var text = chosen == Language.Qps ? Strings.Get("core.fmt.dateTime", Language.En) : Strings.Get("core.fmt.dateTime", chosen);
        try
        {
            _ = new DateTime(2000, 1, 2, 3, 4, 5, DateTimeKind.Utc).ToString(text, CultureInfo.InvariantCulture);
            return text;
        }
        catch (FormatException)
        {
            return Strings.Get("core.fmt.dateTime", Language.En);
        }
    }
}

/// <summary>
/// The unit symbols and small patterns of <see cref="UnitText"/>. A unit entry is one template with {value} (the number the caller formatted), so a language can put the symbol
/// before the number or use a no-break space. Ja and En are the same text on purpose: the symbols are the international ones the screens have always shown.
/// </summary>
internal static class UnitStrings
{
    public static readonly StringEntry[] All =
    [
        // Plain quantities.
        new("core.unit.percent", "{value} %", "{value} %"),
        new("core.unit.mhz", "{value} MHz", "{value} MHz"),
        new("core.unit.ghz", "{value} GHz", "{value} GHz"),
        new("core.unit.hz", "{value} Hz", "{value} Hz"),
        new("core.unit.mts", "{value} MT/s", "{value} MT/s"),
        new("core.unit.mv", "{value} mV", "{value} mV"),
        new("core.unit.v", "{value} V", "{value} V"),
        new("core.unit.w", "{value} W", "{value} W"),
        new("core.unit.wh", "{value} Wh", "{value} Wh"),
        new("core.unit.mm", "{value} mm", "{value} mm"),
        new("core.unit.ms", "{value} ms", "{value} ms"),
        new("core.unit.bit", "{value} bit", "{value} bit"),
        new("core.unit.rpm", "{value} rpm", "{value} rpm"),
        new("core.unit.celsius", "{value} °C", "{value} °C"),

        // Sizes (1024 steps: the memory and disk figures).
        new("core.unit.size.b", "{value} B", "{value} B"),
        new("core.unit.size.kb", "{value} KB", "{value} KB"),
        new("core.unit.size.mb", "{value} MB", "{value} MB"),
        new("core.unit.size.gb", "{value} GB", "{value} GB"),
        new("core.unit.size.tb", "{value} TB", "{value} TB"),

        // Network rates (1000 steps). The bit and the byte ladders are separate keys because their symbols differ in case ("kbps" and "kB/s").
        new("core.unit.bitrate.bps", "{value} bps", "{value} bps"),
        new("core.unit.bitrate.kbps", "{value} kbps", "{value} kbps"),
        new("core.unit.bitrate.mbps", "{value} Mbps", "{value} Mbps"),
        new("core.unit.bitrate.gbps", "{value} Gbps", "{value} Gbps"),
        new("core.unit.bitrate.tbps", "{value} Tbps", "{value} Tbps"),
        new("core.unit.byterate.b", "{value} B/s", "{value} B/s"),
        new("core.unit.byterate.kb", "{value} kB/s", "{value} kB/s"),
        new("core.unit.byterate.mb", "{value} MB/s", "{value} MB/s"),
        new("core.unit.byterate.gb", "{value} GB/s", "{value} GB/s"),
        new("core.unit.byterate.tb", "{value} TB/s", "{value} TB/s"),

        // The speed of a link as the hardware lists show it ("Kbps" with a capital K, as the adapter reports it).
        new("core.unit.link.kbps", "{value} Kbps", "{value} Kbps"),

        // Patterns around them.
        new("core.fmt.qty", "{value} {unit}", "{value} {unit}"),
        new("core.fmt.perSec", "{value}/s", "{value}/s"),
        new("core.fmt.lessThan", "<{value}", "<{value}"),
        new("core.fmt.withDetail", "{text} - {detail}", "{text} - {detail}"),
        new("core.fmt.statusOnly", " ({status})", " ({status})"),
        new("core.fmt.statusDetail", " ({status}: {detail})", " ({status}: {detail})"),

        // A .NET custom date and time pattern, not a sentence: it is applied with the invariant culture (see UnitText.DateTimePattern) and never run through the pseudo-locale.
        new("core.fmt.dateTime", "yyyy/MM/dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss"),
    ];
}
