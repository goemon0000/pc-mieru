using System.Globalization;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Gui;

internal enum PerfKind
{
    Cpu,
    Memory,
    Gpu,
    Disk,
    Network,
}

/// <summary>One thing the Performance page can show: the CPU, the memory, one GPU, one disk, one network adapter.</summary>
internal sealed record PerfPanel(PerfKind Kind, string DeviceId, string Name)
{
    /// <summary>"cpu", "memory", "gpu:1234": stable while the device exists, so the selection survives a refresh.</summary>
    public string Key => DeviceId.Length == 0 ? PerfMetrics.Argument(Kind) : PerfMetrics.Argument(Kind) + ":" + DeviceId;
}

/// <summary>One graph of a panel: what it is called, how many lines it has and how its axis works.</summary>
internal readonly record struct GraphSpec(string TitleKey, int Series, double? FixedMaximum, double AutoFloor, bool BytesAxis, string[] SeriesKeys);

/// <summary>One "caption: value" of the panel's fact list. A value that is missing is a grey dash with the reason as its tip.</summary>
internal readonly record struct StatLine(string Label, string Value, string? Tip, bool Dim);

/// <summary>
/// The facts that do not change second to second (CPU model, cache, memory slots), read once from the hardware model.
/// Every field keeps its own status, so a field the PC could not give shows why instead of a guess.
/// </summary>
internal sealed record PerfFacts(
    Value<string> CpuName,
    Value<int> PhysicalCores,
    Value<int> BaseClockMhz,
    Value<long> L1CacheBytes,
    Value<long> L2CacheBytes,
    Value<long> L3CacheBytes,
    Value<int> SlotsUsed,
    Value<int> SlotsTotal,
    Value<string> MemoryType,
    Value<int> MemorySpeedMtPerSec)
{
    private const string NotRead = "hardware";

    public static PerfFacts Empty { get; } = new(
        Value.NotCollected<string>(NotRead),
        Value.NotCollected<int>(NotRead),
        Value.NotCollected<int>(NotRead),
        Value.NotCollected<long>(NotRead),
        Value.NotCollected<long>(NotRead),
        Value.NotCollected<long>(NotRead),
        Value.NotCollected<int>(NotRead),
        Value.NotCollected<int>(NotRead),
        Value.NotCollected<string>(NotRead),
        Value.NotCollected<int>(NotRead));

    /// <summary>Reads the CPU facts from one hardware answer and the memory facts from another (each asked for its own category).</summary>
    public static PerfFacts From(HardwareInfo cpuInfo, HardwareInfo memoryInfo)
    {
        var memory = memoryInfo.Memory;
        var module = memory.TryGet(out var m) ? m.Modules.FirstOrDefault(x => x.ConfiguredSpeedMtPerSec.IsOk) ?? m.Modules.FirstOrDefault() : null;
        return new PerfFacts(
            Pick(cpuInfo.Cpu, c => c.Name),
            Pick(cpuInfo.Cpu, c => c.PhysicalCores),
            Pick(cpuInfo.Cpu, c => c.BaseClockMhz),
            Pick(cpuInfo.Cpu, c => c.L1CacheBytes),
            Pick(cpuInfo.Cpu, c => c.L2CacheBytes),
            Pick(cpuInfo.Cpu, c => c.L3CacheBytes),
            Pick(memory, x => x.SlotsUsed),
            Pick(memory, x => x.SlotsTotal),
            module is null ? Pick(memory, _ => Value.Unsupported<string>(memory.Source, "no module")) : module.Type.Map(t => t.ToString().ToUpperInvariant()),
            module is null ? Pick(memory, _ => Value.Unsupported<int>(memory.Source, "no module")) : module.ConfiguredSpeedMtPerSec);
    }

    /// <summary>A leaf of an outer value. When the outer value is missing, so is the leaf, for the same reason.</summary>
    private static Value<T> Pick<TOuter, T>(Value<TOuter> outer, Func<TOuter, Value<T>> leaf) =>
        outer.TryGet(out var o)
            ? leaf(o)
            : new Value<T>(default, outer.Status == ValueStatus.Ok ? ValueStatus.NotCollected : outer.Status, outer.Source, outer.Detail);
}

