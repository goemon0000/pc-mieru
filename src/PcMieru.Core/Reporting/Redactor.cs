using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcMieru.Core.Reporting;

/// <summary>Who to hide in text: user name, PC name and the user profile folder.</summary>
public sealed record RedactionContext(string UserName, string MachineName, string UserProfile)
{
    public static RedactionContext FromEnvironment() =>
        new(Environment.UserName, Environment.MachineName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}

/// <summary>
/// The one redactor (SPEC section 9): user name to &lt;user&gt;, the user folder to %USERPROFILE%, the PC name to
/// &lt;host&gt;, serial/MAC/IP/DNS/SSID hidden, command lines never shown. It works in two ways at once, because a
/// secret is either under a known key or somewhere inside a sentence:
/// by key name on the JSON tree (commandLine, serialNumber, macAddress, ipAddresses, dnsServers, ssid and friends) and by
/// content on every string (profile paths in all spellings, UNC servers, MAC, IPv4/IPv6, device instance IDs, the user
/// and PC name as whole words). It is applied to the final JSON tree or text right before output, so error texts and
/// device IDs are covered too. A few free-text fields that a person typed (a volume label, an audio endpoint name, a
/// USB product string) are blanked by their place in the tree, not by a global key: "label" and "name" mean other
/// things elsewhere. <see cref="Enabled"/> is fixed when the process starts (--no-redact); the per-call overloads of
/// <see cref="IRedactor"/> can only switch redaction off for one call, never on when the process turned it off.
/// </summary>
public sealed partial class SimpleRedactor : IRedactor
{
    public const string Placeholder = "<redacted>";

    /// <summary>
    /// Under these keys the whole value is replaced (a Value&lt;T&gt; keeps its status, loses its value).
    /// "uniqueId" is a disk's own identifier ("eui.&lt;hex&gt;" / "naa.&lt;hex&gt;" out of its device id descriptor): like its serial number
    /// it belongs to that one drive and nobody else, so it is hidden the same way (the disk identity of DESIGN-A 5.1 carries it).
    /// The disk's SCSI "location"
    /// ("Port:Path:Target:Lun") is deliberately NOT here: it names a slot on the controller, not a device, and "location" is also the
    /// PCI, USB and memory-array position every hardware report shows (a global blank would remove those). It stays readable.
    /// </summary>
    private static readonly HashSet<string> BlankKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "commandLine", "serialNumber", "macAddress", "ipAddresses", "dnsServers", "ssid",
        "bssid", "uuid", "machineGuid", "productKey", "uniqueId",
    };

    /// <summary>
    /// Blanked only at this place in the tree. A path is the dotted key names from the root; an array adds "[]" and a
    /// Value&lt;T&gt; wrapper's own "value" is not a segment, so <c>audio[].name</c> is the friendly name of every audio
    /// endpoint however deep the hardware tree sits in a report. The match is on the end of the path.
    /// These are names that a person, a pairing wizard or a monitor's own EDID carries: a drive label ("Foobaro's backup"),
    /// the endpoint name Windows builds from a Bluetooth device ("Headphones (Foobaro's AirPods)"), a USB product string,
    /// a network adapter the owner renamed ("Foobaro Wi-Fi"), the monitor's EDID name descriptor (the same value as displays[].model, which is kept: hidden for continuity
    /// with 0.7.6, not for protection), and the audio
    /// device's adapter name. "label", "name" and "adapter" mean other things elsewhere, so each is blanked by its place.
    /// </summary>
    public static readonly IReadOnlyList<string> BlankedPaths =
    [
        "volumes[].label", "network[].name", "displays[].details.monitorName", "audio[].name", "audio[].details.adapter", "usb[].name",
        // The parent of a USB device is written as the parent's NAME: FriendlyName, else DeviceDesc, else BusReportedName, else "USB device";
        // plus " (VID_xxxx&PID_xxxx)" when the parent has those ids, else " on <the parent's own parent>" (a root hub's child reads
        // "<hub name> on <controller name>"), and a root hub's own parentId is just the host controller's name. It carries the same renameable
        // text as the parent's own usb[].name, so it is hidden too.
        "usb[].parentId",
        // The connection name ("Foobaro's Wi-Fi", "Ethernet 2"): the part of a network adapter that its owner renames most often.
        "network[].details.description",
        // The live summary's adapter name is the same renameable InterfaceAlias; the MCP path never goes through ReportBuilder.Prepare.
        "system.nics[].name",
        // Machine identifiers (0.7.8). A LUID is the adapter's own id for this boot, and the live summary's adapter id is that LUID text; a NIC's
        // id is its NetCfgInstanceId GUID, which Windows makes once for the install of that card and never changes. None of them is
        // something a person names, but each tells one machine from another, and no diagnosis needs it: the model, vendor, PCI id and
        // driver say which card it is. The JSON keys "serialNumber", "uuid", "macAddress", "machineGuid" and "productKey" are blanked by BlankKeys.
        "gpus[].luid", "system.gpus[].id", "system.nics[].id",
    ];

