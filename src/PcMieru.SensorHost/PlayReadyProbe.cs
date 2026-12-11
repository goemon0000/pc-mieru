using System.Runtime.InteropServices;
using PcMieru.Core;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.SensorHost;

internal static unsafe class PlayReadyProbe
{
    private const string ClassName = "Windows.Media.Protection.PlayReady.PlayReadyStatics";
    // Windows SDK windows.media.protection.playready.h: IInspectable, then the secure-stop type and this query.
    private static readonly Guid Statics3 = new("3fa33f71-2dd3-4bed-ae49-f7148e63e710");
    private const int CheckSupportedHardwareSlot = 7;
    private const int HardwareDrm = 1;

    public static Value<bool> Read()
    {
        try
        {
            var hr = RoInitialize(1); // RO_INIT_MULTITHREADED
            if (hr < 0)
            {
                return Failure("RoInitialize", hr);
            }

            try
            {
                hr = WindowsCreateString(ClassName, ClassName.Length, out var name);
                if (hr < 0)
                {
                    return Failure("WindowsCreateString", hr);
                }

                try
                {
                    hr = RoGetActivationFactory(name, in Statics3, out var factory);
                    if (hr < 0)
                    {
                        return Failure("RoGetActivationFactory", hr);
                    }

                    try
                    {
                        var check = (delegate* unmanaged[Stdcall]<nint, int, byte*, int>)(*(nint**)factory)[CheckSupportedHardwareSlot];
                        byte supported = 0;
                        hr = check(factory, HardwareDrm, &supported);
                        return FromResult(hr, supported);
                    }
                    finally
                    {
                        Dxgi.ReleaseCom(factory);
                    }
                }
                finally
                {
                    _ = WindowsDeleteString(name);
                }
            }
            finally
            {
                RoUninitialize();
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return Value.Unsupported<bool>(DisplayProtection.PlayReady, "PlayReady WinRT entry point unavailable");
        }
    }

    internal static Value<bool> FromResult(int hr, byte supported) =>
        hr != 0 ? Failure("CheckSupportedHardware", hr) : supported switch
        {
            0 or 1 => Value.Ok(supported != 0, DisplayProtection.PlayReady),
            _ => Value.Failed<bool>(DisplayProtection.PlayReady, "CheckSupportedHardware returned an invalid boolean"),
        };

    internal static Value<bool> Failure(string stage, int hr) =>
        Value.Missing<bool>(unchecked((uint)hr) switch
        {
            0x80004001 or 0x80004002 or 0x80040154 or 0x80070032 or 0x80073D54 => ValueStatus.Unsupported,
            0x80070005 => ValueStatus.Denied,
            _ => ValueStatus.Error,
        }, DisplayProtection.PlayReady, $"{stage}: HRESULT 0x{hr:X8}");

    [DllImport("combase.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RoInitialize(uint mode);

    [DllImport("combase.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void RoUninitialize();

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WindowsCreateString(string source, int length, out nint value);

    [DllImport("combase.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WindowsDeleteString(nint value);

    [DllImport("combase.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
}
