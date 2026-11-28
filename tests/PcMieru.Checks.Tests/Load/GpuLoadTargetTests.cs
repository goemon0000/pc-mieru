using PcMieru.Checks.Load;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Checks.Tests.Load;

/// <summary>
/// DESIGN-D 3.1: the load target is the DXGI adapter that agrees with exactly one NVML device on bus, device and function. These fixtures are
/// the machines that must be told apart (one card, two cards of one model, a LUID shown twice, a second PCI domain, another function), and the
/// ones that must be refused. Nothing here touches DXGI, NVML or a GPU.
/// </summary>
public sealed class GpuLoadTargetTests
{
    private const uint Nvidia = 0x10DE;
    private const uint Amd = 0x1002;
    private const uint Intel = 0x8086;
    private const uint Microsoft = 0x1414;

    private sealed class FakeDxgi : IDxgiGpuSource
    {
        public DxgiGpuScan? Result { get; set; }

        public DxgiGpuScan? Scan() => Result;
    }

    private sealed class FakeNvml : INvmlGpuSource
    {
        public NvmlGpuScan? Result { get; set; }

        public NvmlGpuScan? Scan() => Result;
    }

    private static DxgiGpu Dx(string name, uint luid, uint bus, uint device = 0, uint function = 0, uint vendor = Nvidia, bool software = false) =>
        new(name, new GpuLuid(luid, 0), vendor, software, new GpuPciLocation(bus, device, function));

    private static DxgiGpu DxNoPci(string name, uint luid, uint vendor = Nvidia) => new(name, new GpuLuid(luid, 0), vendor, false, null);

    // The handle is a function of the PCI location, as a real handle is a function of the card: the same card has the same handle in any order.
    private static NvmlGpu Nv(int index, string name, uint bus, uint device = 0, uint? function = 0, uint domain = 0) =>
        new(new NvmlHandle((IntPtr)(0x10000 + (bus * 0x100) + (device * 8) + (function ?? 9)), index), name, domain, bus, device, function);

    private static GpuTargetResolver Resolver(DxgiGpuScan? dxgi, NvmlGpuScan? nvml, out FakeDxgi fakeDxgi, out FakeNvml fakeNvml)
    {
        fakeDxgi = new FakeDxgi { Result = dxgi };
        fakeNvml = new FakeNvml { Result = nvml };
        return new GpuTargetResolver(fakeDxgi, fakeNvml);
    }

    private static DxgiGpuScan Dxs(params DxgiGpu[] adapters) => new(adapters, true);

    private static NvmlGpuScan Nvs(params NvmlGpu[] devices) => new(devices, true);

    private static void AssertRefused(GpuTargetResult result, GpuTargetRefusal expected)
    {
        Assert.False(result.Ok);
        Assert.Null(result.Target);
        Assert.Equal(expected, result.Refusal);
    }

