using PcMieru.Core.Collection;
using ThermalPoint = (PcMieru.Core.Collection.CpuLiveValue State, System.Collections.Generic.IReadOnlyList<PcMieru.Core.Collection.CpuLiveValue> Zones);

namespace PcMieru.Gui;

internal sealed partial class CpuLivePanel
{
    internal static int ActiveSamplingTimers => Volatile.Read(ref SamplingRun.TimerCount);
    internal static bool SamplingWorkersIdle => SamplingRun.WorkersIdle;

    // The UI owns the timer and the displayed values. Native calls run on workers.
    private sealed class SamplingRun(
        CpuLivePanel panel, Func<ICpuLiveSession> open, Func<CancellationToken, CpuLiveRead, ThermalPoint>? readThermal,
        IDisposable? thermalConnection = null)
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
        private long _armedDue;
        private IReadOnlyList<CpuLiveValue> _previousZones = [];
        // Created once per run: the deadline checks run every tick and must not allocate a delegate each time.
        private Action? _expirePdh;
        private Action? _expireThermal;

        private Action ExpirePdh => _expirePdh ??= ExpirePdhCore;
        private Action ExpireThermal => _expireThermal ??= SetThermalTimeout;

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
            _pdh.StopWaiting();
            _thermal.StopWaiting();
            var read = _pdhRead;
            _pdhRead = null;
            _ = CancelAsync(_stop);

            if (thermalConnection is not null)
            {
                // Closing the connection releases COM objects: not on the UI thread, and not waiting for a read.
                _ = Task.Run(thermalConnection.Dispose);
            }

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
            if (sender is not null)
            {
                // A running WinForms timer repeats by itself: its next fire is one Interval after this one.
                _armedDue = now + _timer.Interval;
            }

            if (_pdhRead is null && _pdh.TryStart(ref _pdhSlot, now, ExpirePdh, _ownsPdh))
            {
                _ownsPdh = true;
                _ = CollectPdh(_stop.Token);
            }

            if (readThermal is not null && !_thermalUnavailable && !_readingThermal
                && _thermal.TryStart(ref _thermalSlot, now, ExpireThermal))
            {
                _ = CollectThermal(readThermal, _stop.Token);
            }

            Schedule(current);
        }

        private void Schedule(CpuLivePanel current)
        {
            var now = _now();
            var next = _pdh.Check(now, _pdhRead is not null, ExpirePdh);
            if (readThermal is not null && !_thermalUnavailable)
            {
                next = Math.Min(next, _thermal.Check(now, _readingThermal, ExpireThermal));
            }

            // The timer keeps running between ticks: Stop() would destroy its message window each time.
            var plan = CpuLiveTimerPlan.Decide(next, _now(), PeriodMs, current._manualSampling, _timer.Enabled, _armedDue);
            switch (plan.Step)
            {
                case CpuLiveTimerStep.Stop:
                    if (_timer.Enabled)
                    {
                        _timer.Stop();
                    }

                    break;
                case CpuLiveTimerStep.Arm:
                    _timer.Interval = plan.IntervalMs;
                    _armedDue = plan.DueMs;
                    if (!_timer.Enabled)
                    {
                        _timer.Start();
                    }

                    break;
            }
        }

        private sealed class SourceWait(Func<long> clock)
        {
            private CpuLiveRead? _read;
            private long _next;
            private CpuLiveRead? _blockingRead;
            private CpuLiveRead.SlotWait? _wait;

            public CpuLiveRead Read => _read!;

            public bool TryStart(ref CpuLiveRead? slot, long now, Action expire, bool ownsSlot = false)
            {
                // A released slot can be reused at this tick even if the retry timer is still pending.
                if (now < _next && (_blockingRead is null || ReferenceEquals(Volatile.Read(ref slot), _blockingRead)))
                {
                    return false;
                }

                if (!ownsSlot && !Reserve(ref slot, now, expire))
                {
                    _next = now + RetryMs;
                    return false;
                }

                _wait?.Check(now, _next, expire);
                StopWaiting();
                _next = now + PeriodMs;
                Read.Reset();
                return true;
            }

            private bool Reserve(ref CpuLiveRead? slot, long now, Action expire)
            {
                var occupied = Volatile.Read(ref slot);
                if (occupied is null)
                {
                    var read = new CpuLiveRead(clock);
                    occupied = Interlocked.CompareExchange(ref slot, read, null);
                    if (occupied is null)
                    {
                        _read = read;
                        return true;
                    }
                }

                if (!ReferenceEquals(_blockingRead, occupied))
                {
                    _wait?.Check(now, _next, expire);
                    StopWaiting();
                    _blockingRead = occupied;
                    _wait = occupied.WaitForSlot(now);
                }

                return false;
            }

            public long Check(long now, bool running, Action expire) => running
                ? Read.Check(now, now + RetryMs, expire)
                : _wait?.Check(now, _next, expire) ?? _next;

            public void StopWaiting()
            {
                _wait?.Dispose();
                _wait = null;
                _blockingRead = null;
            }
        }

        private void ExpirePdhCore()
        {
            if (CurrentPanel() is { } current)
            {
                current.SetPdhTimeout();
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
                Publish(point, ValueStatus.NotCollected);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Publish(null, ValueStatus.Error);
            }
            finally
            {
                _pdhRead = null;
                if (CurrentPanel() is { } current)
                {
                    Schedule(current);
                }
            }

            void Publish(CpuLiveSample? point, ValueStatus result)
            {
                if (CurrentPanel() is not { } current || calls.Result(result, token.IsCancellationRequested) is not { } status)
                {
                    return;
                }

                if (status == ValueStatus.Timeout)
                {
                    current.SetPdhTimeout();
                }
                else
                {
                    current.SetPdhPoint(point, status);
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
                    _pdh.Read.ReleaseSlot(ref _pdhSlot);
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
                Publish(point);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Publish((new("acpi:zones", DateTimeOffset.UtcNow, 0,
                    Value.Failed<double>(CpuThermalZones.Source)), []));
            }
            finally
            {
                _readingThermal = false;
                if (CurrentPanel() is { } current)
                {
                    Schedule(current);
                }
            }

            void Publish(ThermalPoint point)
            {
                var result = point.State.Measurement.Status;
                if (calls.Result(result, token.IsCancellationRequested) is not { } status)
                {
                    return;
                }

                if (status != result)
                {
                    SetThermalTimeout();
                }
                else
                {
                    _thermalUnavailable = point.State.Measurement.Detail == "zoneClassMissing";
                    AcceptThermal(point);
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
                calls.ReleaseSlot(ref _thermalSlot);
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
