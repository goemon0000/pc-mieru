using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcMieru.Core.Reporting;

/// <summary>
/// Two defences against a serial number that an OEM wrote into a field the report keeps as a model number (SKU, version, family,
/// product, a memory part number, a BIOS version). The serial itself is hidden by its key name (<c>serialNumber</c>); these catch
/// the copies. See docs/REDACTION.md.
/// <list type="number">
/// <item><b>Echo</b> (this class as an instance): the serial values of the same report are collected before anything is hidden, and
/// any text that has one of them in it (any case, with or without "-", "_", "." or a space between its characters) has that part
/// replaced. It is built from the tree it is applied to, so it needs no list of fields: it works on every string of the report.</item>
/// <item><b>Shape</b> (<see cref="LooksLikeSerial"/>): the four fields <see cref="SimpleRedactor.SerialShapedPaths"/> name are checked
/// for a word shaped like a serial number, whether or not the same report has a serial to compare with.</item>
/// </list>
/// </summary>
public sealed partial class SerialMatcher
{
    /// <summary>A serial shorter than this is not matched: a short one ("1", "0", "N/A") would break a good field and is no secret.</summary>
    internal const int MinSerialLength = 6;

    /// <summary>A serial made only of digits must be longer: a 6 digit number is found in too many measurements and dates.</summary>
    internal const int MinDigitOnlySerialLength = 8;

    /// <summary>A hyphen-separated group (or a whole word with no hyphen) is serial-like from this many characters, when it mixes letters and digits.</summary>
    internal const int MinShapedLength = 8;

    /// <summary>A word split by two hyphens or more is serial-like from this many letters and digits in all.</summary>
    internal const int MinShapedSplitLength = 12;

    /// <summary>A word of digits only is serial-like from this length ("20240101" is a date and must stay, so the limit is above 8).</summary>
    internal const int MinShapedDigitsLength = 10;

    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

    public static readonly SerialMatcher Empty = new(null);

    // What SMBIOS and EDID write when the maker left the serial out. Found in the serial field, such a value is not a secret, and it is also
    // what the model fields say ("To Be Filled By O.E.M.", "Default string"), so matching it would only damage them. Words with no digit
    // ("Default", "Unspecified", "Not Provided", "Standard", "Notebook", "Desktop", "System Product Name", "Chassis Serial", "INVALID SERIAL",
    // "ABCDEF", a maker name such as "Samsung" or "Kingston") never get here: a serial with no digit is not an echo source at all (see Core).
    // So this list only has the placeholders that do have a digit.
    private static readonly HashSet<string> JunkSerials = new(StringComparer.Ordinal)
    {
        "UNKNOWN", "NOTPRESENT", "INVALID", "NOSERIAL", "SERIAL", "SYSTEMSKU",
        "0123456789", "123456789", "1234567890", "0123456789ABCDEF", "12345678", "01234567", "SERNUM0",
        "16843009", // EDID serial 0x01010101, which many monitors write when they have none
    };

    private static readonly string[] JunkParts =
        ["SERIALNUMBER", "TOBEFILLED", "DEFAULTSTRING", "NOTSPECIFIED", "NOTAVAILABLE", "NOTAPPLICABLE", "NOTPROVIDED", "NOTDEFINED", "FILLEDBYOEM", "FILLBYOEM"];

