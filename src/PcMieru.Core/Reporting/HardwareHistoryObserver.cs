namespace PcMieru.Core.Reporting;

/// <summary>
/// The history of live values of one process (SPEC-1208 §5.2, §7 row 8): a bounded <see cref="HardwareHistoryStore"/> fed by the live view
/// (<see cref="IHardwareHistoryRecorder"/>) and by its own bounded observations (<see cref="IReadOnlyHardwareHistory.ObserveAsync"/>). An
/// observation opens one subscription of the <see cref="IHardwareLiveSource"/>, reads it every <see cref="Period"/>, keeps what it read in a
/// local buffer, and records the buffer only when the configuration is the same before and after: a series is never continued across a
/// change of configuration. A read that takes longer than <see cref="ReadBudget"/> ends the observation with what was read so far; the
/// whole observation ends at the asked time plus <see cref="Grace"/> at the latest, well inside the MCP server's 45 seconds. Nothing of this
/// stays resident: the subscription is disposed at the end of every observation.
/// </summary>
public sealed class HardwareHistory : IReadOnlyHardwareHistory, IHardwareHistoryRecorder
{
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(2);

    /// <summary>The longest one reading may take: a detail period, a frame period and a margin (the same budget as the GPU detail session).</summary>
    public static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(6);

    /// <summary>What an observation may run over the time asked for before it stops with what it has.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(8);

    /// <summary>The longest observation the tool accepts (SPEC-1208 §5.2).</summary>
    public static readonly TimeSpan MaxObservation = TimeSpan.FromSeconds(30);

    // A topology that is not collected yet (the sensor child is starting) is asked again a few times, one period apart, before it is given up.
    private const int TopologyAttempts = 4;

    private readonly HardwareHistoryStore _store;
    private readonly IHardwareLiveSource _source;
    private readonly TimeProvider _clock;

    public HardwareHistory(IHardwareLiveSource source, TimeProvider? clock = null, HardwareHistoryStore? store = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _clock = clock ?? TimeProvider.System;
        _store = store ?? new HardwareHistoryStore(_clock);
    }

    /// <summary>The history of the product: the real CPU and GPU live readings behind <see cref="HardwareLiveSource"/>, on the system clock.</summary>
    public static HardwareHistory Open(PcMieruServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new HardwareHistory(HardwareLiveSource.For(services), TimeProvider.System);
    }

    public HardwareHistoryStore Store => _store;

    public void Record(HardwareHistoryCategory category, string deviceId, HardwareLiveSample sample)
    {
        ArgumentNullException.ThrowIfNull(deviceId);
        ArgumentNullException.ThrowIfNull(sample);
        foreach (var (metric, reading) in sample.Metrics)
        {
            if (HardwareHistoryMetrics.IsAllowed(category, metric))
            {
                _ = _store.Append(new HardwareSeriesKey(category, deviceId, metric), sample.TopologyGeneration, reading, sample.HostRestarted);
            }
        }
    }

    public async Task<HardwareHistorySeries> ReadAsync(HardwareHistoryQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var key = query.Key;
        var topology = await TopologyAsync(key.Category, retry: false, ct).ConfigureAwait(false);
        if (!topology.TryGet(out var current))
        {
            // Not knowing the configuration of the moment does not lose what was observed: the series is read as recorded.
            return _store.Read(query, null);
        }

        if (!current.DeviceIds.Contains(key.DeviceId, StringComparer.Ordinal))
        {
            return Missing(query, current.Generation);
        }

        return _store.Read(query, current.Generation);
    }

