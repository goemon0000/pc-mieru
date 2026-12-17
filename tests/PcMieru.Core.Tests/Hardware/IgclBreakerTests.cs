using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;
using static PcMieru.Core.Tests.Hardware.GpuDetailFixtures;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>
/// An Intel (IGCL) detail goes through the same host client as NVML and ADLX, so the same circuit breaker covers it: a host that exits or goes
/// silent while an Intel detail is active is not asked for that detail again, and the view says why. The breaker does not look at the provider.
/// </summary>
public class IgclBreakerTests : IDisposable
{
    private const string IntelId = "luid_0x00000000_0x0000d1e2";

    private readonly FakeSensorProcessFactory _factory = new();
    private readonly List<SensorHostClient> _clients = [];
    private long _now = 1_000_000;
    private long _sequence;

    public void Dispose()
    {
        foreach (var c in _clients)
        {
            c.Dispose();
        }
    }

    private SensorHostClient NewClient()
    {
        var options = new SensorHostOptions
        {
            StaleAfter = TimeSpan.FromSeconds(6),
            FirstReadingWait = TimeSpan.FromSeconds(10),
            BackoffStart = TimeSpan.FromSeconds(1),
            BackoffMax = TimeSpan.FromSeconds(30),
            IdleStopAfter = TimeSpan.FromSeconds(60),
            WatchdogInterval = TimeSpan.Zero,
        };
        var client = new SensorHostClient(_factory, options, () => Interlocked.Read(ref _now));
        _clients.Add(client);
        return client;
    }

    private static IFramedSensorClient Framed(SensorHostClient client) => client;

    private void Advance(double seconds) => Interlocked.Add(ref _now, (long)(seconds * 1000));

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("waited for: " + what);
            }

            await Task.Delay(5);
        }
    }

    private async Task Send(SensorHostClient client, GpuDetailReading? detail)
    {
        var sequence = Interlocked.Increment(ref _sequence);
        var frame = SensorFixtures.Frame(1, sequence, 2000, SensorFixtures.Reading(IntelId)) with { Detail = detail };
        _factory.Last.Push(SensorFixtures.Serialize(frame));
        await WaitUntil(() => Framed(client).ReadGpuFramedAsync().GetAwaiter().GetResult().Origin.Frame?.Sequence == sequence, "the frame to be taken");
    }

    private async Task Start(SensorHostClient client)
    {
        var read = client.ReadGpuAsync();
        await WaitUntil(() => _factory.Started.Count > 0, "the process to be launched");
        _factory.Last.Push(SensorFixtures.Serialize(SensorFixtures.Frame(1, Interlocked.Increment(ref _sequence), 2000, SensorFixtures.Reading(IntelId))));
        await read;
    }

    [Fact]
    public async Task AnIntelDetailIsAnsweredLikeAnyOther()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(IntelId);

        await Send(client, Reading(IntelId, 7_000_000, GpuDetailMapper.IgclProvider));
        var view = await Framed(client).ReadGpuDetailAsync(IntelId);

        Assert.Equal(ValueStatus.Ok, view.Status);
        Assert.Equal(GpuDetailMapper.IgclProvider, view.Reading!.Provider);
        Assert.Equal(7_000_000, view.Reading.CapturedMonotonicUs);
    }

    [Fact]
    public async Task AnIntelDetailThatCouldNotBeReadKeepsItsReasonAndItsProvider()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(IntelId);

        var unavailable = GpuDetailMapper.Unavailable(IntelId, GpuDetailMapper.IgclProvider, ValueStatus.Timeout, "sensorhost", "the detail read did not finish in time", 8_000_000, 2000);
        await Send(client, unavailable);
        var view = await Framed(client).ReadGpuDetailAsync(IntelId);

        Assert.Equal(ValueStatus.Ok, view.Status);
        Assert.Equal(GpuDetailMapper.IgclProvider, view.Reading!.Provider);
        Assert.All(GpuDetailFields.Items(view.Reading), i => Assert.NotEqual(ValueStatus.Ok, i.Status));
    }

    [Fact]
    public async Task AHostThatExitsWhileAnIntelDetailIsActiveIsNotAskedForItAgain()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(IntelId);
        await Send(client, Reading(IntelId, 7_000_000, GpuDetailMapper.IgclProvider));

        _factory.Last.HasExited = true;
        _factory.Last.ExitCode = 3;
        Advance(0.5);
        client.Tick();
        Advance(1.1);
        client.Tick();
        await WaitUntil(() => _factory.StartAttempts >= 2, "the second host to be launched");
        await Send(client, null);

        Assert.True(client.IsDetailDisabled(IntelId));
        Assert.DoesNotContain(IntelId, _factory.Last.DetailTargets.ToArray());
        var view = await Framed(client).ReadGpuDetailAsync(IntelId);
        Assert.Null(view.Reading);
        Assert.Equal(ValueStatus.Unsupported, view.Status);
        Assert.Contains("detail-disabled-after-host-restart", view.Reason);
    }

    [Fact]
    public async Task AHostThatGoesSilentWhileAnIntelDetailIsActiveTripsTheBreaker()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(IntelId);
        await Send(client, Reading(IntelId, 7_000_000, GpuDetailMapper.IgclProvider));

        Advance(7);
        client.Tick();
        Advance(1.1);
        client.Tick();

        Assert.Equal(2, _factory.StartAttempts);
        Assert.True(client.IsDetailDisabled(IntelId));
        Assert.DoesNotContain(IntelId, _factory.Last.DetailTargets.ToArray());
    }
}
