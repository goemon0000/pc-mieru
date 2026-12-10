using System.Runtime.InteropServices;

namespace PcMieru.Core.Collection;

internal static class CpuLiveRules
{
    internal const string ClockSource = @"PDH:\Processor Information(*)\% Processor Performance × Processor Frequency / 100";
    internal const string PowerSource = @"PDH:\Energy Meter(*)\Power (_PKG)";

    internal const string PerformanceSource = @"PDH:\Processor Information(*)\% Processor Performance";

    internal static Dictionary<string, PdhValue> UniqueValues(IReadOnlyList<PdhValue> rows)
    {
        var unique = new Dictionary<string, PdhValue>(StringComparer.OrdinalIgnoreCase);
        UniqueValues(rows, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase), unique);
        return unique;
    }

    /// <summary>
    /// The same rule with buffers the caller keeps between samples: a name that appears once (ignoring case) is kept,
    /// in the order the rows came. <paramref name="counts"/> and <paramref name="unique"/> are cleared first.
    /// </summary>
    internal static void UniqueValues(IReadOnlyList<PdhValue> rows, Dictionary<string, int> counts, Dictionary<string, PdhValue> unique)
    {
        counts.Clear();
        unique.Clear();
        for (var i = 0; i < rows.Count; i++)
        {
            CollectionsMarshal.GetValueRefOrAddDefault(counts, rows[i].Name, out _)++;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (counts[row.Name] == 1)
            {
                unique.Add(row.Name, row);
            }
        }
    }

    // The PerfLib example enumerates names but supplies no mapping from the node-local index
    // to a PROCESSOR_NUMBER. Matching name sets cannot establish that correspondence.
    // https://learn.microsoft.com/en-us/windows/win32/perfctrs/using-the-perflib-functions-to-consume-counter-data
    internal static Value<double> LogicalClockState(Value<double> state) => state.IsOk
        ? Value.Unsupported<double>(ClockSource, "mapping")
        : state;

    internal static InstanceCpuClock[] InstanceClocks(
        Dictionary<string, PdhValue> performance,
        Value<double> state, DateTimeOffset utc, double intervalMs,
        IReadOnlyDictionary<string, string>? targets = null)
    {
        if (performance.Count == 0)
        {
            return [];
        }

        var wanted = 0;
        foreach (var row in performance.Values)
        {
            if (!row.Name.EndsWith("_Total", StringComparison.OrdinalIgnoreCase))
            {
                wanted++;
            }
        }

        var estimate = Value.Unsupported<double>(ClockSource, "mapping");
        var clocks = new InstanceCpuClock[wanted];
        var next = 0;
        foreach (var row in performance.Values)
        {
            if (row.Name.EndsWith("_Total", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var percent = state.IsOk && intervalMs > 0
                && row.IsValid && double.IsFinite(row.Value) && row.Value >= 0
                ? Value.Ok(row.Value, PerformanceSource)
                : state.IsOk ? Value.Failed<double>(PerformanceSource, "invalidSample")
                : state with { Source = PerformanceSource };
            // The target text of an instance does not change, so the session hands the same string every sample.
            var target = targets is not null && targets.TryGetValue(row.Name, out var known) ? known : "pdh:processor:" + row.Name;
            clocks[next++] = new InstanceCpuClock(row.Name, new(target, utc, intervalMs, estimate),
                new(target, utc, intervalMs, percent));
        }

        return clocks;
    }

    internal static Value<double> Estimate(
        string? name, int? nominalMhz, IReadOnlyDictionary<string, PdhValue> previousFrequencies,
        IReadOnlyDictionary<string, PdhValue> frequencies, IReadOnlyDictionary<string, PdhValue> performance, double intervalMs)
    {
        if (intervalMs <= 0 || !double.IsFinite(intervalMs))
        {
            return Value.NotCollected<double>(ClockSource, "baseline");
        }

        if (name is null)
        {
            return Value.Unsupported<double>(ClockSource, "mapping");
        }

        if (nominalMhz is not > 0 || !frequencies.TryGetValue(name, out var frequency)
            || !previousFrequencies.TryGetValue(name, out var previous))
        {
            return Value.Unsupported<double>(ClockSource, "nominal");
        }

        if (!frequency.IsValid || !previous.IsValid)
        {
            return Value.NotCollected<double>(ClockSource, "invalidSample");
        }

        if (frequency.Value != previous.Value || !double.IsFinite(frequency.Value) || Math.Abs(frequency.Value - nominalMhz.Value) > 1 || frequency.Value <= 0)
        {
            return Value.Unsupported<double>(ClockSource, "nominal");
        }

        if (!performance.TryGetValue(name, out var percent) || !percent.IsValid || !double.IsFinite(percent.Value) || percent.Value < 0)
        {
            return Value.NotCollected<double>(ClockSource, "invalidSample");
        }

        var mhz = (percent.Value / 100.0) * frequency.Value;
        return double.IsFinite(mhz)
            ? Value.Ok(mhz, ClockSource)
            : Value.NotCollected<double>(ClockSource, "invalidSample");
    }

    internal static Value<double> PackagePower(PackagePowerReading reading, double intervalMs) => reading.State switch
    {
        PackagePowerState.NoCounter => Value.Unsupported<double>(PowerSource, "counterMissing"),
        PackagePowerState.NoPackageInstance => Value.Unsupported<double>(PowerSource, "packageMissing"),
        _ when intervalMs <= 0 => Value.NotCollected<double>(PowerSource, "baseline"),
        PackagePowerState.Valid => Value.Ok(reading.Watts, PowerSource),
        _ => Value.NotCollected<double>(PowerSource, "invalidSample"),
    };
}
