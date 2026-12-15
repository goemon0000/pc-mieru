using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Gui;

/// <summary>
/// One entry of the parts tree: a category (CPU, GPUs, ...) or one item below it (one GPU, one memory module, one volume).
/// Built from the JSON form of the hardware model, so the page shows whatever the model holds and never invents a value.
/// </summary>
internal sealed class PartsNode
{
    public PartsNode(string id, string? titleKey, string title, string categoryKey, JsonObject? whole, JsonObject? props)
    {
        Id = id;
        TitleKey = titleKey;
        Title = title;
        CategoryKey = categoryKey;
        Whole = whole;
        Props = props;
    }

    /// <summary>"cpu", "gpu.0", "memory.1": stable while the hardware does not change, so the selection survives a reload.</summary>
    public string Id { get; }

    /// <summary>A category's title comes from the string table (so it follows the language); an item's title is data.</summary>
    public string? TitleKey { get; }

    public string Title { get; }

    public string CategoryKey { get; }

    /// <summary>The {status, source, value} wrapper of the category. Items share their category's wrapper (it carries the source).</summary>
    public JsonObject? Whole { get; }

    /// <summary>The object whose properties are the rows. Null for an array category (its rows are its items) and for a category with no data.</summary>
    public JsonObject? Props { get; }

    public List<PartsNode> Children { get; } = [];

    public IReadOnlyList<StaticPartField> StaticFields { get; set; } = [];

    public StaticHardwareStrings? StaticStrings { get; set; }

    public string DisplayTitle => TitleKey is null ? Title : StaticStrings?.Get(TitleKey) ?? Strings.Get(TitleKey);

    public override string ToString() => DisplayTitle;
}

/// <summary>One line of the property grid.</summary>
/// <param name="Stamp">When a live value was read (a clock time, shown on the row), or null for the rows of the collected model, which have none.</param>
internal sealed record PartsRow(string Key, string Label, string Text, ValueStatus Status, string Source, string? Detail, bool Expert, string? Stamp = null);

/// <summary>Turns the JSON of a <see cref="HardwareInfo"/> into tree nodes and property rows. No UI in here.</summary>
internal static class PartsModel
{
    private static readonly string[] StatusNames = ["notCollected", "ok", "unsupported", "denied", "timeout", "error", "gone"];

    /// <summary>The model's categories in the order the tree shows them: (JSON name, string-table key).</summary>
    private static readonly (string Json, string Key)[] Categories =
    [
        ("cpu", "cpu"),
        ("memory", "memory"),
        ("board", "board"),
        ("gpus", "gpu"),
        ("storage", "storage"),
        ("network", "network"),
        ("displays", "display"),
        ("audio", "audio"),
        ("usb", "usb"),
        ("battery", "battery"),
        ("os", "os"),
    ];

    /// <summary>Ids, serial numbers and low-level details. They are kept, but folded away under "details" so the page stays readable.</summary>
    private static readonly HashSet<string> ExpertKeys = new(StringComparer.Ordinal)
    {
        "family", "stepping", "instructionSets",
        "serialNumber", "partNumber", "revision", "ranks", "voltageMillivolts",
        "luid", "pciId", "vbios", "pcieGeneration", "pcieWidth",
        "macAddress", "ipAddresses", "dnsServers",
        "vendorId", "productId", "parentId",
        "firmware", "partitionStyle", "trimSupported",
        "manufactureWeek", "bitsPerSample", "sampleRateHz",
        "build", "virtualizationBasedSecurity", "hvci",
    };

    private static readonly string[] TitleKeys = ["name", "model", "product", "slot"];

    public static int CategoryCount => Categories.Length;

