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
    private const string NetDescription = "ZZ-NETDESC-QQ Tatsuki's Wi-Fi";
    private const string NetName = "ZZ-NETNAME-QQ Tatsuki Ethernet";
    private const string Ssid = "ZZ-SSID-QQ";
    private const string VolumeLabel = "ZZ-LABEL-QQ Tatsuki's backup";
    private const string AudioName = "ZZ-AUDIO-QQ Headphones (Tatsuki's AirPods)";
    private const string AudioAdapter = "ZZ-ADAPTER-QQ";
    private const string UsbName = "ZZ-USB-QQ Tatsuki's iPhone";
    private const string MonitorName = "ZZ-MONITOR-QQ";
    private const string LiveNic = "ZZ-LIVENIC-QQ Tatsuki Wi-Fi";
    private const string CustomPlan = "ZZ-PLAN-QQ Tatsuki's plan";
    private const string OwnerMarker = "ZZ-OWNER-NAME-QQ";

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
                Ok("MONITOR\\FAKE1234"), Ok(0x1234), Ok("FAKE-DISPLAY-SERIAL"), Ok("1.4"), Ok(true), Ok(1), Ok(27.0),
                Ok("Digital"), Ok(8), Ok(MonitorName), Ok(48.0), Ok(165.0), Ok(false), Ok(false), Ok(0)),
        }).ToList();
        var os = hardware.Os.Data! with { PowerPlan = Ok(CustomPlan) };
        hardware = hardware with
        {
            Network = Ok<IReadOnlyList<NetworkAdapter>>(network),
            Storage = Ok<IReadOnlyList<StorageDevice>>(storage),
            Audio = Ok<IReadOnlyList<AudioEndpoint>>(audio),
            Usb = Ok<IReadOnlyList<UsbDevice>>(usb),
            Displays = Ok<IReadOnlyList<DisplayDevice>>(displays),
            Os = Ok(os),
        };
        var system = document.Summary.System with { Nics = document.Summary.System.Nics.Select(n => n with { Name = LiveNic }).ToList() };
        return document with { Hardware = hardware, Summary = document.Summary with { System = system } };
    }

    [Fact]
    public async Task The_markers_really_are_in_the_unredacted_document()
    {
        // Guards the test itself: a marker that never reaches the output proves nothing when it is absent from the redacted one.
        var (builder, document) = await BuildMarkedAsync();
        var json = builder.RenderJson(document, redact: false).ToJsonString();
        foreach (var marker in DocumentMarkers)
        {
            Assert.Contains(JsonEscape(marker), json, StringComparison.Ordinal);
        }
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
    [InlineData(@"C:\Users\alice\AppData\..\Desktop\Tatsuki\x.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\..\Tatsuki\x.exe")]
    [InlineData(@"C:\Windows\System32\..")]
    [InlineData(@"C:\Program Files\App/../../Users/bob/x.exe")]
    public void A_path_that_climbs_out_of_a_stock_folder_with_dot_dot_is_not_stock(string path)
    {
        var hidden = RedactedWithPath(path);
        Assert.DoesNotContain(JsonEscape(path), hidden, StringComparison.Ordinal);
        Assert.Contains("\"path\":{\"value\":\"" + JsonEscape(SimpleRedactor.Placeholder), hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("Tatsuki", hidden, StringComparison.Ordinal);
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
