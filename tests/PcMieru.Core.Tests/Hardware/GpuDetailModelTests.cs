using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;
using static PcMieru.Core.Tests.Hardware.GpuDetailFixtures;

namespace PcMieru.Core.Tests.Hardware;

public class GpuDetailModelTests
{
    [Fact]
    public void AFrameWithDetailRoundTripsAndKeepsEveryStatus()
    {
        var detail = Reading() with { HotspotC = Value.Unsupported<double>("nvml", "no hotspot"), Vbios = Value.Failed<string>("nvml", "bad") };
        var frame = SensorFixtures.Frame(1, 7, 2000, SensorFixtures.Reading(Luid)) with { Detail = detail };
        var line = SensorFixtures.Serialize(frame);
        Assert.DoesNotContain('\n', line);

        Assert.True(SensorFrameParser.TryParse(line, out var parsed, out var error), error);
        var back = Assert.IsType<GpuDetailReading>(parsed!.Detail);
        Assert.Equal(GpuDetailReading.CurrentSchemaVersion, back.SchemaVersion);
        Assert.Equal(Luid, back.GpuId);
        Assert.Equal(detail.CapturedMonotonicUs, back.CapturedMonotonicUs);
        Assert.Equal(4, back.PcieGeneration.Data);
        Assert.Equal(GpuDetailReading.ScopeLink, back.PcieMaxScope);
        Assert.Equal(ValueStatus.Unsupported, back.HotspotC.Status);
        Assert.Equal(ValueStatus.Error, back.Vbios.Status);
        Assert.Equal(ValueStatus.Unsupported, back.FanMeasuredRpm.Status);
        Assert.Equal(1050, back.FanTargetRpm.Data);
    }

    private static string LineWithDetailChanged(Action<JsonObject> change)
    {
        var frame = SensorFixtures.Frame(1, 7, 2000, SensorFixtures.Reading(Luid)) with { Detail = Reading() };
        var root = (JsonObject)JsonNode.Parse(SensorFixtures.Serialize(frame))!;
        change(root);
        return root.ToJsonString();
    }

    [Fact]
    public void ADetailThatIsNotAnObjectDropsOnlyTheDetailAndKeepsTheFrame()
    {
        var line = LineWithDetailChanged(root => root["detail"] = "garbage");

        Assert.True(SensorFrameParser.TryParse(line, out var parsed, out var error, out var incompatible, out var detailError), error);
        Assert.False(incompatible);
        Assert.Null(parsed!.Detail);
        Assert.NotNull(detailError);
        Assert.Equal(7, parsed.Sequence);
        Assert.Single(parsed.Gpus.Data!);
    }

    [Fact]
    public void ADetailWithAFieldOfTheWrongShapeDropsOnlyTheDetailAndKeepsTheFrame()
    {
        var line = LineWithDetailChanged(root => root["detail"]!["pcieWidth"] = "wide");

        Assert.True(SensorFrameParser.TryParse(line, out var parsed, out var error, out _, out var detailError), error);
        Assert.Null(parsed!.Detail);
        Assert.NotNull(detailError);
        Assert.Equal(Luid, parsed.Gpus.Data![0].Id);
    }

    [Fact]
    public void AGoodDetailParsesWithNoDetailError()
    {
        var line = LineWithDetailChanged(_ => { });

        Assert.True(SensorFrameParser.TryParse(line, out var parsed, out var error, out _, out var detailError), error);
        Assert.Null(detailError);
        Assert.Equal(Luid, parsed!.Detail!.GpuId);
    }

    [Fact]
    public void ABadDetailDoesNotMakeABadFrameGood()
    {
        // The leniency is for the detail only: a frame without its sequence is still refused.
        var line = LineWithDetailChanged(root =>
        {
            root["detail"] = "garbage";
            root["sequence"] = 0;
        });

        Assert.False(SensorFrameParser.TryParse(line, out _, out _, out _, out _));
    }

    [Fact]
    public void AFrameWithoutDetailHasNoDetailInItsJson()
    {
        var line = SensorFixtures.FrameLine(SensorFixtures.Reading(Luid));

        Assert.DoesNotContain("detail", line, StringComparison.OrdinalIgnoreCase);
        Assert.True(SensorFrameParser.TryParse(line, out var parsed, out var error), error);
        Assert.Null(parsed!.Detail);
    }

