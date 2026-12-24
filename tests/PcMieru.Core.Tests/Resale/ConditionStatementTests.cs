using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Resale;

namespace PcMieru.Core.Tests.Resale;

/// <summary>What the listing may state: a reading that is missing or means something else is never written as a good result.</summary>
public class ConditionStatementTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static JsonNode Fixture(string name = "windows-laptop") =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(ConditionTests.Root(), "tests", "Shared", "condition", name + ".json")))!;

    private static ConditionDocument Import(JsonNode json) => ConditionImporter.Import(Encoding.UTF8.GetBytes(json.ToJsonString()), Now);

    private static string T(string key, Language language = Language.En)
    {
        ResaleStrings.Register();
        return Strings.Get("report.resale." + key, language);
    }

    [Theory]
    [InlineData(Language.Ja, false)]
    [InlineData(Language.Ja, true)]
    [InlineData(Language.En, false)]
    [InlineData(Language.En, true)]
    public void Built_in_sample_hardware_is_marked_on_the_first_line_and_a_measurement_is_not(Language language, bool shortText)
    {
        var sample = ConditionBuilder.Build(FakeHardwareData.Create(Now.UtcDateTime), [], [], "1.0.0");
        var notes = new ListingDocument(Defects: new string('x', 400), Repairs: new string('y', 400), Cosmetic: new string('z', 400));
        Assert.Equal(T("sample", language), ConditionRenderer.Render(sample, notes, language, shortText).Text.Split('\n')[0]);
        Assert.DoesNotContain(T("sample", language), ConditionRenderer.Render(Import(Fixture()), null, language, shortText).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unread_history_is_said_and_never_written_as_no_records(bool shortText)
    {
        var json = Fixture();
        json["checks"] = new JsonArray();
        var document = Import(json);
        var unread = ConditionRenderer.Render(document, null, Language.En, shortText, historyUnread: true);
        Assert.DoesNotContain(T("noHistory"), unread.Text);
        var full = ConditionRenderer.Render(document, null, Language.En, historyUnread: true);
        Assert.Contains(T("historyUnread"), full.Text);
        Assert.True(unread.NotMeasured.Count > ConditionRenderer.Render(document, null, Language.En, shortText).NotMeasured.Count);
        Assert.Contains(T("noHistory"), ConditionRenderer.Render(document, null, Language.En).Text);
    }

    [Theory]
    [InlineData(MemoryType.Unknown, ValueStatus.Unsupported, null)]
    [InlineData(MemoryType.Other, ValueStatus.Ok, "other")]
    [InlineData(MemoryType.Ddr3, ValueStatus.Ok, "ddr3")]
    public void Memory_type_the_firmware_does_not_say_is_not_called_other(MemoryType type, ValueStatus status, string? expected)
    {
        var h = FakeHardwareData.Create(Now.UtcDateTime);
        var memory = h.Memory.Data!;
        var module = memory.Modules[0] with { Type = Value.Ok(type, "smbios:type17") };
        var document = ConditionBuilder.Build(h with { Memory = Value.Ok(memory with { Modules = [module] }, "smbios:type17") }, [], [], "1.0.0");
        var written = Assert.Single(document.Memory.Modules.Data!).Type;
        Assert.Equal((status, expected), (written.Status, written.Data));
    }

    [Theory]
    [InlineData(255, true)]
    [InlineData(256, false)]
    [InlineData(-1, false)]
    public void Critical_warning_is_one_byte(int value, bool accepted)
    {
        var json = Fixture();
        json["storage"]!["value"]![0]!["health"]!["value"]!["criticalWarning"]!["value"] = value;
        if (accepted)
        {
            Assert.Equal(value, Import(json).Storage.Data![0].Health.Data!.CriticalWarning.Data);
        }
        else
        {
            Assert.Equal(ResaleErrorCode.Range, Assert.Throws<ResaleImportException>(() => Import(json)).Code);
        }
    }

    private static ConditionHealth Drive(StorageHealthKind kind, int criticalWarning)
    {
        var h = FakeHardwareData.Create(Now.UtcDateTime);
        var disk = h.Storage.Data![0];
        static Value<U128> Count(ulong n) => Value.Ok(new U128(n), "fake");
        var health = new StorageHealth(kind, Value.Ok(40.0, "fake"), default, default, default, Value.Ok(criticalWarning, "fake"),
            default, default, Count(100), Count(200), Count(300), default, [new SmartAttribute(192, "Power-off retracts", 100, 100, 0, new U128(300UL), true)]);
        var document = ConditionBuilder.Build(h with { Storage = Value.Ok<IReadOnlyList<StorageDevice>>([disk], "fake") },
            [new DriveHealth(disk.PhysicalDriveNumber, disk.Model.Data!, Value.Ok(health, "fake"))], [], "1.0.0");
        return document.Storage.Data![0].Health.Data!;
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    public void Drives_behind_storage_spaces_are_one_unread_row_and_never_silently_missing(int spaces, int rows)
    {
        var h = FakeHardwareData.Create(Now.UtcDateTime);
        var disk = h.Storage.Data![0];
        // Windows shows the virtual disk only: its name and size are not those of a part in the PC, and how many drives are behind it is not known.
        var pool = Enumerable.Range(0, spaces).Select(n => disk with
        {
            PhysicalDriveNumber = 10 + n, Model = Value.Ok("Pool disk", "fake"), Bus = Value.Ok(StorageBus.Spaces, "fake")
        });
        var document = ConditionBuilder.Build(h with { Storage = Value.Ok<IReadOnlyList<StorageDevice>>([.. pool, disk], "fake") }, [], [], "1.0.0");
        var storage = document.Storage.Data!;

        Assert.Equal(rows, storage.Length);
        Assert.Equal(Enumerable.Range(0, rows), storage.Select(s => s.Index));
        Assert.Equal(disk.Model.Data, storage[0].Model.Data);
        Assert.All(storage.Skip(1), s =>
        {
            Assert.Equal("other", s.Bus.Data);
            Assert.All(new[] { s.Model.Status, s.Firmware.Status, s.MediaType.Status, s.CapacityBytes.Status, s.Health.Status },
                status => Assert.Equal(ValueStatus.NotCollected, status));
        });
        Assert.DoesNotContain(storage, s => s.Model.Data == "Pool disk");
        Assert.Equal(rows, document.Thermal.Data!.Length);
    }

    [Fact]
    public void Unsafe_shutdowns_are_only_what_nvme_defines()
    {
        Assert.Equal(new U128(300UL), Drive(StorageHealthKind.Nvme, 0).UnsafeShutdowns.Data);
        var ata = Drive(StorageHealthKind.Sata, 0);
        Assert.Equal(ValueStatus.Unsupported, ata.UnsafeShutdowns.Status);
        Assert.Equal(new U128(100UL), ata.PowerOnHours.Data);
    }

    [Fact]
    public void A_warning_flag_outside_its_byte_is_a_failed_reading_not_a_value()
    {
        Assert.Equal(1, Drive(StorageHealthKind.Nvme, 1).CriticalWarning.Data);
        Assert.Equal(ValueStatus.Error, Drive(StorageHealthKind.Nvme, 256).CriticalWarning.Status);
    }

    [Theory]
    [InlineData("designMwh")]
    [InlineData("fullMwh")]
    public void The_battery_share_is_said_to_be_missing_when_one_side_was_not_read(string field)
    {
        var json = Fixture();
        json["battery"]!["value"]![field] = new JsonObject { ["status"] = "error", ["source"] = "battery" };
        var rendered = ConditionRenderer.Render(Import(json), null, Language.En);
        Assert.DoesNotContain(T("chargeRatio") + ": 8", rendered.Text, StringComparison.Ordinal);
        Assert.Contains(T("chargeRatio") + ": 8", ConditionRenderer.Render(Import(Fixture()), null, Language.En).Text, StringComparison.Ordinal);
        Assert.Contains(rendered.NotMeasured, item => item.Contains(T("chargeRatio"), StringComparison.Ordinal));
    }
}
