// Adapted from goemon0000/parts-life (MIT) src/PartsLife.Checks/Recording/Sources.Adlx.cs
// Changes for PC Mieru: the library is loaded from System32 or the driver store by full path only; the reader returns the ADLX result code of
// every value instead of a yes/no; GPUs are paired to display adapters by SensorMapping.PairByName in the sampler; the same vtable slots
// (checked against AMD's public ADLX headers by the original) and read-only calls only.

using System.Runtime.InteropServices;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.SensorHost;

internal sealed record AdlxGpu(int Index, string Name);

/// <summary>What AMD's performance monitoring gives for one GPU right now. Power is the whole board's when the driver reports that.</summary>
internal sealed record AdlxLive(
    VendorNumber TemperatureC,
    VendorNumber HotspotC,
    VendorNumber GraphicsMhz,
    VendorNumber MemoryMhz,
    VendorNumber PowerW,
    bool PowerIsBoardTotal,
    VendorNumber FanRpm);

/// <summary>
/// Reads AMD GPUs through amdadlx64.dll (ADLX), which the AMD driver installs. No administrator rights; only the performance-monitoring
/// part of ADLX is called (no tuning, no settings). ADLX is a C vtable interface: the slot numbers below follow the SDK's declaration order.
/// IADLXSystem: 1 GetGPUs, 9 GetPerformanceMonitoringServices. IADLXGPUList: 3 Size, 11 At. IADLXGPU: 7 Name.
/// IADLXPerformanceMonitoringServices: 18 GetCurrentGPUMetrics. IADLXGPUMetrics: 5 GPUClockSpeed, 6 GPUVRAMClockSpeed, 7 GPUTemperature,
/// 8 GPUHotspotTemperature, 9 GPUPower, 10 GPUTotalBoardPower, 11 GPUFanSpeed. Every interface: slot 1 is Release.
/// The library is never freed: ADLX may keep threads of its own.
/// </summary>
internal sealed unsafe class AdlxReader
{
    private const int GetGpusSlot = 1;
    private const int GetPerformanceServicesSlot = 9;
    private const int GpuListSizeSlot = 3;
    private const int GpuListAtSlot = 11;
    private const int GpuNameSlot = 7;
    private const int GetCurrentMetricsSlot = 18;
    private const int ReleaseSlot = 1;
    private const int ClockSlot = 5;
    private const int MemoryClockSlot = 6;
    private const int TemperatureSlot = 7;
    private const int HotspotSlot = 8;
    private const int PowerSlot = 9;
    private const int BoardPowerSlot = 10;
    private const int FanSlot = 11;

    // IADLXGPU::VRAMType and ::BIOSInfo are deliberately NOT called. Counting the SDK's declaration order gives slots 12 and 13 (3 VendorId,
    // 4 ASICFamilyType, 5 Type, 6 IsExternal, 7 Name, 8 DriverPath, 9 PNPString, 10 HasDesktops, 11 TotalVRAM), but that count could not be
    // checked against a pinned ADLX SDK tag, and a wrong slot is an access violation that ends this process. Before re-enabling: pin the SDK tag,
    // check the order of IADLXGPU (and the argument lists of VRAMType and BIOSInfo) in its header, then add the calls with a test of the layout.

    private const int CallWaitMs = 100;

    private readonly VendorCallGate _calls = new();
    private readonly IntPtr _perf;
    private readonly List<IntPtr> _gpus;

    private AdlxReader(IntPtr perf, List<IntPtr> gpus, List<AdlxGpu> described, string? loadedFrom)
    {
        _perf = perf;
        _gpus = gpus;
        Gpus = described;
        LoadedFrom = loadedFrom;
    }

    public IReadOnlyList<AdlxGpu> Gpus { get; }

    public string? LoadedFrom { get; }

    // ADLX_RESULT: 0 OK, 1 already enabled, 2 already initialized.
    private static bool Succeeded(int rc) => rc is 0 or 1 or 2;

    /// <summary>Opens ADLX. Null (with the reason) when there is no AMD driver, ADLX refuses to start, or it has no performance monitoring.</summary>
    public static AdlxReader? TryOpen(out string reason)
    {
        var candidates = VendorLibraries.Candidates("amdadlx64.dll", ["u*.inf_amd64_*", "c0*.inf_amd64_*", "amd*.inf_amd64_*"]);
        if (!VendorLibraries.TryLoad(candidates, out var lib, out var path))
        {
            reason = "amdadlx64.dll was not found (no AMD driver)";
            return null;
        }

        if (!NativeLibrary.TryGetExport(lib, "ADLXInitialize", out var initPtr))
        {
            reason = "amdadlx64.dll does not export ADLXInitialize";
            return null;
        }

        // Ask for exactly the version the driver speaks (a newer one is refused). Version 1.0.0.0 if it cannot be asked.
        var version = 1UL << 48;
        if (NativeLibrary.TryGetExport(lib, "ADLXQueryFullVersion", out var queryVersion))
        {
            ulong v = 0;
            if (((delegate* unmanaged<ulong*, int>)queryVersion)(&v) == 0 && v != 0)
            {
                version = v;
            }
        }

        var system = IntPtr.Zero;
        var rc = ((delegate* unmanaged<ulong, IntPtr*, int>)initPtr)(version, &system);
        if (!Succeeded(rc) || system == IntPtr.Zero)
        {
            reason = $"ADLX did not start (result {rc})";
            return null;
        }

        var perf = IntPtr.Zero;
        if (!Succeeded(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(system, GetPerformanceServicesSlot))(system, &perf)) || perf == IntPtr.Zero)
        {
            reason = "this ADLX has no performance monitoring";
            return null;
        }

