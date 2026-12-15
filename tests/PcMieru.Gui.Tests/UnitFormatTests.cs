using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace PcMieru.Gui.Tests;

/// <summary>
/// 0.8.0 unit 0-E: the unit symbols and the small patterns around a number come from the string table (core.unit.* and core.fmt.*), so a language can change them. Ja and En must read exactly
/// as before; the pseudo-locale and a synthetic third language (a German-like catalog made here, the shipped files are empty stubs) show that the screens follow the language.
/// </summary>
public class UnitFormatTests
{
    private static readonly DateTime LocalMoment = new(2026, 11, 22, 14, 5, 9, DateTimeKind.Local);

    private static IEnumerable<(string Name, string Actual, string Expected)> Table() =>
    [
        ("percent", Fmt.Percent(Value.Ok(12.34, "t")), "12.3 %"),
        ("percent zero", Fmt.Percent(Value.Ok(0.0, "t")), "0.0 %"),
        ("mhz", Fmt.Mhz(Value.Ok(2610.4, "t")), "2610 MHz"),
        ("bytes 0", Fmt.Bytes(0), "0 B"),
        ("bytes 1023", Fmt.Bytes(1023), "1023 B"),
        ("bytes KB", Fmt.Bytes(1536), "1.5 KB"),
        ("bytes MB", Fmt.Bytes(104_857_600), "100 MB"),
        ("bytes GB", Fmt.Bytes(4_617_089_843), "4.3 GB"),
        ("bytes TB", Fmt.Bytes(long.MaxValue), "8388608 TB"),
        ("megabytes zero", Fmt.Megabytes(0), "0 MB"),
        ("megabytes small", Fmt.Megabytes(94_371_840), "90.0 MB"),
        ("megabytes grouped", Fmt.Megabytes(6_815_744_000), "6,500 MB"),
        ("rate", Fmt.Rate(Value.Ok(1024.0, "t")), "1.0 KB/s"),
        ("rate negative", Fmt.Rate(Value.Ok(-5.0, "t")), "0 B/s"),
        ("rate sum", Fmt.Rate(Value.Ok(1024.0, "t"), Value.Ok(2048.0, "t")), "3.0 KB/s"),
        ("bytes per second", Fmt.BytesPerSecond(1536), "1.5 KB/s"),
        ("performance axis", PerformancePage.RateAxisText(1536.7), "1.5 KB/s"),
        ("net auto bits", Fmt.NetRate(5_000_000, NetworkUnit.AutoBits), "40.0 Mbps"),
        ("net auto bits zero", Fmt.NetRate(0, NetworkUnit.AutoBits), "0 bps"),
        ("net auto bits mega", Fmt.NetRate(125_000, NetworkUnit.AutoBits), "1.00 Mbps"),
        ("net auto bytes", Fmt.NetRate(5_000_000, NetworkUnit.AutoBytes), "5.00 MB/s"),
        ("net auto bytes kilo", Fmt.NetRate(1500, NetworkUnit.AutoBytes), "1.50 kB/s"),
        ("net fixed bits", Fmt.NetRate(5_000_000, NetworkUnit.FixedMegabits), "40.00 Mbps"),
        ("net fixed bytes", Fmt.NetRate(5_000_000, NetworkUnit.FixedMegabytes), "5.00 MB/s"),
        ("net fixed tiny", Fmt.NetRate(1, NetworkUnit.FixedMegabits), "<0.01 Mbps"),
        ("net fixed tiny bytes", Fmt.NetRate(1, NetworkUnit.FixedMegabytes), "<0.01 MB/s"),
        ("ghz", PerfMetrics.Ghz(2610), "2.61 GHz"),
        ("link giga", PerfMetrics.Speed(2_500_000_000), "2.5 Gbps"),
        ("link mega", PerfMetrics.Speed(100_000_000), "100 Mbps"),
        ("link kilo", PerfMetrics.Speed(500), "0.5 Kbps"),
        ("record celsius", RecordFormat.Value(62.4, "°C"), "62.4 °C"),
        ("record mhz", RecordFormat.Value(2610, "MHz"), "2,610 MHz"),
        ("record percent", RecordFormat.Value(12, "%"), "12 %"),
        ("record watts", RecordFormat.Value(65.5, "W"), "65.5 W"),
        ("record bytes", RecordFormat.Value(1.5e9, "B"), "1.4 GB"),
        ("record other unit", RecordFormat.Value(3.14159, "fps"), "3.14 fps"),
        ("record no unit", RecordFormat.Value(7, string.Empty), "7"),
        ("parts mts", PartsModel.Format("ratedSpeedMtPerSec", JsonValue.Create(5600)), "5600 MT/s"),
        ("parts volts", PartsModel.Format("configuredStaticMillivolts", JsonValue.Create(1100)), "1.10 V"),
        ("parts watts", PartsModel.Format("tdpWatts", JsonValue.Create(65.5)), "65.5 W"),
        ("parts watt-hours", PartsModel.Format("fullMilliwattHours", JsonValue.Create(45_000)), "45.0 Wh"),
        ("parts hertz", PartsModel.Format("refreshHz", JsonValue.Create(59.94)), "59.94 Hz"),
        ("parts millimetres", PartsModel.Format("widthMm", JsonValue.Create(24)), "24 mm"),
        ("parts percent", PartsModel.Format("chargePercent", JsonValue.Create(87.5)), "87.5 %"),
        ("parts bit", PartsModel.Format("audioBitsPerSample", JsonValue.Create(24)), "24 bit"),
        ("parts bytes", PartsModel.Format("capacityBytes", JsonValue.Create(4_617_089_843)), "4.3 GB"),
        ("parts clock", PartsModel.Format("maxClockMhz", JsonValue.Create(3600)), "3.60 GHz"),
        ("parts link", PartsModel.Format("linkSpeedBitsPerSec", JsonValue.Create(1_000_000_000)), "1 Gbps"),
    ];

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void Ja_and_En_write_every_unit_as_they_always_did(Language language)
    {
        using var _ = Harness.Locale(language);
        var wrong = Table().Where(r => r.Actual != r.Expected).Select(r => r.Name + ": '" + r.Actual + "' (wanted '" + r.Expected + "')").ToList();
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Theory]
    [InlineData(Language.Ja, "2026/11/22 14:05:09")]
    [InlineData(Language.En, "2026-11-22 14:05:09")]
    public void The_start_of_a_recording_is_written_in_the_order_of_the_language(Language language, string expected)
    {
        using var _ = Harness.Locale(language);
        Assert.Equal(expected, RecordFormat.StartText(LocalMoment.ToUniversalTime()));
    }

