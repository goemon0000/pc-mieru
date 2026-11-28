using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.Checks.Load;

/// <summary>Counts the COM references one GPU run takes and gives back, so "every pointer released exactly once" is a number a test can read.</summary>
internal sealed class ComLedger
{
    private int _acquired;
    private int _released;
    private int _checkpoints;

    /// <summary>Test seam: the Nth checkpoint of the device build throws, to prove that a failure half way releases what was made so far.</summary>
    public int? FailAtCheckpoint { get; set; }

    public int Acquired => Volatile.Read(ref _acquired);

    public int Released => Volatile.Read(ref _released);

    /// <summary>The pointer is now owned and must be given back through <see cref="Release"/>. A zero pointer is not a reference.</summary>
    public IntPtr Own(IntPtr pointer)
    {
        if (pointer != IntPtr.Zero)
        {
            Interlocked.Increment(ref _acquired);
        }

        return pointer;
    }

    /// <summary>Releases the reference once and zeroes the variable, so a second call (or a failure path that runs it again) releases nothing.</summary>
    public void Release(ref IntPtr pointer)
    {
        var taken = Interlocked.Exchange(ref pointer, IntPtr.Zero);
        if (taken == IntPtr.Zero)
        {
            return;
        }

        unsafe
        {
            ((delegate* unmanaged<IntPtr, uint>)(*(IntPtr**)taken)[2])(taken);
        }

        Interlocked.Increment(ref _released);
    }

    internal void Checkpoint()
    {
        if (Interlocked.Increment(ref _checkpoints) == FailAtCheckpoint)
        {
            throw new GpuDeviceException(unchecked((int)0x80004005), "injected failure");
        }
    }
}

/// <summary>A D3D call that failed while the device was being built (or the device could not be made). Carries the HRESULT.</summary>
internal sealed class GpuDeviceException : Exception
{
    public GpuDeviceException(int hresult, string what)
        : base($"{what} failed: 0x{hresult:X8}")
    {
        HResult = hresult;
        What = what;
    }

    public string What { get; }
}

/// <summary>The adapter of a created device, read back from the device itself (DXGI), never taken from what was asked for.</summary>
internal readonly record struct GpuDeviceIdentity(GpuLuid Luid, bool IsSoftware, string Name);

internal enum GpuCallStatus
{
    Ok,

    /// <summary>The call's own deadline passed with the work not finished.</summary>
    TimedOut,

    /// <summary>The call returned an error HRESULT that is not a lost device.</summary>
    Failed,

    /// <summary>DEVICE_REMOVED, DEVICE_RESET, DEVICE_HUNG or a driver internal error. No work is sent to a lost device again.</summary>
    DeviceLost,
}

/// <summary>The outcome of one D3D step. The HRESULT is kept as it was; RemovedReason is GetDeviceRemovedReason when the device was lost.</summary>
internal readonly record struct GpuCallResult(GpuCallStatus Status, int HResult, int RemovedReason, string Op)
{
    public bool Ok => Status == GpuCallStatus.Ok;

    public static GpuCallResult Success(string op) => new(GpuCallStatus.Ok, 0, 0, op);

    public static GpuCallResult Timeout(string op) => new(GpuCallStatus.TimedOut, 0, 0, op);

    public override string ToString() => Ok ? $"{Op} ok" : $"{Op} {Status} 0x{HResult:X8} removed=0x{RemovedReason:X8}";
}

/// <summary>What the load needs of a device. The real one is <see cref="D3D11Compute"/>; tests put corruption or a hang behind the same door.</summary>
internal interface IGpuCompute : IDisposable
{
    int Elements { get; }

    GpuDeviceIdentity Identity { get; }

    /// <summary>One batch to its end, or the deadline. Never waits past <paramref name="deadline"/> in managed code (a call stuck in the driver is the supervisor's business).</summary>
    GpuCallResult Dispatch(uint seed, uint iters, TimeSpan deadline);

    /// <summary>Copies the result to the staging buffer and reads <paramref name="count"/> values back, within <paramref name="deadline"/> for the whole of it.</summary>
    GpuCallResult ReadBack(int count, TimeSpan deadline, out uint[] values);
}

/// <summary>Where a device comes from. The product passes the adapter of the verified target; the tests pass WARP. Not a switch for the product.</summary>
internal interface IGpuDeviceSource
{
    int Create(out IntPtr device, out IntPtr context);
}

