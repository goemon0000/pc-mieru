using System.Globalization;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Gui;

/// <summary>
/// The live block of one GPU on the parts page (SPEC-1208 3.3 and 6): one row per field of <see cref="GpuDetailFields.Keys"/>, always in that
/// order, so a field the vendor library does not give keeps its place and says why. Every row carries its status, its unit (in the text) and
/// the time it was read (<see cref="PartsRow.Stamp"/>); the source and any note go to the line under the list. No UI in here.
/// </summary>
internal static class GpuLiveRows
{
    public const string KeyPrefix = "live.";

    /// <summary>True for the node of ONE GPU (<c>gpu.0</c>, <c>gpu.1</c>, ...): the category node <c>gpu</c> and static sections below an item are not.</summary>
    public static bool IsGpuItem(PartsNode node)
    {
        const string lead = "gpu.";
        var id = node.Id;
        if (!id.StartsWith(lead, StringComparison.Ordinal) || id.Length == lead.Length)
        {
            return false;
        }

        for (var i = lead.Length; i < id.Length; i++)
        {
            if (!char.IsAsciiDigit(id[i]))
            {
                return false;
            }
        }

        return node.Props is not null;
    }

    /// <summary>The adapter LUID and the PCI location of a GPU node, from its model values; each null unless that value was read.</summary>
    public static (string? Luid, string? PciLocation) Identity(PartsNode node)
    {
        string? luid = null;
        string? pci = null;
        if (node.Props is { } props)
        {
            if (props["luid"] is System.Text.Json.Nodes.JsonObject l && PartsModel.StatusOf(l) == ValueStatus.Ok)
            {
                luid = l["value"]?.GetValue<string>();
            }

            if (props["details"] is System.Text.Json.Nodes.JsonObject d
                && d["pciLocation"] is System.Text.Json.Nodes.JsonObject p && PartsModel.StatusOf(p) == ValueStatus.Ok)
            {
                pci = p["value"]?.GetValue<string>();
            }
        }

        return (luid, pci);
    }

    /// <summary>The rows for a sample, or the waiting rows when there is none (yet).</summary>
    public static List<PartsRow> Build(GpuDetailSample? sample)
    {
        var items = sample?.Items ?? GpuDetailFields.Missing(ValueStatus.NotCollected, "sensorhost", Strings.Get("gui.gpu.waiting"));
        var stamp = StampText(sample);
        var rows = new List<PartsRow>(items.Count);
        foreach (var item in items)
        {
            var ok = item.Status == ValueStatus.Ok;
            rows.Add(new PartsRow(
                KeyPrefix + item.Key,
                Strings.Get(GpuDetailStrings.LabelPrefix + item.Key),
                ok ? Text(item) : Fmt.Dash,
                item.Status,
                item.Source,
                item.Detail,
                false,
                ok ? stamp : null));
        }

        return rows;
    }

    /// <summary>A live row for a place that has no reader at all: every field is Unsupported with one reason.</summary>
    public static List<PartsRow> NoReader() =>
        Build(new GpuDetailSample(
            GpuDetailFields.Missing(ValueStatus.Unsupported, "sensorhost", Strings.Get("gui.gpu.noReader")),
            null, null, null, new HashSet<string>(StringComparer.Ordinal), false));

    /// <summary>The live rows while reading is switched off (minimized, asleep or paused): every field NotCollected with one reason, no stamp.</summary>
    public static List<PartsRow> Suspended() =>
        Build(new GpuDetailSample(
            GpuDetailFields.Missing(ValueStatus.NotCollected, "sensorhost", Strings.Get("gui.gpu.suspended")),
            null, null, null, new HashSet<string>(StringComparer.Ordinal), false));

    /// <summary>The line under the list for a live row that was read: where it came from, and what kind of value it is.</summary>
    public static string SourceLine(PartsRow row) =>
        string.IsNullOrWhiteSpace(row.Detail)
            ? HardwarePage.Origin(row)
            : Strings.Format("gui.gpu.srcNote", Fmt.Dict(("source", PartsModel.SourceText(row.Source)), ("note", row.Detail)));

    private static string? StampText(GpuDetailSample? sample)
    {
        if (sample?.CapturedAt is not { } at)
        {
            return null;
        }

        var time = at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        return sample.Delayed ? Strings.Format("gui.gpu.delayed", Fmt.Dict(("time", time))) : time;
    }

    private static string Text(GpuDetailItem item)
    {
        if (item.Unit == GpuDetailUnit.Text)
        {
            return string.IsNullOrEmpty(item.Text) ? Fmt.Dash : item.Text;
        }

        if (item.Number is not { } n || !double.IsFinite(n))
        {
            return Fmt.Dash;
        }

        var culture = CultureInfo.CurrentCulture;
        return item.Unit switch
        {
            GpuDetailUnit.Generation => Strings.Format("gui.gpu.u.gen", Fmt.Dict(("n", n.ToString("0", culture)))),
            GpuDetailUnit.Lanes => Strings.Format("gui.gpu.u.lanes", Fmt.Dict(("n", n.ToString("0", culture)))),
            GpuDetailUnit.Megahertz => UnitText.With("core.unit.mhz", n.ToString("0", culture)),
            GpuDetailUnit.Bytes => Fmt.Bytes((long)n),
            GpuDetailUnit.Percent => UnitText.With("core.unit.percent", n.ToString("0", culture)),
            GpuDetailUnit.Rpm => UnitText.With("core.unit.rpm", n.ToString("0", culture)),
            GpuDetailUnit.Watts => UnitText.With("core.unit.w", n.ToString("0.#", culture)),
            GpuDetailUnit.Celsius => UnitText.With("core.unit.celsius", n.ToString("0.#", culture)),
            _ => n.ToString("0.##", culture),
        };
    }
}