    /// <summary>
    /// Free text that is usually made by Windows or an installer but that a person can also make (a custom power plan, another
    /// account's name, a folder the person created). Such a field keeps its value only when it is one of the known shapes below and
    /// is replaced by the placeholder otherwise, so the report still says "High performance" or "SYSTEM" or "C:\Windows\..." and never
    /// says "Foobaro's plan". The test is made on the text after the content pass (so the user name is already &lt;user&gt;).
    /// Same path syntax as <see cref="BlankedPaths"/>; see docs/REDACTION.md.
    /// </summary>
    private static readonly (string Path, Func<string, bool> IsKnown)[] KeptWhenKnown =
    [
        ("os.powerPlan", IsStockPowerPlan),
        ("details.owner", IsSystemOrOwnAccount),
        ("details.path", IsStockImagePath),
    ];

    /// <summary>
    /// The four fields that hold a model name an OEM writes by hand and where a serial number has been seen to land (0.7.9): the system's SKU,
    /// version and family, and the chassis version. A word in them that has the shape of a serial number (see
    /// <see cref="SerialMatcher.LooksLikeSerial"/>) is replaced by the placeholder, the other words stay. This is a guess from the spelling, so
    /// it is limited to these fields: a product ("21HD00FJJP" is a Lenovo model), a BIOS version ("N3HET84W (1.84 )") and a memory part number
    /// ("M378A1K43DB2-CTD") are long words of letters and digits by nature and a shape rule would remove what a diagnosis reads. Those are
    /// covered by the echo check instead (<see cref="SerialMatcher"/>, applied to every string of the report). Same path syntax as <see cref="BlankedPaths"/>.
    /// </summary>
    public static readonly IReadOnlyList<string> SerialShapedPaths =
    [
        "details.system.skuNumber", "details.system.version", "details.system.family", "details.chassis.version",
    ];

    /// <summary>
    /// The fields where a serial number that is made of letters only is hidden when it is the whole value (see <see cref="SerialMatcher.IsWholeValue"/>):
    /// the four of <see cref="SerialShapedPaths"/> and the board product. A letters-only serial is not an echo source anywhere else, because a word
    /// ("Default", "Samsung") would be cut out of every field that has it; here the value is the serial or it is not.
    /// </summary>
    public static readonly IReadOnlyList<string> WholeValuePaths = [.. SerialShapedPaths, "board.product"];

    private static readonly HashSet<string> StockPowerPlans = new(StringComparer.OrdinalIgnoreCase)
    {
        "Balanced", "High performance", "Power saver", "Ultimate Performance",
        "バランス", "高パフォーマンス", "省電力", "究極のパフォーマンス", // i18n-ok: os-name
    };

