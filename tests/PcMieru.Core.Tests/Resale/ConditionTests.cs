using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Resale;

namespace PcMieru.Core.Tests.Resale;

public class ConditionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    internal static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "PcMieru.slnx")))
        {
            directory = directory.Parent!;
        }

        return directory.FullName;
    }

    private static byte[] Fixture(string name = "windows-laptop") =>
        File.ReadAllBytes(Path.Combine(Root(), "tests", "Shared", "condition", name + ".json"));

    [Theory]
    [InlineData("windows-laptop", Language.Ja, "ja")]
    [InlineData("windows-laptop", Language.En, "en")]
    [InlineData("usb-desktop-warnings", Language.Ja, "ja")]
    [InlineData("usb-desktop-warnings", Language.En, "en")]
    public void Fixture_round_trips_and_renders(string name, Language language, string tag)
    {
        var document = ConditionImporter.Import(Fixture(name), Now);
        var exported = ConditionImporter.Export(document);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Fixture(name)), JsonNode.Parse(exported)));
        var rendered = ConditionRenderer.Render(document, null, language, timeZone: TimeZoneInfo.Utc);
        var golden = File.ReadAllText(Path.Combine(Root(), "tests", "PcMieru.Core.Tests", "Resale", "Goldens", name + "." + tag + ".txt"));
        Assert.Equal(golden.TrimEnd('\r', '\n').Replace("\r\n", "\n"), rendered.Text);
        Assert.DoesNotContain("[report.resale.", rendered.Text);
        var shortVersion = ConditionRenderer.Render(document, null, language, true, TimeZoneInfo.Utc);
        var shortGolden = File.ReadAllText(Path.Combine(Root(), "tests", "PcMieru.Core.Tests", "Resale", "Goldens", name + "." + tag + ".short.txt"));
        Assert.Equal(shortGolden.TrimEnd('\r', '\n').Replace("\r\n", "\n"), shortVersion.Text);
        Assert.InRange(shortVersion.Text.Length, 1, 1000);
        Assert.Contains(Strings.Get("report.resale.notMeasured", language), shortVersion.Text);
        Assert.Contains(Strings.Get("report.resale.disclaimer", language), shortVersion.Text);
        if (name == "usb-desktop-warnings")
        {
            Assert.Contains("104%", rendered.Text);
            Assert.Contains("340282366920938463463", rendered.Text);
            Assert.Contains(Strings.Get("report.resale.caution", language), shortVersion.Text);
            Assert.Contains(Strings.Get("report.resale.clockUntrusted", language), rendered.Text);
            Assert.Contains(Strings.Get("report.resale.reallocated", language), shortVersion.Text);
        }
    }

    [Fact]
    public void Checks_written_by_the_usb_version_are_read()
    {
        // usb/app/tests/test_app.py makes sure that the USB version writes exactly this file.
        var checks = JsonNode.Parse(Fixture("parts/checks-from-usb"))!.AsArray();
        var json = JsonNode.Parse(Fixture("usb-desktop-warnings"))!;
        json["checks"] = checks.DeepClone();
        var document = ConditionImporter.Import(Encoding.UTF8.GetBytes(json.ToJsonString()), Now);
        Assert.Equal(
            checks.Select(c => (c!["kind"]!.GetValue<string>(), c["outcome"]!.GetValue<string>(), c["verdict"]!.GetValue<string>())),
            document.Checks.Select(c => (c.Kind, c.Outcome, c.Verdict)));
        Assert.DoesNotContain("[report.resale.", ConditionRenderer.Render(document, null, Language.En, timeZone: TimeZoneInfo.Utc).Text);
    }

    [Theory]
    [InlineData(ResaleErrorCode.Size)]
    [InlineData(ResaleErrorCode.Encoding)]
    [InlineData(ResaleErrorCode.DuplicateKey)]
    [InlineData(ResaleErrorCode.Depth)]
    [InlineData(ResaleErrorCode.FutureFormat)]
    [InlineData(ResaleErrorCode.StatusValue)]
    [InlineData(ResaleErrorCode.Text)]
    [InlineData(ResaleErrorCode.ListLimit)]
    [InlineData(ResaleErrorCode.Range)]
    [InlineData(ResaleErrorCode.Shape)]
    public void Malformed_input_is_rejected_as_a_whole(ResaleErrorCode code)
    {
        var valid = Encoding.UTF8.GetString(Fixture());
        var bytes = code switch
        {
            ResaleErrorCode.Size => new byte[ConditionImporter.MaxBytes + 1],
            ResaleErrorCode.Encoding => new byte[] { 0xef, 0xbb, 0xbf }.Concat(Fixture()).ToArray(),
            ResaleErrorCode.DuplicateKey => Encoding.UTF8.GetBytes(valid.Replace("\"clockTrusted\": true", "\"clockTrusted\": true, \"clockTrusted\": false")),
            ResaleErrorCode.Depth => Encoding.UTF8.GetBytes(valid.Insert(1, "\"unknown\":" + new string('[', 16) + "0" + new string(']', 16) + ",")),
            ResaleErrorCode.FutureFormat => Encoding.UTF8.GetBytes(valid.Replace("pcm-condition/1", "pcm-condition/2")),
            ResaleErrorCode.StatusValue => Encoding.UTF8.GetBytes(valid.Replace("\"status\": \"ok\"", "\"status\": \"denied\"")),
            ResaleErrorCode.Text => Encoding.UTF8.GetBytes(valid.Replace("EXAMPLE", "EX\\u202eAMPLE")),
            ResaleErrorCode.ListLimit => Encoding.UTF8.GetBytes(valid.Insert(1, "\"unknown\": [" + string.Join(",", Enumerable.Repeat("0", 65)) + "],")),
            ResaleErrorCode.Range => Encoding.UTF8.GetBytes(valid.Replace("17179869184", "9007199254740992")),
            _ => Encoding.UTF8.GetBytes(valid.Replace("\"clockTrusted\": true", "\"clockTrusted\": 1"))
        };
        var error = Assert.Throws<ResaleImportException>(() => ConditionImporter.Import(bytes, Now));
        Assert.Equal(code, error.Code);
        Assert.NotEqual(error.Reason(Language.Ja), error.Reason(Language.En));
    }

    [Theory]
    [InlineData("\\u0000")]
    [InlineData("\\u000a")]
    [InlineData("\\u2067")]
    [InlineData("\\u200f")]
    public void Control_and_bidi_characters_are_refused(string escape)
    {
        var bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Fixture()).Replace("EXAMPLE", "EX" + escape + "AMPLE"));
        Assert.Equal(ResaleErrorCode.Text, Assert.Throws<ResaleImportException>(() => ConditionImporter.Import(bytes, Now)).Code);
    }

    [Fact]
    public void Invalid_utf8_and_missing_value_are_refused()
    {
        Assert.Equal(ResaleErrorCode.Encoding, Assert.Throws<ResaleImportException>(() => ConditionImporter.Import(new byte[] { 0xff, 0xfe })).Code);
        var json = JsonNode.Parse(Fixture())!;
        json["cpu"]!["name"]!.AsObject().Remove("value");
        Assert.Equal(ResaleErrorCode.StatusValue, Assert.Throws<ResaleImportException>(() =>
            ConditionImporter.Import(Encoding.UTF8.GetBytes(json.ToJsonString()), Now)).Code);
    }

    [Theory]
    [InlineData("17179869184", "-1")]
    [InlineData("38", "201")]
    [InlineData("4321", "340282366920938463463374607431768211456")]
    public void Negative_capacity_temperature_and_oversized_counters_are_refused(string oldValue, string newValue)
    {
        var json = JsonNode.Parse(Fixture())!;
        if (oldValue == "17179869184")
        {
            json["memory"]!["totalBytes"]!["value"] = long.Parse(newValue);
        }
        else
        {
            var health = json["storage"]!["value"]![0]!["health"]!["value"]!;
            if (oldValue == "38")
            {
                health["temperatureC"]!["value"] = int.Parse(newValue);
            }
            else
            {
                health["powerOnHours"]!["value"] = newValue;
            }
        }

        Assert.Equal(ResaleErrorCode.Range, Assert.Throws<ResaleImportException>(() =>
            ConditionImporter.Import(Encoding.UTF8.GetBytes(json.ToJsonString()), Now)).Code);
    }

    [Theory]
    [InlineData("\"version\": \"0.10.0\"", "\"version\": \"call 090 now\"", ResaleErrorCode.Shape)]
    [InlineData("\"version\": \"0.10.0\"", "\"version\": \"\"", ResaleErrorCode.Shape)]
    [InlineData("\"value\": \"1234:5678\"", "\"value\": \"1234:567g\"", ResaleErrorCode.Shape)]
    [InlineData("\"value\": \"1234:5678\"", "\"value\": \"serial 5678\"", ResaleErrorCode.Shape)]
    [InlineData("\"index\": 0", "\"index\": 2147483647", ResaleErrorCode.Range)]
    public void Version_pci_id_and_index_accept_only_their_known_form(string oldText, string newText, ResaleErrorCode code)
    {
        var valid = Encoding.UTF8.GetString(Fixture());
        Assert.Contains(oldText, valid);
        Assert.Equal(code, Assert.Throws<ResaleImportException>(() =>
            ConditionImporter.Import(Encoding.UTF8.GetBytes(valid.Replace(oldText, newText)), Now)).Code);
    }

    [Fact]
    public void Adapter_without_a_pci_id_is_unsupported_and_still_exports()
    {
        var h = FakeHardwareData.Create(Now.UtcDateTime);
        var gpu = h.Gpus.Data![0];
        h = h with { Gpus = Value.Ok<IReadOnlyList<GpuHardware>>([gpu with { PciId = Value.Ok("4D4F4351:0043", "dxgi") }], "fake") };
        var document = ConditionBuilder.Build(h, [], [], "0.10.0");
        Assert.Equal(ValueStatus.Unsupported, document.Gpus.Data![0].PciId.Status);
        Assert.NotEmpty(ConditionImporter.Export(document));
    }

    [Fact]
    public void Listing_notes_round_trip_and_future_purchase_and_overlength_notes_are_rejected()
    {
        var listing = new ListingDocument(PurchasedAt: "2023-04", PurchasedAs: "used", Defects: "Scratch");
        Assert.Equal(listing, ConditionImporter.ImportListing(ConditionImporter.ExportListing(listing), Now));
        Assert.Equal(ResaleErrorCode.Range, Assert.Throws<ResaleImportException>(() =>
            ConditionImporter.ImportListing(Encoding.UTF8.GetBytes("""{"format":"pcm-listing/1","purchasedAt":"2028"}"""), Now)).Code);
        Assert.Equal(ResaleErrorCode.Text, Assert.Throws<ResaleImportException>(() =>
            ConditionImporter.ExportListing(listing with { Usage = new string('x', 201) })).Code);
    }

    [Fact]
    public void Interactive_listing_validation_matches_strict_format_and_preserves_privacy_warning_text()
    {
        var normalized = ConditionImporter.NormalizeListingText("first\r\nsecond\nthird");
        Assert.Equal("first second third", normalized);
        Assert.Null(ConditionImporter.ValidateListingText("usage", normalized));
        Assert.Equal(ResaleErrorCode.Text, ConditionImporter.ValidateListingText("usage", new string('x', 201)));
        foreach (var invalid in new[] { "\t", "\u202e", "\u200d", "\u0001", "\ufffd" })
        {
            Assert.Equal(ResaleErrorCode.Text, ConditionImporter.ValidateListingText("usage", invalid));
            Assert.Equal(ResaleErrorCode.Text, Assert.Throws<ResaleImportException>(() =>
                ConditionImporter.ExportListing(new(Usage: invalid))).Code);
        }
        Assert.Null(ConditionImporter.ValidateListingDate("purchasedAt", "2023", Now));
        Assert.Equal(ResaleErrorCode.Range, ConditionImporter.ValidateListingDate("purchasedAt", "2028", Now));
        Assert.Equal(ResaleErrorCode.Range, ConditionImporter.ValidateListingDate("warrantyUntil", "2023", Now));
        Assert.True(ConditionRenderer.MayIdentifyPerson("seller@example.com"));
        var document = ConditionImporter.Import(Fixture(), Now);
        var full = ConditionRenderer.Render(document, new(Usage: "seller@example.com"), Language.En);
        var brief = ConditionRenderer.Render(document, null, Language.En, shortText: true);
        Assert.Contains("seller@example.com", full.Text);
        Assert.True(full.NotesMayIdentifyPerson);
        Assert.NotEmpty(full.NotMeasured);
        Assert.Equal(full.NotMeasured, brief.NotMeasured);
    }

    [Fact]
    public void Missing_warning_flag_never_becomes_no_warning_and_battery_ratio_can_exceed_100()
    {
        var d = ConditionImporter.Import(Fixture(), Now);
        var drive = d.Storage.Data![0];
        var battery = d.Battery.Data!;
        d = d with
        {
            Storage = d.Storage with { Data = [drive with
            {
                Health = drive.Health with { Data = drive.Health.Data! with
                {
                    CriticalWarning = new(ValueStatus.Timeout, 0, "nvme")
                } }
            }] },
            Battery = d.Battery with { Data = battery with { FullMwh = new(ValueStatus.Ok, 60000, "battery") } }
        };
        var rendered = ConditionRenderer.Render(d, null, Language.En).Text;
        Assert.Contains("Drive warning: not measured", rendered);
        Assert.DoesNotContain("Drive warning: none", rendered);
        Assert.Contains("105.26%", rendered);
    }

    [Fact]
    public void Readings_a_drive_kind_does_not_have_are_left_out_but_a_read_value_is_kept()
    {
        var d = ConditionImporter.Import(Fixture("usb-desktop-warnings"), Now);
        var ata = d.Storage.Data!.Single(x => x.Health.Data?.Kind == "ata");
        string Render(ConditionHealth health) => ConditionRenderer.Render(d with
        {
            Storage = d.Storage with { Data = [ata with { Health = ata.Health with { Data = health } }] }
        }, null, Language.En).Text;

        var text = Render(ata.Health.Data!);
        Assert.DoesNotContain("Media errors", text);
        Assert.DoesNotContain("Wear estimate", text);
        Assert.Contains("Reallocated sectors: 8", text);
        Assert.Contains("Data written: not measured", text);
        Assert.Contains("Wear estimate (drive report): 7%", Render(ata.Health.Data! with { PercentageUsed = new(ValueStatus.Ok, 7, "ata") }));
    }

    [Fact]
    public void A_pc_without_a_battery_lists_no_battery_reading_as_missing()
    {
        var d = ConditionImporter.Import(Fixture(), Now);
        var none = d with
        {
            Battery = d.Battery with
            {
                Data = d.Battery.Data! with
                {
                    Present = new(ValueStatus.Ok, false, "battery"), DesignMwh = default, FullMwh = default, CycleCount = default, Chemistry = default
                }
            }
        };
        var text = ConditionRenderer.Render(none, null, Language.En).Text;
        Assert.Contains("Present: No", text);
        Assert.DoesNotContain("Design capacity", text);
        Assert.DoesNotContain("Charge cycles", text);
    }

    [Fact]
    public void Unknown_fields_are_discarded_and_future_clock_is_untrusted()
    {
        var json = JsonNode.Parse(Fixture())!;
        json["cpu"]!["name"]!["detail"] = "secret";
        json["future"] = new JsonObject { ["whatever"] = true };
        json["measuredAtUtc"] = "2029-01-01T00:00:00Z";
        var condition = ConditionImporter.Import(Encoding.UTF8.GetBytes(json.ToJsonString()), Now);
        Assert.False(condition.ClockTrusted);
        var output = Encoding.UTF8.GetString(ConditionImporter.Export(condition));
        Assert.DoesNotContain("secret", output);
        Assert.DoesNotContain("whatever", output);
        Assert.DoesNotContain("\"detail\"", output);
    }

    [Fact]
    public void Full_listing_keeps_required_lines_in_short_text_and_notes_are_separate()
    {
        var d = ConditionImporter.Import(Fixture("usb-desktop-warnings"), Now);
        var notes = new ListingDocument(PurchasedAt: "2023-04", PurchasedAs: "new", WarrantyUntil: "2027-04",
            Usage: new string('a', 200), Smoking: "no", Pets: "no", Cosmetic: new string('b', 400),
            Defects: new string('c', 400), Repairs: new string('d', 400), Accessories: new string('e', 400),
            OsIncluded: new string('f', 200), Wiped: "done", WipeMethod: "seller@example.test");
        foreach (var language in Strings.ProvidedLanguages)
        {
            var full = ConditionRenderer.Render(d, notes, language);
            var compact = ConditionRenderer.Render(d, notes, language, true);
            Assert.True(compact.Truncated);
            Assert.True(compact.NotesMayIdentifyPerson);
            Assert.Empty(compact.UnfilledNotes);
            Assert.InRange(compact.Text.Length, 1, 1000);
            Assert.Contains(Strings.Get("report.resale.caution", language), compact.Text);
            Assert.Contains(Strings.Get("report.resale.notMeasured", language), compact.Text);
            Assert.Contains(Strings.Get("report.resale.disclaimer", language), compact.Text);
            Assert.Contains("seller@example.test", full.Text);
            Assert.DoesNotContain("[report.resale.", full.Text);
        }
    }

    [Fact]
    public void Builder_omits_identifiers_and_serial_echoes_in_allowed_fields()
    {
        var h = FakeHardwareData.Create(Now.UtcDateTime);
        var markers = new List<string>();
        Value<string> Marker(string field)
        {
            var value = "QZ7-" + field + "-X9R";
            markers.Add(value);
            return Value.Ok(value, "fake");
        }

        var board = h.Board.Data!;
        var systemSerial = Marker("SYSTEMSERIAL");
        var boardSerial = Marker("BOARDSERIAL");
        var chassisSerial = Marker("CHASSISSERIAL");
        var mem = h.Memory.Data!;
        var moduleSerial = Marker("MEMSERIAL");
        var disk = h.Storage.Data![0];
        var diskSerial = Marker("DISKSERIAL");
        var display = h.Displays.Data![0];
        var displaySerial = Marker("DISPLAYSERIAL");
        var nic = h.Network.Data![0];
        var audio = h.Audio.Data![0];
        var usb = h.Usb.Data![0];
        var gpu = h.Gpus.Data![0];
        h = h with
        {
            Board = Value.Ok(board with
            {
                SerialNumber = boardSerial, Product = systemSerial, BiosVersion = chassisSerial,
                Details = new BoardDetails(new SystemIdentity(Value.Ok("Safe Maker", "fake"), diskSerial, default, default, default, systemSerial),
                    new ChassisIdentity(default, default, default, chassisSerial), default, default, default)
            }, "fake"),
            Cpu = Value.Ok(h.Cpu.Data! with { Name = boardSerial }, "fake"),
            Memory = Value.Ok(mem with { Modules = [mem.Modules[0] with { SerialNumber = moduleSerial, PartNumber = displaySerial }] }, "fake"),
            Storage = Value.Ok<IReadOnlyList<StorageDevice>>([disk with
            {
                SerialNumber = diskSerial, Firmware = moduleSerial,
                Volumes = [disk.Volumes[0] with { Label = Marker("VOLUMELABEL").Data!, Letter = Marker("VOLUMELETTER").Data! }]
            }], "fake"),
            Displays = Value.Ok<IReadOnlyList<DisplayDevice>>([display with
            {
                Details = new DisplayDetails(Marker("PNPID"), default, displaySerial, default, default, default, default,
                    default, default, Marker("MONITORNAME"), default, default, default, default, default)
            }], "fake"),
            Gpus = Value.Ok<IReadOnlyList<GpuHardware>>([gpu with { Luid = Marker("LUID") }], "fake"),
            Network = Value.Ok<IReadOnlyList<NetworkAdapter>>([nic with
            {
                Name = Marker("NICNAME"), MacAddress = Marker("MAC"), Ssid = Marker("SSID"),
                IpAddresses = Value.Ok<IReadOnlyList<string>>([Marker("IP").Data!], "fake"),
                DnsServers = Value.Ok<IReadOnlyList<string>>([Marker("DNS").Data!], "fake"),
                Details = new NetworkDetails(Marker("NICDESCRIPTION"), default, default, default, default, default, default)
            }], "fake"),
            Audio = Value.Ok<IReadOnlyList<AudioEndpoint>>([audio with
            {
                Name = Marker("AUDIONAME"), Details = new AudioDetails(default, default, Marker("ADAPTER"), default)
            }], "fake"),
            Usb = Value.Ok<IReadOnlyList<UsbDevice>>([usb with { Name = Marker("USBNAME"), ParentId = Marker("USBPARENT") }], "fake"),
            Os = Value.Ok(h.Os.Data! with { PowerPlan = Marker("POWERPLAN") }, "fake")
        };
        // The ordinary hardware serialization is deliberately used only as a positive control in the test.
        var raw = PcMieruJson.Serialize(h);
        var condition = ConditionBuilder.Build(h, [], [], "1.0.0");
        var exported = Encoding.UTF8.GetString(ConditionImporter.Export(condition));
        var rendered = ConditionRenderer.Render(condition, null, Language.En).Text;
        foreach (var marker in markers)
        {
            Assert.Contains(marker, raw);
            Assert.DoesNotContain(marker, exported);
            Assert.DoesNotContain(marker, rendered);
        }

        Assert.Contains("Safe Maker", exported);
        Assert.Contains("Safe Maker", rendered);
        Assert.DoesNotContain("\"detail\"", exported);
    }
}