/// <summary>
/// What the Performance page shows, as plain functions of a snapshot: which panels exist, the number for each graph
/// line, the headline value and the fact list. No controls here, so all of it is tested without a window.
/// </summary>
internal static class PerfMetrics
{
    public static string Argument(PerfKind kind) => kind switch
    {
        PerfKind.Cpu => "cpu",
        PerfKind.Memory => "memory",
        PerfKind.Gpu => "gpu",
        PerfKind.Disk => "disk",
        _ => "network",
    };

    /// <summary>CPU, memory, then every GPU, disk and adapter that is up. Adapters that are down are not worth a panel.</summary>
    public static List<PerfPanel> Panels(SystemInfo system)
    {
        var panels = new List<PerfPanel>(4 + system.Gpus.Count + system.Disks.Count + system.Nics.Count)
        {
            new(PerfKind.Cpu, string.Empty, Strings.Get("gui.perf.cpu")),
            new(PerfKind.Memory, string.Empty, Strings.Get("gui.perf.memory")),
        };
        panels.AddRange(system.Gpus.Select(g => new PerfPanel(PerfKind.Gpu, g.Id, g.Name)));
        panels.AddRange(system.Disks.Select(d => new PerfPanel(PerfKind.Disk, d.Id, Strings.Format("gui.perf.disk", Fmt.Dict(("name", d.Name))))));
        panels.AddRange(system.Nics.Where(n => n.IsUp).Select(n => new PerfPanel(PerfKind.Network, n.Id, n.Name)));
        return panels;
    }

    /// <summary>
    /// One line for each list (GPU, disks, adapters) that is empty because it could not be read, with the status and the reason.
    /// A list that is empty and read fine ("there are none") gets no line.
    /// </summary>
    public static List<string> ListNotices(SystemInfo system)
    {
        var notices = new List<string>(3);
        Notice(notices, "gui.perf.list.gpu", system.Gpus.Count, system.GpusState);
        Notice(notices, "gui.perf.list.disks", system.Disks.Count, system.DisksState);
        Notice(notices, "gui.perf.list.nics", system.Nics.Count, system.NicsState);
        return notices;
    }

    private static void Notice(List<string> notices, string listKey, int count, Value<int> state)
    {
        if (ListStatus.ExplainsEmptyList(count, state))
        {
            notices.Add(Strings.Format("gui.perf.list.unread", Fmt.Dict(("list", Strings.Get(listKey)), ("status", ListStatus.Describe(state)))));
        }
    }

    public static GraphSpec[] Graphs(PerfKind kind) => kind switch
    {
        PerfKind.Cpu => [new("gui.perf.g.cpu", 1, 100, 1, false, [])],
        PerfKind.Memory => [new("gui.perf.g.memory", 1, 100, 1, false, [])],
        PerfKind.Gpu => [new("gui.perf.g.gpu", 1, 100, 1, false, []), new("gui.perf.g.gpumem", 1, 100, 1, false, [])],
        PerfKind.Disk => [new("gui.perf.g.diskactive", 1, 100, 1, false, []), new("gui.perf.g.diskrate", 2, null, 100 * 1024, true, ["gui.perf.read", "gui.perf.write"])],
        _ => [new("gui.perf.g.netrate", 2, null, 100 * 1024, true, ["gui.perf.send", "gui.perf.receive"])],
    };

    // Values in graph order. Resolve the selected device once per snapshot, even for a graph with two rates.
    public static (double Primary, double PrimaryOther, double Secondary, double SecondaryOther) GraphPoint(PerfPanel panel, SystemInfo system)
    {
        const double missing = double.NaN;
        switch (panel.Kind)
        {
            case PerfKind.Cpu:
                return (Number(system.Cpu.TotalPercent), missing, missing, missing);
            case PerfKind.Memory:
                return (system.Memory.TotalPhysicalBytes > 0
                    ? (system.Memory.TotalPhysicalBytes - system.Memory.AvailablePhysicalBytes) * 100.0 / system.Memory.TotalPhysicalBytes
                    : missing, missing, missing, missing);
            case PerfKind.Gpu when Find(system.Gpus, g => g.Id == panel.DeviceId) is { } gpu:
                var memory = gpu.DedicatedUsedBytes.TryGet(out var used) && gpu.DedicatedTotalBytes.TryGet(out var total) && total > 0
                    ? used * 100.0 / total : missing;
                return (Number(gpu.UtilizationPercent), missing, memory, missing);
            case PerfKind.Disk when Find(system.Disks, d => d.Id == panel.DeviceId) is { } disk:
                return (Number(disk.ActivePercent), missing, Number(disk.ReadBytesPerSec), Number(disk.WriteBytesPerSec));
            case PerfKind.Network when Find(system.Nics, n => n.Id == panel.DeviceId) is { } nic:
                return (Number(nic.SendBytesPerSec), Number(nic.ReceiveBytesPerSec), missing, missing);
            default:
                return (missing, missing, missing, missing);
        }
    }