/// <summary>The device of the adapter pointer a <see cref="DxgiAdapterLease"/> holds. The driver type is UNKNOWN, which D3D requires with an adapter.</summary>
internal sealed class AdapterDeviceSource(IntPtr adapter) : IGpuDeviceSource
{
    public int Create(out IntPtr device, out IntPtr context) => D3D11Native.CreateDevice(adapter, 0, out device, out context);
}

internal static unsafe class D3D11Native
{
    /// <summary>D3D11CreateDevice at feature level 11.0 (cs_5_0 needs it). <paramref name="driverType"/> 0 = UNKNOWN (with an adapter), 5 = WARP (tests only).</summary>
    public static int CreateDevice(IntPtr adapter, int driverType, out IntPtr device, out IntPtr context)
    {
        int level = 0xb000;
        int got;
        IntPtr dev, ctx;
        var hr = D3D11CreateDevice(adapter, driverType, IntPtr.Zero, 0, &level, 1, 7, &dev, &got, &ctx);
        device = hr >= 0 ? dev : IntPtr.Zero;
        context = hr >= 0 ? ctx : IntPtr.Zero;
        return hr;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        int* featureLevels, uint levels, uint sdkVersion, IntPtr* device, int* level, IntPtr* context);
}

/// <summary>
/// The D3D11 compute port (DESIGN-D 1, 3.1, 3.3): one integer compute shader, a UAV buffer, a staging buffer for the answer check and an event
/// query, called through the vtables of d3d11.h with no wrapper library. The numbers of the vtable slots are d3d11.h's declaration order and are
/// pinned by running every one of them against WARP in the tests.
/// <para>
/// Every COM reference is taken through a <see cref="ComLedger"/> and given back once, by <see cref="Dispose"/> (also on a failure while the device
/// is being built). The instance must only be used, and disposed, on the one thread that made it; nothing outside that thread releases a pointer.
/// The device is made from the adapter the caller hands in and then asked which adapter it is (<see cref="Identity"/>): it is the caller's job to
/// refuse a device that is not the target. There is no adapter index here, no auto selection and no fallback.
/// </para>
/// </summary>
internal sealed unsafe class D3D11Compute : IGpuCompute
{
    public const int ThreadsPerGroup = 256;
    private const int DxgiErrorWasStillDrawing = unchecked((int)0x887A000A);

    private readonly ComLedger _ledger;
    private IntPtr _device, _context, _shader, _buffer, _uav, _staging, _cbuffer, _query;
    private readonly PreciseWait _wait = new(); // made and closed with the device, used only by its owner thread

    private D3D11Compute(ComLedger ledger, int groups)
    {
        _ledger = ledger;
        Elements = groups * ThreadsPerGroup;
    }

    public int Elements { get; }

    public GpuDeviceIdentity Identity { get; private set; }

    /// <summary>The HLSL. Integer only, so the CPU makes the same answer (<see cref="Reference"/>).</summary>
    public const string Hlsl = @"
cbuffer P : register(b0) { uint seed; uint iters; uint pad0; uint pad1; };
RWStructuredBuffer<uint> o : register(u0);
[numthreads(256, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint x = id.x * 0x9E3779B9u + seed;
    uint y = x ^ 0xA5A5A5A5u;
    [loop] for (uint i = 0; i < iters; i++)
    {
        x ^= x << 13; x ^= x >> 17; x ^= x << 5;
        y = y * 1664525u + 1013904223u;
        x += y ^ (x >> 3);
    }
    o[id.x] = x;
}";

    /// <summary>The shader on the CPU: what the GPU has to answer.</summary>
    public static uint Reference(uint index, uint seed, uint iters)
    {
        unchecked
        {
            uint x = index * 0x9E3779B9u + seed;
            uint y = x ^ 0xA5A5A5A5u;
            for (uint i = 0; i < iters; i++)
            {
                x ^= x << 13;
                x ^= x >> 17;
                x ^= x << 5;
                y = y * 1664525u + 1013904223u;
                x += y ^ (x >> 3);
            }

            return x;
        }
    }

    /// <summary>
    /// Builds the device and everything on it. Throws <see cref="GpuDeviceException"/> (after releasing what was made) when any step fails; the
    /// result is never half made.
    /// </summary>
    public static D3D11Compute Create(IGpuDeviceSource source, int groups, ComLedger ledger)
    {
        var compute = new D3D11Compute(ledger, groups);
        try
        {
            compute.Build(source);
            return compute;
        }
        catch
        {
            compute.Dispose();
            throw;
        }
    }

    public GpuCallResult Dispatch(uint seed, uint iters, TimeSpan deadline)
    {
        var cb = stackalloc uint[4] { seed, iters, 0, 0 };
        ((delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr, void*, uint, uint, void>)Slot(_context, 48))(_context, _cbuffer, 0, IntPtr.Zero, cb, 0, 0); // UpdateSubresource
        ((delegate* unmanaged<IntPtr, uint, uint, uint, void>)Slot(_context, 41))(_context, (uint)(Elements / ThreadsPerGroup), 1, 1); // Dispatch
        EndAndFlush();
        return WaitQuery("Dispatch", Stopwatch.StartNew(), deadline);
    }

    public GpuCallResult ReadBack(int count, TimeSpan deadline, out uint[] values)
    {
        values = [];
        var sw = Stopwatch.StartNew();
        count = Math.Min(count, Elements);
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)Slot(_context, 47))(_context, _staging, _buffer); // CopyResource
        EndAndFlush();

