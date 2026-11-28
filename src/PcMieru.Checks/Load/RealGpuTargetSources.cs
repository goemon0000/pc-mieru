using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Checks.Load;

/// <summary>
/// The DXGI adapter list for the target match, read through Core's own DXGI layer (the same one the PCB1 reader and the sensor host use). The
/// PCI location comes from the display kernel driver by LUID, for NVIDIA hardware adapters only. Lists adapters; creates no D3D device.
/// </summary>
internal sealed class DxgiGpuSource : IDxgiGpuSource
{
    public DxgiGpuScan? Scan()
    {
        var scan = Dxgi.EnumerateChecked(out _);
        if (scan is null)
        {
            return null;
        }

        var list = new List<DxgiGpu>();
        foreach (var a in scan.Adapters)
        {
            GpuPciLocation? pci = null;
            uint? typeFlags = null;
            if (a.VendorId == GpuTargetResolver.NvidiaVendorId && !a.IsSoftware)
            {
                var kmt = Dxgi.QueryKmt(a.LuidLow, a.LuidHigh);
                if (kmt is { HasPciAddress: true })
                {
                    pci = new GpuPciLocation(kmt.Bus, kmt.Device, kmt.Function);
                }

                // The D3DKMT adapter type bits, so the target match can tell a virtual copy (no PCI location, indirect display) from an unexplained gap.
                typeFlags = kmt?.TypeFlags;
            }

            list.Add(new DxgiGpu(a.Name, new GpuLuid(a.LuidLow, a.LuidHigh), a.VendorId, a.IsSoftware, pci, typeFlags));
        }

        return new DxgiGpuScan(list, scan.Complete);
    }
}

/// <summary>The NVML devices for the target match, through the one shared binding (Core Hardware/Sensors/Nvml.cs). Null when NVML did not start.</summary>
internal sealed class NvmlGpuSource : INvmlGpuSource
{
    public NvmlGpuScan? Scan()
    {
        var reader = NvmlReader.OpenShared(out _);
        if (reader is null)
        {
            return null;
        }

        var scan = reader.Scan();
        return new NvmlGpuScan(
            [.. scan.Devices.Select(d => new NvmlGpu(d.Handle, d.Name, d.Pci.Domain, d.Pci.Bus, d.Pci.Device, d.Pci.Function))],
            scan.Complete);
    }
}

/// <summary>Opens the adapter of a selected target for the D3D11 step, and gives it back only if it is the one that was selected.</summary>
internal static class GpuTargetAdapter
{
    /// <summary>
    /// The adapter lease for the target's LUID, or null (with ConfigurationChanged) when DXGI has none, or hands back an adapter whose LUID or
    /// PCI location is not the selected one. The caller owns the lease.
    /// </summary>
    public static DxgiAdapterLease? Open(GpuLoadTarget target, out GpuTargetRefusal? refusal)
    {
        var lease = Dxgi.TryOpenAdapter(target.Luid.Low, target.Luid.High, out _);
        if (lease is null)
        {
            refusal = GpuTargetRefusal.ConfigurationChanged;
            return null;
        }

        GpuPciLocation? pci = lease.Pci is { HasPciAddress: true } k ? new GpuPciLocation(k.Bus, k.Device, k.Function) : null;
        var luid = new GpuLuid(lease.Description.LuidLow, lease.Description.LuidHigh);
        if (!GpuTargetResolver.IsSameAdapter(target, luid, pci))
        {
            lease.Dispose();
            refusal = GpuTargetRefusal.ConfigurationChanged;
            return null;
        }

        refusal = null;
        return lease;
    }
}
