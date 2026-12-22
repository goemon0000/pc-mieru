using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Karte;
using PcMieru.Core.Reporting;
using PcMieru.Core.Resale;
using PcMieru.TestSupport;

namespace PcMieru.Core.Tests.Karte;

/// <summary>pcm-karte/1 as untrusted input, and what the app puts into it.</summary>
public class KarteImporterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static KarteDocument Sample() =>
        KarteSamples.Record(Now.AddDays(-1), [KarteSamples.Drive("Sample A", 100)], [KarteSamples.Gpu("Sample GPU 12GB")]);

    private static JsonNode Json() => JsonNode.Parse(KarteImporter.Export(Sample()))!;

    private static KarteDocument Import(JsonNode json) => KarteImporter.Import(Encoding.UTF8.GetBytes(json.ToJsonString()), Now);

    [Fact]
    public void What_is_written_reads_back_the_same_and_holds_a_whole_pcm_condition_1_document()
    {
        var record = Sample();
        var bytes = KarteImporter.Export(record);
        var back = KarteImporter.Import(bytes, Now);

        Assert.Equal((record.Id, record.MeasuredAt()), (back.Id, back.MeasuredAt()));
        Assert.Equal(record.GpuSensors.Data, back.GpuSensors.Data);
        Assert.Equal(record.Condition.Storage.Data, back.Condition.Storage.Data);
        Assert.Equal("pcm-karte/1", (string?)JsonNode.Parse(bytes)!["format"]);
        ConditionImporter.Import(Encoding.UTF8.GetBytes(JsonNode.Parse(bytes)!["condition"]!.ToJsonString()), Now);
    }

    [Fact]
    public void A_newer_format_is_told_apart_from_a_damaged_file()
    {
        var newer = Json();
        newer["format"] = "pcm-karte/2";
        Assert.Equal(ResaleErrorCode.FutureFormat, Assert.Throws<ResaleImportException>(() => Import(newer)).Code);
        var inner = Json();
        inner["condition"]!["format"] = "pcm-condition/2";
        Assert.Equal(ResaleErrorCode.FutureFormat, Assert.Throws<ResaleImportException>(() => Import(inner)).Code);
        var other = Json();
        other["format"] = "something-else/1";
        Assert.NotEqual(ResaleErrorCode.FutureFormat, Assert.Throws<ResaleImportException>(() => Import(other)).Code);
    }

    public static TheoryData<string, string> Bad => new()
    {
        { "id", "\"ABCDEF\"" },
        { "id", "\"../../../../elsewhere/aaaaaaaaaaaa\"" },
        { "id", "null" },
        { "condition", "null" },
        { "condition", "[]" },
        { "gpuSensors", "null" },
        { "gpuSensors", """{"status":"ok","source":"none","value":[{"index":0}]}""" },
        { "gpuSensors", """{"status":"ok","source":"none","value":{}}""" },
        { "gpu.celsius", "201" },
        { "gpu.fanPercent", "100.5" },
        { "gpu.fanPercent", "-1" },
        { "gpu.fanRpm", "30001" },
        { "gpu.fanRpm", "1.5" },
        { "gpu.name", "7" },
        { "gpu.name", "\"bad\\u0007name\"" },
    };

    [Theory]
    [MemberData(nameof(Bad))]
    public void A_field_out_of_form_or_range_refuses_the_whole_file(string where, string value)
    {
        var json = Json();
        var node = JsonNode.Parse(value);
        if (where.StartsWith("gpu.", StringComparison.Ordinal))
        {
            json["gpuSensors"]!["value"]![0]![where[4..]]!["value"] = node;
        }
        else
        {
            json[where] = node;
        }

        Assert.Throws<ResaleImportException>(() => Import(json));
    }

    [Fact]
    public void A_file_beyond_the_size_limit_or_not_json_is_refused()
    {
        Assert.Equal(272 * 1024, KarteImporter.MaxBytes);
        var big = KarteImporter.Export(Sample()).Concat(Enumerable.Repeat((byte)' ', KarteImporter.MaxBytes)).ToArray();
        Assert.Throws<ResaleImportException>(() => KarteImporter.Import(big, Now));
        Assert.Throws<ResaleImportException>(() => KarteImporter.Import("{ not json"u8.ToArray(), Now));
        Assert.Throws<ResaleImportException>(() => KarteImporter.Import(Array.Empty<byte>(), Now));
    }

    [Fact]
    public void A_time_in_the_future_is_kept_and_not_trusted()
    {
        var ahead = KarteSamples.Record(Now.AddDays(40), KarteSamples.Drive("Sample A", 1));
        var bytes = KarteImporter.Export(ahead);
        Assert.False(KarteImporter.Import(bytes, Now).Condition.ClockTrusted);
        Assert.True(KarteImporter.Import(bytes, Now.AddDays(41)).Condition.ClockTrusted);
    }

    [Fact]
    public async Task The_automatic_record_does_not_wake_a_drive_and_the_button_reads_it()
    {
        var provider = new Drives();
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, r => r.Set<IStorageHealthProvider>(provider));
        await KarteRecorder.MeasureAsync(services, "0.0.0", automatic: true);
        Assert.Equal(["awake"], provider.Calls);
        await KarteRecorder.MeasureAsync(services, "0.0.0", automatic: false);
        Assert.Equal(["awake", "all False"], provider.Calls);
    }

    [Fact]
    public async Task A_measurement_of_the_fake_services_is_a_valid_record_of_that_moment()
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true, Clock = () => Now.UtcDateTime });
        var record = await KarteRecorder.MeasureAsync(services, "0.0.0", automatic: false);
        Assert.Equal(Now, KarteImporter.Import(KarteImporter.Export(record), Now).MeasuredAt());
        Assert.True(KarteImporter.IsId(record.Id));
        Assert.NotEmpty(record.Condition.Storage.Data!);
        Assert.NotEmpty(record.GpuSensors.Data!);
    }

    [Fact]
    public async Task A_name_of_the_user_or_the_pc_inside_a_model_name_is_not_written()
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true, Clock = () => Now.UtcDateTime });
        var gpus = await services.Sensors.ReadGpuAsync(CancellationToken.None);
        IReadOnlyList<GpuSensorReading> named = [gpus.Data![0] with { Name = "Card of samplebox" }];
        var record = KarteBuilder.Build(await services.Hardware.GetAsync(HardwareCategory.All, CancellationToken.None),
            [new DriveHealth(0, "Disk of sampleowner", Value.NotCollected<StorageHealth>("none", "x"))],
            Value.Ok(named, "fake"), Now, "0.0.0", new("sampleowner", "samplebox", @"D:\home\sampleowner"));

        var text = Encoding.UTF8.GetString(KarteImporter.Export(record));
        Assert.DoesNotContain("sampleowner", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("samplebox", text, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Drives : IStorageHealthProvider
    {
        public List<string> Calls { get; } = [];

        public Task<IReadOnlyList<DriveHealth>> ReadAsync(bool allowElevation, CancellationToken ct = default)
        {
            Calls.Add("all " + allowElevation);
            return Task.FromResult<IReadOnlyList<DriveHealth>>([]);
        }

        public Task<IReadOnlyList<DriveHealth>> ReadAwakeAsync(CancellationToken ct = default)
        {
            Calls.Add("awake");
            return Task.FromResult<IReadOnlyList<DriveHealth>>([]);
        }
    }
}
