using System.ComponentModel;
using System.Threading.Channels;
using PcMieru.Core.Hardware.Display;

namespace PcMieru.Core.Hardware.Sensors;

public sealed partial class SensorHostClient
{
    private readonly TimeProvider _displayTime;
    private Task<DisplayProtectionReport>? _displayTask;
    private object? _displayTaskGate;
    private Channel<DisplayProtectionMessage>? _displayExchange;
    private bool _displayOnly;
    private long _displayRequest;
    private long _displayEpoch;
    private long _displayGeneration;
    private string? _displayTopology;
    private Guid _displaySession;
    private long _displaySessionEpoch = -1;
    private long _displayStampedEpoch = -1;
    // The listing of the run in flight, so the caller-side deadline (300 ms after the run's own) can still hand it back with timeouts.
    private (DisplayProtectionReport Report, string? Token, long Epoch)? _displayBaseline;

    // The production clock shares the native child's tick origin.
    private long DisplayNowMs() => _displayTime == TimeProvider.System
        ? Environment.TickCount64
        : (long)_displayTime.GetElapsedTime(0, _displayTime.GetTimestamp()).TotalMilliseconds;

    /// <summary>One on-demand diagnostic. Concurrent callers share the acquisition. Cancelling a wait detaches that caller.</summary>
    public async Task<DisplayProtectionReport> ReadDisplayProtectionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Process creation, waits and cleanup all stay off the caller's UI thread.
        var start = DisplayNowMs();
        try
        {
            return await GetDisplayTask(start).WaitAsync(TimeSpan.FromMilliseconds(DisplayProtection.OverallMs), _displayTime, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            (DisplayProtectionReport Report, string? Token, long Epoch)? kept;
            lock (_gate)
            {
                kept = _displayBaseline;
            }

            return kept is { } baseline
                ? StampDisplayTopology(TimedOutListing(baseline.Report), baseline.Token, baseline.Epoch)
                : DisplayProtection.Empty(ValueStatus.Timeout, "deadlineExceeded");
        }
    }

    private static DisplayProtectionReport TimedOutListing(DisplayProtectionReport baseline) =>
        baseline with
        {
            Detail = "deadlineExceeded",
            Displays = baseline.Displays.Select(row => DisplayProtection.Missing(row, ValueStatus.Timeout,
                "deadlineExceeded", "SensorHost exceeded the route or diagnostic deadline")).ToArray(),
        };

    /// <summary>Invalidate an in-flight result and any previous display IDs after a display or desktop change.</summary>
    public void InvalidateDisplayProtection() => Interlocked.Increment(ref _displayEpoch);

    private Task<DisplayProtectionReport> GetDisplayTask(long start)
    {
        var gate = LazyInitializer.EnsureInitialized(ref _displayTaskGate);
        lock (gate)
        {
            if (_displayTask is { } pending)
            {
                return pending;
            }

            var epoch = Volatile.Read(ref _displayEpoch);
            return _displayTask = Task.Run(async () =>
            {
                try
                {
                    return await RunDisplayProtectionAsync(start, epoch).ConfigureAwait(false);
                }
                finally
                {
                    lock (gate)
                    {
                        _displayTask = null;
                    }
                }
            });
        }
    }

    private async Task<DisplayProtectionReport> RunDisplayProtectionAsync(long start, long epoch)
    {
        var deadline = new DisplayProtectionDeadline(start + DisplayProtection.NativeMs);
        var exchange = Channel.CreateBounded<DisplayProtectionMessage>(2 * DisplayProtection.MaxPaths + 2);
        ISensorProcess? process = null;
        DisplayProtectionReport? baseline = null;
        string? topology = null;
        var done = false;
        var timedOut = false;

        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return DisplayProtection.Empty(ValueStatus.Gone, "SensorHost was shut down");
                }

                if (!deadline.Accepts(DisplayNowMs()))
                {
                    return DisplayProtection.Empty(ValueStatus.Timeout, "deadlineExceeded");
                }

                if (_incompatible is not null)
                {
                    return DisplayProtection.Empty(ValueStatus.Unsupported, "SensorHost protocol mismatch");
                }

                if (_process is { HasExited: true })
                {
                    FailLocked(_nowMs(), "SensorHost exited before the display diagnosis");
                }

