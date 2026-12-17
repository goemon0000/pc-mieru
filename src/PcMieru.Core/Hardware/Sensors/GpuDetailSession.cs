using PcMieru.Core.Collection;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Core.Hardware.Sensors;

/// <summary>
/// The deadline rule of a GPU detail read: the SAME decision as the CPU live reads (<see cref="CpuLiveDeadline.Decide"/>), with the capture time
/// of the reading in milliseconds as the event. A missing event is adjudicated only once the deadline has passed, and a reading that was
/// captured after its deadline is a Timeout and not a value of the moment.
/// </summary>
internal static class GpuDetailDeadline
{
    public static ValueStatus? Decide(long? deadlineMs, GpuDetailReading? reading, ValueStatus result, bool cancelled) =>
        CpuLiveDeadline.Decide(deadlineMs, reading is null ? null : reading.CapturedMonotonicUs / 1000, result, cancelled);
}

/// <summary>
/// One answer of a <see cref="GpuDetailSession"/>: the fields of the detail view in their fixed order, when they were taken, and which of
/// them changed their source since the sample before (a history that draws a series cuts it there).
/// </summary>
/// <param name="Items">All fields in <see cref="GpuDetailFields.Keys"/> order. A field that is not available keeps its place with its status and reason.</param>
/// <param name="CapturedMonotonicUs">When the readings were taken (system-wide monotonic clock), or null when there is no reading.</param>
/// <param name="CapturedAt">The same moment as a local clock time, worked out from the age of the reading, or null when there is no reading.</param>
/// <param name="Provider">"nvml", "adlx" or null when there is no reading.</param>
/// <param name="CutKeys">Keys whose source differs from the previous sample's, or every key when SensorHost was restarted in between.</param>
/// <param name="Delayed">True when the reading was captured after its deadline: it is shown with its own time, not as a value of this moment.</param>
internal sealed record GpuDetailSample(
    IReadOnlyList<GpuDetailItem> Items,
    long? CapturedMonotonicUs,
    DateTimeOffset? CapturedAt,
    string? Provider,
    IReadOnlySet<string> CutKeys,
    bool Delayed);

/// <summary>
/// The subscription of ONE open GPU detail view (SPEC-1208 3.3): it finds the vendor reading of the GPU the view shows (by adapter LUID, then
/// PCI position, and only when exactly one reading matches), subscribes SensorHost to that GPU, and turns each answer into a
/// <see cref="GpuDetailSample"/>. Disposing it ends the subscription, so SensorHost reads no detail while no view needs it. It is polled by
/// its owner about every two seconds; a poll never waits on a native call (the client's contract). Not thread-safe: one owner, one poll at a time.
/// </summary>
internal sealed class GpuDetailSession : IDisposable
{
    /// <summary>How long a reading may take before it counts as Timeout: one detail period plus the frame period and a margin.</summary>
    public const long DeadlineBudgetMs = 6_000;

    private readonly IFramedSensorClient _client;
    private readonly string? _luid;
    private readonly string? _pciLocation;
    private readonly Func<long> _monotonicUs;
    private readonly Func<DateTimeOffset> _now;
    private string? _subscribed;
    private GpuDetailReading? _previous;
    private GpuDetailSample? _last;
    private long? _deadlineMs;
    private bool _disposed;
    private readonly object _gate = new();

    public GpuDetailSession(IFramedSensorClient client, string? luid, string? pciLocation, Func<long>? monotonicUs = null, Func<DateTimeOffset>? now = null)
    {
        _client = client;
        _luid = luid;
        _pciLocation = pciLocation;
        _monotonicUs = monotonicUs ?? MonotonicClock.NowMicroseconds;
        _now = now ?? (static () => DateTimeOffset.Now);
    }

    /// <summary>The id of the GPU SensorHost is subscribed to for this view, or null (not yet found, or not found at all).</summary>
    public string? SubscribedId => _subscribed;

