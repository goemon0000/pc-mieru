using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>
/// The PCI function of an NVML device only exists as text ("domain:bus:device.function"). The GPU check joins display adapters to NVML devices on
/// it, so a text the numbers do not agree with must become "unknown" (null) and never a guessed function.
/// </summary>
public class NvmlBusIdTests
{
    [Theory]
    [InlineData("00000000:01:00.0", 0u, 1u, 0u, 0u)]
    [InlineData("00000000:0A:00.0", 0u, 10u, 0u, 0u)]
    [InlineData("00000000:41:1F.3", 0u, 0x41u, 0x1Fu, 3u)]
    [InlineData("0000000F:02:00.1", 0xFu, 2u, 0u, 1u)]
    public void The_function_is_read_from_the_bus_id_text(string text, uint domain, uint bus, uint device, uint expected)
    {
        Assert.Equal(expected, NvmlReader.FunctionOf(text, domain, bus, device));
    }

    [Theory]
    [InlineData("")]
    [InlineData("00000000:01:00")]
    [InlineData("00000000:01.0")]
    [InlineData("0000:00:01:00.0")]
    [InlineData("00000000:01:00.8")]
    [InlineData("00000000:01:00.x")]
    [InlineData("zzzzzzzz:01:00.0")]
    public void A_text_that_is_not_a_bus_id_gives_no_function(string text)
    {
        Assert.Null(NvmlReader.FunctionOf(text, 0, 1, 0));
    }

    [Theory]
    [InlineData(1u, 1u, 0u)] // domain differs from the number
    [InlineData(0u, 2u, 0u)] // bus differs
    [InlineData(0u, 1u, 1u)] // device differs
    public void A_text_that_disagrees_with_the_numbers_gives_no_function(uint domain, uint bus, uint device)
    {
        Assert.Null(NvmlReader.FunctionOf("00000000:01:00.0", domain, bus, device));
    }
}
