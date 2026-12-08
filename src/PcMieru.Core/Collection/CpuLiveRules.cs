using System.Globalization;
using System.Runtime.InteropServices;
using PcMieru.Core.Hardware.Collectors;

namespace PcMieru.Core.Collection;

internal sealed record CpuLiveProcessor(LogicalCpu Cpu, ushort? NumaNode, int? NominalMhz);

internal static partial class CpuLiveRules
{
    internal const string ClockSource = @"PDH:\Processor Information(*)\% Processor Performance × Processor Frequency / 100";
    internal const string PowerSource = @"PDH:\Energy Meter(*)\Power (_PKG)";

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNumaProcessorNodeEx(in ProcessorNumber processor, out ushort node);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct ProcessorNumber(ushort group, byte number)
    {
        private readonly ushort _group = group;
        private readonly byte _number = number;
        private readonly byte _reserved = 0;
    }

    internal static CpuLiveProcessor[] ReadProcessors()
    {
        if (!CpuTopology.ReadDetails().TryGet(out var topology) || topology.GroupInfos.Count == 0)
        {
            return [];
        }

        var cpus = LogicalCpuMap.ReadVerified();
        var activeCount = topology.GroupInfos.Sum(group => group.ActiveProcessors);
        if (cpus.Count == 0 || cpus.Count != activeCount || cpus.Count != topology.LogicalProcessors
            || cpus.Select(cpu => (cpu.Group, cpu.Number)).Distinct().Count() != cpus.Count
            || cpus.Any(cpu => !topology.GroupInfos.Any(group => group.Group == cpu.Group && (group.ActiveMask & (1UL << cpu.Number)) != 0)))
        {
            return [];
        }

        // Processor Frequency's help describes MHz and warns that it need not reflect actual frequency.
        // Compare it to Windows' nominal (~MHz) independently. A machine-wide nominal is only usable
        // for one homogeneous socket. On other machines we have no verified per-processor nominal yet.
        int? nominal = topology.Packages == 1 && !topology.IsHybrid && CpuCollector.BaseClock().TryGet(out var mhz) ? mhz : null;
        return [.. cpus.Select(cpu => new CpuLiveProcessor(cpu,
            GetNumaProcessorNodeEx(new ProcessorNumber(cpu.Group, cpu.Number), out var node) && node != ushort.MaxValue ? node : null,
            nominal))];
    }

    internal static Dictionary<string, PdhValue> UniqueValues(IReadOnlyList<PdhValue> rows) =>
        rows.GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);

    // Processor Information help defines (NUMA node, index within the node). Use the ordered active
    // processor bits within each node's group, and require the entire node's name set to agree.
    // No ordering across groups of the same node is assumed.
    internal static Dictionary<LogicalCpu, string> MapInstances(IReadOnlyList<CpuLiveProcessor> processors, IEnumerable<string> names)
    {
        var instances = names.Where(name => !name.EndsWith("_Total", StringComparison.OrdinalIgnoreCase))
            .Select(name => (Name: name, Parts: name.Split(',')))
            .Where(item => item.Parts.Length == 2
                && ushort.TryParse(item.Parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out _)
                && int.TryParse(item.Parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .ToLookup(item => ushort.Parse(item.Parts[0], CultureInfo.InvariantCulture), item => item.Name);
        var result = new Dictionary<LogicalCpu, string>();
        if (processors.Any(processor => processor.NumaNode is null))
        {
            return result;
        }

        foreach (var node in processors.GroupBy(processor => processor.NumaNode!.Value))
        {
            var cpus = node.Select(processor => processor.Cpu).OrderBy(cpu => cpu.Number).ToArray();
            if (cpus.Any(cpu => cpu.Group != cpus[0].Group))
            {
                continue;
            }

            var expected = cpus.Select((_, index) => FormattableString.Invariant($"{node.Key},{index}")).ToArray();
            if (instances[node.Key].Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)))
            {
                for (var i = 0; i < cpus.Length; i++)
                {
                    result.Add(cpus[i], expected[i]);
                }
            }
        }

        return result;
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
