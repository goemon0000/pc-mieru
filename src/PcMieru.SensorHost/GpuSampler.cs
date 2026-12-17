using PcMieru.Core;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.SensorHost;

/// <summary>
/// Reads every GPU the vendor libraries know about and gives each the id the hardware list uses (the display adapter's LUID), so the app can
/// put temperature and power next to the right card. NVIDIA GPUs are tied to adapters by PCI bus/device; AMD GPUs (ADLX has no PCI address)
/// by name, and only when that is unambiguous. A GPU that cannot be tied to an adapter is still reported, under a vendor id with its PCI
/// position when known, and the app joins it by that instead.
/// </summary>
internal sealed class GpuSampler
{
    private const string Src = "sensorhost";
    private const uint NvidiaVendorId = 0x10DE;
    private const uint AmdVendorId = 0x1002;
    private const long MapLifetimeMs = 60_000;

    private readonly NvmlReader? _nvml;
    private readonly AdlxReader? _adlx;
    private readonly string _missingReason;
    // The map and the static values are reached from the frame loop and from a detail worker that outlived its wait (see GpuSamplerCaches.cs).
    private readonly SettledCache<NvmlStatic> _nvmlStatic = new();
    private readonly SlotMapCache<Slot> _slotMap = new();
    private VendorText _nvmlDriver;
    private bool _nvmlDriverSettled;

    // Intel (IGCL) is opened on the first detail request for an Intel adapter, not at start: most PCs have no Intel GPU worth a library load.
    private IgclSession<IgclReader>? _igclSession;
    private List<IgclDisplayFacts> _displays = [];
    private long? _displaysAt;
    private volatile HashSet<string> _intelIds = [];

    /// <summary>How many ADLX reads were turned away so far because another thread was still inside it (see <see cref="StuckFrameWatch"/>). ADLX only: NVML and IGCL have no gate, so a hang in NVML is not counted here and only the six seconds of silence in the parent's watchdog catch it.</summary>
    public long VendorRefusals => _adlx?.GateRefusals ?? 0;

    public GpuSampler(Action<string> log)
    {
        _nvml = NvmlReader.TryOpen(out var nvmlWhy);
        _adlx = AdlxReader.TryOpen(out var adlxWhy);
        log(_nvml is null ? "nvml: " + nvmlWhy : $"nvml: loaded from {_nvml.LoadedFrom}");
        log(_adlx is null ? "adlx: " + adlxWhy : $"adlx: loaded from {_adlx.LoadedFrom}, {_adlx.Gpus.Count} gpu(s)");
        _missingReason = $"{nvmlWhy}; {adlxWhy}";
    }

    private enum Api
    {
        Nvml,
        Adlx,
    }

    /// <summary>One GPU of a vendor library, with the id it is reported under.</summary>
    private sealed record Slot(Api Api, int Index, string Name, string Id, string? PciBusId);

    public Value<IReadOnlyList<GpuSensorReading>> Sample()
    {
        if (_nvml is null && _adlx is null)
        {
            return Value.Unsupported<IReadOnlyList<GpuSensorReading>>(Src, "no NVIDIA or AMD vendor library on this PC (" + _missingReason + ")");
        }

        var slots = EnsureMap();
        var readings = new List<GpuSensorReading>(slots.Count);
        foreach (var slot in slots)
        {
            readings.Add(slot.Api == Api.Nvml ? ReadNvml(slot) : ReadAdlx(slot));
        }

        return Value.Ok<IReadOnlyList<GpuSensorReading>>(readings, Src);
    }

