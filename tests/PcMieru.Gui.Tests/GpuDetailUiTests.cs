using System.Globalization;
using System.Text.Json.Nodes;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The live GPU block of the parts page (SPEC-1208 3.3 and 6): its rows (fixed order, a status and a time on each), its words in both languages,
/// and the subscription, which exists only while one GPU is shown and ends when the view is left. Runs on the <c>--fakes</c> sensor client.
/// </summary>
public class GpuDetailUiTests
{
    private const string GpuNode = "gpu.0";

    [Fact]
    public void Every_detail_field_has_a_label_in_both_languages()
    {
        using var locale = Harness.Locale(Language.En);
        foreach (var key in GpuDetailFields.Keys)
        {
            var id = GpuDetailStrings.LabelPrefix + key;
            Assert.Contains(GpuDetailStrings.All, e => e.Key == id && e.Ja.Length > 0 && e.En.Length > 0);
            Assert.DoesNotContain("[", Strings.Get(id, Language.Ja), StringComparison.Ordinal);
            Assert.DoesNotContain("[", Strings.Get(id, Language.En), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Fan_target_and_measured_and_the_three_powers_are_named_apart()
    {
        using var locale = Harness.Locale(Language.En);
        string Label(string key) => Strings.Get(GpuDetailStrings.LabelPrefix + key, Language.En);

        var names = new[] { "fanTargetPercent", "fanTargetRpm", "fanMeasuredRpm", "gpuPowerWatts", "boardPowerWatts", "powerLimitWatts" }.Select(Label).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Contains("target", Label("fanTargetRpm"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("measured", Label("fanMeasuredRpm"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("board", Label("boardPowerWatts"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit", Label("powerLimitWatts"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Without_a_reading_the_block_still_has_every_row_in_order_and_says_it_is_waiting()
    {
        using var locale = Harness.Locale(Language.En);

        var rows = GpuLiveRows.Build(null);

        Assert.Equal(GpuDetailFields.Keys.Select(k => GpuLiveRows.KeyPrefix + k), rows.Select(r => r.Key));
        Assert.All(rows, r =>
        {
            Assert.Equal(ValueStatus.NotCollected, r.Status);
            Assert.Equal(Fmt.Dash, r.Text);
            Assert.Null(r.Stamp);
            Assert.Equal(Strings.Get("gui.gpu.waiting"), r.Detail);
        });
    }

    [Fact]
    public void A_place_with_no_reader_gives_unsupported_rows_with_one_reason()
    {
        using var locale = Harness.Locale(Language.En);

        var rows = GpuLiveRows.NoReader();

        Assert.Equal(GpuDetailFields.Keys.Count, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(ValueStatus.Unsupported, r.Status);
            Assert.Equal(Fmt.Dash, r.Text);
            Assert.Equal(Strings.Get("gui.gpu.noReader"), r.Detail);
            Assert.Null(r.Stamp);
        });
    }

    [Fact]
    public async Task A_read_row_has_text_and_a_time_and_a_missing_row_keeps_its_place_with_its_reason()
    {
        using var locale = Harness.Locale(Language.En);
        using var client = new FakeGpuDetailClient();
        client.SetGpuDetail(FakeGpuDetailClient.GpuId);
        var reading = (await client.ReadGpuDetailAsync(FakeGpuDetailClient.GpuId)).Reading!;
        var at = new DateTimeOffset(2026, 12, 10, 9, 8, 7, TimeSpan.Zero);
        var sample = new GpuDetailSample(GpuDetailFields.Items(reading), reading.CapturedMonotonicUs, at, "nvml", new HashSet<string>(StringComparer.Ordinal), false);

        var rows = GpuLiveRows.Build(sample);

        Assert.Equal(GpuDetailFields.Keys.Select(k => GpuLiveRows.KeyPrefix + k), rows.Select(r => r.Key));
        var stamp = at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        var width = Assert.Single(rows, r => r.Key == "live.pcieWidth");
        Assert.Equal(ValueStatus.Ok, width.Status);
        Assert.Equal("x16", width.Text);
        Assert.Equal(stamp, width.Stamp);
        Assert.Equal("Gen 4", Assert.Single(rows, r => r.Key == "live.pcieGeneration").Text);
        Assert.Equal("2610 MHz", Assert.Single(rows, r => r.Key == "live.gpuClockMhz").Text);

        var hotspot = Assert.Single(rows, r => r.Key == "live.hotspotC");
        Assert.Equal(ValueStatus.Unsupported, hotspot.Status);
        Assert.Equal(Fmt.Dash, hotspot.Text);
        Assert.Null(hotspot.Stamp);
        Assert.Contains("no hotspot", hotspot.Detail);
        Assert.NotEqual(Assert.Single(rows, r => r.Key == "live.temperatureC").Text, hotspot.Text);
        Assert.Equal(ValueStatus.Unsupported, Assert.Single(rows, r => r.Key == "live.fanMeasuredRpm").Status);
        Assert.Equal(ValueStatus.Ok, Assert.Single(rows, r => r.Key == "live.fanTargetRpm").Status);
    }

    [Fact]
    public async Task A_value_that_arrived_late_says_so_in_its_time()
    {
        using var locale = Harness.Locale(Language.En);
        using var client = new FakeGpuDetailClient();
        client.SetGpuDetail(FakeGpuDetailClient.GpuId);
        var reading = (await client.ReadGpuDetailAsync(FakeGpuDetailClient.GpuId)).Reading!;
        var at = new DateTimeOffset(2026, 12, 10, 9, 8, 7, TimeSpan.Zero);
        var sample = new GpuDetailSample(GpuDetailFields.Items(reading), reading.CapturedMonotonicUs, at, "nvml", new HashSet<string>(StringComparer.Ordinal), true);

        var stamp = Assert.Single(GpuLiveRows.Build(sample), r => r.Key == "live.pcieWidth").Stamp;

        Assert.Contains(at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), stamp);
        Assert.Contains("late", stamp);
    }

    [Fact]
    public void Only_the_node_of_one_gpu_is_a_gpu_item()
    {
        PartsNode Node(string id, JsonObject? props) => new(id, null, id, "gpu", null, props);
        var props = new JsonObject();

        Assert.True(GpuLiveRows.IsGpuItem(Node("gpu.0", props)));
        Assert.True(GpuLiveRows.IsGpuItem(Node("gpu.12", props)));
        Assert.False(GpuLiveRows.IsGpuItem(Node("gpu", props)));
        Assert.False(GpuLiveRows.IsGpuItem(Node("gpu.", props)));
        Assert.False(GpuLiveRows.IsGpuItem(Node("gpu.0.static.vbios", props)));
        Assert.False(GpuLiveRows.IsGpuItem(Node("memory.0", props)));
        Assert.False(GpuLiveRows.IsGpuItem(Node("gpu.0", null)));
    }

    [Fact]
    public void The_identity_comes_only_from_values_that_were_read()
    {
        var read = new PartsNode("gpu.0", null, "g", "gpu", null, new JsonObject
        {
            ["luid"] = new JsonObject { ["status"] = "ok", ["source"] = "dxgi", ["value"] = "luid_0x0_0x1" },
            ["details"] = new JsonObject { ["pciLocation"] = new JsonObject { ["status"] = "ok", ["source"] = "pnp", ["value"] = "PCI bus 1, device 0, function 0" } },
        });
        var missing = new PartsNode("gpu.1", null, "g", "gpu", null, new JsonObject
        {
            ["luid"] = new JsonObject { ["status"] = "unsupported", ["source"] = "dxgi", ["value"] = "luid_0x0_0x2" },
            ["details"] = new JsonObject { ["pciLocation"] = new JsonObject { ["status"] = "denied", ["source"] = "pnp" } },
        });

        var (luid, pci) = GpuLiveRows.Identity(read);
        Assert.Equal("luid_0x0_0x1", luid);
        Assert.Equal("PCI bus 1, device 0, function 0", pci);
        var (missingLuid, missingPci) = GpuLiveRows.Identity(missing);
        Assert.Null(missingLuid);
        Assert.Null(missingPci);
        var (noLuid, noPci) = GpuLiveRows.Identity(new PartsNode("gpu.2", null, "g", "gpu", null, null));
        Assert.Null(noLuid);
        Assert.Null(noPci);
    }

    [Fact]
    public void The_line_under_the_list_names_the_source_and_the_note()
    {
        using var locale = Harness.Locale(Language.En);
        var plain = new PartsRow("live.pcieWidth", "PCIe", "x16", ValueStatus.Ok, "nvml", null, false, "09:08:07");
        var noted = plain with { Detail = "link maximum" };

        Assert.Contains("nvml", GpuLiveRows.SourceLine(plain));
        var line = GpuLiveRows.SourceLine(noted);
        Assert.Contains("nvml", line);
        Assert.Contains("link maximum", line);
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void The_subscription_follows_the_selected_gpu_and_ends_when_the_view_is_left(Language language)
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig(language);
            using var page = new HardwarePage(rig.Context);
            Assert.NotEqual(nint.Zero, page.Tree.Handle); // AfterSelect requires a native tree handle.
            page.OnActivated();
            Assert.True(Ui.PumpUntil(() => page.IsReady));

            // The overview and a part that is not a GPU never subscribe.
            Assert.Null(page.LiveGpuNode);
            Assert.Null(rig.Context.FakeGpuDetail?.Subscribed);
            Select(page, "cpu");
            Assert.Null(page.LiveGpuNode);
            Assert.Null(rig.Context.FakeGpuDetail?.Subscribed);
            Assert.DoesNotContain(Enumerable.Range(0, page.LineCount), i => page.RowAt(i)?.Key.StartsWith(GpuLiveRows.KeyPrefix, StringComparison.Ordinal) == true);

            // One GPU: it is subscribed, and the live block fills in its own time.
            Select(page, GpuNode);
            Assert.Equal(GpuNode, page.LiveGpuNode);
            Assert.True(Ui.PumpUntil(() => rig.Context.FakeGpuDetail?.Subscribed == FakeGpuDetailClient.GpuId));
            Assert.True(Ui.PumpUntil(() => LiveRow(page, "pcieWidth")?.Status == ValueStatus.Ok));
            var live = Enumerable.Range(0, page.LineCount).Select(page.RowAt).OfType<PartsRow>()
                .Where(r => r.Key.StartsWith(GpuLiveRows.KeyPrefix, StringComparison.Ordinal)).ToList();
            Assert.Equal(GpuDetailFields.Keys.Select(k => GpuLiveRows.KeyPrefix + k), live.Select(r => r.Key));
            var width = Assert.Single(live, r => r.Key == "live.pcieWidth");
            Assert.Equal(ValueStatus.Ok, width.Status);
            Assert.False(string.IsNullOrEmpty(width.Stamp));
            var hotspot = Assert.Single(live, r => r.Key == "live.hotspotC");
            Assert.Equal(ValueStatus.Unsupported, hotspot.Status);
            Assert.Equal(Fmt.Dash, hotspot.Text);
            Assert.Null(hotspot.Stamp);
            Assert.False(string.IsNullOrWhiteSpace(hotspot.Detail));
            var hotspotLine = Enumerable.Range(0, page.LineCount).Single(i => page.RowAt(i)?.Key == "live.hotspotC");
            Assert.Contains(hotspot.Detail!, page.Grid.CellTip?.Invoke(hotspotLine, 1) ?? "", StringComparison.Ordinal);
            Assert.Equal(Strings.Get(GpuDetailStrings.LabelPrefix + "hotspotC", language), hotspot.Label);

            // Another part ends it.
            Select(page, "cpu");
            Assert.Null(page.LiveGpuNode);
            Assert.Null(rig.Context.FakeGpuDetail!.Subscribed);

            // Back on the GPU it starts again; leaving the page ends it again.
            Select(page, GpuNode);
            Assert.True(Ui.PumpUntil(() => rig.Context.FakeGpuDetail!.Subscribed == FakeGpuDetailClient.GpuId));
            Assert.Equal(2, rig.Context.FakeGpuDetail!.Subscriptions);
            page.OnDeactivated();
            Assert.Null(page.LiveGpuNode);
            Assert.Null(rig.Context.FakeGpuDetail!.Subscribed);

            // Coming back to the page picks the same GPU up again; disposing the page ends it for good.
            page.OnActivated();
            Assert.True(Ui.PumpUntil(() => rig.Context.FakeGpuDetail!.Subscribed == FakeGpuDetailClient.GpuId));
            page.Dispose();
            Assert.Null(rig.Context.FakeGpuDetail!.Subscribed);
        });
    }

    [Fact]
    public void Leaving_the_hardware_view_for_another_page_releases_the_subscription()
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig(Language.En);
            using var page = new HardwarePage(rig.Context);
            Assert.NotEqual(nint.Zero, page.Tree.Handle);
            page.OnActivated();
            Assert.True(Ui.PumpUntil(() => page.IsReady));
            Select(page, GpuNode);
            Assert.True(Ui.PumpUntil(() => rig.Context.FakeGpuDetail?.Subscribed == FakeGpuDetailClient.GpuId));

            page.OnDeactivated(); // what the shell does when another page is shown

            Assert.Null(rig.Context.FakeGpuDetail!.Subscribed);
            Assert.Null(page.LiveGpuNode);
        });
    }

    [Fact]
    public void The_live_gpu_reading_stops_while_the_pc_sleeps_the_window_is_minimized_or_sampling_is_paused()
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig(Language.En);
            using var page = new HardwarePage(rig.Context);
            Assert.NotEqual(nint.Zero, page.Tree.Handle);
            page.OnActivated();
            Assert.True(Ui.PumpUntil(() => page.IsReady));
            Select(page, GpuNode);
            Assert.True(Ui.PumpUntil(() => rig.Context.FakeGpuDetail?.Subscribed == FakeGpuDetailClient.GpuId));

            // Sleep (WM_POWERBROADCAST suspend): the shell sets the flag and tells the page, as it does for the CPU live view.
            rig.Context.CpuLiveSuspended = true;
            page.OnLiveSuspendChanged();
            Assert.Null(rig.Context.FakeGpuDetail!.Subscribed);
            Assert.Equal(Strings.Get("gui.gpu.suspended"), LiveRow(page, "pcieWidth")!.Detail);
            Assert.Equal(ValueStatus.NotCollected, LiveRow(page, "pcieWidth")!.Status);
            rig.Context.CpuLiveSuspended = false;
            page.OnLiveSuspendChanged();
            Assert.True(Ui.PumpUntil(() => rig.Context.FakeGpuDetail!.Subscribed == FakeGpuDetailClient.GpuId));

            // Minimized (or hidden): the pump's slow mode.
            rig.Pump.SetSlowMode(true);
            Assert.Null(rig.Context.FakeGpuDetail!.Subscribed);
            rig.Pump.SetSlowMode(false);
            Assert.True(Ui.PumpUntil(() => rig.Context.FakeGpuDetail!.Subscribed == FakeGpuDetailClient.GpuId));

            // Paused by the user.
            rig.Pump.SetPaused(true);
            Assert.Null(rig.Context.FakeGpuDetail!.Subscribed);
            rig.Pump.SetPaused(false);
            Assert.True(Ui.PumpUntil(() => rig.Context.FakeGpuDetail!.Subscribed == FakeGpuDetailClient.GpuId));
        });
    }

