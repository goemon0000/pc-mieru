using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;
using static PcMieru.Core.Tests.Hardware.GpuDetailFixtures;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>What IGCL gives goes into the field that says what it is; what it does not give (or gives as "not known") says why; nothing is a guessed zero.</summary>
public class IgclDetailMapperTests
{
    private const string IntelLuid = "luid_0x00000000_0x0001a2b3";

    private static IgclDetailRaw OkRaw() =>
        new(
            PcieGeneration: VendorNumber.Of(3),
            PcieWidth: VendorNumber.Of(8),
            PcieMaxGeneration: VendorNumber.Of(4),
            PcieMaxWidth: VendorNumber.Of(16),
            GpuMhz: VendorNumber.Of(2400),
            MemoryMhz: VendorNumber.Of(2000),
            TemperatureC: VendorNumber.Of(54),
            FanRpm: VendorNumber.Of(1300),
            GpuPowerW: VendorNumber.Of(38.5),
            PowerLimitW: VendorNumber.Of(190),
            VramType: VendorText.Of("GDDR6"),
            MemoryUsedBytes: VendorNumber.Of(2L << 30),
            MemoryTotalBytes: VendorNumber.Of(8L << 30));

    private static GpuDetailReading Map(IgclDetailRaw? raw = null) => GpuDetailMapper.FromIgcl(IntelLuid, raw ?? OkRaw(), 5_000_000, 2000);

    [Fact]
    public void IgclNumbersGoIntoTheirOwnFieldsWithTheirSource()
    {
        var r = Map();

        Assert.Equal("igcl", r.Provider);
        Assert.Equal(IntelLuid, r.GpuId);
        Assert.Equal(3, r.PcieGeneration.Data);
        Assert.Equal(8, r.PcieWidth.Data);
        Assert.Equal(4, r.PcieMaxGeneration.Data);
        Assert.Equal(16, r.PcieMaxWidth.Data);
        Assert.Equal(GpuDetailReading.ScopeDevice, r.PcieMaxScope);
        Assert.Equal(4, r.PcieDeviceMaxGeneration.Data);
        Assert.Equal(2400, r.GpuClockMhz.Data);
        Assert.Equal(2000, r.MemoryClockMhz.Data);
        Assert.Equal("GDDR6", r.VramType.Data);
        Assert.Equal(2L << 30, r.MemoryUsedBytes.Data);
        Assert.Equal(8L << 30, r.MemoryTotalBytes.Data);
        Assert.Equal(54, r.TemperatureC.Data);
        Assert.Equal(1300, r.FanMeasuredRpm.Data);
        // EXPECTATION CHANGED (review F4): the power of the one IGCL domain is not shown as the GPU power (chip or board is not confirmed), whatever the reader gave.
        Assert.Equal(ValueStatus.Unsupported, r.GpuPowerWatts.Status);
        Assert.StartsWith("igcl-power-scope-unconfirmed", r.GpuPowerWatts.Detail);
        Assert.Equal(190, r.PowerLimitWatts.Data);
        Assert.Equal("igcl:ctlPciGetState", r.PcieGeneration.Source);
        Assert.Equal("igcl:ctlPciGetProperties", r.PcieMaxGeneration.Source);
        Assert.Equal("igcl:ctlTemperatureGetState", r.TemperatureC.Source);
    }

    [Fact]
    public void TheRowsIgclDoesNotDocumentAreUnsupportedWithAReasonAndNeverAnInventedNumber()
    {
        var r = Map();

        Assert.Equal(ValueStatus.Unsupported, r.Vbios.Status);
        Assert.StartsWith("igcl-abi-unconfirmed", r.Vbios.Detail);
        Assert.Equal(ValueStatus.Unsupported, r.HotspotC.Status);
        Assert.False(string.IsNullOrWhiteSpace(r.HotspotC.Detail));
        Assert.Equal(ValueStatus.Unsupported, r.BoardPowerWatts.Status);
        Assert.False(string.IsNullOrWhiteSpace(r.BoardPowerWatts.Detail));
        Assert.Equal(ValueStatus.Unsupported, r.FanTargetPercent.Status);
        Assert.Equal(ValueStatus.Unsupported, r.FanTargetRpm.Status);
        Assert.False(string.IsNullOrWhiteSpace(r.FanTargetRpm.Detail));
    }

    [Fact]
    public void TheMeasuredFanFieldSaysFanZeroOnlyAndThatThisIsIgclsCurrentSpeedAndThePowerSaysWhatItDoesNotKnow()
    {
        var r = Map();
        Assert.Contains("fan 0 only", r.FanMeasuredRpm.Detail);
        Assert.Contains("current speed", r.FanMeasuredRpm.Detail);
        Assert.Contains("does not say", r.GpuPowerWatts.Detail);
    }