    [Fact]
    public void One_normal_card_is_listed_and_selected()
    {
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0x1A2B, 1), Dx("Microsoft Basic Render Driver", 0x77, 0, vendor: Microsoft, software: true)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1)), out _, out _);

        var listing = resolver.List();
        var only = Assert.Single(listing.Candidates);
        Assert.Null(listing.Refusal);
        Assert.Equal("NVIDIA GeForce RTX 5070", only.Name);

        var result = resolver.Select(only.Luid);
        Assert.True(result.Ok);
        Assert.Equal(new GpuPciLocation(1, 0, 0), result.Target!.Pci);
        Assert.Equal(new GpuLuid(0x1A2B, 0), result.Target.Luid);
        Assert.Equal((IntPtr)0x10100, result.Target.NvmlHandle.Value);
        Assert.True(resolver.Verify(result.Target).Ok);
    }

    [Fact]
    public void Two_cards_of_one_model_are_told_apart_by_their_pci_location_not_their_order()
    {
        // DXGI lists A (bus 1) then B (bus 6); NVML lists them the other way round. Same names, same sizes: only the PCI location can tell.
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1), Dx("NVIDIA GeForce RTX 5070", 0xB, 6)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 6), Nv(1, "NVIDIA GeForce RTX 5070", 1)), out _, out _);

        Assert.Equal(2, resolver.List().Candidates.Count);

        var a = resolver.Select(new GpuLuid(0xA, 0));
        var b = resolver.Select(new GpuLuid(0xB, 0));
        Assert.True(a.Ok && b.Ok);
        Assert.Equal(1u, a.Target!.Pci.Bus);
        Assert.Equal(6u, b.Target!.Pci.Bus);
        Assert.Equal((IntPtr)0x10100, a.Target.NvmlHandle.Value);
        Assert.Equal((IntPtr)0x10600, b.Target.NvmlHandle.Value);
        Assert.Equal(1, a.Target.NvmlHandle.Index);
        Assert.Equal(0, b.Target.NvmlHandle.Index);
    }

    [Fact]
    public void Swapping_the_enumeration_order_of_either_list_gives_the_same_answer()
    {
        var a = Dx("NVIDIA GeForce RTX 5070", 0xA, 1);
        var b = Dx("NVIDIA GeForce RTX 5070", 0xB, 6);
        var na = Nv(0, "NVIDIA GeForce RTX 5070", 1);
        var nb = Nv(1, "NVIDIA GeForce RTX 5070", 6);
        var swappedNa = Nv(1, "NVIDIA GeForce RTX 5070", 1);
        var swappedNb = Nv(0, "NVIDIA GeForce RTX 5070", 6);

        var straight = Resolver(Dxs(a, b), Nvs(na, nb), out _, out _).Select(new GpuLuid(0xB, 0));
        var swapped = Resolver(Dxs(b, a), Nvs(swappedNb, swappedNa), out _, out _).Select(new GpuLuid(0xB, 0));

        Assert.True(straight.Ok && swapped.Ok);
        Assert.Equal(straight.Target!.Luid, swapped.Target!.Luid);
        Assert.Equal(straight.Target.Pci, swapped.Target.Pci);
        Assert.Equal(straight.Target.NvmlHandle.Value, swapped.Target.NvmlHandle.Value);
        Assert.Equal(straight.Target.Fingerprint, swapped.Target.Fingerprint);
    }

    [Fact]
    public void Names_are_not_compared_so_a_name_match_without_a_location_match_is_refused()
    {
        // Same name on both sides, different PCI location: a name-based match would pair them. It must not.
        var wrongPlace = Resolver(Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1)), Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 2)), out _, out _);
        AssertRefused(wrongPlace.Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.NoNvmlMatch);

        // Different names, same location: the location decides.
        var renamed = Resolver(Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1)), Nvs(Nv(0, "NVIDIA Whatever 9000", 1)), out _, out _);
        Assert.True(renamed.Select(new GpuLuid(0xA, 0)).Ok);
    }

    [Fact]
    public void A_luid_that_two_adapters_share_is_refused_for_the_whole_machine()
    {
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1), Dx("NVIDIA GeForce RTX 5070", 0xA, 6)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1), Nv(1, "NVIDIA GeForce RTX 5070", 6)), out _, out _);

        AssertRefused(resolver.Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.LuidAlias);
        var listing = resolver.List();
        Assert.Empty(listing.Candidates);
        Assert.Equal(GpuTargetRefusal.LuidAlias, listing.Refusal);
    }

    [Fact]
    public void An_alias_on_a_non_nvidia_adapter_is_refused_too()
    {
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1), Dx("AMD Radeon(TM) Graphics", 0x5, 14, vendor: Amd), Dx("AMD Radeon(TM) Graphics", 0x5, 14, vendor: Amd)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1)), out _, out _);

        AssertRefused(resolver.Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.LuidAlias);
    }

    [Fact]
    public void Two_adapters_at_one_pci_location_cannot_be_told_apart()
    {
        // The same RTX 5070 seen under two LUIDs (the old Parts Life log): both candidates claim the one NVML device.
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1), Dx("NVIDIA GeForce RTX 5070", 0xB, 1)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1)), out _, out _);

        AssertRefused(resolver.Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.AmbiguousCandidates);
        AssertRefused(resolver.Select(new GpuLuid(0xB, 0)), GpuTargetRefusal.AmbiguousCandidates);
    }

    [Fact]
    public void Two_nvml_devices_at_one_pci_location_cannot_be_told_apart()
    {
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1), Nv(1, "NVIDIA GeForce RTX 5070", 1)), out _, out _);

        AssertRefused(resolver.Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.AmbiguousCandidates);
    }

    [Fact]
    public void Any_nvml_device_in_another_pci_domain_refuses_the_machine()
    {
        // The card that would be chosen is in domain 0; a second card in domain 1 means DXGI's bus/device/function cannot be one-to-one.
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1), Nv(1, "NVIDIA GeForce RTX 5070", 1, domain: 1)), out _, out _);

        AssertRefused(resolver.Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.MultiDomain);
        Assert.Equal(GpuTargetRefusal.MultiDomain, resolver.List().Refusal);
    }

    [Fact]
    public void The_same_bus_and_device_at_another_function_is_not_a_match()
    {
        var resolver = Resolver(Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1, 0, function: 0)), Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1, 0, function: 1)), out _, out _);

        AssertRefused(resolver.Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.FunctionMismatch);
    }

    [Fact]
    public void A_function_of_the_same_slot_beside_the_exact_match_does_not_matter()
    {
        // Real cards also show an audio function at .1 in the same slot; NVML lists only the GPU. If NVML did list both, the exact one wins.
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1, 0, function: 0)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1, 0, function: 0), Nv(1, "NVIDIA HD Audio", 1, 0, function: 1)), out _, out _);

        var result = resolver.Select(new GpuLuid(0xA, 0));
        Assert.True(result.Ok);
        Assert.Equal(0u, result.Target!.Pci.Function);
    }

    [Fact]
    public void Without_an_nvidia_hardware_adapter_there_is_no_target()
    {
        var amdOnly = Resolver(Dxs(Dx("AMD Radeon(TM) Graphics", 0x5, 14, vendor: Amd)), Nvs(), out _, out _);
        Assert.Equal(GpuTargetRefusal.NoNvidiaAdapter, amdOnly.List().Refusal);
        AssertRefused(amdOnly.Select(new GpuLuid(0x5, 0)), GpuTargetRefusal.NoNvidiaAdapter);

        var igpuAndWarp = Resolver(
            Dxs(Dx("Intel(R) UHD Graphics", 0x6, 2, vendor: Intel), Dx("Microsoft Basic Render Driver", 0x7, 0, vendor: Microsoft, software: true)),
            null, out _, out _);
        AssertRefused(igpuAndWarp.Select(new GpuLuid(0x6, 0)), GpuTargetRefusal.NoNvidiaAdapter);

        // A software adapter that calls itself NVIDIA is still software.
        var softNvidia = Resolver(Dxs(Dx("NVIDIA Something", 0x8, 1, software: true)), Nvs(Nv(0, "NVIDIA Something", 1)), out _, out _);
        AssertRefused(softNvidia.Select(new GpuLuid(0x8, 0)), GpuTargetRefusal.NoNvidiaAdapter);
    }

    [Fact]
    public void An_adapter_that_is_not_an_nvidia_candidate_cannot_be_selected()
    {
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1), Dx("AMD Radeon(TM) Graphics", 0x5, 14, vendor: Amd)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1)), out _, out _);

        AssertRefused(resolver.Select(new GpuLuid(0x5, 0)), GpuTargetRefusal.NotACandidate);
        AssertRefused(resolver.Select(new GpuLuid(0xFFFF, 0)), GpuTargetRefusal.NotACandidate);
        Assert.Single(resolver.List().Candidates);
    }

    [Fact]
    public void A_list_that_failed_or_is_cut_is_not_trusted()
    {
        var nvml = Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1));
        var card = Dx("NVIDIA GeForce RTX 5070", 0xA, 1);

        AssertRefused(Resolver(null, nvml, out _, out _).Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.EnumerationIncomplete);
        AssertRefused(Resolver(new DxgiGpuScan([card], false), nvml, out _, out _).Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.EnumerationIncomplete);
        AssertRefused(Resolver(Dxs(card), new NvmlGpuScan(nvml.Devices, false), out _, out _).Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.EnumerationIncomplete);
    }

    [Fact]
    public void Missing_nvml_or_a_missing_pci_location_is_refused()
    {
        var card = Dx("NVIDIA GeForce RTX 5070", 0xA, 1);

        AssertRefused(Resolver(Dxs(card), null, out _, out _).Select(new GpuLuid(0xA, 0)), GpuTargetRefusal.NvmlUnavailable);
        AssertRefused(
            Resolver(Dxs(DxNoPci("NVIDIA GeForce RTX 5070", 0xA)), Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1)), out _, out _).Select(new GpuLuid(0xA, 0)),
            GpuTargetRefusal.PciAddressMissing);
        AssertRefused(
            Resolver(Dxs(card), Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1, function: null)), out _, out _).Select(new GpuLuid(0xA, 0)),
            GpuTargetRefusal.PciAddressMissing);

        // A second NVIDIA adapter with no location may be the same card under another name: nothing can be confirmed, so the machine is refused.
        AssertRefused(
            Resolver(Dxs(card, DxNoPci("NVIDIA GeForce RTX 5070", 0xB)), Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1)), out _, out _).Select(new GpuLuid(0xA, 0)),
            GpuTargetRefusal.PciAddressMissing);
    }

    [Fact]
    public void A_card_with_no_nvml_device_is_refused_and_does_not_borrow_another()
    {
        var resolver = Resolver(
            Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1), Dx("NVIDIA GeForce RTX 5070", 0xB, 6)),
            Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1)), out _, out _);

        Assert.True(resolver.Select(new GpuLuid(0xA, 0)).Ok);
        AssertRefused(resolver.Select(new GpuLuid(0xB, 0)), GpuTargetRefusal.NoNvmlMatch);
    }

    [Fact]
    public void An_unchanged_machine_verifies_and_a_changed_one_does_not()
    {
        var a = Dx("NVIDIA GeForce RTX 5070", 0xA, 1);
        var na = Nv(0, "NVIDIA GeForce RTX 5070", 1);
        var resolver = Resolver(Dxs(a), Nvs(na), out var dxgi, out var nvml);
        var target = resolver.Select(new GpuLuid(0xA, 0)).Target!;

        Assert.True(resolver.Verify(target).Ok);

        // Another NVIDIA card appeared between the selection and the start.
        dxgi.Result = Dxs(a, Dx("NVIDIA GeForce RTX 5070", 0xB, 6));
        nvml.Result = Nvs(na, Nv(1, "NVIDIA GeForce RTX 5070", 6));
        AssertRefused(resolver.Verify(target), GpuTargetRefusal.ConfigurationChanged);

        // The selected adapter is gone (a driver reset gives the card a new LUID).
        dxgi.Result = Dxs(Dx("NVIDIA GeForce RTX 5070", 0xC, 1));
        nvml.Result = Nvs(na);
        AssertRefused(resolver.Verify(target), GpuTargetRefusal.ConfigurationChanged);

        // Same LUID, but the card sits at another PCI location now.
        dxgi.Result = Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 3));
        nvml.Result = Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 3));
        AssertRefused(resolver.Verify(target), GpuTargetRefusal.ConfigurationChanged);

        // Back to the original: verified again.
        dxgi.Result = Dxs(a);
        nvml.Result = Nvs(na);
        Assert.True(resolver.Verify(target).Ok);
    }

    [Fact]
    public void A_machine_that_fails_a_check_at_start_returns_that_refusal_not_a_silent_pass()
    {
        var a = Dx("NVIDIA GeForce RTX 5070", 0xA, 1);
        var na = Nv(0, "NVIDIA GeForce RTX 5070", 1);
        var resolver = Resolver(Dxs(a), Nvs(na), out var dxgi, out var nvml);
        var target = resolver.Select(new GpuLuid(0xA, 0)).Target!;

        nvml.Result = null;
        AssertRefused(resolver.Verify(target), GpuTargetRefusal.NvmlUnavailable);

        nvml.Result = Nvs(na, Nv(1, "NVIDIA GeForce RTX 5070", 1, domain: 2));
        AssertRefused(resolver.Verify(target), GpuTargetRefusal.MultiDomain);

        dxgi.Result = null;
        nvml.Result = Nvs(na);
        AssertRefused(resolver.Verify(target), GpuTargetRefusal.EnumerationIncomplete);
    }

    [Fact]
    public void The_adapter_dxgi_hands_back_must_be_the_one_selected()
    {
        var target = Resolver(Dxs(Dx("NVIDIA GeForce RTX 5070", 0xA, 1)), Nvs(Nv(0, "NVIDIA GeForce RTX 5070", 1)), out _, out _)
            .Select(new GpuLuid(0xA, 0)).Target!;

        Assert.True(GpuTargetResolver.IsSameAdapter(target, new GpuLuid(0xA, 0), new GpuPciLocation(1, 0, 0)));
        Assert.False(GpuTargetResolver.IsSameAdapter(target, new GpuLuid(0xB, 0), new GpuPciLocation(1, 0, 0)));
        Assert.False(GpuTargetResolver.IsSameAdapter(target, new GpuLuid(0xA, 0), new GpuPciLocation(6, 0, 0)));
        Assert.False(GpuTargetResolver.IsSameAdapter(target, new GpuLuid(0xA, 0), new GpuPciLocation(1, 0, 1)));
        Assert.False(GpuTargetResolver.IsSameAdapter(target, new GpuLuid(0xA, 0), null));
        Assert.False(GpuTargetResolver.IsSameAdapter(target, new GpuLuid(0xA, 1), new GpuPciLocation(1, 0, 0)));
    }

    [Fact]
    public void Every_refusal_has_its_own_fixed_code_and_one_of_the_two_gpu_safety_evidence_codes()
    {
        var codes = new HashSet<string>();
        foreach (var refusal in Enum.GetValues<GpuTargetRefusal>())
        {
            var code = GpuTargetRefusals.Code(refusal);
            Assert.StartsWith("gpu-target-", code, StringComparison.Ordinal);
            Assert.NotEqual("gpu-target-unknown", code);
            Assert.True(codes.Add(code), $"{refusal} shares its code");
            Assert.True(
                GpuTargetRefusals.Evidence(refusal) is CheckEvidenceCode.GpuTargetUnavailable or CheckEvidenceCode.GpuTargetMismatch,
                $"{refusal} maps outside gpu.safety");
        }
    }
}