    /// <summary>The tree: one node per category (all present, even when the value is missing), items as children.</summary>
    public static List<PartsNode> Build(JsonObject root)
    {
        var nodes = new List<PartsNode>(Categories.Length);
        foreach (var (json, key) in Categories)
        {
            var titleKey = "gui.hw.cat." + key;
            if (root[json] is not JsonObject whole)
            {
                nodes.Add(new PartsNode(key, titleKey, string.Empty, key, null, null));
                continue;
            }

            var inner = StatusOf(whole) == ValueStatus.Ok ? whole["value"] : null;
            switch (inner)
            {
                case JsonObject obj:
                    var single = new PartsNode(key, titleKey, string.Empty, key, whole, obj);
                    AddChildren(single, obj, whole);
                    nodes.Add(single);
                    break;
                case JsonArray array:
                    var list = new PartsNode(key, titleKey, string.Empty, key, whole, null);
                    for (var i = 0; i < array.Count; i++)
                    {
                        if (array[i] is JsonObject item)
                        {
                            var child = new PartsNode(key + "." + i.ToString(CultureInfo.InvariantCulture), null, ItemTitle(item, i), key, whole, item);
                            AddChildren(child, item, whole);
                            list.Children.Add(child);
                        }
                    }

                    nodes.Add(list);
                    break;
                default:
                    nodes.Add(new PartsNode(key, titleKey, string.Empty, key, whole, null));
                    break;
            }
        }

        return nodes;
    }

    /// <summary>Finds a node by id anywhere in the tree.</summary>
    public static PartsNode? Find(IEnumerable<PartsNode> nodes, string id)
    {
        foreach (var node in nodes)
        {
            if (node.Id == id)
            {
                return node;
            }

            if (Find(node.Children, id) is { } inner)
            {
                return inner;
            }
        }

        return null;
    }

    public static void ApplyStaticDetails(PartsNode node, StaticPartDetails details, StaticHardwareStrings strings)
    {
        node.StaticFields = details.Fields;
        node.StaticStrings = strings;
        if (node.CategoryKey == "memory")
        {
            var original = node.Children.ToArray();
            node.Children.Clear();
            foreach (var section in details.Sections)
            {
                var slot = original.FirstOrDefault(n => n.Title == section.Title && n.StaticFields.Count == 0)
                    ?? StaticChild(node, section, strings);
                slot.StaticFields = section.Fields;
                slot.StaticStrings = strings;
                node.Children.Add(slot);
            }

            node.Children.AddRange(original.Where(n => n.StaticFields.Count == 0));
            return;
        }

        node.Children.AddRange(details.Sections.Select(section => StaticChild(node, section, strings)));
    }

    private static PartsNode StaticChild(PartsNode parent, StaticPartSection section, StaticHardwareStrings strings) =>
        new(parent.Id + ".static." + section.Id,
            section.LocalizeTitle ? "gui.hw.static." + section.Title : null, section.Title,
            parent.CategoryKey, parent.Whole, null) { StaticFields = section.Fields, StaticStrings = strings };

    /// <summary>Restores the displayed static details and child order on a tree built from redacted JSON.</summary>
    public static void CopyStaticDetails(PartsNode displayed, PartsNode target)
    {
        if (displayed.StaticStrings is null)
        {
            return;
        }

        target.StaticFields = displayed.StaticFields;
        target.StaticStrings = displayed.StaticStrings;
        var children = target.Children.ToDictionary(child => child.Id, StringComparer.Ordinal);
        target.Children.Clear();
        foreach (var child in displayed.Children)
        {
            if (!children.TryGetValue(child.Id, out var copy))
            {
                copy = new PartsNode(child.Id, child.TitleKey, child.Title, child.CategoryKey, target.Whole, null);
            }

            CopyStaticDetails(child, copy);
            target.Children.Add(copy);
        }
    }

    /// <summary>
    /// Runs every text of the static details through the matcher's one field entry (<see cref="PcMieru.Core.Reporting.SerialMatcher.ScrubField(string, string, string)"/>),
    /// with the path the report uses for the same field (<c>board.product</c>, <c>memory.partNumber</c>). The details are put back into a copy
    /// after the tree was redacted and are not in it, so the tree's own pass never saw them.
    /// </summary>
    public static void ScrubStaticFields(PartsNode node, PcMieru.Core.Reporting.SerialMatcher serials, string placeholder)
    {
        if (node.StaticFields.Count > 0)
        {
            node.StaticFields = node.StaticFields.Select(field =>
                field.Value.Data?.Text is { } text
                    ? field with { Value = field.Value with { Data = field.Value.Data with { Text = serials.ScrubField(node.CategoryKey + "." + field.Key, text, placeholder) } } }
                    : field).ToList();
        }

        foreach (var child in node.Children)
        {
            ScrubStaticFields(child, serials, placeholder);
        }
    }

