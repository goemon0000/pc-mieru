using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Checks.Load;

/// <summary>An adapter's LUID as DXGI reports it. Spelled like the PDH GPU engine counters.</summary>
internal readonly record struct GpuLuid(uint Low, int High)
{
    public string Text => $"luid_0x{(uint)High:x8}_0x{Low:x8}";

    /// <summary>Reads what <see cref="Text"/> writes: <c>luid_0x</c>, the high part in 8 hex digits, <c>_0x</c>, the low part in 8 hex digits. Nothing else is accepted.</summary>
    public static bool TryParse(string? text, out GpuLuid luid)
    {
        luid = default;
        if (text is not { Length: 26 } || !text.StartsWith("luid_0x", StringComparison.Ordinal) || !text.AsSpan(15, 3).SequenceEqual("_0x"))
        {
            return false;
        }

        const System.Globalization.NumberStyles hex = System.Globalization.NumberStyles.AllowHexSpecifier;
        if (!uint.TryParse(text.AsSpan(7, 8), hex, System.Globalization.CultureInfo.InvariantCulture, out var high)
            || !uint.TryParse(text.AsSpan(18, 8), hex, System.Globalization.CultureInfo.InvariantCulture, out var low))
        {
            return false;
        }

        luid = new GpuLuid(low, unchecked((int)high));
        return true;
    }
}

/// <summary>PCI bus, device and function. DXGI and the display kernel driver give no domain, so a domain is never part of this.</summary>
internal readonly record struct GpuPciLocation(uint Bus, uint Device, uint Function)
{
    public override string ToString() => $"{Bus:x2}:{Device:x2}.{Function:x}";
}

/// <summary>The D3DKMT_ADAPTERTYPE bits the target match reads (the display kernel driver's own words for what an adapter is).</summary>
internal static class GpuAdapterTypeFlags
{
    /// <summary>Bit 0: the adapter can render. A copy that cannot is a display-only or streaming surface.</summary>
    public const uint RenderSupported = 1u << 0;

    /// <summary>Bit 6: an indirect display device (a streaming or virtual display driver).</summary>
    public const uint IndirectDisplayDevice = 1u << 6;

    /// <summary>Bit 7: a paravirtualized adapter (Hyper-V, WSL and the like).</summary>
    public const uint Paravirtualized = 1u << 7;
}

/// <summary>
/// A display adapter as DXGI lists it. Pci is null when the display kernel driver gave no PCI location for it. TypeFlags is the D3DKMT adapter
/// type bits, or null when they could not be read (then nothing is concluded from them).
/// </summary>
internal sealed record DxgiGpu(string Name, GpuLuid Luid, uint VendorId, bool IsSoftware, GpuPciLocation? Pci, uint? TypeFlags = null)
{
    /// <summary>
    /// A virtual copy of a card, which is not a card in a slot: no PCI location AND the type bits say it is an indirect display, cannot render or
    /// is paravirtualized. Either half alone is not enough: no location with unknown or ordinary bits stays unexplained and is refused.
    /// </summary>
    public bool IsVirtualCopy => Pci is null
        && TypeFlags is { } flags
        && ((flags & GpuAdapterTypeFlags.IndirectDisplayDevice) != 0
            || (flags & GpuAdapterTypeFlags.RenderSupported) == 0
            || (flags & GpuAdapterTypeFlags.Paravirtualized) != 0);
}

/// <summary>The DXGI adapter list and whether it is the whole list (enumeration ended normally, nothing skipped or cut).</summary>
internal sealed record DxgiGpuScan(IReadOnlyList<DxgiGpu> Adapters, bool Complete);

/// <summary>A GPU as NVML lists it. Function is null when the library's bus id text could not be trusted.</summary>
internal sealed record NvmlGpu(NvmlHandle Handle, string Name, uint Domain, uint Bus, uint Device, uint? Function);

