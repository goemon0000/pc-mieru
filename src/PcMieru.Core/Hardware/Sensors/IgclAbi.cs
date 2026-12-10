using System.Runtime.InteropServices;

namespace PcMieru.Core.Hardware.Sensors;

// Intel Graphics Control Library (IGCL), the ABI this app speaks. Everything in this file is copied from Intel's public header and from nothing
// else; a value the header does not document is not here and is not called (it is reported "igcl-abi-unconfirmed" instead).
//
//   Header   : https://github.com/intel/drivers.gpu.control-library  include/igcl_api.h
//   Commit   : 52c15725b52e372ca53a9896976cf08f47a39053  ("Updated version to v306", 2026-10-28)
//   SHA-256  : 8a60349ac2c5cbbc24dcfd68529881c07bff4ccc28327a4ea4221e807af37c26  (igcl_api.h, 508441 bytes)
//   There is no recent release tag (the repository's only tags are Ver1.0, Doc_Ver1.0 and Code_Ver1.0 from 2022), so the commit is the pin.
//   CTL_IMPL_MAJOR_VERSION 1, CTL_IMPL_MINOR_VERSION 1; CTL_MAKE_VERSION(maj,min) = (maj << 16) | (min & 0xffff), so the app version is 0x00010001.
//
// Layout rules used below (x64, the only platform ControlLib.dll is shipped for): every struct starts with "uint32_t Size; uint8_t Version;" and
// its other fields follow the C rules (an enum is 4 bytes, a C "bool" is 1 byte, a 64-bit field is 8-aligned). The structs below say their
// offsets explicitly so a test can compare them with the numbers worked out from the header, and every struct is passed with Size = its sizeof,
// exactly as Intel's own sample (Samples/Telemetry_Samples/Sample_TelemetryAPP.cpp) does. All calls are __cdecl (the x64 convention is one).

/// <summary>The header's numbers, pinned. A change here means the header changed and the layouts must be read again.</summary>
internal static class IgclAbi
{
    public const string HeaderRepository = "github.com/intel/drivers.gpu.control-library";

    public const string HeaderCommit = "52c15725b52e372ca53a9896976cf08f47a39053";

    public const string HeaderSha256 = "8a60349ac2c5cbbc24dcfd68529881c07bff4ccc28327a4ea4221e807af37c26";

    /// <summary>The one library name, loaded from the Windows system directory only (see <see cref="IgclPath"/>).</summary>
    public const string LibraryName = "ControlLib.dll";

    /// <summary>CTL_MAKE_VERSION(1, 1): the version of the API this app was written against. Intel's own wrapper refuses an app major version above 1.</summary>
    public const uint AppVersion = (1u << 16) | 1u;

    /// <summary>
    /// ctl_init_args_t.flags = CTL_INIT_FLAG_USE_LEVEL_ZERO (bit 0). The pinned header says of it: "Use Level0 or not. This is usually required for
    /// telemetry, performance, frequency related APIs", and Intel's telemetry sample passes it, so it is set (it was 0 before the stage-5 review).
    /// The flag makes ControlLib itself load Intel's Level Zero loader; that search is ControlLib's own (this app cannot pin it) and is the
    /// vendor-sanctioned path. The app still loads ControlLib.dll only by its absolute system-directory path. IGSC_FUL (bit 1, firmware update) is not set.
    /// If ctlInit fails with the flag (for example CTL_RESULT_ERROR_ZE_LOADER, no Level Zero on this PC), nothing is read and the reason says so: the app
    /// does not retry without the flag and never fills a value in. Whether every call answers on real Intel hardware is still to be confirmed there.
    /// </summary>
    public const uint InitFlags = 1;

    /// <summary>ctl_init_args_t.Version, as the sample sets it.</summary>
    public const byte InitArgsVersion = 0;

    /// <summary>ctl_device_adapter_properties_t.Version the app asks for: 2 is the lowest that has adapter_bdf ("Supported only for Version &gt; 1"). Not 3 (num_xe_cores is not read).</summary>
    public const byte DevicePropertiesVersion = 2;

    /// <summary>Version of every other struct, as the sample sets it.</summary>
    public const byte StructVersion = 0;

    public const uint IntelVendorId = 0x8086;

    // The sizes of the structs, from the header (x64).
    public const int InitArgsSize = 36;
    public const int DevicePropertiesSize = 320;
    public const int PciPropertiesSize = 64;
    public const int PciStateSize = 32;
    public const int MemPropertiesSize = 32;
    public const int MemStateSize = 24;
    public const int TempPropertiesSize = 24;
    public const int FreqPropertiesSize = 32;
    public const int FreqStateSize = 56;
    public const int EnergyCounterSize = 24;
    public const int PowerLimitsSize = 36;

    /// <summary>The LUID in ctl_device_adapter_properties_t.pDeviceID is a Windows LUID: 8 bytes (LowPart u32, HighPart i32). The header says only "OS specific Device ID"; the size comes from Intel's guide and sample.</summary>
    public const int DeviceIdSize = 8;

