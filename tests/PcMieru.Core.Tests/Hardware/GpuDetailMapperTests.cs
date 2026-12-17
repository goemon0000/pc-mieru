using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;
using static PcMieru.Core.Tests.Hardware.GpuDetailFixtures;

namespace PcMieru.Core.Tests.Hardware;

public class GpuDetailMapperTests
{
    private static GpuDetailReading Nvml(NvmlLive? live = null, NvmlStatic? fixedValues = null, NvmlDetailExtra? extra = null) =>
        GpuDetailMapper.FromNvml(Luid, live ?? OkLive(), fixedValues ?? OkStatic(), extra ?? OkExtra(), 5_000_000, 2000);

    private static GpuDetailReading Adlx(AdlxDetailRaw? raw = null) => GpuDetailMapper.FromAdlx("adlx:0", raw ?? OkAdlx(), 5_000_000, 2000);

    [Fact]
    public void AnAdlxDetailThatWasTurnedAwayAtTheGateIsATimeoutEverywhereAndNeverAnError()
    {
        var busy = VendorNumber.Failed(SensorMapping.AdlxPreviousReadPending);
        var r = Adlx(new AdlxDetailRaw(busy, busy, busy, busy, busy, busy, busy));

        var items = GpuDetailFields.Items(r).Where(i => i.Status != ValueStatus.Unsupported && i.Status != ValueStatus.NotCollected).ToList();
        Assert.NotEmpty(items);
        Assert.All(items, i =>
        {
            Assert.Equal(ValueStatus.Timeout, i.Status);
            Assert.DoesNotContain("result", i.Detail);
        });
        Assert.DoesNotContain(GpuDetailFields.Items(r), i => i.Status == ValueStatus.Error);
    }

    [Fact]
    public void NvmlNumbersGoIntoTheirOwnFieldsWithTheirSource()
    {
        var r = Nvml();

        Assert.Equal("nvml", r.Provider);
        Assert.Equal(GpuDetailReading.CurrentSchemaVersion, r.SchemaVersion);
        Assert.Equal(Luid, r.GpuId);
        Assert.Equal(5_000_000, r.CapturedMonotonicUs);
        Assert.Equal(4, r.PcieGeneration.Data);
        Assert.Equal(16, r.PcieWidth.Data);
        Assert.Equal(5, r.PcieMaxGeneration.Data);
        Assert.Equal(16, r.PcieMaxWidth.Data);
        Assert.Equal(5, r.PcieDeviceMaxGeneration.Data);
        Assert.Equal(2610, r.GpuClockMhz.Data);
        Assert.Equal(14000, r.MemoryClockMhz.Data);
        Assert.Equal(3_000_000_000L, r.MemoryUsedBytes.Data);
        Assert.Equal(12_000_000_000L, r.MemoryTotalBytes.Data);
        Assert.Equal(61, r.TemperatureC.Data);
        Assert.Equal(250, r.PowerLimitWatts.Data);
        Assert.Equal("98.05.28.00.9b", r.Vbios.Data);
        Assert.StartsWith("nvml:", r.PcieGeneration.Source);
        Assert.Equal("nvml:nvmlDeviceGetTemperature", r.TemperatureC.Source);
    }

    [Fact]
    public void TheNvmlGpuTemperatureIsNeverCopiedIntoTheHotspot()
    {
        var r = Nvml();

        Assert.Equal(61, r.TemperatureC.Data);
        Assert.Equal(ValueStatus.Unsupported, r.HotspotC.Status);
        Assert.False(r.HotspotC.IsOk);
    }

    [Fact]
    public void TheNvmlFanValuesAreTargetsAndTheMeasuredFieldIsUnsupported()
    {
        var r = Nvml();

        Assert.Equal(40, r.FanTargetPercent.Data);
        Assert.Equal(1050, r.FanTargetRpm.Data);
        Assert.Contains("target", r.FanTargetPercent.Detail);
        Assert.Contains("target", r.FanTargetRpm.Detail);
        Assert.Contains("fan 0", r.FanTargetPercent.Detail);
        Assert.Contains("fan 0", r.FanTargetRpm.Detail);
        Assert.Equal(ValueStatus.Unsupported, r.FanMeasuredRpm.Status);
    }

    [Fact]
    public void NvmlPowerIsTheChipOrDriverFigureAndBoardPowerIsNotInventedFromIt()
    {
        var r = Nvml();

        Assert.Equal(180, r.GpuPowerWatts.Data);
        Assert.Equal(ValueStatus.Unsupported, r.BoardPowerWatts.Status);
        Assert.Equal(250, r.PowerLimitWatts.Data);
        Assert.NotEqual(r.GpuPowerWatts.Source, r.PowerLimitWatts.Source);
    }

