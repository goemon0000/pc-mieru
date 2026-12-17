using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;
using static PcMieru.Core.Tests.Hardware.GpuDetailFixtures;

namespace PcMieru.Core.Tests.Hardware;

public class GpuDetailSessionTests
{
    private const string LuidB = "luid_0x00000000_0x0001a2c4";
    private static readonly DateTimeOffset Wall = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly ScriptedDetailClient _client = new();
    private long _nowUs = 10_000_000;

    private GpuDetailSession NewSession(string? luid = Luid, string? pci = null) =>
        new(_client, luid, pci, () => Interlocked.Read(ref _nowUs), () => Wall);

    private void SetNowMs(long ms) => Interlocked.Exchange(ref _nowUs, ms * 1000);

    private void Answer(GpuDetailReading reading, long generation = 1, long sequence = 1) =>
        _client.Detail = _ => new GpuDetailView(reading, ValueStatus.Ok, string.Empty, new SourceOrigin(new FrameId(generation, sequence), reading.CapturedMonotonicUs, 2000));

    [Fact]
    public async Task ItSubscribesToTheGpuMatchedByLuidAndReturnsEveryFieldInOrder()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid), SensorFixtures.Reading(LuidB));
        Answer(Reading(capturedUs: 9_000_000));
        using var session = NewSession();

        var sample = await session.PollAsync();

        Assert.Equal(Luid, session.SubscribedId);
        Assert.Equal(new string?[] { Luid }, _client.Calls.ToArray());
        Assert.Equal(GpuDetailFields.Keys, sample.Items.Select(i => i.Key).ToList());
        Assert.Equal("nvml", sample.Provider);
        Assert.False(sample.Delayed);
        Assert.Equal(9_000_000, sample.CapturedMonotonicUs);
    }

    [Fact]
    public async Task ItFallsBackToThePciPositionWhenTheLuidIsNotInTheReadings()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading("nvml:0", extras: SensorFixtures.Extras(pciBusId: "0000:01:00")));
        Answer(Reading("nvml:0", capturedUs: 9_000_000));
        using var session = NewSession(LuidB, "bus 1, device 0, function 0");

        var sample = await session.PollAsync();

        Assert.Equal("nvml:0", session.SubscribedId);
        Assert.Equal(ValueStatus.Ok, sample.Items.First(i => i.Key == "temperatureC").Status);
    }

    [Fact]
    public async Task TwoIdenticalCardsThatCannotBeToldApartGiveNoVendorValuesAndNoSubscription()
    {
        // Same bus position reported twice (or neither matches): picking one would show another card's numbers.
        _client.Gpus = SensorFixtures.Readings(
            SensorFixtures.Reading("nvml:0", extras: SensorFixtures.Extras(pciBusId: "0000:01:00")),
            SensorFixtures.Reading("nvml:1", extras: SensorFixtures.Extras(pciBusId: "0000:01:00")));
        Answer(Reading("nvml:0"));
        using var session = NewSession(LuidB, "bus 1, device 0, function 0");

        var sample = await session.PollAsync();

        Assert.Null(session.SubscribedId);
        Assert.Empty(_client.Calls);
        Assert.Equal(GpuDetailFields.Keys.Count, sample.Items.Count);
        Assert.All(sample.Items, i =>
        {
            Assert.Equal(ValueStatus.Unsupported, i.Status);
            Assert.Contains("exactly one", i.Detail);
        });
        Assert.Null(sample.CapturedMonotonicUs);
    }

    [Fact]
    public async Task AnIntegratedAndADiscreteGpuOfOneNameDoNotMatchEachOtherByName()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(LuidB, "AMD Radeon(TM) Graphics"));
        using var session = NewSession(Luid, null);

        var sample = await session.PollAsync();

        Assert.Null(session.SubscribedId);
        Assert.Empty(_client.Calls);
        Assert.All(sample.Items, i => Assert.Equal(ValueStatus.Unsupported, i.Status));
    }

    [Fact]
    public async Task WhenTheGpuStopsBeingUniqueTheSubscriptionIsEnded()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000));
        using var session = NewSession(Luid, "bus 1, device 0, function 0");
        await session.PollAsync();
        Assert.Equal(Luid, session.SubscribedId);

        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid), SensorFixtures.Reading(Luid));
        await session.PollAsync();

        Assert.Null(session.SubscribedId);
        Assert.Equal(new string?[] { Luid, null }, _client.Calls.ToArray());
    }

    [Fact]
    public async Task ASensorReadThatFailedGivesItsStatusOnEveryFieldAndNeverSubscribes()
    {
        _client.Gpus = Value.Missing<IReadOnlyList<GpuSensorReading>>(ValueStatus.Error, "sensorhost", "SensorHost exited");
        using var session = NewSession();

        var sample = await session.PollAsync();

        Assert.Empty(_client.Calls);
        Assert.All(sample.Items, i =>
        {
            Assert.Equal(ValueStatus.Error, i.Status);
            Assert.Equal("SensorHost exited", i.Detail);
        });
    }

    [Fact]
    public async Task TheCaptureTimeIsTheWallClockMinusTheAgeOfTheReading()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 8_000_000)); // two seconds before "now"
        using var session = NewSession();

        var sample = await session.PollAsync();

        Assert.Equal(Wall - TimeSpan.FromSeconds(2), sample.CapturedAt);
    }

    [Fact]
    public async Task ThePreviousSampleIsReturnedWhenTheReadingHasNotChanged()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000));
        using var session = NewSession();

        var first = await session.PollAsync();
        var second = await session.PollAsync();

        Assert.Same(first, second);
    }

    [Fact]
    public async Task AChangedSourceCutsTheSeriesOfThatFieldOnly()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000));
        using var session = NewSession();
        var first = await session.PollAsync();
        Assert.Empty(first.CutKeys);

        SetNowMs(12_000);
        Answer(Reading(capturedUs: 11_000_000) with { TemperatureC = Value.Ok(61.0, "test:other") });
        var second = await session.PollAsync();

        Assert.Equal(new[] { "temperatureC" }, second.CutKeys.ToArray());
    }

    [Fact]
    public async Task ARestartOfTheHostCutsEverySeries()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000), generation: 1, sequence: 4);
        using var session = NewSession();
        await session.PollAsync();

        SetNowMs(12_000);
        Answer(Reading(capturedUs: 11_000_000), generation: 2, sequence: 1);
        var second = await session.PollAsync();

        Assert.Equal(GpuDetailFields.Keys.Count, second.CutKeys.Count);
        Assert.All(GpuDetailFields.Keys, k => Assert.Contains(k, second.CutKeys));
    }

    [Fact]
    public async Task ARestartIsFoundEvenWhenPollsWithoutADetailFallBetweenTheTwoReadings()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000), generation: 1, sequence: 4);
        using var session = NewSession();
        await session.PollAsync();

        // What really happens: the host dies, the next polls find a new host that has not produced a detail yet ...
        SetNowMs(11_000);
        _client.Detail = _ => new GpuDetailView(null, ValueStatus.NotCollected, "waiting for the first GPU detail", new SourceOrigin(new FrameId(2, 1), 10_500_000, 2000));
        var between = await session.PollAsync();
        Assert.All(between.Items, i => Assert.Equal(ValueStatus.NotCollected, i.Status));

        // ... and only then the first detail of the new generation arrives.
        SetNowMs(13_000);
        Answer(Reading(capturedUs: 12_500_000), generation: 2, sequence: 3);
        var after = await session.PollAsync();

        Assert.Equal(GpuDetailFields.Keys.Count, after.CutKeys.Count);
        Assert.All(GpuDetailFields.Keys, k => Assert.Contains(k, after.CutKeys));
    }

    [Fact]
    public async Task ATimeoutGapInTheSameHostGenerationCutsNothing()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000), generation: 1, sequence: 4);
        using var session = NewSession();
        await session.PollAsync();

        SetNowMs(11_000);
        _client.Detail = _ => new GpuDetailView(null, ValueStatus.NotCollected, "waiting", new SourceOrigin(new FrameId(1, 5), 10_500_000, 2000));
        await session.PollAsync();
        SetNowMs(13_000);
        Answer(Reading(capturedUs: 12_500_000), generation: 1, sequence: 7);
        var after = await session.PollAsync();

        Assert.Empty(after.CutKeys);
    }

    [Fact]
    public async Task ATimeoutOfTheClientIsPassedOnWithItsReason()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        _client.Detail = _ => new GpuDetailView(null, ValueStatus.Timeout, "the GPU detail has not been updated for 6 s", null);
        using var session = NewSession();

        var sample = await session.PollAsync();

        Assert.All(sample.Items, i =>
        {
            Assert.Equal(ValueStatus.Timeout, i.Status);
            Assert.Contains("has not been updated", i.Detail);
        });
        Assert.Null(sample.CapturedAt);
    }

    [Fact]
    public async Task AnUnsupportedAnswerKeepsItsReasonAfterTheDeadlineInsteadOfBecomingATimeout()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        _client.Detail = _ => new GpuDetailView(null, ValueStatus.Unsupported, "detail-disabled-after-host-restart: test", null);
        using var session = NewSession();

        var early = await session.PollAsync();
        SetNowMs(10_000 + GpuDetailSession.DeadlineBudgetMs + 1);
        var late = await session.PollAsync();

        Assert.All(early.Items, i => Assert.Equal(ValueStatus.Unsupported, i.Status));
        Assert.All(late.Items, i =>
        {
            Assert.Equal(ValueStatus.Unsupported, i.Status);
            Assert.Contains("detail-disabled-after-host-restart", i.Detail);
        });
    }

    [Fact]
    public async Task NoReadingBeforeTheDeadlineIsWaitingAndAfterItATimeout()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        _client.Detail = _ => new GpuDetailView(null, ValueStatus.NotCollected, "waiting for the first GPU detail", null);
        using var session = NewSession();

        var early = await session.PollAsync();
        SetNowMs(10_000 + GpuDetailSession.DeadlineBudgetMs + 1);
        var late = await session.PollAsync();

        Assert.All(early.Items, i => Assert.Equal(ValueStatus.NotCollected, i.Status));
        Assert.All(late.Items, i => Assert.Equal(ValueStatus.Timeout, i.Status));
        Assert.Contains("in time", late.Items[0].Detail);
    }

    [Fact]
    public async Task AReadingCapturedAfterTheDeadlineIsShownWithItsOwnTimeAndMarkedDelayed()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000));
        using var session = NewSession();
        await session.PollAsync(); // the next reading is due 6 s after this one was CAPTURED (9 s), so at 15 s

        SetNowMs(30_000);
        Answer(Reading(capturedUs: 25_000_000)); // captured at 25 s, long after the 15 s deadline
        var late = await session.PollAsync();

        Assert.True(late.Delayed);
        Assert.Equal(25_000_000, late.CapturedMonotonicUs);
        Assert.Equal(Wall - TimeSpan.FromSeconds(5), late.CapturedAt);
        Assert.Equal(ValueStatus.Ok, late.Items.First(i => i.Key == "temperatureC").Status);
    }

    [Fact]
    public async Task TheDeadlineRunsFromTheCaptureOfTheLastReadingNotFromTheUiPoll()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000), sequence: 1);
        using var session = NewSession();
        await session.PollAsync(); // polled at 10 s, captured at 9 s: the next one is due at 15 s

        SetNowMs(16_500);
        Answer(Reading(capturedUs: 15_500_000), sequence: 2); // captured 0.5 s late; a deadline counted from the poll (16 s) would let it pass
        var late = await session.PollAsync();

        Assert.True(late.Delayed);
    }

    [Fact]
    public async Task AReadingCapturedInTimeAfterALatePollIsNotDelayed()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000), sequence: 1);
        using var session = NewSession();
        await session.PollAsync();

        SetNowMs(20_000); // the UI polled late, but the host captured on time
        Answer(Reading(capturedUs: 14_000_000), sequence: 2);
        var sample = await session.PollAsync();

        Assert.False(sample.Delayed);
        Assert.Equal(Wall - TimeSpan.FromSeconds(6), sample.CapturedAt);
    }

    [Fact]
    public async Task TheSameReadingPolledAgainAfterItsDeadlineIsATimeoutNotTheOldSample()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000));
        using var session = NewSession();
        var first = await session.PollAsync();

        SetNowMs(14_999);
        var inTime = await session.PollAsync();
        SetNowMs(15_001);
        var late = await session.PollAsync();
        var stillLate = await session.PollAsync();

        Assert.Same(first, inTime);
        Assert.All(late.Items, i => Assert.Equal(ValueStatus.Timeout, i.Status));
        Assert.Null(late.CapturedAt);
        Assert.All(stillLate.Items, i => Assert.Equal(ValueStatus.Timeout, i.Status));
    }

    [Fact]
    public async Task AReadingInTimeIsNotMarkedDelayed()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000));
        using var session = NewSession();

        Assert.False((await session.PollAsync()).Delayed);
    }

    [Fact]
    public async Task DisposeEndsTheSubscriptionOnceAndAPollAfterItNeverSubscribesAgain()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        Answer(Reading(capturedUs: 9_000_000));
        var session = NewSession();
        await session.PollAsync();

        session.Dispose();
        session.Dispose();
        var after = await session.PollAsync();

        Assert.Null(session.SubscribedId);
        Assert.Equal(new string?[] { Luid, null }, _client.Calls.ToArray());
        Assert.All(after.Items, i => Assert.Equal(ValueStatus.Gone, i.Status));
    }

    [Fact]
    public async Task DisposeWhileAFirstPollIsStillReadingLeavesNoSubscription()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        var gate = new TaskCompletionSource();
        _client.BeforeFramedRead = () => gate.Task;
        var session = NewSession();

        var poll = session.PollAsync();
        session.Dispose();
        gate.SetResult();
        var sample = await poll;

        Assert.Null(session.SubscribedId);
        Assert.DoesNotContain(Luid, _client.Calls);
        Assert.All(sample.Items, i => Assert.Equal(ValueStatus.Gone, i.Status));
    }

    [Fact]
    public async Task ACancelledPollWithNothingToShowSaysItWasCancelled()
    {
        _client.Gpus = SensorFixtures.Readings(SensorFixtures.Reading(Luid));
        _client.Detail = _ => new GpuDetailView(null, ValueStatus.NotCollected, "waiting", null);
        using var session = NewSession();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var sample = await session.PollAsync(cts.Token);

        Assert.All(sample.Items, i => Assert.Equal(ValueStatus.NotCollected, i.Status));
    }

    [Fact]
    public void FindIdIsNullForTwoReadingsWithTheSameLuid()
    {
        var readings = new[] { SensorFixtures.Reading(Luid), SensorFixtures.Reading(Luid) };

        Assert.Null(GpuSensorMerge.FindId(Luid, null, readings));
    }

    [Fact]
    public void FindIdMatchesOneReadingByLuidIgnoringCaseAndByBusPosition()
    {
        var byLuid = new[] { SensorFixtures.Reading(Luid.ToUpperInvariant()), SensorFixtures.Reading(LuidB) };
        var byBus = new[] { SensorFixtures.Reading("nvml:0", extras: SensorFixtures.Extras(pciBusId: "0000:01:00")), SensorFixtures.Reading("nvml:1", extras: SensorFixtures.Extras(pciBusId: "0000:02:00")) };

        Assert.Equal(Luid.ToUpperInvariant(), GpuSensorMerge.FindId(Luid, null, byLuid));
        Assert.Equal("nvml:1", GpuSensorMerge.FindId(null, "bus 2, device 0, function 0", byBus));
        Assert.Null(GpuSensorMerge.FindId(null, "bus 9, device 0, function 0", byBus));
        Assert.Null(GpuSensorMerge.FindId(null, null, byBus));
    }

    [Fact]
    public void FindIdMatchesTheFunctionToo()
    {
        var two = new[]
        {
            SensorFixtures.Reading("nvml:0", extras: SensorFixtures.Extras(pciBusId: "0000:01:00.0")),
            SensorFixtures.Reading("nvml:1", extras: SensorFixtures.Extras(pciBusId: "0000:01:00.1")),
        };

        Assert.Equal("nvml:0", GpuSensorMerge.FindId(null, "bus 1, device 0, function 0", two));
        Assert.Equal("nvml:1", GpuSensorMerge.FindId(null, "bus 1, device 0, function 1", two));
        Assert.Null(GpuSensorMerge.FindId(null, "bus 1, device 0, function 2", two));
    }

    [Fact]
    public void FindIdDoesNotTakeAReadingInAnotherPciDomain()
    {
        var other = new[] { SensorFixtures.Reading("nvml:0", extras: SensorFixtures.Extras(pciBusId: "0001:01:00.0")) };

        // The adapter list knows no domain, so a card in domain 1 cannot be told to be the one at "bus 1, device 0".
        Assert.Null(GpuSensorMerge.FindId(null, "bus 1, device 0, function 0", other));
    }

    [Fact]
    public void FindIdWithTwoReadingsThatDifferOnlyInDomainStillNeedsExactlyOneMatch()
    {
        var two = new[]
        {
            SensorFixtures.Reading("nvml:0", extras: SensorFixtures.Extras(pciBusId: "0000:01:00.0")),
            SensorFixtures.Reading("nvml:1", extras: SensorFixtures.Extras(pciBusId: "0001:01:00.0")),
        };

        Assert.Equal("nvml:0", GpuSensorMerge.FindId(null, "bus 1, device 0, function 0", two));
    }

    private sealed class ScriptedDetailClient : IFramedSensorClient
    {
        public Value<IReadOnlyList<GpuSensorReading>> Gpus { get; set; } = Value.Unsupported<IReadOnlyList<GpuSensorReading>>("test", "none");

        public Func<string, GpuDetailView> Detail { get; set; } = _ => new GpuDetailView(null, ValueStatus.NotCollected, "waiting", null);

        public Func<Task>? BeforeFramedRead { get; set; }

        public List<string?> Calls { get; } = [];

        public int RequestedPeriodMs => 2000;

        public bool IsHostRestarting => false;

        public Task<Value<IReadOnlyList<GpuSensorReading>>> ReadGpuAsync(CancellationToken ct = default) => Task.FromResult(Gpus);

        public async Task<GpuSensorView> ReadGpuFramedAsync(CancellationToken ct = default)
        {
            if (BeforeFramedRead is { } before)
            {
                await before();
            }

            return new GpuSensorView(Gpus, new SourceOrigin(new FrameId(1, 1), 1_000_000, 2000));
        }

        public void SetGpuDetail(string? gpuId) => Calls.Add(gpuId);

        public Task<GpuDetailView> ReadGpuDetailAsync(string gpuId, CancellationToken ct = default) => Task.FromResult(Detail(gpuId));

        public void Dispose()
        {
        }
    }
}
