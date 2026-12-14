using System.Text.Json.Nodes;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Tests.Reporting;

/// <summary>
/// Every string a report model can write is classified here, once, with a reason (docs/REDACTION.md has the same table in prose).
/// A new string field that nobody classified fails the first test; a classification that says "hidden" while the redactor does
/// not hide it, or "not hidden" while the redactor does, fails the others. So a new field is a deliberate decision, not an accident.
/// </summary>
public class ReportRedactionClassificationTests
{
    private enum Fate
    {
        /// <summary>A person can name it: the value is always replaced (BlankedPaths or a blanked key).</summary>
        Hidden,

        /// <summary>Usually made by Windows or an installer, but a person can also make it: kept only when it has a known shape.</summary>
        KeptWhenKnown,

        /// <summary>Fixed by the hardware, the firmware, Windows or the software's author: kept (the content pass still cleans it).</summary>
        Kept,
    }

    private sealed record Entry(Fate Fate, string Reason, string? KnownSample = null);

    private const string Marker = "ZZ-OWNER-NAME-QQ";

    private static readonly SimpleRedactor Redactor = new(new RedactionContext("zzuser", "ZZHOST-PC", @"C:\Users\zzuser"), enabled: true);

    private static readonly Dictionary<string, Entry> Table = BuildTable();