    /// <summary>The short current value for the list on the left and the big number of the graph.</summary>
    public static string Headline(PerfPanel panel, SystemInfo system, NetworkUnit unit = NetworkUnit.AutoBits)
    {
        switch (panel.Kind)
        {
            case PerfKind.Cpu:
                return Fmt.Percent(system.Cpu.TotalPercent);
            case PerfKind.Memory:
                var total = Math.Max(1, system.Memory.TotalPhysicalBytes);
                var used = Math.Max(0, system.Memory.TotalPhysicalBytes - system.Memory.AvailablePhysicalBytes);
                return Fmt.Bytes(used) + " / " + Fmt.Bytes(system.Memory.TotalPhysicalBytes) + " (" + (used * 100.0 / total).ToString("0", CultureInfo.CurrentCulture) + " %)";
            case PerfKind.Gpu:
                return Find(system.Gpus, g => g.Id == panel.DeviceId) is { } gpu ? Fmt.Percent(gpu.UtilizationPercent) : Fmt.Dash;
            case PerfKind.Disk:
                return Find(system.Disks, d => d.Id == panel.DeviceId) is { } disk ? Fmt.Percent(disk.ActivePercent) : Fmt.Dash;
            default:
                if (Find(system.Nics, n => n.Id == panel.DeviceId) is not { } nic)
                {
                    return Fmt.Dash;
                }

                return Fmt.NetRate(nic.SendBytesPerSec, nic.ReceiveBytesPerSec, unit);
        }
    }

    /// <summary>The line under the panel's heading (the CPU model, the memory size). Empty when there is nothing to say.</summary>
    public static string Detail(PerfPanel panel, SystemInfo system, PerfFacts facts) => panel.Kind switch
    {
        PerfKind.Cpu => facts.CpuName.GetOr(string.Empty),
        PerfKind.Memory => Strings.Format("gui.perf.total", Fmt.Dict(("size", Fmt.Bytes(system.Memory.TotalPhysicalBytes)))),
        PerfKind.Network => Find(system.Nics, n => n.Id == panel.DeviceId) is { } nic && nic.LinkSpeedBitsPerSec.TryGet(out var bits)
            ? Strings.Format("gui.perf.link", Fmt.Dict(("speed", Speed(bits))))
            : string.Empty,
        _ => string.Empty,
    };

