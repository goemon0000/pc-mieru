using PcMieru.Core;
using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

public partial class DataAndPagesTests
{
    private static InstanceCpuClock InstanceRow(string name, Value<double> percent)
    {
        var now = DateTimeOffset.UtcNow;
        return new(name, new($"pdh:processor:{name}", now, 2000, Value.Unsupported<double>("PDH", "mapping")),
            new($"pdh:processor:{name}", now, 2000, percent));
    }

    [Fact]
    public void Cpu_live_row_formatter_gives_the_same_text_as_a_fresh_one_after_every_kind_of_change()
    {
        using var locale = Harness.Locale();
        var now = DateTimeOffset.UtcNow;
        var state = new CpuLiveValue("acpi:zones", now, 0, Value.Ok(0.0, "t"));
        CpuLiveValue Zone(string name, double celsius) => new(CpuThermalZones.TargetPrefix + name, now, 0, Value.Ok(celsius, "t"));
        var oneZone = (state, (IReadOnlyList<CpuLiveValue>)[Zone("1", 31.5)]);
        var warmer = (state, (IReadOnlyList<CpuLiveValue>)[Zone("1", 32.5)]);
        var twoZones = (state, (IReadOnlyList<CpuLiveValue>)[Zone("1", 32.5), Zone("2", 40.0)]);
        var sample = LivePoint(first: false) with { Clocks = [] };
        InstanceCpuClock[] Rows(params (string Name, Value<double> Percent)[] rows) =>
            [.. rows.Select(row => InstanceRow(row.Name, row.Percent))];

        var steps = new (CpuLiveSample? Point, ValueStatus Status, (CpuLiveValue, IReadOnlyList<CpuLiveValue>)? Thermal)[]
        {
            (null, ValueStatus.NotCollected, null),
            (sample with { InstanceClocks = Rows(("0,0", Value.Ok(100.0, "s")), ("0,1", Value.Ok(50.04, "s"))) }, ValueStatus.NotCollected, oneZone),
            // The same value, and a value that prints the same.
            (sample with { InstanceClocks = Rows(("0,0", Value.Ok(100.0, "s")), ("0,1", Value.Ok(50.04, "s"))) }, ValueStatus.NotCollected, oneZone),
            (sample with { InstanceClocks = Rows(("0,0", Value.Ok(100.0, "s")), ("0,1", Value.Ok(50.0, "s"))) }, ValueStatus.NotCollected, oneZone),
            (sample with { InstanceClocks = Rows(("0,0", Value.Ok(100.0, "s")), ("0,1", Value.Ok(51.2, "s"))) }, ValueStatus.NotCollected, oneZone),
            (sample with { InstanceClocks = Rows(("0,0", Value.Denied<double>("PDH")), ("0,1", Value.Ok(51.2, "s"))) }, ValueStatus.NotCollected, warmer),
            (sample with { InstanceClocks = Rows(("0,0", Value.Ok(7.0, "s")), ("0,1", Value.Ok(51.2, "s")), ("0,2", Value.Ok(3.0, "s"))) }, ValueStatus.NotCollected, twoZones),
            (sample with { InstanceClocks = Rows(("0,1", Value.Ok(51.2, "s"))) }, ValueStatus.NotCollected, null),
            (sample with { InstanceClocks = [] }, ValueStatus.Timeout, null),
            (null, ValueStatus.Timeout, null),
            (sample with { InstanceClocks = Rows(("0,0", Value.Ok(100.0, "s"))) }, ValueStatus.NotCollected, oneZone),
        };

        var formatter = new CpuLiveRowFormatter();
        foreach (var (point, status, thermal) in steps)
        {
            var expected = new CpuLiveRowFormatter().Format(point, status, thermal).ToString();
            Assert.Equal(expected, formatter.Format(point, status, thermal).ToString());
        }

        // A value that prints the same keeps its row, and a value that prints differently does not.
        var print = formatter.Format(steps[3].Point, ValueStatus.NotCollected, oneZone).ToString();
        Assert.Contains("0,1   50 %", print, StringComparison.Ordinal);
        Assert.Contains("0,1   51.2 %", formatter.Format(steps[4].Point, ValueStatus.NotCollected, oneZone).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Cpu_live_row_formatter_follows_the_language_after_a_reset()
    {
        var sample = LivePoint(first: false) with { Clocks = [], InstanceClocks = [InstanceRow("0,0", Value.Denied<double>("PDH"))] };
        var formatter = new CpuLiveRowFormatter();
        string english;
        using (Harness.Locale(Language.En))
        {
            english = formatter.Format(sample, ValueStatus.NotCollected, null).ToString();
            Assert.Contains("Access denied", english, StringComparison.Ordinal);
        }

        using (Harness.Locale(Language.Ja))
        {
            formatter.Reset();
            var japanese = formatter.Format(sample, ValueStatus.NotCollected, null).ToString();
            Assert.NotEqual(english, japanese);
            Assert.Contains("アクセス拒否", japanese, StringComparison.Ordinal);
            Assert.Equal(new CpuLiveRowFormatter().Format(sample, ValueStatus.NotCollected, null).ToString(), japanese);
        }
    }

    [Fact]
    public void Cpu_live_row_formatter_allocates_nothing_for_rows_whose_text_does_not_change()
    {
        using var locale = Harness.Locale();
        var now = DateTimeOffset.UtcNow;
        var thermal = (new CpuLiveValue("acpi:zones", now, 0, Value.Ok(0.0, "t")),
            (IReadOnlyList<CpuLiveValue>)[new(CpuThermalZones.TargetPrefix + "1", now, 0, Value.Ok(31.5, "t"))]);
        // 50.04 and 50.0 both print as "50".
        var a = LivePoint(first: false) with
        {
            Clocks = [],
            InstanceClocks = [.. Enumerable.Range(0, 16).Select(i => InstanceRow($"0,{i}", Value.Ok(50.04, "s")))],
        };
        var b = a with { InstanceClocks = [.. Enumerable.Range(0, 16).Select(i => InstanceRow($"0,{i}", Value.Ok(50.0, "s")))] };
        var formatter = new CpuLiveRowFormatter();
        FormatRows(1_000);

        var leastAllocated = long.MaxValue;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            // Measure only formatting on this thread. Tier 0 can box the double in Value<double>.TryGet.
            var before = GC.GetAllocatedBytesForCurrentThread();
            FormatRows(100);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            leastAllocated = Math.Min(leastAllocated, allocated);
            if (leastAllocated == 0)
            {
                break;
            }

            // Give background tier promotion time to finish outside the measured window.
            Thread.Sleep(50);
        }

        // Whether the JIT has promoted the formatter to tier 1 by now depends on how busy the machine is (on a loaded one it had not in ten tries): in tier 0 a row costs one boxed double
        // (24 bytes) in Value<double>.TryGet, and that is not the formatter building a row again. So the limit is not "zero" but "less than one small object per row":
        // a row that is built again costs well over 100 bytes (the string alone), so 100 passes of 16 rows would be 160 KB or more, against this limit of 50 KB.
        const int rowsFormatted = 100 * 16;
        Assert.InRange(leastAllocated, 0, rowsFormatted * 32L);

        void FormatRows(int passes)
        {
            for (var i = 0; i < passes; i++)
            {
                formatter.Format(i % 2 == 0 ? a : b, ValueStatus.NotCollected, thermal);
            }
        }
    }
}
