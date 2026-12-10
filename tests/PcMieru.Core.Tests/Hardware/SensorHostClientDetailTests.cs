using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;
using static PcMieru.Core.Tests.Hardware.GpuDetailFixtures;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>The GPU detail subscription of the SensorHost client (SPEC-1208 3.3): the request line, its re-send after a restart, and what a frame's detail may do.</summary>
public class SensorHostClientDetailTests : IDisposable
{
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

    /// <summary>Sends one frame (with or without a detail) to the newest process and waits until the client has taken it.</summary>
    private async Task Send(SensorHostClient client, GpuDetailReading? detail, string gpuId = Luid)
    {
        var sequence = Interlocked.Increment(ref _sequence);
        var frame = SensorFixtures.Frame(1, sequence, 2000, SensorFixtures.Reading(gpuId)) with { Detail = detail };
        _factory.Last.Push(SensorFixtures.Serialize(frame));
        await WaitUntil(() => Framed(client).ReadGpuFramedAsync().GetAwaiter().GetResult().Origin.Frame?.Sequence == sequence, "the frame to be taken");
    }

    /// <summary>Starts the host with the first read and answers it with a frame without detail.</summary>
    private async Task Start(SensorHostClient client)
    {
        var read = client.ReadGpuAsync();
        await WaitUntil(() => _factory.Started.Count > 0, "the process to be launched");
        _factory.Last.Push(SensorFixtures.Serialize(SensorFixtures.Frame(1, Interlocked.Increment(ref _sequence), 2000, SensorFixtures.Reading(Luid))));
        await read;
    }

    [Fact]
    public async Task AnAskBeforeTheHostRunsIsSentWhenTheHostStarts()
    {
        var client = NewClient();
        Framed(client).SetGpuDetail(Luid);
        Assert.Equal(Luid, client.DetailTarget);
        Assert.Empty(_factory.Started);

        await Start(client);

        await WaitUntil(() => _factory.Last.DetailTargets.Count > 0, "the request to reach the host");
        Assert.Equal(new string?[] { Luid }, _factory.Last.DetailTargets.ToArray());
    }

    [Fact]
    public async Task TheRequestIsSentOncePerChangeAndEndedWithNull()
    {
        var client = NewClient();
        await Start(client);

        Framed(client).SetGpuDetail(Luid);
        Framed(client).SetGpuDetail(Luid);
        Framed(client).SetGpuDetail(null);
        Framed(client).SetGpuDetail(null);

        Assert.Equal(new string?[] { Luid, null }, _factory.Last.DetailTargets.ToArray());
        Assert.Null(client.DetailTarget);
    }

    [Fact]
    public async Task AnIdThatCouldNotBeSentIsTreatedAsNoSubscription()
    {
        var client = NewClient();
        await Start(client);

        Framed(client).SetGpuDetail("bad id; rm");

        Assert.Null(client.DetailTarget);
        Assert.Empty(_factory.Last.DetailTargets);
    }

    [Fact]
    public async Task WithoutASubscriptionAFramesDetailIsNotKept()
    {
        var client = NewClient();
        await Start(client);

        await Send(client, Reading());
        var view = await Framed(client).ReadGpuDetailAsync(Luid);

        Assert.Null(view.Reading);
        Assert.NotEqual(ValueStatus.Ok, view.Status);
    }