/// <summary>The NVML device list and whether it is the whole list.</summary>
internal sealed record NvmlGpuScan(IReadOnlyList<NvmlGpu> Devices, bool Complete);

/// <summary>Where the display adapters come from. Null means the enumeration failed. Tests feed fixtures; RealGpuTargetSources reads DXGI.</summary>
internal interface IDxgiGpuSource
{
    DxgiGpuScan? Scan();
}

/// <summary>Where the NVML devices come from. Null means NVML is not there or did not start.</summary>
internal interface INvmlGpuSource
{
    NvmlGpuScan? Scan();
}

/// <summary>
/// Why a GPU could not be made the target of the load (DESIGN-D 3.1). Every one is a refusal of the whole run: there is no fallback to another
/// card, to the software adapter, or to a guess from the name, the memory size or the order of a list.
/// </summary>
internal enum GpuTargetRefusal
{
    /// <summary>NVML is not installed or did not start: the check could not read the temperature it needs.</summary>
    NvmlUnavailable,

    /// <summary>A list failed, was cut or skipped something, so uniqueness cannot be confirmed.</summary>
    EnumerationIncomplete,

    /// <summary>An NVML device has a PCI domain other than 0; DXGI has no domain, so the match could not be one-to-one.</summary>
    MultiDomain,

    /// <summary>Two DXGI adapters carry the same LUID.</summary>
    LuidAlias,

    /// <summary>No NVIDIA hardware adapter (an iGPU-only machine, or AMD only; virtual copies of an NVIDIA card do not count).</summary>
    NoNvidiaAdapter,

    /// <summary>An NVIDIA adapter or an NVML device has no usable PCI location (function included).</summary>
    PciAddressMissing,

    /// <summary>
    /// Two candidates that cannot be told apart: two adapters or two NVML devices at the same PCI location. Also the count disagreement on a
    /// machine with a virtual copy set aside: the physical NVIDIA adapters and the NVML devices are not the same number, so no one-to-one match.
    /// </summary>
    AmbiguousCandidates,

    /// <summary>The LUID asked for is not one of the physical NVIDIA hardware adapters (a virtual copy that was set aside is not one).</summary>
    NotACandidate,

    /// <summary>No NVML device at the adapter's PCI location, and none in the same slot either.</summary>
    NoNvmlMatch,

    /// <summary>NVML has a device on the same bus and device, but at another function.</summary>
    FunctionMismatch,

    /// <summary>The configuration is not the one that was selected (checked again just before the start).</summary>
    ConfigurationChanged,
}

internal static class GpuTargetRefusals
{
    /// <summary>The fixed spelling for logs and tests. Never free text from a driver.</summary>
    public static string Code(GpuTargetRefusal refusal) => refusal switch
    {
        GpuTargetRefusal.NvmlUnavailable => "gpu-target-nvml-unavailable",
        GpuTargetRefusal.EnumerationIncomplete => "gpu-target-enumeration-incomplete",
        GpuTargetRefusal.MultiDomain => "gpu-target-multi-domain",
        GpuTargetRefusal.LuidAlias => "gpu-target-luid-alias",
        GpuTargetRefusal.NoNvidiaAdapter => "gpu-target-no-nvidia-adapter",
        GpuTargetRefusal.PciAddressMissing => "gpu-target-pci-address-missing",
        GpuTargetRefusal.AmbiguousCandidates => "gpu-target-ambiguous-candidates",
        GpuTargetRefusal.NotACandidate => "gpu-target-not-a-candidate",
        GpuTargetRefusal.NoNvmlMatch => "gpu-target-no-nvml-match",
        GpuTargetRefusal.FunctionMismatch => "gpu-target-function-mismatch",
        GpuTargetRefusal.ConfigurationChanged => "gpu-target-configuration-changed",
        _ => "gpu-target-unknown",
    };