    [Theory]
    [InlineData(IgclResult.InsufficientPermissions, ValueStatus.Denied)]
    [InlineData(IgclResult.UnsupportedVersion, ValueStatus.Unsupported)]
    [InlineData(IgclResult.InvalidSize, ValueStatus.Unsupported)]
    [InlineData(IgclResult.UnsupportedSize, ValueStatus.Unsupported)]
    [InlineData(IgclResult.UnsupportedFeature, ValueStatus.Unsupported)]
    [InlineData(IgclResult.NotImplemented, ValueStatus.Unsupported)]
    [InlineData(IgclResult.WaitTimeout, ValueStatus.Timeout)]
    [InlineData(IgclResult.DeviceLost, ValueStatus.Gone)]
    [InlineData(IgclResult.DeviceUnavailable, ValueStatus.Error)]
    [InlineData(IgclResult.InvalidNullPointer, ValueStatus.Error)]
    [InlineData(SensorMapping.FunctionMissing, ValueStatus.Unsupported)]
    public void AFailedCallIsShownWithItsStatusAndNeverAsZero(int code, ValueStatus expected)
    {
        var raw = OkRaw() with { TemperatureC = VendorNumber.Failed(code), GpuMhz = VendorNumber.Failed(code), PcieWidth = VendorNumber.Failed(code) };
        var r = Map(raw);

        Assert.Equal(expected, r.TemperatureC.Status);
        Assert.Equal(expected, r.GpuClockMhz.Status);
        Assert.Equal(expected, r.PcieWidth.Status);
        Assert.False(r.TemperatureC.IsOk);
        Assert.False(string.IsNullOrWhiteSpace(r.TemperatureC.Detail));
        // The other rows are untouched by it.
        Assert.Equal(2000, r.MemoryClockMhz.Data);
    }

    [Fact]
    public void ThePermissionErrorSaysSoWithItsHexCode()
    {
        var r = Map(OkRaw() with { FanRpm = VendorNumber.Failed(IgclResult.InsufficientPermissions) });
        Assert.Equal(ValueStatus.Denied, r.FanMeasuredRpm.Status);
        Assert.Contains("0x40000006", r.FanMeasuredRpm.Detail);
        Assert.Contains("no permission", r.FanMeasuredRpm.Detail);
    }

    [Theory]
    [InlineData(IgclResult.UnsupportedVersion, "structure version")]
    [InlineData(IgclResult.InvalidSize, "structure size")]
    [InlineData(IgclResult.UnsupportedSize, "structure size")]
    public void AWrongVersionOrSizeIsUnsupportedWithTheReasonAndNotAGuess(int code, string expectedText)
    {
        var r = Map(OkRaw() with { MemoryUsedBytes = VendorNumber.Failed(code), MemoryTotalBytes = VendorNumber.Failed(code) });
        Assert.Equal(ValueStatus.Unsupported, r.MemoryUsedBytes.Status);
        Assert.Equal(ValueStatus.Unsupported, r.MemoryTotalBytes.Status);
        Assert.Contains(expectedText, r.MemoryUsedBytes.Detail);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(-273.0)]
    public void ADriversOwnNotKnownIsUnsupportedForLinkClockAndFanButATemperatureBelowZeroIsJustANumber(double negative)
    {
        var raw = OkRaw() with
        {
            PcieGeneration = VendorNumber.Of(negative),
            PcieWidth = VendorNumber.Of(negative),
            PcieMaxGeneration = VendorNumber.Of(negative),
            PcieMaxWidth = VendorNumber.Of(negative),
            GpuMhz = VendorNumber.Of(negative),
            MemoryMhz = VendorNumber.Of(negative),
            FanRpm = VendorNumber.Of(negative),
        };
        var r = Map(raw);

        foreach (var v in new[] { r.PcieGeneration.Status, r.PcieWidth.Status, r.PcieMaxGeneration.Status, r.PcieMaxWidth.Status, r.PcieDeviceMaxGeneration.Status, r.GpuClockMhz.Status, r.MemoryClockMhz.Status, r.FanMeasuredRpm.Status })
        {
            Assert.Equal(ValueStatus.Unsupported, v);
        }

        Assert.Contains("not known", r.GpuClockMhz.Detail);
        Assert.Equal(ValueStatus.Ok, Map(OkRaw() with { TemperatureC = VendorNumber.Of(-5) }).TemperatureC.Status);
    }

