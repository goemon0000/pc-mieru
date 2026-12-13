using System.Runtime.InteropServices;

namespace PcMieru.Core.Hardware.Native;

internal sealed record DxgiAdapter(
    string Name,
    uint VendorId,
    uint DeviceId,
    uint SubsystemId,
    uint Revision,
    ulong DedicatedVideoBytes,
    ulong DedicatedSystemBytes,
    ulong SharedSystemBytes,
    uint LuidLow,
    int LuidHigh,
    uint Flags)
{
    public const uint SoftwareFlag = 2;

    public bool IsSoftware => (Flags & SoftwareFlag) != 0;

    /// <summary>Same spelling as the PDH GPU engine counters, so the two can be joined.</summary>
    public string LuidText => $"luid_0x{(uint)LuidHigh:x8}_0x{LuidLow:x8}";
}

/// <summary>PCI bus/device/function the kernel reports for an adapter, and whether Windows labels it as part of a hybrid pair.</summary>
internal sealed record KmtAdapterInfo(uint Bus, uint Device, uint Function, bool? HybridIntegrated, bool? HybridDiscrete, uint? TypeFlags = null)
{
    // d3dkmthk.h (Windows SDK 10.0.26100.0), D3DKMT_ADAPTERTYPE: Detachable follows SupportSetTimingsFromVidPn.
    private const uint DetachableFlag = 1u << 10;

    internal static Value<bool> ReadDetachable(KmtAdapterInfo? adapter)
    {
        const string source = "d3dkmt:KMTQAITYPE_ADAPTERTYPE";
        return adapter?.TypeFlags is { } flags
            ? Value.Ok((flags & DetachableFlag) != 0, source)
            : Value.Unsupported<bool>(source, "adapterTypeFlagsUnavailable");
    }

    /// <summary>The kernel gives a paravirtualized or remote copy of a GPU an all-ones address instead of a PCI location.</summary>
    public bool HasPciAddress => Bus != uint.MaxValue && Device != ushort.MaxValue && Function != ushort.MaxValue;
}

/// <summary>The adapter list and whether it is the whole list (see <see cref="Dxgi.EnumerateChecked"/>).</summary>
internal sealed record DxgiScan(IReadOnlyList<DxgiAdapter> Adapters, bool Complete);

/// <summary>
/// One <c>IDXGIAdapter1</c> reference (<see cref="Adapter"/>) with what DXGI and the display kernel driver say about it: the description with the
/// LUID, and the PCI location (null when the kernel gives none). Dispose releases the COM reference once; the pointer is zero afterwards.
/// </summary>
internal sealed class DxgiAdapterLease : IDisposable
{
    private IntPtr _adapter;

    public DxgiAdapterLease(IntPtr adapter, DxgiAdapter description, KmtAdapterInfo? pci)
    {
        _adapter = adapter;
        Description = description;
        Pci = pci;
    }

    /// <summary>The <c>IDXGIAdapter1*</c>, or zero after Dispose.</summary>
    public IntPtr Adapter => _adapter;

    public DxgiAdapter Description { get; }

    public KmtAdapterInfo? Pci { get; }

    public void Dispose() => Dxgi.ReleaseCom(Interlocked.Exchange(ref _adapter, IntPtr.Zero));
}

internal static partial class DxgiNative
{
    [DllImport("dxgi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct Desc1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }
}

internal static partial class D3dKmt
{
    [StructLayout(LayoutKind.Sequential)]
    public struct OpenAdapterFromLuid
    {
        public uint LuidLow;
        public int LuidHigh;
        public uint Adapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct QueryAdapterInfo
    {
        public uint Adapter;
        public int Type;
        public IntPtr Data;
        public uint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CloseAdapter
    {
        public uint Adapter;
    }

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapterFromLuid args);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int D3DKMTQueryAdapterInfo(ref QueryAdapterInfo args);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int D3DKMTCloseAdapter(ref CloseAdapter args);
}

/// <summary>
/// DXGI adapter list through the COM vtable (no interop assembly). Only read calls: CreateDXGIFactory1, EnumAdapters1, GetDesc1, Release.
/// </summary>
internal static unsafe class Dxgi
{
    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private const int ReleaseSlot = 2;
    private const int EnumAdapters1Slot = 12;
    private const int GetDesc1Slot = 10;
    private const uint KmtAdapterAddress = 6;
    private const uint KmtAdapterType = 15;

    private static readonly Guid IidFactory4 = new("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
    private static readonly Guid IidAdapter1 = new("29038f61-3839-4626-91fd-086879011a05");
    private const int EnumAdapterByLuidSlot = 26; // IUnknown 0-2, IDXGIObject 3-6, Factory 7-11, Factory1 12-13, Factory2 14-24, Factory3 25, Factory4 26
    private const int MaxAdapters = 32;
    private const int ErrorNotFound = unchecked((int)0x887A0002); // DXGI_ERROR_NOT_FOUND: the normal end of the list

    public static IReadOnlyList<DxgiAdapter>? Enumerate(out int hresult) => EnumerateChecked(out hresult)?.Adapters;

    /// <summary>
    /// The same list, with a statement whether it is the whole list: false when DXGI ended it with an error other than "no more adapters",
    /// an adapter's description could not be read, or the cap was reached. The GPU check refuses to pick a target from a list it cannot trust.
    /// </summary>
    public static DxgiScan? EnumerateChecked(out int hresult)
    {
        var iid = IidFactory1;
        hresult = DxgiNative.CreateDXGIFactory1(ref iid, out var factory);
        if (hresult < 0 || factory == IntPtr.Zero)
        {
            return null;
        }

        var list = new List<DxgiAdapter>();
        var ended = false; // DXGI said "no more adapters"
        var clean = true; // every adapter listed could be described
        try
        {
            var vtbl = *(IntPtr**)factory;
            var enumAdapters = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[EnumAdapters1Slot];
            for (uint i = 0; i < MaxAdapters; i++)
            {
                IntPtr adapter;
                var hr = enumAdapters(factory, i, &adapter);
                if (hr < 0)
                {
                    ended = hr == ErrorNotFound;
                    break;
                }

                try
                {
                    var described = Describe(adapter);
                    if (described is null)
                    {
                        clean = false;
                    }
                    else
                    {
                        list.Add(described);
                    }
                }
                finally
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)adapter)[ReleaseSlot])(adapter);
                }
            }
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(factory)[ReleaseSlot])(factory);
        }

