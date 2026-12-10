namespace PcMieru.Core.Hardware.Sensors;

/// <summary>What IGCL says about one device (ctlGetDeviceProperties, ctlPciGetProperties), reduced to the facts used to match it to a display adapter.</summary>
/// <param name="Index">Position in the handle list of ctlEnumerateDevices.</param>
/// <param name="HasLuid">The device ID was exactly 8 bytes (a Windows LUID). Anything else is not a LUID and is not read as one.</param>
/// <param name="PciAddress">ctlPciGetProperties.address, or null when that call did not succeed.</param>
/// <param name="AdapterBdf">ctl_device_adapter_properties_t.adapter_bdf (bus, device, function); (0, 0, 0) means "not filled in" (that address is the host bridge, never a GPU).</param>
internal sealed record IgclDeviceFacts(
    int Index,
    bool HasLuid,
    uint LuidLow,
    int LuidHigh,
    uint DeviceType,
    uint VendorId,
    bool Integrated,
    IgclPciAddress? PciAddress,
    (uint Bus, uint Device, uint Function) AdapterBdf);

internal sealed record IgclPciAddress(uint Domain, uint Bus, uint Device, uint Function);

/// <summary>What DXGI and the display kernel driver say about one display adapter, as the sampler reads them.</summary>
internal sealed record IgclDisplayFacts(
    string LuidText,
    uint LuidLow,
    int LuidHigh,
    uint VendorId,
    bool IsSoftware,
    bool HasPci,
    uint Bus,
    uint Device,
    uint Function);

/// <summary>The outcome of tying a display adapter id to one IGCL device. A refusal says why and carries a short reason code.</summary>
internal sealed record IgclMatchResult(bool Matched, int DeviceIndex, string Code, string Reason, bool LuidNotListed = false)
{
    public static IgclMatchResult Yes(int index) => new(true, index, "matched", "matched by LUID and PCI location");

    public static IgclMatchResult No(string code, string reason) => new(false, -1, code, reason);

    /// <summary>The open IGCL lists no device with the adapter's LUID: after a driver restart the library is stale and is opened again.</summary>
    public static IgclMatchResult NoLuid(string reason) => new(false, -1, "igcl-identity-unconfirmed", reason, true);
}

/// <summary>
/// Ties the GPU id the app asked for (the LUID text of a display adapter) to ONE IGCL device, or refuses. The rule is strict, because showing
/// another card's temperature is worse than showing none: the adapter must be an Intel hardware adapter, IGCL must list exactly one graphics
/// device of Intel with the same LUID, and that device's PCI bus/device/function must be the one the display kernel driver gives for the
/// adapter. The PCI domain cannot be compared (the kernel interface has none); it only matters together with a LUID that already matched.
/// </summary>
internal static class IgclMatch
{
    /// <summary>
    /// ctl_device_adapter_properties_t.pDeviceID is "OS specific Device ID"; for Windows Intel's guide and sample use a LUID of 8 bytes, LowPart
    /// (u32) then HighPart (i32). Any other size is refused (false), not interpreted.
    /// </summary>
    public static bool TryReadLuid(ReadOnlySpan<byte> deviceId, out uint low, out int high)
    {
        low = 0;
        high = 0;
        if (deviceId.Length != IgclAbi.DeviceIdSize)
        {
            return false;
        }

        low = BitConverter.ToUInt32(deviceId[..4]);
        high = BitConverter.ToInt32(deviceId.Slice(4, 4));
        return true;
    }

    public static IgclMatchResult Resolve(string gpuId, IReadOnlyList<IgclDisplayFacts> displays, IReadOnlyList<IgclDeviceFacts> devices)
    {
        var adapters = displays.Where(d => string.Equals(d.LuidText, gpuId, StringComparison.Ordinal)).ToList();
        if (adapters.Count == 0)
        {
            return IgclMatchResult.No("igcl-not-listed", "this id is not a display adapter of this PC");
        }

        if (adapters.Count > 1)
        {
            return IgclMatchResult.No("igcl-ambiguous", "more than one display adapter has this id; the Intel values are not shown rather than guessed");
        }

        var adapter = adapters[0];
        if (adapter.VendorId != IgclAbi.IntelVendorId || adapter.IsSoftware)
        {
            return IgclMatchResult.No("igcl-not-intel", "this display adapter is not an Intel hardware GPU");
        }

        var sameLuid = devices
            .Where(d => d.HasLuid && d.LuidLow == adapter.LuidLow && d.LuidHigh == adapter.LuidHigh)
            .ToList();
        if (sameLuid.Count == 0)
        {
            return IgclMatchResult.NoLuid("IGCL does not list a device with this adapter's LUID");
        }

        if (sameLuid.Count > 1)
        {
            return IgclMatchResult.No("igcl-ambiguous", "IGCL lists more than one device with this LUID; the Intel values are not shown rather than guessed");
        }

        var device = sameLuid[0];
        if (device.DeviceType != IgclAbi.DeviceTypeGraphics || device.VendorId != IgclAbi.IntelVendorId)
        {
            return IgclMatchResult.No("igcl-identity-mismatch", "the IGCL device with this LUID is not an Intel graphics device");
        }

        if (!adapter.HasPci)
        {
            return IgclMatchResult.No("igcl-identity-unconfirmed", "Windows gives no PCI location for this adapter, so the IGCL device cannot be confirmed to be it");
        }

        if (device.PciAddress is not { } pci || (pci.Bus == 0 && pci.Device == 0 && pci.Function == 0))
        {
            return IgclMatchResult.No("igcl-identity-unconfirmed", "IGCL gave no PCI location for this device, so it cannot be confirmed to be this adapter");
        }

        if (pci.Bus != adapter.Bus || pci.Device != adapter.Device || pci.Function != adapter.Function)
        {
            return IgclMatchResult.No("igcl-identity-mismatch", "the IGCL device's PCI location is not the adapter's");
        }

        var (bus, dev, fn) = device.AdapterBdf;
        if ((bus != 0 || dev != 0 || fn != 0) && (bus != pci.Bus || dev != pci.Device || fn != pci.Function))
        {
            return IgclMatchResult.No("igcl-identity-mismatch", "the IGCL device properties and the IGCL PCI query give different locations");
        }

        return IgclMatchResult.Yes(device.Index);
    }
}
