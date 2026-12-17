using System.Runtime.CompilerServices;

namespace PcMieru.Checks.Load;

/// <summary>The target of the GPU load: the cards that may be picked, and the one that was. <see cref="GpuTargetResolver"/> is the real one.</summary>
internal interface IGpuTargetSource
{
    GpuTargetListing List();

    GpuTargetResult Select(GpuLuid luid);
}

/// <summary>
/// Everything of a GPU run that touches the machine, in one place a test can replace: the session (NVML, the match, the device), the clock, the
/// target source, and the process-wide "do not try again" latch. <see cref="Options"/> turns the request's duration into the run's shape (a test
/// shortens it and the limits). There is no way to make this from the environment, the registry or an argument (DESIGN-D 9).
/// </summary>
internal sealed record GpuCheckSeams(IGpuSession Session, ILoadClock Clock, IGpuTargetSource Targets, GpuRetryLatch Latch)
{
    public Func<TimeSpan, GpuLoadOptions> Options { get; init; } = static duration => new GpuLoadOptions(duration);

    /// <summary>The most the target selection may take (NVML and DXGI calls that may never return). Past it the run is a refusal and the process is retired.</summary>
    public TimeSpan SelectBound { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The product's: NVML and DXGI of this machine, the real clock, and the latch of this process.</summary>
    public static GpuCheckSeams Live() => new(new RealGpuSession(), new RealLoadClock(), GpuTargetResolver.CreateDefault(), GpuRetryLatch.Process);
}

/// <summary>
/// The GPU load check (DESIGN-D 4) as a procedure of the run framework. It exists only in a build whose gate is open
/// (<see cref="CheckFeatures.GpuLoadOpen"/>): <see cref="CheckRunner"/> registers <see cref="Live"/> under that condition and nowhere else.
/// <list type="bullet">
/// <item>The target is the request's <see cref="CheckRequest.GpuAdapter"/>; with none, the only NVIDIA card there is. Two or more cards and no choice
/// is a refusal: nothing is guessed from a name or an order.</item>
/// <item>The run (matching, the start temperature, the load) is made on a thread of its own and never on the caller's. The seams are made there too:
/// nothing that can block runs before the first await, and building a runner touches no hardware.</item>
/// <item>Progress: "collecting" while matching and the start temperature are done, then "loading" with the elapsed and target seconds and the
/// Giter/s of the last second (empty while only calibration is done).</item>
/// <item>A stop by the caller ends the run inside the limit of <see cref="GpuLoadTest"/>; the procedure then returns (it does not throw), so the
/// runner saves a stopped result. A failed run throws <see cref="CheckRunFailedException"/> with <c>gpu_compute_failed</c> after the rows and notes
/// are written, so they are kept.</item>
/// </list>
/// </summary>
internal sealed class GpuCheckProcedure(Func<GpuCheckSeams> seams) : ICheckProcedure
{
    /// <summary>The duration of a request that does not name one.</summary>
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(30);

    public GpuCheckProcedure(GpuCheckSeams seams)
        : this(() => seams)
    {
    }

    /// <summary>The procedure of the product, over the real machine. Nothing is opened until a run starts.</summary>
    public static GpuCheckProcedure Live() => new(GpuCheckSeams.Live);

    public CheckKind Kind => CheckKind.Gpu;

    public async Task ExecuteAsync(CheckContext context, CancellationToken ct)
    {
        var duration = context.Request.Duration ?? DefaultDuration;
        context.Stage(CheckStage.Collecting);

        // LongRunning: the run holds a thread for up to five minutes, and it must not take one from the pool.
        var report = await Task.Factory.StartNew(
            () => RunLoad(context, duration, ct),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).ConfigureAwait(false);

        // A stop that came after the run was decided changes nothing (DESIGN-D 4.2): the run's own end is what the rows say.
        context.Stage(CheckStage.Judging);
        var judged = GpuJudge.Judge(report.Result, report.Adapter);
        context.Collector.AddRange(judged.Items);
        foreach (var note in judged.Notes)
        {
            context.Collector.Note(note);
        }

        if (judged.Outcome == CheckOutcome.Stopped)
        {
            context.Collector.MarkStopped();
        }

        if (judged.FailureCode is { } code)
        {
            throw new CheckRunFailedException(code, judged.FailureDetail);
        }
    }

