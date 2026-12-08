using System.Globalization;
using System.Runtime.Intrinsics.X86;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Smbios;
using static PcMieru.Core.Hardware.Model.StaticPartField;

namespace PcMieru.Core.Hardware.Collectors;

internal static class CpuStaticDetails
{
    private const string Topology = CpuTopology.Source;
    private const string Cache = Topology + ":RelationCache";
    private const string Firmware = "smbios:type4";

    internal static StaticPartDetails Read(Value<SmbiosTable> firmware) =>
        Build(new CpuIdDetails((leaf, subleaf) => X86Base.IsSupported ? CpuIdRegisters.Read(leaf, subleaf) : null),
            CpuTopology.ReadDetails(), firmware, CpuIdDetails.ReadWindowsFeature, CpuIdDetails.ReadXState, CpuIdDetails.RuntimeSupports,
            CpuCollector.BaseClock());

    internal static StaticPartDetails Build(CpuIdDetails cpuid, Value<CpuTopology> topology, Value<SmbiosTable> firmware,
        Func<uint, Value<bool>> windowsFeature, Func<Value<ulong>> enabledXState, Func<string, bool> runtime, Value<int>? windowsNominal = null)
    {
        var fields = new List<StaticPartField>();
        var sections = new List<StaticPartSection>(cpuid.Instructions(windowsFeature, enabledXState, runtime));
        var topo = topology.Data;
        var singlePackage = topo?.Packages == 1;
        cpuid.AddIdentity(fields, singlePackage);
        cpuid.AddFrequencies(fields, singlePackage);
        fields.Add(From("baseClockMhz", windowsNominal ?? Value.Unsupported<int>("registry:CentralProcessor\\0\\~MHz (nominal)", "not reported")));

        var type4 = firmware.Data?.OfType(4)
            .Where(t => t.U8(0x18) is not { } status || (status & 0x40) != 0).ToArray();
        var socket = singlePackage && type4?.Length == 1 ? type4[0] : null;
        fields.Add(From("socket", FirmwareValue(() => Probe.FirmwareText(Firmware, socket?.Str(0x04)))));
        fields.Add(From("smbiosMaxMhz", FirmwareValue(() => Positive(socket?.U16(0x14), Firmware))));
        fields.Add(From("smbiosExternalMhz", FirmwareValue(() => Positive(socket?.U16(0x12), Firmware))));
        fields.Add(From("packageCount", TopologyValue(() => Positive(topo?.Packages, Topology))));
        fields.Add(From("physicalCores", TopologyValue(() => Positive(topo?.PhysicalCores, Topology))));
        fields.Add(From("logicalProcessors", TopologyValue(() => Positive(topo?.LogicalProcessors, Topology))));
        fields.Add(From("smtCores", TopologyValue(() => topo?.PhysicalCores > 0
            ? Value.Ok(topo.SmtCores, Topology) : Value.Unsupported<int>(Topology, "not reported"))));
        fields.Add(From("processorGroups", TopologyValue(() => Positive(topo?.ProcessorGroups, Topology))));
        fields.Add(From("efficiencyClasses", TopologyValue(() => Probe.Text(Topology, topo?.CoresByEfficiencyClass.Count > 0
            ? string.Join(", ", topo.CoresByEfficiencyClass.Select(c => FormattableString.Invariant($"{c.Key}: {c.Value}")))
            : null))));
        sections.Add(new("topology", "cpuTopology", TopologyRows(topology)));

        IReadOnlyList<CpuIdDetails.ReportedCache>? cpuidCaches = null;
        foreach (var (level, type, key) in CacheKinds)
        {
            var instances = topo?.CacheInstances?.Where(c => c.Level == level && (type is null || c.Type == type)).ToArray() ?? [];
            var rows = new List<StaticPartField>();
            if (instances.Length == 0)
            {
                var geometry = topology.IsOk && singlePackage ? cpuidCaches ??= cpuid.ReadCacheGeometry() : [];
                var fallback = geometry.Where(c => c.Level == level && (type is null || c.Type == type)).Take(2).ToArray();
                rows.Add(From("cacheSizeBytes", fallback.Length == 1
                    ? Value.Ok(fallback[0].SizeBytes, fallback[0].Source) : MissingCache<long>()));
                rows.Add(From("cacheLineBytes", fallback.Length == 1
                    ? Value.Ok(fallback[0].LineBytes, fallback[0].Source) : MissingCache<int>()));
                rows.Add(From("cacheSharing", MissingCache<string>()));
            }

            for (var i = 0; i < instances.Length; i++)
            {
                var instance = instances[i];
                var suffix = instances.Length == 1 ? "" : $" #{(i + 1).ToString(CultureInfo.InvariantCulture)}";
                rows.Add(From("cacheSizeBytes" + suffix, instance.SizeBytes > 0
                    ? Value.Ok(instance.SizeBytes, Cache) : Value.Unsupported<long>(Cache, "not reported")));
                rows.Add(From("cacheLineBytes" + suffix, Positive(instance.LineBytes, Cache)));
                rows.Add(From("cacheSharing" + suffix, Probe.Text(Cache, FormatAffinities(instance.Affinities))));
            }

            fields.Add(From(key + "Bytes", instances.Length > 0 && instances.All(c => c.SizeBytes > 0)
                ? Value.Ok(instances.Sum(c => c.SizeBytes), Cache) : MissingCache<long>()));
            sections.Add(new(key, key, rows));
        }

        return new(fields, sections);

        Value<T> TopologyValue<T>(Func<Value<T>> present) =>
            topology.IsOk ? present() : Value.Missing<T>(topology.Status, Topology, topology.Detail);
        Value<T> MissingCache<T>() => TopologyValue(() => Value.Unsupported<T>(Cache, "Windows did not report this cache"));
        Value<T> FirmwareValue<T>(Func<Value<T>> present) => !firmware.IsOk
            ? Value.Missing<T>(firmware.Status, Firmware, firmware.Detail)
            : socket is null ? Value.Unsupported<T>(Firmware, "no unambiguous Type 4 socket mapping") : present();
    }

