using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>An id is tied to an IGCL device only when the LUID and the PCI location both agree; anything less is a refusal with a reason, never a guess.</summary>
public class IgclMatchTests
{
    private const uint Intel = 0x8086;
    private const uint Nvidia = 0x10DE;

    private static string Luid(uint low, int high = 0) => $"luid_0x{(uint)high:x8}_0x{low:x8}";

    private static IgclDisplayFacts Display(uint low, uint vendor, uint bus, uint device, uint function = 0, bool hasPci = true, bool software = false, int high = 0) =>
        new(Luid(low, high), low, high, vendor, software, hasPci, bus, device, function);

    private static IgclDeviceFacts Device(int index, uint low, uint bus, uint device, uint function = 0, uint vendor = Intel, uint type = 1, bool hasLuid = true, int high = 0,
        bool noPci = false, (uint, uint, uint)? bdf = null) =>
        new(index, hasLuid, low, high, type, vendor, false, noPci ? null : new IgclPciAddress(0, bus, device, function), bdf ?? (bus, device, function));

    // A laptop: the Intel iGPU at 0:2.0 and an NVIDIA card at 1:0.0. IGCL lists the Intel device only.
    private static readonly IgclDisplayFacts IntelIgpu = Display(0x1a2b3, Intel, 0, 2);
    private static readonly IgclDisplayFacts NvidiaCard = Display(0x1a2b4, Nvidia, 1, 0);

