using System.Runtime.InteropServices;
using PcMieru.Core.Hardware.Sensors;
using PcMieru.Core.Contracts;

namespace PcMieru.SensorHost;

/// <summary>
/// Reads Intel GPUs through ControlLib.dll (IGCL), which Intel's graphics driver installs in the Windows system directory. Every structure,
/// size, version, enum value and function signature used here is copied from Intel's public header at the commit pinned in <see cref="IgclAbi"/>
/// and nothing else (the layouts are in IgclAbi.cs and tested against literals); a value the header does not document is not called.
/// Only reading calls are made (enumerate, get properties, get state, get limits): no set, no overclock, no fan or power control.
/// The library is loaded from <c>&lt;system directory&gt;\ControlLib.dll</c> by its full path and from nowhere else (<see cref="IgclPath.Resolve"/>),
/// ctlInit gets the Level Zero flag the header says telemetry usually needs (see <see cref="IgclAbi.InitFlags"/>), every handle ctlInit gave is given back with
/// ctlClose when a stage fails or the session finds it stale, and the library is never freed: ControlLib may keep threads of its own.
/// A call that is not exported by this driver, or answers an error, is one value that says so; it never ends the other values.
/// </summary>
internal sealed unsafe partial class IgclReader
{
    // LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR: what ControlLib itself depends on is looked for in the system directory
    // (and beside it), never in the app's folder or on PATH.
    private const uint LoadFlags = 0x00000800 | 0x00000100;

    private long _apiValue;
    private readonly IntPtr[] _devices;
    private readonly Exports _fn;

    private IgclReader(IntPtr api, IntPtr[] devices, Exports fn, List<IgclDeviceFacts> facts, string loadedFrom)
    {
        _apiValue = (long)api;
        _devices = devices;
        _fn = fn;
        Devices = facts;
        LoadedFrom = loadedFrom;
    }

    /// <summary>What IGCL says about each Intel-visible device, in the form <see cref="IgclMatch"/> compares with the display adapter list.</summary>
    public IReadOnlyList<IgclDeviceFacts> Devices { get; }

    public string LoadedFrom { get; }