        var gpus = new List<IntPtr>();
        var described = new List<AdlxGpu>();
        var list = IntPtr.Zero;
        if (Succeeded(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(system, GetGpusSlot))(system, &list)) && list != IntPtr.Zero)
        {
            try
            {
                var count = ((delegate* unmanaged<IntPtr, uint>)Slot(list, GpuListSizeSlot))(list);
                for (uint i = 0; i < count && i < 16; i++)
                {
                    var gpu = IntPtr.Zero;
                    if (!Succeeded(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Slot(list, GpuListAtSlot))(list, i, &gpu)) || gpu == IntPtr.Zero)
                    {
                        continue;
                    }

                    byte* name = null;
                    var text = Succeeded(((delegate* unmanaged<IntPtr, byte**, int>)Slot(gpu, GpuNameSlot))(gpu, &name)) && name != null
                        ? Marshal.PtrToStringUTF8((IntPtr)name) ?? string.Empty
                        : string.Empty;
                    described.Add(new AdlxGpu(gpus.Count, text));
                    gpus.Add(gpu);
                }
            }
            finally
            {
                Release(list);
            }
        }

        reason = string.Empty;
        return new AdlxReader(perf, gpus, described, path);
    }

    /// <summary>How many times a caller was turned away at the gate so far (see <see cref="StuckFrameWatch"/>).</summary>
    public long GateRefusals => _calls.Refusals;

    /// <summary>One thread at a time in ADLX (its manual does not promise two threads are safe); a caller that cannot get in within a short wait gets this app's own "previous read not finished" code (not an ADLX result) and the frame goes on.</summary>
    public AdlxLive ReadLive(int index)
    {
        if (_calls.TryRun(CallWaitMs, () => ReadLiveInGate(index), out var live))
        {
            return live;
        }

        var busy = VendorNumber.Failed(SensorMapping.AdlxPreviousReadPending);
        return new AdlxLive(busy, busy, busy, busy, busy, false, busy);
    }

    private AdlxLive ReadLiveInGate(int index)
    {
        if (index < 0 || index >= _gpus.Count)
        {
            var gone = VendorNumber.Failed(14);
            return new AdlxLive(gone, gone, gone, gone, gone, false, gone);
        }

        var metrics = IntPtr.Zero;
        var rc = ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(_perf, GetCurrentMetricsSlot))(_perf, _gpus[index], &metrics);
        if (!Succeeded(rc) || metrics == IntPtr.Zero)
        {
            // rc 0 with no object is not a state ADLX documents; report it as a failure, never as a value.
            var failed = VendorNumber.Failed(rc is 0 or 1 or 2 ? 3 : rc);
            return new AdlxLive(failed, failed, failed, failed, failed, false, failed);
        }

        try
        {
            var board = Double(metrics, BoardPowerSlot);
            var power = board.Ok ? board : Double(metrics, PowerSlot);
            return new AdlxLive(
                Double(metrics, TemperatureSlot),
                Double(metrics, HotspotSlot),
                Int(metrics, ClockSlot),
                Int(metrics, MemoryClockSlot),
                power,
                board.Ok,
                Int(metrics, FanSlot));
        }
        finally
        {
            Release(metrics);
        }
    }

    /// <summary>
    /// Everything the GPU detail view takes from ADLX for one GPU: the metrics of the moment (every one a value with its own result code,
    /// board power and "GPU power" apart). The VRAM type and BIOS version are not read (see the note at the top of this class).
    /// </summary>
    public AdlxDetailRaw ReadDetail(int index)
    {
        if (_calls.TryRun(CallWaitMs, () => ReadDetailInGate(index), out var detail))
        {
            return detail;
        }

        var busy = VendorNumber.Failed(SensorMapping.AdlxPreviousReadPending);
        return new AdlxDetailRaw(busy, busy, busy, busy, busy, busy, busy);
    }

    private AdlxDetailRaw ReadDetailInGate(int index)
    {
        if (index < 0 || index >= _gpus.Count)
        {
            var gone = VendorNumber.Failed(14);
            return new AdlxDetailRaw(gone, gone, gone, gone, gone, gone, gone);
        }

        var metrics = IntPtr.Zero;
        var rc = ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(_perf, GetCurrentMetricsSlot))(_perf, _gpus[index], &metrics);
        if (!Succeeded(rc) || metrics == IntPtr.Zero)
        {
            var failed = VendorNumber.Failed(rc is 0 or 1 or 2 ? 3 : rc);
            return new AdlxDetailRaw(failed, failed, failed, failed, failed, failed, failed);
        }

        try
        {
            return new AdlxDetailRaw(
                Int(metrics, ClockSlot),
                Int(metrics, MemoryClockSlot),
                Double(metrics, TemperatureSlot),
                Double(metrics, HotspotSlot),
                Double(metrics, PowerSlot),
                Double(metrics, BoardPowerSlot),
                Int(metrics, FanSlot));
        }
        finally
        {
            Release(metrics);
        }
    }

    private static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];

    private static VendorNumber Double(IntPtr obj, int slot)
    {
        double value = 0;
        var rc = ((delegate* unmanaged<IntPtr, double*, int>)Slot(obj, slot))(obj, &value);
        return Succeeded(rc) ? VendorNumber.Of(value) : VendorNumber.Failed(rc);
    }

    private static VendorNumber Int(IntPtr obj, int slot)
    {
        var value = 0;
        var rc = ((delegate* unmanaged<IntPtr, int*, int>)Slot(obj, slot))(obj, &value);
        return Succeeded(rc) ? VendorNumber.Of(value) : VendorNumber.Failed(rc);
    }

    private static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero)
        {
            ((delegate* unmanaged<IntPtr, int>)Slot(obj, ReleaseSlot))(obj);
        }
    }
}
