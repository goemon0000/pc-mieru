using System.Text.Json.Nodes;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>
/// What the live GPU detail (the get_hardware_details JSON) says for a GPU whose detail the breaker switched off. The answer is Unsupported
/// (a chosen standing state, not a failed read), and it must not be confused with "this GPU has no vendor reader": the Windows value must not
/// stand in for the missing vendor value, and the fixed reason word tells the two apart.
/// </summary>
public class DisabledGpuDetailFieldsTests
{
    private const string FakeLuid = "luid_0x00000000_0x0000d1a2";

    [Fact]
    public async Task ADisabledGpuShowsUnsupportedWithItsOwnReasonAndTheWindowsValueDoesNotStandInForIt()
    {
        var fields = await LiveFieldsAsync(new GpuDetailView(null, ValueStatus.Unsupported, SensorHostClient.DetailDisabledReason, null));

        Assert.Equal("unsupported", Status(fields, "graphicsClockMhz"));
        Assert.Equal("detailDisabled", Detail(fields, "graphicsClockMhz"));
        Assert.Equal("sensorhost", Source(fields, "graphicsClockMhz"));
        // The Windows value of the link is missing here too; with a plain "no vendor reader" it would be handed through, with the disabled state it is not.
        Assert.Equal("unsupported", Status(fields, "pcieGeneration"));
        Assert.Equal("detailDisabled", Detail(fields, "pcieGeneration"));
        Assert.DoesNotContain("readFailed", fields.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGpuWithNoVendorReaderKeepsTheWindowsValueAndTheGenericReason()
    {
        var fields = await LiveFieldsAsync(new GpuDetailView(null, ValueStatus.Unsupported, "no reader", null));

        Assert.Equal("unsupported", Status(fields, "graphicsClockMhz"));
        Assert.NotEqual("detailDisabled", Detail(fields, "graphicsClockMhz"));
        Assert.NotEqual("detailDisabled", Detail(fields, "pcieGeneration"));
    }

    private static string? Status(JsonObject fields, string key) => (string?)fields[key]!["reading"]!["status"];

    private static string? Detail(JsonObject fields, string key) => (string?)fields[key]!["reading"]!["detail"];

    private static string? Source(JsonObject fields, string key) => (string?)fields[key]!["reading"]!["source"];

    private static async Task<JsonObject> LiveFieldsAsync(GpuDetailView answer)
    {
        var client = new DetailClient(answer);
        var reader = new HardwareDetailReader(new WindowsLinkMissingProvider(), client, new PcMieruOptions { ForceFakes = true });
        var page = await reader.ReadAsync(new HardwareDetailQuery(HardwareCategory.Gpu, HardwareDetailView.Live, null, 0, 10), CancellationToken.None);
        return Assert.Single(page.Items).Fields;
    }

    private sealed class WindowsLinkMissingProvider : IHardwareProvider
    {
        public async Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default)
        {
            var hardware = await new FakeHardwareProvider().GetAsync(category, ct);
            var gpu = Assert.Single(hardware.Gpus.Data!) with
            {
                PcieGeneration = Value.Unsupported<int>("setupapi"),
                PcieWidth = Value.Unsupported<int>("setupapi"),
            };
            return hardware with { Gpus = hardware.Gpus with { Data = [gpu] } };
        }

        public void Invalidate()
        {
        }
    }

    private sealed class DetailClient(GpuDetailView answer) : IFramedSensorClient
    {
        public int RequestedPeriodMs => 2000;

        public bool IsHostRestarting => false;

        public Task<Value<IReadOnlyList<GpuSensorReading>>> ReadGpuAsync(CancellationToken ct = default) =>
            Task.FromResult(SensorFixtures.Readings(SensorFixtures.Reading(FakeLuid)));

        public Task<GpuSensorView> ReadGpuFramedAsync(CancellationToken ct = default) =>
            Task.FromResult(new GpuSensorView(SensorFixtures.Readings(SensorFixtures.Reading(FakeLuid)), new SourceOrigin(new FrameId(1, 1), 1_000_000, 2000)));

        public void SetGpuDetail(string? gpuId)
        {
        }

        public Task<GpuDetailView> ReadGpuDetailAsync(string gpuId, CancellationToken ct = default) => Task.FromResult(answer);

        public void Dispose()
        {
        }
    }
}