    /// <summary>The evidence code of gpu.safety: "could not find or confirm a target" versus "found two things that disagree or changed".</summary>
    public static CheckEvidenceCode Evidence(GpuTargetRefusal refusal) => refusal switch
    {
        GpuTargetRefusal.LuidAlias or GpuTargetRefusal.AmbiguousCandidates or GpuTargetRefusal.FunctionMismatch
            or GpuTargetRefusal.ConfigurationChanged => CheckEvidenceCode.GpuTargetMismatch,
        _ => CheckEvidenceCode.GpuTargetUnavailable,
    };
}

/// <summary>A card the user can pick from. Shown with the name, and with the PCI location when there is more than one.</summary>
internal sealed record GpuTargetCandidate(string Name, GpuLuid Luid, GpuPciLocation Pci);

/// <summary>The cards that may be picked. Refusal is set (and Candidates empty) when the machine as a whole cannot be matched one-to-one.</summary>
internal sealed record GpuTargetListing(IReadOnlyList<GpuTargetCandidate> Candidates, GpuTargetRefusal? Refusal);

/// <summary>
/// The one card the load will run on: the DXGI adapter by LUID, the NVML device by handle (for the temperature and the test log), and the
/// PCI location the two agreed on. <see cref="Fingerprint"/> is the set of NVIDIA adapters and devices at the moment of the selection.
/// </summary>
internal sealed record GpuLoadTarget(string Name, GpuLuid Luid, GpuPciLocation Pci, NvmlHandle NvmlHandle, string NvmlName, string Fingerprint);

internal sealed record GpuTargetResult(GpuLoadTarget? Target, GpuTargetRefusal? Refusal, string Detail)
{
    public bool Ok => Target is not null;

    public static GpuTargetResult Of(GpuLoadTarget target) => new(target, null, string.Empty);

    public static GpuTargetResult Refuse(GpuTargetRefusal refusal, string detail) => new(null, refusal, detail);
}

/// <summary>
/// Chooses the GPU the load runs on by matching the DXGI adapter to the NVML device on their PCI location, one to one (DESIGN-D 3.1). Nothing
/// is inferred from a name, a memory size or an enumeration order. The two lists come through small interfaces so tests can feed fixtures.
/// <see cref="Verify"/> asks again just before the start: any change in the NVIDIA cards since the selection is a refusal.
/// </summary>
internal sealed class GpuTargetResolver : IGpuTargetSource
{
    public const uint NvidiaVendorId = 0x10DE;

    private readonly IDxgiGpuSource _dxgi;
    private readonly INvmlGpuSource _nvml;

    public GpuTargetResolver(IDxgiGpuSource dxgi, INvmlGpuSource nvml)
    {
        _dxgi = dxgi;
        _nvml = nvml;
    }

    /// <summary>The resolver over the real DXGI and NVML.</summary>
    public static GpuTargetResolver CreateDefault() => new(new DxgiGpuSource(), new NvmlGpuSource());

    /// <summary>The cards the user may pick from (physical NVIDIA adapters with a PCI location; virtual copies are not listed), or the reason there are none.</summary>
    public GpuTargetListing List()
    {
        var snapshot = Take(out var refusal, out _);
        if (snapshot is null)
        {
            return new GpuTargetListing([], refusal);
        }

        return new GpuTargetListing([.. snapshot.Nvidia.Select(a => new GpuTargetCandidate(a.Name, a.Luid, a.Pci!.Value))], null);
    }

