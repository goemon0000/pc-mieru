using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Storage;
using PcMieru.Core.Karte;

namespace PcMieru.Core.Tests.Karte;

/// <summary>What the once-a-day record asks the drives, against what the button asks: nobody asked for it, so it wakes nothing.</summary>
public class KarteRecorderTests
{
    [Theory]
    [InlineData(true, "daily", "awake")]
    [InlineData(false, "All", "all, elevation False")]
    public async Task Only_the_automatic_record_takes_the_short_way(bool automatic, string hardware, string health)
    {
        var spy = new Spy();
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, registry =>
        {
            registry.Set<IHardwareProvider>(spy);
            registry.Set<IStorageHealthProvider>(spy);
        });

        await KarteRecorder.MeasureAsync(services, "0.0.0", automatic);

        Assert.Equal([hardware, health], spy.Asked);
    }

    [Fact]
    public void A_drive_that_sleeps_is_asked_for_nothing_but_what_windows_holds()
    {
        var name = new DeviceDescriptor("", "Sample Disk 4TB", "1.0", "", 11, false, 0);
        var asked = 0;
        Value<long> Size()
        {
            asked++;
            return Value.Ok(4_000_000_000_000, "sample");
        }

        Value<string> Kind()
        {
            asked++;
            return Value.Ok("HDD", "sample");
        }

        var asleep = StorageCollector.Identity(1, name, true, Size, Kind);
        Assert.Equal(0, asked);
        Assert.Equal("Sample Disk 4TB", asleep.Model.Data);
        Assert.Equal((ValueStatus.NotCollected, ValueStatus.NotCollected), (asleep.CapacityBytes.Status, asleep.Details!.MediaType.Status));

        var awake = StorageCollector.Identity(1, name, false, Size, Kind);
        Assert.Equal(2, asked);
        Assert.Equal((4_000_000_000_000, "HDD"), (awake.CapacityBytes.Data, awake.Details!.MediaType.Data));
        Assert.All([asleep, awake], d => Assert.Equal((ValueStatus.NotCollected, 0), (d.TrimSupported.Status, d.Volumes.Count)));
    }

    private sealed class Spy : IHardwareProvider, IStorageHealthProvider
    {
        private readonly List<string> _asked = [];

        public string[] Asked
        {
            get
            {
                lock (_asked)
                {
                    return [.. _asked];
                }
            }
        }

        public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default) => Hardware(category.ToString());

        public Task<HardwareInfo> GetForDailyRecordAsync(CancellationToken ct = default) => Hardware("daily");

        public void Invalidate()
        {
        }

        public Task<IReadOnlyList<DriveHealth>> ReadAsync(bool allowElevation, CancellationToken ct = default) => Health($"all, elevation {allowElevation}");

        public Task<IReadOnlyList<DriveHealth>> ReadAwakeAsync(CancellationToken ct = default) => Health("awake");

        private Task<HardwareInfo> Hardware(string what)
        {
            Add(what);
            return new FakeHardwareProvider().GetAsync(HardwareCategory.All);
        }

        private Task<IReadOnlyList<DriveHealth>> Health(string what)
        {
            Add(what);
            return Task.FromResult<IReadOnlyList<DriveHealth>>([]);
        }

        private void Add(string what)
        {
            lock (_asked)
            {
                _asked.Add(what);
            }
        }
    }
}