    /// <summary>The functions of the library the app calls, looked up by exact name. Zero means this driver does not export it.</summary>
    private sealed record Exports(
        IntPtr Init,
        IntPtr Close,
        IntPtr EnumerateDevices,
        IntPtr GetDeviceProperties,
        IntPtr PciGetProperties,
        IntPtr PciGetState,
        IntPtr EnumTemperatureSensors,
        IntPtr TemperatureGetProperties,
        IntPtr TemperatureGetState,
        IntPtr EnumFrequencyDomains,
        IntPtr FrequencyGetProperties,
        IntPtr FrequencyGetState,
        IntPtr EnumFans,
        IntPtr FanGetState,
        IntPtr EnumPowerDomains,
        IntPtr PowerGetEnergyCounter,
        IntPtr PowerGetLimits,
        IntPtr EnumMemoryModules,
        IntPtr MemoryGetProperties,
        IntPtr MemoryGetState);

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);

    /// <summary>
    /// Opens IGCL. Null (with the reason and the kind of answer) when there is no Intel driver, the path or process is not one the app loads from,
    /// the library does not start, or it lists no device. Nothing is loaded unless <see cref="IgclPath.Resolve"/> allows it.
    /// </summary>
    public static IgclReader? TryOpen(out string reason, out ValueStatus status)
    {
        status = ValueStatus.Unsupported;
        var gate = IgclPath.Resolve(Environment.SystemDirectory, File.Exists, IgclAbi.ProcessIsSupported);
        if (!gate.Allowed)
        {
            reason = gate.Reason;
            return null;
        }

        var library = LoadLibraryEx(gate.Path, IntPtr.Zero, LoadFlags);
        if (library == IntPtr.Zero)
        {
            reason = $"ControlLib.dll could not be loaded (Windows error {Marshal.GetLastPInvokeError()})";
            status = ValueStatus.Error;
            return null;
        }

        var fn = new Exports(
            Export(library, "ctlInit"),
            Export(library, "ctlClose"),
            Export(library, "ctlEnumerateDevices"),
            Export(library, "ctlGetDeviceProperties"),
            Export(library, "ctlPciGetProperties"),
            Export(library, "ctlPciGetState"),
            Export(library, "ctlEnumTemperatureSensors"),
            Export(library, "ctlTemperatureGetProperties"),
            Export(library, "ctlTemperatureGetState"),
            Export(library, "ctlEnumFrequencyDomains"),
            Export(library, "ctlFrequencyGetProperties"),
            Export(library, "ctlFrequencyGetState"),
            Export(library, "ctlEnumFans"),
            Export(library, "ctlFanGetState"),
            Export(library, "ctlEnumPowerDomains"),
            Export(library, "ctlPowerGetEnergyCounter"),
            Export(library, "ctlPowerGetLimits"),
            Export(library, "ctlEnumMemoryModules"),
            Export(library, "ctlMemoryGetProperties"),
            Export(library, "ctlMemoryGetState"));
        if (fn.Init == IntPtr.Zero || fn.Close == IntPtr.Zero || fn.EnumerateDevices == IntPtr.Zero || fn.GetDeviceProperties == IntPtr.Zero)
        {
            reason = "ControlLib.dll does not export ctlInit, ctlClose, ctlEnumerateDevices and ctlGetDeviceProperties";
            return null;
        }

        var init = default(CtlInitArgs);
        init.Size = IgclAbi.InitArgsSize;
        init.Version = IgclAbi.InitArgsVersion;
        init.AppVersion = IgclAbi.AppVersion;
        init.Flags = IgclAbi.InitFlags;
        var api = IntPtr.Zero;
        var rc = ((delegate* unmanaged<CtlInitArgs*, IntPtr*, int>)fn.Init)(&init, &api);

        // ALREADY_INITIALIZED with a handle is a library that kept an earlier init of ours (a retry after a failed open that was not closed): the
        // handle is used. Any other failure leaves no handle to close (ctlInit gave none), and the reason is shown with the Level Zero flag named.
        var initialized = (IgclResult.IsSuccess(rc) || rc == IgclResult.AlreadyInitialized) && api != IntPtr.Zero;
        if (!initialized)
        {
            reason = "ControlLib.dll did not start (with Level Zero): " + SensorMapping.Describe(VendorApi.Igcl, rc);
            var failed = SensorMapping.StatusOf(VendorApi.Igcl, rc);
            status = failed == ValueStatus.Ok ? ValueStatus.Error : failed;
            return null;
        }

        // From here on a handle is open: every failure path closes it (ctlClose) so a retry a minute later does not leak or stick on "already initialized".
        var reader = Build(fn, api, gate.Path, out reason, out status);
        if (reader is null)
        {
            CloseApi(fn, api);
        }

        return reader;
    }

    /// <summary>ctlClose of the API handle. The result is not used: a close that fails leaves nothing more the app can do, and the library stays loaded.</summary>
    private static void CloseApi(Exports fn, IntPtr api)
    {
        if (fn.Close != IntPtr.Zero && api != IntPtr.Zero)
        {
            _ = ((delegate* unmanaged<IntPtr, int>)fn.Close)(api);
        }
    }

    /// <summary>Gives the API handle back (ctlClose) when the session decides the library is stale (device lost, or its LUIDs changed). Safe to call twice.</summary>
    public void Close()
    {
        var api = Interlocked.Exchange(ref _apiValue, 0);
        if (api != 0)
        {
            CloseApi(_fn, (IntPtr)api);
        }
    }

    private static IgclReader? Build(Exports fn, IntPtr api, string path, out string reason, out ValueStatus status)
    {
        status = ValueStatus.Unsupported;
        int rc;
        // The handles: ask for the count, then for at most our own cap of them, and never read past what the driver gave back.
        uint total = 0;
        rc = ((delegate* unmanaged<IntPtr, uint*, IntPtr*, int>)fn.EnumerateDevices)(api, &total, null);
        if (!IgclResult.IsSuccess(rc))
        {
            reason = "ControlLib.dll could not list devices: " + SensorMapping.Describe(VendorApi.Igcl, rc);
            status = ValueStatus.Error;
            return null;
        }

        var handles = new IntPtr[IgclAbi.MaxDevices];
        var asked = Math.Min(total, (uint)handles.Length);
        var count = 0;
        if (asked > 0)
        {
            var got = asked;
            fixed (IntPtr* p = handles)
            {
                rc = ((delegate* unmanaged<IntPtr, uint*, IntPtr*, int>)fn.EnumerateDevices)(api, &got, p);
            }

            if (!IgclResult.IsSuccess(rc))
            {
                reason = "ControlLib.dll could not list devices: " + SensorMapping.Describe(VendorApi.Igcl, rc);
                status = ValueStatus.Error;
                return null;
            }

            count = (int)Math.Min(got, asked);
        }

        var facts = new List<IgclDeviceFacts>();
        var deviceId = stackalloc byte[IgclAbi.DeviceIdSize];
        for (var i = 0; i < count; i++)
        {
            if (handles[i] == IntPtr.Zero)
            {
                continue;
            }

            new Span<byte>(deviceId, IgclAbi.DeviceIdSize).Clear();
            var props = default(CtlDeviceAdapterProperties);
            props.Size = IgclAbi.DevicePropertiesSize;
            props.Version = IgclAbi.DevicePropertiesVersion;
            props.DeviceId = (IntPtr)deviceId;
            props.DeviceIdSize = IgclAbi.DeviceIdSize;
            if (!IgclResult.IsSuccess(((delegate* unmanaged<IntPtr, CtlDeviceAdapterProperties*, int>)fn.GetDeviceProperties)(handles[i], &props)))
            {
                continue;
            }

            // A device id that is not exactly the 8 bytes we gave, or a pointer the driver replaced, is not read as a LUID.
            var hasLuid = props.DeviceIdSize == IgclAbi.DeviceIdSize && props.DeviceId == (IntPtr)deviceId
                && IgclMatch.TryReadLuid(new ReadOnlySpan<byte>(deviceId, IgclAbi.DeviceIdSize), out _, out _);
            uint low = 0;
            var high = 0;
            if (hasLuid)
            {
                IgclMatch.TryReadLuid(new ReadOnlySpan<byte>(deviceId, IgclAbi.DeviceIdSize), out low, out high);
            }

            IgclPciAddress? pci = null;
            if (fn.PciGetProperties != IntPtr.Zero)
            {
                var pciProps = default(CtlPciProperties);
                pciProps.Size = IgclAbi.PciPropertiesSize;
                pciProps.Version = IgclAbi.StructVersion;
                if (IgclResult.IsSuccess(((delegate* unmanaged<IntPtr, CtlPciProperties*, int>)fn.PciGetProperties)(handles[i], &pciProps)))
                {
                    pci = new IgclPciAddress(pciProps.Domain, pciProps.Bus, pciProps.Device, pciProps.Function);
                }
            }

            facts.Add(new IgclDeviceFacts(
                i,
                hasLuid,
                low,
                high,
                props.DeviceType,
                props.PciVendorId,
                (props.GraphicsAdapterProperties & IgclAbi.AdapterFlagIntegrated) != 0,
                pci,
                (props.AdapterBus, props.AdapterDevice, props.AdapterFunction)));
        }

        if (facts.Count == 0)
        {
            reason = "IGCL lists no graphics device";
            return null;
        }

        reason = string.Empty;
        return new IgclReader(api, handles, fn, facts, path);
    }

    /// <summary>
    /// Everything the GPU detail view takes from IGCL for one device: each value is its own call group and its own result, so one that fails
    /// (an error, a function this driver lacks, a kind the GPU does not have) does not end the others.
    /// </summary>
    public IgclDetailRaw ReadDetail(int deviceIndex)
    {
        if (deviceIndex < 0 || deviceIndex >= _devices.Length || _devices[deviceIndex] == IntPtr.Zero)
        {
            var gone = VendorNumber.Failed(IgclResult.DeviceLost);
            return new IgclDetailRaw(gone, gone, gone, gone, gone, gone, gone, gone, gone, gone, VendorText.Failed(IgclResult.DeviceLost), gone, gone);
        }

        var device = _devices[deviceIndex];
        var link = ReadLink(device, out var maxGeneration, out var maxWidth);
        var (gpuMhz, memoryMhz) = ReadClocks(device);
        var (power, limit) = ReadPower(device);
        var (vram, used, total) = ReadMemory(device);
        return new IgclDetailRaw(
            link.Generation,
            link.Width,
            maxGeneration,
            maxWidth,
            gpuMhz,
            memoryMhz,
            ReadTemperature(device),
            ReadFan(device),
            power,
            limit,
            vram,
            used,
            total);
    }

    private static IntPtr Export(IntPtr library, string name) => NativeLibrary.TryGetExport(library, name, out var p) ? p : IntPtr.Zero;

    private (VendorNumber Generation, VendorNumber Width) ReadLink(IntPtr device, out VendorNumber maxGeneration, out VendorNumber maxWidth)
    {
        VendorNumber generation, width;
        if (_fn.PciGetState == IntPtr.Zero)
        {
            generation = width = VendorNumber.Missing;
        }
        else
        {
            var state = default(CtlPciState);
            state.Size = IgclAbi.PciStateSize;
            state.Version = IgclAbi.StructVersion;
            var rc = ((delegate* unmanaged<IntPtr, CtlPciState*, int>)_fn.PciGetState)(device, &state);
            generation = IgclResult.IsSuccess(rc) ? VendorNumber.Of(state.Gen) : VendorNumber.Failed(rc);
            width = IgclResult.IsSuccess(rc) ? VendorNumber.Of(state.Width) : VendorNumber.Failed(rc);
        }

        if (_fn.PciGetProperties == IntPtr.Zero)
        {
            maxGeneration = maxWidth = VendorNumber.Missing;
        }
        else
        {
            var props = default(CtlPciProperties);
            props.Size = IgclAbi.PciPropertiesSize;
            props.Version = IgclAbi.StructVersion;
            var rc = ((delegate* unmanaged<IntPtr, CtlPciProperties*, int>)_fn.PciGetProperties)(device, &props);
            maxGeneration = IgclResult.IsSuccess(rc) ? VendorNumber.Of(props.MaxGen) : VendorNumber.Failed(rc);
            maxWidth = IgclResult.IsSuccess(rc) ? VendorNumber.Of(props.MaxWidth) : VendorNumber.Failed(rc);
        }

        return (generation, width);
    }

    /// <summary>The handles of one kind of component, at most our own cap and never more than the driver returned.</summary>
    private int Handles(IntPtr enumerate, IntPtr device, IntPtr[] buffer, out int count)
    {
        count = 0;
        if (enumerate == IntPtr.Zero)
        {
            return SensorMapping.FunctionMissing;
        }

        var fn = (delegate* unmanaged<IntPtr, uint*, IntPtr*, int>)enumerate;
        uint available = 0;
        var rc = fn(device, &available, null);
        if (!IgclResult.IsSuccess(rc))
        {
            return rc;
        }

        var asked = Math.Min(available, (uint)buffer.Length);
        if (asked == 0)
        {
            return 0;
        }

        var got = asked;
        fixed (IntPtr* p = buffer)
        {
            rc = fn(device, &got, p);
        }

        if (!IgclResult.IsSuccess(rc))
        {
            return rc;
        }

        count = (int)Math.Min(got, asked);
        return 0;
    }

    private VendorNumber ReadTemperature(IntPtr device)
    {
        var handles = new IntPtr[IgclAbi.MaxHandlesPerKind];
        var rc = Handles(_fn.EnumTemperatureSensors, device, handles, out var count);
        if (rc != 0)
        {
            return VendorNumber.Failed(rc);
        }

        if (_fn.TemperatureGetProperties == IntPtr.Zero || _fn.TemperatureGetState == IntPtr.Zero)
        {
            return VendorNumber.Missing;
        }

        var best = double.NaN;
        var firstFailure = 0;
        var seenGpuSensor = false;
        for (var i = 0; i < count; i++)
        {
            var props = default(CtlTempProperties);
            props.Size = IgclAbi.TempPropertiesSize;
            props.Version = IgclAbi.StructVersion;
            var prc = ((delegate* unmanaged<IntPtr, CtlTempProperties*, int>)_fn.TemperatureGetProperties)(handles[i], &props);
            if (!IgclResult.IsSuccess(prc))
            {
                firstFailure = firstFailure == 0 ? prc : firstFailure;
                continue;
            }

            if (props.Type != IgclAbi.TempSensorGpu)
            {
                continue;
            }

            seenGpuSensor = true;
            double celsius = 0;
            var src = ((delegate* unmanaged<IntPtr, double*, int>)_fn.TemperatureGetState)(handles[i], &celsius);
            if (!IgclResult.IsSuccess(src))
            {
                firstFailure = firstFailure == 0 ? src : firstFailure;
                continue;
            }

            if (double.IsFinite(celsius) && (double.IsNaN(best) || celsius > best))
            {
                best = celsius;
            }
        }

        if (!double.IsNaN(best))
        {
            return VendorNumber.Of(best);
        }

        if (firstFailure != 0)
        {
            return VendorNumber.Failed(firstFailure);
        }

        return VendorNumber.Failed(seenGpuSensor ? IgclResult.ValueUnknown : IgclResult.NoneListed);
    }

    private (VendorNumber Gpu, VendorNumber Memory) ReadClocks(IntPtr device)
    {
        var handles = new IntPtr[IgclAbi.MaxHandlesPerKind];
        var rc = Handles(_fn.EnumFrequencyDomains, device, handles, out var count);
        if (rc != 0)
        {
            var failed = VendorNumber.Failed(rc);
            return (failed, failed);
        }

        if (_fn.FrequencyGetProperties == IntPtr.Zero || _fn.FrequencyGetState == IntPtr.Zero)
        {
            return (VendorNumber.Missing, VendorNumber.Missing);
        }

        return (ReadDomain(handles, count, IgclAbi.FreqDomainGpu), ReadDomain(handles, count, IgclAbi.FreqDomainMemory));
    }

    // The one domain of this type. None is "the driver lists none"; two of one type is not guessed between.
    private VendorNumber ReadDomain(IntPtr[] handles, int count, int domain)
    {
        var chosen = IntPtr.Zero;
        var matches = 0;
        var firstFailure = 0;
        for (var i = 0; i < count; i++)
        {
            var props = default(CtlFreqProperties);
            props.Size = IgclAbi.FreqPropertiesSize;
            props.Version = IgclAbi.StructVersion;
            var rc = ((delegate* unmanaged<IntPtr, CtlFreqProperties*, int>)_fn.FrequencyGetProperties)(handles[i], &props);
            if (!IgclResult.IsSuccess(rc))
            {
                firstFailure = firstFailure == 0 ? rc : firstFailure;
                continue;
            }

            if (props.Type == domain)
            {
                chosen = handles[i];
                matches++;
            }
        }

        if (matches > 1)
        {
            return VendorNumber.Failed(IgclResult.MoreThanOneListed);
        }

        if (matches == 0)
        {
            return VendorNumber.Failed(firstFailure != 0 ? firstFailure : IgclResult.NoneListed);
        }

        var state = default(CtlFreqState);
        state.Size = IgclAbi.FreqStateSize;
        state.Version = IgclAbi.StructVersion;
        var src = ((delegate* unmanaged<IntPtr, CtlFreqState*, int>)_fn.FrequencyGetState)(chosen, &state);
        return IgclResult.IsSuccess(src) ? VendorNumber.Of(state.Actual) : VendorNumber.Failed(src);
    }

    // Fan 0 only, in rpm. A card with no fan lists none; the header's -1 ("cannot be measured") is turned into "not known" by the mapper.
    private VendorNumber ReadFan(IntPtr device)
    {
        var handles = new IntPtr[IgclAbi.MaxHandlesPerKind];
        var rc = Handles(_fn.EnumFans, device, handles, out var count);
        if (rc != 0)
        {
            return VendorNumber.Failed(rc);
        }

        if (count == 0)
        {
            return VendorNumber.Failed(IgclResult.NoneListed);
        }

        if (_fn.FanGetState == IntPtr.Zero)
        {
            return VendorNumber.Missing;
        }

        var speed = 0;
        var src = ((delegate* unmanaged<IntPtr, int, int*, int>)_fn.FanGetState)(handles[0], IgclAbi.FanUnitsRpm, &speed);
        return IgclResult.IsSuccess(src) ? VendorNumber.Of(speed) : VendorNumber.Failed(src);
    }

    // The sustained power limit is read only when IGCL lists exactly one power domain: the header does not say which domain is the chip's or the
    // board's, so with more than one nothing is picked or summed. The ENERGY COUNTER is not read at all: its power would be shown as the GPU's power
    // and the scope of the domain is not confirmed (SPEC 3.3: chip and board are not substituted for each other), so the mapper does not use it
    // and the call is not made. IgclEnergyTracker and IgclUnits.TryWattsFromEnergy stay, tested, for the day the scope is confirmed on hardware.
    private (VendorNumber Power, VendorNumber Limit) ReadPower(IntPtr device)
    {
        var handles = new IntPtr[IgclAbi.MaxHandlesPerKind];
        var rc = Handles(_fn.EnumPowerDomains, device, handles, out var count);
        if (rc != 0)
        {
            var failed = VendorNumber.Failed(rc);
            return (failed, failed);
        }

        if (count == 0)
        {
            var none = VendorNumber.Failed(IgclResult.NoneListed);
            return (none, none);
        }

        if (count > 1)
        {
            var many = VendorNumber.Failed(IgclResult.MoreThanOneListed);
            return (many, many);
        }

        var power = VendorNumber.Failed(IgclResult.ValueUnknown);
        if (_fn.PowerGetLimits == IntPtr.Zero)
        {
            return (power, VendorNumber.Missing);
        }

        var limits = default(CtlPowerLimits);
        limits.Size = IgclAbi.PowerLimitsSize;
        limits.Version = IgclAbi.StructVersion;
        var lrc = ((delegate* unmanaged<IntPtr, CtlPowerLimits*, int>)_fn.PowerGetLimits)(handles[0], &limits);
        if (!IgclResult.IsSuccess(lrc))
        {
            return (power, VendorNumber.Failed(lrc));
        }

        // Disabled is its own answer (there is no limit to show); an enabled limit the driver gives as a number that is not usable is "not known".
        if (limits.SustainedEnabled == 0)
        {
            return (power, VendorNumber.Failed(IgclResult.LimitDisabled));
        }

        return (power, IgclUnits.TryWattsFromMilliwatts(limits.SustainedPowerMilliwatts, out var watts)
            ? VendorNumber.Of(watts)
            : VendorNumber.Failed(IgclResult.ValueUnknown));
    }

    // Video memory is the one module whose location is the device. Shared system memory is not VRAM; two device modules are not summed or guessed.
    private (VendorText Type, VendorNumber Used, VendorNumber Total) ReadMemory(IntPtr device)
    {
        var handles = new IntPtr[IgclAbi.MaxHandlesPerKind];
        var rc = Handles(_fn.EnumMemoryModules, device, handles, out var count);
        if (rc != 0)
        {
            return Memory(VendorText.Failed(rc), VendorNumber.Failed(rc), VendorNumber.Failed(rc));
        }

        if (count == 0)
        {
            return Memory(VendorText.Failed(IgclResult.NoneListed), VendorNumber.Failed(IgclResult.NoneListed), VendorNumber.Failed(IgclResult.NoneListed));
        }

        if (_fn.MemoryGetProperties == IntPtr.Zero || _fn.MemoryGetState == IntPtr.Zero)
        {
            return Memory(VendorText.Missing, VendorNumber.Missing, VendorNumber.Missing);
        }

        var deviceModule = IntPtr.Zero;
        var deviceType = 0;
        var deviceModules = 0;
        var systemModules = 0;
        var firstFailure = 0;
        for (var i = 0; i < count; i++)
        {
            var props = default(CtlMemProperties);
            props.Size = IgclAbi.MemPropertiesSize;
            props.Version = IgclAbi.StructVersion;
            var prc = ((delegate* unmanaged<IntPtr, CtlMemProperties*, int>)_fn.MemoryGetProperties)(handles[i], &props);
            if (!IgclResult.IsSuccess(prc))
            {
                firstFailure = firstFailure == 0 ? prc : firstFailure;
                continue;
            }

            if (props.Location == IgclAbi.MemLocationDevice)
            {
                deviceModule = handles[i];
                deviceType = props.Type;
                deviceModules++;
            }
            else if (props.Location == IgclAbi.MemLocationSystem)
            {
                systemModules++;
            }
        }

        if (deviceModules > 1)
        {
            return Memory(VendorText.Failed(IgclResult.MoreThanOneListed), VendorNumber.Failed(IgclResult.MoreThanOneListed), VendorNumber.Failed(IgclResult.MoreThanOneListed));
        }

        if (deviceModules == 0)
        {
            var code = systemModules > 0 ? IgclResult.SharedSystemMemory : (firstFailure != 0 ? firstFailure : IgclResult.ValueUnknown);
            return Memory(VendorText.Failed(code), VendorNumber.Failed(code), VendorNumber.Failed(code));
        }

        var name = IgclUnits.MemoryTypeName(deviceType);
        var type = name is null ? VendorText.Failed(IgclResult.ValueUnknown) : VendorText.Of(name);
        var state = default(CtlMemState);
        state.Size = IgclAbi.MemStateSize;
        state.Version = IgclAbi.StructVersion;
        var src = ((delegate* unmanaged<IntPtr, CtlMemState*, int>)_fn.MemoryGetState)(deviceModule, &state);
        if (!IgclResult.IsSuccess(src))
        {
            return Memory(type, VendorNumber.Failed(src), VendorNumber.Failed(src));
        }

        return IgclUnits.TryUsedBytes(state.Free, state.TotalSize, out var used, out var total)
            ? Memory(type, VendorNumber.Of(used), VendorNumber.Of(total))
            : Memory(type, VendorNumber.Failed(IgclResult.ValueUnknown), VendorNumber.Failed(IgclResult.ValueUnknown));
    }

    private static (VendorText Type, VendorNumber Used, VendorNumber Total) Memory(VendorText type, VendorNumber used, VendorNumber total) => (type, used, total);
}
