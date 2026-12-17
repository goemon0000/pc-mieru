using System.Text.Json.Nodes;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Tests.Reporting;

/// <summary>
/// End to end, with the real models and the real JSON converters: every field a person can name carries a unique marker,
/// and no marker may come out of the Redactor, whichever way the output is made (the pcmi report JSON and Markdown, the MCP
/// get_report / get_system_summary / get_process paths that call the Redactor on the serialized tree directly).
/// The classification test says which fields exist; this one says the redacted text really has none of what was put in them.
/// </summary>
public class ReportRedactionMarkerTests
{
    private const string NetDescription = "ZZ-NETDESC-QQ Foobaro's Wi-Fi";
    private const string NetName = "ZZ-NETNAME-QQ Foobaro Ethernet";
    private const string Ssid = "ZZ-SSID-QQ";
    private const string VolumeLabel = "ZZ-LABEL-QQ Foobaro's backup";
    private const string AudioName = "ZZ-AUDIO-QQ Headphones (Foobaro's AirPods)";
    private const string AudioAdapter = "ZZ-ADAPTER-QQ";
    private const string UsbName = "ZZ-USB-QQ Foobaro's iPhone";
    private const string MonitorName = "ZZ-MONITOR-QQ";
    private const string LiveNic = "ZZ-LIVENIC-QQ Foobaro Wi-Fi";
    private const string CustomPlan = "ZZ-PLAN-QQ Foobaro's plan";
    private const string OwnerMarker = "ZZ-OWNER-NAME-QQ";

    // Machine identifiers (0.7.8): nobody names them, but each one tells this PC from another. The GUID, MAC and LUID are in the real form of the field
    // (so a content rule that looks for a shape sees what it would see on a real machine), the serials in a plain unique spelling.
    private const string BoardSerial = "ZZ-BOARDSN-Q1";
    private const string SystemSerial = "ZZ-SYSTEMSN-Q2";
    private const string ChassisSerial = "ZZ-CHASSISSN-Q3";
    private const string MemorySerial = "ZZ-MEMSN-Q4";
    private const string DiskSerial = "ZZ-DISKSN-Q5";
    private const string EdidSerial = "ZZ-EDIDSN-Q6";
    private const string Mac = "5a:b1:c2:d3:e4:f5";
    private const string LuidText = "luid_0x0badf00d_0x5eed1e55";
    private const string NicGuid = "7c9e6679-7425-40de-944b-e07fc1f90ae7";

    // A serial an OEM wrote into a field that is kept as a model number (0.7.9). These four are caught by their shape (letters and digits, one word, 8 or more
    // characters), and the serials above are caught by the echo check when they turn up in another field (MarkEchoes).
    private const string ShapedSku = "ZZ1SKU2QQ3";
    private const string ShapedVersion = "ZZ4VERS5QQ6";
    private const string ShapedFamily = "ZZ7FAMILY8QQ";
    private const string ShapedChassisVersion = "ZZ9CHASV1QQ2";

    private static readonly string[] MachineIdMarkers =
        [BoardSerial, SystemSerial, ChassisSerial, MemorySerial, DiskSerial, EdidSerial, Mac, LuidText, NicGuid, ShapedSku, ShapedVersion, ShapedFamily, ShapedChassisVersion];

    /// <summary>The distinctive pieces of the shaped ones, checked without regard to case (a hex id may come back upper-cased or cut in two).</summary>
    private static readonly string[] MachineIdParts =
        ["0badf00d", "5eed1e55", "7c9e6679", "e07fc1f90ae7", "b1:c2:d3", "b1-c2-d3", "b1c2d3"];

    private static readonly string[] DocumentMarkers =
        [NetDescription, NetName, Ssid, VolumeLabel, AudioName, AudioAdapter, UsbName, MonitorName, LiveNic, CustomPlan];

    private static SimpleRedactor Redactor(bool enabled = true) => new(new RedactionContext("alice", "ALICE-PC", @"C:\Users\alice"), enabled);

    private static Value<T> Ok<T>(T value) => Value.Ok(value, "test");

