using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Checks.Build;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Collection;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Smbios;

namespace PcMieru.Gui.Tests;

/// <summary>WM_DEVICECHANGE makes the hardware provider forget its cache (B.md 6), for the three "device list changed" notifications only.</summary>
public class DeviceChangeTests
{
    private sealed class CountingHardware : IHardwareProvider
    {
        public int Invalidations;

        public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default) => throw new InvalidOperationException("a plug event must not read hardware");

        public void Invalidate() => Invalidations++;
    }

    private static Message Device(int message, long wParam) => Message.Create(0, message, (nint)wParam, 0);

    [Fact]
    public void Overview_does_not_create_part_details_and_leaving_parts_releases_them()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale(Language.En);
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            var sessions = 0;
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                StaticPartsSessionFactory = () =>
                {
                    sessions++;
                    return FakeStaticParts.CreateSession();
                },
            };
            using var form = new MainForm(context);
            form.Show();
            Assert.True(form.ShowPage("overview"));
            Assert.IsType<OverviewPage>(form.CurrentPage);
            Assert.Equal(0, sessions);
            var detailKeys = StaticHardwareStrings.CreateEntries().Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
            Assert.DoesNotContain(GuiStrings.All, e => detailKeys.Contains(e.Key));
            Assert.DoesNotContain(Strings.All, e => detailKeys.Contains(e.Key));

            Assert.True(form.ShowPage("hardware"));
            var page = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => page.IsReady && !page.HasPendingWork));
            Assert.Equal(1, sessions);
            Assert.NotEmpty(Assert.Single(page.Nodes, n => n.Id == "cpu").StaticFields);
            Assert.Empty(Assert.Single(page.Nodes, n => n.Id == "memory").StaticFields);
            Assert.Empty(Assert.Single(page.Nodes, n => n.Id == "board").StaticFields);

            Assert.True(form.ShowPage("overview"));
            Assert.True(page.IsDisposed);
            Assert.Empty(page.Nodes);
            Assert.Empty(page.Tree.Nodes);
            Assert.Equal(0, page.LineCount);
            Assert.DoesNotContain(Strings.All, e => detailKeys.Contains(e.Key));

            Assert.True(form.ShowPage("hardware"));
            var reopened = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.NotSame(page, reopened);
            Assert.True(Ui.PumpUntil(() => reopened.IsReady && !reopened.HasPendingWork));
            Assert.Equal(2, sessions);
        });
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void Parts_text_copy_matches_grid_labels_after_language_change_and_page_release(Language language)
    {
        string? copied = null;
        WithHardwarePage((form, page, hardware) =>
        {
            CheckCopy(page, language);
            var switched = language == Language.Ja ? Language.En : Language.Ja;
            Strings.Current = switched;
            page.ApplyLanguage();
            CheckCopy(page, switched);

            Assert.True(form.ShowPage("overview"));
            Assert.True(page.IsDisposed);
            hardware.HeldRead.SetResult(hardware.Info);
            Assert.True(form.ShowPage("hardware"));
            var reopened = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => reopened.IsReady));
            CheckCopy(reopened, switched);
        }, text => copied = text, hardware =>
        {
            var cpu = hardware.Info.Cpu.Data!;
            var memory = hardware.Info.Memory.Data!;
            var dimms = memory.Modules.ToArray();
            dimms[0] = dimms[0] with
            {
                Details = new(Value.Ok("BANK 0", "fake"), default, default, default, default, default, default),
            };
            hardware.Info = hardware.Info with
            {
                Cpu = Value.Ok(cpu with
                {
                    Details = new(default, default, default, default, Value.Ok(1, "fake"), default, default, []),
                }, "fake"),
                Memory = Value.Ok(memory with { Modules = dimms }, "fake"),
            };
            return FakeStaticParts.CreateSession;
        }, language, expertOpen: true);

        void CheckCopy(HardwarePage page, Language current)
        {
            foreach (var id in new[] { "cpu", "memory", "board" })
            {
                page.Tree.SelectedNode = page.Tree.Nodes.Cast<TreeNode>().Single(n => ((PartsNode)n.Tag!).Id == id);
                Assert.True(Ui.PumpUntil(() => PartsModel.Find(page.Nodes, id)!.StaticFields.Count > 0));
            }

            var copy = Assert.IsType<Button>(Assert.Single(page.Controls.Find("partsCopyText", true)));
            Assert.True(page.RedactBox.Checked);
            copied = null;
            copy.PerformClick();
            var output = Assert.IsType<string>(copied);
            var lines = output.Split('\n');
            var groups = current == Language.Ja ? "プロセッサグループ数" : "Processor groups";
            var bank = current == Language.Ja ? "バンク位置" : "Bank locator";
            Assert.Contains(lines, line => line.StartsWith($"- {groups}: ", StringComparison.Ordinal));
            Assert.Contains(lines, line => line.StartsWith($"- {bank}: ", StringComparison.Ordinal));
            Assert.DoesNotContain(lines, line => line.StartsWith("- Processor Groups: ", StringComparison.Ordinal)
                || line.StartsWith("- Bank Locator: ", StringComparison.Ordinal));

            var displayed = CollectLabels(page.Tree.Nodes).ToArray();
            var exported = output.Split("\n#").Skip(1).Select(section => section.Split('\n').Skip(1)
                .Where(line => line.StartsWith("- ", StringComparison.Ordinal))
                .Select(line => line[2..line.IndexOf(": ", StringComparison.Ordinal)]).Order().ToArray()).ToArray();
            Assert.Equal(displayed.Length, exported.Length);
            for (var i = 0; i < displayed.Length; i++)
            {
                Assert.Equal(displayed[i], exported[i]);
            }

            IEnumerable<string[]> CollectLabels(TreeNodeCollection nodes)
            {
                foreach (TreeNode node in nodes)
                {
                    node.EnsureVisible();
                    page.Tree.SelectedNode = node;
                    // The GPU page also shows a live block (SPEC-1208 3.3, 6). Those rows are readings taken while the view is open, not part of the
                    // collected model, so the text copy never carries them: compare only the rows that come from the model.
                    yield return Enumerable.Range(0, page.LineCount).Select(page.RowAt)
                        .OfType<PartsRow>().Where(row => !row.Key.StartsWith(GpuLiveRows.KeyPrefix, StringComparison.Ordinal))
                        .Select(row => row.Label).Order().ToArray();
                    foreach (var child in CollectLabels(node.Nodes))
                    {
                        yield return child;
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(0x0218, 0x0012)] // WM_POWERBROADCAST, PBT_APMRESUMEAUTOMATIC
    [InlineData(0x0219, 0x0018)] // WM_DEVICECHANGE, DBT_CONFIGCHANGED
    [InlineData(0x0219, 0x0007)] // WM_DEVICECHANGE, DBT_DEVNODES_CHANGED
    public void Memory_total_and_slot_details_refresh_together_after_a_notification(int message, int wParam)
    {
        WithHardwarePage((form, page, hardware) =>
        {
            page.Tree.SelectedNode = page.Tree.Nodes[1];
            Assert.True(Ui.PumpUntil(() => page.Nodes[1].StaticFields.Count > 0));
            var before = page.Nodes[1];
            var beforeFields = before.StaticFields;
            var total = Total(before);
            var oldTotal = hardware.Info.Memory.Data!.TotalBytes;
            var fresh = FakeHardwareData.Create(HardwareRefresh.InitialTime.AddSeconds(2));

            SendNotification(form, message, wParam);
            Assert.Equal(2, hardware.Calls);
            Assert.Equal(1, hardware.Invalidations);
            Assert.Same(before, page.Nodes[1]); // held root: keep the previous pair visible together
            Assert.Same(beforeFields, page.Nodes[1].StaticFields);
            hardware.HeldRead.SetResult(fresh);

            Assert.True(Ui.PumpUntil(() => page.IsReady && !page.HasPendingWork));
            var after = page.Nodes[1];
            Assert.NotSame(beforeFields, after.StaticFields);
            Assert.Equal(8L << 30, oldTotal.Data);
            Assert.NotEqual(total, Total(after));
            var slotBytes = after.Children.SelectMany(n => n.StaticFields)
                .Where(f => f.Key == "capacityBytes").Sum(f => f.Value.Data?.Int64 ?? 0);
            Assert.Equal(fresh.Memory.Data!.TotalBytes.Data, slotBytes);
        });

        static string Total(PartsNode memory) => Assert.Single(PartsModel.Rows(memory), r => r.Key == "totalBytes").Text;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void F5_failure_or_cancellation_restores_both_copies_of_the_displayed_parts(bool canceled)
    {
        var copies = new List<string>();
        WithHardwarePage((_, page, hardware) =>
        {
            var previous = page.Nodes[0];
            var copyText = Assert.IsType<Button>(Assert.Single(page.Controls.Find("partsCopyText", true)));
            var copyJson = Assert.IsType<Button>(Assert.Single(page.Controls.Find("partsCopyJson", true)));
            Assert.True(copyText.Enabled);
            Assert.True(copyJson.Enabled);
            copyText.PerformClick();
            copyJson.PerformClick();
            Assert.Equal(2, copies.Count);

            page.RefreshNow(); // MainForm's F5 handler calls this.
            Assert.Equal(2, hardware.Calls);
            Assert.False(copyText.Enabled);
            Assert.False(copyJson.Enabled);
            if (canceled)
            {
                hardware.HeldRead.SetCanceled();
            }
            else
            {
                hardware.HeldRead.SetException(new InvalidOperationException("fixture refresh failed"));
            }

            Assert.True(Ui.PumpUntil(() => !page.HasPendingWork));
            Assert.Same(previous, page.Nodes[0]);
            Assert.True(copyText.Enabled);
            Assert.True(copyJson.Enabled);
            copyText.PerformClick();
            copyJson.PerformClick();
            Assert.Equal(new[] { copies[0], copies[1], copies[0], copies[1] }, copies);
        }, copies.Add);
    }

    [Theory]
    [InlineData("CPU0", "CPU1", false, "no unambiguous Type 4 socket mapping")]
    [InlineData("CPU0", "CPU1", true, "no unambiguous Type 4 socket mapping")]
    [InlineData("To Be Filled By O.E.M.", null, false, "firmware left a template string")]
    [InlineData("To Be Filled By O.E.M.", null, true, "firmware left a template string")]
    public void CPU_socket_text_copy_matches_the_display_before_and_after_F5_failure_or_cancellation(
        string firstSocket, string? secondSocket, bool canceled, string reason)
    {
        var copies = new List<string>();
        WithHardwarePage((_, page, hardware) =>
        {
            var copyText = Assert.IsType<Button>(Assert.Single(page.Controls.Find("partsCopyText", true)));
            var copyJson = Assert.IsType<Button>(Assert.Single(page.Controls.Find("partsCopyJson", true)));
            var before = CopyAndCheckSocket();

            page.RefreshNow();
            Assert.Equal(2, hardware.Calls);
            if (canceled)
            {
                hardware.HeldRead.SetCanceled();
            }
            else
            {
                hardware.HeldRead.SetException(new InvalidOperationException("fixture refresh failed"));
            }

            Assert.True(Ui.PumpUntil(() => !page.HasPendingWork));
            Assert.Equal(before, CopyAndCheckSocket());
            Assert.Equal("Socket (SMBIOS designation)", before.Label);

            PartsRow CopyAndCheckSocket()
            {
                var row = Assert.Single(Enumerable.Range(0, page.LineCount).Select(page.RowAt).OfType<PartsRow>(),
                    r => r.Key == "socket");
                Assert.Equal(ValueStatus.Unsupported, row.Status);
                Assert.Equal(Fmt.Dash, row.Text);
                Assert.Equal(reason, row.Detail);

                copies.Clear();
                copyText.PerformClick();
                copyJson.PerformClick();
                Assert.Equal(2, copies.Count);
                var socketLine = Assert.Single(copies[0].Split('\n'), line => line.StartsWith($"- {row.Label}: ", StringComparison.Ordinal));
                Assert.Equal($"- {row.Label}: {row.Text} ({PartsModel.StatusText(row.Status)}: {row.Detail})", socketLine);
                var reported = JsonNode.Parse(copies[1])!["cpu"]!["value"]!["socket"]!;
                Assert.Equal("ok", reported["status"]!.GetValue<string>());
                Assert.Equal("smbios:type4", reported["source"]!.GetValue<string>());
                Assert.Equal(firstSocket, reported["value"]!.GetValue<string>());
                return row;
            }
        }, copies.Add, hardware =>
        {
            var records = Type4(firstSocket);
            if (secondSocket is not null)
            {
                records = [.. records, .. Type4(secondSocket)];
            }

            var firmware = Value.Ok(SmbiosTable.ParseStructures(records, 3, 5), "fixture");
            var packages = secondSocket is null ? 1 : 2;
            var topology = Value.Ok(new CpuTopology(8, 16, packages, 1, 1, 8, new Dictionary<int, int>(), []), "fixture");
            var cpu = hardware.Info.Cpu;
            var reported = firmware.Data!.First(4)!.Str(0x04)!;
            hardware.Info = hardware.Info with { Cpu = cpu with { Data = cpu.Data! with { Socket = Value.Ok(reported, "smbios:type4") } } };
            return () => new StaticPartsSession(() => firmware, (_, table) =>
                CpuStaticDetails.Build(new CpuIdDetails((_, _) => null), topology, table,
                    _ => Value.Ok(false, "fixture"), () => Value.Ok(0UL, "fixture"), _ => false));
        });

        static byte[] Type4(string name)
        {
            var record = new byte[0x1A];
            record[0] = 4;
            record[1] = 0x1A;
            record[0x04] = 1;
            record[0x18] = 0x40; // Socket populated.
            return [.. record, .. Encoding.ASCII.GetBytes(name), 0, 0];
        }
    }

    [Fact]
    public void Resume_while_the_parts_page_is_hidden_and_retained_refreshes_it_on_return()
    {
        WithHardwarePage((form, page, hardware) =>
        {
            var previous = page.Nodes[0].StaticFields;
            Assert.NotEmpty(previous);
            var code = new HeldBuildCode();
            page.BuildCodeProvider = code;
            page.BuildCodeButton.PerformClick();
            Assert.True(page.HasPendingWork);
            try
            {
                Assert.True(form.ShowPage("overview"));
                Assert.False(page.IsDisposed);
                SendNotification(form, 0x0218, 0x0012);
                Assert.Equal(1, hardware.Calls);
                Assert.True(form.ShowPage("hardware"));
                Assert.Same(page, form.CurrentPage);
                Assert.Equal(2, hardware.Calls);
                Assert.False(page.IsReady);
                Assert.Empty(page.Nodes);
                var copyText = Assert.IsType<Button>(Assert.Single(page.Controls.Find("partsCopyText", true)));
                var copyJson = Assert.IsType<Button>(Assert.Single(page.Controls.Find("partsCopyJson", true)));
                Assert.False(copyText.Enabled);
                Assert.False(copyJson.Enabled);
                hardware.HeldRead.SetResult(FakeHardwareData.Create(HardwareRefresh.InitialTime.AddSeconds(2)));
                Assert.True(Ui.PumpUntil(() => page.IsReady));
                Assert.True(copyText.Enabled);
                Assert.True(copyJson.Enabled);
                Assert.NotSame(previous, page.Nodes[0].StaticFields);
                Assert.NotEmpty(page.Nodes[0].StaticFields);
            }
            finally
            {
                hardware.HeldRead.TrySetCanceled();
                code.Read.TrySetException(new InvalidOperationException("fixture finished"));
                Assert.True(Ui.PumpUntil(() => !page.HasPendingWork));
            }
        });
    }

    [Fact]
    public void Performance_F5_during_the_first_parts_read_refreshes_both_memory_generations()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale(Language.En);
            var hardware = new HeldFirstMemoryRead();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, r => r.Set<IHardwareProvider>(hardware));
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                HardwareView = new("memory", null, [], 0, 0),
                StaticPartsSessionFactory = hardware.CreateSession,
            };
            using var form = new MainForm(context);
            form.Show();
            try
            {
                Assert.True(form.ShowPage("hardware"));
                var page = Assert.IsType<HardwarePage>(form.CurrentPage);
                Assert.False(page.IsReady);
                Assert.Equal(8, hardware.FirstFirmwareGiB);
                Assert.True(form.ShowPage("performance"));
                form.CurrentPage.RefreshNow(); // MainForm's F5 handler calls this.
                Assert.Equal(1, hardware.Invalidations);
                Assert.True(form.ShowPage("hardware"));
                Assert.Same(page, form.CurrentPage);
                Assert.False(page.IsReady);

                hardware.Release();
                Assert.True(Ui.PumpUntil(() => page.IsReady && !page.HasPendingWork));
                var memory = Assert.Single(page.Nodes, n => n.Id == "memory");
                var total = Assert.Single(PartsModel.Rows(memory), r => r.Key == "totalBytes");
                Assert.Equal(Fmt.Bytes(16L << 30), total.Text);
                var capacity = Assert.Single(memory.Children.SelectMany(n => n.StaticFields), f => f.Key == "capacityBytes");
                Assert.Equal(16L << 30, capacity.Value.Data?.Int64);
            }
            finally
            {
                hardware.Release();
            }
        });
    }

    private sealed class HeldFirstMemoryRead : IHardwareProvider
    {
        private readonly TaskCompletionSource<HardwareInfo> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _capacityGiB = 8;
        private bool _started;
        public int FirstFirmwareGiB { get; private set; }
        public int Invalidations { get; private set; }

        public StaticPartsSession CreateSession()
        {
            var capacity = _capacityGiB;
            FirstFirmwareGiB = FirstFirmwareGiB == 0 ? capacity : FirstFirmwareGiB;
            var device = new byte[0x1D];
            device[0] = 17;
            device[1] = 0x1B;
            device[0x0D] = (byte)(capacity * 4); // The two-byte capacity in MiB.
            var firmware = Value.Ok(SmbiosTable.ParseStructures(device, 3, 5), "fixture");
            return new StaticPartsSession(() => firmware);
        }

        public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default)
        {
            if (category == HardwareCategory.All && !_started)
            {
                _started = true;
                return _first.Task;
            }

            return Task.FromResult(Read(_capacityGiB));
        }

        public void Release() => _first.TrySetResult(Read(8));

        public void Invalidate()
        {
            Invalidations++;
            _capacityGiB = 16;
        }

        private static HardwareInfo Read(int capacity)
        {
            var info = FakeHardwareData.Create(HardwareRefresh.InitialTime);
            return info with { Memory = info.Memory with
                {
                    Data = info.Memory.Data! with { TotalBytes = Value.Ok((long)capacity << 30, "fixture") },
                } };
        }
    }

    private static void SendNotification(MainForm form, int message, int wParam) =>
        typeof(MainForm).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, [Device(message, wParam)]);

    private static void WithHardwarePage(Action<MainForm, HardwarePage, HardwareRefresh> test, Action<string>? clipboard = null,
        Func<HardwareRefresh, Func<StaticPartsSession>>? configure = null, Language language = Language.En, bool expertOpen = false)
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale(language);
            var hardware = new HardwareRefresh();
            var memory = hardware.Info.Memory;
            hardware.Info = hardware.Info with { Memory = memory with
                {
                    Data = memory.Data! with { TotalBytes = Value.Ok(8L << 30, "fixture") },
                } };
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, r => r.Set<IHardwareProvider>(hardware));
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            var settings = new GuiSettings();
            settings.SetBool("hw.expert", expertOpen);
            var context = new GuiContext(services, pump, theme, settings)
            {
                StaticPartsSessionFactory = configure?.Invoke(hardware),
            };
            if (clipboard is not null)
            {
                context.ClipboardWriter = clipboard;
            }
            using var form = new MainForm(context);
            form.Show();
            Assert.True(form.ShowPage("hardware"));
            var page = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => page.IsReady));
            try
            {
                test(form, page, hardware);
            }
            finally
            {
                hardware.HeldRead.TrySetCanceled();
            }
        });
    }

    private sealed class HeldBuildCode : IBuildCodeProvider
    {
        public TaskCompletionSource<BuildCodeResult> Read { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<BuildCodeResult> CreateAsync(CancellationToken ct) => Read.Task;
    }

    [Fact]
    public void Returning_to_hardware_before_cancel_finishes_retries_the_pending_refresh()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            var hardware = new HardwareRefresh();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, r => r.Set<IHardwareProvider>(hardware));
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            using var form = new MainForm(new GuiContext(services, pump, theme, new GuiSettings()));
            form.Show();
            Assert.True(form.ShowPage("hardware"));
            var page = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => page.IsReady));
            var stamp = Assert.IsType<Label>(Assert.Single(page.Controls.Find("partsStamp", true)));
            var previous = stamp.Text;

            page.RefreshNow();
            Assert.Equal(2, hardware.Calls);
            Assert.Equal(1, hardware.Invalidations);
            Assert.True(form.ShowPage("overview"));
            Assert.True(hardware.RefreshToken.IsCancellationRequested);
            Assert.True(form.ShowPage("hardware"));
            Assert.Same(page, form.CurrentPage);
            Assert.Equal(2, hardware.Calls);

            hardware.HeldRead.SetCanceled(hardware.RefreshToken);
            Assert.True(Ui.PumpUntil(() => hardware.Calls == 3 && page.IsReady));
            Assert.NotEqual(previous, stamp.Text);
        });
    }

    [Fact]
    public void F5_during_the_first_read_of_recreated_hardware_refreshes_once_after_it()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            var hardware = new HardwareRefresh();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, r => r.Set<IHardwareProvider>(hardware));
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            using var form = new MainForm(new GuiContext(services, pump, theme, new GuiSettings()));
            form.Show();
            Assert.True(form.ShowPage("hardware"));
            var first = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => first.IsReady));
            Assert.True(form.ShowPage("overview"));
            Assert.True(first.IsDisposed);
            Assert.True(form.ShowPage("hardware"));
            var recreated = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.NotSame(first, recreated);
            Assert.Equal(2, hardware.Calls);

            recreated.RefreshNow(); // The handler MainForm calls for F5.
            recreated.RefreshNow();
            Assert.Equal(2, hardware.Calls);
            Assert.Equal(0, hardware.Invalidations);
            hardware.HeldRead.SetResult(FakeHardwareData.Create(HardwareRefresh.InitialTime.AddSeconds(2)));

            Assert.True(Ui.PumpUntil(() => !recreated.HasPendingWork));
            Assert.True(recreated.IsReady);
            Assert.Equal(1, hardware.Invalidations);
            Assert.Equal(3, hardware.Calls);
            Assert.Equal(1, hardware.InvalidationsAtLastRead);
        });
    }

    [Fact]
    public void F5_queued_during_hardware_read_survives_page_release()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            var hardware = new HardwareRefresh();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true }, r => r.Set<IHardwareProvider>(hardware));
            using var pump = new SnapshotPump(services, 5000);
            using var theme = new ThemeService(ThemeMode.Light);
            using var form = new MainForm(new GuiContext(services, pump, theme, new GuiSettings()));
            form.Show();
            Assert.True(form.ShowPage("hardware"));
            var first = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => first.IsReady));
            Assert.True(form.ShowPage("overview"));
            Assert.True(first.IsDisposed);
            Assert.True(form.ShowPage("hardware"));
            var reading = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.NotSame(first, reading);
            Assert.Equal(2, hardware.Calls);

            reading.RefreshNow(); // The handler MainForm calls for F5.
            reading.RefreshNow();
            Assert.Equal(0, hardware.Invalidations);
            Assert.True(form.ShowPage("overview"));
            Assert.True(hardware.RefreshToken.IsCancellationRequested);
            hardware.HeldRead.SetCanceled(hardware.RefreshToken);
            Assert.True(Ui.PumpUntil(() => reading.IsDisposed));
            Assert.Equal(2, hardware.Calls);

            Assert.True(form.ShowPage("hardware"));
            var recreated = Assert.IsType<HardwarePage>(form.CurrentPage);
            Assert.NotSame(reading, recreated);
            Assert.True(Ui.PumpUntil(() => recreated.IsReady && !recreated.HasPendingWork));
            Assert.Equal(1, hardware.InvalidationsAtLastRead);
            Assert.Equal(1, hardware.Invalidations);
            Assert.Equal(3, hardware.Calls);

            Assert.True(form.ShowPage("overview"));
            Assert.True(recreated.IsDisposed);
            Assert.True(form.ShowPage("hardware"));
            Assert.True(Ui.PumpUntil(() => form.CurrentPage.IsReady));
            Assert.Equal(1, hardware.Invalidations);
            Assert.Equal(4, hardware.Calls);
        });
    }

    private sealed class HardwareRefresh : IHardwareProvider
    {
        public static readonly DateTime InitialTime = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

        public HardwareInfo Info { get; set; } = FakeHardwareData.Create(InitialTime.AddSeconds(1));

        public TaskCompletionSource<HardwareInfo> HeldRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken RefreshToken { get; private set; }

        public int Calls { get; private set; }

        public int Invalidations { get; private set; }

        public int InvalidationsAtLastRead { get; private set; }

        public Task<HardwareInfo> GetAsync(HardwareCategory category, CancellationToken ct = default)
        {
            InvalidationsAtLastRead = Invalidations;
            if (++Calls == 2)
            {
                RefreshToken = ct;
                return HeldRead.Task;
            }

            return Task.FromResult(Calls == 1 ? Info : FakeHardwareData.Create(InitialTime.AddSeconds(Calls)));
        }

        public void Invalidate() => Invalidations++;
    }

    [Theory]
    [InlineData(0x0007)] // DBT_DEVNODES_CHANGED
    [InlineData(0x8000)] // DBT_DEVICEARRIVAL
    [InlineData(0x8004)] // DBT_DEVICEREMOVECOMPLETE
    public void A_device_list_change_drops_the_cache_and_reads_nothing(int wParam)
    {
        var hardware = new CountingHardware();

        var handled = DeviceChange.Handle(Device(DeviceChange.WmDeviceChange, wParam), hardware);

        Assert.True(handled);
        Assert.Equal(1, hardware.Invalidations);
    }

    [Theory]
    [InlineData(0x0017)] // DBT_QUERYCHANGECONFIG
    [InlineData(0x0018)] // DBT_CONFIGCHANGED
    [InlineData(0x8001)] // DBT_DEVICEQUERYREMOVE
    [InlineData(0x8003)] // DBT_DEVICEREMOVEPENDING
    [InlineData(0x0000)]
    public void Other_device_notifications_leave_the_cache_alone(int wParam)
    {
        var hardware = new CountingHardware();

        Assert.False(DeviceChange.Handle(Device(DeviceChange.WmDeviceChange, wParam), hardware));
        Assert.Equal(0, hardware.Invalidations);
    }

    [Fact]
    public void Another_window_message_with_the_same_number_in_wParam_is_not_a_device_change()
    {
        var hardware = new CountingHardware();

        Assert.False(DeviceChange.Handle(Device(0x0113 /* WM_TIMER */, 0x0007), hardware));
        Assert.Equal(0, hardware.Invalidations);
    }

    [Theory]
    [InlineData(0x0218, 0x0012, true)] // WM_POWERBROADCAST, PBT_APMRESUMEAUTOMATIC
    [InlineData(0x0218, 0x0004, false)] // PBT_APMSUSPEND
    [InlineData(0x0219, 0x0018, true)] // WM_DEVICECHANGE, DBT_CONFIGCHANGED
    [InlineData(0x0219, 0x0017, false)] // DBT_QUERYCHANGECONFIG
    public void Static_parts_invalidate_on_resume_or_configuration_change(int message, int wParam, bool expected) =>
        Assert.Equal(expected, DeviceChange.AffectsStaticDetails(message, (nint)wParam));

    [Fact]
    public void The_main_form_routes_the_message_through_it()
    {
        var source = File.ReadAllText(Path.Combine(Harness.GuiSource, "Shell", "MainForm.cs"));
        Assert.Contains("WndProc(ref Message m)", source, StringComparison.Ordinal);
        Assert.Contains("DeviceChange.Handle(m, _context.Services.Hardware)", source, StringComparison.Ordinal);
    }
}
