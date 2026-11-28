using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PcMieru.Core;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.GpuTrial.Tests;

/// <summary>The trial's own monotonic clock (milliseconds since the first use), the one every log line and every comparison uses.</summary>
internal static class Mono
{
    private static readonly long Origin = Stopwatch.GetTimestamp();

    public static double Ms => Math.Round(Stopwatch.GetElapsedTime(Origin).TotalMilliseconds, 1);
}

/// <summary>
/// Where the logs go: <c>%TEMP%\pcmieru-gpu-trial\&lt;utc-stamp&gt;\&lt;test-name&gt;\</c>. The test-only variable <see cref="OverrideVariable"/> replaces
/// the part up to the stamp (tools/gpu-trial.ps1 sets it so the three parts of one trial share a folder). Nothing here is read by the product.
/// </summary>
internal static class TrialOutput
{
    public const string OverrideVariable = "PCMIERU_GPU_TRIAL_OUT";

    public static string Stamp { get; } = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    public static string Root { get; } = Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } custom
        ? custom
        : Path.Combine(Path.GetTempPath(), "pcmieru-gpu-trial", Stamp);

    public static string ForTest(string testName)
    {
        var safe = string.Concat(testName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var folder = Path.Combine(Root, safe);
        Directory.CreateDirectory(folder);
        return folder;
    }
}