        return new DxgiScan(list, ended && clean);
    }

    /// <summary>
    /// The <c>IDXGIAdapter1</c> whose LUID is the one asked for, or null when there is none (or DXGI fails; see <paramref name="hresult"/>). The
    /// caller owns the returned lease and must dispose it. The LUID and the PCI location in it are what DXGI and the display kernel driver report
    /// for the adapter that came back, so the caller can check that it is the one it meant. No D3D device is created here.
    /// </summary>
    public static DxgiAdapterLease? TryOpenAdapter(uint luidLow, int luidHigh, out int hresult)
    {
        var iid = IidFactory4;
        hresult = DxgiNative.CreateDXGIFactory1(ref iid, out var factory);
        if (hresult < 0 || factory == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var enumByLuid = (delegate* unmanaged[Stdcall]<IntPtr, long, Guid*, IntPtr*, int>)Vtbl(factory)[EnumAdapterByLuidSlot];
            var adapterIid = IidAdapter1;
            IntPtr adapter = IntPtr.Zero;
            hresult = enumByLuid(factory, ((long)luidHigh << 32) | luidLow, &adapterIid, &adapter);
            if (hresult < 0 || adapter == IntPtr.Zero)
            {
                return null;
            }

            var described = Describe(adapter);
            if (described is null || described.LuidLow != luidLow || described.LuidHigh != luidHigh)
            {
                // Not the adapter that was asked for (or not readable): hand nothing back rather than something that might be another card.
                ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(adapter)[ReleaseSlot])(adapter);
                return null;
            }

            return new DxgiAdapterLease(adapter, described, QueryKmt(described.LuidLow, described.LuidHigh));
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(factory)[ReleaseSlot])(factory);
        }
    }

    /// <summary>Releases one COM reference. Used by <see cref="DxgiAdapterLease"/>.</summary>
    internal static void ReleaseCom(IntPtr obj)
    {
        if (obj != IntPtr.Zero)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(obj)[ReleaseSlot])(obj);
        }
    }

    internal static DxgiAdapter? Describe(IntPtr adapter)
    {
        var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, DxgiNative.Desc1*, int>)Vtbl(adapter)[GetDesc1Slot];
        DxgiNative.Desc1 d = default;
        if (getDesc(adapter, &d) < 0)
        {
            return null;
        }

        return new DxgiAdapter(
            new string(d.Description).TrimEnd('\0').Trim(),
            d.VendorId,
            d.DeviceId,
            d.SubSysId,
            d.Revision,
            d.DedicatedVideoMemory,
            d.DedicatedSystemMemory,
            d.SharedSystemMemory,
            d.LuidLow,
            d.LuidHigh,
            d.Flags);
    }

    private static IntPtr* Vtbl(IntPtr obj) => *(IntPtr**)obj;

    /// <summary>PCI address (and hybrid flags) from the display kernel driver. Read-only queries on an adapter opened by LUID.</summary>
    public static KmtAdapterInfo? QueryKmt(uint luidLow, int luidHigh)
    {
        var open = new D3dKmt.OpenAdapterFromLuid { LuidLow = luidLow, LuidHigh = luidHigh };
        if (D3dKmt.D3DKMTOpenAdapterFromLuid(ref open) != 0 || open.Adapter == 0)
        {
            return null;
        }

        try
        {
            var addr = stackalloc uint[3];
            var q = new D3dKmt.QueryAdapterInfo { Adapter = open.Adapter, Type = (int)KmtAdapterAddress, Data = (IntPtr)addr, Size = 12 };
            if (D3dKmt.D3DKMTQueryAdapterInfo(ref q) != 0)
            {
                return null;
            }

            uint bus = addr[0], device = addr[1], function = addr[2];
            uint? flags = null;
            bool? integrated = null;
            bool? discrete = null;
            var typeBuf = stackalloc uint[1];
            typeBuf[0] = 0;
            var qt = new D3dKmt.QueryAdapterInfo { Adapter = open.Adapter, Type = (int)KmtAdapterType, Data = (IntPtr)typeBuf, Size = 4 };
            if (D3dKmt.D3DKMTQueryAdapterInfo(ref qt) == 0)
            {
                // D3DKMT_ADAPTERTYPE flags: bit 4 HybridDiscrete, bit 5 HybridIntegrated. Only set on hybrid-graphics systems.
                flags = typeBuf[0];
                discrete = (typeBuf[0] & 0x10) != 0 ? true : null;
                integrated = (typeBuf[0] & 0x20) != 0 ? true : null;
            }

            return new KmtAdapterInfo(bus, device, function, integrated, discrete, flags);
        }
        finally
        {
            var close = new D3dKmt.CloseAdapter { Adapter = open.Adapter };
            D3dKmt.D3DKMTCloseAdapter(ref close);
        }
    }
}