    private static Dictionary<string, Entry> BuildTable()
    {
        var table = new Dictionary<string, Entry>(StringComparer.Ordinal);

        void Add(Fate fate, string reason, string? sample, string prefix, params string[] tails)
        {
            foreach (var tail in tails)
            {
                table.Add(prefix.Length == 0 ? tail : prefix + "." + tail, new Entry(fate, reason, sample));
            }
        }

        void Hidden(string reason, params string[] paths) => Add(Fate.Hidden, reason, null, string.Empty, paths);
        void Kept(string reason, string prefix, params string[] tails) => Add(Fate.Kept, reason, null, prefix, tails);

        // ---- hidden: a person names it --------------------------------------------------------------------------------
        Hidden("The connection name (\"Tatsuki's Wi-Fi\"): Windows lets the owner rename it, and the adapter's own description is not what this holds.",
            "hardware.network[].details.description");
        Hidden("network[].name is the setupapi device name (the adapter's model name); the live nics[].name is the InterfaceAlias a person renames. Both are hidden (the setupapi name is the adapter model and is conservative, the alias is the part a person renames).",
            "hardware.network[].name", "summary.system.nics[].name", "system.nics[].name");
        Hidden("The Wi-Fi network name, MAC address and addresses identify a person's network and device.",
            "hardware.network[].ssid", "hardware.network[].macAddress", "hardware.network[].ipAddresses[]", "hardware.network[].dnsServers[]");
        Hidden("A drive label a person typed.", "hardware.storage[].volumes[].label");
        Hidden("The endpoint name Windows builds from a Bluetooth or USB device name, and the audio adapter name.",
            "hardware.audio[].name", "hardware.audio[].details.adapter");
        Hidden("A USB product string (an iPhone is \"Tatsuki's iPhone\"), and the name of the device a USB device hangs from: parentId is that parent's name "
            + "(FriendlyName, else DeviceDesc, else BusReportedName, else \"USB device\"), plus its VID/PID when it has them or \"on <controller name>\" when it has not; it is not an instance id.",
            "hardware.usb[].name", "hardware.usb[].parentId");
        Hidden("The monitor's EDID name descriptor (0xFC). It is the same value as displays[].model, which stays, so hiding it is meaningless as protection but harmless (kept hidden: it was hidden in 0.7.6).",
            "hardware.displays[].details.monitorName");
        Hidden("A serial number belongs to one unit.",
            "hardware.board.serialNumber", "hardware.board.details.chassis.serialNumber", "hardware.board.details.system.serialNumber",
            "hardware.displays[].details.serialNumber", "hardware.memory.modules[].serialNumber", "hardware.storage[].serialNumber");
        Hidden("The command line carries paths, user names and secrets.", "details.commandLine");

        // ---- hidden: tells one machine from another (0.7.8) -----------------------------------------------------------
        Hidden("A GPU's LUID (luid_0x..._0x...) is the adapter's id for this boot and the live summary's GPU id is that same text: no name, but it identifies one machine's card.",
            "hardware.gpus[].luid", "summary.system.gpus[].id", "system.gpus[].id");
        Hidden("A network card's id is its NetCfgInstanceId GUID: made once for that card in that Windows install, it names no person but tells one machine from another.",
            "summary.system.nics[].id", "system.nics[].id");

        // ---- kept only when it has a known shape ----------------------------------------------------------------------
        table.Add("hardware.os.powerPlan", new Entry(Fate.KeptWhenKnown,
            "The four plans Windows ships keep their names; a custom plan is named by its owner or an OEM tool.", "High performance"));
        table.Add("details.owner", new Entry(Fate.KeptWhenKnown,
            "SYSTEM, service and session accounts and the user already hidden stay; another person's account name does not.", @"NT AUTHORITY\SYSTEM"));
        table.Add("details.path", new Entry(Fate.KeptWhenKnown,
            "Under Windows, Program Files or AppData the folders are made by Windows or an installer; elsewhere a person named the folder.",
            @"C:\Windows\System32\svchost.exe"));

        // ---- kept: fixed by hardware / firmware / Windows -------------------------------------------------------------
        const string Smbios = "SMBIOS / BIOS strings written by the maker of the board; they are the diagnostic.";
        Kept(Smbios, "hardware.board", "manufacturer", "product", "revision", "biosVendor", "biosVersion", "biosDate", "tpmVersion",
            "details.biosRelease", "details.smbiosVersion", "details.chassis.manufacturer", "details.chassis.type", "details.chassis.version",
            "details.system.family", "details.system.manufacturer", "details.system.product", "details.system.skuNumber", "details.system.version");
        Kept("The CPU's own model, vendor and socket from CPUID and SMBIOS.", "hardware.cpu",
            "name", "vendor", "socket", "instructionSets[]", "details.caches[].type");
        Kept("The monitor maker's EDID: manufacturer, model, PnP id, resolutions (the OSD name is separate and hidden).", "hardware.displays[]",
            "manufacturer", "model", "gpuName", "currentResolution", "preferredResolution", "details.edidVersion", "details.inputType", "details.pnpId");
        Kept("The graphics card's model, vendor, driver, PCI ids: what a diagnosis needs.", "hardware.gpus[]",
            "name", "vendor", "driverVersion", "driverDate", "pciId", "vbios",
            "details.driverProvider", "details.kind", "details.pciLocation", "details.subsystemId");
        Kept("Memory module and slot facts from SMBIOS (the serial number is hidden).", "hardware.memory",
            "details.eccType", "details.location", "modules[].slot", "modules[].formFactor", "modules[].manufacturer", "modules[].partNumber",
            "modules[].details.bankLocator", "modules[].details.memoryTechnology");
        Kept("Driver version, Wi-Fi band and standard come from the adapter, not from its owner.", "hardware.network[]",
            "driverVersion", "wifiBand", "details.wifiStandard");
        Kept("Windows's own edition, version, build, architecture, locale and boot time.", "hardware.os",
            "name", "version", "build", "architecture", "details.edition", "details.displayVersion", "details.locale", "details.bootTimeUtc");
        Kept("The drive's model, firmware, driver and partition facts; a file system and a drive letter are Windows's.", "hardware.storage[]",
            "model", "firmware", "partitionStyle", "details.driverVersion", "details.mediaType", "details.partitions[].style",
            "details.partitions[].type", "volumes[].fileSystem", "volumes[].letter");
        Kept("USB ids and class come from the device and its driver (the parent's name is hidden with parentId).",
            "hardware.usb[]", "vendorId", "productId", "manufacturer", "details.class", "details.location", "details.service");
        Kept("The endpoint's state and form factor are Windows enums as text.", "hardware.audio[]", "details.formFactor", "details.state");
        Kept("Battery chemistry and status come from the battery.", "hardware.battery", "details.chemistry", "details.status");
        Kept("Schema versions are constants.", string.Empty, "schemaVersion", "hardware.schemaVersion", "summary.schemaVersion", "storage.schemaVersion");
        Kept("A drive's model and SMART attribute names are the maker's.", "storage.drives[]",
            "model", "health.attributes[].name", "health.nvme.criticalWarningFlags[]");

        // ---- kept: the live summary (also the MCP get_system_summary root) --------------------------------------------
        foreach (var root in new[] { "summary.", string.Empty })
        {
            const string Live = "Live counters: drive number and model and letters, GPU model, engine type, battery state (the GPU and NIC ids are hidden above).";
            Kept(Live, root.TrimEnd('.'), "system.disks[].id", "system.disks[].name", "system.gpus[].name",
                "system.gpus[].engines[].type", "system.power.batteryState");
            Kept("A finding is a key plus arguments built from drive models and process names; the metric, unit and value are measured numbers.",
                root.TrimEnd('.'), "observations[].id", "observations[].messageKey", "observations[].args.*",
                "observations[].evidence[].metric", "observations[].evidence[].unit", "observations[].evidence[].value");
            Kept("A process's image name is what a diagnosis is about; the command line, path and owner are handled separately.",
                root.TrimEnd('.'), "topProcesses[].name");
        }

        // ---- kept: processes ------------------------------------------------------------------------------------------
        Kept("A process's image name is what a diagnosis is about.", string.Empty, "processes[].name", "process.name");
        Kept("Version-resource text the software's author wrote (company, product, description), the signer's certificate subject, the catalog's own text.",
            "details", "architecture", "company", "product", "description", "signature.signer", "known.id", "known.descriptionEn", "known.descriptionJa");
        Kept("Service short names an installer chose (a svchost's hosted services are the diagnostic).", "details", "serviceNames[]");

        return table;
    }