/// <summary>The JSONL of events: one object per line with the kind, the UTC time and the monotonic time, then the fields. Safe from any thread, and silent after it is closed.</summary>
internal sealed class EventLog : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly Lock _gate = new();
    private bool _closed;

    public EventLog(string path) =>
        _writer = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };

    public void Write(string kind, params (string Key, object? Value)[] fields)
    {
        var record = new Dictionary<string, object?>(fields.Length + 3)
        {
            ["kind"] = kind,
            ["utc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["mono_ms"] = Mono.Ms,
        };
        foreach (var (key, value) in fields)
        {
            record[key] = Plain(value);
        }

        var line = JsonSerializer.Serialize(record);
        lock (_gate)
        {
            if (!_closed)
            {
                _writer.WriteLine(line);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            _writer.Dispose();
        }
    }

    private static object? Plain(object? value) => value switch
    {
        double d when !double.IsFinite(d) => null,
        float f when !float.IsFinite(f) => null,
        Enum e => e.ToString(),
        TimeSpan t => t.TotalMilliseconds,
        _ => value,
    };
}

/// <summary>One second of the log as far as the checks need it. NaN is a value that was not read.</summary>
internal readonly record struct SecondRow(double MonoMs, string Phase, double UtilPercent, double PowerW, double TempC);

/// <summary>
/// The idle band measured in the 10 s before the run. "No rise beyond the band" means no second of the window is above the highest idle
/// utilization plus <see cref="UtilMarginPoints"/> points or the highest idle power plus <see cref="PowerMarginW"/> W. A load of this check is
/// far above both; a desktop that moves is not, which is why the verdict of a rise is logged and the host judges the attribution.
/// </summary>
internal readonly record struct IdleBand(double MaxUtil, double MaxPower, int Seconds)
{
    public const double UtilMarginPoints = 10;

    public const double PowerMarginW = 25;

    public bool Allows(SecondRow row) => !(row.UtilPercent > MaxUtil + UtilMarginPoints) && !(row.PowerW > MaxPower + PowerMarginW);
}

/// <summary>
/// The per-second CSV (DESIGN-D 6 step 2). A thread of its own reads the card through the shared NVML binding once a second, from 10 s before the
/// run to 10 s after the stop; it never touches the product's temperature path, so a hung injected read cannot stop the log. A value that could not
/// be read is written as NA with its return code, and the columns that were NA are listed in the last one.
/// </summary>
internal sealed class SecondSampler : IDisposable
{
    private const string Header = "utc,mono_ms,read_ms,phase,device,nvml_index,temp_real_c,temp_real_code,temp_judged_c,temp_judged_state,batches_done,gfx_mhz,gfx_code,power_w,power_code,throttle_mask_hex,throttle_code,throttle_names,util_pct,util_code,missing";

    private readonly NvmlReader? _nvml;
    private readonly TrialTarget _target;
    private readonly TrialProbe _probe;
    private readonly EventLog _log;
    private readonly StreamWriter _csv;
    private readonly List<SecondRow> _rows = [];
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;

    public SecondSampler(TrialTarget target, string csvPath, TrialProbe probe, EventLog log)
    {
        _target = target;
        _probe = probe;
        _log = log;
        _nvml = NvmlReader.OpenShared(out _);
        _csv = new StreamWriter(new FileStream(csvPath, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
        _csv.WriteLine(Header);
    }

    public void Start()
    {
        if (_nvml is null)
        {
            _log.Write("sampler_unavailable", ("reason", "NVML is not available"));
            return;
        }

        _thread = new Thread(Loop) { IsBackground = true, Name = "PCMieru.GpuTrial.Sampler" };
        _thread.Start();
    }

    public IReadOnlyList<SecondRow> Rows()
    {
        lock (_gate)
        {
            return [.. _rows];
        }
    }

    public IdleBand Baseline()
    {
        var idle = Rows().Where(r => r.Phase == "idle_before").ToList();
        var util = idle.Where(r => !double.IsNaN(r.UtilPercent)).Select(r => r.UtilPercent).DefaultIfEmpty(0).Max();
        var power = idle.Where(r => !double.IsNaN(r.PowerW)).Select(r => r.PowerW).DefaultIfEmpty(0).Max();
        return new IdleBand(util, power, idle.Count);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread?.Join(TimeSpan.FromSeconds(3));
        lock (_gate)
        {
            _csv.Dispose();
        }
    }

    private void Loop()
    {
        var next = Stopwatch.GetTimestamp();
        while (!_stop.IsCancellationRequested)
        {
            Sample();
            next += Stopwatch.Frequency;
            var wait = TimeSpan.FromSeconds((next - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency);
            if (wait <= TimeSpan.Zero)
            {
                next = Stopwatch.GetTimestamp(); // a read that took longer than a second: no catching up
            }
            else
            {
                _stop.Token.WaitHandle.WaitOne(wait);
            }
        }
    }

    private void Sample()
    {
        var utc = DateTime.UtcNow;
        var started = Mono.Ms;
        NvmlLive? live = null;
        try
        {
            live = _nvml!.ReadLive(_target.NvmlIndex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Write("sampler_error", ("type", ex.GetType().Name));
        }

        var readMs = Math.Round(Mono.Ms - started, 1);
        var phase = _probe.Phase;
        var missing = new List<string>();
        string Cell(string name, VendorNumber? number, string format, out int code)
        {
            code = number?.Code ?? -99;
            if (number is { Ok: true } n)
            {
                return n.Number.ToString(format, CultureInfo.InvariantCulture);
            }

            missing.Add(name);
            return "NA";
        }

        var temp = Cell("temp_real", live?.TemperatureC, "0.0", out var tempCode);
        var gfx = Cell("gfx_mhz", live?.GraphicsMhz, "0", out var gfxCode);
        var power = Cell("power_w", live?.PowerW, "0.0", out var powerCode);
        var util = Cell("util_pct", live?.UtilizationPercent, "0", out var utilCode);
        string maskHex = "NA", names = "NA";
        var maskCode = live?.ClocksEventReasons.Code ?? -99;
        if (live is { ClocksEventReasons: { Code: 0 } mask })
        {
            maskHex = "0x" + mask.Bits.ToString("x", CultureInfo.InvariantCulture);
            names = string.Join('|', ClocksEventReasons.Ids(mask.Bits));
            if (ClocksEventReasons.HasUnknown(mask.Bits))
            {
                names += (names.Length > 0 ? "|" : string.Empty) + "other:0x" + (mask.Bits & ~ClocksEventReasons.Known).ToString("x", CultureInfo.InvariantCulture);
            }
        }
        else
        {
            missing.Add("throttle_mask");
        }

        var judged = _probe.LastJudged;
        var line = string.Join(
            ',',
            utc.ToString("O", CultureInfo.InvariantCulture),
            started.ToString("0.0", CultureInfo.InvariantCulture),
            readMs.ToString("0.0", CultureInfo.InvariantCulture),
            phase,
            '"' + _target.GpuName + '"',
            _target.NvmlIndex.ToString(CultureInfo.InvariantCulture),
            temp,
            tempCode.ToString(CultureInfo.InvariantCulture),
            double.IsNaN(judged.Celsius) ? "NA" : judged.Celsius.ToString("0.0", CultureInfo.InvariantCulture),
            judged.State,
            _probe.BatchesCompleted.ToString(CultureInfo.InvariantCulture),
            gfx,
            gfxCode.ToString(CultureInfo.InvariantCulture),
            power,
            powerCode.ToString(CultureInfo.InvariantCulture),
            maskHex,
            maskCode.ToString(CultureInfo.InvariantCulture),
            names,
            util,
            utilCode.ToString(CultureInfo.InvariantCulture),
            string.Join('|', missing));
        lock (_gate)
        {
            _rows.Add(new SecondRow(
                started,
                phase,
                live is { UtilizationPercent.Ok: true } u ? u.UtilizationPercent.Number : double.NaN,
                live is { PowerW.Ok: true } p ? p.PowerW.Number : double.NaN,
                live is { TemperatureC.Ok: true } t ? t.TemperatureC.Number : double.NaN));
            try
            {
                _csv.WriteLine(line);
            }
            catch (ObjectDisposedException)
            {
                // The log was closed while this second was being read.
            }
        }
    }
}