    public static List<StatLine> Stats(PerfPanel panel, Snapshot snapshot, PerfFacts facts, NetworkUnit unit = NetworkUnit.AutoBits)
    {
        var system = snapshot.System;
        var lines = new List<StatLine>(16);
        switch (panel.Kind)
        {
            case PerfKind.Cpu:
                lines.Add(Line("gui.perf.s.usage", system.Cpu.TotalPercent, v => UnitText.With("core.unit.percent", v.ToString("0.0", CultureInfo.CurrentCulture))));
                lines.Add(Line("gui.perf.s.speed", system.Cpu.CurrentMhz, Ghz));
                lines.Add(Line("gui.perf.s.cpupower", system.Cpu.PackagePowerWatts, Watts));
                lines.Add(Line("gui.perf.s.ac", system.Power.AcConnected, v => Strings.Get(v ? "gui.perf.s.ac.on" : "gui.perf.s.ac.off")));
                if (system.Power.BatteryPercent.IsOk)
                {
                    // A desktop has no battery: a permanent dash line would only be noise. A battery that is there but unreadable still shows.
                    lines.Add(Battery(system.Power));
                }

                lines.Add(Plain("gui.perf.s.logical", system.Cpu.LogicalProcessors.ToString(CultureInfo.CurrentCulture)));
                lines.Add(Line("gui.perf.s.cores", facts.PhysicalCores, v => v.ToString(CultureInfo.CurrentCulture)));
                lines.Add(Line("gui.perf.s.base", facts.BaseClockMhz, v => Ghz(v)));
                lines.Add(Line("gui.perf.s.l1", facts.L1CacheBytes, Fmt.Bytes));
                lines.Add(Line("gui.perf.s.l2", facts.L2CacheBytes, Fmt.Bytes));
                lines.Add(Line("gui.perf.s.l3", facts.L3CacheBytes, Fmt.Bytes));
                lines.Add(Plain("gui.perf.s.processes", snapshot.Processes.Count.ToString(CultureInfo.CurrentCulture)));
                lines.Add(Plain("gui.perf.s.uptime", Fmt.Uptime(system.UptimeSec)));
                break;
            case PerfKind.Memory:
                var memory = system.Memory;
                lines.Add(Plain("gui.perf.s.used", Fmt.Bytes(Math.Max(0, memory.TotalPhysicalBytes - memory.AvailablePhysicalBytes))));
                lines.Add(Plain("gui.perf.s.available", Fmt.Bytes(memory.AvailablePhysicalBytes)));
                lines.Add(Commit(memory));
                lines.Add(Line("gui.perf.s.cache", memory.CacheBytes, Fmt.Bytes));
                lines.Add(Line("gui.perf.s.paged", memory.PagedPoolBytes, Fmt.Bytes));
                lines.Add(Line("gui.perf.s.nonpaged", memory.NonPagedPoolBytes, Fmt.Bytes));
                lines.Add(Slots(facts));
                lines.Add(Line("gui.perf.s.memtype", facts.MemoryType, v => v));
                lines.Add(Line("gui.perf.s.memspeed", facts.MemorySpeedMtPerSec, v => UnitText.With("core.unit.mts", v.ToString(CultureInfo.CurrentCulture))));
                break;
            case PerfKind.Gpu:
                if (Find(system.Gpus, g => g.Id == panel.DeviceId) is not { } gpu)
                {
                    break;
                }

                lines.Add(Line("gui.perf.s.usage", gpu.UtilizationPercent, v => UnitText.With("core.unit.percent", v.ToString("0.0", CultureInfo.CurrentCulture))));
                lines.Add(Dedicated(gpu));
                lines.Add(Line("gui.perf.s.shared", gpu.SharedUsedBytes, Fmt.Bytes));
                lines.Add(Line("gui.perf.s.temp", gpu.TemperatureC, v => Strings.Format("gui.fmt.temp", Fmt.Dict(("value", v.ToString("0", CultureInfo.CurrentCulture))))));
                lines.Add(GpuPower(gpu.PowerWatts));
                lines.Add(Line("gui.perf.s.fan", gpu.FanPercent, v => UnitText.With("core.unit.percent", v.ToString("0", CultureInfo.CurrentCulture))));
                lines.Add(Line("gui.perf.s.clock", gpu.ClockMhz, v => UnitText.With("core.unit.mhz", v.ToString("0", CultureInfo.CurrentCulture))));
                lines.Add(Line("gui.perf.s.limit", gpu.LimitReasons, LimitReasonText));
                foreach (var engine in gpu.Engines.OrderBy(e => e.Type, StringComparer.OrdinalIgnoreCase).Take(MaxEngines))
                {
                    lines.Add(new StatLine(
                        Strings.Format("gui.perf.s.engine", Fmt.Dict(("type", engine.Type))),
                        engine.Percent.TryGet(out var p) ? UnitText.With("core.unit.percent", p.ToString("0.0", CultureInfo.CurrentCulture)) : Fmt.Dash,
                        engine.Percent.IsOk ? SourceTip(engine.Percent) : Fmt.MissingTip(engine.Percent),
                        !engine.Percent.IsOk));
                }

                break;
            case PerfKind.Disk:
                if (Find(system.Disks, d => d.Id == panel.DeviceId) is not { } disk)
                {
                    break;
                }

                lines.Add(Line("gui.perf.s.active", disk.ActivePercent, v => UnitText.With("core.unit.percent", v.ToString("0.0", CultureInfo.CurrentCulture))));
                lines.Add(Line("gui.perf.s.read", disk.ReadBytesPerSec, v => Fmt.BytesPerSecond((long)Math.Max(0, v))));
                lines.Add(Line("gui.perf.s.write", disk.WriteBytesPerSec, v => Fmt.BytesPerSecond((long)Math.Max(0, v))));
                lines.Add(Line("gui.perf.s.response", disk.ResponseTimeMs, v => UnitText.With("core.unit.ms", v.ToString("0.0", CultureInfo.CurrentCulture))));
                break;
            default:
                var found = Find(system.Nics, n => n.Id == panel.DeviceId);
                lines.Add(found is null ? Plain("gui.perf.s.send", Fmt.Dash) : Line("gui.perf.s.send", found.SendBytesPerSec, v => Fmt.NetRate(v, unit)));
                lines.Add(found is null ? Plain("gui.perf.s.receive", Fmt.Dash) : Line("gui.perf.s.receive", found.ReceiveBytesPerSec, v => Fmt.NetRate(v, unit)));
                lines.Add(found is null ? Plain("gui.perf.s.link", Fmt.Dash) : Line("gui.perf.s.link", found.LinkSpeedBitsPerSec, Speed));
                lines.Add(Plain("gui.perf.s.state", Strings.Get(found is { IsUp: true } ? "gui.perf.s.up" : "gui.perf.s.down")));
                break;
        }

        return lines;
    }