    [Fact]
    public void ImplausibleNumbersAreErrorsNotValues()
    {
        var raw = OkRaw() with { TemperatureC = VendorNumber.Of(900), GpuMhz = VendorNumber.Of(1e9), PcieWidth = VendorNumber.Of(99) };
        var r = Map(raw);
        Assert.Equal(ValueStatus.Error, r.TemperatureC.Status);
        Assert.Equal(ValueStatus.Error, r.GpuClockMhz.Status);
        Assert.Equal(ValueStatus.Error, r.PcieWidth.Status);
    }

    [Fact]
    public void SharedSystemMemoryIsNotShownAsVideoMemory()
    {
        var raw = OkRaw() with
        {
            VramType = VendorText.Failed(IgclResult.SharedSystemMemory),
            MemoryUsedBytes = VendorNumber.Failed(IgclResult.SharedSystemMemory),
            MemoryTotalBytes = VendorNumber.Failed(IgclResult.SharedSystemMemory),
        };
        var r = Map(raw);
        Assert.Equal(ValueStatus.Unsupported, r.VramType.Status);
        Assert.Equal(ValueStatus.Unsupported, r.MemoryUsedBytes.Status);
        Assert.Equal(ValueStatus.Unsupported, r.MemoryTotalBytes.Status);
        Assert.Contains("shared system memory", r.MemoryTotalBytes.Detail);
    }

    [Fact]
    public void MoreThanOneMemoryModuleOrPowerDomainIsUnsupportedNotSummedOrPicked()
    {
        var raw = OkRaw() with
        {
            MemoryUsedBytes = VendorNumber.Failed(IgclResult.MoreThanOneListed),
            MemoryTotalBytes = VendorNumber.Failed(IgclResult.MoreThanOneListed),
            PowerLimitW = VendorNumber.Failed(IgclResult.MoreThanOneListed),
            VramType = VendorText.Failed(IgclResult.MoreThanOneListed),
        };
        var r = Map(raw);
        Assert.Equal(ValueStatus.Unsupported, r.MemoryTotalBytes.Status);
        Assert.Equal(ValueStatus.Unsupported, r.GpuPowerWatts.Status);
        Assert.Equal(ValueStatus.Unsupported, r.PowerLimitWatts.Status);
        Assert.Equal(ValueStatus.Unsupported, r.VramType.Status);
        Assert.Contains("more than one", r.PowerLimitWatts.Detail);
    }

    [Fact]
    public void AGpuWithNoFanOrPowerDomainSaysNoneIsListed()
    {
        var raw = OkRaw() with { FanRpm = VendorNumber.Failed(IgclResult.NoneListed), PowerLimitW = VendorNumber.Failed(IgclResult.NoneListed) };
        var r = Map(raw);
        Assert.Equal(ValueStatus.Unsupported, r.FanMeasuredRpm.Status);
        Assert.Equal(ValueStatus.Unsupported, r.GpuPowerWatts.Status);
        Assert.Contains("lists none", r.FanMeasuredRpm.Detail);
    }

