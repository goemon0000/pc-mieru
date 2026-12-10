using System.Runtime.InteropServices;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>
/// Pins the IGCL ABI to the literals worked out from Intel's header (commit 52c15725b52e372ca53a9896976cf08f47a39053). A change to any number
/// here has to come with a new reading of the header; never adjust one to make a test pass.
/// </summary>
public class IgclAbiTests
{
    [Fact]
    public void TheHeaderIsPinnedByCommitAndHash()
    {
        Assert.Equal("github.com/intel/drivers.gpu.control-library", IgclAbi.HeaderRepository);
        Assert.Equal("52c15725b52e372ca53a9896976cf08f47a39053", IgclAbi.HeaderCommit);
        Assert.Equal("8a60349ac2c5cbbc24dcfd68529881c07bff4ccc28327a4ea4221e807af37c26", IgclAbi.HeaderSha256);
        Assert.Equal("ControlLib.dll", IgclAbi.LibraryName);
    }

    [Fact]
    public void TheAppVersionIsMakeVersion1_1AndNoLevelZeroFlagIsAsked()
    {
        // CTL_MAKE_VERSION(1, 1) = (1 << 16) | 1.
        Assert.Equal(0x00010001u, IgclAbi.AppVersion);
        // EXPECTATION CHANGED (review F3): was 0. The header says CTL_INIT_FLAG_USE_LEVEL_ZERO (bit 0) is "usually required for telemetry", and Intel's sample sets it. Only bit 0.
        Assert.Equal(1u, IgclAbi.InitFlags);
        Assert.Equal((byte)0, IgclAbi.InitArgsVersion);
        Assert.Equal((byte)2, IgclAbi.DevicePropertiesVersion);
        Assert.Equal((byte)0, IgclAbi.StructVersion);
        Assert.Equal(0x8086u, IgclAbi.IntelVendorId);
        Assert.Equal(8, IgclAbi.DeviceIdSize);
    }

    [Fact]
    public void EveryStructSizeIsTheHeaderSize()
    {
        Assert.Equal(36, Marshal.SizeOf<CtlInitArgs>());
        Assert.Equal(320, Marshal.SizeOf<CtlDeviceAdapterProperties>());
        Assert.Equal(64, Marshal.SizeOf<CtlPciProperties>());
        Assert.Equal(32, Marshal.SizeOf<CtlPciState>());
        Assert.Equal(32, Marshal.SizeOf<CtlMemProperties>());
        Assert.Equal(24, Marshal.SizeOf<CtlMemState>());
        Assert.Equal(24, Marshal.SizeOf<CtlTempProperties>());
        Assert.Equal(32, Marshal.SizeOf<CtlFreqProperties>());
        Assert.Equal(56, Marshal.SizeOf<CtlFreqState>());
        Assert.Equal(24, Marshal.SizeOf<CtlPowerEnergyCounter>());
        Assert.Equal(36, Marshal.SizeOf<CtlPowerLimits>());

        // The constants the reader puts in each Size field are the same numbers.
        Assert.Equal(36, IgclAbi.InitArgsSize);
        Assert.Equal(320, IgclAbi.DevicePropertiesSize);
        Assert.Equal(64, IgclAbi.PciPropertiesSize);
        Assert.Equal(32, IgclAbi.PciStateSize);
        Assert.Equal(32, IgclAbi.MemPropertiesSize);
        Assert.Equal(24, IgclAbi.MemStateSize);
        Assert.Equal(24, IgclAbi.TempPropertiesSize);
        Assert.Equal(32, IgclAbi.FreqPropertiesSize);
        Assert.Equal(56, IgclAbi.FreqStateSize);
        Assert.Equal(24, IgclAbi.EnergyCounterSize);
        Assert.Equal(36, IgclAbi.PowerLimitsSize);
    }

    private static int Off<T>(string field) => (int)Marshal.OffsetOf<T>(field);

    [Fact]
    public void InitArgsOffsetsAreTheHeaderOffsets()
    {
        Assert.Equal(0, Off<CtlInitArgs>(nameof(CtlInitArgs.Size)));
        Assert.Equal(4, Off<CtlInitArgs>(nameof(CtlInitArgs.Version)));
        Assert.Equal(8, Off<CtlInitArgs>(nameof(CtlInitArgs.AppVersion)));
        Assert.Equal(12, Off<CtlInitArgs>(nameof(CtlInitArgs.Flags)));
        Assert.Equal(16, Off<CtlInitArgs>(nameof(CtlInitArgs.SupportedVersion)));
        Assert.Equal(20, Off<CtlInitArgs>(nameof(CtlInitArgs.UidData1)));
        Assert.Equal(24, Off<CtlInitArgs>(nameof(CtlInitArgs.UidData2)));
        Assert.Equal(26, Off<CtlInitArgs>(nameof(CtlInitArgs.UidData3)));
        Assert.Equal(28, Off<CtlInitArgs>(nameof(CtlInitArgs.UidData4Low)));
        Assert.Equal(32, Off<CtlInitArgs>(nameof(CtlInitArgs.UidData4High)));
    }

