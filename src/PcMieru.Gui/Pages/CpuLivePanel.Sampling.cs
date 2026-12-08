using PcMieru.Core.Collection;

namespace PcMieru.Gui;

internal sealed partial class CpuLivePanel
{
    // One run owns its PDH query and baselines. A blocked native read can outlive
    // the run on screen, so the worker must not hold the panel alive.
    private sealed class SamplingRun
    {
        private static readonly TimeSpan ThermalDeadline = TimeSpan.FromSeconds(2);
        private readonly WeakReference<CpuLivePanel> _panel;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _pdh;
        private readonly Task _thermal;

        public SamplingRun(CpuLivePanel panel, Func<ICpuLiveSession> open,
            Func<CancellationToken, (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)>? readThermal)
        {
            _panel = new(panel);
            var token = _stop.Token;
            _pdh = Task.Run(() => CollectPdh(open, token));
            _thermal = readThermal is null ? Task.CompletedTask : Task.Run(() => CollectThermal(readThermal, token));
        }

        public void Stop() => _ = StopAsync();

        private async Task StopAsync()
        {
            using (_stop)
            {
                await _stop.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(_pdh, _thermal).ConfigureAwait(false);
            }
        }

        private async Task CollectPdh(Func<ICpuLiveSession> open, CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                using var session = open();
                using var timer = new PeriodicTimer(CpuLiveSession.Period);
                do
                {
                    token.ThrowIfCancellationRequested();
                    CpuLiveSample? point = null;
                    try
                    {
                        point = session.Sample(token);
                    }
                    catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                    {
                        // Surface a failed point and keep the subscription running.
                    }

                    Post(token, panel =>
                    {
                        panel._latest = point;
                        panel._failed = point is null;
                        panel.RenderPoint();
                    });
                }
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private async Task CollectThermal(
            Func<CancellationToken, (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)> read, CancellationToken token)
        {
            IReadOnlyList<CpuLiveValue> previous = [];
            using var timer = new PeriodicTimer(CpuLiveSession.Period);
            try
            {
                do
                {
                    token.ThrowIfCancellationRequested();
                    var reading = StartThermalRead(read, token);
                    (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) point;
                    try
                    {
                        point = await reading.WaitAsync(ThermalDeadline, token).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        var state = new CpuLiveValue("acpi:zones", DateTimeOffset.UtcNow, 0,
                            Value.Missing<double>(ValueStatus.Timeout, CpuThermalZones.Source));
                        PostThermal(token, state, []);
                        // One native call at a time in this run. Stop abandons this wait, and a
                        // new run has its own deadline and can start even if this call never exits.
                        var late = await reading.WaitAsync(token).ConfigureAwait(false);
                        if (late.State.Measurement.Detail == "zoneClassMissing")
                        {
                            PostThermal(token, late.State, []);
                            return;
                        }

                        continue;
                    }

                    var zones = point.Zones;
                    if (point.State.Measurement.IsOk || point.State.Measurement.Detail is "zoneMissing" or "zoneUnits")
                    {
                        zones = CpuThermalZones.WithGoneZones(previous, point.Zones, point.State.CollectedUtc);
                        previous = point.Zones;
                    }

                    PostThermal(token, point.State, zones);
                    if (point.State.Measurement.Detail == "zoneClassMissing")
                    {
                        return;
                    }
                }
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private static Task<(CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)> StartThermalRead(
            Func<CancellationToken, (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)> read, CancellationToken token) =>
            Task.Run(() => read(token), token);

        private void PostThermal(CancellationToken token, CpuLiveValue state, IReadOnlyList<CpuLiveValue> zones) =>
            Post(token, panel =>
            {
                var previous = panel._thermal;
                panel._thermal = (state, zones);
                if (previous is not { } prior || prior.State.Measurement != state.Measurement
                    || prior.Zones.Count != zones.Count || !prior.Zones.Zip(zones).All(pair =>
                        pair.First.TargetId == pair.Second.TargetId && pair.First.Measurement == pair.Second.Measurement))
                {
                    panel.RenderPoint();
                }
            });

        private void Post(CancellationToken token, Action<CpuLivePanel> accept)
        {
            if (token.IsCancellationRequested || !_panel.TryGetTarget(out var panel))
            {
                return;
            }

            try
            {
                panel.BeginInvoke(() =>
                {
                    if (_panel.TryGetTarget(out var current) && ReferenceEquals(current._run, this))
                    {
                        accept(current);
                    }
                });
            }
            catch (InvalidOperationException) when (token.IsCancellationRequested || panel.IsDisposed || !panel.IsHandleCreated)
            {
            }
        }
    }
}