    // EXPECTATION CHANGED (review F4): this test used to expect NotCollected / Error / a watts value from the energy counter. The one IGCL power domain
    // is not confirmed to be the chip or the board, so no power is shown as the GPU power, whatever the reader reports.
    [Fact]
    public void NoPowerIsShownAsTheGpuPowerWhateverTheReaderReports()
    {
        foreach (var power in new[] { VendorNumber.Of(38.5), VendorNumber.Failed(IgclResult.NeedsTwoSamples), VendorNumber.Failed(IgclResult.PowerWindowRejected), VendorNumber.Missing })
        {
            var r = Map(OkRaw() with { GpuPowerW = power });
            Assert.Equal(ValueStatus.Unsupported, r.GpuPowerWatts.Status);
            Assert.StartsWith("igcl-power-scope-unconfirmed", r.GpuPowerWatts.Detail);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void APcieLinkOfZeroOrLessIsUnknownNotAnOutOfRangeError(int value)
    {
        var raw = OkRaw() with
        {
            PcieGeneration = VendorNumber.Of(value),
            PcieWidth = VendorNumber.Of(value),
            PcieMaxGeneration = VendorNumber.Of(value),
            PcieMaxWidth = VendorNumber.Of(value),
        };
        var r = Map(raw);
        Assert.Equal(ValueStatus.Unsupported, r.PcieGeneration.Status);
        Assert.Equal(ValueStatus.Unsupported, r.PcieWidth.Status);
        Assert.Equal(ValueStatus.Unsupported, r.PcieMaxGeneration.Status);
        Assert.Equal(ValueStatus.Unsupported, r.PcieMaxWidth.Status);
        Assert.Contains("not known", r.PcieWidth.Detail);
        Assert.Equal(ValueStatus.Error, Map(OkRaw() with { PcieWidth = VendorNumber.Of(99) }).PcieWidth.Status);
    }

    [Fact]
    public void ADisabledSustainedLimitSaysDisabledNotUnknown()
    {
        var r = Map(OkRaw() with { PowerLimitW = VendorNumber.Failed(IgclResult.LimitDisabled) });
        Assert.Equal(ValueStatus.Unsupported, r.PowerLimitWatts.Status);
        Assert.Contains("disabled", r.PowerLimitWatts.Detail);
        Assert.DoesNotContain("not known", r.PowerLimitWatts.Detail);
    }

    [Fact]
    public void ThisAppsOwnCodesAreNeverWrittenAsAnIntelResult()
    {
        foreach (var code in new[] { IgclResult.NoneListed, IgclResult.MoreThanOneListed, IgclResult.NeedsTwoSamples, IgclResult.SharedSystemMemory, IgclResult.PowerWindowRejected, IgclResult.ValueUnknown, IgclResult.LimitDisabled })
        {
            var text = SensorMapping.Describe(VendorApi.Igcl, code);
            Assert.StartsWith("IGCL: ", text);
            Assert.DoesNotContain("0x", text);
            Assert.DoesNotContain("result", text);
        }
    }

    [Fact]
    public void ADetailOfIgclRoundTripsThroughTheFrameJsonWithEveryStatus()
    {
        var raw = OkRaw() with
        {
            MemoryUsedBytes = VendorNumber.Failed(IgclResult.SharedSystemMemory),
            PowerLimitW = VendorNumber.Failed(IgclResult.LimitDisabled),
            FanRpm = VendorNumber.Failed(IgclResult.InsufficientPermissions),
        };
        var detail = Map(raw);
        var frame = SensorFixtures.Frame(1, 7, 2000, SensorFixtures.Reading(IntelLuid)) with { Detail = detail };
        var line = SensorFixtures.Serialize(frame);

        Assert.True(SensorFrameParser.TryParse(line, out var parsed, out var error), error);
        var back = Assert.IsType<GpuDetailReading>(parsed!.Detail);
        Assert.Equal("igcl", back.Provider);
        Assert.Equal(GpuDetailReading.ScopeDevice, back.PcieMaxScope);
        Assert.Equal(3, back.PcieGeneration.Data);
        Assert.Equal("GDDR6", back.VramType.Data);
        Assert.Equal(ValueStatus.Unsupported, back.MemoryUsedBytes.Status);
        Assert.Equal(ValueStatus.Unsupported, back.GpuPowerWatts.Status);
        Assert.StartsWith("igcl-power-scope-unconfirmed", back.GpuPowerWatts.Detail);
        Assert.Equal(ValueStatus.Unsupported, back.PowerLimitWatts.Status);
        Assert.Contains("disabled", back.PowerLimitWatts.Detail);
        Assert.Equal(ValueStatus.Denied, back.FanMeasuredRpm.Status);
        Assert.Contains("0x40000006", back.FanMeasuredRpm.Detail);
        Assert.Equal(detail.Vbios.Detail, back.Vbios.Detail);
        Assert.Null(GpuDetailCheck.Reject(back, IntelLuid));
    }

    [Fact]
    public void TheCheckAcceptsTheIgclProviderAndStillRefusesAnyOther()
    {
        Assert.Null(GpuDetailCheck.Reject(Map(), IntelLuid));
        Assert.NotNull(GpuDetailCheck.Reject(Map() with { Provider = "level-zero" }, IntelLuid));
        Assert.NotNull(GpuDetailCheck.Reject(Map(), "luid_0x00000000_0x00000001"));
    }

    [Fact]
    public void AnUnavailableIntelDetailKeepsItsProviderAndSaysTheSameReasonEverywhere()
    {
        var r = GpuDetailMapper.Unavailable(IntelLuid, "igcl", ValueStatus.Unsupported, "igcl", "ControlLib.dll was not found (no Intel driver)", 5_000_000, 2000);
        Assert.Equal("igcl", r.Provider);
        Assert.Null(GpuDetailCheck.Reject(r, IntelLuid));
        foreach (var item in GpuDetailFields.Items(r))
        {
            Assert.Equal(ValueStatus.Unsupported, item.Status);
            Assert.Equal("ControlLib.dll was not found (no Intel driver)", item.Detail);
            Assert.Null(item.Number);
        }
    }

    [Fact]
    public void ASourceThatChangesBetweenNvmlAndIgclIsReportedAsChanged()
    {
        var nvml = GpuDetailMapper.FromNvml(IntelLuid, OkLive(), OkStatic(), OkExtra(), 5_000_000, 2000);
        var changed = GpuDetailMapper.ChangedSources(nvml, Map());
        Assert.Contains("temperatureC", changed);
        Assert.Contains("gpuClockMhz", changed);
    }
}