    /// <summary>Our own caps: never read more handles than this from one enumeration, whatever count the driver returns.</summary>
    public const int MaxDevices = 16;

    public const int MaxHandlesPerKind = 16;

    // ctl_device_type_t
    public const uint DeviceTypeGraphics = 1;

    // ctl_adapter_properties_flags_t
    public const uint AdapterFlagIntegrated = 1;

    // ctl_temp_sensors_t
    public const int TempSensorGlobal = 0;
    public const int TempSensorGpu = 1;
    public const int TempSensorMemory = 2;

    // ctl_freq_domain_t
    public const int FreqDomainGpu = 0;
    public const int FreqDomainMemory = 1;
    public const int FreqDomainMedia = 2;

    // ctl_fan_speed_units_t
    public const int FanUnitsRpm = 0;
    public const int FanUnitsPercent = 1;

    // ctl_mem_loc_t
    public const int MemLocationSystem = 0;
    public const int MemLocationDevice = 1;

    /// <summary>The structs are laid out for x64. Anything else is refused, not guessed.</summary>
    public static bool ProcessIsSupported => Environment.Is64BitProcess && IntPtr.Size == 8;

    /// <summary>The reason text for everything that is not read because its layout or meaning is not confirmed from the header.</summary>
    public const string AbiUnconfirmed = "igcl-abi-unconfirmed: the IGCL call or meaning for this value is not confirmed by Intel's header, so it is not made";
}

/// <summary>ctl_result_t (the 4-byte result of every IGCL call). Only codes the header documents.</summary>
internal static class IgclResult
{
    public const int Success = 0x00000000;
    public const int NotInitialized = 0x40000001;
    public const int AlreadyInitialized = 0x40000002;
    public const int DeviceLost = 0x40000003;
    public const int OutOfHostMemory = 0x40000004;
    public const int OutOfDeviceMemory = 0x40000005;
    public const int InsufficientPermissions = 0x40000006;
    public const int NotAvailable = 0x40000007;
    public const int Uninitialized = 0x40000008;
    public const int UnsupportedVersion = 0x40000009;
    public const int UnsupportedFeature = 0x4000000a;
    public const int InvalidArgument = 0x4000000b;
    public const int InvalidApiHandle = 0x4000000c;
    public const int InvalidNullHandle = 0x4000000d;
    public const int InvalidNullPointer = 0x4000000e;
    public const int InvalidSize = 0x4000000f;
    public const int UnsupportedSize = 0x40000010;
    public const int DataNotFound = 0x40000014;
    public const int NotImplemented = 0x40000015;
    public const int ZeLoader = 0x40000019;
    public const int WaitTimeout = 0x4000001e;
    public const int PlatformNotSupported = 0x40000020;
    public const int Load = 0x40000026;
    public const int DeviceUnavailable = 0x40000027;
    public const int Unknown = 0x4000FFFF;
    public const int RestrictedApplication = 0x40010002;

    // Codes of THIS app, not of Intel: the header's result codes are all positive (0x4....), so a negative number is never one of them.
    // -1 is SensorMapping.FunctionMissing (the export is not in the driver).

    /// <summary>The enumeration returned no handle of this kind (for example no power domain).</summary>
    public const int NoneListed = -2;

    /// <summary>More than one handle of a kind that only makes sense once (several memory modules, several power domains): not summed, not guessed.</summary>
    public const int MoreThanOneListed = -3;

    /// <summary>A power needs two energy readings; this is the first.</summary>
    public const int NeedsTwoSamples = -4;

    /// <summary>The memory module is shared system memory, which is not VRAM.</summary>
    public const int SharedSystemMemory = -5;

    /// <summary>Two energy readings that cannot be turned into a power (a counter reset, or readings too close together or too far apart).</summary>
    public const int PowerWindowRejected = -6;

    /// <summary>The driver answered, and its answer is "not known" (a negative clock, a link of -1, a memory type of UNKNOWN).</summary>
    public const int ValueUnknown = -7;

    /// <summary>The power limit was read and the driver says the sustained limit is not enabled: there is no limit to show (not the same as "not known").</summary>
    public const int LimitDisabled = -8;

    /// <summary>A call is a success only on exactly 0. The header also has 1 ("still open by another caller"), which a read never returns and is not trusted.</summary>
    public static bool IsSuccess(int code) => code == Success;
}

[StructLayout(LayoutKind.Explicit, Size = IgclAbi.InitArgsSize)]
internal struct CtlInitArgs
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(8)] public uint AppVersion;
    [FieldOffset(12)] public uint Flags;
    [FieldOffset(16)] public uint SupportedVersion;

    // ApplicationUID (ctl_application_id_t, 16 bytes): all zeros, which the header allows ("Application can pass all 0's").
    [FieldOffset(20)] public uint UidData1;
    [FieldOffset(24)] public ushort UidData2;
    [FieldOffset(26)] public ushort UidData3;
    [FieldOffset(28)] public uint UidData4Low;
    [FieldOffset(32)] public uint UidData4High;
}