    /// <summary>The target for the chosen adapter, or the reason it cannot be one.</summary>
    public GpuTargetResult Select(GpuLuid luid)
    {
        var snapshot = Take(out var refusal, out var detail);
        if (snapshot is null)
        {
            return GpuTargetResult.Refuse(refusal!.Value, detail);
        }

        var adapter = snapshot.Nvidia.FirstOrDefault(a => a.Luid == luid);
        if (adapter is null)
        {
            return GpuTargetResult.Refuse(
                GpuTargetRefusal.NotACandidate,
                snapshot.SetAside.Any(a => a.Luid == luid)
                    ? $"{luid.Text} is a virtual copy of an NVIDIA adapter, not a card in a slot"
                    : $"{luid.Text} is not an NVIDIA hardware adapter");
        }

        var pci = adapter.Pci!.Value;
        var exact = snapshot.Nvml.Where(d => d.Bus == pci.Bus && d.Device == pci.Device && d.Function == pci.Function).ToList();
        if (exact.Count > 1)
        {
            return GpuTargetResult.Refuse(GpuTargetRefusal.AmbiguousCandidates, $"{exact.Count} NVML devices at {pci}");
        }

        if (exact.Count == 0)
        {
            return snapshot.Nvml.Any(d => d.Bus == pci.Bus && d.Device == pci.Device)
                ? GpuTargetResult.Refuse(GpuTargetRefusal.FunctionMismatch, $"NVML has the same bus and device as {pci} at another function")
                : GpuTargetResult.Refuse(GpuTargetRefusal.NoNvmlMatch, $"no NVML device at {pci}");
        }

        return GpuTargetResult.Of(new GpuLoadTarget(adapter.Name, adapter.Luid, pci, exact[0].Handle, exact[0].Name, snapshot.Fingerprint));
    }

    /// <summary>
    /// Looks at the machine again and returns the target if it is still the same: the same adapter, the same NVML device, and no other NVIDIA
    /// card added, removed or moved. A different outcome is ConfigurationChanged (or the specific refusal if the machine now fails a check).
    /// </summary>
    public GpuTargetResult Verify(GpuLoadTarget selected)
    {
        var again = Select(selected.Luid);
        if (!again.Ok)
        {
            return again.Refusal == GpuTargetRefusal.NotACandidate
                ? GpuTargetResult.Refuse(GpuTargetRefusal.ConfigurationChanged, $"{selected.Luid.Text} is no longer listed")
                : again;
        }

        var now = again.Target!;
        return now.Fingerprint == selected.Fingerprint && now.Pci == selected.Pci && now.NvmlHandle.Value == selected.NvmlHandle.Value
            ? again
            : GpuTargetResult.Refuse(GpuTargetRefusal.ConfigurationChanged, "the NVIDIA cards are not the ones that were selected");
    }

    /// <summary>
    /// Whether an adapter DXGI handed back for the target's LUID (see Dxgi.TryOpenAdapter) is the one that was selected: same LUID, same PCI
    /// location. Checked after the adapter is opened, because the LUID asked for and the adapter received are two different facts.
    /// </summary>
    public static bool IsSameAdapter(GpuLoadTarget target, GpuLuid luid, GpuPciLocation? pci) => luid == target.Luid && pci == target.Pci;

    /// <summary>Nvidia is the physical adapters only; SetAside is the virtual copies that were left out of it (never candidates, never targets).</summary>
    private sealed record Snapshot(IReadOnlyList<DxgiGpu> Nvidia, IReadOnlyList<DxgiGpu> SetAside, IReadOnlyList<NvmlGpu> Nvml, string Fingerprint);

