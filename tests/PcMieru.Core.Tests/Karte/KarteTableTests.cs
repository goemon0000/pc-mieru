using System.Reflection;
using System.Runtime.Loader;
using PcMieru.Core.Karte;
using PcMieru.Core.Resale;
using PcMieru.TestSupport;

namespace PcMieru.Core.Tests.Karte;

/// <summary>The monthly table: what a month shows, where a line ends, and that nothing is filled in.</summary>
public class KarteTableTests
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.CreateCustomTimeZone("test+9", TimeSpan.FromHours(9), "test+9", "test+9");

    // The texts are registered with the services.
    static KarteTableTests() => PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }).Dispose();

    private static DateTimeOffset At(int year, int month, int day, int hour = 3) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    private static KarteTable Build(params KarteDocument[] records) => KarteTable.Build(records, Tokyo);

    private static KarteRowKind[] Kinds(KarteLine line) => [.. line.Rows.Select(r => r.Kind)];

    private static KarteDocument ListNotRead(DateTimeOffset time)
    {
        var record = KarteSamples.Record(time);
        return record with { Condition = record.Condition with { Storage = KarteSamples.None<ConditionStorage[]>() }, GpuSensors = KarteSamples.None<KarteGpu[]>() };
    }

    private static ulong Gigabytes(KarteRow row) => (ulong)(row.WrittenSince!.Value / 1_000_000_000);

    [Fact]
    public void The_last_record_of_a_month_stands_for_it_and_the_growth_is_from_the_month_before()
    {
        var table = Build(
            KarteSamples.Record(At(2026, 7, 20), KarteSamples.Drive("Sample A", 130, 150)),
            KarteSamples.Record(At(2026, 6, 30), KarteSamples.Drive("Sample A", 110, 120)),
            KarteSamples.Record(At(2026, 6, 2), KarteSamples.Drive("Sample A", 100, 100)));

        var line = Assert.Single(table.Lines);
        Assert.Equal(["2026-06", "2026-07"], line.Rows.Select(r => r.From.ToString()));
        Assert.True(line.Rows[0].First);
        Assert.Null(line.Rows[0].WrittenSince);
        Assert.Equal(30UL, Gigabytes(line.Rows[1]));
        Assert.Null(line.Rows[1].Since);
        Assert.Equal((3, 2), (table.Records, table.Months));
        Assert.Equal(0, line.Ordinal);
        Assert.False(line.Estimated);
    }

    [Fact]
    public void A_month_begins_at_midnight_of_the_clock_of_this_pc()
    {
        // 2026-06-30 15:00 UTC is 2026-07-01 00:00 in Tokyo.
        var before = KarteSamples.Record(At(2026, 6, 30, 14), KarteSamples.Drive("Sample A", 100));
        var after = KarteSamples.Record(At(2026, 6, 30, 15), KarteSamples.Drive("Sample A", 101));

        Assert.Equal(["2026-06", "2026-07"], Build(before, after).Lines[0].Rows.Select(r => r.From.ToString()));
        Assert.Equal(["2026-06"], KarteTable.Build([before, after], TimeZoneInfo.Utc).Lines[0].Rows.Select(r => r.From.ToString()));
    }

    [Fact]
    public void Months_without_a_record_are_one_gap_and_the_growth_after_it_says_from_when()
    {
        var table = Build(
            KarteSamples.Record(At(2025, 11, 10), KarteSamples.Drive("Sample A", 100, 100)),
            KarteSamples.Record(At(2026, 2, 10), KarteSamples.Drive("Sample A", 300, 160)));

        var rows = table.Lines[0].Rows;
        Assert.Equal([KarteRowKind.Values, KarteRowKind.NoRecord, KarteRowKind.Values], rows.Select(r => r.Kind));
        Assert.Equal(("2025-12", "2026-01"), (rows[1].From.ToString(), rows[1].To.ToString()));
        Assert.Null(rows[1].WrittenSince);
        Assert.Null(rows[1].Drive);
        Assert.Equal(60UL, Gigabytes(rows[2]));
        Assert.Equal(At(2025, 11, 10), rows[2].Since);
        var cells = KarteText.Cells(table.Lines[0], rows[1], Language.En);
        Assert.Equal("no record", cells.Grown);
        Assert.All(cells.ToArray()[3..], cell => Assert.Equal("", cell));
    }

    [Theory]
    [InlineData(50L, 120L, 12L, KarteCounter.PowerOnHours)]
    [InlineData(120L, 50L, 12L, KarteCounter.DataWritten)]
    [InlineData(120L, 120L, 2L, KarteCounter.PowerCycles)]
    public void A_counter_that_goes_down_starts_a_new_line_and_the_fact_is_stated(long hours, long gigabytes, long cycles, KarteCounter counter)
    {
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100, 100, 10)),
            KarteSamples.Record(At(2026, 7, 10), KarteSamples.Drive("Sample A", hours, gigabytes, cycles)));

        Assert.Equal([1, 2], table.Lines.Select(l => l.Ordinal));
        Assert.Empty(table.Lines[0].Drops);
        Assert.Equal(counter, Assert.Single(table.Lines[1].Drops).Counter);
        Assert.True(table.Lines[1].Rows[0].First);
        Assert.All(table.Lines, line => Assert.Null(line.Rows[0].WrittenSince));
        var said = Assert.Single(KarteText.Drops(table, Language.En));
        Assert.Contains("Sample A #2", said, StringComparison.Ordinal);
        Assert.Contains("2026-07", said, StringComparison.Ordinal);
        Assert.Contains("is not known", said, StringComparison.Ordinal);
    }

    [Fact]
    public void A_drop_across_a_month_that_was_not_measured_is_still_seen()
    {
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100)),
            KarteSamples.Record(At(2026, 7, 10), KarteSamples.Unread("Sample A")),
            KarteSamples.Record(At(2026, 8, 10), KarteSamples.Drive("Sample A", 20)));

        Assert.Equal(2, table.Lines.Count);
        Assert.Equal(["2026-06", "2026-07"], table.Lines[0].Rows.Select(r => r.From.ToString()));
        Assert.Equal("20", table.Lines[1].Drops[0].To.ToString());
    }

    [Fact]
    public void Two_drives_of_one_model_are_matched_by_their_counters_whatever_their_order_and_the_table_says_it_is_an_estimate()
    {
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 1000, 900), KarteSamples.Drive("Sample A", 100, 90)),
            KarteSamples.Record(At(2026, 7, 10), KarteSamples.Drive("Sample A", 120, 95), KarteSamples.Drive("Sample A", 1020, 910)));

        Assert.Equal(2, table.Lines.Count);
        Assert.Equal([1, 2], table.Lines.Select(l => l.Ordinal));
        Assert.All(table.Lines, l => Assert.True(l.Estimated));
        Assert.All(table.Lines, l => Assert.Empty(l.Drops));
        Assert.Equal([10UL, 5UL], table.Lines.Select(l => Gigabytes(l.Rows[1])));
        Assert.Contains(KarteText.Notes(table, Language.Ja), n => n.Contains("推定", StringComparison.Ordinal));
    }

    [Fact]
    public void One_of_two_equal_drives_replaced_by_a_new_one_starts_its_own_line_and_the_other_goes_on()
    {
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 1000, 900), KarteSamples.Drive("Sample A", 500, 400)),
            KarteSamples.Record(At(2026, 7, 10), KarteSamples.Drive("Sample A", 1020, 910), KarteSamples.Drive("Sample A", 3, 1, 1)));

        Assert.Equal(3, table.Lines.Count);
        Assert.Equal([2, 1, 1], table.Lines.Select(l => l.Rows.Count));
        Assert.Equal([0, 0, 3], table.Lines.Select(l => l.Drops.Count));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_equal_drives_that_are_close_to_each_other_do_not_change_places(bool reversed)
    {
        // X and Y both ran for the 720 hours of the month. Crossed, no counter goes down either, and X would have run for 820 of them.
        ConditionStorage[] july = [KarteSamples.Drive("Sample A", 1720, 960), KarteSamples.Drive("Sample A", 1620, 910)];
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 1000, 900), KarteSamples.Drive("Sample A", 900, 850)),
            KarteSamples.Record(At(2026, 7, 10), reversed ? [july[1], july[0]] : july));

        Assert.Equal([60UL, 60UL], table.Lines.Select(l => Gigabytes(l.Rows[1])));
        Assert.All(table.Lines, l => Assert.True(l.Estimated));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_month_in_which_one_of_two_equal_drives_was_not_measured_does_not_mix_them_up(bool reversed)
    {
        ConditionStorage[] august = [KarteSamples.Drive("Sample A", 2440, 1020), KarteSamples.Drive("Sample A", 2340, 970)];
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 1000, 900), KarteSamples.Drive("Sample A", 900, 850)),
            KarteSamples.Record(At(2026, 7, 10), KarteSamples.Unread("Sample A"), KarteSamples.Drive("Sample A", 1620, 910)),
            KarteSamples.Record(At(2026, 8, 10), reversed ? [august[1], august[0]] : august));

        Assert.Equal(2, table.Lines.Count);
        Assert.Null(table.Lines[0].Rows[1].WrittenSince);
        Assert.Null(table.Lines[0].Rows[2].WrittenSince); // the month before was not measured, and nothing is filled in
        Assert.Equal("2440", table.Lines[0].Rows[2].Drive!.Health.Data!.PowerOnHours.Data.ToString());
        Assert.Equal([60UL, 60UL], table.Lines[1].Rows.Skip(1).Select(Gigabytes));
    }

    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(0, 2, 1)]
    [InlineData(1, 0, 2)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    public void Three_equal_drives_keep_their_lines_in_every_order(int first, int second, int third)
    {
        ConditionStorage Of(int i, int month) => KarteSamples.Drive("Sample A", 1000 - 50 * i + 720 * month, 900 - 30 * i + 60 * month);
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), Of(0, 0), Of(1, 0), Of(2, 0)),
            KarteSamples.Record(At(2026, 7, 10), Of(first, 1), Of(second, 1), Of(third, 1)),
            KarteSamples.Record(At(2026, 8, 10), Of(third, 2), Of(first, 2), Of(second, 2)));

        Assert.Equal(3, table.Lines.Count);
        Assert.All(table.Lines, l => Assert.Equal([60UL, 60UL], l.Rows.Skip(1).Select(Gigabytes)));
    }

    [Fact]
    public void A_crowd_of_equal_drives_goes_on_from_the_most_used_down()
    {
        ConditionStorage Of(int i, int month) => KarteSamples.Drive("Sample A", 1000 - 50 * i + 720 * month, 900 - 30 * i + 60 * month);
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), [.. Enumerable.Range(0, 8).Select(i => Of(i, 0))]),
            KarteSamples.Record(At(2026, 7, 10), [.. new[] { 3, 7, 0, 5, 1, 6, 2, 4 }.Select(i => Of(i, 1))]));

        Assert.Equal(8, table.Lines.Count);
        Assert.All(table.Lines, l => Assert.Equal(60UL, Gigabytes(l.Rows[1])));
    }

    [Fact]
    public void A_drive_whose_size_was_not_measured_is_the_one_of_its_model_when_there_is_only_one_size()
    {
        var asleep = KarteSamples.Unread("Sample A") with { CapacityBytes = KarteSamples.None<long>() };
        var one = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100, 100)), KarteSamples.Record(At(2026, 7, 10), asleep),
            KarteSamples.Record(At(2026, 8, 10), KarteSamples.Drive("Sample A", 140, 130)));
        var line = Assert.Single(one.Lines);
        Assert.Equal([KarteRowKind.Values, KarteRowKind.Values, KarteRowKind.Values], Kinds(line));
        Assert.Equal((0, false), (line.Ordinal, line.Estimated));

        // Two sizes: which of them it is cannot be told, and neither is called absent.
        var two = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100, size: 500_000_000_000), KarteSamples.Drive("Sample A", 100)),
            KarteSamples.Record(At(2026, 7, 10), asleep));
        Assert.Equal(3, two.Lines.Count);
        Assert.All(two.Lines.Take(2), l => Assert.Equal([KarteRowKind.Values, KarteRowKind.NotRead], Kinds(l)));
        Assert.Equal([KarteRowKind.Values], Kinds(two.Lines[2]));
    }

    [Fact]
    public void After_its_last_values_a_drive_or_gpu_shows_to_the_last_record_whether_it_is_missing_or_the_list_was_not_read()
    {
        var other = KarteSamples.Drive("Sample B", 5);
        var table = Build(
            KarteSamples.Record(At(2026, 1, 10), [KarteSamples.Drive("Sample A", 100), other], [KarteSamples.Gpu("Sample GPU")]),
            KarteSamples.Record(At(2026, 2, 10), other), KarteSamples.Record(At(2026, 3, 10), other),
            KarteSamples.Record(At(2026, 6, 10), other), ListNotRead(At(2026, 7, 10)));

        (KarteRowKind, string, string)[] expected =
        [
            (KarteRowKind.Values, "2026-01", "2026-01"), (KarteRowKind.Absent, "2026-02", "2026-03"), (KarteRowKind.NoRecord, "2026-04", "2026-05"),
            (KarteRowKind.Absent, "2026-06", "2026-06"), (KarteRowKind.NotRead, "2026-07", "2026-07"),
        ];
        Assert.Equal(["Sample A", "Sample B", "Sample GPU"], table.Lines.Select(l => l.Name));
        Assert.Equal(expected, table.Lines[0].Rows.Select(r => (r.Kind, r.From.ToString(), r.To.ToString())));
        Assert.Equal(expected, table.Lines[2].Rows.Select(r => (r.Kind, r.From.ToString(), r.To.ToString())));
        Assert.Equal(KarteRowKind.NotRead, table.Lines[1].Rows[^1].Kind);
        Assert.All(table.Lines[0].Rows.Skip(1), r => Assert.Null(r.WrittenSince));
    }

    [Fact]
    public void A_line_that_another_took_over_from_ends_and_a_drive_without_a_name_makes_the_others_unknown_not_absent()
    {
        var nameless = KarteSamples.Drive("Sample A", 7) with { Model = KarteSamples.None<string>() };
        var table = Build(
            KarteSamples.Record(At(2026, 5, 10), KarteSamples.Drive("Sample A", 100)),
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 3)),
            KarteSamples.Record(At(2026, 7, 10), nameless),
            KarteSamples.Record(At(2026, 8, 10), KarteSamples.Drive("Sample B", 5)));

        Assert.Equal([KarteRowKind.Values], Kinds(table.Lines[0]));
        Assert.Equal([KarteRowKind.Values, KarteRowKind.NotRead, KarteRowKind.Absent], Kinds(table.Lines[1]));
        Assert.Equal((null, 1), (table.Lines[2].Name, table.Lines[2].Rows.Count));
    }

    [Fact]
    public void Another_size_of_the_same_model_is_another_drive()
    {
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100, size: 500_000_000_000)),
            KarteSamples.Record(At(2026, 7, 10), KarteSamples.Drive("Sample A", 200, size: 1_000_000_000_000)));

        Assert.Equal([KarteRowKind.Values, KarteRowKind.Absent], Kinds(table.Lines[0]));
        Assert.Equal([KarteRowKind.Values], Kinds(table.Lines[1]));
        Assert.All(table.Lines, l => Assert.Empty(l.Drops));
    }

    [Fact]
    public void A_drive_that_is_missing_for_a_month_with_records_is_absent_not_a_month_without_a_record()
    {
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100)),
            KarteSamples.Record(At(2026, 7, 10), KarteSamples.Drive("Sample B", 5)),
            KarteSamples.Record(At(2026, 8, 10), KarteSamples.Drive("Sample A", 110)));

        Assert.Equal([KarteRowKind.Values, KarteRowKind.Absent, KarteRowKind.Values], table.Lines[0].Rows.Select(r => r.Kind));
    }

    [Fact]
    public void A_list_of_drives_that_was_not_read_is_not_called_absent()
    {
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100)), ListNotRead(At(2026, 7, 10)),
            KarteSamples.Record(At(2026, 8, 10), KarteSamples.Drive("Sample A", 110)));

        Assert.Equal(KarteRowKind.NotRead, table.Lines[0].Rows[1].Kind);
    }

    [Fact]
    public void A_record_whose_clock_cannot_be_right_is_left_out_and_counted()
    {
        var table = Build(
            KarteSamples.Record(At(2001, 1, 1), [KarteSamples.Drive("Sample A", 90)], [], trusted: false),
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100)));

        Assert.Equal((1, 1), (table.Records, table.ClockUntrusted));
        Assert.Equal("2026-06", Assert.Single(table.Lines[0].Rows).From.ToString());
        Assert.Contains(KarteText.Notes(table, Language.En), n => n.EndsWith(": 1", StringComparison.Ordinal));
    }

    [Fact]
    public void A_clock_set_back_within_reason_makes_a_drop_and_no_negative_growth()
    {
        // The second record was made later, with the clock a month back: by its time it comes first, and its counters are higher.
        var table = Build(
            KarteSamples.Record(At(2026, 7, 10), KarteSamples.Drive("Sample A", 100, 100)),
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 110, 105)));

        Assert.Equal(2, table.Lines.Count);
        Assert.Equal([KarteCounter.PowerOnHours, KarteCounter.DataWritten], table.Lines[1].Drops.Select(d => d.Counter));
        Assert.All(table.Lines.SelectMany(l => l.Rows), r => Assert.Null(r.WrittenSince));
    }

    [Fact]
    public void Nothing_and_one_record_are_said_instead_of_a_trend()
    {
        var none = Build();
        Assert.Empty(none.Lines);
        Assert.Equal(["まだ記録がありません。"], KarteText.Notes(none, Language.Ja));

        var one = Build(KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100)));
        Assert.Contains("There is only one record, so no change can be shown yet.", KarteText.Notes(one, Language.En));
        Assert.Equal("first record", KarteText.Cells(one.Lines[0], one.Lines[0].Rows[0], Language.En).Grown);

        var month = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Drive("Sample A", 100)),
            KarteSamples.Record(At(2026, 6, 11), KarteSamples.Drive("Sample A", 101)));
        Assert.Contains(KarteText.Notes(month, Language.En), n => n.StartsWith("There are records from only one month", StringComparison.Ordinal));
    }

    [Fact]
    public void What_was_not_measured_says_so_in_every_cell_and_a_warning_is_never_turned_into_a_verdict()
    {
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), KarteSamples.Unread("Sample A"), KarteSamples.Drive("Sample B", null, null, null, warning: 4)),
            KarteSamples.Record(At(2026, 7, 10), KarteSamples.Drive("Sample A", 5), KarteSamples.Drive("Sample B", 5)));

        var missing = Strings.Get("report.resale.missing", Language.Ja);
        Assert.Equal("測れず", missing);
        var a = KarteText.Cells(table.Lines[0], table.Lines[0].Rows[0], Language.Ja).ToArray();
        Assert.All(a[3..9], cell => Assert.Equal(missing, cell));
        Assert.Equal(missing, KarteText.Cells(table.Lines[0], table.Lines[0].Rows[1], Language.Ja).Grown);
        var b = KarteText.Cells(table.Lines[1], table.Lines[1].Rows[0], Language.Ja);
        Assert.Equal((missing, missing), (b.Total, b.Hours));
        Assert.Contains("4", b.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void A_gpu_has_its_own_line_with_the_temperature_and_the_fan_and_no_drive_columns()
    {
        var table = Build(
            KarteSamples.Record(At(2026, 6, 10), [], [KarteSamples.Gpu("Sample GPU", 51.5, 30, 1200), KarteSamples.Gpu("Sample GPU", 60, 0, null)]),
            KarteSamples.Record(At(2026, 7, 10), [], [KarteSamples.Gpu("Sample GPU", 50, null, null)]));

        Assert.Equal(["GPU: Sample GPU #1", "GPU: Sample GPU #2"], table.Lines.Select(l => KarteText.Part(l, Language.En)));
        var first = KarteText.Cells(table.Lines[0], table.Lines[0].Rows[0], Language.En);
        Assert.Equal(("51.5 °C", "30% / 1200 rpm", KarteText.NotApplicable), (first.Temperature, first.Fan, first.Hours));
        Assert.Equal("0%", KarteText.Cells(table.Lines[1], table.Lines[1].Rows[0], Language.En).Fan); // a fan that stands still is a reading
        Assert.Equal("not measured", KarteText.Cells(table.Lines[0], table.Lines[0].Rows[1], Language.En).Fan);
    }

    [Fact]
    public void The_words_are_there_in_a_process_that_registered_nothing_else()
    {
        // A second copy of the assembly has string tables of its own. In this process another test may have filled them already.
        var context = new AssemblyLoadContext("karte", isCollectible: true);
        try
        {
            var text = context.LoadFromAssemblyPath(typeof(KarteText).Assembly.Location).GetType(typeof(KarteText).FullName!, true)!;
            Assert.NotSame(typeof(KarteText), text);
            object English(MethodInfo method, int parameter) => Enum.ToObject(method.GetParameters()[parameter].ParameterType, (int)Language.En);
            var fans = text.GetMethod(nameof(KarteText.FansNotRead))!;
            Assert.Equal(KarteText.FansNotRead(Language.En), fans.Invoke(null, [English(fans, 0)]));
            var missing = text.GetMethod("Missing", BindingFlags.NonPublic | BindingFlags.Static)!;
            Assert.Equal("not measured", missing.Invoke(null, [English(missing, 0)]));
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void No_text_of_the_table_gives_a_verdict_or_a_prediction()
    {
        string[] words = ["健康", "寿命", "正常", "良好", "異常", "危険", "診断", "healthy", "lifetime", "lifespan", "remaining life", "diagnos", "failure soon", "good condition"];
        foreach (var entry in KarteStrings.All)
        {
            Assert.DoesNotContain(words, w => entry.Ja.Contains(w, StringComparison.OrdinalIgnoreCase) || entry.En.Contains(w, StringComparison.OrdinalIgnoreCase));
        }
    }
}
