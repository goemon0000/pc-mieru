// Adapted from goemon0000/parts-life (MIT) src/PartsLife.Checks/Gpu/Nvml.cs
// Changes for PC Mieru: the library is loaded from System32 or the driver store by full path only; more read-only functions (VBIOS, driver
// version, PCIe link, power limit range, memory total); results carry the NVML result code; no thread guard of our own: NVML is documented thread-safe ("NVML is
// thread-safe so it is safe to make simultaneous NVML calls from multiple threads", NVML API Reference), and the sensor host process is thrown away by its parent when a call hangs.
// Since DESIGN-D step 2 this is the ONE nvml.dll binding of the program: the sensor host and the GPU check (Checks/Load/GpuLoadTarget.cs)
// both use it, so which nvml.dll loads is decided by one search (VendorLibraries) only.

using System.Globalization;
using System.Runtime.InteropServices;

namespace PcMieru.Core.Hardware.Sensors;

/// <summary>A GPU as NVML lists it. The PCI position is what joins it to the display adapter Windows lists.</summary>
internal sealed record NvmlDevice(int Index, string Name, uint Domain, uint Bus, uint Device, uint? Function = null);

/// <summary>
/// One NVML device by the handle the library gave for it. A handle is only meaningful for the reader that produced it. Index is where the
/// library listed it (not a stable identity: the PCI position is).
/// </summary>
internal readonly record struct NvmlHandle(IntPtr Value, int Index);

/// <summary>
/// The PCI position of one NVML device. <see cref="Function"/> is null when the library's bus id text (domain:bus:device.function) could not be
/// read or does not agree with the numeric fields: a caller that needs the function must then refuse, not guess.
/// </summary>
internal sealed record NvmlPciInfo(uint Domain, uint Bus, uint Device, uint? Function, string BusId);

/// <summary>A device with the handle and PCI position read in the same pass, for matching it to a display adapter.</summary>
internal sealed record NvmlScannedDevice(NvmlHandle Handle, string Name, NvmlPciInfo Pci);

/// <summary>Every NVML device in one pass. <see cref="Complete"/> is false when the count, a handle or a PCI read failed or the cap cut the list.</summary>
internal sealed record NvmlScan(IReadOnlyList<NvmlScannedDevice> Devices, bool Complete);

/// <summary>What changes from second to second. Power in W, memory in bytes, clocks in MHz.</summary>
internal sealed record NvmlLive(
    VendorNumber TemperatureC,
    VendorNumber GraphicsMhz,
    VendorNumber MemoryMhz,
    VendorNumber PowerW,
    VendorNumber PowerLimitW,
    VendorNumber FanPercent,
    VendorNumber UtilizationPercent,
    VendorNumber MemoryUsedBytes,
    VendorNumber MemoryTotalBytes,
    VendorNumber PcieGeneration,
    VendorNumber PcieWidth,
    VendorMask ClocksEventReasons);

/// <summary>What does not change while the driver is loaded.</summary>
internal sealed record NvmlStatic(
    VendorText Vbios,
    VendorNumber PcieMaxGeneration,
    VendorNumber PcieMaxWidth,
    VendorNumber PowerLimitMinW,
    VendorNumber PowerLimitMaxW,
    VendorNumber PowerLimitDefaultW,
    VendorNumber TemperatureSlowdownC);

/// <summary>The two reads only the GPU detail view needs (SPEC-1208 3.3). The fan speed in rpm is a TARGET (what the driver asks of the fan), not a measurement.</summary>
internal sealed record NvmlDetailExtra(VendorNumber FanTargetRpm, VendorNumber PcieDeviceMaxGeneration);

/// <summary>
/// nvmlFanSpeedInfo_t of nvml.h: version, fan index, speed. The version word is the struct's size in the low bits and its version number
/// (1) in bits 24 and up, so a driver that does not know this layout answers "argument version mismatch" and never writes past the buffer.
/// </summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
internal struct NvmlFanSpeedInfo
{
    public uint Version;
    public uint Fan;
    public uint Speed;
}