    [Fact]
    public void TheDetailCarriesNoSerialNumberUuidOrAssetTag()
    {
        var names = typeof(GpuDetailReading).GetProperties().Select(p => p.Name).ToList();

        Assert.DoesNotContain(names, n => n.Contains("Serial", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Uuid", StringComparison.OrdinalIgnoreCase)
            || n.Contains("AssetTag", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EveryFieldKeyHasAUnitAndTheItemsKeepTheKeyOrder()
    {
        var items = GpuDetailFields.Items(Reading());

        Assert.Equal(GpuDetailFields.Keys, items.Select(i => i.Key).ToList());
        Assert.Equal(19, GpuDetailFields.Keys.Count);
        Assert.Equal(GpuDetailFields.Keys.Count, GpuDetailFields.Keys.Distinct().Count());
        Assert.All(items, i => Assert.Equal(GpuDetailFields.UnitOf(i.Key), i.Unit));
    }

    [Fact]
    public void AMissingFieldKeepsItsPlaceWithStatusAndReasonAndNoNumber()
    {
        var items = GpuDetailFields.Items(Reading() with { PcieWidth = Value.Failed<int>("nvml", "x") });

        var width = items.Single(i => i.Key == "pcieWidth");
        Assert.Equal(ValueStatus.Error, width.Status);
        Assert.Null(width.Number);
        Assert.Equal("x", width.Detail);
        Assert.Equal(GpuDetailFields.Keys.Count, items.Count);
    }

    [Fact]
    public void MissingGivesTheSameKeysInTheSameOrderForAGpuWithNoReading()
    {
        var items = GpuDetailFields.Missing(ValueStatus.Timeout, "sensorhost", "late");

        Assert.Equal(GpuDetailFields.Keys, items.Select(i => i.Key).ToList());
        Assert.All(items, i =>
        {
            Assert.Equal(ValueStatus.Timeout, i.Status);
            Assert.Equal("late", i.Detail);
            Assert.Null(i.Number);
            Assert.Null(i.Text);
        });
    }

    [Fact]
    public void ThePcieMaximumSaysWhatItIsTheMaximumOf()
    {
        var link = Item(Reading(), "pcieMaxGeneration");
        var device = Item(Reading() with { PcieMaxScope = GpuDetailReading.ScopeDevice }, "pcieMaxGeneration");
        var unknown = Item(Reading() with { PcieMaxScope = GpuDetailReading.ScopeUnknown }, "pcieMaxWidth");

        Assert.Contains("link maximum", link.Detail);
        Assert.Contains("device maximum", device.Detail);
        Assert.Null(unknown.Detail);
    }

    [Fact]
    public void TheDevicesOwnMaximumIsAlwaysCalledTheDevicesOwn()
    {
        Assert.Contains("device maximum", Item(Reading(), "pcieDeviceMaxGeneration").Detail);
    }

    [Theory]
    [InlineData("detail luid_0x00000000_0x0001a2b3", "luid_0x00000000_0x0001a2b3")]
    [InlineData("  detail nvml:0  ", "nvml:0")]
    [InlineData("detail adlx:1\r\n", "adlx:1")]
    public void AValidRequestSetsTheTarget(string line, string expected)
    {
        var target = new GpuDetailTarget();

        Assert.True(target.TryRequest(line));
        Assert.Equal(expected, target.Current);
    }

    [Fact]
    public void DetailOffClearsTheTarget()
    {
        var target = new GpuDetailTarget();
        target.TryRequest("detail nvml:0");

        Assert.True(target.TryRequest("detail off"));

        Assert.Null(target.Current);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("detail")]
    [InlineData("detail ")]
    [InlineData("1000")]
    [InlineData("2000")]
    [InlineData("detail a b")]
    [InlineData("detail ../../x")]
    [InlineData("detail nvml:0;calc")]
    [InlineData("DETAIL nvml:0")]
    public void ABadRequestChangesNothing(string? line)
    {
        var target = new GpuDetailTarget();
        target.TryRequest("detail nvml:2");

        Assert.False(target.TryRequest(line));

        Assert.Equal("nvml:2", target.Current);
    }

    [Fact]
    public void AnIdLongerThanTheLimitIsRefused()
    {
        var longId = new string('a', GpuDetailTarget.MaxIdChars + 1);

        Assert.False(GpuDetailTarget.IsValidId(longId));
        Assert.Throws<ArgumentException>(() => GpuDetailTarget.Line(longId));
        Assert.True(GpuDetailTarget.IsValidId(new string('a', GpuDetailTarget.MaxIdChars)));
    }

    [Fact]
    public void TheWireLineIsWhatTheTargetReadsBack()
    {
        var target = new GpuDetailTarget();

        Assert.True(target.TryRequest(GpuDetailTarget.Line(Luid)));
        Assert.Equal(Luid, target.Current);
        Assert.True(target.TryRequest(GpuDetailTarget.Line(null)));
        Assert.Null(target.Current);
    }

    [Fact]
    public void TheCadenceControlIgnoresDetailLinesAndTheTargetIgnoresCadenceLines()
    {
        var cadence = new SensorCadence(SensorCadence.SlowMs);

        Assert.False(cadence.TryRequest("detail nvml:0"));
        Assert.False(cadence.TryRequest("detail off"));
        Assert.Equal(SensorCadence.SlowMs, cadence.ApplyPending());
        Assert.True(cadence.TryRequest("1000"));
        Assert.Equal(SensorCadence.FastMs, cadence.ApplyPending());
    }

    [Fact]
    public void ADetailForTheRightGpuPassesTheCheck()
    {
        Assert.Null(GpuDetailCheck.Reject(Reading(), Luid));
    }

    [Fact]
    public void ADetailOfAnotherSchemaVersionIsRefusedWithTheVersionInTheReason()
    {
        var reason = GpuDetailCheck.Reject(Reading() with { SchemaVersion = "9" }, Luid);

        Assert.NotNull(reason);
        Assert.Contains("version 9", reason);
    }

    [Fact]
    public void ADetailAboutAnotherGpuIsRefused()
    {
        Assert.NotNull(GpuDetailCheck.Reject(Reading("nvml:1"), Luid));
        Assert.NotNull(GpuDetailCheck.Reject(null, Luid));
    }

    [Theory]
    [InlineData(0L, 2000)]
    [InlineData(-1L, 2000)]
    [InlineData(5_000_000L, -1)]
    [InlineData(5_000_000L, 60_001)]
    public void ADetailWithoutATimeOrWithAnImpossiblePeriodIsRefused(long capturedUs, int intervalMs)
    {
        Assert.NotNull(GpuDetailCheck.Reject(Reading(capturedUs: capturedUs, intervalMs: intervalMs), Luid));
    }

    [Fact]
    public void ADetailFromAnUnknownLibraryOrWithAnUnknownScopeIsRefused()
    {
        Assert.NotNull(GpuDetailCheck.Reject(Reading(provider: "other"), Luid));
        Assert.NotNull(GpuDetailCheck.Reject(Reading() with { PcieMaxScope = "everything" }, Luid));
    }

    [Fact]
    public void ATextFarLongerThanAnyReadingIsRefused()
    {
        var long1 = new string('x', GpuDetailReading.MaxTextChars + 1);

        Assert.NotNull(GpuDetailCheck.Reject(Reading() with { Vbios = Value.Ok(long1, Src) }, Luid));
        Assert.NotNull(GpuDetailCheck.Reject(Reading() with { VramType = Value.Ok(long1, Src) }, Luid));
        Assert.Null(GpuDetailCheck.Reject(Reading() with { Vbios = Value.Ok(new string('x', GpuDetailReading.MaxTextChars), Src) }, Luid));
    }

    [Fact]
    public void TheFanSpeedStructIsTwelveBytesAndItsVersionWordSaysSo()
    {
        // nvmlFanSpeedInfo_v1_t: version, fan, speed (three 32-bit words). A wrong size would make the driver refuse it or write past it.
        // Both numbers are written out on purpose: a test that recomputes them with the same formula as the code cannot catch a wrong formula.
        Assert.Equal(12, Marshal.SizeOf<NvmlFanSpeedInfo>());
        Assert.Equal(0, (int)Marshal.OffsetOf<NvmlFanSpeedInfo>(nameof(NvmlFanSpeedInfo.Version)));
        Assert.Equal(4, (int)Marshal.OffsetOf<NvmlFanSpeedInfo>(nameof(NvmlFanSpeedInfo.Fan)));
        Assert.Equal(8, (int)Marshal.OffsetOf<NvmlFanSpeedInfo>(nameof(NvmlFanSpeedInfo.Speed)));
        Assert.Equal(0x0100000Cu, NvmlReader.FanSpeedInfoVersion1);
    }

    [Fact]
    public void TheDeadlineRuleIsTheCpuLiveRule()
    {
        // No deadline: the result stands. A deadline with no reading, or a reading captured after it, is a Timeout. Cancelled decides nothing.
        Assert.Equal(ValueStatus.NotCollected, GpuDetailDeadline.Decide(null, null, ValueStatus.NotCollected, false));
        Assert.Equal(ValueStatus.Timeout, GpuDetailDeadline.Decide(1_000, null, ValueStatus.NotCollected, false));
        Assert.Equal(ValueStatus.Timeout, GpuDetailDeadline.Decide(1_000, Reading(capturedUs: 2_000_000), ValueStatus.Ok, false));
        Assert.Equal(ValueStatus.Ok, GpuDetailDeadline.Decide(9_000, Reading(capturedUs: 2_000_000), ValueStatus.Ok, false));
        Assert.Null(GpuDetailDeadline.Decide(1_000, null, ValueStatus.NotCollected, true));
    }
}
