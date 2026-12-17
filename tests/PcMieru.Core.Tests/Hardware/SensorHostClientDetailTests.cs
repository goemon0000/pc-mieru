using System.Text.Json.Nodes;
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
    public async Task TheIgclRequestCanReadAnIntelOnlyFrameWithoutChangingTheExistingReader()
    {
        var client = NewClient();
        Framed(client).SetGpuDetail(Luid);
        var read = client.ReadIntelGpuDetailAsync(Luid, CancellationToken.None);
        await WaitUntil(() => _factory.Started.Count > 0, "the process to be launched");
        var sequence = Interlocked.Increment(ref _sequence);
        var frame = SensorFixtures.Frame(1, sequence, 2000, SensorFixtures.Reading(Luid)) with
        {
            Gpus = Value.Unsupported<IReadOnlyList<GpuSensorReading>>("sensorhost"),
            Detail = Reading(provider: "igcl"),
        };
        _factory.Last.Push(SensorFixtures.Serialize(frame));

        var detail = await read;
        Assert.Equal(ValueStatus.Ok, detail.Status);
        Assert.Equal("igcl", detail.Reading!.Provider);
        Assert.Equal(ValueStatus.Unsupported, (await Framed(client).ReadGpuDetailAsync(Luid)).Status);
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
    public async Task ADetailOfAShapeThisBuildDoesNotKnowDropsOnlyTheDetailAndSaysWhy()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        var sequence = Interlocked.Increment(ref _sequence);
        var frame = SensorFixtures.Frame(1, sequence, 2000, SensorFixtures.Reading(Luid)) with { Detail = Reading() };
        var root = (JsonObject)JsonNode.Parse(SensorFixtures.Serialize(frame))!;
        root["detail"] = new JsonArray(1, 2, 3);
        _factory.Last.Push(root.ToJsonString());
        await WaitUntil(() => Framed(client).ReadGpuFramedAsync().GetAwaiter().GetResult().Origin.Frame?.Sequence == sequence, "the frame to be taken");

        var view = await Framed(client).ReadGpuDetailAsync(Luid);
        var plain = await client.ReadGpuAsync();

        Assert.Null(view.Reading);
        Assert.Equal(ValueStatus.Error, view.Status);
        Assert.Contains("could not be read", view.Reason);
        Assert.True(plain.IsOk);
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

    private async Task RestartAfterExit(SensorHostClient client)
    {
        _factory.Last.HasExited = true;
        _factory.Last.ExitCode = 3;
        Advance(0.5);
        client.Tick();
        Advance(1.1);
        client.Tick();
        await WaitUntil(() => _factory.StartAttempts >= 2, "the second host to be launched");
    }

    [Fact]
    public async Task AHostThatFailsWhileADetailIsActiveIsNotToldTheSameTargetAgain()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, Reading());

        await RestartAfterExit(client);
        await Send(client, null); // the new host's first frame

        Assert.Equal(2, _factory.StartAttempts);
        Assert.True(client.IsDetailDisabled(Luid));
        Assert.Equal(Luid, client.DetailTarget); // the view still believes it is subscribed; it is told why there is no detail
        Assert.DoesNotContain(Luid, _factory.Last.DetailTargets.ToArray());
        var view = await Framed(client).ReadGpuDetailAsync(Luid);
        Assert.Null(view.Reading);
        Assert.Equal(ValueStatus.Unsupported, view.Status);
        Assert.Contains("detail-disabled-after-host-restart", view.Reason);
    }

    // SensorHost ends itself (exit code 4, StuckFrameWatch) when a hung detail worker keeps the vendor library shut. Here EVERY host that is told the
    // detail target hangs on it again and ends itself; the app must not go round launch -> hang -> exit for ever: it is replaced once, the next host is
    // never told the target, and the detail shows a stable "switched off" state.
    [Fact]
    public async Task HostsThatEndThemselvesOnTheDetailAreReplacedOnceAndThenTheDetailStaysSwitchedOff()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, Reading());

        for (var round = 0; round < 6; round++)
        {
            var host = _factory.Last;
            var started = _factory.Started.Count;
            var told = host.DetailTargets.ToArray().Contains(Luid);
            if (told)
            {
                host.StderrTail = "sensorhost the vendor library is still held by the hung detail read";
                host.ExitCode = 4;
                host.HasExited = true; // this host was asked for the detail, hung on it and ended itself
            }

            Advance(0.5);
            client.Tick();
            Advance(1.1);
            client.Tick();
            if (told)
            {
                await WaitUntil(() => _factory.Started.Count > started, "the replacement host to be launched");
            }

            await Send(client, null); // a host that was not told the detail stays healthy and keeps giving frames
        }

        var launches = _factory.StartAttempts;
        for (var i = 0; i < 20; i++)
        {
            Advance(2);
            client.Tick();
            await Send(client, null);
        }

        Assert.Equal(2, launches);
        Assert.Equal(launches, _factory.StartAttempts); // no third launch: the loop stopped at the breaker
        Assert.Equal(0, client.ConsecutiveFailures);
        Assert.True(client.IsDetailDisabled(Luid));
        Assert.DoesNotContain(Luid, _factory.Last.DetailTargets.ToArray());
        var view = await Framed(client).ReadGpuDetailAsync(Luid);
        Assert.Null(view.Reading);
        Assert.Equal(ValueStatus.Unsupported, view.Status);
        Assert.Contains("detail-disabled-after-host-restart", view.Reason);
    }

    [Fact]
    public async Task ASilentHostWhileADetailIsActiveTripsTheBreakerToo()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, Reading());

        Advance(7); // frames stop (a detail read that never returns): the watchdog replaces the host
        client.Tick();
        Advance(1.1);
        client.Tick();

        Assert.Equal(2, _factory.StartAttempts);
        Assert.True(client.IsDetailDisabled(Luid));
        Assert.DoesNotContain(Luid, _factory.Last.DetailTargets.ToArray());
    }

    [Fact]
    public async Task SelectingTheSwitchedOffGpuAgainStillSendsNothing()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await RestartAfterExit(client);

        Framed(client).SetGpuDetail(null);
        Framed(client).SetGpuDetail(Luid);

        Assert.True(client.IsDetailDisabled(Luid));
        Assert.DoesNotContain(Luid, _factory.Last.DetailTargets.ToArray());
    }

    [Fact]
    public async Task AnotherGpuStillGetsItsDetailAfterTheBreakerTripped()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await RestartAfterExit(client);

        Framed(client).SetGpuDetail("nvml:1");

        Assert.False(client.IsDetailDisabled("nvml:1"));
        Assert.Contains("nvml:1", _factory.Last.DetailTargets.ToArray());
    }

    [Fact]
    public async Task AHostThatFailsWithNoDetailActiveDoesNotTripTheBreaker()
    {
        var client = NewClient();
        await Start(client);
        await RestartAfterExit(client);

        Framed(client).SetGpuDetail(Luid);

        Assert.False(client.IsDetailDisabled(Luid));
        Assert.Equal(new string?[] { Luid }, _factory.Last.DetailTargets.ToArray());
    }

    [Fact]
    public async Task AFailureAfterTheDetailWasEndedDoesNotTripTheBreaker()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        Framed(client).SetGpuDetail(null);

        await RestartAfterExit(client);

        Assert.False(client.IsDetailDisabled(Luid));
    }

    private static GpuDetailReading HungMarker(string gpuId) =>
        GpuDetailMapper.Unavailable(gpuId, "nvml", ValueStatus.Timeout, "sensorhost", "the detail read did not finish in time", 8_000_000, 2000);

    // The host hung on Luid and said so (all values Timeout, GpuId = Luid); the view moved to another GPU before the host ended itself.
    // The breaker must switch off the GPU that hung, not the one that happens to be subscribed when the host stops.
    [Fact]
    public async Task AHostThatReportedAHangOnAnEarlierGpuSwitchesOffThatGpuNotTheOneSubscribedSince()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, HungMarker(Luid));

        Framed(client).SetGpuDetail("nvml:1");
        await RestartAfterExit(client);

        Assert.True(client.IsDetailDisabled(Luid));
        Assert.False(client.IsDetailDisabled("nvml:1"));
        Assert.Contains("nvml:1", _factory.Last.DetailTargets.ToArray()); // the innocent GPU is asked again by the new host
        Assert.DoesNotContain(Luid, _factory.Last.DetailTargets.ToArray());
    }

    [Fact]
    public async Task AReportedHangStillSwitchesOffItsGpuWhenTheViewWasLeftBeforeTheHostStopped()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, HungMarker(Luid));

        Framed(client).SetGpuDetail(null);
        await RestartAfterExit(client);

        Assert.True(client.IsDetailDisabled(Luid));
    }

    [Fact]
    public async Task AReportedHangBelongsToThatHostOnlyAndIsForgottenWhenItStops()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, HungMarker(Luid));
        await RestartAfterExit(client); // Luid is switched off here
        await Send(client, null);
        Framed(client).SetGpuDetail("nvml:1");

        _factory.Last.HasExited = true;
        _factory.Last.ExitCode = 3;
        Advance(0.5);
        client.Tick();
        Advance(1.1);
        client.Tick();
        await WaitUntil(() => _factory.StartAttempts >= 3, "the third host to be launched");

        Assert.True(client.IsDetailDisabled(Luid));
        Assert.True(client.IsDetailDisabled("nvml:1")); // no hang was reported by the second host: it is the subscribed GPU that is blamed
    }

    // The host stopped without saying which GPU hung. The client cannot tell whether the read that stuck was on the old or on the new target, so
    // it blames the subscribed one. A fix needs SensorHost to say which GPU it is reading (a protocol change); until then this is the behaviour.
    [Fact]
    public async Task CurrentBehaviour_AHostThatStopsWithoutReportingBlamesTheGpuSubscribedAtThatMomentEvenIfTheTargetWasJustSwitched()
    {
        var client = NewClient();
        await Start(client);
        Framed(client).SetGpuDetail(Luid);
        await Send(client, Reading()); // Luid was read fine

        Framed(client).SetGpuDetail("nvml:1");
        await RestartAfterExit(client);

        Assert.True(client.IsDetailDisabled("nvml:1"));
        Assert.False(client.IsDetailDisabled(Luid));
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