    /// <summary>
    /// The extra reads of the GPU detail view (SPEC-1208 3.3) for the ONE GPU the app asked for, by the id the frame reports it under. A GPU
    /// that is not listed, or whose id two GPUs share, gives a detail that says so in every field: the app is never shown another card's
    /// numbers. Only reading calls; the library is chosen by the slot (NVML for NVIDIA, ADLX for AMD), never mixed.
    /// </summary>
    public GpuDetailReading ReadDetail(string gpuId, int intervalMs)
    {
        // The reading's time is when its read STARTED: the values are not newer than that, and a slow read must not make them look newer.
        var startedUs = MonotonicClock.NowMicroseconds();
        var noVendorLibrary = _nvml is null && _adlx is null;
        List<Slot> matches = noVendorLibrary
            ? []
            : EnsureMap().Where(s => string.Equals(s.Id, gpuId, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
        {
            // Not an NVIDIA or AMD GPU of this PC: an Intel display adapter is read through IGCL, anything else says what it is.
            var intel = ReadIntel(gpuId, startedUs, intervalMs);
            if (intel is not null)
            {
                return intel;
            }

            return noVendorLibrary
                ? GpuDetailMapper.Unavailable(gpuId, "nvml", ValueStatus.Unsupported, Src, "no NVIDIA or AMD vendor library on this PC (" + _missingReason + ")", startedUs, intervalMs)
                : GpuDetailMapper.Unavailable(gpuId, "nvml", ValueStatus.Gone, Src, "this GPU is not listed by NVML or ADLX", startedUs, intervalMs);
        }

        if (matches.Count > 1)
        {
            return GpuDetailMapper.Unavailable(gpuId, "nvml", ValueStatus.Unsupported, Src, "more than one GPU has this id; the vendor values are not shown rather than guessed", startedUs, intervalMs);
        }

        var slot = matches[0];
        if (slot.Api == Api.Nvml)
        {
            var nvml = _nvml!;
            var live = nvml.ReadLive(slot.Index);
            var fixedValues = StaticOf(nvml, slot.Index);
            var extra = nvml.ReadDetailExtra(slot.Index);
            return GpuDetailMapper.FromNvml(gpuId, live, fixedValues, extra, startedUs, intervalMs);
        }

        var raw = _adlx!.ReadDetail(slot.Index);
        return GpuDetailMapper.FromAdlx(gpuId, raw, startedUs, intervalMs);
    }

    /// <summary>
    /// Which library the detail of this id comes from, for a detail that could not be read at all (host hung, read threw): "igcl" for an Intel
    /// display adapter this sampler has seen, "nvml" otherwise (the provider name only says where the reason belongs; no value is attached).
    /// </summary>
    public string ProviderFor(string gpuId) => _intelIds.Contains(gpuId) ? GpuDetailMapper.IgclProvider : "nvml";

    /// <summary>
    /// The detail of an Intel GPU through IGCL, or null when the id is not an Intel hardware display adapter (then the caller says what it is).
    /// The id is tied to ONE IGCL device by LUID and PCI location (<see cref="IgclMatch"/>); anything short of that shows no Intel value.
    /// </summary>
    private GpuDetailReading? ReadIntel(string gpuId, long startedUs, int intervalMs)
    {
        var displays = IntelDisplays();
        var adapter = displays.FirstOrDefault(d => string.Equals(d.LuidText, gpuId, StringComparison.Ordinal));
        if (adapter is null || adapter.VendorId != IgclAbi.IntelVendorId || adapter.IsSoftware)
        {
            return null;
        }

        var session = _igclSession ??= new IgclSession<IgclReader>(
            () =>
            {
                var opened = IgclReader.TryOpen(out var openWhy, out var openStatus);
                return (opened, openWhy, openStatus);
            },
            r => r.Close(),
            () => Environment.TickCount64,
            MapLifetimeMs);
        var igcl = session.Get(out var why, out var status);
        if (igcl is null)
        {
            return GpuDetailMapper.Unavailable(gpuId, GpuDetailMapper.IgclProvider, status, Src, why, startedUs, intervalMs);
        }

        var match = IgclMatch.Resolve(gpuId, displays, igcl.Devices);
        if (!match.Matched)
        {
            // A LUID the open library no longer lists means a driver restart or a reset: the library is closed and opened again after the usual wait.
            if (IgclSession<IgclReader>.IsStale(match))
            {
                session.Invalidate("the adapter's LUID is no longer listed");
            }

            return GpuDetailMapper.Unavailable(gpuId, GpuDetailMapper.IgclProvider, ValueStatus.Unsupported, Src, match.Code + ": " + match.Reason, startedUs, intervalMs);
        }

        var raw = igcl.ReadDetail(match.DeviceIndex);
        if (IgclSession<IgclReader>.IsStale(raw))
        {
            // DEVICE_LOST: this reading says so honestly; the handles are dropped so the next one starts from a fresh ctlInit.
            session.Invalidate("device lost");
        }

        return GpuDetailMapper.FromIgcl(gpuId, raw, startedUs, intervalMs);
    }

    // The display adapters as IGCL matching needs them, rebuilt at most once a minute (the same life as the vendor slot map).
    private List<IgclDisplayFacts> IntelDisplays()
    {
        var now = Environment.TickCount64;
        if (_displaysAt is long at && now - at <= MapLifetimeMs)
        {
            return _displays;
        }

        var list = new List<IgclDisplayFacts>();
        foreach (var a in Dxgi.Enumerate(out _)?.ToList() ?? new List<DxgiAdapter>())
        {
            var kmt = Dxgi.QueryKmt(a.LuidLow, a.LuidHigh);
            var hasPci = kmt is { HasPciAddress: true };
            list.Add(new IgclDisplayFacts(a.LuidText, a.LuidLow, a.LuidHigh, a.VendorId, a.IsSoftware, hasPci, hasPci ? kmt!.Bus : 0, hasPci ? kmt!.Device : 0, hasPci ? kmt!.Function : 0));
        }

        _displays = list;
        _displaysAt = now;
        _intelIds = list.Where(d => d.VendorId == IgclAbi.IntelVendorId && !d.IsSoftware).Select(d => d.LuidText).ToHashSet(StringComparer.Ordinal);
        return list;
    }

    private List<Slot> EnsureMap()
    {
        return _slotMap.Get(Environment.TickCount64, MapLifetimeMs, BuildMap);
    }

    private List<Slot> BuildMap()
    {
        var adapters = Dxgi.Enumerate(out _)?.Where(a => !a.IsSoftware).ToList() ?? [];
        var probed = adapters.Select(a => (Adapter: a, Kmt: Dxgi.QueryKmt(a.LuidLow, a.LuidHigh))).ToList();
        var slots = new List<Slot>();

        if (_nvml is not null)
        {
            foreach (var device in _nvml.Devices())
            {
                var matches = probed
                    .Where(p => p.Adapter.VendorId == NvidiaVendorId && p.Kmt is { HasPciAddress: true } k && k.Bus == device.Bus && k.Device == device.Device
                        && (device.Function is not uint fn || k.Function == fn))
                    .ToList();
                var id = matches.Count == 1 ? matches[0].Adapter.LuidText : $"nvml:{device.Index}";
                slots.Add(new Slot(Api.Nvml, device.Index, device.Name, id, PciBusIds.Format(device.Domain, device.Bus, device.Device, device.Function)));
            }
        }

        if (_adlx is not null)
        {
            // A virtual copy of a GPU (remote session, paravirtualized) has no PCI address and the same name: leave it out of the pairing.
            var candidates = probed
                .Where(p => p.Adapter.VendorId == AmdVendorId && (p.Kmt is null || p.Kmt.HasPciAddress))
                .ToList();
            var pairs = SensorMapping.PairByName(
                candidates.Select(c => c.Adapter.Name).ToList(),
                _adlx.Gpus.Select(g => g.Name).ToList(),
                out _);
            var adapterOfGpu = pairs.ToDictionary(kv => kv.Value, kv => candidates[kv.Key]);
            foreach (var gpu in _adlx.Gpus)
            {
                if (adapterOfGpu.TryGetValue(gpu.Index, out var found))
                {
                    var pci = found.Kmt is { HasPciAddress: true } k ? PciBusIds.Format(0, k.Bus, k.Device, k.Function) : null;
                    slots.Add(new Slot(Api.Adlx, gpu.Index, gpu.Name, found.Adapter.LuidText, pci));
                }
                else
                {
                    slots.Add(new Slot(Api.Adlx, gpu.Index, gpu.Name, $"adlx:{gpu.Index}", null));
                }
            }
        }

        return slots;
    }

    private GpuSensorReading ReadNvml(Slot slot)
    {
        const VendorApi A = VendorApi.Nvml;
        var nvml = _nvml!;
        var live = nvml.ReadLive(slot.Index);
        var fixedValues = StaticOf(nvml, slot.Index);
        if (!_nvmlDriverSettled)
        {
            _nvmlDriver = nvml.DriverVersion();
            _nvmlDriverSettled = Settled(_nvmlDriver.Code);
        }

        var extras = new GpuSensorExtras(
            Vbios: SensorMapping.Text(A, fixedValues.Vbios.Text, fixedValues.Vbios.Code, "nvml:nvmlDeviceGetVbiosVersion"),
            DriverVersion: SensorMapping.Text(A, _nvmlDriver.Text, _nvmlDriver.Code, "nvml:nvmlSystemGetDriverVersion"),
            PcieGeneration: SensorMapping.Integer(A, live.PcieGeneration.Number, live.PcieGeneration.Code, "nvml:nvmlDeviceGetCurrPcieLinkGeneration", 1, 7),
            PcieWidth: SensorMapping.Integer(A, live.PcieWidth.Number, live.PcieWidth.Code, "nvml:nvmlDeviceGetCurrPcieLinkWidth", 1, 32),
            PcieMaxGeneration: SensorMapping.Integer(A, fixedValues.PcieMaxGeneration.Number, fixedValues.PcieMaxGeneration.Code, "nvml:nvmlDeviceGetMaxPcieLinkGeneration", 1, 7),
            PcieMaxWidth: SensorMapping.Integer(A, fixedValues.PcieMaxWidth.Number, fixedValues.PcieMaxWidth.Code, "nvml:nvmlDeviceGetMaxPcieLinkWidth", 1, 32),
            PowerLimitMinWatts: SensorMapping.Number(A, fixedValues.PowerLimitMinW.Number, fixedValues.PowerLimitMinW.Code, "nvml:nvmlDeviceGetPowerManagementLimitConstraints", 0, 2000),
            PowerLimitMaxWatts: SensorMapping.Number(A, fixedValues.PowerLimitMaxW.Number, fixedValues.PowerLimitMaxW.Code, "nvml:nvmlDeviceGetPowerManagementLimitConstraints", 0, 2000),
            PowerLimitDefaultWatts: SensorMapping.Number(A, fixedValues.PowerLimitDefaultW.Number, fixedValues.PowerLimitDefaultW.Code, "nvml:nvmlDeviceGetPowerManagementDefaultLimit", 0, 2000),
            FanRpm: Value.Unsupported<double>("nvml:nvmlDeviceGetFanSpeed", "NVIDIA's driver gives the fan speed in percent only"),
            MemoryClockMhz: SensorMapping.Number(A, live.MemoryMhz.Number, live.MemoryMhz.Code, "nvml:nvmlDeviceGetClockInfo", 0, 50_000),
            UtilizationPercent: SensorMapping.Number(A, live.UtilizationPercent.Number, live.UtilizationPercent.Code, "nvml:nvmlDeviceGetUtilizationRates", 0, 100),
            MemoryUsedBytes: SensorMapping.Bytes(A, live.MemoryUsedBytes.Number, live.MemoryUsedBytes.Code, "nvml:nvmlDeviceGetMemoryInfo"),
            MemoryTotalBytes: SensorMapping.Bytes(A, live.MemoryTotalBytes.Number, live.MemoryTotalBytes.Code, "nvml:nvmlDeviceGetMemoryInfo"),
            PciBusId: slot.PciBusId)
        {
            TemperatureLimitC = SensorMapping.NumberNote(A, fixedValues.TemperatureSlowdownC.Number, fixedValues.TemperatureSlowdownC.Code, "nvml:nvmlDeviceGetTemperatureThreshold", 0, 200, "the temperature at which the driver starts to slow the GPU down"),
            ClocksEventReasons = SensorMapping.Mask(A, live.ClocksEventReasons.Bits, live.ClocksEventReasons.Code, "nvml:nvmlDeviceGetCurrentClocksEventReasons"),
        };

        return new GpuSensorReading(
            slot.Id,
            slot.Name,
            SensorMapping.Number(A, live.TemperatureC.Number, live.TemperatureC.Code, "nvml:nvmlDeviceGetTemperature", -50, 150),
            SensorMapping.Number(A, live.PowerW.Number, live.PowerW.Code, "nvml:nvmlDeviceGetPowerUsage", 0, 2000),
            SensorMapping.NumberNote(A, live.PowerLimitW.Number, live.PowerLimitW.Code, "nvml:nvmlDeviceGetEnforcedPowerLimit", 0, 2000, "the limit in force now"),
            SensorMapping.NumberNote(A, live.FanPercent.Number, live.FanPercent.Code, "nvml:nvmlDeviceGetFanSpeed", 0, 100, "percent of the fan's top speed; 0 can mean the fans stopped at low load"),
            SensorMapping.Number(A, live.GraphicsMhz.Number, live.GraphicsMhz.Code, "nvml:nvmlDeviceGetClockInfo", 0, 10_000),
            extras);
    }

    private GpuSensorReading ReadAdlx(Slot slot)
    {
        const VendorApi A = VendorApi.Adlx;
        const string None = "adlx";
        var live = _adlx!.ReadLive(slot.Index);
        var power = SensorMapping.NumberNote(
            A,
            live.PowerW.Number,
            live.PowerW.Code,
            live.PowerIsBoardTotal ? "adlx:GPUTotalBoardPower" : GpuPowerSource.DriverReport,
            0,
            2000,
            live.PowerIsBoardTotal ? "power of the whole board" : "the AMD driver's GPU power value; the board total is not reported");

        var extras = new GpuSensorExtras(
            Vbios: Value.Unsupported<string>(None, "ADLX does not give the VBIOS version"),
            DriverVersion: Value.Unsupported<string>(None, "ADLX does not give the driver version"),
            PcieGeneration: Value.Unsupported<int>(None, "ADLX performance monitoring does not give the PCIe link"),
            PcieWidth: Value.Unsupported<int>(None, "ADLX performance monitoring does not give the PCIe link"),
            PcieMaxGeneration: Value.Unsupported<int>(None, "ADLX performance monitoring does not give the PCIe link"),
            PcieMaxWidth: Value.Unsupported<int>(None, "ADLX performance monitoring does not give the PCIe link"),
            PowerLimitMinWatts: Value.Unsupported<double>(None, "ADLX monitoring does not give the power limit"),
            PowerLimitMaxWatts: Value.Unsupported<double>(None, "ADLX monitoring does not give the power limit"),
            PowerLimitDefaultWatts: Value.Unsupported<double>(None, "ADLX monitoring does not give the power limit"),
            FanRpm: SensorMapping.Number(A, live.FanRpm.Number, live.FanRpm.Code, "adlx:GPUFanSpeed", 0, 30_000),
            MemoryClockMhz: SensorMapping.Number(A, live.MemoryMhz.Number, live.MemoryMhz.Code, "adlx:GPUVRAMClockSpeed", 0, 50_000),
            UtilizationPercent: Value.Unsupported<double>(None, "usage is read from the Windows counters for AMD GPUs"),
            MemoryUsedBytes: Value.Unsupported<long>(None, "memory use is read from the Windows counters for AMD GPUs"),
            MemoryTotalBytes: Value.Unsupported<long>(None, "memory size is read from the Windows counters for AMD GPUs"),
            PciBusId: slot.PciBusId)
        {
            TemperatureLimitC = Value.Unsupported<double>(None, "ADLX monitoring does not give the temperature limit"),
            ClocksEventReasons = Value.Unsupported<ulong>(None, "ADLX monitoring does not give the limit reasons"),
        };

        return new GpuSensorReading(
            slot.Id,
            slot.Name,
            SensorMapping.Number(A, live.TemperatureC.Number, live.TemperatureC.Code, "adlx:GPUTemperature", -50, 150),
            power,
            Value.Unsupported<double>(None, "ADLX monitoring does not give the power limit"),
            Value.Unsupported<double>(None, "AMD reports the fan speed in rpm, not percent"),
            SensorMapping.Number(A, live.GraphicsMhz.Number, live.GraphicsMhz.Code, "adlx:GPUClockSpeed", 0, 10_000),
            extras);
    }

    /// <summary>VBIOS, link maximum and limit range do not change while the driver is loaded: read once, and again only if a read failed for a reason that may pass.</summary>
    private NvmlStatic StaticOf(NvmlReader nvml, int index)
    {
        return _nvmlStatic.GetOrRead(
            index,
            () => nvml.ReadStatic(index),
            read => Settled(read.Vbios.Code) && Settled(read.PcieMaxGeneration.Code) && Settled(read.PcieMaxWidth.Code)
                && Settled(read.PowerLimitMinW.Code) && Settled(read.PowerLimitMaxW.Code) && Settled(read.PowerLimitDefaultW.Code)
                && Settled(read.TemperatureSlowdownC.Code));
    }

    /// <summary>Read, or "not supported" for good. Anything else (timeout, no permission yet, a driver hiccup) is worth asking again.</summary>
    private static bool Settled(int code) => SensorMapping.StatusOf(VendorApi.Nvml, code) is ValueStatus.Ok or ValueStatus.Unsupported;
}
