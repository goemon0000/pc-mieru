using PcMieru.Core.Collection;
using ThermalPoint = (PcMieru.Core.Collection.CpuLiveValue State, System.Collections.Generic.IReadOnlyList<PcMieru.Core.Collection.CpuLiveValue> Zones);

namespace PcMieru.Gui;

internal sealed partial class CpuLivePanel
{
    internal static int ActiveSamplingTimers => Volatile.Read(ref SamplingRun.TimerCount);

    // The UI owns the timer and the displayed values. Native calls run on workers.
    private sealed class SamplingRun(
        CpuLivePanel panel, Func<ICpuLiveSession> open, Func<CancellationToken, ThermalPoint>? readThermal)
    {
        // Each slot retains its original deadline until the worker releases it, including after navigation.
        private static long _pdhDeadline;
        private static long _thermalDeadline;
        private static readonly int PeriodMs = (int)CpuLiveSession.Period.TotalMilliseconds;
        private const int RetryMs = 100;
        internal static int TimerCount;
        private readonly WeakReference<CpuLivePanel> _panel = new(panel);
        private readonly CancellationTokenSource _stop = new();
        private readonly System.Windows.Forms.Timer _timer = new();

        private ICpuLiveSession? _session;
        private Task<CpuLiveSample>? _pdhRead;
        private bool _ownsPdh;
        private bool _readingThermal;
        private long _nextPdh;
        private long _nextThermal;
        private bool _thermalUnavailable;
        private IReadOnlyList<CpuLiveValue> _previousZones = [];

        public void Start()
        {
            _timer.Tick += Tick;
            Interlocked.Increment(ref TimerCount);
            Tick(null, EventArgs.Empty);
        }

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

            var now = Environment.TickCount64;
            var deadline = now + PeriodMs;
            if (_pdhRead is null && now >= _nextPdh)
            {
                if (_ownsPdh || Interlocked.CompareExchange(ref _pdhDeadline, deadline, 0) == 0)
                {
                    _ownsPdh = true;
                    Volatile.Write(ref _pdhDeadline, deadline);
                    _nextPdh = deadline;
                    _ = CollectPdh(deadline, _stop.Token);
                }
                else
                {
                    _nextPdh = now + RetryMs;
                }
            }

            if (readThermal is not null && !_thermalUnavailable && !_readingThermal && now >= _nextThermal)
            {
                if (Interlocked.CompareExchange(ref _thermalDeadline, deadline, 0) == 0)
                {
                    _nextThermal = deadline;
                    _ = CollectThermal(readThermal, deadline, _stop.Token);
                }
                else
                {
                    _nextThermal = now + RetryMs;
                }
            }

            Schedule(current);
        }

        private void Schedule(CpuLivePanel current)
        {
            var now = Environment.TickCount64;
            var utc = DateTimeOffset.UtcNow;
            var next = long.MaxValue;

            void Watch(long deadline, Action expire)
            {
                if (deadline == 0)
                {
                    return;
                }

                if (now >= deadline)
                {
                    expire();
                }
                else
                {
                    next = Math.Min(next, deadline);
                }
            }

            if (_pdhRead is not null || !_ownsPdh)
            {
                Watch(Volatile.Read(ref _pdhDeadline), current.SetPdhTimeout);
            }

            if (current._latest is { } last)
            {
                Watch(now + RemainingMs(last.ClockState.CollectedUtc, utc), current.SetPdhTimeout);
            }

            if (_pdhRead is null)
            {
                next = Math.Min(next, _nextPdh);
            }

            // If a result is late, keep waiting on the same worker without showing its old values.
            if (readThermal is not null && !_thermalUnavailable)
            {
                Watch(Volatile.Read(ref _thermalDeadline), SetThermalTimeout);
                if (!_readingThermal)
                {
                    next = Math.Min(next, _nextThermal);
                }
            }

            if (current._thermal is { } thermal && thermal.State.Measurement.IsOk)
            {
                Watch(now + RemainingMs(thermal.State.CollectedUtc, utc), SetThermalTimeout);
            }

            _timer.Stop();
            if (next != long.MaxValue)
            {
                _timer.Interval = (int)Math.Clamp(next - Environment.TickCount64, 1, PeriodMs);
                _timer.Start();
            }
        }

        private static long RemainingMs(DateTimeOffset collected, DateTimeOffset now) =>
            (long)Math.Ceiling((collected.Add(CpuLiveSession.Period) - now).TotalMilliseconds);

        private void SetThermalTimeout()
        {
            if (CurrentPanel() is { } current && current._thermal?.State.Measurement.Status != ValueStatus.Timeout)
            {
                current.SetThermalPoint((new("acpi:zones", DateTimeOffset.UtcNow, 0,
                    Value.Missing<double>(ValueStatus.Timeout, CpuThermalZones.Source)), []));
            }
        }

        private async Task CollectPdh(long deadline, CancellationToken token)
        {
            var read = Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return (_session ??= open()).Sample(token);
            }, token);
            _pdhRead = read;
            try
            {
                var point = await read.WaitAsync(token);
                if (CurrentPanel() is { } current)
                {
                    if (Environment.TickCount64 >= deadline || RemainingMs(point.ClockState.CollectedUtc, DateTimeOffset.UtcNow) <= 0)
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
                if (CurrentPanel() is { } current)
                {
                    current.SetPdhPoint(null, Environment.TickCount64 >= deadline ? ValueStatus.Timeout : ValueStatus.Error);
                }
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
                    Volatile.Write(ref _pdhDeadline, 0);
                }
            }
        }

        private async Task CollectThermal(Func<CancellationToken, ThermalPoint> read, long deadline, CancellationToken token)
        {
            _readingThermal = true;
            try
            {
                // The detached worker captures only the reader and token. It keeps the
                // process-wide slot even if the current panel stops waiting for it.
                var point = await Task.Run(() => ReadThermal(read, token)).WaitAsync(token);
                _thermalUnavailable = point.State.Measurement.Detail == "zoneClassMissing";
                if (_thermalUnavailable || (Environment.TickCount64 < deadline
                    && RemainingMs(point.State.CollectedUtc, DateTimeOffset.UtcNow) > 0))
                {
                    AcceptThermal(point);
                }
                else
                {
                    SetThermalTimeout();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (Environment.TickCount64 >= deadline)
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

        private static ThermalPoint ReadThermal(Func<CancellationToken, ThermalPoint> read, CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                return read(token);
            }
            finally
            {
                Volatile.Write(ref _thermalDeadline, 0);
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
