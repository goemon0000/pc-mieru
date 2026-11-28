using PcMieru.Checks;

namespace PcMieru.Gui;

/// <summary>
/// The runner of <c>--fakes</c>: it measures nothing and touches nothing (no disk, no WMI, no load, no administrator prompt). It reports a few
/// steps the way a real run does, so the screen can be seen working, and answers with a valid sample result that is "saved" into the in-memory
/// history. A load takes the length of its request on the screen but only about a second in fact: the reported seconds are scaled, the work is not.
/// A stop is answered with a stopped result, saved too, like the real runner does. The GPU run (offered only to a build whose gate is open or to a
/// test) is made-up the same way and never opens a device.
/// </summary>
internal sealed class FakeCheckRunner : ICheckRunner, IFakeImplementation
{
    private const int LoadSteps = 8;

    private readonly TimeSpan _step;
    private readonly Action<CheckResult>? _saved;
    private readonly FakeCheckHold? _hold;
    private readonly FakeGpuScenario _gpu;

    /// <param name="step">How long one reported step takes (zero: no wait at all).</param>
    /// <param name="saved">Told about each result that was "saved" (the in-memory history takes it).</param>
    /// <param name="hold">The smoke run's way to hold one load run still (see <see cref="FakeCheckHold"/>). Null or unarmed: no run is held.</param>
    /// <param name="gpu">How a GPU run ends (completed, stopped by the temperature limit, or refused for a hot start).</param>
    public FakeCheckRunner(TimeSpan? step = null, Action<CheckResult>? saved = null, FakeCheckHold? hold = null, FakeGpuScenario gpu = FakeGpuScenario.Completed)
    {
        _step = step ?? TimeSpan.FromMilliseconds(180);
        _saved = saved;
        _hold = hold;
        _gpu = gpu;
    }

    public async Task<CheckRun> RunAsync(CheckRequest request, IProgress<CheckProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.EnsureValid();
        ct.ThrowIfCancellationRequested();

        var runId = Guid.NewGuid();
        var start = CheckTime.TruncateToMilliseconds(DateTimeOffset.UtcNow);
        var isGpu = request.Kind == CheckKind.Gpu;
        var isLoad = request.Kind is CheckKind.Cpu or CheckKind.Memory or CheckKind.Gpu;
        var target = isLoad ? (request.Duration ?? TimeSpan.FromSeconds(30)).TotalSeconds : 0;
        var gates = isLoad ? _hold?.Take() : null;
        var steps = !isGpu ? LoadSteps : _gpu switch
        {
            FakeGpuScenario.StartHot => 0,
            FakeGpuScenario.ThermalStop => LoadSteps / 2,
            _ => LoadSteps,
        };
        var seconds = isGpu && _gpu == FakeGpuScenario.ThermalStop ? target / 2 : target;

        progress?.Report(new CheckProgress(runId, CheckStage.Starting, 0, target));
        CheckResult result;
        try
        {
            if (isGpu)
            {
                // The card is matched and the start temperature read first; there is no rate yet (DESIGN-D 4.1).
                progress?.Report(new CheckProgress(runId, CheckStage.Collecting, 0, target));
                await Wait(ct).ConfigureAwait(false);
            }

            if (isLoad)
            {
                for (var i = 1; i <= steps; i++)
                {
                    await Wait(ct).ConfigureAwait(false);
                    var elapsed = target * i / LoadSteps;
                    progress?.Report(request.Kind switch
                    {
                        CheckKind.Cpu => new CheckProgress(runId, CheckStage.Loading, elapsed, target, 38 + (i % 3), "chunks/s"),
                        CheckKind.Gpu => new CheckProgress(runId, CheckStage.Loading, elapsed, target, i == 1 ? null : 1.8 + (i * 0.01), "Giter/s"),
                        _ => new CheckProgress(runId, CheckStage.Loading, elapsed, target, 5200 + (i * 40), "MiB/s"),
                    });
                    if (i == 1 && gates is not null)
                    {
                        // Held for the smoke run to look at a load that is running (and, when it asks, to stop it and look at "stopping").
                        await gates.HoldRunningAsync(ct).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                progress?.Report(new CheckProgress(runId, CheckStage.Collecting, 0, 0));
                await Wait(ct).ConfigureAwait(false);
                await Wait(ct).ConfigureAwait(false);
            }

            progress?.Report(new CheckProgress(runId, CheckStage.Judging, seconds, target));
            result = FakeCheckData.For(request, runId, start, seconds, _gpu);
        }
        catch (OperationCanceledException)
        {
            if (gates is not null)
            {
                await gates.HoldStoppedAsync().ConfigureAwait(false);
            }

            result = FakeCheckData.Stopped(request.Kind, runId, start, isLoad ? Math.Max(1, target / 4) : 0, request.GpuAdapter);
        }

        progress?.Report(new CheckProgress(runId, CheckStage.Saving, target, target));
        _saved?.Invoke(result);
        var run = new CheckRun(result, CheckSaveState.Saved($"fake-{runId:N}.json"));
        progress?.Report(new CheckProgress(runId, CheckStage.Done, target, target));
        return run;
    }

    private Task Wait(CancellationToken ct) => _step <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(_step, ct);
}