    private GpuRunReport RunLoad(CheckContext context, TimeSpan duration, CancellationToken ct)
    {
        var made = seams();
        var options = made.Options(duration);
        if (made.Latch.Retired)
        {
            // An earlier run left a call inside NVML or the driver: nothing is asked of the machine again in this process, the selection included.
            return new GpuRunReport(Synthetic(new GpuLoadResult { Refusal = GpuStartRefusal.Retired, Detail = "an earlier GPU run did not end; no retry in this process" }), null);
        }

        var (selected, timedOut) = SelectBounded(made, context.Request.GpuAdapter, ct);
        if (selected.Target is not { } target)
        {
            // A refusal of the whole run, before any dispatch. A stop that came while the card was being looked for is the stop, not a refusal.
            return ct.IsCancellationRequested
                ? new GpuRunReport(Synthetic(new GpuLoadResult { End = GpuRunEnd.UserStopped }), null)
                : new GpuRunReport(Synthetic(new GpuLoadResult { Refusal = GpuStartRefusal.TargetRefused, TargetRefusal = selected.Refusal, Detail = selected.Detail, TimedOut = timedOut }), null);
        }

        if (ct.IsCancellationRequested)
        {
            return new GpuRunReport(Synthetic(new GpuLoadResult { End = GpuRunEnd.UserStopped }), target.Name);
        }

        var targetSeconds = options.Duration.TotalSeconds;
        var observer = new GpuLoadObserver
        {
            Started = () => context.Stage(CheckStage.Loading, targetSeconds),
            Tick = (elapsed, rate) => context.Load(elapsed, targetSeconds, rate, "Giter/s"),
        };
        var result = new GpuLoadTest(made.Session, made.Clock, made.Latch).Run(target, options, ct, observer);
        return new GpuRunReport(result, target.Name);
    }

    // A result the procedure makes itself, for a run that never reached the load test: nothing was started, so nothing is left to confirm.
    private static GpuLoadResult Synthetic(GpuLoadResult result) => result with { EndConfirmed = true };

    // The selection asks NVML and DXGI, which may never answer: it runs on a thread of its own and the run waits at most the bound. Past it the run is
    // a refusal (the target is unavailable) and the process is retired, so a hung library is not asked again. A stop does not cut the wait short:
    // it waits until the selection has finished or the rest of the bound is used up, and retires the process if it has not come back by then.
    private static (GpuTargetResult Result, bool TimedOut) SelectBounded(GpuCheckSeams made, string? adapter, CancellationToken ct)
    {
        var answer = new StrongBox<GpuTargetResult>();
        var failure = new StrongBox<Exception>();
        var done = new ManualResetEventSlim(false); // not disposed: a worker that comes back late still sets it
        var started = System.Diagnostics.Stopwatch.StartNew();
        new Thread(() =>
        {
            try
            {
                answer.Value = Select(made.Targets, adapter);
            }
            catch (Exception ex)
            {
                // Nothing may escape a thread nobody awaits (an out-of-memory would end the whole process): the caller throws it again.
                failure.Value = ex;
            }
            finally
            {
                done.Set();
            }
        })
        { IsBackground = true, Name = "PCMieru.GpuSelect" }.Start();

        try
        {
            if (!done.Wait(made.SelectBound, ct))
            {
                made.Latch.Retire();
                return (GpuTargetResult.Refuse(GpuTargetRefusal.EnumerationIncomplete, "the selection did not return"), true);
            }
        }
        catch (OperationCanceledException)
        {
            // A stop ends the wait, not the selection. "Hung" means the same with or without a stop: a selection still inside the library when the bound
            // (counted from its own start) runs out. So the stop waits out the rest of that bound, never a shorter grace that would call a selection
            // that normally takes a second or two hung. The cost is a stop that may take up to the bound while the library is slow.
            var rest = made.SelectBound - started.Elapsed;
            if (!done.Wait(rest > TimeSpan.Zero ? rest : TimeSpan.Zero))
            {
                made.Latch.Retire();
            }

            return (GpuTargetResult.Refuse(GpuTargetRefusal.EnumerationIncomplete, "stopped while the card was being looked for"), false);
        }

        if (failure.Value is { } thrown)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(thrown).Throw();
        }

        return (answer.Value!, false);
    }

    private static GpuTargetResult Select(IGpuTargetSource targets, string? adapter)
    {
        try
        {
            if (adapter is not null)
            {
                return GpuLuid.TryParse(adapter, out var luid)
                    ? targets.Select(luid)
                    : GpuTargetResult.Refuse(GpuTargetRefusal.NotACandidate, "the adapter ID is not one this check writes");
            }

            var listing = targets.List();
            if (listing.Refusal is { } refusal)
            {
                return GpuTargetResult.Refuse(refusal, "the GPUs could not be listed one to one");
            }

            return listing.Candidates.Count switch
            {
                1 => targets.Select(listing.Candidates[0].Luid),
                0 => GpuTargetResult.Refuse(GpuTargetRefusal.NoNvidiaAdapter, "there is no NVIDIA adapter"),
                var many => GpuTargetResult.Refuse(GpuTargetRefusal.AmbiguousCandidates, $"{many} adapters and none was chosen"),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return GpuTargetResult.Refuse(GpuTargetRefusal.EnumerationIncomplete, ex.GetType().Name);
        }
    }

    private readonly record struct GpuRunReport(GpuLoadResult Result, string? Adapter);
}
