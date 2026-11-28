using PcMieru.Checks;

namespace PcMieru.Gui;

/// <summary>What the fake GPU run ends as (the fake runner's, for the smoke run and the tests).</summary>
internal enum FakeGpuScenario
{
    Completed,
    ThermalStop,
    StartHot,
}

/// <summary>The made-up cards of <c>--fakes</c> and of the tests: nothing here opens a device.</summary>
internal static class FakeGpuDevices
{
    public const string CardA = "luid_0x00000000_0x0000a001";
    public const string CardB = "luid_0x00000000_0x0000a002";
    public const string NameA = "NVIDIA GeForce RTX 4070";
    public const string NameB = "NVIDIA GeForce RTX 3060";

    public static string NameOf(string? adapter) => adapter == CardB ? NameB : NameA;
}

/// <summary>The fake source of the picker: 0, 1 or 2 made-up cards, or a refusal. It counts how often it was asked.</summary>
internal sealed class FakeGpuDeviceSource(int cards = 2, CheckEvidenceCode? refusal = null) : IGpuPickerSource, IFakeImplementation
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public GpuDeviceListing List()
    {
        Interlocked.Increment(ref _calls);
        if (refusal is { } code)
        {
            return new GpuDeviceListing([], code);
        }

        return cards switch
        {
            <= 0 => new GpuDeviceListing([], CheckEvidenceCode.GpuTargetUnavailable),
            1 => new GpuDeviceListing([new GpuDeviceChoice(FakeGpuDevices.CardA, FakeGpuDevices.NameA)], null),
            _ => new GpuDeviceListing(
                [
                    new GpuDeviceChoice(FakeGpuDevices.CardA, FakeGpuDevices.NameA, "PCI 01:00.0"),
                    new GpuDeviceChoice(FakeGpuDevices.CardB, FakeGpuDevices.NameB, "PCI 05:00.0"),
                ],
                null),
        };
    }
}