    [Fact]
    public void DeviceAdapterPropertiesOffsetsAreTheHeaderOffsets()
    {
        Assert.Equal(0, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.Size)));
        Assert.Equal(4, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.Version)));
        Assert.Equal(8, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.DeviceId)));
        Assert.Equal(16, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.DeviceIdSize)));
        Assert.Equal(20, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.DeviceType)));
        Assert.Equal(24, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.SupportedSubfunctionFlags)));
        Assert.Equal(32, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.DriverVersion)));
        Assert.Equal(64, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.PciVendorId)));
        Assert.Equal(68, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.PciDeviceId)));
        Assert.Equal(72, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.RevId)));
        Assert.Equal(188, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.GraphicsAdapterProperties)));
        Assert.Equal(196, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.PciSubsysId)));
        Assert.Equal(198, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.PciSubsysVendorId)));
        Assert.Equal(200, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.AdapterBus)));
        Assert.Equal(201, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.AdapterDevice)));
        Assert.Equal(202, Off<CtlDeviceAdapterProperties>(nameof(CtlDeviceAdapterProperties.AdapterFunction)));
    }

    [Fact]
    public void PciOffsetsAreTheHeaderOffsets()
    {
        // ctl_pci_properties_t: address {Size, Version, domain, bus, device, function} at 8, maxSpeed {Size, Version, gen, width, maxBandwidth} at 32.
        Assert.Equal(16, Off<CtlPciProperties>(nameof(CtlPciProperties.Domain)));
        Assert.Equal(20, Off<CtlPciProperties>(nameof(CtlPciProperties.Bus)));
        Assert.Equal(24, Off<CtlPciProperties>(nameof(CtlPciProperties.Device)));
        Assert.Equal(28, Off<CtlPciProperties>(nameof(CtlPciProperties.Function)));
        Assert.Equal(40, Off<CtlPciProperties>(nameof(CtlPciProperties.MaxGen)));
        Assert.Equal(44, Off<CtlPciProperties>(nameof(CtlPciProperties.MaxWidth)));
        Assert.Equal(48, Off<CtlPciProperties>(nameof(CtlPciProperties.MaxBandwidth)));
        Assert.Equal(56, Off<CtlPciProperties>(nameof(CtlPciProperties.ResizableBarSupported)));
        Assert.Equal(57, Off<CtlPciProperties>(nameof(CtlPciProperties.ResizableBarEnabled)));

        // ctl_pci_state_t: speed {Size, Version, gen, width, maxBandwidth} at 8.
        Assert.Equal(16, Off<CtlPciState>(nameof(CtlPciState.Gen)));
        Assert.Equal(20, Off<CtlPciState>(nameof(CtlPciState.Width)));
        Assert.Equal(24, Off<CtlPciState>(nameof(CtlPciState.MaxBandwidth)));
    }

    [Fact]
    public void MemoryTemperatureFrequencyAndPowerOffsetsAreTheHeaderOffsets()
    {
        Assert.Equal(8, Off<CtlMemProperties>(nameof(CtlMemProperties.Type)));
        Assert.Equal(12, Off<CtlMemProperties>(nameof(CtlMemProperties.Location)));
        Assert.Equal(16, Off<CtlMemProperties>(nameof(CtlMemProperties.PhysicalSize)));
        Assert.Equal(24, Off<CtlMemProperties>(nameof(CtlMemProperties.BusWidth)));
        Assert.Equal(28, Off<CtlMemProperties>(nameof(CtlMemProperties.NumChannels)));

        Assert.Equal(8, Off<CtlMemState>(nameof(CtlMemState.Free)));
        Assert.Equal(16, Off<CtlMemState>(nameof(CtlMemState.TotalSize)));

        Assert.Equal(8, Off<CtlTempProperties>(nameof(CtlTempProperties.Type)));
        Assert.Equal(16, Off<CtlTempProperties>(nameof(CtlTempProperties.MaxTemperature)));

        Assert.Equal(8, Off<CtlFreqProperties>(nameof(CtlFreqProperties.Type)));
        Assert.Equal(12, Off<CtlFreqProperties>(nameof(CtlFreqProperties.CanControl)));
        Assert.Equal(16, Off<CtlFreqProperties>(nameof(CtlFreqProperties.Min)));
        Assert.Equal(24, Off<CtlFreqProperties>(nameof(CtlFreqProperties.Max)));

        Assert.Equal(8, Off<CtlFreqState>(nameof(CtlFreqState.CurrentVoltage)));
        Assert.Equal(16, Off<CtlFreqState>(nameof(CtlFreqState.Request)));
        Assert.Equal(24, Off<CtlFreqState>(nameof(CtlFreqState.Tdp)));
        Assert.Equal(32, Off<CtlFreqState>(nameof(CtlFreqState.Efficient)));
        Assert.Equal(40, Off<CtlFreqState>(nameof(CtlFreqState.Actual)));
        Assert.Equal(48, Off<CtlFreqState>(nameof(CtlFreqState.ThrottleReasons)));

        Assert.Equal(8, Off<CtlPowerEnergyCounter>(nameof(CtlPowerEnergyCounter.Energy)));
        Assert.Equal(16, Off<CtlPowerEnergyCounter>(nameof(CtlPowerEnergyCounter.Timestamp)));

        Assert.Equal(8, Off<CtlPowerLimits>(nameof(CtlPowerLimits.SustainedEnabled)));
        Assert.Equal(12, Off<CtlPowerLimits>(nameof(CtlPowerLimits.SustainedPowerMilliwatts)));
        Assert.Equal(16, Off<CtlPowerLimits>(nameof(CtlPowerLimits.SustainedIntervalMilliseconds)));
        Assert.Equal(20, Off<CtlPowerLimits>(nameof(CtlPowerLimits.BurstEnabled)));
        Assert.Equal(24, Off<CtlPowerLimits>(nameof(CtlPowerLimits.BurstPowerMilliwatts)));
        Assert.Equal(28, Off<CtlPowerLimits>(nameof(CtlPowerLimits.PeakPowerAcMilliwatts)));
        Assert.Equal(32, Off<CtlPowerLimits>(nameof(CtlPowerLimits.PeakPowerDcMilliwatts)));
    }

    [Fact]
    public void TheEnumValuesAreTheHeaderValues()
    {
        Assert.Equal(1u, IgclAbi.DeviceTypeGraphics);
        Assert.Equal(1u, IgclAbi.AdapterFlagIntegrated);
        Assert.Equal(1, IgclAbi.TempSensorGpu);
        Assert.Equal(0, IgclAbi.FreqDomainGpu);
        Assert.Equal(1, IgclAbi.FreqDomainMemory);
        Assert.Equal(0, IgclAbi.FanUnitsRpm);
        Assert.Equal(1, IgclAbi.FanUnitsPercent);
        Assert.Equal(0, IgclAbi.MemLocationSystem);
        Assert.Equal(1, IgclAbi.MemLocationDevice);
    }

    [Fact]
    public void TheResultCodesAreTheHeaderValues()
    {
        Assert.Equal(0, IgclResult.Success);
        Assert.Equal(0x40000003, IgclResult.DeviceLost);
        Assert.Equal(0x40000006, IgclResult.InsufficientPermissions);
        Assert.Equal(0x40000009, IgclResult.UnsupportedVersion);
        Assert.Equal(0x4000000a, IgclResult.UnsupportedFeature);
        Assert.Equal(0x4000000f, IgclResult.InvalidSize);
        Assert.Equal(0x40000010, IgclResult.UnsupportedSize);
        Assert.Equal(0x40000015, IgclResult.NotImplemented);
        Assert.Equal(0x40000019, IgclResult.ZeLoader);
        Assert.Equal(0x4000001e, IgclResult.WaitTimeout);
        Assert.Equal(0x40000027, IgclResult.DeviceUnavailable);
        Assert.True(IgclResult.IsSuccess(0));
        Assert.False(IgclResult.IsSuccess(1));
    }

    [Theory]
    [InlineData(0, ValueStatus.Ok)]
    [InlineData(SensorMapping.FunctionMissing, ValueStatus.Unsupported)]
    [InlineData(0x40000009, ValueStatus.Unsupported)]
    [InlineData(0x4000000a, ValueStatus.Unsupported)]
    [InlineData(0x4000000f, ValueStatus.Unsupported)]
    [InlineData(0x40000010, ValueStatus.Unsupported)]
    [InlineData(0x40000015, ValueStatus.Unsupported)]
    [InlineData(0x40000019, ValueStatus.Unsupported)]
    [InlineData(0x40000006, ValueStatus.Denied)]
    [InlineData(0x4000001e, ValueStatus.Timeout)]
    [InlineData(0x40000003, ValueStatus.Gone)]
    [InlineData(0x40000027, ValueStatus.Error)]
    [InlineData(0x4000FFFF, ValueStatus.Error)]
    [InlineData(1, ValueStatus.Error)]
    [InlineData(-8, ValueStatus.Unsupported)]
    public void IgclResultCodesBecomeStatuses(int code, ValueStatus expected) =>
        Assert.Equal(expected, SensorMapping.StatusOf(VendorApi.Igcl, code));

    [Fact]
    public void IgclDescriptionsNameTheLibraryAndWriteTheCodeInHex()
    {
        Assert.Equal("IGCL result 0x40000006 (no permission)", SensorMapping.Describe(VendorApi.Igcl, IgclResult.InsufficientPermissions));
        Assert.Equal("IGCL result 0x40000123", SensorMapping.Describe(VendorApi.Igcl, 0x40000123));
        Assert.Equal("this driver does not provide the function", SensorMapping.Describe(VendorApi.Igcl, SensorMapping.FunctionMissing));
    }

    [Fact]
    public void AnIgclFailureNeverCarriesTheNumber()
    {
        var v = SensorMapping.Number(VendorApi.Igcl, 0, IgclResult.UnsupportedFeature, "igcl:test", 0, 100);
        Assert.Equal(ValueStatus.Unsupported, v.Status);
        Assert.False(v.IsOk);
        Assert.Contains("IGCL result 0x4000000a", v.Detail);
    }
}
