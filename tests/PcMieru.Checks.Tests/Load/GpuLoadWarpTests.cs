using System.Diagnostics;
using PcMieru.Checks.Load;
using PcMieru.Core.Hardware.Sensors;
using Xunit;

namespace PcMieru.Checks.Tests.Load;

/// <summary>The D3D11 device on WARP, the Microsoft software adapter (D3D_DRIVER_TYPE_WARP): the real call path of the port with no GPU of the machine.</summary>
internal sealed class WarpDeviceSource : IGpuDeviceSource
{
    public int Create(out IntPtr device, out IntPtr context) => D3D11Native.CreateDevice(IntPtr.Zero, 5, out device, out context);
}

internal sealed class FuncTemperatureSource(Func<int, GpuTemperatureSample> value) : IGpuTemperatureSource
{
    private int _calls;

    public GpuTemperatureSample Read() => value(Interlocked.Increment(ref _calls));
}

internal sealed class WarpSession(Func<int, GpuTemperatureSample> temperatures, Func<IGpuCompute, IGpuCompute>? wrap = null) : IGpuSession
{
    public ComLedger? Ledger { get; private set; }

    public int Creates { get; private set; }

    /// <summary>Runs on the owner thread just before the device is made: a test makes the creation fail here (a ledger checkpoint, an exception).</summary>
    public Action<ComLedger>? BeforeCreate { get; init; }

    public IGpuTemperatureSource? OpenTemperature(GpuLoadTarget target) => new FuncTemperatureSource(temperatures);

    public GpuTargetResult Verify(GpuLoadTarget target) => GpuTargetResult.Of(target);

    public GpuComputeCreation CreateCompute(GpuLoadTarget target, int groups, ComLedger ledger)
    {
        Ledger = ledger;
        Creates++;
        BeforeCreate?.Invoke(ledger);
        IGpuCompute compute = D3D11Compute.Create(new WarpDeviceSource(), groups, ledger);
        return new GpuComputeCreation(wrap is null ? compute : wrap(compute), null, string.Empty);
    }
}

/// <summary>Passes everything to the real compute and changes one thing.</summary>
internal sealed class DecoratedCompute(IGpuCompute inner) : IGpuCompute
{
    public Func<uint[], uint[]>? OnValues { get; init; }

    public Action<int>? OnDispatch { get; init; }

    /// <summary>Called with the number of the read-back (1, 2, ...) once a read-back came back whole: the run has then checked values against the CPU's.</summary>
    public Action<int>? OnReadBack { get; init; }

    /// <summary>Called when the owner thread gives the device back, before it is released.</summary>
    public Action? OnDispose { get; init; }

    /// <summary>Reading the identity throws: a failure after the device exists and before the first dispatch.</summary>
    public bool ThrowOnIdentity { get; init; }

    private int _dispatches;
    private int _readBacks;
    private int _disposed;

    public int Disposed => Volatile.Read(ref _disposed);

    public int Elements => inner.Elements;

    public GpuDeviceIdentity Identity => ThrowOnIdentity ? throw new InvalidOperationException("identity") : inner.Identity;

    public GpuCallResult Dispatch(uint seed, uint iters, TimeSpan deadline)
    {
        OnDispatch?.Invoke(Interlocked.Increment(ref _dispatches));
        return inner.Dispatch(seed, iters, deadline);
    }

    public GpuCallResult ReadBack(int count, TimeSpan deadline, out uint[] values)
    {
        var call = inner.ReadBack(count, deadline, out values);
        if (call.Ok && OnValues is not null)
        {
            values = OnValues(values);
        }

        if (call.Ok)
        {
            OnReadBack?.Invoke(Interlocked.Increment(ref _readBacks));
        }

        return call;
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _disposed);
        OnDispose?.Invoke();
        inner.Dispose();
    }
}

