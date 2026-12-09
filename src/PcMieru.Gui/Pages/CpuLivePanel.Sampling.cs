using PcMieru.Core.Collection;
using ThermalPoint = (PcMieru.Core.Collection.CpuLiveValue State, System.Collections.Generic.IReadOnlyList<PcMieru.Core.Collection.CpuLiveValue> Zones);

namespace PcMieru.Gui;

internal sealed partial class CpuLivePanel
{
    internal static int ActiveSamplingTimers => Volatile.Read(ref SamplingRun.TimerCount);
    internal static bool SamplingWorkersIdle => SamplingRun.WorkersIdle;

    // The UI owns the timer and the displayed values. Native calls run on workers.
    private sealed class SamplingRun(
        CpuLivePanel panel, Func<ICpuLiveSession> open, Func<CancellationToken, CpuLiveRead, ThermalPoint>? readThermal)
    {
        private static readonly int PeriodMs = (int)CpuLiveSession.Period.TotalMilliseconds;
        private const int RetryMs = 100;
        private static CpuLiveRead? _pdhSlot;
        private static CpuLiveRead? _thermalSlot;
        internal static int TimerCount;
        internal static bool WorkersIdle => Volatile.Read(ref _pdhSlot) is null && Volatile.Read(ref _thermalSlot) is null;
        private readonly WeakReference<CpuLivePanel> _panel = new(panel);
        private readonly Func<long> _now = panel._now;
        private readonly CancellationTokenSource _stop = new();
        private readonly System.Windows.Forms.Timer _timer = new();
        private readonly SourceWait _pdh = new(panel._now);
        private readonly SourceWait _thermal = new(panel._now);

        private ICpuLiveSession? _session;
        private Task<CpuLiveSample>? _pdhRead;
        private bool _ownsPdh;
        private bool _readingThermal;
        private bool _thermalUnavailable;
        private IReadOnlyList<CpuLiveValue> _previousZones = [];

        public void Start()
        {
            _timer.Tick += Tick;
            Interlocked.Increment(ref TimerCount);
            Refresh();
        }

        internal void Refresh() => Tick(null, EventArgs.Empty);

        public void Stop()
        {
            _timer.Stop();
            _timer.Tick -= Tick;
            _timer.Dispose();
            Interlocked.Decrement(ref TimerCount);
            _previousZones = [];
            var read = _pdhRead;
            _pdhRead = null;
            _ = CancelAsync(_stop);

            if (_ownsPdh)
            {
                _ = Task.Run(() => ClosePdh(read));
            }
        }

        private static async Task CancelAsync(CancellationTokenSource stop)
        {
            using (stop)
            {
                await stop.CancelAsync().ConfigureAwait(false);
            }
        }

        private void Tick(object? sender, EventArgs e)
        {
            if (CurrentPanel() is not { } current)
            {
                return;
            }

            var now = _now();
            if (_pdhRead is null && _pdh.TryStart(ref _pdhSlot, now, current.SetPdhTimeout, _ownsPdh))
            {
                _ownsPdh = true;
                _ = CollectPdh(_stop.Token);
            }

            if (readThermal is not null && !_thermalUnavailable && !_readingThermal
                && _thermal.TryStart(ref _thermalSlot, now, SetThermalTimeout))
            {
                _ = CollectThermal(readThermal, _stop.Token);
            }

            Schedule(current);
        }

        private void Schedule(CpuLivePanel current)
        {
            var now = _now();
            var next = _pdh.Check(now, _pdhRead is not null, Volatile.Read(ref _pdhSlot), current.SetPdhTimeout);
            if (readThermal is not null && !_thermalUnavailable)
            {
                next = Math.Min(next, _thermal.Check(now, _readingThermal, Volatile.Read(ref _thermalSlot), SetThermalTimeout));
            }

            _timer.Stop();
            if (!current._manualSampling && next != long.MaxValue)
            {
                _timer.Interval = (int)Math.Clamp(next - _now(), 1, PeriodMs);
                _timer.Start();
            }
        }

        // Waiting for the slot and waiting for a native call have independent lifetimes.
        // In particular a worker keeps its slot through cleanup after the last call ends.
        private sealed class SourceWait(Func<long> now)
        {
            public CpuLiveRead Read { get; } = new(now);
            private long _next;
            private long? _waitFloor;
            private long? _waitDeadline;

            public bool TryStart(ref CpuLiveRead? slot, long now, Action expire, bool ownsSlot = false)
            {
                if (now < _next)
                {
                    return false;
                }

                if (!ownsSlot && Interlocked.CompareExchange(ref slot, Read, null) is { } occupied)
                {
                    _waitFloor ??= now + PeriodMs;
                    ObserveWait(occupied);
                    _next = now + RetryMs;
                    return false;
                }

                if (_waitDeadline is long deadline && now >= deadline)
                {
                    expire();
                }

                _waitFloor = null;
                _waitDeadline = null;
                _next = now + PeriodMs;
                Read.Reset();
                return true;
            }

            public long Check(long now, bool running, CpuLiveRead? slot, Action expire)
            {
                var next = running ? now + RetryMs : _next;
                if (running && Read.Expired)
                {
                    // The call can return late between timer ticks and still have cleanup to do.
                    expire();
                    return long.MaxValue;
                }

                if (!running && slot is not null)
                {
                    ObserveWait(slot);
                }

                if ((running ? Read.ActiveDeadline : _waitDeadline) is not long deadline)
                {
                    return next;
                }

                if (now >= deadline)
                {
                    expire();
                }
                else
                {
                    next = Math.Min(next, deadline);
                }

                return next;
            }

            private void ObserveWait(CpuLiveRead occupied)
            {
                // Once observed, the deadline belongs to this generation through slot cleanup.
                if (_waitFloor is long floor && occupied.ActiveDeadline is long activeDeadline)
                {
                    _waitDeadline = Math.Max(_waitDeadline ?? floor, activeDeadline);
                }
            }
        }

        private void SetThermalTimeout()
        {
            if (CurrentPanel() is { } current && current._thermal?.State.Measurement.Status != ValueStatus.Timeout)
            {
                current.SetThermalPoint((new("acpi:zones", DateTimeOffset.UtcNow, 0,
                    Value.Missing<double>(ValueStatus.Timeout, CpuThermalZones.Source)), []));
            }
        }

        private async Task CollectPdh(CancellationToken token)
        {
            var calls = _pdh.Read;
            var read = Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                _session ??= open();
                return _session is CpuLiveSession session
                    ? session.Sample(token, calls)
                    : CpuLiveRead.Call(calls, token, () => _session.Sample(token));
            }, token);
            _pdhRead = read;
            try
            {
                var point = await read.WaitAsync(token);
                if (CurrentPanel() is { } current)
                {
                    if (calls.Expired)
                    {
                        current.SetPdhTimeout();
                    }
                    else
                    {
                        current.SetPdhPoint(point, ValueStatus.NotCollected);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                CurrentPanel()?.SetPdhPoint(null, calls.Expired ? ValueStatus.Timeout : ValueStatus.Error);
            }
            finally
            {
                _pdhRead = null;
                if (CurrentPanel() is { } current)
                {
                    Schedule(current);
                }
            }
        }

        private async Task ClosePdh(Task<CpuLiveSample>? read)
        {
            try
            {
                if (read is not null)
                {
                    await read.ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The active run already handles read failures. The query still needs closing.
            }
            finally
            {
                try
                {
                    _session?.Dispose();
                }
                finally
                {
                    _session = null;
                    Volatile.Write(ref _pdhSlot, null);
                }
            }
        }

        private async Task CollectThermal(Func<CancellationToken, CpuLiveRead, ThermalPoint> read, CancellationToken token)
        {
            _readingThermal = true;
            var calls = _thermal.Read;
            try
            {
                var point = await Task.Run(() => ReadThermal(read, calls, token)).WaitAsync(token);
                if (calls.Expired)
                {
                    SetThermalTimeout();
                }
                else
                {
                    _thermalUnavailable = point.State.Measurement.Detail == "zoneClassMissing";
                    AcceptThermal(point);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (calls.Expired)
                {
                    SetThermalTimeout();
                }
                else
                {
                    AcceptThermal((new("acpi:zones", DateTimeOffset.UtcNow, 0,
                        Value.Failed<double>(CpuThermalZones.Source)), []));
                }
            }
            finally
            {
                _readingThermal = false;
                if (CurrentPanel() is { } current)
                {
                    Schedule(current);
                }
            }
        }

        private static ThermalPoint ReadThermal(Func<CancellationToken, CpuLiveRead, ThermalPoint> read,
            CpuLiveRead calls, CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                return read(token, calls);
            }
            finally
            {
                Volatile.Write(ref _thermalSlot, null);
            }
        }

        private void AcceptThermal(ThermalPoint point)
        {
            if (CurrentPanel() is not { } current)
            {
                return;
            }

            var zones = point.Zones;
            if (point.State.Measurement.IsOk || point.State.Measurement.Detail is "zoneMissing" or "zoneUnits")
            {
                zones = CpuThermalZones.WithGoneZones(_previousZones, point.Zones, point.State.CollectedUtc);
                _previousZones = point.Zones;
            }

            current.SetThermalPoint((point.State, zones));
        }

        private CpuLivePanel? CurrentPanel() =>
            _panel.TryGetTarget(out var current) && ReferenceEquals(current._run, this) ? current : null;
    }
}