    // A word with no digit is no echo source (see Core), but a serial that is made of letters only and is the whole value of one of the few fields
    // named in SimpleRedactor.WholeValuePaths is still hidden there: such a field holds a model name or nothing, never a plain word of the
    // maker's. These are the words that are not secrets either: what a maker writes for "no serial", and the makers' own names.
    private static readonly HashSet<string> JunkWords = new(StringComparer.Ordinal)
    {
        "UNKNOWN", "NOTPRESENT", "INVALID", "NOSERIAL", "SERIAL", "SYSTEMSKU", "DEFAULT", "UNSPECIFIED", "UNDEFINED", "STANDARD", "NOTEBOOK",
        "DESKTOP", "LAPTOP", "CHASSIS", "CHASSISSERIAL", "SYSTEMPRODUCTNAME", "SYSTEMVERSION", "INVALIDSERIAL", "ABCDEF", "ABCDEFGH", "GENERIC",
        "NONE", "OTHER", "MOTHERBOARD", "BASEBOARD", "COMPUTER", "SYSTEM", "PRODUCT", "VERSION",
        "SAMSUNG", "KINGSTON", "CORSAIR", "CRUCIAL", "MICRON", "HYNIX", "SKHYNIX", "MICROSOFT", "LENOVO", "ASUS", "ASUSTEK", "GIGABYTE", "ASROCK",
        "BIOSTAR", "ACER", "DELL", "INTEL", "NVIDIA", "SEAGATE", "TOSHIBA", "SANDISK", "ADATA", "GSKILL", "PATRIOT", "TEAMGROUP", "WESTERNDIGITAL",
        "FUJITSU", "PANASONIC", "SAMSUNGELECTRONICS", "MICROSTAR", "ELPIDA", "NANYA", "APACER", "TRANSCEND", "LEXAR", "SILICONPOWER", "PNY",
        "HEWLETTPACKARD", "APPLE", "SONY", "HITACHI", "EIZO", "BENQ", "VIEWSONIC", "PHILIPS",
    };

    private readonly Regex? _regex;
    private readonly HashSet<string>? _whole;

    private SerialMatcher(Regex? regex, HashSet<string>? whole = null)
    {
        _regex = regex;
        _whole = whole;
    }

    /// <summary>True when this matcher can hide nothing: it has neither an echo pattern nor a set of letters-only serials for the whole-value rule.</summary>
    public bool IsEmpty => _regex is null && _whole is null;

    /// <summary>The matcher for every serial in this tree (the values under <c>serialNumber</c> and <c>uniqueId</c>, plain or in a Value&lt;T&gt; wrapper).</summary>
    public static SerialMatcher FromTree(JsonNode? node) => FromTree(node, DefaultTimeout);

    /// <summary>Same, with the time one match may take. Only a test shortens it (to prove that a timeout hides the whole text).</summary>
    internal static SerialMatcher FromTree(JsonNode? node, TimeSpan timeout)
    {
        var found = new List<string>();
        Collect(node, found);
        if (node is not null && Sources.TryGetValue(node, out var extra))
        {
            Collect(extra, found);
        }

        return FromSerials(found, timeout);
    }

    /// <summary>
    /// The hardware categories whose data has a serial number (a <c>SerialNumber</c> or <c>UniqueId</c> in the model: the board with its system and
    /// chassis, memory modules, storage devices, displays). A test reads the model by reflection and fails when one is missing here.
    /// </summary>
    public static readonly IReadOnlyList<Hardware.Model.HardwareCategory> HardwareSerialCategories =
        [Hardware.Model.HardwareCategory.Board, Hardware.Model.HardwareCategory.Memory, Hardware.Model.HardwareCategory.Storage, Hardware.Model.HardwareCategory.Display];

    // Trees that are a part of a bigger machine (the MCP get_hardware narrowed to one category) and the whole tree their serials come from.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonNode, JsonNode> Sources = new();

    /// <summary>
    /// Says that <paramref name="data"/> is only a part of a machine whose whole tree is <paramref name="source"/>: <see cref="FromTree(JsonNode?)"/>
    /// of <paramref name="data"/> then also collects the serials of <paramref name="source"/>, so a serial of another category is still found
    /// in this one (the MCP get_hardware answers one category, and a serial of the board can be copied into a memory part number).
    /// <paramref name="source"/> is read, never written. Returns <paramref name="data"/>.
    /// </summary>
    public static JsonNode WithSerialsFrom(JsonNode data, JsonNode source)
    {
        Sources.AddOrUpdate(data, source);
        return data;
    }