    /// <summary>The roots whose JSON the Redactor sees. The other roots are checked below as sub-trees of these.</summary>
    private static SortedSet<string> MainPaths() =>
        ReportFieldWalker.StringPaths(typeof(ReportDocument), typeof(ProcessList), typeof(ProcessDetail), typeof(SystemSummary));

    [Fact]
    public void Every_string_field_of_the_report_models_is_classified()
    {
        var found = MainPaths();
        var unclassified = found.Except(Table.Keys).ToList();
        Assert.True(unclassified.Count == 0,
            "These string fields have no classification. Decide whether a person can name them (hide: add to SimpleRedactor.BlankedPaths or "
            + "KeptWhenKnown), then add them to the table and to docs/REDACTION.md: " + string.Join(", ", unclassified));
        var stale = Table.Keys.Except(found).ToList();
        Assert.True(stale.Count == 0, "These classified fields no longer exist in the models: " + string.Join(", ", stale));
    }

    private sealed record UntypedObject(string Label, object? Extra);

    private sealed record UntypedNode(string Label, JsonNode? Extra);

    private sealed record UntypedElement(string Label, System.Text.Json.JsonElement? Extra);

    private sealed record UntypedList(string Label, IReadOnlyList<object> Extras);

    private sealed record UntypedEnumerable(string Label, System.Collections.IEnumerable Extras);

    private sealed record UntypedIList(string Label, System.Collections.IList Extras);

    private sealed record UntypedICollection(string Label, System.Collections.ICollection Extras);

    private sealed record UntypedIDictionary(string Label, System.Collections.IDictionary Extras);

    private sealed record UntypedHashtable(string Label, System.Collections.Hashtable Extras);

    private sealed record Payload(string Text);

    private sealed class PayloadConverter : System.Text.Json.Serialization.JsonConverter<Payload>
    {
        public override Payload? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => null;

        public override void Write(System.Text.Json.Utf8JsonWriter writer, Payload value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
    }

    private sealed record ConvertedObjectProperty(string Label, [property: System.Text.Json.Serialization.JsonConverter(typeof(PayloadConverter))] Payload Extra);

    [System.Text.Json.Serialization.JsonConverter(typeof(PayloadConverter))]
    private sealed record ConvertedObjectType(string Text);

    private sealed record HoldsConvertedObjectType(string Label, ConvertedObjectType Extra);

    private enum Shade { Light, Dark }

    private sealed record ConvertedValueProperty(string Label,
        [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] Shade Extra);

    private sealed record HoldsGuid(Guid Device, Guid? Partner, string Label);