/// <summary>The part of ctl_device_adapter_properties_t the app reads. The name (offset 88, 100 bytes) and the reserved tail are not declared; the explicit size covers them.</summary>
[StructLayout(LayoutKind.Explicit, Size = IgclAbi.DevicePropertiesSize)]
internal struct CtlDeviceAdapterProperties
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(8)] public IntPtr DeviceId;
    [FieldOffset(16)] public uint DeviceIdSize;
    [FieldOffset(20)] public uint DeviceType;
    [FieldOffset(24)] public uint SupportedSubfunctionFlags;
    [FieldOffset(32)] public ulong DriverVersion;
    [FieldOffset(64)] public uint PciVendorId;
    [FieldOffset(68)] public uint PciDeviceId;
    [FieldOffset(72)] public uint RevId;
    [FieldOffset(188)] public uint GraphicsAdapterProperties;
    [FieldOffset(196)] public ushort PciSubsysId;
    [FieldOffset(198)] public ushort PciSubsysVendorId;
    [FieldOffset(200)] public byte AdapterBus;
    [FieldOffset(201)] public byte AdapterDevice;
    [FieldOffset(202)] public byte AdapterFunction;
}

/// <summary>ctl_pci_properties_t, with its two nested structs (ctl_pci_address_t at 8, ctl_pci_speed_t at 32) laid flat.</summary>
[StructLayout(LayoutKind.Explicit, Size = IgclAbi.PciPropertiesSize)]
internal struct CtlPciProperties
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(16)] public uint Domain;
    [FieldOffset(20)] public uint Bus;
    [FieldOffset(24)] public uint Device;
    [FieldOffset(28)] public uint Function;
    [FieldOffset(40)] public int MaxGen;
    [FieldOffset(44)] public int MaxWidth;
    [FieldOffset(48)] public long MaxBandwidth;
    [FieldOffset(56)] public byte ResizableBarSupported;
    [FieldOffset(57)] public byte ResizableBarEnabled;
}

/// <summary>ctl_pci_state_t: the current link, ctl_pci_speed_t at 8.</summary>
[StructLayout(LayoutKind.Explicit, Size = IgclAbi.PciStateSize)]
internal struct CtlPciState
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(16)] public int Gen;
    [FieldOffset(20)] public int Width;
    [FieldOffset(24)] public long MaxBandwidth;
}

[StructLayout(LayoutKind.Explicit, Size = IgclAbi.MemPropertiesSize)]
internal struct CtlMemProperties
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(8)] public int Type;
    [FieldOffset(12)] public int Location;
    [FieldOffset(16)] public ulong PhysicalSize;
    [FieldOffset(24)] public int BusWidth;
    [FieldOffset(28)] public int NumChannels;
}

[StructLayout(LayoutKind.Explicit, Size = IgclAbi.MemStateSize)]
internal struct CtlMemState
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(8)] public ulong Free;
    [FieldOffset(16)] public ulong TotalSize;
}

[StructLayout(LayoutKind.Explicit, Size = IgclAbi.TempPropertiesSize)]
internal struct CtlTempProperties
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(8)] public int Type;
    [FieldOffset(16)] public double MaxTemperature;
}

[StructLayout(LayoutKind.Explicit, Size = IgclAbi.FreqPropertiesSize)]
internal struct CtlFreqProperties
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(8)] public int Type;
    [FieldOffset(12)] public byte CanControl;
    [FieldOffset(16)] public double Min;
    [FieldOffset(24)] public double Max;
}

[StructLayout(LayoutKind.Explicit, Size = IgclAbi.FreqStateSize)]
internal struct CtlFreqState
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(8)] public double CurrentVoltage;
    [FieldOffset(16)] public double Request;
    [FieldOffset(24)] public double Tdp;
    [FieldOffset(32)] public double Efficient;
    [FieldOffset(40)] public double Actual;
    [FieldOffset(48)] public uint ThrottleReasons;
}

[StructLayout(LayoutKind.Explicit, Size = IgclAbi.EnergyCounterSize)]
internal struct CtlPowerEnergyCounter
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(8)] public ulong Energy;
    [FieldOffset(16)] public ulong Timestamp;
}

/// <summary>ctl_power_limits_t: sustained {bool, i32 mW, i32 ms} at 8, burst {bool, i32 mW} at 20, peak {i32 AC mW, i32 DC mW} at 28.</summary>
[StructLayout(LayoutKind.Explicit, Size = IgclAbi.PowerLimitsSize)]
internal struct CtlPowerLimits
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public byte Version;
    [FieldOffset(8)] public byte SustainedEnabled;
    [FieldOffset(12)] public int SustainedPowerMilliwatts;
    [FieldOffset(16)] public int SustainedIntervalMilliseconds;
    [FieldOffset(20)] public byte BurstEnabled;
    [FieldOffset(24)] public int BurstPowerMilliwatts;
    [FieldOffset(28)] public int PeakPowerAcMilliwatts;
    [FieldOffset(32)] public int PeakPowerDcMilliwatts;
}