    /// <summary>The rows of one node, in the model's order. Expert rows are marked, not removed: the page decides whether to fold them.</summary>
    public static List<PartsRow> Rows(PartsNode node, StaticHardwareStrings? labels = null)
    {
        var rows = new List<PartsRow>();
        var source = SourceOf(node.Whole);
        if (node.Props is null && node.StaticStrings is { } arrayStrings && node.StaticFields.Count > 0)
        {
            rows.AddRange(node.StaticFields.Select(field => StaticRow(field, arrayStrings)));
            AddSlotRows(node, rows, arrayStrings);
            return rows;
        }

        if (node.Props is null)
        {
            if (node.Whole is null || StatusOf(node.Whole) != ValueStatus.Ok)
            {
                rows.Add(new PartsRow(
                    node.CategoryKey,
                    node.DisplayTitle,
                    Fmt.Dash,
                    node.Whole is null ? ValueStatus.NotCollected : StatusOf(node.Whole),
                    source,
                    node.Whole?["detail"]?.GetValue<string>(),
                    false));
            }
            else if (node.Children.Count == 0)
            {
                rows.Add(new PartsRow(node.CategoryKey, node.DisplayTitle, Strings.Get("gui.common.nothing"), ValueStatus.Ok, source, null, false));
            }
            else
            {
                for (var i = 0; i < node.Children.Count; i++)
                {
                    var label = "#" + (i + 1).ToString(CultureInfo.CurrentCulture);
                    rows.Add(new PartsRow(label, label, node.Children[i].DisplayTitle, ValueStatus.Ok, source, null, false));
                }
            }

            return rows;
        }

        foreach (var (key, value) in node.Props)
        {
            AddRow(rows, node.CategoryKey, key, value, source, labels ?? node.StaticStrings, nested: false);
        }

        if (node.StaticStrings is not { } strings)
        {
            return rows;
        }

        foreach (var field in node.StaticFields)
        {
            var row = StaticRow(field, strings);
            var legacyKey = field.Key switch
            {
                "ratedSpeedMtPerSec" => "speedMtPerSec",
                "setSpeedMtPerSec" => "configuredSpeedMtPerSec",
                "minStaticMillivolts" => "minVoltageMillivolts",
                "maxStaticMillivolts" => "maxVoltageMillivolts",
                "configuredStaticMillivolts" => "configuredVoltageMillivolts",
                "l2StaticBytes" => "l2CacheBytes",
                "l3StaticBytes" => "l3CacheBytes",
                "smbiosMaxMhz" => "maxClockMhz", // both are SMBIOS Type 4 offset 0x14: one row, the one that says where it comes from
                _ => field.Key,
            };
            var index = rows.FindIndex(r => r.Key == legacyKey);
            if (index < 0)
            {
                rows.Add(row);
            }
            else if (node.CategoryKey != "cpu" || field.Key == "socket"
                || row.Status == ValueStatus.Ok || rows[index].Status != ValueStatus.Ok)
            {
                rows[index] = row;
            }
        }

        AddSlotRows(node, rows, strings);
        return rows;
    }

    private static void AddSlotRows(PartsNode node, List<PartsRow> rows, StaticHardwareStrings strings)
    {
        if (node.Id != "memory" || node.StaticFields.Count == 0)
        {
            return;
        }

        foreach (var slot in node.Children)
        {
            var size = slot.StaticFields.FirstOrDefault(f => f.Key == "capacityBytes");
            var occupied = slot.StaticFields.FirstOrDefault(f => f.Key == "memoryOccupied");
            if (size is not null)
            {
                var row = StaticRow(size, strings) with { Label = slot.DisplayTitle };
                rows.Add(occupied?.Value.Data?.Boolean is false
                    ? row with { Text = strings.Get("gui.hw.static.emptySlot") }
                    : row);
            }
            else if (slot.StaticFields.FirstOrDefault(f => f.Key == "slot") is { } missing)
            {
                rows.Add(StaticRow(missing, strings));
            }
        }
    }