    /// <summary>The most facts one panel can list (GPU: eight values plus the engines). The page keeps this many caption/value pairs.</summary>
    public const int MaxStats = 24;

    private const int MaxEngines = 12;

    /// <summary>A length of time for a person: seconds up to two minutes ("60 s", "0.5 s"), minutes after ("5 min").</summary>
    public static string Span(double seconds) => seconds < 120
        ? Strings.Format("gui.perf.span.sec", Fmt.Dict(("n", seconds.ToString("0.#", CultureInfo.CurrentCulture))))
        : Strings.Format("gui.perf.span.min", Fmt.Dict(("n", (seconds / 60).ToString("0.#", CultureInfo.CurrentCulture))));

    /// <summary>How far back the left edge of a graph is: the number of readings it holds times the time between them.</summary>
    public static double HistorySeconds(int intervalMs) => SnapshotPump.HistoryLength * Math.Max(intervalMs, 0) / 1000.0;

    public static string Ghz(double mhz) => UnitText.With("core.unit.ghz", (mhz / 1000).ToString("0.00", CultureInfo.CurrentCulture));

    /// <summary>The adapter's negotiated link speed ("1 Gbps"). What the adapter agreed with the other end, not a measurement.</summary>
    public static string Speed(long bitsPerSecond) => bitsPerSecond switch
    {
        >= 1_000_000_000 => UnitText.With("core.unit.bitrate.gbps", (bitsPerSecond / 1e9).ToString("0.##", CultureInfo.CurrentCulture)),
        >= 1_000_000 => UnitText.With("core.unit.bitrate.mbps", (bitsPerSecond / 1e6).ToString("0.##", CultureInfo.CurrentCulture)),
        _ => UnitText.With("core.unit.link.kbps", (bitsPerSecond / 1e3).ToString("0.##", CultureInfo.CurrentCulture)),
    };

    private static double Number(Value<double> value) => value.TryGet(out var v) ? v : double.NaN;

    private static T? Find<T>(IReadOnlyList<T> items, Func<T, bool> match)
        where T : class
    {
        foreach (var item in items)
        {
            if (match(item))
            {
                return item;
            }
        }

        return null;
    }

    private static string SourceTip<T>(Value<T> value) =>
        string.IsNullOrWhiteSpace(value.Source) ? string.Empty : Strings.Format("gui.common.na.source", Fmt.Dict(("source", value.Source)));

    private static StatLine Plain(string labelKey, string value) => new(Strings.Get(labelKey), value, null, false);

    private static StatLine Line<T>(string labelKey, Value<T> value, Func<T, string> format) =>
        value.TryGet(out var v)
            ? new StatLine(Strings.Get(labelKey), format(v), SourceTip(value), false)
            : new StatLine(Strings.Get(labelKey), Fmt.Dash, Fmt.MissingTip(value), true);

