using PcMieru.Core.Hardware.Collectors;

namespace PcMieru.Core.Collection;

internal static class CpuLiveRules
{
    internal const string ClockSource = @"PDH:\Processor Information(*)\% Processor Performance × Processor Frequency / 100";
    internal const string PowerSource = @"PDH:\Energy Meter(*)\Power (_PKG)";

    internal const string PerformanceSource = @"PDH:\Processor Information(*)\% Processor Performance";

    internal static int? ReadNominalMhz() =>
        CpuTopology.ReadDetails().TryGet(out var topology) && topology.Packages == 1 && !topology.IsHybrid
            && CpuCollector.BaseClock().TryGet(out var mhz) ? mhz : null;

    internal static Dictionary<string, PdhValue> UniqueValues(IReadOnlyList<PdhValue> rows) =>
        rows.GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);

    // The PerfLib example enumerates names but supplies no mapping from the node-local index
    // to a PROCESSOR_NUMBER. Matching name sets cannot establish that correspondence.
    // https://learn.microsoft.com/en-us/windows/win32/perfctrs/using-the-perflib-functions-to-consume-counter-data
    internal static Value<double> LogicalClockState(Value<double> state) => state.IsOk
        ? Value.Unsupported<double>(ClockSource, "mapping")
        : state;

    internal static InstanceCpuClock[] InstanceClocks(
        int? nominalMhz, IReadOnlyDictionary<string, PdhValue> previousFrequencies,
        IReadOnlyDictionary<string, PdhValue> frequencies, IReadOnlyDictionary<string, PdhValue> performance,
        Value<double> state, DateTimeOffset utc, double intervalMs)
    {
        if (frequencies.Count == 0 && performance.Count == 0)
        {
            return [];
        }

        return [.. frequencies.Keys.Union(performance.Keys, StringComparer.OrdinalIgnoreCase)
            .Where(name => !name.EndsWith("_Total", StringComparison.OrdinalIgnoreCase))
            .Select(name =>
            {
                var estimate = state.IsOk ? Estimate(name, nominalMhz, previousFrequencies, frequencies, performance, intervalMs) : state;
                var percent = intervalMs > 0 && performance.TryGetValue(name, out var row)
                    && row.IsValid && double.IsFinite(row.Value) && row.Value >= 0
                    ? Value.Ok(row.Value, PerformanceSource)
                    : state.IsOk ? Value.Failed<double>(PerformanceSource, "invalidSample")
                    : state with { Source = PerformanceSource };
                var target = "pdh:processor:" + name;
                return new InstanceCpuClock(name, new(target, utc, intervalMs, estimate, estimate.IsOk ? "estimated" : null),
                    new(target, utc, intervalMs, percent));
            })];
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