[Trait("Category", "Warp")]
public sealed class GpuLoadWarpTests
{
    private static GpuLoadTarget WarpTarget(bool wrongLuid = false)
    {
        var ledger = new ComLedger();
        using var probe = D3D11Compute.Create(new WarpDeviceSource(), 4, ledger);
        var luid = probe.Identity.Luid;
        Assert.True(probe.Identity.IsSoftware, "WARP reports itself as a software adapter");
        return new GpuLoadTarget("WARP", wrongLuid ? new GpuLuid(luid.Low + 1, luid.High) : luid, new GpuPciLocation(0, 0, 0), new NvmlHandle(IntPtr.Zero, 0), "WARP", "test");
    }

    private static GpuLoadOptions Options(double seconds = 1.0) => new(TimeSpan.FromSeconds(seconds))
    {
        Groups = 16,
        TargetBatch = TimeSpan.FromMilliseconds(8),
        VerifyEvery = TimeSpan.FromMilliseconds(100),
        ExpectSoftware = true,
    };

    private static GpuTemperatureSample Cool(int call) => GpuTemperatureSample.Of(50);

    private static GpuLoadResult Run(WarpSession session, GpuLoadOptions options, GpuRetryLatch? latch = null, CancellationToken stop = default, GpuLoadTarget? target = null)
        => new GpuLoadTest(session, new RealLoadClock(), latch ?? new GpuRetryLatch()).Run(target ?? WarpTarget(), options, stop);

    [Fact]
    public void The_shader_compiles_without_a_device()
    {
        Assert.True(D3D11Compute.CompileForTest(new ComLedger()) > 0);
    }

    [Fact]
    public void A_clean_run_on_WARP_matches_the_CPU_and_gives_every_reference_back()
    {
        var session = new WarpSession(Cool);
        var result = Run(session, Options());
        Assert.Equal(GpuStartRefusal.None, result.Refusal);
        Assert.Equal(GpuRunEnd.Completed, result.End);
        Assert.True(result.EndConfirmed);
        Assert.True(result.RanOnSoftware);
        Assert.True(result.Batches > 2);
        Assert.True(result.CheckedValues >= 256);
        Assert.Equal(0, result.Mismatches);
        Assert.Equal(50, result.StartCelsius);
        Assert.True(result.ComAcquired >= 8);
        Assert.Equal(session.Ledger!.Acquired, session.Ledger.Released);
    }

    [Fact]
    public void A_wrong_value_from_the_GPU_is_found_and_ends_the_run()
    {
        var session = new WarpSession(Cool, c => new DecoratedCompute(c) { OnValues = v => { v[3] ^= 1; return v; } });
        var result = Run(session, Options(5));
        Assert.Equal(GpuRunEnd.ComputeMismatch, result.End);
        Assert.True(result.Mismatches > 0);
        Assert.True(result.EndConfirmed);
        Assert.Equal(session.Ledger!.Acquired, session.Ledger.Released);
    }

    [Fact]
    public void A_stop_request_ends_the_run_inside_the_limit()
    {
        var session = new WarpSession(Cool);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var sw = Stopwatch.StartNew();
        var result = Run(session, Options(30), stop: cts.Token);
        Assert.Equal(GpuRunEnd.UserStopped, result.End);
        Assert.True(result.EndConfirmed);
        Assert.True(result.StopTook < TimeSpan.FromSeconds(2), $"stop took {result.StopTook}");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal(session.Ledger!.Acquired, session.Ledger.Released);
    }

    [Fact]
    public void A_dispatch_that_never_returns_is_sealed_without_a_release_from_outside_and_then_cleaned_by_its_own_thread()
    {
        using var hang = new ManualResetEventSlim(false);
        var releasedAtHang = -1;
        WarpSession? session = null;
        session = new WarpSession(Cool, c => new DecoratedCompute(c) { OnDispatch = n => { if (n == 3) { releasedAtHang = session!.Ledger!.Released; hang.Wait(); } } });
        var latch = new GpuRetryLatch();
        var options = Options(30) with
        {
            Limits = new GpuLimits(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50)),
        };