    [Fact]
    public async Task ADetailForTheSubscribedGpuIsAnsweredWithItsOwnTimeAndFrame()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);

        await Send(client, Reading(capturedUs: 7_654_321));
        var view = await Framed(client).ReadGpuDetailAsync(Luid);

        Assert.Equal(ValueStatus.Ok, view.Status);
        Assert.Equal(7_654_321, view.Reading!.CapturedMonotonicUs);
        Assert.NotNull(view.Origin!.Frame);
    }

    [Fact]
    public async Task AskingForAnotherGpuThanTheSubscribedOneGivesNoReading()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, Reading());

        var view = await Framed(client).ReadGpuDetailAsync("nvml:3");

        Assert.Null(view.Reading);
        Assert.Equal(ValueStatus.NotCollected, view.Status);
    }

    [Fact]
    public async Task ADetailAboutAnotherGpuIsDroppedAndTheFrameStillWorks()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);

        await Send(client, Reading("nvml:1"));
        var view = await Framed(client).ReadGpuDetailAsync(Luid);
        var plain = await client.ReadGpuAsync();

        Assert.Null(view.Reading);
        Assert.NotEqual(ValueStatus.Ok, view.Status);
        Assert.True(plain.IsOk);
    }

    [Fact]
    public async Task ADetailOfAnUnknownVersionDropsOnlyTheDetailNeverTheFrame()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);

        await Send(client, Reading() with { SchemaVersion = "9" });
        var view = await Framed(client).ReadGpuDetailAsync(Luid);
        var plain = await client.ReadGpuAsync();

        Assert.Null(view.Reading);
        Assert.Equal(ValueStatus.Error, view.Status);
        Assert.Contains("version 9", view.Reason);
        Assert.True(plain.IsOk);
        Assert.Equal(Luid, plain.Data![0].Id);
    }

    [Fact]
    public async Task AGoodDetailAfterABadOneClearsTheProblem()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, Reading() with { SchemaVersion = "9" });

        await Send(client, Reading(capturedUs: 9_000_000));
        var view = await Framed(client).ReadGpuDetailAsync(Luid);

        Assert.Equal(ValueStatus.Ok, view.Status);
    }

    [Fact]
    public async Task ADetailThatStopsComingIsATimeoutAndNotTheOldNumbers()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, Reading());
        Advance(4);
        await Send(client, null); // frames keep coming, the detail does not
        Advance(4);
        await Send(client, null);

        var view = await Framed(client).ReadGpuDetailAsync(Luid);

        Assert.Null(view.Reading);
        Assert.Equal(ValueStatus.Timeout, view.Status);
        Assert.Contains("has not been updated", view.Reason);
    }

    [Fact]
    public async Task ChangingTheSubscribedGpuForgetsTheDetailOfTheOldOne()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, Reading());

        Framed(client).SetGpuDetail("nvml:1");
        var view = await Framed(client).ReadGpuDetailAsync("nvml:1");

        Assert.Null(view.Reading);
        Assert.Equal(new string?[] { Luid, "nvml:1" }, _factory.Last.DetailTargets.ToArray());
    }

    [Fact]
    public async Task AfterARestartTheNewHostIsToldAgainAndTheOldDetailIsGone()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, Reading());

        _factory.Last.HasExited = true;
        _factory.Last.ExitCode = 3;
        Advance(0.5);
        client.Tick();
        Advance(1.1);
        client.Tick();
        Assert.Equal(2, _factory.StartAttempts);

        await WaitUntil(() => _factory.Last.DetailTargets.Count > 0, "the new host to be told");
        Assert.Equal(new string?[] { Luid }, _factory.Last.DetailTargets.ToArray());
        Assert.Equal(Luid, client.DetailTarget);
        var view = await Framed(client).ReadGpuDetailAsync(Luid);
        Assert.Null(view.Reading); // the first host's numbers are not shown for the second
    }

    [Fact]
    public async Task AFramedClientWithoutDetailSupportSaysSo()
    {
        var plain = new PlainFramedClient();

        var view = await ((IFramedSensorClient)plain).ReadGpuDetailAsync(Luid);

        Assert.Equal(ValueStatus.Unsupported, view.Status);
        ((IFramedSensorClient)plain).SetGpuDetail(Luid); // the default does nothing and does not throw
    }

    private sealed class PlainFramedClient : IFramedSensorClient
    {
        public int RequestedPeriodMs => 2000;

        public bool IsHostRestarting => false;

        public Task<Value<IReadOnlyList<GpuSensorReading>>> ReadGpuAsync(CancellationToken ct = default) =>
            Task.FromResult(Value.Unsupported<IReadOnlyList<GpuSensorReading>>("test", "none"));

        public Task<GpuSensorView> ReadGpuFramedAsync(CancellationToken ct = default) =>
            Task.FromResult(new GpuSensorView(Value.Unsupported<IReadOnlyList<GpuSensorReading>>("test", "none"), SourceOrigin.Missing(SourceGap.NotStarted)));

        public void Dispose()
        {
        }
    }
}