    public async Task<HardwareHistorySeries> ObserveAsync(HardwareHistoryQuery query, TimeSpan observeFor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (observeFor <= TimeSpan.Zero)
        {
            return await ReadAsync(query, ct).ConfigureAwait(false);
        }

        if (observeFor > MaxObservation)
        {
            observeFor = MaxObservation;
        }

        var key = query.Key;
        var started = _clock.GetTimestamp();
        var before = await TopologyAsync(key.Category, retry: true, ct).ConfigureAwait(false);
        if (!before.TryGet(out var topology))
        {
            return Unavailable(query, before);
        }

        if (!topology.DeviceIds.Contains(key.DeviceId, StringComparer.Ordinal))
        {
            return Missing(query, topology.Generation);
        }

        // One reading at once and then one per period: observeFor 1..2 s gives two, 30 s gives sixteen.
        var wanted = (int)(observeFor.Ticks / Period.Ticks) + 1;
        var limit = observeFor + Grace;
        var buffer = new List<HardwareLiveSample>(wanted);
        using (var subscription = _source.Open(key.Category, key.DeviceId))
        {
            for (var i = 0; i < wanted; i++)
            {
                if (i > 0)
                {
                    await Task.Delay(Period, _clock, ct).ConfigureAwait(false);
                }

                if (_clock.GetElapsedTime(started) > limit)
                {
                    break;
                }

                HardwareLiveSample sample;
                try
                {
                    sample = await subscription.ReadAsync(ct).WaitAsync(ReadBudget, _clock, ct).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // The source hung: what was read so far is still worth recording. The late answer, if it ever comes, is dropped with the subscription.
                    break;
                }

                if (!string.Equals(sample.TopologyGeneration, topology.Generation, StringComparison.Ordinal))
                {
                    return Gone(query, sample.TopologyGeneration);
                }

                buffer.Add(sample);
            }
        }

        var after = await TopologyAsync(key.Category, retry: false, ct).ConfigureAwait(false);
        if (after.TryGet(out var now) && !string.Equals(now.Generation, topology.Generation, StringComparison.Ordinal))
        {
            return Gone(query, now.Generation);
        }

        foreach (var sample in buffer)
        {
            if (sample.Metrics.TryGetValue(key.Metric, out var reading))
            {
                _ = _store.Append(key, topology.Generation, reading, sample.HostRestarted);
            }
        }

        return _store.Read(query, topology.Generation);
    }

    private async Task<Value<HardwareTopology>> TopologyAsync(HardwareHistoryCategory category, bool retry, CancellationToken ct)
    {
        var attempts = retry ? TopologyAttempts : 1;
        Value<HardwareTopology> topology = default;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                topology = await _source.GetTopologyAsync(category, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                topology = Value.Failed<HardwareTopology>("history", ex.GetType().Name);
            }

            if (topology.Status != ValueStatus.NotCollected || attempt == attempts)
            {
                break;
            }

            await Task.Delay(Period, _clock, ct).ConfigureAwait(false);
        }

        return topology;
    }

    // The device is not in the configuration of the moment: gone when this process once recorded it, otherwise never heard of.
    private HardwareHistorySeries Missing(HardwareHistoryQuery query, string generation) =>
        _store.Knows(query.Key.Category, query.Key.DeviceId)
            ? Empty(query, generation, ValueStatus.Gone, HardwareHistoryReasons.DeviceGone)
            : Empty(query, generation, ValueStatus.NotCollected, HardwareHistoryReasons.UnknownDevice);

    private HardwareHistorySeries Gone(HardwareHistoryQuery query, string generation) =>
        Empty(query, generation, ValueStatus.Gone, HardwareHistoryReasons.ConfigurationChanged);

    // The live source of this category cannot be listed: unsupported stays unsupported (sample data, no detail client); anything else is not collected.
    private HardwareHistorySeries Unavailable(HardwareHistoryQuery query, Value<HardwareTopology> topology) =>
        Empty(query, null, topology.Status == ValueStatus.Unsupported ? ValueStatus.Unsupported : ValueStatus.NotCollected, HardwareHistoryReasons.SourceUnavailable);

    private HardwareHistorySeries Empty(HardwareHistoryQuery query, string? generation, ValueStatus state, string reason)
    {
        var now = _clock.GetUtcNow();
        var window = query.Window <= TimeSpan.Zero || query.Window > HardwareHistoryStore.MaxAge ? HardwareHistoryStore.MaxAge : query.Window;
        return new HardwareHistorySeries(query.Key, generation, now - window, now, HardwareHistoryStore.PeriodMs, state, reason, [], Truncated: false, DroppedCount: 0);
    }
}
