using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Core.Resale;

namespace PcMieru.Core.Tests.Resale;

/// <summary>The seller's measurement next to the one of the PC that arrived (docs/SPEC-RESALE.md §7).</summary>
public class ComparisonTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static JsonNode Json(string name = "windows-laptop") =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(ConditionTests.Root(), "tests", "Shared", "condition", name + ".json")))!;

    // Every document goes through the importer, as in the product.
    private static ConditionDocument Read(JsonNode json) => ConditionImporter.Import(Encoding.UTF8.GetBytes(json.ToJsonString()), Now);

    private static JsonNode Arrived()
    {
        var json = Json();
        json["measuredAtUtc"] = "2026-12-24T01:30:00Z";
        return json;
    }

    private static JsonNode Drive(JsonNode json, int index = 0) => json["storage"]!["value"]![index]!;
    private static JsonNode Health(JsonNode json, int index = 0) => Drive(json, index)["health"]!["value"]!;
    private static JsonNode Battery(JsonNode json) => json["battery"]!["value"]!;

    private static void Set(JsonNode parent, string name, JsonNode value) => parent[name]!["value"] = value;

    private static void Clear(JsonNode parent, string name, string status = "denied") =>
        parent[name] = new JsonObject { ["status"] = status, ["source"] = "test" };

    private static ConditionComparison Compare(JsonNode seller, JsonNode arrived) => ConditionComparer.Compare(Read(seller), Read(arrived));

    private static ConditionComparison Compare(Action<JsonNode, JsonNode> edit)
    {
        var (seller, arrived) = (Json(), Arrived());
        edit(seller, arrived);
        return Compare(seller, arrived);
    }

    private static ConditionRow Row(ConditionComparison comparison, ConditionPart part, string item) =>
        Assert.Single(comparison.Rows, r => r.Part == part && r.Item == item);

    private static string Text(ConditionComparison comparison, Language language = Language.En) =>
        ConditionRenderer.RenderComparison(comparison, language, TimeZoneInfo.Utc).Text;

    private static string Summary(ConditionComparison comparison)
    {
        var start = Strings.Get("report.resale.compare.compared", Language.En) + ": ";
        return Assert.Single(Text(comparison).Split('\n'), l => l.Contains(start, StringComparison.Ordinal));
    }

    [Fact]
    public void Equal_values_are_matches_and_nothing_else()
    {
        var comparison = Compare((_, _) => { });
        Assert.All(comparison.Rows, r => Assert.Equal(ConditionRowKind.Same, r.Kind));
        Assert.Equal(comparison.Rows.Count, comparison.Compared);
        Assert.Equal(0, comparison.Differences);
        var rendered = ConditionRenderer.RenderComparison(comparison, Language.En, TimeZoneInfo.Utc);
        Assert.Equal(comparison.Rows.Count, rendered.MatchCount);
        Assert.Contains(Strings.Get("report.resale.compare.noDifference", Language.En), rendered.Head);
        Assert.Contains(Strings.Get("report.resale.compare.unitNote", Language.En), rendered.Head);
        Assert.DoesNotContain("Example Core 7 1000U", rendered.Folded);
        Assert.Contains("Example Core 7 1000U", rendered.Text);
        Assert.EndsWith(Strings.Get("report.resale.disclaimer", Language.En), rendered.Folded);
        // One line per match, under one heading.
        Assert.Equal(rendered.MatchCount + 1, rendered.Matches.Split('\n').Length);
    }

    [Fact]
    public void Spaces_and_letter_case_are_not_a_difference()
    {
        var comparison = Compare((_, arrived) => Set(arrived["cpu"]!, "name", "example  core 7 1000u"));
        Assert.Equal(ConditionRowKind.Same, Row(comparison, ConditionPart.Cpu, "model").Kind);
    }

    [Fact]
    public void A_different_part_is_a_changed_value()
    {
        var comparison = Compare((_, arrived) =>
        {
            Set(arrived["cpu"]!, "name", "Example Core 5 500U");
            Set(arrived["memory"]!, "totalBytes", 8589934592);
            Set(Battery(arrived), "designMwh", 56999);
        });
        Assert.Equal(ConditionRowKind.Changed, Row(comparison, ConditionPart.Cpu, "model").Kind);
        Assert.Equal(ConditionRowKind.Changed, Row(comparison, ConditionPart.Memory, "capacity").Kind);
        Assert.Equal(ConditionRowKind.Changed, Row(comparison, ConditionPart.Battery, "design").Kind);
        Assert.Equal(3, comparison.Differences);
        var text = Text(comparison);
        Assert.Contains("CPU / Model: when listed Example Core 7 1000U → after arrival Example Core 5 500U", text);
        // 57 Wh on both sides would not show what differs.
        Assert.Contains("57,000 mWh", text);
        Assert.Contains("56,999 mWh", text);
        Assert.DoesNotContain(Strings.Get("report.resale.compare.noDifference", Language.En), text);
    }

    [Theory]
    [InlineData("powerOnHours", "compare.hours")]
    [InlineData("powerCycles", "powerCycles")]
    [InlineData("unsafeShutdowns", "unsafeShutdowns")]
    [InlineData("dataWrittenBytes", "written")]
    [InlineData("dataReadBytes", "read")]
    [InlineData("mediaErrors", "mediaErrors")]
    public void A_counter_that_went_down_is_decreased_and_one_that_grew_only_moved(string field, string item)
    {
        ConditionRowKind Kind(string before, string after) => Row(Compare((seller, arrived) =>
        {
            Set(Health(seller), field, before);
            Set(Health(arrived), field, after);
        }), ConditionPart.Storage, item).Kind;
        Assert.Equal(ConditionRowKind.Decreased, Kind("4321", "120"));
        Assert.Equal(ConditionRowKind.Moved, Kind("4321", "4322"));
        Assert.Equal(ConditionRowKind.Same, Kind("4321", "4321"));
    }

    [Fact]
    public void The_sentence_for_a_decreased_value_states_values_and_two_ordinary_causes()
    {
        var comparison = Compare((_, arrived) => Set(Health(arrived), "powerOnHours", "120"));
        var text = Text(comparison, Language.Ja);
        Assert.Contains("記憶媒体 Example NVMe 1TB / 使用時間が出品時より少なくなっています（出品時 4,321 時間 → 受け取り後 120 時間）。", text);
        Assert.Contains("別の部品に替わったか、値が初期化された時に起こります。", text);
    }

    [Fact]
    public void Battery_cycles_only_grow_and_the_full_capacity_moves()
    {
        var comparison = Compare((_, arrived) =>
        {
            Set(Battery(arrived), "cycleCount", 3);
            Set(Battery(arrived), "fullMwh", 48000);
        });
        Assert.Equal(ConditionRowKind.Decreased, Row(comparison, ConditionPart.Battery, "cycles").Kind);
        Assert.Equal(ConditionRowKind.Moved, Row(comparison, ConditionPart.Battery, "full").Kind);
        Assert.Contains("(-1.2 Wh)", Text(comparison));
    }

    [Fact]
    public void Values_that_may_change_are_shown_with_their_difference_and_not_counted_as_one()
    {
        var comparison = Compare((_, arrived) =>
        {
            Set(Health(arrived), "powerOnHours", "4330");
            Set(Health(arrived), "temperatureC", 41);
            Set(Health(arrived), "percentageUsed", 4);
            Set(Health(arrived), "availableSparePercent", 99);
            Set(arrived["system"]!, "biosVersion", "1.21");
            Set(arrived["os"]!, "displayVersion", "26H2");
        });
        Assert.Equal(6, comparison.Count(ConditionRowKind.Moved));
        Assert.Equal(0, comparison.Differences);
        var text = Text(comparison);
        Assert.Contains("when listed 4,321 h → after arrival 4,330 h (+9 h)", text);
        Assert.Contains("(+3 °C)", text);
        Assert.Contains("(-1%)", text);
        Assert.Contains("1.20 → after arrival 1.21", text);
        Assert.Contains(Strings.Get("report.resale.compare.noDifference", Language.En), text);
    }

    [Fact]
    public void Reallocated_sectors_that_rise_are_a_difference()
    {
        ConditionRowKind Kind(string after)
        {
            var (seller, arrived) = (Json("usb-desktop-warnings"), Json("usb-desktop-warnings"));
            Set(Health(arrived, 1), "reallocatedSectors", after);
            return Row(Compare(seller, arrived), ConditionPart.Storage, "reallocated").Kind;
        }
        Assert.Equal(ConditionRowKind.Changed, Kind("9"));
        Assert.Equal(ConditionRowKind.Decreased, Kind("7"));
        Assert.Equal(ConditionRowKind.Same, Kind("8"));
    }

    [Fact]
    public void Counters_above_two_to_the_53rd_keep_every_digit()
    {
        ConditionComparison Of(string before, string after) => Compare((seller, arrived) =>
        {
            Set(Health(seller), "powerCycles", before);
            Set(Health(arrived), "powerCycles", after);
        });
        // One apart: as doubles both would be the same number.
        var lower = Of("9007199254740993", "9007199254740992");
        Assert.Equal(ConditionRowKind.Decreased, Row(lower, ConditionPart.Storage, "powerCycles").Kind);
        Assert.Contains("9,007,199,254,740,993", Text(lower));
        Assert.Contains("9,007,199,254,740,992", Text(lower));
        var higher = Of("340282366920938463463374607431768211454", "340282366920938463463374607431768211455");
        Assert.Equal(ConditionRowKind.Moved, Row(higher, ConditionPart.Storage, "powerCycles").Kind);
        Assert.Contains("(+1)", Text(higher));
        var most = Of("0", "340282366920938463463374607431768211455");
        Assert.Contains("340,282,366,920,938,463,463,374,607,431,768,211,455", Text(most));
    }

    [Fact]
    public void A_value_missing_on_either_side_or_both_is_never_a_match()
    {
        foreach (var (first, second) in new[] { (true, false), (false, true), (true, true) })
        {
            var comparison = Compare((seller, arrived) =>
            {
                foreach (var json in new[] { (seller, first), (arrived, second) }.Where(p => p.Item2).Select(p => p.Item1))
                {
                    Clear(json["cpu"]!, "name");
                    Clear(Health(json), "powerOnHours", "timeout");
                    Clear(Battery(json), "cycleCount", "unsupported");
                }
            });
            Assert.Equal(ConditionRowKind.NotCompared, Row(comparison, ConditionPart.Cpu, "model").Kind);
            Assert.Equal(ConditionRowKind.NotCompared, Row(comparison, ConditionPart.Storage, "compare.hours").Kind);
            Assert.Equal(ConditionRowKind.NotCompared, Row(comparison, ConditionPart.Battery, "cycles").Kind);
            Assert.Equal(3, comparison.Count(ConditionRowKind.NotCompared));
            Assert.Equal(comparison.Rows.Count - 3, comparison.Compared);
            Assert.EndsWith("Not compared: 3", Summary(comparison));
            Assert.Contains("CPU", Text(comparison).Split("【Not compared】")[1].Split('【')[0]);
        }
    }

    [Fact]
    public void Nothing_measured_says_that_nothing_was_compared()
    {
        static void Empty(JsonNode json)
        {
            foreach (var (group, fields) in new (string, string[])[]
            {
                ("system", ["manufacturer", "product", "biosVersion"]), ("cpu", ["name", "cores"]),
                ("memory", ["totalBytes", "modules"]), ("os", ["name", "edition", "displayVersion"]),
            })
            {
                foreach (var field in fields) Clear(json[group]!, field);
            }

            foreach (var list in new[] { "gpus", "storage", "battery", "displays" }) Clear(json, list);
        }
        var comparison = Compare((seller, arrived) =>
        {
            Empty(seller);
            Empty(arrived);
        });
        Assert.All(comparison.Rows, r => Assert.Equal(ConditionRowKind.NotCompared, r.Kind));
        Assert.Equal(0, comparison.Compared);
        var rendered = ConditionRenderer.RenderComparison(comparison, Language.En, TimeZoneInfo.Utc);
        Assert.Contains(Strings.Get("report.resale.compare.nothing", Language.En), rendered.Text);
        Assert.DoesNotContain(Strings.Get("report.resale.compare.noDifference", Language.En), rendered.Text);
        Assert.Equal(0, rendered.MatchCount);
        Assert.Equal(rendered.Folded, rendered.Text);
    }

    [Fact]
    public void The_summary_line_counts_what_the_sections_list()
    {
        var comparison = Compare((_, arrived) =>
        {
            Set(arrived["cpu"]!, "name", "Example Core 5 500U"); // changed
            Set(Health(arrived), "powerOnHours", "120"); // decreased
            Set(Health(arrived), "powerCycles", "20"); // decreased
            Set(Health(arrived), "temperatureC", 30); // moved
            Clear(arrived["system"]!, "product"); // not compared
            arrived["memory"]!["modules"]!["value"]!.AsArray().RemoveAt(1); // on one side only
        });
        Assert.Equal((1, 2, 1, 1, 1), (comparison.Count(ConditionRowKind.Changed), comparison.Count(ConditionRowKind.Decreased),
            comparison.Count(ConditionRowKind.Moved), comparison.Count(ConditionRowKind.NotCompared), comparison.Count(ConditionRowKind.OnlyOne)));
        Assert.Equal(4, comparison.Differences);
        Assert.Equal(comparison.Rows.Count - 2, comparison.Compared);
        var line = Summary(comparison);
        Assert.Contains($"Values compared: {comparison.Compared}", line);
        Assert.Contains("Different values: 1", line);
        Assert.Contains("Lower values: 2", line);
        Assert.Contains("Parts on one side only: 1", line);
        Assert.Contains("Not compared: 1", line);
        // What needs a look comes first.
        var text = Text(comparison);
        var at = new[] { "decreased", "changed", "onlyOne", "notCompared", "moved", "same" }
            .Select(k => text.IndexOf("【" + Strings.Get("report.resale.compare." + k, Language.En) + "】", StringComparison.Ordinal)).ToArray();
        Assert.All(at, i => Assert.True(i > 0));
        Assert.Equal(at.Order(), at);
    }

    [Fact]
    public void The_order_of_a_list_does_not_matter()
    {
        var (seller, arrived) = (Json("usb-desktop-warnings"), Json("usb-desktop-warnings"));
        var drives = arrived["storage"]!["value"]!.AsArray();
        var first = drives[0]!;
        drives.RemoveAt(0);
        drives.Add(first);
        var comparison = Compare(seller, arrived);
        Assert.Equal(0, comparison.Differences);
        Assert.Equal(0, comparison.Count(ConditionRowKind.Moved));
        Assert.DoesNotContain(comparison.Rows, r => r.Estimated);
    }

    private static void Drives(JsonNode json, params string?[] hours)
    {
        var list = json["storage"]!["value"]!.AsArray();
        var sample = list[0]!.DeepClone();
        list.Clear();
        for (var i = 0; i < hours.Length; i++)
        {
            var drive = sample.DeepClone();
            drive["index"] = i;
            if (hours[i] is { } value) Set(drive["health"]!["value"]!, "powerOnHours", value);
            else Clear(drive["health"]!["value"]!, "powerOnHours");
            list.Add(drive);
        }
    }

    [Fact]
    public void Drives_of_one_model_are_paired_by_hours_and_called_an_estimate()
    {
        var comparison = Compare((seller, arrived) =>
        {
            Drives(seller, "100", "9000");
            Drives(arrived, "9010", "105");
        });
        var hours = comparison.Rows.Where(r => r.Item == "compare.hours").ToArray();
        Assert.Equal(2, hours.Length);
        Assert.All(hours, r => Assert.Equal(ConditionRowKind.Moved, r.Kind));
        Assert.All(hours, r => Assert.True(r.Estimated));
        Assert.Equal([1, 2], hours.Select(r => r.Number).Order());
        var text = Text(comparison);
        Assert.Contains("the pairing is an estimate: Example NVMe 1TB", text);
        Assert.Contains("Example NVMe 1TB #1", text);
        Assert.Contains("Example NVMe 1TB #2", text);
    }

    [Fact]
    public void One_replaced_drive_does_not_make_the_others_look_replaced()
    {
        var comparison = Compare((seller, arrived) =>
        {
            Drives(seller, "100", "5000", "9000");
            Drives(arrived, "5010", "9010", "3");
        });
        var hours = comparison.Rows.Where(r => r.Item == "compare.hours").ToArray();
        var lower = Assert.Single(hours, r => r.Kind == ConditionRowKind.Decreased);
        Assert.Equal((UInt128)100, lower.Before!.Count);
        Assert.Equal((UInt128)3, lower.After!.Count);
        Assert.Equal(2, hours.Count(r => r.Kind == ConditionRowKind.Moved));
    }

    [Fact]
    public void A_missing_drive_of_a_pair_is_on_one_side_only()
    {
        var comparison = Compare((seller, arrived) =>
        {
            Drives(seller, "100", "9000");
            Drives(arrived, "9001");
        });
        var alone = Assert.Single(comparison.Rows, r => r.Kind == ConditionRowKind.OnlyOne);
        Assert.Equal(ConditionSide.Seller, alone.Side);
        Assert.Equal((UInt128)9000, Row(comparison, ConditionPart.Storage, "compare.hours").Before!.Count);
        Assert.Equal(0, comparison.Count(ConditionRowKind.Decreased));
        Assert.Contains(": only when listed", Text(comparison));
    }

    [Fact]
    public void Drives_that_are_equal_in_every_value_or_have_no_hours_are_still_paired_once()
    {
        foreach (var hours in new[] { new[] { "50", "50", "50" }, new string?[] { null, null, null }, ["50", null, "50"] })
        {
            var comparison = Compare((seller, arrived) =>
            {
                Drives(seller, hours);
                Drives(arrived, hours);
                foreach (var json in new[] { seller, arrived })
                {
                    foreach (var drive in json["storage"]!["value"]!.AsArray()) drive!["index"] = 0;
                }
            });
            Assert.Equal(3, comparison.Rows.Count(r => r.Item == "compare.hours"));
            Assert.Equal(0, comparison.Differences);
        }
    }

    [Fact]
    public void The_longest_lists_are_paired_without_an_error()
    {
        var hours = Enumerable.Range(0, 16).Select(i => (string?)(i * 7 % 16 * 100).ToString()).ToArray();
        var comparison = Compare((seller, arrived) =>
        {
            Drives(seller, hours);
            Drives(arrived, [.. hours.Reverse()]);
        });
        Assert.Equal(0, comparison.Differences);
        Assert.Equal(16, comparison.Rows.Count(r => r.Item == "compare.hours" && r.Kind == ConditionRowKind.Same));
    }

    [Fact]
    public void Another_model_or_capacity_has_no_counterpart()
    {
        var comparison = Compare((_, arrived) =>
        {
            Set(Drive(arrived), "model", "Example SSD 500GB");
            Set(Drive(arrived), "capacityBytes", 500107862016);
        });
        var alone = comparison.Rows.Where(r => r.Kind == ConditionRowKind.OnlyOne).ToArray();
        Assert.Equal([ConditionSide.Seller, ConditionSide.Arrived], alone.Select(r => r.Side!.Value));
        Assert.DoesNotContain(comparison.Rows, r => r.Item == "compare.hours");
        var text = Text(comparison);
        Assert.Contains("Example NVMe 1TB", text);
        Assert.Contains("Example SSD 500GB", text);
    }

    [Fact]
    public void A_drive_that_could_not_be_identified_is_not_called_missing()
    {
        var comparison = Compare((_, arrived) =>
        {
            Clear(Drive(arrived), "model");
            Clear(Drive(arrived), "capacityBytes");
        });
        Assert.Equal(0, comparison.Count(ConditionRowKind.OnlyOne));
        var rows = comparison.Rows.Where(r => r.Part == ConditionPart.Storage).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, r => Assert.Equal((ConditionRowKind.NotCompared, ConditionReason.NoCounterpart), (r.Kind, r.Reason)));
        Assert.Contains("no counterpart could be determined", Text(comparison));
    }

    [Fact]
    public void A_missing_battery_is_on_one_side_only_and_an_unread_one_is_not_compared()
    {
        var gone = Compare((_, arrived) =>
        {
            Set(Battery(arrived), "present", false);
            foreach (var field in new[] { "designMwh", "fullMwh", "cycleCount", "chemistry" }) Clear(Battery(arrived), field, "unsupported");
        });
        var row = Assert.Single(gone.Rows, r => r.Part == ConditionPart.Battery);
        Assert.Equal((ConditionRowKind.OnlyOne, ConditionSide.Seller), (row.Kind, row.Side!.Value));
        var unread = Compare((_, arrived) => Clear(arrived, "battery", "error"));
        Assert.Equal(ConditionRowKind.NotCompared, Assert.Single(unread.Rows, r => r.Part == ConditionPart.Battery).Kind);
        var none = Compare(Json("usb-desktop-warnings"), Json("usb-desktop-warnings"));
        Assert.Equal(ConditionRowKind.Same, Assert.Single(none.Rows, r => r.Part == ConditionPart.Battery).Kind);
    }

    [Fact]
    public void Only_the_built_in_screen_counts_and_rounding_is_not_a_difference()
    {
        static ConditionRow[] Screens(ConditionComparison c) => [.. c.Rows.Where(r => r.Part == ConditionPart.Display)];
        static void AddMonitor(JsonNode json)
        {
            var monitor = json["displays"]!["value"]![0]!.DeepClone();
            Set(monitor, "internal", false);
            Set(monitor, "diagonalInches", 27.0);
            json["displays"]!["value"]!.AsArray().Add(monitor);
        }
        Assert.Equal(ConditionRowKind.Same, Assert.Single(Screens(Compare((seller, _) => AddMonitor(seller)))).Kind);
        ConditionRowKind Kind(double inches) => Assert.Single(Screens(Compare((_, arrived) =>
            Set(arrived["displays"]!["value"]![0]!, "diagonalInches", inches)))).Kind;
        Assert.Equal(ConditionRowKind.Same, Kind(14.1));
        Assert.Equal(ConditionRowKind.Changed, Kind(14.2));
        Assert.Equal(ConditionRowKind.Changed, Kind(15.6));
        var unknown = Compare((_, arrived) => Clear(arrived["displays"]!["value"]![0]!, "internal"));
        Assert.Equal(ConditionRowKind.NotCompared, Assert.Single(Screens(unknown)).Kind);
    }

    [Fact]
    public void Windows_and_the_usb_stick_are_compared_with_what_both_can_read()
    {
        var comparison = Compare((_, arrived) =>
        {
            arrived["producer"]!["environment"] = "usbLive";
            Set(arrived["gpus"]!["value"]![0]!, "name", "Example Graphics [1234:5678]");
            Set(arrived["displays"]!["value"]![0]!, "diagonalInches", 14.3);
            Set(Battery(arrived), "designMwh", 57300);
            Set(Drive(arrived), "model", "Example NVMe 1TB");
        });
        Assert.Equal(ConditionRowKind.Same, Row(comparison, ConditionPart.Gpu, "pciId").Kind);
        Assert.Equal(ConditionRowKind.Same, Row(comparison, ConditionPart.Display, "diagonal").Kind);
        Assert.Equal(ConditionRowKind.Same, Row(comparison, ConditionPart.Battery, "design").Kind);
        Assert.Contains(Strings.Get("report.resale.compare.environments", Language.En), Text(comparison));
        Assert.DoesNotContain(Strings.Get("report.resale.compare.environments", Language.En), Text(Compare((_, _) => { })));
    }

    [Fact]
    public void Ata_hours_from_two_environments_are_shown_but_not_compared()
    {
        var (seller, arrived) = (Json("usb-desktop-warnings"), Json("usb-desktop-warnings"));
        Set(Health(arrived, 1), "powerOnHours", "468");
        Assert.Equal(ConditionRowKind.Decreased, Row(Compare(seller, arrived), ConditionPart.Storage, "compare.hoursReported").Kind);
        seller["producer"]!["environment"] = "windows";
        var row = Row(Compare(seller, arrived), ConditionPart.Storage, "compare.hoursReported");
        Assert.Equal((ConditionRowKind.NotCompared, ConditionReason.UnitsMayDiffer), (row.Kind, row.Reason));
        var text = Text(Compare(seller, arrived));
        Assert.Contains("28,110", text);
        Assert.Contains("the units may differ", text);
    }

    [Fact]
    public void A_model_name_the_usb_stick_cut_short_is_paired_but_not_called_the_same()
    {
        var comparison = Compare((seller, arrived) =>
        {
            Set(Drive(seller), "model", "Example Portable Drive 1TB");
            Set(Drive(arrived), "model", "Example Portable"); // 16 characters
            arrived["producer"]!["environment"] = "usbLive";
        });
        var model = Assert.Single(comparison.Rows, r => r.Part == ConditionPart.Storage && r.Item == "model");
        Assert.Equal((ConditionRowKind.NotCompared, ConditionReason.NameCutShort), (model.Kind, model.Reason));
        Assert.Equal(0, comparison.Count(ConditionRowKind.OnlyOne));
    }

    [Fact]
    public void The_dates_are_only_judged_when_both_clocks_can_be_trusted()
    {
        var note = Strings.Get("report.resale.compare.order", Language.En);
        Assert.DoesNotContain(note, Text(Compare((_, _) => { })));
        Assert.Contains(note, Text(Compare(Arrived(), Json())));
        Assert.Contains(note, Text(Compare(Json(), Json()))); // the same file twice
        Assert.DoesNotContain(note, Text(Compare((_, arrived) =>
        {
            arrived["measuredAtUtc"] = "2021-01-01T00:00:00Z";
            arrived["clockTrusted"] = false;
        })));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_that_breaks_the_rules_is_refused_on_either_side(bool seller)
    {
        foreach (var (edit, code) in new (Action<JsonNode>, ResaleErrorCode)[]
        {
            (j => j["format"] = "pcm-condition/2", ResaleErrorCode.FutureFormat),
            (j => Set(j["cpu"]!, "name", "Example\nSame unit"), ResaleErrorCode.Text),
            (j => Set(j["cpu"]!, "name", "Example \u202egnp.exe"), ResaleErrorCode.Text),
            (j => Set(Health(j), "powerOnHours", "-1"), ResaleErrorCode.Range),
            (j => j["clockTrusted"] = 1, ResaleErrorCode.Shape),
        })
        {
            var (first, second) = (Json(), Arrived());
            edit(seller ? first : second);
            Assert.Equal(code, Assert.Throws<ResaleImportException>(() => Compare(first, second)).Code);
        }
    }

    [Fact]
    public void Text_from_a_file_is_printed_as_it_is_and_never_read_as_a_pattern()
    {
        // A name that looks like a placeholder or a heading must not change the sentence around it.
        foreach (var name in new[] { "{after} {item} {before}", "{0}", "【Same values】", "[report.resale.disclaimer]" })
        {
            var text = Text(Compare((_, arrived) => Set(arrived["cpu"]!, "name", name)));
            Assert.Contains("CPU / Model: when listed Example Core 7 1000U → after arrival " + name + "\n", text);
        }
    }

    [Fact]
    public void No_language_claims_the_same_unit_or_blames_the_seller()
    {
        var comparison = Compare((_, arrived) =>
        {
            Set(arrived["cpu"]!, "name", "Example Core 5 500U");
            Set(Health(arrived), "powerOnHours", "120");
        });
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            var note = Strings.Get("report.resale.compare.unitNote", language);
            var text = Text(comparison, language);
            Assert.Contains(note, text);
            var rest = text.Replace(note, "");
            foreach (var word in new[] { "同じ個体", "同じ PC", "本物", "正規", "詐欺", "だま", "嘘", "偽", "same unit", "same PC", "genuine", "authentic", "fraud", "fake", "lied", "scam", "guaranteed" })
            {
                Assert.DoesNotContain(word, rest, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void Every_language_has_all_labels_and_fills_every_placeholder()
    {
        var comparison = Compare((seller, arrived) =>
        {
            Drives(seller, "100", "9000", "50");
            Drives(arrived, "9001", "3");
            Set(arrived["cpu"]!, "name", "Example Core 5 500U");
            Clear(arrived["system"]!, "product");
            arrived["producer"]!["environment"] = "usbLive";
        });
        foreach (var language in Strings.ProvidedLanguages)
        {
            var text = Text(comparison, language);
            Assert.DoesNotContain("report.resale", text);
            Assert.DoesNotContain("{", text);
            Assert.DoesNotContain("}", text);
        }
    }

    [Theory]
    [InlineData(Language.Ja, "ja")]
    [InlineData(Language.En, "en")]
    public void The_whole_text_of_one_comparison(Language language, string tag)
    {
        var comparison = Compare((_, arrived) =>
        {
            Set(Health(arrived), "powerOnHours", "120");
            Set(Health(arrived), "powerCycles", "1240");
            Set(Health(arrived), "temperatureC", 35);
            Clear(Health(arrived), "mediaErrors", "timeout");
            arrived["memory"]!["modules"]!["value"]!.AsArray().RemoveAt(1);
            Set(arrived["memory"]!, "totalBytes", 8589934592);
        });
        var golden = File.ReadAllText(Path.Combine(ConditionTests.Root(), "tests", "PcMieru.Core.Tests", "Resale", "Goldens", "comparison." + tag + ".txt"));
        Assert.Equal(golden.Replace("\r\n", "\n").TrimEnd('\n'), Text(comparison, language));
    }
}