    [Fact]
    public void NvmlSaysItsPcieMaximumIsTheLinkMaximumAndNeverTheVramType()
    {
        var r = Nvml();

        Assert.Equal(GpuDetailReading.ScopeLink, r.PcieMaxScope);
        Assert.Equal(ValueStatus.Unsupported, r.VramType.Status);
    }

    [Fact]
    public void AMissingNvmlFunctionMakesJustThatFieldUnsupportedWithTheReason()
    {
        var live = OkLive() with { PcieGeneration = VendorNumber.Missing, FanPercent = VendorNumber.Missing };
        var extra = new NvmlDetailExtra(VendorNumber.Missing, VendorNumber.Missing);

        var r = Nvml(live, extra: extra);

        Assert.Equal(ValueStatus.Unsupported, r.PcieGeneration.Status);
        Assert.Contains("does not provide the function", r.PcieGeneration.Detail);
        Assert.Equal(ValueStatus.Unsupported, r.FanTargetPercent.Status);
        Assert.Equal(ValueStatus.Unsupported, r.FanTargetRpm.Status);
        Assert.Equal(ValueStatus.Unsupported, r.PcieDeviceMaxGeneration.Status);
        Assert.Equal(16, r.PcieWidth.Data);
        Assert.Equal(61, r.TemperatureC.Data);
    }

    [Theory]
    [InlineData(3, ValueStatus.Unsupported)]
    [InlineData(4, ValueStatus.Denied)]
    [InlineData(10, ValueStatus.Timeout)]
    [InlineData(15, ValueStatus.Gone)]
    [InlineData(25, ValueStatus.Unsupported)]
    [InlineData(999, ValueStatus.Error)]
    public void EachNvmlReturnCodeBecomesItsStatusAndNeverACarriedNumber(int code, ValueStatus expected)
    {
        var live = OkLive() with { TemperatureC = VendorNumber.Failed(code), PowerW = VendorNumber.Failed(code) };
        var extra = new NvmlDetailExtra(VendorNumber.Failed(code), VendorNumber.Of(5));

        var r = Nvml(live, extra: extra);

        Assert.Equal(expected, r.TemperatureC.Status);
        Assert.Equal(expected, r.GpuPowerWatts.Status);
        Assert.Equal(expected, r.FanTargetRpm.Status);
        Assert.NotNull(r.TemperatureC.Detail);
        Assert.Equal(0.0, r.TemperatureC.Data);
    }

    [Fact]
    public void AnImpossibleNvmlNumberIsAnErrorAndNotShown()
    {
        var live = OkLive() with { TemperatureC = VendorNumber.Of(900), PcieWidth = VendorNumber.Of(0), GraphicsMhz = VendorNumber.Of(double.NaN) };

        var r = Nvml(live);

        Assert.Equal(ValueStatus.Error, r.TemperatureC.Status);
        Assert.Equal(ValueStatus.Error, r.PcieWidth.Status);
        Assert.Equal(ValueStatus.Error, r.GpuClockMhz.Status);
    }

    [Fact]
    public void AVbiosFarLongerThanAnyReadingIsAnErrorNotAText()
    {
        var fixedValues = OkStatic() with { Vbios = VendorText.Of(new string('v', GpuDetailReading.MaxTextChars + 1)) };

        Assert.Equal(ValueStatus.Error, Nvml(fixedValues: fixedValues).Vbios.Status);
    }

    [Fact]
    public void AdlxMeasuredFanGoesIntoTheMeasuredFieldAndTheTargetFieldsAreUnsupported()
    {
        var r = Adlx();

        Assert.Equal("adlx", r.Provider);
        Assert.Equal(1400, r.FanMeasuredRpm.Data);
        Assert.Contains("reported", r.FanMeasuredRpm.Detail);
        Assert.Contains("not confirmed", r.FanMeasuredRpm.Detail);
        Assert.Equal(ValueStatus.Unsupported, r.FanTargetPercent.Status);
        Assert.Equal(ValueStatus.Unsupported, r.FanTargetRpm.Status);
    }

    [Fact]
    public void AdlxBoardPowerAndChipPowerAreSeparateFieldsAndTheLimitIsUnsupported()
    {
        var r = Adlx();

        Assert.Equal(150, r.GpuPowerWatts.Data);
        Assert.Equal(210, r.BoardPowerWatts.Data);
        Assert.NotEqual(r.GpuPowerWatts.Source, r.BoardPowerWatts.Source);
        Assert.Equal(ValueStatus.Unsupported, r.PowerLimitWatts.Status);
    }

