using System.Text.Json.Nodes;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Gui.Tests;

/// <summary>
/// A battery's details record has a member named "status" (BatteryDetails.Status, a Value&lt;string&gt;). The grid used to take any object with a
/// "status" member for a value's wrapper, so opening the battery's details threw. A real wrapper has a string "status"; a record never does.
/// </summary>
public class HardwareBatteryTests
{
    private static HardwareInfo WithBattery() =>
        FakeHardwareData.Create(new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc)) with
        {
            Battery = Value.Ok(new BatteryHardware(
                Value.Ok(80, "fixture"),
                Value.Ok(false, "fixture"),
                Value.Ok(50_000L, "fixture"),
                Value.Ok(45_000L, "fixture"),
                Value.Ok(10.0, "fixture"),
                Value.Ok(120, "fixture"),
                new BatteryDetails(
                    Value.Ok("LiP", "fixture"),
                    Value.Ok("Discharging", "fixture"),
                    Value.Ok(12_345, "fixture"),
                    Value.Ok(95, "fixture"),
                    Value.Ok(true, "fixture"))), "fixture"),
        };

    [Fact]
    public void A_battery_with_all_its_details_opens_into_rows_and_the_status_of_the_battery_is_one_of_them()
    {
        var root = (JsonObject)PcMieruJson.ToNode(WithBattery())!;
        var battery = PartsModel.Find(PartsModel.Build(root), "battery")!;

        var rows = PartsModel.Rows(battery);

        var status = Assert.Single(rows, r => r.Key == "status");
        Assert.Equal(ValueStatus.Ok, status.Status);
        Assert.Equal("Discharging", status.Text);
        Assert.DoesNotContain(rows, r => r.Text.StartsWith('{'));
        Assert.Contains(rows, r => r.Key == "chemistry" && r.Text == "LiP");
        Assert.Contains(rows, r => r.Key == "voltageMillivolts");
        Assert.Contains(rows, r => r.Key == "chargePercent" && r.Status == ValueStatus.Ok);
    }

    [Fact]
    public void An_object_is_a_value_wrapper_only_when_its_status_is_a_string()
    {
        Assert.True(PartsModel.IsValueWrapper(JsonNode.Parse("""{"status":"ok","source":"t","value":1}""")!.AsObject()));
        Assert.True(PartsModel.IsValueWrapper(JsonNode.Parse("""{"status":"unsupported","source":"t","detail":"x"}""")!.AsObject()));
        Assert.False(PartsModel.IsValueWrapper(JsonNode.Parse("""{"status":{"status":"ok","source":"t","value":"Charging"},"chemistry":{}}""")!.AsObject()));
        Assert.False(PartsModel.IsValueWrapper(JsonNode.Parse("""{"status":null}""")!.AsObject()));
        Assert.False(PartsModel.IsValueWrapper(JsonNode.Parse("""{"status":["ok"]}""")!.AsObject()));
        Assert.False(PartsModel.IsValueWrapper(JsonNode.Parse("""{"chemistry":{}}""")!.AsObject()));
    }

    private sealed class FixedHardware(HardwareInfo info) : IHardwareProvider
    {
        public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default) => Task.FromResult(info);

        public void Invalidate()
        {
        }
    }

    /// <summary>The battery is selected in the tree of the page: no exception, and its rows (the status among them) are shown.</summary>
    [Theory]
    [InlineData(Language.En)]
    [InlineData(Language.Ja)]
    public void Selecting_the_battery_in_the_page_shows_its_details(Language language)
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale(language);
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true },
                r => r.Set<IHardwareProvider>(new FixedHardware(WithBattery())));
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            var settings = new GuiSettings();
            settings.SetBool("hw.expert", true); // the details record's rows are expert rows
            var context = new GuiContext(services, pump, theme, settings)
            {
                HardwareView = new("os", null, [], 0, 0),
            };
            using var form = new Form
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-24000, -24000),
                Size = new Size(1000, 600),
                ShowInTaskbar = false,
            };
            using var page = new HardwarePage(context) { Dock = DockStyle.Fill };
            form.Controls.Add(page);
            theme.Apply(form);
            form.Show();
            page.OnActivated();
            Assert.True(Ui.PumpUntil(() => page.IsReady));

            var node = Flatten(page.Tree.Nodes).First(n => n.Tag is PartsNode part && part.Id == "battery");
            page.Tree.SelectedNode = node;
            Assert.True(Ui.PumpUntil(() => page.Tree.SelectedNode is { Tag: PartsNode { Id: "battery" } }, 2_000));
            Ui.PumpUntil(() => false, 300);

            var lines = Enumerable.Range(0, page.LineCount).Select(page.RowAt).OfType<PartsRow>().ToArray();
            var status = Assert.Single(lines, r => r.Key == "status");
            Assert.Equal("Discharging", status.Text);
            Assert.Equal(Strings.Get("gui.hw.f.status"), status.Label);
            Assert.NotEqual(Strings.Get("gui.hw.col.status"), status.Label);
            Assert.Contains(lines, r => r.Key == "chargePercent");
            Assert.DoesNotContain(lines, r => r.Text.StartsWith('{'));
        });

        static IEnumerable<TreeNode> Flatten(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                yield return node;
                foreach (var child in Flatten(node.Nodes))
                {
                    yield return child;
                }
            }
        }
    }
}
