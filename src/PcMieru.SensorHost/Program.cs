using System.Text;
using PcMieru.Core;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;
using PcMieru.SensorHost;

// PCMieru.SensorHost: reads GPU sensors through the vendors' own libraries (NVML, ADLX) in a process of its own, because a vendor driver
// call can hang and must never freeze the app. Protocol: one SensorFrame JSON line on stdout every two seconds (or every second while the
// parent asks for it; the first one as soon as the libraries are open), diagnostics on stderr, exit when stdin closes (the app is gone) or
// after one frame with --once. The parent starts the child with --interval-ms (its current request) and --generation (its own number for
// this child, copied into every frame), and changes the period later by writing a line, "1000" or "2000", to stdin; the new period starts
// at the next sampling boundary (SensorCadence). Runs as the normal user. Reads only; nothing here changes a GPU setting.
// The start gate (DESIGN-B 4): before the stdin watch and before any vendor library is touched. Not open = one fixed line on stderr, exit 3, no frame (the app waits and restarts it).
using var gate = PcMieru.Wire.Gate.InstallGate.EnterStartup();
if (!gate.IsOpen)
{
    Console.Error.WriteLine("sensorhost " + gate.Reason);
    return 3;
}

const int DefaultIntervalMs = 2000;

var once = args.Contains("--once", StringComparer.Ordinal);
var displayOnly = args.Contains(DisplayProtectionProtocol.OnlyArgument, StringComparer.Ordinal);
var intervalMs = DefaultIntervalMs;
long generation = 0;
for (var i = 0; i + 1 < args.Length; i++)
{
    if (args[i] == "--interval-ms" && int.TryParse(args[i + 1], out var parsed) && parsed is >= 100 and <= 60_000)
    {
        intervalMs = parsed;
    }
    else if (args[i] == "--generation" && long.TryParse(args[i + 1], out var gen) && gen > 0)
    {
        generation = gen;
    }
}

// An explicit UTF-8 writer: the console's default encoding would mangle non-ASCII text (a GPU name) on its way to the parent.
using var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
using var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

var cadence = new SensorCadence(intervalMs);
var output = TextWriter.Synchronized(stdout);
var diagnosing = 0;
var detailTarget = new GpuDetailTarget();
if (!once)
{
    // Lines from the parent are period requests; the parent closing our input is the "you may stop" signal. Exit the whole process: the
    // main thread may be stuck inside a vendor driver call, and waiting for it would keep this process (and the driver) alive.
    var watcher = new Thread(() =>
    {
        try
        {
            while (Console.In.ReadLine() is { } line)
            {
                if (DisplayProtectionProtocol.TryCommand(line, out var request, out var deadline, out var session))
                {
                    var remaining = deadline - Environment.TickCount64;
                    if (remaining is > 0 and <= DisplayProtection.OverallMs && Interlocked.CompareExchange(ref diagnosing, 1, 0) == 0)
                    {
                        _ = Task.Run(() =>
                        {
                            void Send(string kind, DisplayProtectionReport? report, string? token)
                            {
                                var message = new DisplayProtectionMessage(request, Environment.TickCount64, kind, report, token);
                                output.WriteLine(DisplayProtectionProtocol.Line(message));
                            }

                            DisplayProtectionReport result;
                            string? token;
                            try
                            {
                                (result, token) = DisplayProtectionProbe.Read(session, deadline, Send);
                            }
                            catch (IOException)
                            {
                                return; // The parent closed the pipe.
                            }
                            catch (Exception ex) when (ex is not OutOfMemoryException)
                            {
                                result = DisplayProtectionProbe.Failure(ValueStatus.Error, $"Display diagnosis: {ex.GetType().Name}");
                                token = null;
                            }
                            finally
                            {
                                Volatile.Write(ref diagnosing, 0);
                            }

                            Send(DisplayProtectionProtocol.Done, result, token);
                        });
                    }
                }
                else if (!displayOnly)
                {
                    // A period line ("1000"/"2000") or a GPU detail request ("detail <id>" / "detail off"); each ignores the other's lines.
                    if (!cadence.TryRequest(line))
                    {
                        _ = detailTarget.TryRequest(line);
                    }
                }
            }
        }
        catch (IOException)
        {
        }

        Environment.Exit(0);
    })
    {
        IsBackground = true,
        Name = "parent-watch",
    };
    watcher.Start();
}

if (displayOnly)
{
    if (!once)
    {
        Thread.Sleep(Timeout.Infinite); // The stdin watch exits when the parent closes the diagnostic process.
    }

    return 0;
}

var sampler = new GpuSampler(line => stderr.WriteLine("sensorhost " + line));
var next = Environment.TickCount64;
long sequence = 0;
string? lastDetailId = null;
long lastDetailAtMs = 0;

// 1500 ms, not 2000: frames come on a fixed cadence with a little jitter, and a read that is 2 ms early must not wait a whole extra frame.
const long DetailMinGapMs = 1500;