    [Fact]
    public void One_poll_by_hand_fills_the_block_with_the_fake_reading()
    {
        Ui.Run(_ =>
        {
            using var rig = new Rig(Language.En);
            using var page = new HardwarePage(rig.Context);
            Assert.NotEqual(nint.Zero, page.Tree.Handle);
            page.OnActivated();
            Assert.True(Ui.PumpUntil(() => page.IsReady));
            Select(page, GpuNode);

            var poll = page.PollLiveNowAsync();
            Assert.True(Ui.PumpUntil(() => poll.IsCompleted && LiveRow(page, "pcieGeneration")?.Status == ValueStatus.Ok));
            Assert.Equal("Gen 4", LiveRow(page, "pcieGeneration")!.Text);
            Assert.Equal("x16", LiveRow(page, "pcieWidth")!.Text);
        });
    }

    private static void Select(HardwarePage page, string id)
    {
        // A GPU is an item below the "gpu" category (id "gpu.0"), not a top-level node: look through the whole tree, as the page's own lookup does.
        page.Tree.SelectedNode = Flatten(page.Tree.Nodes).Single(n => ((PartsNode)n.Tag!).Id == id);
        Assert.True(Ui.PumpUntil(() => page.Tree.SelectedNode is { Tag: PartsNode node } && node.Id == id, 2_000));
    }

    private static IEnumerable<TreeNode> Flatten(TreeNodeCollection nodes)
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

    private static PartsRow? LiveRow(HardwarePage page, string key) =>
        Enumerable.Range(0, page.LineCount).Select(page.RowAt).OfType<PartsRow>().FirstOrDefault(r => r.Key == GpuLiveRows.KeyPrefix + key);

    private sealed class Rig : IDisposable
    {
        private readonly IDisposable _locale;
        private readonly ThemeService _theme = new(ThemeMode.Light);

        public Rig(Language language)
        {
            _locale = Harness.Locale(language);
            Services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            Pump = new SnapshotPump(Services);
            Context = new GuiContext(Services, Pump, _theme, new GuiSettings());
            Dialogs.AutoAnswer = false; // dialogs never open and never wait for a click
            Dialogs.Log.Clear();
        }

        public PcMieruServices Services { get; }

        public SnapshotPump Pump { get; }

        public GuiContext Context { get; }

        public void Dispose()
        {
            Dialogs.AutoAnswer = null;
            Dialogs.Log.Clear();
            Pump.Dispose();
            Services.Dispose();
            _theme.Dispose();
            _locale.Dispose();
        }
    }
}