    private static async Task<(ReportBuilder Builder, ReportDocument Document)> BuildMarkedAsync()
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        var builder = new ReportBuilder(
            services.Get<ISnapshotSource>(),
            services.Observations,
            services.Get<IHardwareProvider>(),
            services.Get<IStorageHealthProvider>(),
            Redactor(),
            static () => new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc));
        var document = await builder.BuildAsync(new ReportOptions(0));
        return (builder, Mark(document));
    }

    /// <summary>Puts a marker into every user-nameable field of the real fake-built document (a fake's own values are overwritten).</summary>
    private static ReportDocument Mark(ReportDocument document)
    {
        var hardware = document.Hardware!;
        var network = hardware.Network.Data!.Select(n => n with
        {
            Name = Ok(NetName),
            Ssid = Ok(Ssid),
            Details = (n.Details ?? new NetworkDetails(Ok(""), Ok(true), Ok(1500), Ok(true), Ok("Wi-Fi 6"), Ok(1L), Ok(1L))) with { Description = Ok(NetDescription) },
        }).ToList();
        var storage = hardware.Storage.Data!.Select(s => s with
        {
            Volumes = s.Volumes.Select(v => v with { Label = VolumeLabel }).ToList(),
        }).ToList();
        var audio = hardware.Audio.Data!.Select(a => a with
        {
            Name = Ok(AudioName),
            Details = new AudioDetails(Ok("active"), Ok("Speakers"), Ok(AudioAdapter), Ok(2)),
        }).ToList();
        var usb = hardware.Usb.Data!.Select(u => u with { Name = Ok(UsbName) }).ToList();
        var displays = hardware.Displays.Data!.Select(d => d with
        {
            Details = new DisplayDetails(
                Ok("MONITOR\\FAKE1234"), Ok(0x1234), Ok(EdidSerial), Ok("1.4"), Ok(true), Ok(1), Ok(27.0),
                Ok("Digital"), Ok(8), Ok(MonitorName), Ok(48.0), Ok(165.0), Ok(false), Ok(false), Ok(0)),
        }).ToList();
        var os = hardware.Os.Data! with { PowerPlan = Ok(CustomPlan) };

        // machine identifiers: every field a serial, MAC or LUID lives in
        var board = hardware.Board.Data!;
        var boardDetails = board.Details ?? new BoardDetails(
            new SystemIdentity(Ok("Maker"), Ok("Product"), Ok("Family"), Ok("SKU"), Ok("1"), Ok("")),
            new ChassisIdentity(Ok("Desktop"), Ok("Maker"), Ok("1"), Ok("")),
            Ok("3.4"), Ok(16L), Ok("1.0"));
        board = board with
        {
            SerialNumber = Ok(BoardSerial),
            Details = boardDetails with
            {
                System = boardDetails.System with { SerialNumber = Ok(SystemSerial), SkuNumber = Ok(ShapedSku), Version = Ok(ShapedVersion), Family = Ok(ShapedFamily) },
                Chassis = boardDetails.Chassis with { SerialNumber = Ok(ChassisSerial), Version = Ok(ShapedChassisVersion) },
            },
        };
        var memory = hardware.Memory.Data! with { Modules = hardware.Memory.Data!.Modules.Select(m => m with { SerialNumber = Ok(MemorySerial) }).ToList() };
        storage = storage.Select(d => d with { SerialNumber = Ok(DiskSerial) }).ToList();
        network = network.Select(n => n with { MacAddress = Ok(Mac) }).ToList();
        var gpus = hardware.Gpus.Data!.Select(g => g with { Luid = Ok(LuidText) }).ToList();
        hardware = hardware with
        {
            Board = Ok(board),
            Memory = Ok(memory),
            Gpus = Ok<IReadOnlyList<GpuHardware>>(gpus),
        };
        hardware = hardware with
        {
            Network = Ok<IReadOnlyList<NetworkAdapter>>(network),
            Storage = Ok<IReadOnlyList<StorageDevice>>(storage),
            Audio = Ok<IReadOnlyList<AudioEndpoint>>(audio),
            Usb = Ok<IReadOnlyList<UsbDevice>>(usb),
            Displays = Ok<IReadOnlyList<DisplayDevice>>(displays),
            Os = Ok(os),
        };
        var system = document.Summary.System with
        {
            Nics = document.Summary.System.Nics.Select(n => n with { Id = NicGuid, Name = LiveNic }).ToList(),
            Gpus = document.Summary.System.Gpus.Select(g => g with { Id = LuidText }).ToList(),
        };

        // the GPU temperature finding carries the card's id in its own id, and the card's name when the driver gave none is its LUID text
        var finding = new Observation(
            "gpu.temperatureHigh:" + LuidText,
            ObservationSeverity.Warning,
            ObservationCertainty.Fact,
            "gpu.temperatureHigh",
            new Dictionary<string, string> { ["gpu"] = LuidText },
            [new Evidence("gpu.temperatureC", "90", "C")],
            []);
        var summary = document.Summary with { System = system, Observations = document.Summary.Observations.Append(finding).ToList() };
        return document with { Hardware = hardware, Summary = summary };
    }

    [Fact]
    public async Task The_markers_really_are_in_the_unredacted_document()
    {
        // Guards the test itself: a marker that never reaches the output proves nothing when it is absent from the redacted one.
        var (builder, document) = await BuildMarkedAsync();
        var json = builder.RenderJson(document, redact: false).ToJsonString();
        foreach (var marker in DocumentMarkers.Concat(MachineIdMarkers))
        {
            Assert.Contains(JsonEscape(marker), json, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task No_machine_identifier_survives_the_report_JSON()
    {
        var (builder, document) = await BuildMarkedAsync();
        var json = builder.RenderJson(document, redact: true).ToJsonString();
        AssertNoMarker(json, MachineIdMarkers);
        AssertNoPart(json, MachineIdParts);
    }

    [Fact]
    public async Task No_machine_identifier_survives_the_report_Markdown()
    {
        var (builder, document) = await BuildMarkedAsync();
        foreach (var language in new[] { Language.En, Language.Ja })
        {
            var markdown = builder.RenderMarkdown(document, language, redact: true);
            AssertNoMarker(markdown, MachineIdMarkers);
            AssertNoPart(markdown, MachineIdParts);
        }
    }

    [Fact]
    public async Task No_machine_identifier_survives_the_MCP_paths_that_call_the_redactor_on_the_tree()
    {
        var (_, document) = await BuildMarkedAsync();
        foreach (var node in new[] { PcMieruJson.ToNode(document)!, PcMieruJson.ToNode(document.Summary)!, PcMieruJson.ToNode(document.Hardware!)! })
        {
            var hidden = Redactor().RedactJson(node)!.ToJsonString();
            AssertNoMarker(hidden, MachineIdMarkers);
            AssertNoPart(hidden, MachineIdParts);
        }
    }

    /// <summary>The same, through the real MCP server: a server given the marked machine answers get_report, get_hardware and get_system_summary.</summary>
    [Fact]
    public async Task No_machine_identifier_survives_the_real_MCP_tools_get_report_get_hardware_and_get_system_summary()
    {
        var (_, document) = await BuildMarkedAsync();
        foreach (var (tool, arguments) in new[] { ("get_report", "{\"duration\":0}"), ("get_hardware", "{}"), ("get_system_summary", "{}") })
        {
            // one call per server: an observation (get_report) refuses to run beside another
            var result = await CallAsync(document, tool, arguments, redact: true);
            Assert.False((bool)result["isError"]!, tool + ": " + result.ToJsonString());
            var text = result.ToJsonString();
            Assert.True(text.Length > 200, tool + " is not an empty answer");
            AssertNoMarker(text, MachineIdMarkers);
            AssertNoPart(text, MachineIdParts);
        }

        // the markers do reach the tools when nothing is hidden: the test is not passing because the server never saw them
        Assert.Contains(BoardSerial, (await CallAsync(document, "get_hardware", "{}", redact: false)).ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(NicGuid, (await CallAsync(document, "get_system_summary", "{}", redact: false)).ToJsonString(), StringComparison.Ordinal);
    }

    // ---- a serial copied into a field that is kept as a model number (0.7.9) -------------------------------------------------------------------

    private static readonly string[] EchoedSerials = [BoardSerial, SystemSerial, ChassisSerial, MemorySerial, DiskSerial, EdidSerial];

    /// <summary>The marked machine, and each serial also written into a field that is kept (the board name, the BIOS version, a part number, a drive and a monitor model).</summary>
    private static async Task<(ReportBuilder Builder, ReportDocument Document)> BuildEchoedAsync()
    {
        var (builder, document) = await BuildMarkedAsync();
        var hardware = document.Hardware!;
        var board = hardware.Board.Data! with { Product = Ok("Board " + SystemSerial), BiosVersion = Ok("FW " + BoardSerial) };
        var memory = hardware.Memory.Data! with { Modules = hardware.Memory.Data!.Modules.Select(m => m with { PartNumber = Ok("PN-" + MemorySerial + "-A") }).ToList() };
        var storage = hardware.Storage.Data!.Select(s => s with { Model = Ok("Disk " + DiskSerial) }).ToList();
        var displays = hardware.Displays.Data!.Select(d => d with { Model = Ok("Mon " + EdidSerial) }).ToList();
        var chassis = board.Details!.Chassis with { Version = Ok("Rev " + ChassisSerial) };
        board = board with { Details = board.Details with { Chassis = chassis } };
        hardware = hardware with
        {
            Board = Ok(board),
            Memory = Ok(memory),
            Storage = Ok<IReadOnlyList<StorageDevice>>(storage),
            Displays = Ok<IReadOnlyList<DisplayDevice>>(displays),
        };
        return (builder, document with { Hardware = hardware });
    }

    [Fact]
    public async Task A_serial_copied_into_a_kept_field_survives_in_the_unredacted_document_and_in_no_redacted_output()
    {
        var (builder, document) = await BuildEchoedAsync();
        var plain = builder.RenderJson(document, redact: false).ToJsonString();
        foreach (var echo in new[] { "Board " + SystemSerial, "FW " + BoardSerial, "PN-" + MemorySerial + "-A", "Disk " + DiskSerial, "Mon " + EdidSerial, "Rev " + ChassisSerial })
        {
            Assert.Contains(JsonEscape(echo), plain, StringComparison.Ordinal); // guards the test: the copy is really in the document
        }

        var json = builder.RenderJson(document, redact: true).ToJsonString();
        AssertNoMarker(json, EchoedSerials);
        foreach (var language in new[] { Language.En, Language.Ja })
        {
            var markdown = builder.RenderMarkdown(document, language, redact: true);
            AssertNoMarker(markdown, EchoedSerials);
            Assert.Contains(SimpleRedactor.Placeholder, markdown, StringComparison.Ordinal); // the board name and the BIOS version are printed, and cleaned
        }

        // the part of the field that is not the serial stays
        Assert.Contains("Board " + JsonEscape(SimpleRedactor.Placeholder), json, StringComparison.Ordinal);
        Assert.Contains("Board " + SimpleRedactor.Placeholder, builder.RenderMarkdown(document, Language.En, redact: true), StringComparison.Ordinal);
        Assert.Contains("FW " + SimpleRedactor.Placeholder, builder.RenderMarkdown(document, Language.En, redact: true), StringComparison.Ordinal);

        // and nothing is hidden when the person asked for the raw report
        var raw = builder.RenderMarkdown(document, Language.En, redact: false);
        Assert.Contains("FW " + BoardSerial, raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_serial_copied_into_a_kept_field_does_not_survive_the_MCP_trees_or_the_real_MCP_tools()
    {
        var (_, document) = await BuildEchoedAsync();
        foreach (var node in new[] { PcMieruJson.ToNode(document)!, PcMieruJson.ToNode(document.Hardware!)! })
        {
            AssertNoMarker(Redactor().RedactJson(node)!.ToJsonString(), EchoedSerials);
        }

        foreach (var (tool, arguments) in new[] { ("get_report", "{\"duration\":0}"), ("get_hardware", "{}") })
        {
            var result = await CallAsync(document, tool, arguments, redact: true);
            Assert.False((bool)result["isError"]!, tool + ": " + result.ToJsonString());
            AssertNoMarker(result.ToJsonString(), EchoedSerials);
        }

        // not hidden with redaction off: the markers do reach the server
        Assert.Contains("FW " + BoardSerial, (await CallAsync(document, "get_hardware", "{}", redact: false)).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_serial_of_letters_only_that_is_the_whole_board_name_is_hidden_in_the_JSON_and_the_Markdown_and_only_then()
    {
        const string LettersOnly = "ZQKMXPWRTV";
        var (builder, marked) = await BuildMarkedAsync();
        var hardware = marked.Hardware!;
        var withSerial = hardware.Board.Data! with { SerialNumber = Ok(LettersOnly), Product = Ok("zqk-mxp-wrtv") };
        var document = marked with { Hardware = hardware with { Board = Ok(withSerial) } };

        Assert.Contains("zqk-mxp-wrtv", builder.RenderJson(document, redact: false).ToJsonString(), StringComparison.Ordinal); // the copy is really there
        Assert.Contains("zqk-mxp-wrtv", builder.RenderMarkdown(document, Language.En, redact: false), StringComparison.Ordinal);
        AssertNoMarker(builder.RenderJson(document, redact: true).ToJsonString(), ["zqk-mxp-wrtv", LettersOnly]);
        foreach (var language in new[] { Language.En, Language.Ja })
        {
            AssertNoMarker(builder.RenderMarkdown(document, language, redact: true), ["zqk-mxp-wrtv", LettersOnly]);
        }

        // a board name that only has the serial as a part of it is left (a letters-only word is no echo source)
        var partial = document with { Hardware = hardware with { Board = Ok(withSerial with { Product = Ok("Board " + LettersOnly) }) } };
        Assert.Contains("Board " + LettersOnly, builder.RenderMarkdown(partial, Language.En, redact: true), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_models_a_diagnosis_reads_stay_when_a_serial_is_hidden_from_the_model_fields()
    {
        var (builder, document) = await BuildMarkedAsync();
        var json = builder.RenderJson(document, redact: true).ToJsonString();
        var board = document.Hardware!.Board.Data!;
        var system = board.Details!.System;
        // the serial-shaped SKU written by BuildMarkedAsync is hidden; the product, BIOS version and part number of the model stay
        Assert.DoesNotContain(ShapedSku, json, StringComparison.Ordinal);
        Assert.Contains(JsonEscape(board.Product.Data!), json, StringComparison.Ordinal);
        Assert.Contains(JsonEscape(board.BiosVersion.Data!), json, StringComparison.Ordinal);
        Assert.Contains(JsonEscape(document.Hardware.Memory.Data!.Modules[0].PartNumber.Data!), json, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(system.Manufacturer.Data));
        Assert.Contains(JsonEscape(system.Manufacturer.Data!), json, StringComparison.Ordinal);

        // and the SKU of a model (a name, not a serial) stays in the JSON (the Markdown does not print the SKU)
        const string ModelSku = "Z840 Workstation";
        var named = document.Hardware.Board.Data! with { Details = board.Details with { System = system with { SkuNumber = Ok(ModelSku) } } };
        var withSku = document with { Hardware = document.Hardware with { Board = Ok(named) } };
        Assert.Contains(ModelSku, builder.RenderJson(withSku, redact: true).ToJsonString(), StringComparison.Ordinal);
    }

    private static async Task<JsonNode> CallAsync(ReportDocument document, string tool, string arguments, bool redact)
    {
        using var services = McpRun.Services(redact);
        var messages = await McpRun.RunAsync(
            new MarkedInsights(services.Insights, document),
            services.Redactor,
            McpRun.InitializeWith("2025-06-18"),
            McpRun.Initialized,
            McpRun.Call("c", tool, arguments));
        return McpRun.Reply(messages, "c")["result"]!;
    }

    [Fact]
    public void A_LUID_in_free_text_is_masked_wherever_it_sits_and_a_word_that_only_starts_like_one_is_not()
    {
        var redactor = Redactor();
        Assert.DoesNotContain("0badf00d", redactor.RedactText("gpu.temperatureHigh:" + LuidText), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0badf00d", redactor.RedactText("The GPU " + LuidText.ToUpperInvariant() + " is hot"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("5eed1e55", redactor.RedactText("[" + LuidText + "]"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("luid_0xzz_0x12", redactor.RedactText("luid_0xzz_0x12"));
        Assert.Equal("xluid_0x0badf00d_0x5eed1e55x", redactor.RedactText("xluid_0x0badf00d_0x5eed1e55x"));
    }

    [Fact]
    public void A_GUID_a_diagnosis_needs_is_not_hidden_by_its_shape_because_a_run_id_and_a_partition_type_are_GUIDs_too()
    {
        // This is why the Redactor has no content rule for GUIDs: the runId of a check run (the key get_check_history takes back), the type
        // of a partition and a device class are all GUID-shaped and all are what a reader needs. The NIC id is hidden by its place instead.
        const string runId = "0f8fad5b-d9cb-469f-a165-70867728950e";
        const string basicData = "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7";
        const string classGuid = "4d36e972-e325-11ce-bfc1-08002be10318";
        var node = new JsonObject
        {
            ["runId"] = runId,
            ["details"] = new JsonObject { ["partitions"] = new JsonArray(new JsonObject { ["type"] = basicData }) },
            ["classGuid"] = classGuid,
        };
        var kept = Redactor().RedactJson(node)!.ToJsonString();
        Assert.Contains(runId, kept, StringComparison.Ordinal);
        Assert.Contains(basicData, kept, StringComparison.Ordinal);
        Assert.Contains(classGuid, kept, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_diagnosis_reads_stays_when_the_machine_identifiers_are_hidden()
    {
        var (builder, document) = await BuildMarkedAsync();
        var json = builder.RenderJson(document, redact: true).ToJsonString();
        var hardware = document.Hardware!;
        var kept = new List<string?>
        {
            hardware.Cpu.Data!.Name.Data,
            hardware.Cpu.Data.Vendor.Data,
            hardware.Gpus.Data![0].Name.Data,
            hardware.Gpus.Data[0].Vendor.Data,
            hardware.Gpus.Data[0].DriverVersion.Data,
            hardware.Gpus.Data[0].PciId.Data,
            hardware.Board.Data!.Manufacturer.Data,
            hardware.Board.Data.Product.Data,
            hardware.Board.Data.BiosVendor.Data,
            hardware.Board.Data.BiosVersion.Data,
            hardware.Board.Data.BiosDate.Data,
            hardware.Storage.Data![0].Model.Data,
            hardware.Storage.Data[0].Firmware.Data,
            hardware.Memory.Data!.Modules[0].Manufacturer.Data,
            hardware.Memory.Data.Modules[0].PartNumber.Data,
            hardware.Network.Data![0].DriverVersion.Data,
            hardware.Usb.Data![0].VendorId.Data,
            hardware.Usb.Data[0].ProductId.Data,
            hardware.Usb.Data[0].Manufacturer.Data,
            hardware.Displays.Data![0].Manufacturer.Data,
            hardware.Displays.Data[0].Model.Data,
            hardware.Os.Data!.Version.Data,
            hardware.Os.Data.Build.Data,
            document.Summary.System.Gpus[0].Name,
            document.Summary.TopProcesses[0].Name,
        };
        foreach (var value in kept)
        {
            Assert.False(string.IsNullOrEmpty(value), "the fake machine has a value to look for");
            Assert.Contains(JsonEscape(value!), json, StringComparison.Ordinal);
        }

        // the finding stays too: its kind is in the id, only the card's id inside it is masked
        Assert.Contains("gpu.temperatureHigh", json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_process_image_name_the_version_resources_and_the_signer_stay_readable()
    {
        var process = Synth.Process(10, "ZZ-IMAGE-QQ.exe");
        var details = new ProcessDetails(
            process.Key, Ok(@"C:\Program Files\Maker\ZZ-IMAGE-QQ.exe"), Ok("ZZ-IMAGE-QQ.exe"), Ok(@"NT AUTHORITY\SYSTEM"),
            Ok("ZZ-PRODUCT-QQ"), Ok("ZZ-DESCRIPTION-QQ"), Ok("ZZ-COMPANY-QQ"), Ok("x64"), Ok(false),
            Ok(new SignatureInfo(SignatureState.SignedEmbedded, "ZZ-SIGNER-QQ Ltd.")), [], null);
        var json = Redactor().RedactJson(PcMieruJson.ToNode(new ProcessDetail(process, details))!)!.ToJsonString();
        foreach (var text in new[] { "ZZ-IMAGE-QQ.exe", "ZZ-PRODUCT-QQ", "ZZ-DESCRIPTION-QQ", "ZZ-COMPANY-QQ", "ZZ-SIGNER-QQ Ltd." })
        {
            Assert.Contains(text, json, StringComparison.Ordinal);
        }
    }

    /// <summary>The fake machine, except that its report, hardware and summary are the marked ones.</summary>
    private sealed class MarkedInsights(IReadOnlyInsights inner, ReportDocument document) : DelegatingInsights(inner)
    {
        public override Task<ReportDocument> GetReportAsync(ReportOptions options, CancellationToken ct = default) => Task.FromResult(document);

        public override Task<HardwareInfo> GetHardwareAsync(HardwareCategory category, CancellationToken ct = default) => Task.FromResult(document.Hardware!);

        public override Task<SystemSummary> GetSystemSummaryAsync(CancellationToken ct = default) => Task.FromResult(document.Summary);
    }

    [Fact]
    public async Task No_marker_survives_the_report_JSON()
    {
        var (builder, document) = await BuildMarkedAsync();
        AssertNoMarker(builder.RenderJson(document, redact: true).ToJsonString(), DocumentMarkers);
    }

    [Fact]
    public async Task No_marker_survives_the_report_Markdown()
    {
        var (builder, document) = await BuildMarkedAsync();
        foreach (var language in new[] { Language.En, Language.Ja })
        {
            AssertNoMarker(builder.RenderMarkdown(document, language, redact: true), DocumentMarkers);
        }

        // and the markers the Markdown prints at all are really printed when nothing is hidden (the live NIC name and the power plan)
        var shown = builder.RenderMarkdown(document, Language.En, redact: false);
        Assert.Contains(LiveNic, shown, StringComparison.Ordinal);
        Assert.Contains(CustomPlan, shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_marker_survives_the_MCP_get_report_path_that_has_no_builder_step()
    {
        var (_, document) = await BuildMarkedAsync();
        var node = PcMieruJson.ToNode(document)!;
        AssertNoMarker(Redactor().RedactJson(node)!.ToJsonString(), DocumentMarkers);
    }

    [Fact]
    public async Task No_marker_survives_the_MCP_get_system_summary_path()
    {
        var (_, document) = await BuildMarkedAsync();
        var node = PcMieruJson.ToNode(document.Summary)!;
        AssertNoMarker(Redactor().RedactJson(node)!.ToJsonString(), [LiveNic]);
    }

    [Fact]
    public async Task No_marker_survives_the_MCP_get_hardware_path()
    {
        var (_, document) = await BuildMarkedAsync();
        var node = PcMieruJson.ToNode(document.Hardware!)!;
        AssertNoMarker(Redactor().RedactJson(node)!.ToJsonString(), DocumentMarkers.Where(m => m != LiveNic).ToArray());
    }

    [Fact]
    public void A_process_owner_and_folder_a_person_named_do_not_survive_but_the_system_ones_do()
    {
        var process = Synth.Process(10, "tool.exe");
        var details = new ProcessDetails(
            process.Key,
            Ok(@"D:\ZZ-FOLDER-QQ tools\" + OwnerMarker + ".exe"),
            Ok(@"D:\ZZ-FOLDER-QQ tools\x.exe --token ZZ-CMD-QQ"),
            Ok(@"OTHERPC\" + OwnerMarker),
            Ok("Product"), Ok("Description"), Ok("Company"), Ok("x64"), Ok(false),
            Value.NotCollected<SignatureInfo>("test"),
            ["Spooler"],
            null);
        var hidden = Redactor().RedactJson(PcMieruJson.ToNode(new ProcessDetail(process, details))!)!.ToJsonString();
        AssertNoMarker(hidden, [OwnerMarker, "ZZ-FOLDER-QQ", "ZZ-CMD-QQ"]);

        // what a diagnosis needs stays: a service account and an image under Windows are not hidden
        var system = details with
        {
            Path = Ok(@"C:\Windows\System32\svchost.exe"),
            CommandLine = Ok("svchost.exe -k netsvcs"),
            Owner = Ok(@"NT AUTHORITY\SYSTEM"),
        };
        var kept = Redactor().RedactJson(PcMieruJson.ToNode(new ProcessDetail(process, system))!)!.ToJsonString();
        Assert.Contains(JsonEscape(@"C:\Windows\System32\svchost.exe"), kept, StringComparison.Ordinal);
        Assert.Contains(JsonEscape(@"NT AUTHORITY\SYSTEM"), kept, StringComparison.Ordinal);
        Assert.Contains("Spooler", kept, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\Windows\..\Users\bob\x.exe")]
    [InlineData(@"C:\Windows\System32\drivers\..\..\..\Users\bob\x.exe")]
    [InlineData(@"C:\Users\alice\AppData\..\Desktop\Foobaro\x.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\..\Foobaro\x.exe")]
    [InlineData(@"C:\Windows\System32\..")]
    [InlineData(@"C:\Program Files\App/../../Users/bob/x.exe")]
    public void A_path_that_climbs_out_of_a_stock_folder_with_dot_dot_is_not_stock(string path)
    {
        var hidden = RedactedWithPath(path);
        Assert.DoesNotContain(JsonEscape(path), hidden, StringComparison.Ordinal);
        Assert.Contains("\"path\":{\"value\":\"" + JsonEscape(SimpleRedactor.Placeholder), hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("Foobaro", hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("bob", hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("Desktop", hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("drivers", hidden, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\svchost.exe")]
    [InlineData(@"C:\Program Files\nodejs\node.exe")]
    [InlineData(@"C:\Program Files (x86)\Some App\app.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\MsMpEng.exe")]
    [InlineData(@"%USERPROFILE%\AppData\Local\Programs\App\app.exe")]
    [InlineData(@"C:\Program Files\My..App\app.exe")]
    public void A_normal_stock_path_stays_readable(string path) =>
        Assert.Contains(JsonEscape(path), RedactedWithPath(path), StringComparison.Ordinal);

    private static string RedactedWithPath(string path)
    {
        var process = Synth.Process(10, "x.exe");
        var details = new ProcessDetails(
            process.Key, Ok(path), Ok("x.exe"), Ok(@"NT AUTHORITY\SYSTEM"), Ok("Product"), Ok("Description"), Ok("Company"), Ok("x64"), Ok(false),
            Value.NotCollected<SignatureInfo>("test"), [], null);
        return Redactor().RedactJson(PcMieruJson.ToNode(new ProcessDetail(process, details))!)!.ToJsonString();
    }

    [Fact]
    public async Task The_four_stock_power_plans_and_the_model_names_stay_readable()
    {
        var (builder, document) = await BuildMarkedAsync();
        foreach (var plan in new[] { "Balanced", "High performance", "Power saver", "Ultimate Performance", "高パフォーマンス" })
        {
            var stock = document with { Hardware = document.Hardware! with { Os = Ok(document.Hardware.Os.Data! with { PowerPlan = Ok(plan) }) } };
            Assert.Contains(JsonEscape(plan), builder.RenderJson(stock, redact: true).ToJsonString(), StringComparison.Ordinal);
            Assert.Contains(plan, builder.RenderMarkdown(stock, Language.En, redact: true), StringComparison.Ordinal);
        }

        // hiding does not turn the report into placeholders: the models and vendors a diagnosis reads are still there
        var json = builder.RenderJson(document, redact: true).ToJsonString();
        Assert.Contains(JsonEscape(document.Hardware!.Cpu.Data!.Name.Data!), json, StringComparison.Ordinal);
        Assert.Contains(JsonEscape(document.Hardware.Gpus.Data![0].Name.Data!), json, StringComparison.Ordinal);
        Assert.Contains(JsonEscape(document.Hardware.Storage.Data![0].Model.Data!), json, StringComparison.Ordinal);
        Assert.Contains(JsonEscape(document.Hardware.Usb.Data![0].Manufacturer.Data!), json, StringComparison.Ordinal);
    }

    private static string JsonEscape(string text) => JsonValue.Create(text)!.ToJsonString().Trim('"');

    private static void AssertNoPart(string output, string[] parts)
    {
        foreach (var part in parts)
        {
            Assert.DoesNotContain(part, output, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void AssertNoMarker(string output, string[] markers)
    {
        foreach (var marker in markers)
        {
            // the marker is checked in its plain and its JSON-escaped spelling, and by the part that is unique to it
            var unique = marker.Split(' ')[0];
            Assert.DoesNotContain(unique, output, StringComparison.Ordinal);
            Assert.DoesNotContain(marker, output, StringComparison.Ordinal);
            Assert.DoesNotContain(JsonEscape(marker), output, StringComparison.Ordinal);
        }
    }
}
