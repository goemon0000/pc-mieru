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
        private static int _pdhInUse;
        private static int _thermalInUse;
        internal static int TimerCount;
        private readonly WeakReference<CpuLivePanel> _panel = new(panel);
        private readonly CancellationTokenSource _stop = new();
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = (int)CpuLiveSession.Period.TotalMilliseconds };

        private ICpuLiveSession? _session;
        private Task<CpuLiveSample>? _pdhRead;
        private bool _ownsPdh;
        private bool _readingThermal;
        private bool _thermalTimedOut;
        private bool _thermalUnavailable;
        private IReadOnlyList<CpuLiveValue> _previousZones = [];

        public void Start()
        {
            _timer.Tick += Tick;
            _timer.Start();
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
            if (_pdhRead is null)
            {
                if (_ownsPdh || Interlocked.CompareExchange(ref _pdhInUse, 1, 0) == 0)
                {
                    _ownsPdh = true;
                    _ = CollectPdh(_stop.Token);
                }
                else if (CurrentPanel() is { } current)
                {
                    current.SetPdhTimeout();
                }
            }

            if (readThermal is null || _thermalUnavailable)
            {
                return;
            }

            if (!_readingThermal && Interlocked.CompareExchange(ref _thermalInUse, 1, 0) == 0)
            {
                _ = CollectThermal(readThermal, _stop.Token);
            }
            else
            {
                _thermalTimedOut = true;
                AcceptThermal((new("acpi:zones", DateTimeOffset.UtcNow, 0,
                    Value.Missing<double>(ValueStatus.Timeout, CpuThermalZones.Source)), []));
            }
        }

        private async Task CollectPdh(CancellationToken token)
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
                CurrentPanel()?.SetPdhPoint(point, ValueStatus.NotCollected);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                CurrentPanel()?.SetPdhPoint(null, ValueStatus.Error);
            }
            finally
            {
                _pdhRead = null;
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
                    Volatile.Write(ref _pdhInUse, 0);
                }
            }
        }

        private async Task CollectThermal(Func<CancellationToken, ThermalPoint> read, CancellationToken token)
        {
            _readingThermal = true;
            _thermalTimedOut = false;
            try
            {
                // The detached worker captures only the reader and token. It keeps the
                // process-wide slot even if the current panel stops waiting for it.
                var point = await Task.Run(() => ReadThermal(read, token)).WaitAsync(token);
                _thermalUnavailable = point.State.Measurement.Detail == "zoneClassMissing";
                if (!_thermalTimedOut || _thermalUnavailable)
                {
                    AcceptThermal(point);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AcceptThermal((new("acpi:zones", DateTimeOffset.UtcNow, 0,
                    Value.Failed<double>(CpuThermalZones.Source)), []));
            }
            finally
            {
                _readingThermal = false;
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
                Volatile.Write(ref _thermalInUse, 0);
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
