using PcMieru.Core.Hardware;

namespace PcMieru.Core.Tests.Hardware;

public sealed class GpuDetailMemoryTimeTests
{
    // 12-10 real machine (UTC+9): the PDH sample time of the GPU adapter memory was read as a UTC FILETIME and came out
    // 9 h in the future ("takenAtUtc":"...T23:23Z" while it was 14:23Z). The time must be the moment of the sample.
    [Fact]
    public void The_sample_time_is_the_moment_of_the_read_not_the_local_wall_clock_labelled_UTC()
    {
        var before = DateTimeOffset.UtcNow;
        var memory = GpuDetailMemory.Read(CancellationToken.None);
        var after = DateTimeOffset.UtcNow;

        Assert.InRange(memory.TakenAtUtc, before - TimeSpan.FromSeconds(5), after + TimeSpan.FromSeconds(5));
    }
}