    private static PartsRow StaticRow(StaticPartField field, StaticHardwareStrings strings)
    {
        var key = field.Key;
        var marker = key.IndexOf(" #", StringComparison.Ordinal);
        var label = marker < 0 ? strings.Label(key) : strings.Label(key[..marker]) + key[marker..];
        var value = field.Value;
        var reason = strings.Reason(value.Detail);
        var text = value.Data switch
        {
            { Boolean: { } flag } when key == "memoryOccupied" => strings.Get(flag ? "gui.hw.static.occupiedSlot" : "gui.hw.static.emptySlot"),
            { Boolean: { } flag } => Strings.Get(flag ? "gui.hw.yes" : "gui.hw.no"),
            { Int32: { } n } when key.EndsWith("Mhz", StringComparison.Ordinal) => UnitText.With("core.unit.mhz", n.ToString(CultureInfo.CurrentCulture)),
            { Int32: { } n } when key.EndsWith("Millivolts", StringComparison.Ordinal) => UnitText.With("core.unit.mv", n.ToString(CultureInfo.CurrentCulture)),
            { Int32: { } n } when key.StartsWith("cacheLineBytes", StringComparison.Ordinal) => UnitText.With("core.unit.size.b", n.ToString(CultureInfo.CurrentCulture)),
            { Int32: { } n } => Number(key, n),
            { Int64: { } n } => Number(key.Split(' ', 2)[0], n),
            { Text: { } s } => s,
            _ when value.Status == ValueStatus.Unsupported &&
                key is "spdTimings" or "xmpProfiles" or "expoProfiles" or "activeTimings" or "activeMemoryProfile" => reason ?? Fmt.Dash,
            _ => Fmt.Dash,
        };
        return new PartsRow(key, label, text, value.Status, value.Source, reason, false);
    }

    /// <summary>
    /// A value becomes one row. A record without a status of its own (the model's "details") is opened: its members become
    /// rows of the same part, marked as details so they fold away. Lists of parts are the tree's children, not rows.
    /// </summary>
    private static void AddRow(List<PartsRow> rows, string category, string key, JsonNode? value, string source,
        StaticHardwareStrings? labels, bool nested)
    {
        if (value is JsonArray array && array.Any(e => e is JsonObject))
        {
            return;
        }

        if (value is JsonObject record && !IsValueWrapper(record))
        {
            foreach (var (innerKey, innerValue) in record)
            {
                AddRow(rows, category, innerKey, innerValue, source, labels, nested: true);
            }

            return;
        }

        // The Wi-Fi fields of a wired adapter are in the JSON with a reason; a row that only says "Unsupported" per cable is noise.
        if (value is JsonObject notWireless
            && IsValueWrapper(notWireless)
            && notWireless["status"]!.GetValue<string>() == "unsupported"
            && (notWireless["detail"] as JsonValue)?.TryGetValue<string>(out var notWirelessDetail) == true
            && notWirelessDetail == PcMieru.Core.Hardware.Model.NetworkAdapter.NotWirelessReason)
        {
            return;
        }

        var row = Row(category, key, value, source, labels?.Label(key) ?? Label(key));
        rows.Add(nested && !row.Expert ? row with { Expert = true } : row);
    }