/// <summary>
/// Reads NVIDIA GPUs through nvml.dll, which the NVIDIA driver installs. No administrator rights are needed. Only reading functions are
/// called: nothing here can change a clock, a power limit or a fan. The functions beyond the basic six are optional (older drivers lack
/// some), and a missing one makes just that value "not supported" instead of failing everything. The library is never unloaded: the process
/// ends instead, which is safe even when a call inside the driver never returns.
/// </summary>
internal sealed unsafe class NvmlReader
{
    private readonly delegate* unmanaged<uint*, int> _count;
    private readonly delegate* unmanaged<uint, IntPtr*, int> _handle;
    private readonly delegate* unmanaged<IntPtr, byte*, uint, int> _name;
    private readonly delegate* unmanaged<IntPtr, byte*, int> _pci;
    private readonly delegate* unmanaged<IntPtr, int, uint*, int> _temperature;
    private readonly delegate* unmanaged<IntPtr, int, uint*, int> _temperatureThreshold;
    private readonly delegate* unmanaged<IntPtr, int, uint*, int> _clock;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _power;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _enforcedLimit;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _defaultLimit;
    private readonly delegate* unmanaged<IntPtr, uint*, uint*, int> _limitRange;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _fan;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _utilization;
    private readonly delegate* unmanaged<IntPtr, ulong*, int> _memory;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _pcieGeneration;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _pcieWidth;
    private readonly delegate* unmanaged<IntPtr, ulong*, int> _clocksEventReasons;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _pcieMaxGeneration;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _pcieMaxWidth;
    private readonly delegate* unmanaged<IntPtr, byte*, uint, int> _vbios;
    private readonly delegate* unmanaged<byte*, uint, int> _driverVersion;
    private readonly delegate* unmanaged<IntPtr, NvmlFanSpeedInfo*, int> _fanSpeedRpm;
    private readonly delegate* unmanaged<IntPtr, uint*, int> _pcieDeviceMaxGeneration;

    /// <summary>NVML_STRUCT_VERSION(FanSpeedInfo, 1): sizeof(nvmlFanSpeedInfo_v1_t) | (1 &lt;&lt; 24). Pinned by a test against the real struct size.</summary>
    internal const uint FanSpeedInfoVersion1 = 12u | (1u << 24);