                process = _process;
                if (process is null)
                {
                    var started = _factory.StartDisplayProtection();
                    process = started;
                    _process = started;
                    _displayOnly = true;
                    _firstFrame = NewSignal();
                    _ = Task.Run(() => ReadLoopAsync(started));
                }

                _displayExchange = exchange;
                if (_displaySessionEpoch != epoch)
                {
                    _displaySession = Guid.NewGuid();
                    _displaySessionEpoch = epoch;
                }

                process.RequestDisplayProtection(DisplayProtectionProtocol.Command(
                    ++_displayRequest, deadline.Expires, _displaySession));
            }

            while (true)
            {
                if (!exchange.Reader.TryRead(out var message))
                {
                    var remaining = deadline.Expires - DisplayNowMs();
                    if (remaining <= 0)
                    {
                        throw new TimeoutException();
                    }

                    // Cancelling the channel wait releases it when a hung child is killed.
                    using var until = new CancellationTokenSource(TimeSpan.FromMilliseconds(remaining), _displayTime);
                    message = await exchange.Reader.ReadAsync(until.Token).ConfigureAwait(false);
                }

                if (message.Tick < start || !deadline.Accepts(message.Tick))
                {
                    throw new TimeoutException();
                }

                switch (message.Kind)
                {
                    case DisplayProtectionProtocol.Baseline:
                        baseline = message.Report;
                        topology = message.TopologyToken;
                        if (baseline is not null)
                        {
                            lock (_gate)
                            {
                                _displayBaseline = (baseline, topology, epoch);
                            }
                        }

                        break;
                    case DisplayProtectionProtocol.BeginRoute:
                        deadline.BeginRoute(message.Tick);
                        break;
                    case DisplayProtectionProtocol.EndRoute:
                        deadline.EndRoute();
                        break;
                    case DisplayProtectionProtocol.Done when message.Report is { } report:
                        done = true;
                        return StampDisplayTopology(report, message.TopologyToken, epoch);
                }
            }
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            timedOut = true;
            var report = baseline is null
                ? DisplayProtection.Empty(ValueStatus.Timeout, "deadlineExceeded")
                : TimedOutListing(baseline);
            return StampDisplayTopology(report, topology, epoch);
        }
        catch (Exception ex) when (ex is FileNotFoundException or NotSupportedException or Win32Exception or
            InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            var status = ex switch
            {
                FileNotFoundException or NotSupportedException => ValueStatus.Unsupported,
                UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 } => ValueStatus.Denied,
                _ => ValueStatus.Error,
            };
            return StampDisplayTopology(DisplayProtection.Empty(status, $"SensorHost: {ex.GetType().Name}"), null, epoch);
        }
        finally
        {
            lock (_gate)
            {
                _displayExchange = null;
                _displayBaseline = null;
                exchange.Writer.TryComplete();
                if (process is not null && _process == process && (_displayOnly || !done))
                {
                    if (!done)
                    {
                        // Terminate before closing stdin in case the native reader or pipe writer is stuck.
                        process.Kill();
                    }

                    if (_displayOnly)
                    {
                        StopLocked("display diagnosis finished", false, _nowMs());
                    }
                    else
                    {
                        FailLocked(_nowMs(), timedOut ? "display diagnosis deadline exceeded" : "display diagnosis interrupted");
                    }
                }
            }
        }
    }

    private DisplayProtectionReport StampDisplayTopology(DisplayProtectionReport report, string? token, long epoch)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _displayEpoch) != epoch)
            {
                return DisplayProtection.Changed(report);
            }

            if (report.DisplaysState == ValueStatus.Gone || token != _displayTopology || _displayStampedEpoch != epoch)
            {
                _displayGeneration++;
                _displayTopology = token;
                _displayStampedEpoch = epoch;
            }

            return report with { TopologyGeneration = _displayGeneration };
        }
    }

    private void ReceiveDisplayProtection(ISensorProcess process, string line)
    {
        var message = DisplayProtectionProtocol.Parse(line);
        lock (_gate)
        {
            if (_process == process && message is not null && message.Request == _displayRequest)
            {
                _displayExchange?.Writer.TryWrite(message);
            }
        }
    }
}