        try
        {
            var result = Run(session, options, latch);
            Assert.Equal(GpuRunEnd.DeviceFault, result.End);
            Assert.True(result.Sealed);
            Assert.False(result.EndConfirmed);
            Assert.Contains("did not return", result.Detail);
            Assert.Equal("GpuDeviceTimeout", result.Evidence?.ToString());
            Assert.True(latch.Retired);
            Assert.True(releasedAtHang >= 0);
            Assert.Equal(releasedAtHang, result.ComReleased); // nothing was released between the hang and the seal: only the owner thread releases, and it is inside the call
            Assert.True(result.ComReleased < result.ComAcquired);
            Assert.True(result.ComAcquired > 0);

            var again = new GpuLoadTest(new WarpSession(Cool), new RealLoadClock(), latch).Run(WarpTarget(), Options(), CancellationToken.None);
            Assert.Equal(GpuStartRefusal.Retired, again.Refusal);
        }
        finally
        {
            hang.Set();
        }

        Assert.True(SpinWait.SpinUntil(() => session.Ledger!.Acquired == session.Ledger.Released, TimeSpan.FromSeconds(5)), "the owner thread released everything once the call came back");
    }

    [Fact]
    public void Too_hot_before_the_device_makes_no_device()
    {
        var session = new WarpSession(_ => GpuTemperatureSample.Of(78));
        var result = Run(session, Options());
        Assert.Equal(GpuStartRefusal.TooHotBeforeDevice, result.Refusal);
        Assert.Equal("GpuStartHot", result.Evidence?.ToString());
        Assert.Equal(0, session.Creates);
        Assert.Equal(0, result.PermittedDispatches);
    }

    [Fact]
    public void Too_hot_right_before_the_first_dispatch_makes_no_dispatch_and_releases_the_device()
    {
        var session = new WarpSession(call => GpuTemperatureSample.Of(call == 1 ? 50 : 80));
        var result = Run(session, Options());
        Assert.Equal(GpuStartRefusal.TooHotBeforeFirstDispatch, result.Refusal);
        Assert.Equal(1, session.Creates);
        Assert.Equal(0, result.PermittedDispatches);
        Assert.Equal(0, result.Batches);
        Assert.Equal(session.Ledger!.Acquired, session.Ledger.Released);
    }

    [Fact]
    public void A_missing_start_reading_is_a_refusal()
    {
        var result = Run(new WarpSession(_ => GpuTemperatureSample.Failed(3)), Options());
        Assert.Equal(GpuStartRefusal.NoStartReading, result.Refusal);
        Assert.Equal(0, result.PermittedDispatches);
    }

    [Fact]
    public void Eighty_three_degrees_during_the_run_stops_it_and_is_kept()
    {
        var session = new WarpSession(call => GpuTemperatureSample.Of(call <= 2 ? 50 : 84));
        var result = Run(session, Options(20));
        Assert.Equal(GpuRunEnd.ThermalStop, result.End);
        Assert.Equal("GpuThermalStop", result.Evidence?.ToString());
        Assert.Equal(84, result.Heat?.Celsius);
        Assert.Equal(84, result.MaxCelsius);
        Assert.True(result.EndConfirmed);
        Assert.Equal(session.Ledger!.Acquired, session.Ledger.Released);
    }

    [Fact]
    public void A_device_that_is_not_the_target_or_not_hardware_is_a_refusal_with_no_dispatch()
    {
        var other = new WarpSession(Cool);
        var wrongLuid = Run(other, Options(), target: WarpTarget(wrongLuid: true));
        Assert.Equal(GpuStartRefusal.DeviceMismatch, wrongLuid.Refusal);
        Assert.Equal("GpuTargetMismatch", wrongLuid.Evidence?.ToString());
        Assert.Equal(0, wrongLuid.PermittedDispatches);
        Assert.Equal(other.Ledger!.Acquired, other.Ledger.Released);

        var software = new WarpSession(Cool);
        var notHardware = Run(software, Options() with { ExpectSoftware = false });
        Assert.Equal(GpuStartRefusal.DeviceMismatch, notHardware.Refusal);
        Assert.Equal(0, notHardware.PermittedDispatches);
        Assert.Equal(software.Ledger!.Acquired, software.Ledger.Released);
    }

    [Fact]
    public void A_failure_at_any_step_of_building_the_device_leaves_nothing_acquired()
    {
        var sawFailure = false;
        for (var step = 1; step <= 40; step++)
        {
            var ledger = new ComLedger { FailAtCheckpoint = step };
            try
            {
                using var compute = D3D11Compute.Create(new WarpDeviceSource(), 4, ledger);
            }
            catch (GpuDeviceException)
            {
                sawFailure = true;
            }

            Assert.True(ledger.Acquired == ledger.Released, $"step {step}: {ledger.Acquired} acquired, {ledger.Released} released");
        }

        Assert.True(sawFailure);
    }

    // ---- group A of the review: what a run that did not end well says ----

    private static GpuLimits TightLimits() => new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50));

    private static CheckItem SafetyRow(GpuJudgement judged) => judged.Items.Single(static i => i.Id == "gpu.safety");

    [Fact]
    public void A_stop_whose_clean_up_does_not_return_is_sealed_failed_and_a_timeout_not_a_plain_stop()
    {
        using var hang = new ManualResetEventSlim(false);
        using var cts = new CancellationTokenSource();
        var session = new WarpSession(Cool, c => new DecoratedCompute(c) { OnDispatch = n => { if (n == 3) { cts.Cancel(); hang.Wait(); } } });
        var latch = new GpuRetryLatch();
        try
        {
            var result = Run(session, Options(30) with { Limits = TightLimits() }, latch, cts.Token);
            Assert.Equal(GpuRunEnd.UserStopped, result.End);
            Assert.True(result.Sealed);
            Assert.True(latch.Retired);
            var judged = GpuJudge.Judge(result, "WARP");
            Assert.Equal(CheckOutcome.Failed, judged.Outcome);
            Assert.Equal(CheckRunFailureCodes.GpuComputeFailed, judged.FailureCode);
            Assert.Contains(CheckNotes.GpuShutdownUnconfirmed, judged.Notes);
            var safety = SafetyRow(judged);
            Assert.Equal(ItemVerdict.Caution, safety.Verdict);
            Assert.Equal(CheckReason.Partial, safety.Reason);
            Assert.Equal(CheckEvidenceCode.GpuDeviceTimeout, safety.Evidence?.Code);
        }
        finally
        {
            hang.Set();
        }

        Assert.True(SpinWait.SpinUntil(() => session.Ledger!.Acquired == session.Ledger.Released, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void A_refusal_freezes_the_end_so_a_stop_that_comes_while_the_device_is_given_back_does_not_replace_it()
    {
        using var cts = new CancellationTokenSource();
        var session = new WarpSession(call => GpuTemperatureSample.Of(call == 1 ? 50 : 80), c => new DecoratedCompute(c) { OnDispose = cts.Cancel });
        var result = Run(session, Options(), stop: cts.Token);
        Assert.Equal(GpuStartRefusal.TooHotBeforeFirstDispatch, result.Refusal);
        Assert.Null(result.End);
        Assert.True(result.EndConfirmed);
        Assert.Equal(CheckEvidenceCode.GpuStartHot, result.Evidence);
        var judged = GpuJudge.Judge(result, "WARP");
        Assert.Equal(CheckOutcome.Completed, judged.Outcome);
        Assert.Equal(CheckEvidenceCode.GpuStartHot, SafetyRow(judged).Evidence?.Code);
    }

    [Fact]
    public void A_device_that_is_not_given_back_after_a_refusal_is_sealed_too()
    {
        using var hang = new ManualResetEventSlim(false);
        var session = new WarpSession(call => GpuTemperatureSample.Of(call == 1 ? 50 : 80), c => new DecoratedCompute(c) { OnDispose = () => hang.Wait() });
        var latch = new GpuRetryLatch();
        try
        {
            var result = Run(session, Options() with { Limits = TightLimits() }, latch);
            Assert.Equal(GpuStartRefusal.TooHotBeforeFirstDispatch, result.Refusal);
            Assert.True(result.Sealed);
            Assert.False(result.EndConfirmed);
            Assert.True(latch.Retired);
            var judged = GpuJudge.Judge(result, "WARP");
            Assert.Equal(CheckOutcome.Failed, judged.Outcome);
            Assert.Equal(CheckEvidenceCode.GpuDeviceTimeout, SafetyRow(judged).Evidence?.Code);
            Assert.Equal(ItemVerdict.Caution, SafetyRow(judged).Verdict);
        }
        finally
        {
            hang.Set();
        }

        Assert.True(SpinWait.SpinUntil(() => session.Ledger!.Acquired == session.Ledger.Released, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void A_device_that_could_not_be_made_has_no_code_when_the_error_is_not_a_lost_device_and_gives_everything_back()
    {
        var session = new WarpSession(Cool) { BeforeCreate = ledger => ledger.FailAtCheckpoint = 3 };
        var result = Run(session, Options());
        Assert.Equal(GpuStartRefusal.DeviceCreateFailed, result.Refusal);
        Assert.Null(result.End);
        Assert.Null(result.Evidence);
        Assert.Equal(session.Ledger!.Acquired, session.Ledger.Released);
        Assert.Equal(0, result.PermittedDispatches);
        var judged = GpuJudge.Judge(result, "WARP");
        Assert.Equal(CheckOutcome.Failed, judged.Outcome);
        Assert.Equal(CheckRunFailureCodes.GpuComputeFailed, judged.FailureCode);
        var safety = SafetyRow(judged);
        Assert.Equal(ItemVerdict.Unavailable, safety.Verdict);
        Assert.Equal(CheckReason.Error, safety.Reason);
        Assert.Null(safety.Evidence);
    }

    [Fact]
    public void A_failure_that_is_not_Direct3Ds_before_the_device_exists_is_a_card_that_could_not_be_matched()
    {
        var session = new WarpSession(Cool) { BeforeCreate = _ => throw new InvalidOperationException("dxgi") };
        var result = Run(session, Options());
        Assert.Equal(GpuStartRefusal.TargetRefused, result.Refusal);
        Assert.Equal(GpuTargetRefusal.EnumerationIncomplete, result.TargetRefusal);
        Assert.Equal(GpuTargetRefusals.Evidence(GpuTargetRefusal.EnumerationIncomplete), result.Evidence);
        Assert.True(result.EndConfirmed);
        Assert.Equal(0, result.PermittedDispatches);
    }

    [Fact]
    public void A_device_that_exists_is_given_back_when_the_start_fails_after_it()
    {
        DecoratedCompute? made = null;
        var session = new WarpSession(Cool, c => made = new DecoratedCompute(c) { ThrowOnIdentity = true });
        var result = Run(session, Options());
        Assert.Equal(GpuStartRefusal.DeviceCreateFailed, result.Refusal);
        Assert.Equal(1, made!.Disposed);
        Assert.Equal(session.Ledger!.Acquired, session.Ledger.Released);
        Assert.Equal(0, result.PermittedDispatches);
    }

    [Fact]
    public void The_start_temperature_is_the_reading_that_decided_the_start()
    {
        var session = new WarpSession(call => GpuTemperatureSample.Of(call == 1 ? 50 : 60));
        var result = Run(session, Options());
        Assert.Equal(GpuRunEnd.Completed, result.End);
        Assert.Equal(60, result.StartCelsius);
    }
}