    /// <summary>The whole tree as plain text for pasting. Missing values say why; nothing is left blank.</summary>
    public static string ToText(IReadOnlyList<PartsNode> nodes, StaticHardwareStrings? labels = null)
    {
        var sb = new StringBuilder();
        foreach (var node in nodes)
        {
            AppendNode(sb, node, 2, labels);
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    public static string Label(string key) =>
        LabelKeys.Contains(key) ? Strings.Get("gui.hw.f." + key)
            : IsInstruction(key) ? key : Humanize(key);

    private static bool IsInstruction(string key) =>
        key.Length > 0 && char.IsAsciiLetterUpper(key[0]) && key.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '.' or '-');

    public static string StatusText(ValueStatus status) => Strings.Status(status);

    /// <summary>
    /// Whether an object is a Value&lt;T&gt; in JSON: { "status": "ok", "source": ..., "value"?: ..., "detail"?: ... }. Its "status" is always a string.
    /// A details record can have a member of its own called "status" (the battery's); that member is itself a Value, so it is an object, and the
    /// record is not a wrapper.
    /// </summary>
    internal static bool IsValueWrapper(JsonObject value) => PcMieruJson.IsValueWrapper(value);

    public static ValueStatus StatusOf(JsonObject value)
    {
        var index = IsValueWrapper(value) ? Array.IndexOf(StatusNames, value["status"]!.GetValue<string>()) : -1;
        return index >= 0 ? (ValueStatus)index : ValueStatus.Error;
    }

    public static string SourceOf(JsonObject? value) => value?["source"]?.GetValue<string>() ?? string.Empty;

    /// <summary>The name of the sample data's source in the model (every value of a --fakes run says it).</summary>
    internal const string SampleSource = "fake";

    /// <summary>A source for a person to read: the sample data says what it is; any other source keeps its technical name ("-" when there is none).</summary>
    public static string SourceText(string source) =>
        source.Length == 0 ? Fmt.Dash : string.Equals(source, SampleSource, StringComparison.Ordinal) ? Strings.Get("gui.hw.src.sample") : source;

    /// <summary>The text of a grid cell for a key and a JSON value: units from the key's name, enums by name, lists joined.</summary>
    public static string Format(string key, JsonNode? node)
    {
        switch (node)
        {
            case null:
                return Fmt.Dash;
            case JsonArray array:
                return array.Count == 0 ? Strings.Get("gui.common.nothing") : string.Join(", ", array.Select(e => Format(key, e)));
            case JsonValue value:
                switch (value.GetValueKind())
                {
                    case System.Text.Json.JsonValueKind.True:
                    case System.Text.Json.JsonValueKind.False:
                        return Strings.Get(value.GetValue<bool>() ? "gui.hw.yes" : "gui.hw.no");
                    case System.Text.Json.JsonValueKind.String:
                        var text = value.GetValue<string>();
                        return EnumKeys.Contains(key) ? EnumText(text) : text;
                    case System.Text.Json.JsonValueKind.Number when double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number):
                        return Number(key, number);
                    default:
                        return value.ToJsonString();
                }

            default:
                return node.ToJsonString();
        }
    }

    private static PartsRow Row(string category, string key, JsonNode? value, string wholeSource, string label)
    {
        var expert = ExpertKeys.Contains(key) || (category == "cpu" && key == "model");
        if (value is JsonObject wrapper && IsValueWrapper(wrapper))
        {
            var status = StatusOf(wrapper);
            var text = status == ValueStatus.Ok ? Format(key, wrapper["value"]) : Fmt.Dash;
            return new PartsRow(key, label, text, status, SourceOf(wrapper), wrapper["detail"]?.GetValue<string>(), expert);
        }

        return new PartsRow(key, label, Format(key, value), ValueStatus.Ok, wholeSource, null, expert);
    }

    private static void AddChildren(PartsNode parent, JsonObject obj, JsonObject whole)
    {
        foreach (var (key, value) in obj)
        {
            if (value is not JsonArray array || !array.Any(e => e is JsonObject))
            {
                continue;
            }

            for (var i = 0; i < array.Count; i++)
            {
                if (array[i] is JsonObject item)
                {
                    parent.Children.Add(new PartsNode(
                        parent.Id + "." + key + "." + i.ToString(CultureInfo.InvariantCulture),
                        null,
                        ItemTitle(item, i),
                        parent.CategoryKey,
                        whole,
                        item));
                }
            }
        }
    }

    /// <summary>A name for an item: its name/model/product/slot when the model has one, a drive letter for a volume, else "#n".</summary>
    private static string ItemTitle(JsonObject item, int index)
    {
        foreach (var key in TitleKeys)
        {
            if (item[key] is JsonObject wrapper && StatusOf(wrapper) == ValueStatus.Ok && wrapper["value"] is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0)
            {
                return text;
            }
        }

        if (item["letter"] is JsonValue letter && letter.TryGetValue<string>(out var drive) && drive.Length > 0)
        {
            var label = item["label"] is JsonValue l && l.TryGetValue<string>(out var name) ? name : string.Empty;
            return label.Length > 0 ? drive + " (" + label + ")" : drive;
        }

        return "#" + (index + 1).ToString(CultureInfo.CurrentCulture);
    }