    /// <summary>
    /// Version-like fields: a four-part number such as 1.2.3.4 is a firmware version here, not an IPv4 address,
    /// so the IPv4 mask is not applied to them. Everything else about them is redacted as usual.
    /// </summary>
    private static readonly HashSet<string> VersionKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "version", "build", "driverVersion", "biosVersion", "tpmVersion", "firmware", "revision", "vbios", "schemaVersion",
        "protocolVersion", "driverDate", "biosDate",
    };

    private static readonly HashSet<string> SharedProfileFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Public", "Default", "Default User", "All Users", "desktop.ini",
    };

    private readonly RedactionContext _context;
    private readonly Regex? _userRegex;
    private readonly Regex? _hostRegex;
    private readonly Regex? _shortNameRegex;
    private readonly Regex? _profileRegex;

    public SimpleRedactor(RedactionContext context, bool enabled)
    {
        _context = context;
        Enabled = enabled;
        _userRegex = WholeWord(context.UserName);
        _hostRegex = WholeWord(context.MachineName);
        _shortNameRegex = ShortNameRegex(context.UserName);
        _profileRegex = ProfileRegex(context.UserProfile);
    }

    public bool Enabled { get; }

    public string RedactText(string text) => Enabled ? Redact(text, hideIpv4: true) : text;

    /// <summary>True when a rule finds something to hide in <paramref name="text"/>. In a version field, 1.2.3.4 is a version (<see cref="VersionKeys"/>).</summary>
    internal bool Identifies(string text, bool version) => Redact(text, hideIpv4: !version) != text;

    public JsonNode? RedactJson(JsonNode? node)
    {
        if (Enabled && node is not null)
        {
            // The serials are read before anything is hidden: the key rule below blanks them, and the echo check needs the values.
            Walk(node, hideIpv4: true, string.Empty, SerialMatcher.FromTree(node));
        }

        return node;
    }

    /// <summary>True when a key at this tree path is one of <see cref="BlankedPaths"/>.</summary>
    internal static bool IsBlankedPath(string path)
    {
        foreach (var blanked in BlankedPaths)
        {
            if (PathEndsWith(path, blanked))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The four plans Windows ships, in English and Japanese. Any other name was typed by a person or an OEM tool.</summary>
    internal static bool IsStockPowerPlan(string name) => StockPowerPlans.Contains(name.Trim());

    /// <summary>A process owner that names no person: a Windows service account, a session helper account, or the user already hidden by the content pass.</summary>
    internal static bool IsSystemOrOwnAccount(string owner) => KnownAccountRegex().IsMatch(owner);

    /// <summary>An image under the folders that only an installer or Windows writes to (the user folder is already %USERPROFILE%).</summary>
    internal static bool IsStockImagePath(string path) => StockPathRegex().IsMatch(path) && !ParentSegmentRegex().IsMatch(path);

    /// <summary>True when a key at this tree path is one of <see cref="WholeValuePaths"/>.</summary>
    internal static bool IsWholeValuePath(string path)
    {
        foreach (var whole in WholeValuePaths)
        {
            if (PathEndsWith(path, whole))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when a key at this tree path is one of <see cref="SerialShapedPaths"/>.</summary>
    internal static bool IsSerialShapedPath(string path)
    {
        foreach (var shaped in SerialShapedPaths)
        {
            if (PathEndsWith(path, shaped))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The text of a model field with the words that look like a serial number replaced; any other field is returned as it is.</summary>
    internal static string ScrubSerialShape(string path, string text) =>
        IsSerialShapedPath(path) ? SerialMatcher.ScrubShapedWords(text, Placeholder) : text;

    private static string KeepOnlyKnown(string path, string text)
    {
        if (text.Length == 0 || text == Placeholder)
        {
            return text;
        }

        foreach (var (rulePath, isKnown) in KeptWhenKnown)
        {
            if (PathEndsWith(path, rulePath))
            {
                return isKnown(text) ? text : Placeholder;
            }
        }

        return text;
    }

    private static bool PathEndsWith(string path, string suffix) =>
        path.Equals(suffix, StringComparison.OrdinalIgnoreCase)
        || (path.Length > suffix.Length && path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && path[path.Length - suffix.Length - 1] == '.');

    private string Redact(string text, bool hideIpv4)
    {
        if (text.Length == 0)
        {
            return text;
        }

        // Paths first: once the folder is %USERPROFILE%, no later rule can see the name inside it.
        if (_profileRegex is not null)
        {
            text = _profileRegex.Replace(text, "%USERPROFILE%");
        }

        text = OtherProfileRegex().Replace(text, static m => SharedProfileFolders.Contains(m.Groups[2].Value) ? m.Value : m.Groups[1].Value + "<user>");
        if (_shortNameRegex is not null)
        {
            text = _shortNameRegex.Replace(text, "<user>");
        }

        text = UncRegex().Replace(text, @"\\<host>\");
        text = LuidRegex().Replace(text, "luid_<id>");
        text = DeviceInstanceRegex().Replace(text, static m => IsWindowsMadeInstance(m.Groups[3].Value) ? m.Value : m.Groups[1].Value + "\\" + m.Groups[2].Value + "\\<id>");
        text = BluetoothAddressRegex().Replace(text, "$1<mac>");
        text = MacRegex().Replace(text, "<mac>");
        text = Ipv6Regex().Replace(text, "<ip>");
        if (hideIpv4)
        {
            text = Ipv4Regex().Replace(text, "<ip>");
        }

        if (_hostRegex is not null)
        {
            text = _hostRegex.Replace(text, "<host>");
        }

        if (_userRegex is not null)
        {
            text = _userRegex.Replace(text, "<user>");
        }

        return text;
    }

    private void Walk(JsonNode node, bool hideIpv4, string path, SerialMatcher serials)
    {
        switch (node)
        {
            case JsonObject obj:
                var isValue = PcMieruJson.IsValueWrapper(obj); // a record with a "status" member of its own (the battery's) is not a wrapper
                foreach (var (name, child) in obj.ToList())
                {
                    if (child is null)
                    {
                        continue;
                    }

                    // The "value" of a Value<T> is the same place as the Value<T> itself, not one level down.
                    var childPath = isValue && name == "value" ? path : path.Length == 0 ? name : path + "." + name;
                    if (BlankKeys.Contains(name) || IsBlankedPath(childPath))
                    {
                        if (child is JsonObject valueObject && PcMieruJson.IsValueWrapper(valueObject))
                        {
                            if (valueObject.ContainsKey("value"))
                            {
                                valueObject["value"] = Placeholder;
                            }

                            // Its own source and detail are ordinary text (an error message can carry a path or a name): clean them by content.
                            foreach (var member in new[] { "source", "detail" })
                            {
                                if (valueObject[member] is JsonValue memberValue && memberValue.TryGetValue<string>(out var memberText))
                                {
                                    valueObject[member] = serials.Apply(Redact(memberText, hideIpv4), Placeholder);
                                }
                            }
                        }
                        else if (child is not JsonValue plain || !plain.TryGetValue<string>(out var text) || text.Length > 0)
                        {
                            // An empty label stays empty: "no label" is a fact, not a secret.
                            obj[name] = Placeholder;
                        }
                    }
                    else if (child is JsonValue value && value.TryGetValue<string>(out var s))
                    {
                        // A Value<T> wrapper's "value" shares its path, so a keep-if-known rule reaches the plain and the wrapped form alike.
                        obj[name] = serials.ScrubField(childPath, s, KeepOnlyKnown(childPath, Redact(s, hideIpv4 && !VersionKeys.Contains(name))), Placeholder);
                    }
                    else
                    {
                        Walk(child, hideIpv4 && !VersionKeys.Contains(name), childPath, serials);
                    }
                }

                break;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var child = array[i];
                    if (child is JsonValue value && value.TryGetValue<string>(out var s))
                    {
                        array[i] = serials.Apply(Redact(s, hideIpv4), Placeholder);
                    }
                    else if (child is not null)
                    {
                        Walk(child, hideIpv4, path + "[]", serials);
                    }
                }

                break;
        }
    }

    /// <summary>
    /// A name is replaced as a whole word only when it is 3 or more characters long. A one-letter user or a PC called
    /// "PC" would shred every sentence ("PC Mieru"); such names are still hidden inside paths and UNC names.
    /// </summary>
    private static Regex? WholeWord(string name) =>
        name.Length >= 3
            ? new Regex(@"(?<![\p{L}\p{N}_])" + Regex.Escape(name) + @"(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            : null;

    /// <summary>
    /// The user folder in every spelling: either slash, a \\?\ prefix, any case. Matches only up to the end of the
    /// folder name, so a longer sibling ("C:\Users\alice2") is not cut in half.
    /// </summary>
    private static Regex? ProfileRegex(string profile)
    {
        profile = profile.Trim().TrimEnd('\\', '/');
        if (profile.Length == 0)
        {
            return null;
        }

        var pattern = Regex.Escape(profile).Replace(@"\\", @"[\\/]", StringComparison.Ordinal);
        return new Regex(@"(?:\\\\\?\\)?" + pattern + @"(?![\p{L}\p{N}_~])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// The 8.3 short form of a long user folder name ("Administrator" is "ADMINI~1"). Windows builds it from the first
    /// six characters plus ~N, and that spelling shows up in %TEMP%.
    /// </summary>
    private static Regex? ShortNameRegex(string user)
    {
        var letters = new string(user.Where(c => c is not (' ' or '.')).ToArray());
        if (letters.Length < 3 || (user.Length <= 8 && !user.Contains(' ', StringComparison.Ordinal) && !user.Contains('.', StringComparison.Ordinal)))
        {
            return null;
        }

        var prefix = letters[..Math.Min(6, letters.Length)];
        return new Regex(@"(?<![\p{L}\p{N}_])" + Regex.Escape(prefix) + @"~\d(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>A device instance such as 5&amp;2a1b3c4d&amp;0&amp;2 is made by Windows; a real serial number is anything else.</summary>
    private static bool IsWindowsMadeInstance(string instance) => WindowsInstanceRegex().IsMatch(instance);

    /// <summary>NT AUTHORITY\SYSTEM and friends, per-service and per-session helper accounts, or the user and PC already replaced by the content pass.</summary>
    [GeneratedRegex(@"^(?:NT AUTHORITY\\(?:SYSTEM|LOCAL SERVICE|NETWORK SERVICE)|NT SERVICE\\[^\\]+|Window Manager\\DWM-\d+|Font Driver Host\\UMFD-\d+|<host>\\<user>|<user>)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KnownAccountRegex();

    /// <summary>X:\Windows\, X:\Program Files\, X:\Program Files (x86)\, X:\ProgramData\Microsoft\ and %USERPROFILE%\AppData\.</summary>
    [GeneratedRegex(@"^(?:[A-Za-z]:\\(?:Windows|Program Files(?: \(x86\))?|ProgramData\\Microsoft)\\|%USERPROFILE%\\AppData\\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StockPathRegex();

    /// <summary>A ".." segment (C:\Windows\..\Users\bob): the prefix says stock but the path climbs out of it, so it is not stock.</summary>
    [GeneratedRegex(@"(?:^|[\\/])\.\.(?:[\\/]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ParentSegmentRegex();

    /// <summary>Another account's folder (X:\Users\bob\...) hides the name, but the shared folders stay readable.</summary>
    [GeneratedRegex(@"(\b[A-Za-z]:[\\/]Users[\\/])([^\\/\s""':*?<>|%]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherProfileRegex();

    /// <summary>\\server\share (not the \\?\ and \\.\ device prefixes).</summary>
    [GeneratedRegex(@"\\\\(?![?.]\\)[^\\/\s""'?*<>|]+\\")]
    private static partial Regex UncRegex();

    [GeneratedRegex(@"\b[0-9A-Fa-f]{2}([:-])[0-9A-Fa-f]{2}(\1[0-9A-Fa-f]{2}){4}\b")]
    private static partial Regex MacRegex();

    [GeneratedRegex(@"(?<![\w.])(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?:\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)){3}(?![\w]|\.\d)")]
    private static partial Regex Ipv4Regex();

    [GeneratedRegex(@"(?<![\w:.])(?:(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){1,7}:(?:[0-9A-Fa-f]{1,4}(?::[0-9A-Fa-f]{1,4}){0,5})?|:(?::[0-9A-Fa-f]{1,4}){1,7})(?:%\w+)?(?![\w:])")]
    private static partial Regex Ipv6Regex();

    /// <summary>USB\VID_xxxx&amp;PID_xxxx\instance and friends: the last part is the device's own serial number when it has one.</summary>
    [GeneratedRegex(@"\b(USB|USBSTOR|BTHENUM|BTHLE|HID|SCSI|IDE|NVME|SWD)\\([^\\\s""'<>|]+)\\([^\\\s""'<>|]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceInstanceRegex();

    /// <summary>
    /// An adapter's LUID in the text form the GPU code uses everywhere (luid_0x00000000_0x0000a001): it also ends up inside a finding's id
    /// ("gpu.temperatureHigh:luid_...") and in the name of a GPU that DXGI did not list. The shape is used for nothing else, so it is safe to mask by content.
    /// A GUID-shaped value is deliberately not masked by content: the saved check's runId, a partition's type GUID and a class GUID are GUIDs a report must keep.
    /// </summary>
    [GeneratedRegex(@"(?<![0-9A-Za-z])luid_0x[0-9a-f]{8}_0x[0-9a-f]{8}(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LuidRegex();

    [GeneratedRegex(@"^\d+&[0-9a-f]+&\d+&[0-9a-f]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsInstanceRegex();

    /// <summary>Bluetooth device IDs embed the device's MAC address (DEV_AABBCCDDEEFF).</summary>
    [GeneratedRegex(@"(DEV_|BLUETOOTHDEVICE_)[0-9A-Fa-f]{12}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BluetoothAddressRegex();
}