    /// <summary>Takes both lists and applies the checks that hold for the whole machine. Null (with the reason) when any of them fails.</summary>
    private Snapshot? Take(out GpuTargetRefusal? refusal, out string detail)
    {
        refusal = null;
        detail = string.Empty;

        var dxgi = _dxgi.Scan();
        if (dxgi is null || !dxgi.Complete)
        {
            return Fail(GpuTargetRefusal.EnumerationIncomplete, "the DXGI adapter list is not complete", out refusal, out detail);
        }

        var alias = dxgi.Adapters.GroupBy(a => a.Luid).FirstOrDefault(g => g.Count() > 1);
        if (alias is not null)
        {
            return Fail(GpuTargetRefusal.LuidAlias, $"{alias.Key.Text} appears on {alias.Count()} adapters", out refusal, out detail);
        }

        var allNvidia = dxgi.Adapters.Where(a => a.VendorId == NvidiaVendorId && !a.IsSoftware).ToList();
        if (allNvidia.Count == 0)
        {
            return Fail(GpuTargetRefusal.NoNvidiaAdapter, "no NVIDIA hardware adapter", out refusal, out detail);
        }

        // A streaming tool's virtual display lists the card again with no PCI location. Only that exact shape is set aside (see DxgiGpu.IsVirtualCopy);
        // any other adapter without a location still reaches the PciAddressMissing check below.
        var nvidia = allNvidia.Where(a => !a.IsVirtualCopy).ToList();
        var setAside = allNvidia.Where(a => a.IsVirtualCopy).ToList();
        if (nvidia.Count == 0)
        {
            return Fail(GpuTargetRefusal.NoNvidiaAdapter, "the only NVIDIA adapters are virtual copies with no PCI location", out refusal, out detail);
        }

        var nvml = _nvml.Scan();
        if (nvml is null)
        {
            return Fail(GpuTargetRefusal.NvmlUnavailable, "NVML is not available", out refusal, out detail);
        }

        if (!nvml.Complete)
        {
            return Fail(GpuTargetRefusal.EnumerationIncomplete, "the NVML device list is not complete", out refusal, out detail);
        }

        if (nvml.Devices.Any(d => d.Domain != 0))
        {
            return Fail(GpuTargetRefusal.MultiDomain, "an NVML device has a PCI domain other than 0", out refusal, out detail);
        }

        if (nvidia.Any(a => a.Pci is null) || nvml.Devices.Any(d => d.Function is null))
        {
            return Fail(GpuTargetRefusal.PciAddressMissing, "an NVIDIA adapter or NVML device has no usable PCI location", out refusal, out detail);
        }

        var twinAdapters = nvidia.GroupBy(a => a.Pci!.Value).FirstOrDefault(g => g.Count() > 1);
        if (twinAdapters is not null)
        {
            return Fail(GpuTargetRefusal.AmbiguousCandidates, $"{twinAdapters.Count()} adapters at {twinAdapters.Key}", out refusal, out detail);
        }

        var twinDevices = nvml.Devices.GroupBy(d => (d.Bus, d.Device, d.Function)).FirstOrDefault(g => g.Count() > 1);
        if (twinDevices is not null)
        {
            return Fail(GpuTargetRefusal.AmbiguousCandidates, $"{twinDevices.Count()} NVML devices at one PCI location", out refusal, out detail);
        }

        // With a virtual copy set aside, the physical adapters and the NVML devices must be the same number: a count that differs means a real card
        // may have been set aside, or NVML sees one DXGI does not, and a one-to-one match cannot be confirmed. (Without a copy the per-card
        // NoNvmlMatch of Select still applies, as before.)
        if (setAside.Count > 0 && nvidia.Count != nvml.Devices.Count)
        {
            return Fail(
                GpuTargetRefusal.AmbiguousCandidates,
                $"{nvidia.Count} physical NVIDIA adapters and {nvml.Devices.Count} NVML devices, with {setAside.Count} virtual copies set aside",
                out refusal,
                out detail);
        }

        // Identity of the set, not of an order: the same cards in a different enumeration order are the same configuration. The virtual copies are
        // part of it: one that appears or goes between the selection and the start is a change (the safe side).
        var parts = nvidia.Select(a => $"d:{a.Luid.Text}@{a.Pci}")
            .Concat(nvml.Devices.Select(d => $"n:{d.Bus:x2}:{d.Device:x2}.{d.Function:x}"))
            .Concat(setAside.Select(a => $"v:{a.Luid.Text}"))
            .OrderBy(p => p, StringComparer.Ordinal);
        return new Snapshot(nvidia, setAside, nvml.Devices, string.Join('|', parts));
    }

    private static Snapshot? Fail(GpuTargetRefusal why, string text, out GpuTargetRefusal? refusal, out string detail)
    {
        refusal = why;
        detail = text;
        return null;
    }
}