    private static void AppendNode(StringBuilder sb, PartsNode node, int depth, StaticHardwareStrings? labels)
    {
        sb.Append('\n').Append('#', Math.Min(depth, 6)).Append(' ').Append(node.DisplayTitle).Append('\n');
        foreach (var row in Rows(node, labels))
        {
            sb.Append("- ").Append(row.Label).Append(": ").Append(row.Text);
            if (row.Status != ValueStatus.Ok)
            {
                sb.Append(UnitText.StatusAfter(StatusText(row.Status), row.Detail));
            }

            sb.Append('\n');
        }

        foreach (var child in node.Children)
        {
            AppendNode(sb, child, depth + 1, labels);
        }
    }

    private static string Number(string key, double n)
    {
        var c = CultureInfo.CurrentCulture;
        if (key.EndsWith("Bytes", StringComparison.Ordinal))
        {
            return Fmt.Bytes((long)n);
        }

        if (key.EndsWith("Mhz", StringComparison.Ordinal))
        {
            return PerfMetrics.Ghz(n);
        }

        if (key.EndsWith("MtPerSec", StringComparison.Ordinal))
        {
            return UnitText.With("core.unit.mts", n.ToString("0", c));
        }

        if (key.EndsWith("BitsPerSec", StringComparison.Ordinal))
        {
            return PerfMetrics.Speed((long)n);
        }

        if (key.EndsWith("Millivolts", StringComparison.Ordinal))
        {
            return UnitText.With("core.unit.v", (n / 1000).ToString("0.00", c));
        }

        if (key.EndsWith("Watts", StringComparison.Ordinal))
        {
            return UnitText.With("core.unit.w", n.ToString("0.#", c));
        }

        if (key.EndsWith("MilliwattHours", StringComparison.Ordinal))
        {
            return UnitText.With("core.unit.wh", (n / 1000).ToString("0.0", c));
        }

        if (key.EndsWith("Hz", StringComparison.Ordinal))
        {
            return UnitText.With("core.unit.hz", n.ToString("0.##", c));
        }

        if (key.EndsWith("Mm", StringComparison.Ordinal))
        {
            return UnitText.With("core.unit.mm", n.ToString("0", c));
        }

        if (key.EndsWith("Percent", StringComparison.Ordinal))
        {
            return UnitText.With("core.unit.percent", n.ToString("0.#", c));
        }

        if (key.EndsWith("BitsPerSample", StringComparison.Ordinal))
        {
            return UnitText.With("core.unit.bit", n.ToString("0", c));
        }

        if (key.EndsWith("UptimeSec", StringComparison.OrdinalIgnoreCase))
        {
            return Fmt.Uptime((long)n);
        }

        return n.ToString("0.##", c);
    }

    private static readonly HashSet<string> EnumKeys = new(StringComparer.Ordinal) { "type", "bus", "kind", "connection", "direction" };

    private static readonly HashSet<string> EnumValues = new(StringComparer.Ordinal)
    {
        "ddr3", "ddr4", "ddr5", "lpddr4", "lpddr5", "nvme", "sata", "usb", "raid", "scsi", "ethernet", "wifi", "virtual", "loopback",
        "hdmi", "displayPort", "dvi", "vga", "internal", "output", "input", "other", "unknown",
    };

    private static string EnumText(string value) => EnumValues.Contains(value) ? Strings.Get("gui.hw.v." + value) : value;

    /// <summary>The keys that have a label in the string table. Any other key is shown as its own name, spaced out.</summary>
    internal static readonly HashSet<string> LabelKeys = new(HardwareStrings.FieldKeys, StringComparer.Ordinal);

    /// <summary>"biosVersion" becomes "Bios Version". A field this version has no label for still shows up, readable.</summary>
    internal static string Humanize(string key)
    {
        if (key.Length == 0)
        {
            return key;
        }

        var sb = new StringBuilder(key.Length + 4);
        sb.Append(char.ToUpperInvariant(key[0]));
        for (var i = 1; i < key.Length; i++)
        {
            if (char.IsUpper(key[i]) && !char.IsUpper(key[i - 1]))
            {
                sb.Append(' ');
            }

            sb.Append(key[i]);
        }

        return sb.ToString();
    }
}