// The detail read runs on a worker and the frame waits at most this long for it, so a vendor call that hangs in the detail path costs one late
// frame, not the base sensors. Once one did not come back, this process reads no more detail (the stuck call may still hold the driver's lock);
// every later frame says so. If the base read then hangs too, the parent's watchdog replaces this process, and the parent does not ask the
// replacement for the same detail again (SensorHostClient: circuit breaker).
const int DetailWaitMs = 2500;
var detailHung = false;

// A hung detail worker keeps the vendor gate shut, so each later frame has its AMD reads turned away (all values failed) yet frames keep coming and the
// parent's watchdog sees no silence. After StuckFrameWatch.DefaultLimit such frames in a row this process ends (exit code below); the parent starts a new
// one that is not asked for the same detail again (SensorHostClient: circuit breaker). Environment.Exit does not wait for the stuck thread; if it were to
// hang anyway, no frame is written after it, and the parent's six seconds of silence replace the process.
const int ExitVendorStuck = 4;
var stuckWatch = new StuckFrameWatch(StuckFrameWatch.DefaultLimit);
do
{
    // The sampling boundary. The frame says the period that led up to it; a request that came in while we waited starts to count now.
    var framePeriod = cadence.PeriodMs;
    var period = cadence.ApplyPending();

    Value<IReadOnlyList<GpuSensorReading>> gpus;
    try
    {
        gpus = sampler.Sample();
    }
    catch (Exception ex) when (ex is not OutOfMemoryException)
    {
        stderr.WriteLine("sensorhost reading failed: " + ex.GetType().Name);
        gpus = Value.Failed<IReadOnlyList<GpuSensorReading>>("sensorhost", "reading the GPU sensors failed (" + ex.GetType().Name + ")");
    }

    // The time of the base reading is taken here, before the detail read: a slow detail read must not make the base sensors look newer.
    var frameUs = MonotonicClock.NowMicroseconds();

    // The GPU detail (SPEC-1208 3.3): only while the app asked for one GPU, only that GPU, and at most every two seconds even when frames
    // come every second.
    GpuDetailReading? detail = null;
    var wanted = detailTarget.Current;
    if (wanted is null)
    {
        lastDetailId = null;
    }
    else
    {
        var nowMs = Environment.TickCount64;
        var changed = !string.Equals(wanted, lastDetailId, StringComparison.Ordinal);
        if (changed || nowMs - lastDetailAtMs >= DetailMinGapMs)
        {
            var sinceLast = changed ? 0 : (int)Math.Min(nowMs - lastDetailAtMs, 60_000);
            if (detailHung)
            {
                detail = GpuDetailMapper.Unavailable(wanted, sampler.ProviderFor(wanted), ValueStatus.Timeout, "sensorhost", "an earlier detail read did not finish; this host reads no more detail", MonotonicClock.NowMicroseconds(), sinceLast);
            }
            else
            {
                var target = wanted;
                var read = Task.Run(() =>
                {
                    try
                    {
                        return sampler.ReadDetail(target, sinceLast);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        stderr.WriteLine("sensorhost detail failed: " + ex.GetType().Name);
                        return GpuDetailMapper.Unavailable(target, sampler.ProviderFor(target), ValueStatus.Error, "sensorhost", "reading the GPU detail failed (" + ex.GetType().Name + ")", MonotonicClock.NowMicroseconds(), sinceLast);
                    }
                });
                if (read.Wait(DetailWaitMs))
                {
                    detail = read.Result;
                }
                else
                {
                    detailHung = true;
                    stderr.WriteLine("sensorhost detail read did not finish in " + DetailWaitMs + " ms");
                    detail = GpuDetailMapper.Unavailable(target, sampler.ProviderFor(target), ValueStatus.Timeout, "sensorhost", "the detail read did not finish in time", MonotonicClock.NowMicroseconds(), sinceLast);
                }
            }

            lastDetailId = wanted;
            lastDetailAtMs = nowMs;
        }
    }

    if (stuckWatch.EndOfFrame(detailHung, sampler.VendorRefusals))
    {
        stderr.WriteLine("sensorhost the vendor library is still held by the hung detail read after " + stuckWatch.Limit + " frames; ending so that the app starts a new host");
        Environment.Exit(ExitVendorStuck);
    }

    sequence++;
    var frame = new SensorFrame(
        SensorFrame.CurrentSchemaVersion,
        DateTime.UtcNow,
        gpus,
        generation,
        sequence,
        framePeriod,
        frameUs,
        detail);
    output.WriteLine(PcMieruJson.Serialize(frame));
    if (once)
    {
        break;
    }

    // A fixed cadence: a slow reading does not push every later frame back.
    next += period;
    var wait = next - Environment.TickCount64;
    if (wait > 0)
    {
        Thread.Sleep((int)wait);
    }
    else
    {
        next = Environment.TickCount64;
    }
}
while (true);

return 0;