    private NvmlReader(IntPtr lib, out int initResult)
    {
        _count = (delegate* unmanaged<uint*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetCount_v2");
        _handle = (delegate* unmanaged<uint, IntPtr*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetHandleByIndex_v2");
        _name = (delegate* unmanaged<IntPtr, byte*, uint, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetName");
        _pci = (delegate* unmanaged<IntPtr, byte*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetPciInfo_v3");
        _temperature = (delegate* unmanaged<IntPtr, int, uint*, int>)Optional(lib, "nvmlDeviceGetTemperature");
        _temperatureThreshold = (delegate* unmanaged<IntPtr, int, uint*, int>)Optional(lib, "nvmlDeviceGetTemperatureThreshold");
        _clock = (delegate* unmanaged<IntPtr, int, uint*, int>)Optional(lib, "nvmlDeviceGetClockInfo");
        _power = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetPowerUsage");
        _enforcedLimit = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetEnforcedPowerLimit");
        _defaultLimit = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetPowerManagementDefaultLimit");
        _limitRange = (delegate* unmanaged<IntPtr, uint*, uint*, int>)Optional(lib, "nvmlDeviceGetPowerManagementLimitConstraints");
        _fan = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetFanSpeed");
        _utilization = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetUtilizationRates");
        _memory = (delegate* unmanaged<IntPtr, ulong*, int>)Optional(lib, "nvmlDeviceGetMemoryInfo");
        _pcieGeneration = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetCurrPcieLinkGeneration");
        _pcieWidth = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetCurrPcieLinkWidth");

        // The driver renamed "throttle reasons" to "clocks event reasons" (same function, same bits); either name is accepted.
        var reasons = Optional(lib, "nvmlDeviceGetCurrentClocksEventReasons");
        reasons = reasons != null ? reasons : Optional(lib, "nvmlDeviceGetCurrentClocksThrottleReasons");
        _clocksEventReasons = (delegate* unmanaged<IntPtr, ulong*, int>)reasons;
        _pcieMaxGeneration = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetMaxPcieLinkGeneration");
        _pcieMaxWidth = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetMaxPcieLinkWidth");
        _vbios = (delegate* unmanaged<IntPtr, byte*, uint, int>)Optional(lib, "nvmlDeviceGetVbiosVersion");
        _driverVersion = (delegate* unmanaged<byte*, uint, int>)Optional(lib, "nvmlSystemGetDriverVersion");
        _fanSpeedRpm = (delegate* unmanaged<IntPtr, NvmlFanSpeedInfo*, int>)Optional(lib, "nvmlDeviceGetFanSpeedRPM");
        _pcieDeviceMaxGeneration = (delegate* unmanaged<IntPtr, uint*, int>)Optional(lib, "nvmlDeviceGetGpuMaxPcieLinkGeneration");
        var init = (delegate* unmanaged<int>)NativeLibrary.GetExport(lib, "nvmlInit_v2");
        initResult = init();
    }

    /// <summary>The path of the library that was loaded, for the diagnostic line.</summary>
    public string? LoadedFrom { get; private init; }

    private const int MaxDevices = 16;
    private static readonly object SharedLock = new();
    private static NvmlReader? _shared;

    /// <summary>
    /// The reader the GPU check keeps for the life of the process once NVML has started (the library is never unloaded). A failure is not
    /// remembered: the next call looks again. Goes through <see cref="TryOpen"/>, so there is no second library search.
    /// </summary>
    public static NvmlReader? OpenShared(out string reason)
    {
        lock (SharedLock)
        {
            if (_shared != null)
            {
                reason = string.Empty;
                return _shared;
            }

            _shared = TryOpen(out reason);
            return _shared;
        }
    }

    /// <summary>Opens NVML. Null (with the reason) when there is no NVIDIA driver, the library is too old, or it refuses to start.</summary>
    public static NvmlReader? TryOpen(out string reason)
    {
        var nvsmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll");
        var candidates = VendorLibraries.Candidates("nvml.dll", ["nv*.inf_amd64_*"], nvsmi);
        if (!VendorLibraries.TryLoad(candidates, out var lib, out var path))
        {
            reason = "nvml.dll was not found (no NVIDIA driver)";
            return null;
        }

        try
        {
            var reader = new NvmlReader(lib, out var result) { LoadedFrom = path };
            if (result != 0)
            {
                reason = $"NVML did not start (result {result})";
                return null;
            }

            reason = string.Empty;
            return reader;
        }
        catch (EntryPointNotFoundException)
        {
            NativeLibrary.Free(lib);
            reason = "nvml.dll is too old (missing basic functions)";
            return null;
        }
    }

    public IReadOnlyList<NvmlDevice> Devices()
    {
        var list = new List<NvmlDevice>();
        uint count = 0;
        if (_count(&count) != 0)
        {
            return list;
        }

        var name = stackalloc byte[96];
        var pci = stackalloc byte[128];
        for (uint i = 0; i < count && i < MaxDevices; i++)
        {
            IntPtr h;
            if (_handle(i, &h) != 0)
            {
                continue;
            }

            new Span<byte>(name, 96).Clear();
            var text = _name(h, name, 96) == 0 ? Marshal.PtrToStringUTF8((IntPtr)name) ?? string.Empty : string.Empty;

            // nvmlPciInfo_t: busIdLegacy[16], domain, bus, device, pciDeviceId, pciSubSystemId, busId[32]
            new Span<byte>(pci, 128).Clear();
            if (_pci(h, pci) != 0)
            {
                continue;
            }

            uint domain = *(uint*)(pci + 16), bus = *(uint*)(pci + 20), device = *(uint*)(pci + 24);
            var busId = Marshal.PtrToStringUTF8((IntPtr)(pci + 36)) ?? string.Empty;
            list.Add(new NvmlDevice((int)i, text, domain, bus, device, FunctionOf(busId, domain, bus, device)));
        }

        return list;
    }

    /// <summary>The handle of the device at this index, or false (with the library's result code) when the library refuses it.</summary>
    public bool TryGetHandle(int index, out NvmlHandle handle, out int result)
    {
        IntPtr h = IntPtr.Zero;
        result = index < 0 ? -1 : _handle((uint)index, &h);
        handle = result == 0 ? new NvmlHandle(h, index) : default;
        return result == 0;
    }

    /// <summary>The PCI position of one device: domain, bus, device and the function parsed from the bus id text. Null when the library fails.</summary>
    public NvmlPciInfo? ReadPci(NvmlHandle handle)
    {
        var pci = stackalloc byte[128];
        new Span<byte>(pci, 128).Clear();
        if (_pci(handle.Value, pci) != 0)
        {
            return null;
        }

        // nvmlPciInfo_t: busIdLegacy[16], domain, bus, device, pciDeviceId, pciSubSystemId, busId[32]
        uint domain = *(uint*)(pci + 16), bus = *(uint*)(pci + 20), device = *(uint*)(pci + 24);
        var busId = Marshal.PtrToStringUTF8((IntPtr)(pci + 36)) ?? string.Empty;
        return new NvmlPciInfo(domain, bus, device, FunctionOf(busId, domain, bus, device), busId);
    }

    /// <summary>
    /// The function out of "dddddddd:bb:dd.f" (hexadecimal). Only trusted when domain, bus and device in the text are the numbers the library
    /// gave as numbers, so a changed text format becomes "unknown", never a wrong function.
    /// </summary>
    internal static uint? FunctionOf(string busId, uint domain, uint bus, uint device)
    {
        var parts = busId.Trim().Split(':');
        if (parts.Length != 3)
        {
            return null;
        }

        var tail = parts[2].Split('.');
        if (tail.Length != 2
            || !uint.TryParse(parts[0], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var d)
            || !uint.TryParse(parts[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var b)
            || !uint.TryParse(tail[0], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)
            || !uint.TryParse(tail[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var f)
            || d != domain || b != bus || v != device || f > 7)
        {
            return null;
        }

        return f;
    }

    /// <summary>The GPU core temperature of one device in degrees C, and nothing else. The only read the GPU check's safety stop needs.</summary>
    public VendorNumber ReadTemperature(NvmlHandle handle) => WithArgument(_temperature, handle.Value, 0); // NVML_TEMPERATURE_GPU

    /// <summary>Every device with handle and PCI position, for matching to the display adapters. Complete is false if anything was skipped or cut.</summary>
    public NvmlScan Scan()
    {
        var list = new List<NvmlScannedDevice>();
        uint count = 0;
        if (_count(&count) != 0)
        {
            return new NvmlScan(list, false);
        }

        var complete = count <= MaxDevices;
        var name = stackalloc byte[96];
        for (uint i = 0; i < count && i < MaxDevices; i++)
        {
            if (!TryGetHandle((int)i, out var handle, out _))
            {
                complete = false;
                continue;
            }

            new Span<byte>(name, 96).Clear();
            var text = _name(handle.Value, name, 96) == 0 ? Marshal.PtrToStringUTF8((IntPtr)name) ?? string.Empty : string.Empty;
            var info = ReadPci(handle);
            if (info == null)
            {
                complete = false;
                continue;
            }

            list.Add(new NvmlScannedDevice(handle, text, info));
        }

        return new NvmlScan(list, complete);
    }

    public VendorText DriverVersion()
    {
        if (_driverVersion == null)
        {
            return VendorText.Missing;
        }

        var buffer = stackalloc byte[80];
        new Span<byte>(buffer, 80).Clear();
        var rc = _driverVersion(buffer, 80);
        return rc == 0 ? VendorText.Of(Marshal.PtrToStringUTF8((IntPtr)buffer)) : VendorText.Failed(rc);
    }

    public NvmlStatic ReadStatic(int index)
    {
        IntPtr h;
        var rc = _handle((uint)index, &h);
        if (rc != 0)
        {
            var failed = VendorNumber.Failed(rc);
            return new NvmlStatic(VendorText.Failed(rc), failed, failed, failed, failed, failed, failed);
        }

        VendorText vbios;
        if (_vbios == null)
        {
            vbios = VendorText.Missing;
        }
        else
        {
            var buffer = stackalloc byte[64];
            new Span<byte>(buffer, 64).Clear();
            var r = _vbios(h, buffer, 64);
            vbios = r == 0 ? VendorText.Of(Marshal.PtrToStringUTF8((IntPtr)buffer)) : VendorText.Failed(r);
        }

        VendorNumber min, max;
        if (_limitRange == null)
        {
            min = max = VendorNumber.Missing;
        }
        else
        {
            var range = stackalloc uint[2];
            var r = _limitRange(h, &range[0], &range[1]);
            min = r == 0 ? VendorNumber.Of(range[0] / 1000.0) : VendorNumber.Failed(r);
            max = r == 0 ? VendorNumber.Of(range[1] / 1000.0) : VendorNumber.Failed(r);
        }

        return new NvmlStatic(
            vbios,
            Uint(_pcieMaxGeneration, h),
            Uint(_pcieMaxWidth, h),
            min,
            max,
            Uint(_defaultLimit, h, 1000.0),
            WithArgument(_temperatureThreshold, h, 1)); // NVML_TEMPERATURE_THRESHOLD_SLOWDOWN
    }

    /// <summary>
    /// The detail view's own reads: the fan speed in rpm (a target) and the device's own PCIe generation maximum. A function this driver
    /// does not export gives "missing function", and a driver that does not know the fan struct's version gives its own result code.
    /// </summary>
    public NvmlDetailExtra ReadDetailExtra(int index)
    {
        IntPtr h;
        var rc = _handle((uint)index, &h);
        if (rc != 0)
        {
            var failed = VendorNumber.Failed(rc);
            return new NvmlDetailExtra(failed, failed);
        }

        VendorNumber rpm;
        if (_fanSpeedRpm == null)
        {
            rpm = VendorNumber.Missing;
        }
        else
        {
            var info = new NvmlFanSpeedInfo { Version = FanSpeedInfoVersion1, Fan = 0, Speed = 0 };
            var r = _fanSpeedRpm(h, &info);
            rpm = r == 0 ? VendorNumber.Of(info.Speed) : VendorNumber.Failed(r);
        }

        return new NvmlDetailExtra(rpm, Uint(_pcieDeviceMaxGeneration, h));
    }

    public NvmlLive ReadLive(int index)
    {
        IntPtr h;
        var rc = _handle((uint)index, &h);
        if (rc != 0)
        {
            var failed = VendorNumber.Failed(rc);
            return new NvmlLive(failed, failed, failed, failed, failed, failed, failed, failed, failed, failed, failed, VendorMask.Failed(rc));
        }

        VendorNumber used, total;
        if (_memory == null)
        {
            used = total = VendorNumber.Missing;
        }
        else
        {
            // nvmlMemory_t: total, free, used
            var memory = stackalloc ulong[3];
            var r = _memory(h, memory);
            total = r == 0 ? VendorNumber.Of(memory[0]) : VendorNumber.Failed(r);
            used = r == 0 ? VendorNumber.Of(memory[2]) : VendorNumber.Failed(r);
        }

        VendorNumber utilization;
        if (_utilization == null)
        {
            utilization = VendorNumber.Missing;
        }
        else
        {
            // nvmlUtilization_t: gpu, memory
            var rates = stackalloc uint[2];
            var r = _utilization(h, rates);
            utilization = r == 0 ? VendorNumber.Of(rates[0]) : VendorNumber.Failed(r);
        }

        return new NvmlLive(
            WithArgument(_temperature, h, 0), // NVML_TEMPERATURE_GPU
            WithArgument(_clock, h, 0), // NVML_CLOCK_GRAPHICS
            WithArgument(_clock, h, 2), // NVML_CLOCK_MEM
            Uint(_power, h, 1000.0), // milliwatts
            Uint(_enforcedLimit, h, 1000.0),
            Uint(_fan, h),
            utilization,
            used,
            total,
            Uint(_pcieGeneration, h),
            Uint(_pcieWidth, h),
            Mask(_clocksEventReasons, h));
    }

    private static void* Optional(IntPtr lib, string name) => NativeLibrary.TryGetExport(lib, name, out var p) ? (void*)p : null;

    private static VendorNumber Uint(delegate* unmanaged<IntPtr, uint*, int> function, IntPtr handle, double divisor = 1.0)
    {
        if (function == null)
        {
            return VendorNumber.Missing;
        }

        uint value = 0;
        var rc = function(handle, &value);
        return rc == 0 ? VendorNumber.Of(value / divisor) : VendorNumber.Failed(rc);
    }

    private static VendorMask Mask(delegate* unmanaged<IntPtr, ulong*, int> function, IntPtr handle)
    {
        if (function == null)
        {
            return VendorMask.Missing;
        }

        ulong value = 0;
        var rc = function(handle, &value);
        return rc == 0 ? VendorMask.Of(value) : VendorMask.Failed(rc);
    }

    private static VendorNumber WithArgument(delegate* unmanaged<IntPtr, int, uint*, int> function, IntPtr handle, int argument)
    {
        if (function == null)
        {
            return VendorNumber.Missing;
        }

        uint value = 0;
        var rc = function(handle, argument, &value);
        return rc == 0 ? VendorNumber.Of(value) : VendorNumber.Failed(rc);
    }
}