    public static SerialMatcher FromSerials(IEnumerable<string> serials) => FromSerials(serials, DefaultTimeout);

    internal static SerialMatcher FromSerials(IEnumerable<string> serials, TimeSpan timeout)
    {
        var patterns = new List<(int Length, string Pattern)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? whole = null;
        foreach (var serial in serials)
        {
            var core = Core(serial);
            if (core is null)
            {
                if (WholeValueCore(serial) is { } word)
                {
                    (whole ??= new HashSet<string>(StringComparer.Ordinal)).Add(word);
                }

                continue;
            }

            // two serials with the same letters can be written with different separators: each keeps its own pattern
            var pattern = Pattern(serial);
            if (seen.Add(pattern.ToUpperInvariant()))
            {
                patterns.Add((core.Length, pattern));
            }
        }

        if (patterns.Count == 0)
        {
            return whole is null ? Empty : new SerialMatcher(null, whole);
        }

        // the longest first, so a serial that holds another is cut out whole
        var all = string.Join("|", patterns.OrderByDescending(p => p.Length).Select(p => p.Pattern));
        return new SerialMatcher(new Regex(all, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, timeout), whole);
    }

    /// <summary>
    /// True when the whole of <paramref name="text"/> is a serial of this hardware that is made of letters only (any case, with or without
    /// " ", ".", "_" or "-" in it). Asked only for the fields of <see cref="SimpleRedactor.WholeValuePaths"/>: anywhere else a plain word
    /// would be damaged for nothing.
    /// </summary>
    public bool IsWholeValue(string text)
    {
        if (_whole is null || text.Length == 0)
        {
            return false;
        }

        var word = LettersOnly(text);
        return word is not null && _whole.Contains(word);
    }

    /// <summary>True when <paramref name="path"/> is one of <see cref="SimpleRedactor.WholeValuePaths"/> and the whole of <paramref name="text"/> is a letters-only serial of this hardware.</summary>
    public bool IsWholeValueAt(string path, string text) => SimpleRedactor.IsWholeValuePath(path) && IsWholeValue(text);

    /// <summary>
    /// The one entry every output uses for a string field of the hardware (the report JSON, the Markdown, the MCP detail, the GUI copy):
    /// the whole-value rule, then the shape rule, then the echo. See <see cref="ScrubField(string, string, string, string)"/>.
    /// </summary>
    public string ScrubField(string path, string text, string placeholder) => ScrubField(path, text, text, placeholder);

    /// <summary>
    /// <paramref name="original"/> is the text as the hardware wrote it, <paramref name="cleaned"/> the same text after the content pass
    /// (user name, host name and so on). The whole-value rule is asked of the original (a cleaned text no longer equals the serial); the
    /// shape rule and the echo cut work on the cleaned one. A field outside <see cref="SimpleRedactor.WholeValuePaths"/> and
    /// <see cref="SimpleRedactor.SerialShapedPaths"/> only has the echo.
    /// </summary>
    public string ScrubField(string path, string original, string cleaned, string placeholder) =>
        IsWholeValueAt(path, original)
            ? placeholder
            : Apply(SimpleRedactor.ScrubSerialShape(path, cleaned), placeholder);

    /// <summary>The upper-case letters of a serial that is worth hiding whole: letters only, 6 or more, 3 different at least, not a word that is no secret.</summary>
    internal static string? WholeValueCore(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return null;
        }

        var word = LettersOnly(serial);
        if (word is null || word.Length < MinSerialLength || word.Distinct().Count() < 3
            || JunkWords.Contains(word) || JunkSerials.Contains(word) || JunkParts.Any(part => word.Contains(part, StringComparison.Ordinal)))
        {
            return null;
        }