    [Fact]
    public void TheIntelAdapterIsMatchedByLuidAndPciLocation()
    {
        var result = IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu, NvidiaCard], [Device(0, 0x1a2b3, 0, 2)]);
        Assert.True(result.Matched);
        Assert.Equal(0, result.DeviceIndex);
    }

    [Fact]
    public void AnotherVendorsAdapterIsNeverTiedToAnIntelDevice()
    {
        var result = IgclMatch.Resolve(NvidiaCard.LuidText, [IntelIgpu, NvidiaCard], [Device(0, 0x1a2b3, 0, 2)]);
        Assert.False(result.Matched);
        Assert.Equal("igcl-not-intel", result.Code);
    }

    [Fact]
    public void AnIdThatIsNoAdapterIsRefused()
    {
        var result = IgclMatch.Resolve(Luid(0x999), [IntelIgpu, NvidiaCard], [Device(0, 0x1a2b3, 0, 2)]);
        Assert.False(result.Matched);
        Assert.Equal("igcl-not-listed", result.Code);
    }

    [Fact]
    public void OnlyAMissingLuidIsMarkedAsAStaleLibrary()
    {
        // The driver restarted: the adapter has a new LUID that the open library does not list. That, and only that, says "reopen".
        var gone = IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu, NvidiaCard], [Device(0, 0x7777, 0, 2)]);
        Assert.False(gone.Matched);
        Assert.True(gone.LuidNotListed);

        var twice = IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu, NvidiaCard], [Device(0, 0x1a2b3, 0, 2), Device(1, 0x1a2b3, 0, 2)]);
        Assert.False(twice.Matched);
        Assert.False(twice.LuidNotListed);
    }

    [Fact]
    public void ASoftwareAdapterIsNotAnIntelGpu()
    {
        var soft = Display(0x55, Intel, 0, 2, software: true);
        var result = IgclMatch.Resolve(soft.LuidText, [soft], [Device(0, 0x55, 0, 2)]);
        Assert.Equal("igcl-not-intel", result.Code);
    }

    [Fact]
    public void AnIntegratedAndADiscreteIntelGpuAreTiedToTheirOwnDevicesWhateverTheListOrder()
    {
        var arc = Display(0x2000, Intel, 3, 0);
        var displays = new[] { IntelIgpu, arc };
        var devices = new[] { Device(0, 0x2000, 3, 0), Device(1, 0x1a2b3, 0, 2) };

        var igpu = IgclMatch.Resolve(IntelIgpu.LuidText, displays, devices);
        var disc = IgclMatch.Resolve(arc.LuidText, displays, devices);

        Assert.True(igpu.Matched);
        Assert.Equal(1, igpu.DeviceIndex);
        Assert.True(disc.Matched);
        Assert.Equal(0, disc.DeviceIndex);
    }

    [Fact]
    public void ADeviceWhosePciLocationIsAnotherAdaptersIsRefusedEvenWithTheSameLuid()
    {
        var arc = Display(0x2000, Intel, 3, 0);
        // The LUID says Arc but the location says the iGPU: one of the two sources is wrong, so neither is trusted.
        var result = IgclMatch.Resolve(arc.LuidText, [IntelIgpu, arc], [Device(0, 0x2000, 0, 2), Device(1, 0x1a2b3, 3, 0)]);
        Assert.False(result.Matched);
        Assert.Equal("igcl-identity-mismatch", result.Code);
    }

    [Fact]
    public void NoDeviceWithTheLuidIsUnconfirmed()
    {
        var result = IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x7777, 0, 2)]);
        Assert.False(result.Matched);
        Assert.Equal("igcl-identity-unconfirmed", result.Code);
    }

    [Fact]
    public void ADeviceIdThatIsNotALuidIsNeverMatched()
    {
        var result = IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x1a2b3, 0, 2, hasLuid: false)]);
        Assert.False(result.Matched);
        Assert.Equal("igcl-identity-unconfirmed", result.Code);
    }

    [Fact]
    public void TwoDevicesWithOneLuidAreAmbiguous()
    {
        var result = IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x1a2b3, 0, 2), Device(1, 0x1a2b3, 0, 2)]);
        Assert.False(result.Matched);
        Assert.Equal("igcl-ambiguous", result.Code);
    }

    [Fact]
    public void TwoAdaptersWithOneIdAreAmbiguous()
    {
        var twin = Display(0x1a2b3, Intel, 0, 2);
        var result = IgclMatch.Resolve(twin.LuidText, [twin, twin], [Device(0, 0x1a2b3, 0, 2)]);
        Assert.False(result.Matched);
        Assert.Equal("igcl-ambiguous", result.Code);
    }

    [Fact]
    public void WithoutAPciLocationOnEitherSideTheDeviceIsUnconfirmed()
    {
        var noKmt = Display(0x1a2b3, Intel, uint.MaxValue, ushort.MaxValue, ushort.MaxValue, hasPci: false);
        Assert.Equal("igcl-identity-unconfirmed", IgclMatch.Resolve(noKmt.LuidText, [noKmt], [Device(0, 0x1a2b3, 0, 2)]).Code);

        Assert.Equal("igcl-identity-unconfirmed", IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x1a2b3, 0, 2, noPci: true)]).Code);

        // 0:0.0 is the host bridge, never a GPU: it is how an unfilled address looks.
        Assert.Equal("igcl-identity-unconfirmed", IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x1a2b3, 0, 0, bdf: (0, 2, 0))]).Code);
    }

    [Fact]
    public void ADeviceThatIsNotAnIntelGraphicsDeviceIsRefused()
    {
        Assert.Equal("igcl-identity-mismatch", IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x1a2b3, 0, 2, vendor: Nvidia)]).Code);
        Assert.Equal("igcl-identity-mismatch", IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x1a2b3, 0, 2, type: 2)]).Code);
    }

    [Fact]
    public void TheAdapterBdfOfTheDevicePropertiesIsAThirdWitnessWhenFilledIn()
    {
        // Filled in and agreeing: fine. All zero (an older driver that does not fill it): the PCI query alone decides. Filled in and different: refused.
        Assert.True(IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x1a2b3, 0, 2, bdf: (0, 2, 0))]).Matched);
        Assert.True(IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x1a2b3, 0, 2, bdf: (0, 0, 0))]).Matched);
        var disagreeing = IgclMatch.Resolve(IntelIgpu.LuidText, [IntelIgpu], [Device(0, 0x1a2b3, 0, 2, bdf: (3, 0, 0))]);
        Assert.False(disagreeing.Matched);
        Assert.Equal("igcl-identity-mismatch", disagreeing.Code);
    }

    [Fact]
    public void TheLuidIsLowPartThenHighPartOfEightBytesAndNothingElse()
    {
        byte[] bytes = [0xb3, 0xa2, 0x01, 0x00, 0xff, 0xff, 0xff, 0xff];
        Assert.True(IgclMatch.TryReadLuid(bytes, out var low, out var high));
        Assert.Equal(0x0001a2b3u, low);
        Assert.Equal(-1, high);

        Assert.False(IgclMatch.TryReadLuid(bytes.AsSpan(0, 4), out _, out _));
        Assert.False(IgclMatch.TryReadLuid(new byte[16], out _, out _));
        Assert.False(IgclMatch.TryReadLuid([], out _, out _));
    }

    [Fact]
    public void ALuidWithANegativeHighPartHasTheSameTextAsTheDisplayList()
    {
        // The id the hardware list uses is luid_0x{high:x8}_0x{low:x8}; a high part of -1 is ffffffff.
        var display = Display(0x10, Intel, 0, 2, high: -1);
        Assert.Equal("luid_0xffffffff_0x00000010", display.LuidText);
        Assert.True(IgclMatch.Resolve(display.LuidText, [display], [Device(0, 0x10, 0, 2, high: -1)]).Matched);
        Assert.False(IgclMatch.Resolve(display.LuidText, [display], [Device(0, 0x10, 0, 2, high: 0)]).Matched);
    }
}