    [Theory]
    [InlineData(typeof(UntypedObject))]
    [InlineData(typeof(UntypedNode))]
    [InlineData(typeof(UntypedElement))]
    [InlineData(typeof(UntypedList))]
    [InlineData(typeof(UntypedEnumerable))]
    [InlineData(typeof(UntypedIList))]
    [InlineData(typeof(UntypedICollection))]
    [InlineData(typeof(UntypedIDictionary))]
    [InlineData(typeof(UntypedHashtable))]
    [InlineData(typeof(ConvertedObjectProperty))]
    [InlineData(typeof(HoldsConvertedObjectType))]
    public void A_field_of_an_untyped_kind_fails_the_walk_instead_of_being_skipped(Type model)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => ReportFieldWalker.StringPaths(model));
        Assert.Contains("extra", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_converter_on_a_value_type_is_not_untyped_because_a_number_or_a_token_is_not_free_text()
    {
        Assert.Equal(new[] { "label" }, ReportFieldWalker.StringPaths(typeof(ConvertedValueProperty)).ToArray());
    }

    [Fact]
    public void A_Guid_field_is_listed_like_a_string_because_it_is_written_as_one_and_is_the_shape_of_an_id()
    {
        Assert.Equal(new[] { "device", "label", "partner" }, ReportFieldWalker.StringPaths(typeof(HoldsGuid)).ToArray());
    }

    [Fact]
    public void The_other_serialized_roots_are_sub_trees_of_the_classified_ones()
    {
        // get_hardware_details, the Snapshot, the diagnose result and the storage health report are parts of the report document;
        // the Redactor matches the end of a path, so they must land on classified fields and on the same fate.
        var roots = ReportFieldWalker.StringPaths(typeof(HardwareInfo), typeof(StorageHealthReport), typeof(Snapshot), typeof(DiagnoseResult));
        foreach (var path in roots)
        {
            var matches = Table.Where(pair => pair.Key == path || pair.Key.EndsWith("." + path, StringComparison.Ordinal)).ToList();
            Assert.True(matches.Count > 0, $"'{path}' (a sub-tree root) is not covered by the classification");
            Assert.Single(matches.Select(m => m.Value.Fate).Distinct());
            AssertFate(path, matches[0].Value);
        }
    }

    [Fact]
    public void Hidden_fields_are_replaced_in_every_spelling_the_JSON_can_take()
    {
        var hidden = Table.Where(pair => pair.Value.Fate == Fate.Hidden).ToList();
        Assert.NotEmpty(hidden);
        foreach (var (path, entry) in hidden)
        {
            AssertFate(path, entry);
        }
    }

    [Fact]
    public void Fields_kept_when_known_keep_a_known_value_and_lose_any_other()
    {
        var kept = Table.Where(pair => pair.Value.Fate == Fate.KeptWhenKnown).ToList();
        Assert.Equal(3, kept.Count);
        foreach (var (path, entry) in kept)
        {
            AssertFate(path, entry);
        }
    }

    [Fact]
    public void Fields_classified_as_kept_are_really_not_hidden()
    {
        foreach (var (path, entry) in Table.Where(pair => pair.Value.Fate == Fate.Kept))
        {
            AssertFate(path, entry);
        }
    }

    private static void AssertFate(string path, Entry entry)
    {
        foreach (var wrapped in new[] { false, true })
        {
            switch (entry.Fate)
            {
                case Fate.Hidden:
                    Assert.DoesNotContain(Marker, Run(path, Marker, wrapped), StringComparison.Ordinal);
                    Assert.Contains(JsonEscape(SimpleRedactor.Placeholder), Run(path, Marker, wrapped), StringComparison.Ordinal);
                    break;
                case Fate.KeptWhenKnown:
                    Assert.DoesNotContain(Marker, Run(path, Marker, wrapped), StringComparison.Ordinal);
                    Assert.Contains(JsonEscape(SimpleRedactor.Placeholder), Run(path, Marker, wrapped), StringComparison.Ordinal);
                    Assert.Contains(JsonEscape(entry.KnownSample!), Run(path, entry.KnownSample!, wrapped), StringComparison.Ordinal);
                    break;
                default:
                    Assert.Contains(Marker, Run(path, Marker, wrapped), StringComparison.Ordinal);
                    break;
            }
        }
    }

    private static string JsonEscape(string text) => JsonValue.Create(text)!.ToJsonString().Trim('"');

    /// <summary>Builds the smallest JSON that has <paramref name="text"/> at <paramref name="path"/>, redacts it and returns it as text.</summary>
    private static string Run(string path, string text, bool wrapped)
    {
        var node = Build(path.Split('.'), 0, text, wrapped);
        return Redactor.RedactJson(node)!.ToJsonString();
    }

    private static JsonNode Build(string[] segments, int index, string text, bool wrapped)
    {
        var segment = segments[index];
        var isList = segment.EndsWith("[]", StringComparison.Ordinal);
        var name = isList ? segment[..^2] : segment;
        var last = index == segments.Length - 1;
        JsonNode child = last
            ? JsonValue.Create(text)!
            : Build(segments, index + 1, text, wrapped);
        JsonNode value;
        if (name == "*")
        {
            // a dictionary value: the key is data, the value is the field
            return new JsonObject { ["k"] = Wrap(child, wrapped && last) };
        }

        if (isList)
        {
            var array = new JsonArray(child);
            value = wrapped ? Wrap(array, true) : array;
        }
        else
        {
            value = Wrap(child, wrapped && last);
        }

        return new JsonObject { [name] = value };
    }

    private static JsonNode Wrap(JsonNode inner, bool wrap) =>
        wrap && inner is not JsonObject
            ? new JsonObject { ["value"] = inner, ["status"] = "ok", ["source"] = "test" }
            : inner;
}