        return word;
    }

    // upper-case letters of a text made of letters and the separators " ", ".", "_", "-" only; null when it has a digit or any other character
    private static string? LettersOnly(string text)
    {
        var word = new StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            if (char.IsLetter(c))
            {
                word.Append(char.ToUpperInvariant(c));
            }
            else if (c is not (' ' or '.' or '_' or '-'))
            {
                return null;
            }
        }

        return word.ToString();
    }

    /// <summary>The text with every echo of a serial replaced by <paramref name="placeholder"/>; the rest of the text stays.</summary>
    public string Apply(string text, string placeholder)
    {
        if (_regex is null || text.Length == 0 || text == placeholder)
        {
            return text;
        }

        try
        {
            return _regex.Replace(text, placeholder);
        }
        catch (RegexMatchTimeoutException)
        {
            // never let a pathological text through unhidden: hide it whole
            return placeholder;
        }
    }

    /// <summary>Replaces the echoes in every string of a JSON tree, in place. Names of members are not text of the hardware and stay.</summary>
    public void ScrubStrings(JsonNode? node, string placeholder)
    {
        if (_regex is null)
        {
            return;
        }

        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).ToArray())
                {
                    Replace(obj[name], text => obj[name] = text, placeholder);
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var index = i;
                    Replace(array[index], text => array[index] = text, placeholder);
                }

                break;
        }
    }

    private void Replace(JsonNode? child, Action<string> set, string placeholder)
    {
        if (child is JsonValue value && value.TryGetValue<string>(out var text))
        {
            var scrubbed = Apply(text, placeholder);
            if (!ReferenceEquals(scrubbed, text) && scrubbed != text)
            {
                set(scrubbed);
            }
        }
        else
        {
            ScrubStrings(child, placeholder);
        }
    }

    /// <summary>A disk's uniqueId is "eui.&lt;hex&gt;" or "naa.&lt;hex&gt;": the prefix is a type, the hex is the identity.</summary>
    private static string WithoutTypePrefix(string serial)
    {
        var text = serial.Trim();
        return text.StartsWith("eui.", StringComparison.OrdinalIgnoreCase) || text.StartsWith("naa.", StringComparison.OrdinalIgnoreCase)
            ? text[4..] : text;
    }

    /// <summary>
    /// The letters and digits of the serial in order. Between any two of them one space, ".", "_" or "-" may stand, and where the serial itself
    /// has something else ("PF/2A#41", "AB - 12"), that many characters of any kind that is no letter or digit.
    /// </summary>
    private static string Pattern(string serial)
    {
        var pattern = new StringBuilder();
        var gap = 0;
        var unusual = false;
        foreach (var c in WithoutTypePrefix(serial))
        {
            if (!char.IsLetterOrDigit(c))
            {
                gap++;
                unusual |= gap > 1 || !(char.IsWhiteSpace(c) || c is '.' or '_' or '-');
                continue;
            }

            if (pattern.Length > 0)
            {
                pattern.Append(unusual ? $@"[^\p{{L}}\p{{Nd}}]{{0,{gap}}}" : @"[\s._\-]?");
            }

            pattern.Append(Regex.Escape(c.ToString()));
            gap = 0;
            unusual = false;
        }

        return pattern.ToString();
    }

    /// <summary>
    /// The letters and digits of a serial, when it is worth matching: long enough, not one repeated character ("00000000"), not what a maker
    /// writes for "no serial" ("To Be Filled By O.E.M.", "Default string").
    /// </summary>
    internal static string? Core(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return null;
        }

        var text = WithoutTypePrefix(serial);
        var core = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                core.Append(c);
            }
        }

        var letters = core.ToString();
        var upper = letters.ToUpperInvariant();
        var digitsOnly = letters.All(char.IsDigit);
        // A serial is a mix of letters and digits or all digits. A value with no digit is a word ("Default", "Samsung", "Notebook"): it would
        // break every model field that has it, and a real serial of letters only is the price of that (docs/REDACTION.md, limits).
        if (letters.Length < (digitsOnly ? MinDigitOnlySerialLength : MinSerialLength)
            || !letters.Any(char.IsDigit)
            || upper.Distinct().Count() < 3
            || JunkSerials.Contains(upper)
            || JunkParts.Any(part => upper.Contains(part, StringComparison.Ordinal)))
        {
            return null;
        }

        return letters;
    }

    private static void Collect(JsonNode? node, List<string> found)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (name, child) in obj)
                {
                    if (name.Equals("serialNumber", StringComparison.OrdinalIgnoreCase) || name.Equals("uniqueId", StringComparison.OrdinalIgnoreCase))
                    {
                        var text = TextOf(child);
                        if (text is not null)
                        {
                            found.Add(text);
                        }
                    }
                    else
                    {
                        Collect(child, found);
                    }
                }

                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    Collect(child, found);
                }

                break;
        }
    }

    /// <summary>A plain string, or the "value" of a Value&lt;T&gt; wrapper.</summary>
    private static string? TextOf(JsonNode? node)
    {
        if (node is JsonValue plain && plain.TryGetValue<string>(out var text))
        {
            return text;
        }

        if (node is JsonObject wrapper && wrapper["value"] is JsonValue inner && inner.TryGetValue<string>(out var wrapped))
        {
            return wrapped;
        }

        return null;
    }

    /// <summary>
    /// True when this word looks like a serial number and not like a model. One word (no space), only letters, digits and hyphens, and one of:
    /// a hyphen-separated group of <see cref="MinShapedLength"/> or more characters that has both a letter and a digit ("PF2ABCDE",
    /// "5CD1234XYZ", "SN-9X7K2M4P-0042"); or two or more hyphens and <see cref="MinShapedSplitLength"/> or more letters and digits ("AB12-CD34-EF56");
    /// or <see cref="MinShapedDigitsLength"/> digits or more and no letter. A word with "_", ".", "#", "/" or "+" in it is a model
    /// (Surface_Laptop_4_1950, 8TJ88EA#ABJ, a version number): a serial number is not written that way. A short model with a hyphen
    /// ("B550-PLUS", "SF314-58", "J72739-304") has no group that long and stays. Meant for the four fields that hold a model name, not for
    /// a BIOS version or a part number, which are long letter-and-digit words by nature.
    /// </summary>
    internal static bool LooksLikeSerial(string word)
    {
        if (word.Length == 0 || word.StartsWith('-') || word.EndsWith('-'))
        {
            return false;
        }

        var letters = 0;
        var digits = 0;
        var hyphens = 0;
        var groupLetters = 0;
        var groupDigits = 0;
        var mixedLongGroup = false;
        foreach (var c in word.Append('-'))
        {
            if (c is >= '0' and <= '9')
            {
                digits++;
                groupDigits++;
            }
            else if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
            {
                letters++;
                groupLetters++;
            }
            else if (c == '-')
            {
                // the appended one closes the last group and is not counted
                if (groupLetters > 0 && groupDigits > 0 && groupLetters + groupDigits >= MinShapedLength)
                {
                    mixedLongGroup = true;
                }

                groupLetters = 0;
                groupDigits = 0;
                hyphens++;
            }
            else
            {
                return false;
            }
        }

        hyphens--; // the appended one
        if (letters == 0)
        {
            return digits >= MinShapedDigitsLength;
        }

        return mixedLongGroup || (digits > 0 && hyphens >= 2 && letters + digits >= MinShapedSplitLength);
    }


    /// <summary>The text with each serial-shaped word replaced by <paramref name="placeholder"/>; words around it stay ("Lenovo PF2ABCDE" is "Lenovo &lt;redacted&gt;").</summary>
    internal static string ScrubShapedWords(string text, string placeholder) =>
        text.Length == 0 || text == placeholder
            ? text
            : WordRegex().Replace(text, m => LooksLikeSerial(m.Value) ? placeholder : m.Value);

    // a word ends at a space, at brackets and quotes around it, and at "," ";" ":" "=": "(PF2ABCDE)" and "SN=PF2ABCDE" have the word PF2ABCDE
    [GeneratedRegex(@"[^\s()\[\]{},;:=""']+")]
    private static partial Regex WordRegex();
}