    [Theory]
    [InlineData(Language.Ja, " (権限なし)", " (権限なし: reason)")]
    [InlineData(Language.En, " (Access denied)", " (Access denied: reason)")]
    public void A_value_that_is_not_ok_says_its_state_after_it_in_the_copied_text(Language language, string statusOnly, string withDetail)
    {
        using var _ = Harness.Locale(language);
        var text = PartsModel.ToText([DeniedNode(null), DeniedNode("reason")]);
        Assert.Contains(": -" + statusOnly + "\n", text.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains(": -" + withDetail + "\n", text.Replace("\r\n", "\n"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Language.Ja, "取得できません: 権限なし - reason")]
    [InlineData(Language.En, "Not available: Access denied - reason")]
    public void The_tip_of_a_missing_value_joins_the_detail_with_the_pattern_of_the_language(Language language, string expected)
    {
        using var _ = Harness.Locale(language);
        Assert.Equal(expected, Fmt.MissingTip(Value.Denied<double>(string.Empty, "reason")));
    }

    [Theory]
    [InlineData(Language.Ja, "読み取り 1.0 KB/s\n書き込み 2.0 MB/s")]
    [InlineData(Language.En, "Read 1.0 KB/s\nWrite 2.0 MB/s")]
    public void The_disk_card_of_the_overview_writes_its_rates_as_it_always_did(Language language, string expected)
    {
        using var _ = Harness.Locale(language);
        Assert.Equal(expected, OverviewPage.DiskSub(1024, 2.0 * 1024 * 1024));
    }

    [Theory]
    [InlineData(Language.Ja, "1.5 KB/s", "2.0 MB/s")]
    [InlineData(Language.En, "1.5 KB/s", "2.0 MB/s")]
    public async Task The_disk_read_and_write_lines_of_the_performance_page_write_their_rates_as_they_always_did(Language language, string read, string write)
    {
        using var _ = Harness.Locale(language);
        var (readLine, writeLine) = await DiskRateLinesAsync();
        Assert.Equal(read, readLine);
        Assert.Equal(write, writeLine);
    }

    [Fact]
    public async Task A_language_that_writes_per_second_differently_changes_every_rate_on_the_screens()
    {
        using var overlay = Strings.UseOverlay(German());
        using var _ = Harness.Locale(Language.De);
        var (readLine, writeLine) = await DiskRateLinesAsync();
        Assert.Equal("1.5 KiB pro Sek", readLine);
        Assert.Equal("2.0 MiB pro Sek", writeLine);
        Assert.Equal("1.5 KiB pro Sek", PerformancePage.RateAxisText(1536.7));
        Assert.Equal("Read 1.0 KiB pro Sek\nWrite 2.0 MiB pro Sek", OverviewPage.DiskSub(1024, 2.0 * 1024 * 1024));
    }

    [Fact]
    public async Task A_per_second_pattern_written_with_a_word_is_followed_by_all_three_places()
    {
        var words = Overlay(Language.De, new Dictionary<string, string> { ["core.fmt.perSec"] = "{value}/Sekunde" });
        using var scope = Strings.UseOverlay(words);
        using var _ = Harness.Locale(Language.De);
        var (readLine, writeLine) = await DiskRateLinesAsync();
        Assert.Equal("1.5 KB/Sekunde", readLine);
        Assert.Equal("2.0 MB/Sekunde", writeLine);
        Assert.Equal("1.5 KB/Sekunde", PerformancePage.RateAxisText(1536.7));
        Assert.Contains("1.0 KB/Sekunde", OverviewPage.DiskSub(1024, 2.0 * 1024 * 1024), StringComparison.Ordinal);
    }

    private static async Task<(string Read, string Write)> DiskRateLinesAsync()
    {
        var snapshot = await Harness.FakeSnapshotAsync();
        var disk = snapshot.System.Disks[0] with { ReadBytesPerSec = Value.Ok(1536.0, "t"), WriteBytesPerSec = Value.Ok(2.0 * 1024 * 1024, "t") };
        var changed = snapshot with { System = snapshot.System with { Disks = [disk] } };
        var lines = PerfMetrics.Stats(new PerfPanel(PerfKind.Disk, disk.Id, disk.Name), changed, PerfFacts.Empty);
        return (lines.Single(l => l.Label == Strings.Get("gui.perf.s.read")).Value, lines.Single(l => l.Label == Strings.Get("gui.perf.s.write")).Value);
    }

    [Fact]
    public void The_number_follows_the_region_and_the_unit_follows_the_language()
    {
        var germany = CultureInfo.GetCultureInfo("de-DE");
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            using var _ = Harness.Locale(language);
            CultureInfo.CurrentCulture = germany;
            Assert.Equal("1,5 KB", Fmt.Bytes(1536));
            Assert.Equal("12,3 %", Fmt.Percent(Value.Ok(12.34, "t")));
            Assert.Equal("6.500 MB", Fmt.Megabytes(6_815_744_000));
            Assert.Equal("1,50 kB/s", Fmt.NetRate(1500, NetworkUnit.AutoBytes));
        }
    }

    [Fact]
    public void The_pseudo_locale_changes_every_unit_a_screen_can_show()
    {
        using var _ = Harness.Locale(Language.Qps);
        var same = UnitStrings.All
            .Where(e => e.Key != "core.fmt.dateTime" && Strings.Get(e.Key, Language.Qps) == Strings.Get(e.Key, Language.En))
            .Select(e => e.Key)
            .ToList();
        Assert.True(same.Count == 0, "still English in qps: " + string.Join(", ", same));

        foreach (var (name, actual, expected) in Table().Where(r => r.Name != "record no unit"))
        {
            Assert.NotEqual(expected, actual);
            Assert.StartsWith("[", actual, StringComparison.Ordinal);
            Assert.False(actual.Contains('{', StringComparison.Ordinal), name + ": a placeholder was left in '" + actual + "'");
        }
    }

    [Fact]
    public void The_pseudo_locale_keeps_the_date_pattern_working()
    {
        using var _ = Harness.Locale(Language.Qps);
        Assert.Equal("2026-11-22 14:05:09", RecordFormat.StartText(LocalMoment.ToUniversalTime()));
    }

    [Fact]
    public void A_language_with_its_own_text_writes_its_own_units_and_patterns()
    {
        using var overlay = Strings.UseOverlay(German());
        using var _ = Harness.Locale(Language.De);
        Assert.Equal("2610 Megahertz", Fmt.Mhz(Value.Ok(2610.4, "t")));
        Assert.Equal("12.3%", Fmt.Percent(Value.Ok(12.34, "t")));
        Assert.Equal("4.3 GiB", Fmt.Bytes(4_617_089_843));
        Assert.Equal("1.5 KiB", Fmt.Bytes(1536));
        Assert.Equal("0 Byte", Fmt.Bytes(0));
        Assert.Equal("1.0 KiB pro Sek", Fmt.Rate(Value.Ok(1024.0, "t")));
        Assert.Equal("90.0 MiB", Fmt.Megabytes(94_371_840));
        Assert.Equal("40.0 Mbit/s", Fmt.NetRate(5_000_000, NetworkUnit.AutoBits));
        Assert.Equal("5.00 MB/Sek", Fmt.NetRate(5_000_000, NetworkUnit.AutoBytes));
        Assert.Equal("40.00 Mbit/s", Fmt.NetRate(5_000_000, NetworkUnit.FixedMegabits));
        Assert.Equal("unter 0.01 Mbit/s", Fmt.NetRate(1, NetworkUnit.FixedMegabits));
        Assert.Equal("2.61 Gigahertz", PerfMetrics.Ghz(2610));
        Assert.Equal("0.5 Kbit/s", PerfMetrics.Speed(500));
        Assert.Equal("62.4°C", RecordFormat.Value(62.4, "°C"));
        Assert.Equal("65.5 Watt", RecordFormat.Value(65.5, "W"));
        Assert.Equal("3.14 fps", RecordFormat.Value(3.14159, "fps"));
        Assert.Equal("5600 MT/Sek", PartsModel.Format("ratedSpeedMtPerSec", JsonValue.Create(5600)));
        Assert.Equal("22.11.2026 14:05:09", RecordFormat.StartText(LocalMoment.ToUniversalTime()));
        Assert.Equal("Not available: Access denied: reason", Fmt.MissingTip(Value.Denied<double>(string.Empty, "reason")));
        var copied = PartsModel.ToText([DeniedNode("reason")]).Replace("\r\n", "\n");
        Assert.Contains(": - [Access denied: reason]\n", copied, StringComparison.Ordinal);
    }

    [Fact]
    public void A_date_pattern_that_cannot_be_used_falls_back_to_the_english_one()
    {
        var broken = Overlay(Language.De, new Dictionary<string, string> { ["core.fmt.dateTime"] = "yyyy-MM-dd HH:mm:ss'" });
        using var scope = Strings.UseOverlay(broken);
        using var _ = Harness.Locale(Language.De);
        Assert.Equal("yyyy-MM-dd HH:mm:ss", UnitText.DateTimePattern());
        Assert.Equal("2026-11-22 14:05:09", RecordFormat.StartText(LocalMoment.ToUniversalTime()));
    }

    [Fact]
    public void A_language_without_a_translation_shows_the_english_units()
    {
        using var scope = Strings.UseOverlay(Overlay(Language.De, new Dictionary<string, string>()));
        using var _ = Harness.Locale(Language.De);
        Assert.Equal("4.3 GB", Fmt.Bytes(4_617_089_843));
        Assert.Equal("40.0 Mbps", Fmt.NetRate(5_000_000, NetworkUnit.AutoBits));
        Assert.Equal("2026-11-22 14:05:09", RecordFormat.StartText(LocalMoment.ToUniversalTime()));
    }

    [Fact]
    public void Every_unit_template_carries_its_number_and_ja_reads_like_en()
    {
        foreach (var entry in UnitStrings.All.Where(e => e.Key.StartsWith("core.unit.", StringComparison.Ordinal)))
        {
            Assert.Equal(["value"], Strings.Placeholders(entry.En));
            Assert.Equal(entry.En, entry.Ja);
        }
    }

    private static PartsNode DeniedNode(string? detail)
    {
        var wrapper = new JsonObject { ["status"] = "denied", ["source"] = "test" };
        if (detail is not null)
        {
            wrapper["detail"] = detail;
        }

        var whole = new JsonObject { ["status"] = "ok", ["source"] = "test" };
        return new PartsNode("cpu", null, "CPU", "cpu", whole, new JsonObject { ["maxClockMhz"] = wrapper });
    }

    private static TranslationOverlay German() => Overlay(Language.De, new Dictionary<string, string>
    {
        ["core.unit.percent"] = "{value}%",
        ["core.unit.mhz"] = "{value} Megahertz",
        ["core.unit.ghz"] = "{value} Gigahertz",
        ["core.unit.mts"] = "{value} MT/Sek",
        ["core.unit.w"] = "{value} Watt",
        ["core.unit.celsius"] = "{value}°C",
        ["core.unit.size.b"] = "{value} Byte",
        ["core.unit.size.kb"] = "{value} KiB",
        ["core.unit.size.mb"] = "{value} MiB",
        ["core.unit.size.gb"] = "{value} GiB",
        ["core.unit.size.tb"] = "{value} TiB",
        ["core.unit.bitrate.kbps"] = "{value} kbit/s",
        ["core.unit.bitrate.mbps"] = "{value} Mbit/s",
        ["core.unit.byterate.mb"] = "{value} MB/Sek",
        ["core.unit.link.kbps"] = "{value} Kbit/s",
        ["core.fmt.perSec"] = "{value} pro Sek",
        ["core.fmt.lessThan"] = "unter {value}",
        ["core.fmt.withDetail"] = "{text}: {detail}",
        ["core.fmt.statusOnly"] = " [{status}]",
        ["core.fmt.statusDetail"] = " [{status}: {detail}]",
        ["core.fmt.dateTime"] = "dd.MM.yyyy HH:mm:ss",
    });

    /// <summary>A translation file for one language, made the way the tooling makes it: each entry records the hash of the English it was made from.</summary>
    private static TranslationOverlay Overlay(Language language, IReadOnlyDictionary<string, string> texts)
    {
        var entries = new JsonObject();
        foreach (var (key, text) in texts)
        {
            entries[key] = new JsonObject { ["t"] = text, ["src"] = TranslationOverlay.SourceHash(Strings.Get(key, Language.En)) };
        }

        var json = new JsonObject { ["_lang"] = LanguageTags.ToTag(language), ["entries"] = entries }.ToJsonString();
        return new TranslationOverlay(l => l == language ? new MemoryStream(Encoding.UTF8.GetBytes(json)) : null);
    }
}