    private static readonly (int Level, int? Type, string Key)[] CacheKinds =
    [
        (1, 2, "l1Data"),
        (1, 1, "l1Instruction"),
        (2, null, "l2Static"),
        (3, null, "l3Static"),
    ];

    private static List<StaticPartField> TopologyRows(Value<CpuTopology> topology)
    {
        var rows = new List<StaticPartField>();
        var groups = topology.Data?.GroupInfos ?? [];
        var cores = topology.Data?.CoreAffinities;
        if (groups.Count == 0)
        {
            rows.Add(From("groupLogicalCpus", Missing()));
        }

        foreach (var group in groups)
        {
            rows.Add(From($"groupLogicalCpus #{group.Group.ToString(CultureInfo.InvariantCulture)}",
                Probe.Text(Topology, FormatAffinities([new GroupAffinity(group.Group, group.ActiveMask)]))));
        }

        if (cores is not { Count: > 0 })
        {
            rows.Add(From("coreLogicalCpus", Missing()));
        }
        else
        {
            for (var i = 0; i < cores.Count; i++)
            {
                var suffix = $" #{(i + 1).ToString(CultureInfo.InvariantCulture)}";
                var scope = FormatAffinities(cores[i].Affinities);
                rows.Add(From("coreLogicalCpus" + suffix, Probe.Text(Topology, scope)));
                rows.Add(From("efficiencyClass" + suffix, scope is null
                    ? Value.Unsupported<int>(Topology, "no logical CPU mapping") : Value.Ok(cores[i].EfficiencyClass, Topology)));
            }
        }

        return rows;

        Value<string> Missing() => topology.IsOk ? Value.Unsupported<string>(Topology, "not reported")
            : Value.Missing<string>(topology.Status, Topology, topology.Detail);
    }

    // One range per contiguous run. Windows numbers logical processors within each group.
    private static string? FormatAffinities(IReadOnlyList<GroupAffinity> affinities)
    {
        if (affinities.Count == 0 || affinities.Any(a => a.Mask == 0))
        {
            return null;
        }

        var ranges = new List<string>();
        foreach (var affinity in affinities)
        {
            var mask = affinity.Mask;
            while (mask != 0)
            {
                var start = System.Numerics.BitOperations.TrailingZeroCount(mask);
                var length = System.Numerics.BitOperations.TrailingZeroCount(~(mask >> start));
                var prefix = FormattableString.Invariant($"{affinity.Group}:{start}");
                ranges.Add(length == 1 ? prefix : prefix + "-" + (start + length - 1).ToString(CultureInfo.InvariantCulture));
                mask &= length == 64 ? 0 : ~(((1UL << length) - 1) << start);
            }
        }

        return string.Join(", ", ranges);
    }

    private static Value<int> Positive(int? number, string source) =>
        number is > 0 ? Value.Ok(number.Value, source) : Value.Unsupported<int>(source, "not reported");
}