    public async Task<GpuDetailSample> PollAsync(CancellationToken ct = default)
    {
        if (_disposed)
        {
            return Missing(ValueStatus.Gone, "sensorhost", "the GPU detail view was closed");
        }

        var view = await _client.ReadGpuFramedAsync(ct).ConfigureAwait(false);
        if (view.Gpus.Status != ValueStatus.Ok || view.Gpus.Data is null)
        {
            return Missing(view.Gpus.Status == ValueStatus.Ok ? ValueStatus.Unsupported : view.Gpus.Status, view.Gpus.Source, view.Gpus.Detail ?? "SensorHost gave no GPU reading");
        }

        var id = GpuSensorMerge.FindId(_luid, _pciLocation, view.Gpus.Data);
        if (id is null)
        {
            // Two identical cards, an iGPU and a dGPU of one name, an eGPU, or a GPU the vendor library does not list: no vendor value is
            // better than another card's value.
            lock (_gate)
            {
                Unsubscribe();
            }

            return Missing(
                ValueStatus.Unsupported,
                "sensorhost",
                "this GPU cannot be tied to exactly one vendor library reading, so no vendor values are shown");
        }

        if (!string.Equals(id, _subscribed, StringComparison.Ordinal))
        {
            lock (_gate)
            {
                // Dispose may have run while the read above was on its way: a subscription made now would never be ended.
                if (_disposed)
                {
                    return Missing(ValueStatus.Gone, "sensorhost", "the GPU detail view was closed");
                }

                _subscribed = id;
                _previous = null;
                _last = null;
                _lastGeneration = null;
                _deadlineMs = _monotonicUs() / 1000 + DeadlineBudgetMs;
                _client.SetGpuDetail(id);
            }
        }

        var answer = await _client.ReadGpuDetailAsync(id, ct).ConfigureAwait(false);
        var nowMs = _monotonicUs() / 1000;
        if (answer.Reading is { } reading && answer.Status == ValueStatus.Ok)
        {
            if (_previous is { } before && before.CapturedMonotonicUs == reading.CapturedMonotonicUs && _last is not null)
            {
                // The same reading as the last poll: no new stamp. It still has to be on time: the deadline runs from its CAPTURE, so a reading
                // that nothing has followed within the budget is not shown again as if it were current.
                if (!ct.IsCancellationRequested && _deadlineMs is long overdue && nowMs > overdue)
                {
                    return Missing(ValueStatus.Timeout, "sensorhost", "no new GPU detail arrived in time");
                }

                return _last;
            }

            var decided = GpuDetailDeadline.Decide(_deadlineMs, reading, ValueStatus.Ok, ct.IsCancellationRequested);
            // The generation of the last reading is kept across polls that had no detail (a restart shows up first as exactly such a poll),
            // so a reading from another host generation cuts every series however many polls fell in between.
            var generation = answer.Origin?.Frame?.Generation;
            var restarted = _lastGeneration is long g && generation is long current && g != current;
            _lastGeneration = generation ?? _lastGeneration;
            var cut = restarted
                ? new HashSet<string>(GpuDetailFields.Keys, StringComparer.Ordinal)
                : new HashSet<string>(GpuDetailMapper.ChangedSources(_previous, reading), StringComparer.Ordinal);
            var ageMs = Math.Max(0, nowMs - reading.CapturedMonotonicUs / 1000);
            var sample = new GpuDetailSample(
                GpuDetailFields.Items(reading),
                reading.CapturedMonotonicUs,
                _now() - TimeSpan.FromMilliseconds(ageMs),
                reading.Provider,
                cut,
                decided == ValueStatus.Timeout);
            _previous = reading;
            _last = sample;
            // The wait for the NEXT reading runs from the moment this one was captured (SPEC 3.1: capture time + period + margin), not from
            // this poll: a UI that polls late must not give the host more time.
            _deadlineMs = reading.CapturedMonotonicUs / 1000 + DeadlineBudgetMs;
            return sample;
        }

        // No reading yet (or any more). After the deadline the answer is a Timeout; before it, what the client said (usually "waiting").
        // Decide adjudicates a missing event as soon as it is given a deadline, so the deadline is handed over only once it has passed.
        // An Unsupported answer is a standing state (e.g. the detail was switched off after a host restart), not a reading that is late: it keeps its
        // own reason instead of turning into "no GPU detail arrived in time" once the deadline of the subscription has passed.
        long? passed = _deadlineMs is long due && nowMs > due && answer.Status != ValueStatus.Unsupported ? due : null;
        var status = GpuDetailDeadline.Decide(passed, null, answer.Status == ValueStatus.Ok ? ValueStatus.NotCollected : answer.Status, ct.IsCancellationRequested);
        if (status is null)
        {
            return _last ?? Missing(ValueStatus.NotCollected, "sensorhost", "the read was cancelled");
        }

        var reason = status == ValueStatus.Timeout && answer.Status != ValueStatus.Timeout
            ? "no GPU detail arrived in time"
            : answer.Reason;
        _previous = null;
        _last = null; // the generation is NOT forgotten here: the next reading is compared with the last one that was shown
        return Missing(status.Value, "sensorhost", string.IsNullOrEmpty(reason) ? "waiting for the first GPU detail" : reason);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            _disposed = true;
            Unsubscribe();
        }
    }

    private long? _lastGeneration;

    private void Unsubscribe()
    {
        if (_subscribed is not null)
        {
            _subscribed = null;
            _previous = null;
            _last = null;
            _deadlineMs = null;
            _lastGeneration = null;
            _client.SetGpuDetail(null);
        }
    }

    private static GpuDetailSample Missing(ValueStatus status, string source, string detail) =>
        new(GpuDetailFields.Missing(status, source, detail), null, null, null, new HashSet<string>(StringComparer.Ordinal), false);
}