        // The copy is finished when the event query says so; only then is the staging buffer asked for (DO_NOT_WAIT: a not-yet-ready Map is
        // polled, never blocked on, so the deadline holds).
        var copied = WaitQuery("CopyResource", sw, deadline);
        if (!copied.Ok)
        {
            return copied;
        }

        var mapped = stackalloc byte[16];
        while (true)
        {
            var hr = ((delegate* unmanaged<IntPtr, IntPtr, uint, int, uint, void*, int>)Slot(_context, 14))(_context, _staging, 0, 1 /*READ*/, 0x100000 /*DO_NOT_WAIT*/, mapped);
            if (hr >= 0)
            {
                break;
            }

            if (hr != DxgiErrorWasStillDrawing)
            {
                return Fail("Map", hr);
            }

            if (sw.Elapsed > deadline)
            {
                return GpuCallResult.Timeout("Map");
            }

            Pause(sw);
        }

        try
        {
            values = new ReadOnlySpan<uint>(*(void**)mapped, count).ToArray();
        }
        finally
        {
            ((delegate* unmanaged<IntPtr, IntPtr, uint, void>)Slot(_context, 15))(_context, _staging, 0); // Unmap
        }

        return GpuCallResult.Success("ReadBack");
    }

    /// <summary>Gives every reference back, once. Safe to call again and after a failed build; call it on the thread that made the device.</summary>
    public void Dispose()
    {
        if (_context != IntPtr.Zero)
        {
            ((delegate* unmanaged<IntPtr, void>)Slot(_context, 110))(_context); // ClearState: drop what was bound
        }

        _ledger.Release(ref _query);
        _ledger.Release(ref _cbuffer);
        _ledger.Release(ref _staging);
        _ledger.Release(ref _uav);
        _ledger.Release(ref _buffer);
        _ledger.Release(ref _shader);
        _ledger.Release(ref _context);
        _ledger.Release(ref _device);
        _wait.Dispose();
    }

    /// <summary>Compiles the shader for cs_5_0. Needs no device; the tests use it to see that the HLSL builds.</summary>
    public static int CompileForTest(ComLedger ledger) => Compile(ledger).Length;

    private void Build(IGpuDeviceSource source)
    {
        var hr = source.Create(out var device, out var context);
        _device = _ledger.Own(device);
        _context = _ledger.Own(context);
        if (hr < 0)
        {
            throw new GpuDeviceException(hr, "D3D11CreateDevice");
        }

        _ledger.Checkpoint();
        Identity = DescribeDevice();
        _ledger.Checkpoint();

        var bytecode = Compile(_ledger);
        IntPtr shader;
        fixed (byte* p = bytecode)
        {
            Check(((delegate* unmanaged<IntPtr, byte*, nuint, IntPtr, IntPtr*, int>)Slot(_device, 18))(_device, p, (nuint)bytecode.Length, IntPtr.Zero, &shader), "CreateComputeShader");
        }

        _shader = _ledger.Own(shader);
        _ledger.Checkpoint();

        var desc = new BufferDesc { ByteWidth = (uint)(Elements * 4), Usage = 0, BindFlags = 0x80, MiscFlags = 0x40, StructureByteStride = 4 };
        IntPtr buffer;
        Check(CreateBuffer(&desc, &buffer), "CreateBuffer(uav)");
        _buffer = _ledger.Own(buffer);
        _ledger.Checkpoint();

        var uavDesc = stackalloc uint[5] { 0 /*UNKNOWN*/, 1 /*BUFFER*/, 0, (uint)Elements, 0 };
        IntPtr uav;
        Check(((delegate* unmanaged<IntPtr, IntPtr, uint*, IntPtr*, int>)Slot(_device, 8))(_device, _buffer, uavDesc, &uav), "CreateUnorderedAccessView");
        _uav = _ledger.Own(uav);
        _ledger.Checkpoint();

        var stagingDesc = desc with { Usage = 3 /*STAGING*/, BindFlags = 0, CpuAccessFlags = 0x20000 /*READ*/, MiscFlags = 0, StructureByteStride = 0 };
        IntPtr staging;
        Check(CreateBuffer(&stagingDesc, &staging), "CreateBuffer(staging)");
        _staging = _ledger.Own(staging);
        _ledger.Checkpoint();

        var constantDesc = new BufferDesc { ByteWidth = 16, Usage = 0, BindFlags = 0x4 /*CONSTANT*/ };
        IntPtr constant;
        Check(CreateBuffer(&constantDesc, &constant), "CreateBuffer(cb)");
        _cbuffer = _ledger.Own(constant);
        _ledger.Checkpoint();

        var queryDesc = stackalloc uint[2] { 0 /*D3D11_QUERY_EVENT*/, 0 };
        IntPtr query;
        Check(((delegate* unmanaged<IntPtr, uint*, IntPtr*, int>)Slot(_device, 24))(_device, queryDesc, &query), "CreateQuery");
        _query = _ledger.Own(query);
        _ledger.Checkpoint();

        IntPtr shaderPtr = _shader, uavPtr = _uav, cbPtr = _cbuffer;
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, uint, void>)Slot(_context, 69))(_context, shaderPtr, IntPtr.Zero, 0); // CSSetShader
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, uint*, void>)Slot(_context, 68))(_context, 0, 1, &uavPtr, null); // CSSetUnorderedAccessViews
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)Slot(_context, 71))(_context, 0, 1, &cbPtr); // CSSetConstantBuffers
    }

    private void EndAndFlush()
    {
        ((delegate* unmanaged<IntPtr, IntPtr, void>)Slot(_context, 28))(_context, _query); // End
        ((delegate* unmanaged<IntPtr, void>)Slot(_context, 111))(_context); // Flush
    }

    // Polls the event query until it is signalled or the deadline passes. GetData on an event query is not a wait.
    private GpuCallResult WaitQuery(string op, Stopwatch sw, TimeSpan deadline)
    {
        uint done = 0;
        while (true)
        {
            var hr = ((delegate* unmanaged<IntPtr, IntPtr, void*, uint, uint, int>)Slot(_context, 29))(_context, _query, &done, 4, 0); // GetData
            if (hr == 0)
            {
                return GpuCallResult.Success(op);
            }

            if (hr < 0)
            {
                return Fail(op, hr);
            }

            if (sw.Elapsed > deadline)
            {
                return GpuCallResult.Timeout(op);
            }

            Pause(sw);
        }
    }

    // The first 2 ms spin politely; after that wait half a millisecond on a high-resolution timer (not Thread.Sleep(1): that is a whole tick, and the
    // poll's lag would be idle time in every batch) so a long batch does not burn a core.
    private void Pause(Stopwatch sw)
    {
        if (sw.ElapsedMilliseconds < 2)
        {
            Thread.Yield();
        }
        else
        {
            _wait.Wait(TimeSpan.FromMicroseconds(500));
        }
    }

    /// <summary>DEVICE_REMOVED, DEVICE_HUNG, DEVICE_RESET or a driver internal error: the only HRESULTs that say the card was lost (DESIGN-D 4.2). Any other error is not a lost device.</summary>
    internal static bool IsDeviceLost(int hr) =>
        hr is unchecked((int)0x887A0005) or unchecked((int)0x887A0006) or unchecked((int)0x887A0007) or unchecked((int)0x887A0020);

    private GpuCallResult Fail(string op, int hr)
    {
        var lost = IsDeviceLost(hr);
        var removed = 0;
        if (lost)
        {
            removed = ((delegate* unmanaged<IntPtr, int>)Slot(_device, 39))(_device); // GetDeviceRemovedReason
        }

        return new GpuCallResult(lost ? GpuCallStatus.DeviceLost : GpuCallStatus.Failed, hr, removed, op);
    }

    // ID3D11Device -> IDXGIDevice::GetAdapter (7) -> IDXGIAdapter1::GetDesc1 (Core's own reader). Every temporary reference is given back.
    private GpuDeviceIdentity DescribeDevice()
    {
        IntPtr dxgiDevice = IntPtr.Zero, adapter = IntPtr.Zero, adapter1 = IntPtr.Zero;
        try
        {
            var iidDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"); // IID_IDXGIDevice
            IntPtr dd;
            Check(((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Slot(_device, 0))(_device, &iidDevice, &dd), "QueryInterface(IDXGIDevice)");
            dxgiDevice = _ledger.Own(dd);
            IntPtr a;
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(dxgiDevice, 7))(dxgiDevice, &a), "IDXGIDevice::GetAdapter");
            adapter = _ledger.Own(a);
            var iidAdapter1 = new Guid("29038f61-3839-4626-91fd-086879011a05"); // IID_IDXGIAdapter1
            IntPtr a1;
            Check(((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Slot(adapter, 0))(adapter, &iidAdapter1, &a1), "QueryInterface(IDXGIAdapter1)");
            adapter1 = _ledger.Own(a1);
            var described = Dxgi.Describe(adapter1) ?? throw new GpuDeviceException(unchecked((int)0x80004005), "IDXGIAdapter1::GetDesc1");
            return new GpuDeviceIdentity(new GpuLuid(described.LuidLow, described.LuidHigh), described.IsSoftware, described.Name);
        }
        finally
        {
            _ledger.Release(ref adapter1);
            _ledger.Release(ref adapter);
            _ledger.Release(ref dxgiDevice);
        }
    }

    private static byte[] Compile(ComLedger ledger)
    {
        var source = Encoding.ASCII.GetBytes(Hlsl);
        IntPtr code = IntPtr.Zero, errors = IntPtr.Zero;
        try
        {
            fixed (byte* s = source)
            fixed (byte* entry = "main\0"u8)
            fixed (byte* target = "cs_5_0\0"u8)
            {
                IntPtr c = IntPtr.Zero, e = IntPtr.Zero;
                var hr = D3DCompile(s, (nuint)source.Length, null, IntPtr.Zero, IntPtr.Zero, entry, target, 1 << 15 /*OPTIMIZATION_LEVEL3*/, 0, &c, &e);
                code = ledger.Own(c);
                errors = ledger.Own(e);
                if (hr < 0)
                {
                    throw new GpuDeviceException(hr, "D3DCompile");
                }
            }

            var pointer = ((delegate* unmanaged<IntPtr, void*>)Slot(code, 3))(code); // GetBufferPointer
            var size = ((delegate* unmanaged<IntPtr, nuint>)Slot(code, 4))(code); // GetBufferSize
            return new ReadOnlySpan<byte>(pointer, (int)size).ToArray();
        }
        finally
        {
            ledger.Release(ref errors);
            ledger.Release(ref code);
        }
    }

    private int CreateBuffer(BufferDesc* desc, IntPtr* buffer) =>
        ((delegate* unmanaged<IntPtr, BufferDesc*, IntPtr, IntPtr*, int>)Slot(_device, 3))(_device, desc, IntPtr.Zero, buffer);

    private static void Check(int hr, string what)
    {
        if (hr < 0)
        {
            throw new GpuDeviceException(hr, what);
        }
    }

    private static IntPtr Slot(IntPtr com, int index) => (*(IntPtr**)com)[index];

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferDesc
    {
        public uint ByteWidth, Usage, BindFlags, CpuAccessFlags, MiscFlags, StructureByteStride;
    }

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3DCompile(void* source, nuint size, byte* name, IntPtr defines, IntPtr include, byte* entry, byte* target, uint flags1, uint flags2, IntPtr* code, IntPtr* errors);
}