    [Fact]
    public void AdlxHotspotIsItsOwnReadingAndTheEdgeTemperatureIsNotCopiedIntoIt()
    {
        var r = Adlx(OkAdlx() with { HotspotC = VendorNumber.Failed(12) });

        Assert.Equal(55, r.TemperatureC.Data);
        Assert.Equal(ValueStatus.Unsupported, r.HotspotC.Status);
        Assert.Equal(72, Adlx().HotspotC.Data);
    }

    [Fact]
    public void AdlxPcieIsUnsupportedWithAnUnknownScopeBecauseItOnlyKnowsTheBusType()
    {
        var r = Adlx();

        Assert.Equal(GpuDetailReading.ScopeUnknown, r.PcieMaxScope);
        Assert.Equal(ValueStatus.Unsupported, r.PcieGeneration.Status);
        Assert.Equal(ValueStatus.Unsupported, r.PcieWidth.Status);
        Assert.Equal(ValueStatus.Unsupported, r.PcieMaxGeneration.Status);
        Assert.Equal(ValueStatus.Unsupported, r.PcieMaxWidth.Status);
        Assert.Equal(ValueStatus.Unsupported, r.PcieDeviceMaxGeneration.Status);
    }

    [Fact]
    public void AdlxVersionTextAndVramTypeAreNotReadUntilTheirLayoutIsConfirmed()
    {
        var r = Adlx();

        Assert.Null(r.Vbios.Data);
        Assert.Null(r.VramType.Data);
        Assert.Equal(ValueStatus.Unsupported, r.Vbios.Status);
        Assert.Equal(ValueStatus.Unsupported, r.VramType.Status);
        Assert.Contains("adlx-abi-unconfirmed", r.Vbios.Detail);
        Assert.Contains("adlx-abi-unconfirmed", r.VramType.Detail);
    }

    [Fact]
    public void AdlxGpuPowerDoesNotClaimToBeTheChipOrTheBoard()
    {
        var r = Adlx();

        Assert.Contains("not known", r.GpuPowerWatts.Detail);
    }

    [Fact]
    public void ADriverThatDoesNotKnowAnAdlxFunctionLeavesOnlyThatFieldUnsupported()
    {
        var r = Adlx(OkAdlx() with { BoardPowerW = VendorNumber.Missing });

        Assert.Equal(ValueStatus.Unsupported, r.BoardPowerWatts.Status);
        Assert.Equal(150, r.GpuPowerWatts.Data);
    }

    [Theory]
    [InlineData(ValueStatus.Error)]
    [InlineData(ValueStatus.Gone)]
    [InlineData(ValueStatus.Timeout)]
    public void AGpuTheLibraryCannotReadGivesTheSameReasonOnEveryField(ValueStatus status)
    {
        var r = GpuDetailMapper.Unavailable(Luid, "adlx", status, "adlx", "library failed", 7, 2000);

        Assert.Equal("adlx", r.Provider);
        var items = GpuDetailFields.Items(r);
        Assert.Equal(GpuDetailFields.Keys.Count, items.Count);
        Assert.All(items, i =>
        {
            Assert.Equal(status, i.Status);
            Assert.Equal("library failed", i.Detail);
        });
    }

    [Fact]
    public void AnUnknownProviderNameIsNotPassedOn()
    {
        Assert.Equal("nvml", GpuDetailMapper.Unavailable(Luid, "evil", ValueStatus.Error, "x", "y", 7, 2000).Provider);
    }

    [Fact]
    public void ChangedSourcesIsEmptyForTheFirstSampleAndForTheSameLibrary()
    {
        var first = Nvml();

        Assert.Empty(GpuDetailMapper.ChangedSources(null, first));
        Assert.Empty(GpuDetailMapper.ChangedSources(first, Nvml()));
    }

    [Fact]
    public void ChangedSourcesNamesTheFieldsWhoseSourceChanged()
    {
        var before = Nvml();
        var after = before with { TemperatureC = Value.Ok(61.0, "nvml:other") };

        var changed = GpuDetailMapper.ChangedSources(before, after);

        Assert.Equal(new[] { "temperatureC" }, changed.ToArray());
    }

    [Fact]
    public void SwitchingFromNvmlToAdlxCutsTheSeriesOfTheSharedFields()
    {
        var changed = GpuDetailMapper.ChangedSources(Nvml(), Adlx());

        Assert.Contains("temperatureC", changed);
        Assert.Contains("gpuClockMhz", changed);
        Assert.Contains("gpuPowerWatts", changed);
        Assert.Contains("fanMeasuredRpm", changed);
    }
}