    /// <summary>
    /// A measured power (NVIDIA, an AMD board total) is a plain line. What the AMD driver reports as "GPU power" is only shown here,
    /// in the GPU's own fact list (never in the list on the left or the headline), with its caption saying so and the note as the tip.
    /// </summary>
    private static StatLine GpuPower(Value<double> power)
    {
        if (!GpuPowerSource.IsDriverReport(power))
        {
            return Line("gui.perf.s.power", power, Watts);
        }

        return new StatLine(
            Strings.Get("gui.perf.s.power.driver"),
            Watts(power.Data),
            Strings.Get("gui.perf.s.power.driver.tip") + " " + SourceTip(power),
            false);
    }

    private static string Watts(double value) => UnitText.With("core.unit.w", value.ToString("0.0", CultureInfo.CurrentCulture));

    /// <summary>
    /// The driver's clocks event reasons in words. Only the bits the driver documents get a name; a bit nobody has named is "other", and no
    /// reason is ever worked out from a temperature or a power figure. 0 is a real answer ("nothing is holding the clocks back").
    /// </summary>
    internal static string LimitReasonText(ulong mask)
    {
        var names = new List<string>(4);
        foreach (var id in ClocksEventReasons.Ids(mask))
        {
            names.Add(Strings.Get("gui.perf.reason." + id));
        }

        if (ClocksEventReasons.HasUnknown(mask))
        {
            names.Add(Strings.Get("gui.perf.reason.other"));
        }

        return names.Count == 0 ? Strings.Get("gui.perf.reason.none") : string.Join(", ", names);
    }

    private static StatLine Battery(PowerInfo power)
    {
        var label = Strings.Get("gui.perf.s.battery");
        var percent = UnitText.With("core.unit.percent", power.BatteryPercent.Data.ToString("0", CultureInfo.CurrentCulture));
        var text = power.BatteryState.TryGet(out var state)
            ? percent + " (" + Strings.Get(state switch
            {
                "charging" => "gui.perf.s.battery.charging",
                "plugged in" => "gui.perf.s.battery.plugged",
                "on battery" => "gui.perf.s.battery.discharging",
                _ => "gui.perf.s.battery.unknown",
            }) + ")"
            : percent;
        return new StatLine(label, text, SourceTip(power.BatteryPercent), false);
    }

    private static StatLine Commit(MemoryInfo memory)
    {
        var label = Strings.Get("gui.perf.s.commit");
        if (memory.CommitTotalBytes.TryGet(out var total) && memory.CommitLimitBytes.TryGet(out var limit))
        {
            return new StatLine(label, Fmt.Bytes(total) + " / " + Fmt.Bytes(limit), SourceTip(memory.CommitTotalBytes), false);
        }

        var missing = memory.CommitTotalBytes.IsOk ? memory.CommitLimitBytes : memory.CommitTotalBytes;
        return new StatLine(label, Fmt.Dash, Fmt.MissingTip(missing), true);
    }

    private static StatLine Dedicated(GpuInfo gpu)
    {
        var label = Strings.Get("gui.perf.s.dedicated");
        if (gpu.DedicatedUsedBytes.TryGet(out var used) && gpu.DedicatedTotalBytes.TryGet(out var total))
        {
            return new StatLine(label, Fmt.Bytes(used) + " / " + Fmt.Bytes(total), SourceTip(gpu.DedicatedUsedBytes), false);
        }

        var missing = gpu.DedicatedUsedBytes.IsOk ? gpu.DedicatedTotalBytes : gpu.DedicatedUsedBytes;
        return new StatLine(label, Fmt.Dash, Fmt.MissingTip(missing), true);
    }

    private static StatLine Slots(PerfFacts facts)
    {
        var label = Strings.Get("gui.perf.s.slots");
        if (facts.SlotsUsed.TryGet(out var used) && facts.SlotsTotal.TryGet(out var total))
        {
            return new StatLine(label, used.ToString(CultureInfo.CurrentCulture) + " / " + total.ToString(CultureInfo.CurrentCulture), SourceTip(facts.SlotsTotal), false);
        }

        var missing = facts.SlotsUsed.IsOk ? facts.SlotsTotal : facts.SlotsUsed;
        return new StatLine(label, Fmt.Dash, Fmt.MissingTip(missing), true);
    }
}
