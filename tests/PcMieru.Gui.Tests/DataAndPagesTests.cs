using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using PcMieru.Core;
using PcMieru.Core.Collection;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Sensors;
using PcMieru.Core.Reporting;

namespace PcMieru.Gui.Tests;

/// <summary>The pieces of the GUI that hold decisions but no window: classifier, session totals, heavy apps, report text, settings, pump.</summary>
public partial class DataAndPagesTests
{
    private static ProcessInfo Proc(uint pid, string name, double? cpu, long memory = 0, uint session = 1) =>
        new(
            new ProcessKey(pid, 1000 + pid),
            name,
            0,
            null,
            session,
            1,
            0,
            8,
            0,
            memory,
            0,
            0,
            0,
            cpu is { } c ? Value.Ok(c, "t") : Value.NotCollected<double>("t"),
            Value.NotCollected<double>("t"),
            Value.NotCollected<double>("t"),
            Value.NotCollected<double>("t"),
            Value.Ok(ProcessState.Running, "t"));

    // ---- ProcessClassifier ----

    [Fact]
    public void Classifier_reads_the_windows_on_the_very_first_refresh()
    {
        // Regression: the age counter started at int.MaxValue and overflowed, so the window list was never read.
        var reads = 0;
        var classifier = new ProcessClassifier(() =>
        {
            reads++;
            return [42u];
        });
        classifier.Refresh();
        Assert.Equal(1, reads);
        Assert.Equal(ProcessGroup.App, classifier.Classify(Proc(42, "app.exe", 1)));
    }

    [Fact]
    public void Classifier_then_reads_only_every_nth_refresh()
    {
        var reads = 0;
        var classifier = new ProcessClassifier(() =>
        {
            reads++;
            return [];
        });
        for (var i = 0; i < 10; i++)
        {
            classifier.Refresh(every: 5);
        }

        Assert.Equal(2, reads);
    }

    [Fact]
    public void Classifier_puts_a_window_owner_in_apps_session_zero_and_known_names_in_windows_and_the_rest_in_background()
    {
        var classifier = new ProcessClassifier(() => [10u, 11u]);
        classifier.Refresh();
        Assert.Equal(ProcessGroup.App, classifier.Classify(Proc(10, "notepad.exe", 1)));
        Assert.Equal(ProcessGroup.Windows, classifier.Classify(Proc(4, "System", 1, session: 0)));
        Assert.Equal(ProcessGroup.Windows, classifier.Classify(Proc(200, "svchost.exe", 1)));
        Assert.Equal(ProcessGroup.Background, classifier.Classify(Proc(300, "helper.exe", 1)));
        // A window in session 0 (a service with a dialog) is still a Windows part, not an app.
        Assert.Equal(ProcessGroup.Windows, classifier.Classify(Proc(11, "svc.exe", 1, session: 0)));
    }

    [Fact]
    public void Sample_data_classifier_gives_the_apps_group_a_member()
    {
        var classifier = ProcessClassifier.ForSampleData();
        classifier.Refresh();
        Assert.Equal(ProcessGroup.App, classifier.Classify(Proc(3, "chrome.exe", 1)));
        Assert.NotEqual(ProcessGroup.App, classifier.Classify(Proc(4, "chrome.exe", 1)));
    }

    private sealed class StubGroups(Func<ProcessKey, Value<ProcessGroup>> answer) : IProcessGroupSource
    {
        public Value<ProcessGroup> GroupOf(ProcessKey key) => answer(key);
    }

    [Fact]
    public void Classifier_takes_the_group_sources_verdict_over_its_own_rule()
    {
        // Pid 300 would be "background" by the local rule and 10 would be an app; the source says the opposite.
        var groups = new StubGroups(key => key.Pid switch
        {
            300 => Value.Ok(ProcessGroup.Windows, "stub"),
            10 => Value.Ok(ProcessGroup.Background, "stub"),
            _ => Value.Ok(ProcessGroup.App, "stub"),
        });
        var classifier = new ProcessClassifier(() => [10u], groups);
        classifier.Refresh();
        Assert.Equal(ProcessGroup.Windows, classifier.Classify(Proc(300, "helper.exe", 1)));
        Assert.Equal(ProcessGroup.Background, classifier.Classify(Proc(10, "notepad.exe", 1)));
        Assert.Equal(ProcessGroup.App, classifier.Classify(Proc(77, "svchost.exe", 1)));
    }

    [Fact]
    public void While_the_source_is_still_examining_a_process_it_is_background_not_a_guess_from_its_name()
    {
        // A look-alike "svchost.exe" must not show as a Windows part before its signature has been checked.
        var groups = new StubGroups(_ => Value.NotCollected<ProcessGroup>("stub", "examining"));
        var classifier = new ProcessClassifier(() => [], groups);
        classifier.Refresh();
        Assert.Equal(ProcessGroup.Background, classifier.Classify(Proc(200, "svchost.exe", 1)));
    }

    [Theory]
    [InlineData(ValueStatus.Unsupported)]
    [InlineData(ValueStatus.Error)]
    [InlineData(ValueStatus.Gone)]
    public void When_the_source_cannot_answer_the_local_rule_decides(ValueStatus status)
    {
        var groups = new StubGroups(_ => Value.Missing<ProcessGroup>(status, "stub"));
        var classifier = new ProcessClassifier(() => [10u], groups);
        classifier.Refresh();
        Assert.Equal(ProcessGroup.App, classifier.Classify(Proc(10, "notepad.exe", 1)));
        Assert.Equal(ProcessGroup.Windows, classifier.Classify(Proc(200, "svchost.exe", 1)));
        Assert.Equal(ProcessGroup.Background, classifier.Classify(Proc(300, "helper.exe", 1)));
    }

    // ---- UsersPage.BuildRows ----

    [Fact]
    public void Users_totals_leave_the_idle_process_out_but_still_count_it()
    {
        var sessions = new[] { new SessionInfo(1, "user", SessionConnectState.Active, "Console") };
        var rows = UsersPage.BuildRows(sessions, [Proc(0, "System Idle Process", 90, 8192), Proc(100, "a.exe", 5, 1000), Proc(101, "b.exe", 3, 2000)], new HashSet<uint>(), out _);
        var row = Assert.Single(rows);
        Assert.Equal(8, row.Cpu, 3);
        Assert.Equal(3000, row.MemoryBytes);
        Assert.Equal(3, row.ProcessCount);
    }

    [Fact]
    public void Users_totals_are_per_session_and_an_unknown_session_still_gets_a_row()
    {
        var sessions = new[] { new SessionInfo(1, "user", SessionConnectState.Active, "Console") };
        var rows = UsersPage.BuildRows(sessions, [Proc(100, "a.exe", 5, 10, session: 1), Proc(200, "s.exe", 2, 20, session: 0), Proc(300, "x.exe", 1, 30, session: 7)], new HashSet<uint>(), out _);
        Assert.Equal([0u, 1u, 7u], rows.Select(r => r.Session.SessionId).ToArray());
        Assert.Equal(SessionConnectState.Other, rows[0].Session.State);
        Assert.Equal(20, rows[0].MemoryBytes);
        Assert.Equal(10, rows[1].MemoryBytes);
        Assert.All(rows, r => Assert.True(r.IsSession));
    }

    [Fact]
    public void Users_partial_is_reported_only_when_a_signed_in_user_could_not_be_read()
    {
        var user = new[] { new SessionInfo(2, "other", SessionConnectState.Disconnected, null) };
        UsersPage.BuildRows(user, [Proc(1, "a.exe", 1, session: 2)], new HashSet<uint>(), out var readable);
        Assert.False(readable);

        UsersPage.BuildRows(user, [Proc(1, "a.exe", null, session: 2)], new HashSet<uint>(), out var unreadableCpu);
        Assert.True(unreadableCpu);

        UsersPage.BuildRows(user, [], new HashSet<uint>(), out var noProcesses);
        Assert.True(noProcesses);

        // A session without a user name (services) is not "someone we cannot see".
        var nobody = new[] { new SessionInfo(0, string.Empty, SessionConnectState.Other, "Services") };
        UsersPage.BuildRows(nobody, [], new HashSet<uint>(), out var service);
        Assert.False(service);
    }

    [Fact]
    public void Users_expanded_session_lists_its_processes_heaviest_first()
    {
        var sessions = new[] { new SessionInfo(1, "user", SessionConnectState.Active, "Console") };
        var rows = UsersPage.BuildRows(sessions, [Proc(1, "low.exe", 1), Proc(2, "high.exe", 50), Proc(3, "mid.exe", 10)], new HashSet<uint> { 1 }, out _);
        Assert.Equal(["high.exe", "mid.exe", "low.exe"], rows.Skip(1).Select(r => r.Process!.Name).ToArray());
        Assert.False(rows[1].IsSession);
    }

    // ---- TopApps ----

    [Fact]
    public void Top_apps_leave_out_the_idle_process_and_kernel_parts()
    {
        var processes = new[]
        {
            Proc(0, "System Idle Process", 95, 8192),
            Proc(4, "System", 1, 5L << 30, 0),
            Proc(90, "Memory Compression", 0, 4L << 30, 0),
            Proc(100, "chrome.exe", 5, 1L << 30),
        };
        var apps = TopApps.Compute(processes, _ => null);
        Assert.Equal(["chrome"], apps.Select(a => a.Name).ToArray());
    }

    [Fact]
    public void Top_apps_merge_processes_of_one_product_into_one_line()
    {
        var processes = new[] { Proc(1, "chrome.exe", 4, 100), Proc(2, "chrome.exe", 1, 100), Proc(3, "chromium-helper.exe", 1, 100), Proc(4, "other.exe", 0, 10) };
        var apps = TopApps.Compute(processes, key => key.Pid <= 3 ? "Chrome" : null);
        Assert.Equal(["Chrome", "other"], apps.Select(a => a.Name).ToArray());
        Assert.Equal(3, apps[0].ProcessCount);
        Assert.Equal(300, apps[0].MemoryBytes);
        Assert.Equal(6, apps[0].Cpu, 3);
    }

    [Fact]
    public void Top_apps_do_not_merge_everything_that_carries_the_windows_product_name()
    {
        var processes = new[] { Proc(1, "svchost.exe", 2, 100), Proc(2, "explorer.exe", 1, 100) };
        var apps = TopApps.Compute(processes, _ => "Microsoft® Windows® Operating System");
        Assert.Equal(["explorer", "svchost"], apps.Select(a => a.Name).Order().ToArray());
    }

    [Fact]
    public void Top_apps_take_the_count_asked_for_ranked_by_cpu()
    {
        var processes = Enumerable.Range(1, 8).Select(i => Proc((uint)i, "app" + i + ".exe", i, 0)).ToArray();
        var apps = TopApps.Compute(processes, _ => null, count: 3);
        Assert.Equal(["app8", "app7", "app6"], apps.Select(a => a.Name).ToArray());
    }

    [Fact]
    public void Top_apps_rank_by_one_basis_and_the_other_number_only_breaks_ties()
    {
        var processes = new[]
        {
            Proc(1, "busy.exe", 40, 100),
            Proc(2, "big.exe", 2, 900),
            Proc(3, "tie-small.exe", 2, 300),
            Proc(4, "quiet.exe", 0, 500),
        };

        Assert.Equal(["busy", "big", "tie-small", "quiet"], TopApps.Compute(processes, _ => null, count: 4, rank: TopRank.Cpu).Select(a => a.Name).ToArray());
        Assert.Equal(["big", "quiet", "tie-small", "busy"], TopApps.Compute(processes, _ => null, count: 4, rank: TopRank.Memory).Select(a => a.Name).ToArray());
    }

    [Fact]
    public void Top_apps_on_an_idle_pc_still_rank_by_memory_under_the_cpu_order()
    {
        var processes = new[] { Proc(1, "small.exe", 0, 100), Proc(2, "large.exe", 0, 900) };
        Assert.Equal(["large", "small"], TopApps.Compute(processes, _ => null).Select(a => a.Name).ToArray());
    }

    // ---- Overview insights ----

    [Fact]
    public void Every_observation_the_engine_can_raise_has_a_headline_and_a_page_to_open()
    {
        var keys = ReportingStrings.All.Select(e => e.Key).Where(k => k.StartsWith("obs.", StringComparison.Ordinal)).ToArray();
        Assert.True(keys.Length > 10, "only " + keys.Length + " observation keys were found; the scan is probably broken");
        var pages = PageCatalog.All.Select(p => p.Id).ToHashSet();
        using var _ = Harness.Locale();
        foreach (var key in keys)
        {
            var observation = new Observation("test", ObservationSeverity.Info, ObservationCertainty.Fact, key, new Dictionary<string, string>(), [], []);
            var guide = ObservationGuide.For(observation);
            Assert.True(guide is not null, key + " has no headline on the Overview: add it to ObservationGuide (otherwise the insight shows without a link)");
            Assert.Contains(guide.PageId, pages);
            foreach (var language in new[] { Language.Ja, Language.En })
            {
                Assert.NotEqual("[" + guide.HeadlineKey + "]", Strings.Get(guide.HeadlineKey, language));
            }
        }
    }

    [Fact]
    public void An_observation_the_overview_has_no_wording_for_is_still_shown_without_a_link()
    {
        var unknown = new Observation("test", ObservationSeverity.Info, ObservationCertainty.Fact, "obs.future.rule", new Dictionary<string, string>(), [], []);
        Assert.Null(ObservationGuide.For(unknown));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Microsoft® Windows® Operating System", true)]
    [InlineData("Microsoft Windows Operating System", true)]
    [InlineData("Google Chrome", false)]
    [InlineData("Windows Terminal", false)]
    public void Generic_product_names_are_recognised(string? product, bool generic) =>
        Assert.Equal(generic, TopApps.IsGenericProduct(product));

    // ---- Report text ----

    private sealed class SpyRedactor(bool enabled) : IRedactor
    {
        public bool Enabled { get; } = enabled;

        public int TextCalls { get; private set; }

        public int JsonCalls { get; private set; }

        public string RedactText(string text)
        {
            TextCalls++;
            return text.Replace("PC", "XX", StringComparison.Ordinal);
        }

        public JsonNode? RedactJson(JsonNode? node)
        {
            JsonCalls++;
            return node;
        }
    }

    private static async Task<ReportDocument> ReportAsync()
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        return await services.Reports.BuildAsync(new ReportOptions(0));
    }

    /// <summary>The real report builder around a spy redactor (the page asks the builder, the builder asks the redactor).</summary>
    private static ReportBuilder BuilderWith(IRedactor redactor)
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        return new ReportBuilder(
            services.Get<ISnapshotSource>(),
            services.Observations,
            services.Get<IHardwareProvider>(),
            services.Get<IStorageHealthProvider>(),
            redactor,
            static () => DateTime.UtcNow);
    }

    [Fact]
    public async Task Report_marks_the_document_with_what_was_really_done()
    {
        var document = await ReportAsync();
        var onAndEnabled = JsonNode.Parse(DiagnosePage.BuildText(document, true, true, BuilderWith(new SpyRedactor(true)), Language.En))!;
        Assert.True(onAndEnabled["redacted"]!.GetValue<bool>());

        var switchedOff = JsonNode.Parse(DiagnosePage.BuildText(document, true, false, BuilderWith(new SpyRedactor(true)), Language.En))!;
        Assert.False(switchedOff["redacted"]!.GetValue<bool>());

        // The process was started with --no-redact: ticking the box cannot make the text "redacted".
        var forcedOff = JsonNode.Parse(DiagnosePage.BuildText(document, true, true, BuilderWith(new SpyRedactor(false)), Language.En))!;
        Assert.False(forcedOff["redacted"]!.GetValue<bool>());

        // The Markdown header says the same thing.
        // (the spy rewrites "PC", so compare only the head of the header line)
        const string yes = "Redacted: yes";
        const string no = "Redacted: no";
        Assert.Contains(yes, DiagnosePage.BuildText(document, false, true, BuilderWith(new SpyRedactor(true)), Language.En), StringComparison.Ordinal);
        Assert.Contains(no, DiagnosePage.BuildText(document, false, false, BuilderWith(new SpyRedactor(true)), Language.En), StringComparison.Ordinal);
        Assert.Contains(no, DiagnosePage.BuildText(document, false, true, BuilderWith(new SpyRedactor(false)), Language.En), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_runs_the_redactor_only_when_asked()
    {
        var document = await ReportAsync();
        var asked = new SpyRedactor(true);
        var builder = BuilderWith(asked);
        DiagnosePage.BuildText(document, false, true, builder, Language.En);
        DiagnosePage.BuildText(document, true, true, builder, Language.En);
        Assert.Equal(1, asked.TextCalls);
        Assert.Equal(1, asked.JsonCalls);

        var notAsked = new SpyRedactor(true);
        var plain = BuilderWith(notAsked);
        DiagnosePage.BuildText(document, false, false, plain, Language.En);
        DiagnosePage.BuildText(document, true, false, plain, Language.En);
        Assert.Equal(0, notAsked.TextCalls);
        Assert.Equal(0, notAsked.JsonCalls);
    }

    [Fact]
    public async Task Report_markdown_follows_the_language_and_json_is_the_same_in_both()
    {
        var document = await ReportAsync();
        var builder = BuilderWith(new SpyRedactor(true));
        var ja = DiagnosePage.BuildText(document, false, false, builder, Language.Ja);
        var en = DiagnosePage.BuildText(document, false, false, builder, Language.En);
        Assert.NotEqual(ja, en);
        Assert.StartsWith("# ", ja, StringComparison.Ordinal);
        Assert.Equal(DiagnosePage.BuildText(document, true, false, builder, Language.Ja), DiagnosePage.BuildText(document, true, false, builder, Language.En));
    }

    [Fact]
    public async Task The_preview_of_the_real_report_drops_the_Markdown_marks_and_keeps_the_text()
    {
        var document = await ReportAsync();
        var builder = BuilderWith(new SpyRedactor(true));
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            var markdown = DiagnosePage.BuildText(document, false, true, builder, language);
            var blocks = ReportPreview.Parse(markdown);
            var preview = ReportPreview.PlainText(blocks);
            Assert.Equal(1, blocks.Count(b => b.Kind == PreviewKind.Title));
            Assert.True(blocks.Count(b => b.Kind == PreviewKind.Heading) >= 4);
            Assert.Contains(blocks, b => b.Kind == PreviewKind.TableHeader);
            Assert.DoesNotContain("`", preview, StringComparison.Ordinal);
            Assert.DoesNotContain("\n## ", "\n" + preview, StringComparison.Ordinal);
            Assert.DoesNotContain("|---", preview, StringComparison.Ordinal);

            // Nothing is lost: every plain word of the Markdown is in the preview (marks aside).
            var words = markdown.Replace("`", string.Empty, StringComparison.Ordinal).Split([' ', '\n', '|'], StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.All(char.IsLetterOrDigit)).ToList();
            Assert.NotEmpty(words);
            Assert.All(words, word => Assert.Contains(word, preview, StringComparison.Ordinal));
        }
    }

    // ---- Hardware text ----

    [Fact]
    public void Parts_tree_and_copy_text_are_built_from_the_json_of_the_model()
    {
        var info = FakeHardwareData.Create(new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc));
        var root = (JsonObject)PcMieruJson.ToNode(info)!;
        var nodes = PartsModel.Build(root);
        Assert.NotEmpty(nodes);
        var text = PartsModel.ToText(nodes);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.Equal(text, PartsModel.ToText(PartsModel.Build((JsonObject)PcMieruJson.ToNode(info)!)));
    }

    [Fact]
    public void Parts_open_a_details_record_into_folded_rows_instead_of_printing_its_json()
    {
        var root = JsonNode.Parse(
            """
            {"cpu":{"status":"ok","source":"cpuid","value":{
              "name":{"status":"ok","value":"Test CPU","source":"cpuid"},
              "details":{"maxClockMhz":{"status":"ok","value":5850,"source":"smbios:type4"},
                         "socket":{"status":"unsupported","source":"smbios:type4"}}}}}
            """)!.AsObject();
        var cpu = PartsModel.Find(PartsModel.Build(root), "cpu")!;
        var rows = PartsModel.Rows(cpu);
        Assert.DoesNotContain(rows, r => r.Text.StartsWith('{'));
        Assert.DoesNotContain(rows, r => r.Key == "details");
        var clock = Assert.Single(rows, r => r.Key == "maxClockMhz");
        Assert.True(clock.Expert);
        Assert.Equal(ValueStatus.Ok, clock.Status);
        Assert.Equal(ValueStatus.Unsupported, Assert.Single(rows, r => r.Key == "socket").Status);
        Assert.False(Assert.Single(rows, r => r.Key == "name").Expert);
    }

    [Fact]
    public void Parts_leave_the_Wi_Fi_rows_out_of_a_wired_adapter_and_keep_other_missing_values()
    {
        var root = JsonNode.Parse(
            """
            {"network":{"status":"ok","source":"t","value":[
              {"name":{"status":"ok","value":"Cable","source":"t"},
               "ssid":{"status":"unsupported","source":"t","detail":"not a wireless adapter"},
               "signalPercent":{"status":"unsupported","source":"t","detail":"not a wireless adapter"},
               "driverVersion":{"status":"unsupported","source":"t","detail":"no driver key"},
               "details":{"wifiStandard":{"status":"unsupported","source":"t","detail":"not a wireless adapter"},
                          "mtu":{"status":"ok","value":1500,"source":"t"}}}]}}
            """)!.AsObject();
        var adapter = PartsModel.Find(PartsModel.Build(root), "network.0")!;

        var keys = PartsModel.Rows(adapter).Select(r => r.Key).ToArray();

        Assert.DoesNotContain("ssid", keys);
        Assert.DoesNotContain("signalPercent", keys);
        Assert.DoesNotContain("wifiStandard", keys);
        Assert.Contains("driverVersion", keys);
        Assert.Contains("mtu", keys);
    }

    [Fact]
    public void The_sample_source_is_said_as_sample_data_and_a_real_source_keeps_its_name()
    {
        var sample = PartsModel.SourceText(PartsModel.SampleSource);
        Assert.Equal(Strings.Get("gui.hw.src.sample"), sample);
        Assert.DoesNotContain("fake", sample, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("wmi:Win32_Processor", PartsModel.SourceText("wmi:Win32_Processor"));
        Assert.Equal(Fmt.Dash, PartsModel.SourceText(string.Empty));
    }

    // ---- Performance graphs ----

    [Theory]
    [InlineData(Language.En, "Physical core 0", "[estimated]", "DTS readings unavailable", "Access denied", "efficiency class 1")]
    [InlineData(Language.Ja, "物理コア 0", "［推定］", "DTS などの値を取得できません", "アクセス拒否", "効率クラス 1")]
    public void Cpu_details_group_the_estimates_and_display_missing_values_in_both_languages(
        Language language, string core, string estimated, string dts, string denied, string efficiency)
    {
        using var locale = Harness.Locale(language);
        var text = CpuLivePanel.FormatRows(LivePoint(first: false));

        var group = Assert.Single(text.Split(Environment.NewLine), row => row.Contains(core, StringComparison.Ordinal));
        Assert.Contains(efficiency, group, StringComparison.Ordinal);
        Assert.Contains("G0/CPU 0  4900 MHz " + estimated, group, StringComparison.Ordinal);
        Assert.Contains("G0/CPU 1", group, StringComparison.Ordinal);
        Assert.Contains(dts, text, StringComparison.Ordinal);
        Assert.Contains(denied, text, StringComparison.Ordinal);
        Assert.Contains("ACPI", text, StringComparison.Ordinal);
        Assert.Contains("_PKG", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[gui.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Unmapped_pdh_rows_display_only_raw_performance()
    {
        using var locale = Harness.Locale();
        var sample = LivePoint(first: false);
        var unsupported = sample.ClockState with { Measurement = Value.Unsupported<double>("PDH", "mapping"), Quality = null };
        var instanceClock = unsupported with { TargetId = "pdh:processor:12,0" };
        var text = CpuLivePanel.FormatRows(sample with
        {
            Clocks = [],
            ClockState = unsupported,
            InstanceClocks = [new("12,0", instanceClock,
                instanceClock with { Measurement = Value.Ok(130.0, @"PDH:\Processor Information(*)\% Processor Performance") })],
        });

        var row = Assert.Single(text.Split(Environment.NewLine), line => line.StartsWith("12,0", StringComparison.Ordinal));
        Assert.Equal("12,0   130 %", row);
        Assert.Contains(@"% Processor Performance by PDH \Processor Information instance", text, StringComparison.Ordinal);
        Assert.Contains("Unsupported (PDH instances could not be matched to logical CPUs)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("G0/CPU", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Language.Ja, "CPU 詳細計測", "のインスタンス別", "WMI の熱ゾーンクラスを利用できません", "ゾーン 1")]
    [InlineData(Language.En, "CPU live details", "% Processor Performance by PDH", "WMI thermal zone class unavailable", "Zone 1")]
    public void Cpu_panel_renders_intact_labels_reasons_and_celsius(
        Language language, string accessibleName, string heading, string reason, string zoneName)
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale(language);
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var showReason = 0;
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveSessionFactory = () => new LiveSessionFixture(_ =>
                {
                    var showZone = Volatile.Read(ref showReason) == 0;
                    var point = LivePoint(first: false);
                    var zone = point.ThermalZoneState with
                    {
                        TargetId = CpuThermalZones.TargetPrefix + "1",
                        Measurement = Value.Ok(31.0, "WMI"),
                    };
                    var clock = point.ClockState with { Measurement = Value.Unsupported<double>("PDH", "mapping"), Quality = null };
                    return point with
                    {
                        Clocks = [],
                        ClockState = clock,
                        InstanceClocks = [new("12,0", clock, clock with { Measurement = Value.Ok(130.0, "PDH") })],
                        ThermalZones = showZone ? [zone] : [],
                        ThermalZoneState = point.ThermalZoneState with
                        {
                            Measurement = showZone ? Value.Ok(1.0, "WMI") : Value.Unsupported<double>("WMI", "zoneClassMissing"),
                        },
                    };
                }),
            };
            using var form = new MainForm(context);
            form.Show();
            context.Navigate("performance", argument: "cpu");
            var page = Assert.IsType<PerformancePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => page.CpuLive?.RowsText.Contains("130 %", StringComparison.Ordinal) == true));
            var panel = Assert.IsType<CpuLivePanel>(page.CpuLive);
            Assert.Equal(accessibleName, panel.AccessibleName);
            Assert.Contains(heading, panel.RowsText, StringComparison.Ordinal);
            var zoneRow = Assert.Single(panel.RowsText.Split(Environment.NewLine), row => row.Contains(zoneName, StringComparison.Ordinal));
            Assert.Contains("31 °C", zoneRow, StringComparison.Ordinal);
            AssertClean(panel.AccessibleName + panel.RowsText);
            Volatile.Write(ref showReason, 1);
            Assert.True(Ui.PumpUntil(() => panel.RowsText.Contains(reason, StringComparison.Ordinal), 5000));
            AssertClean(panel.RowsText);
        });

        static void AssertClean(string text)
        {
            Assert.DoesNotContain("?", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\uFFFD", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Cpu_details_draw_a_fresh_baseline_after_pause_minimize_and_resume_on_another_page()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var sessions = new ConcurrentQueue<LiveSessionFixture>();
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveSessionFactory = () =>
                {
                    var session = new LiveSessionFixture();
                    sessions.Enqueue(session);
                    return session;
                },
            };
            using var form = new MainForm(context);
            form.Show();
            Assert.True(form.ShowPage("overview"));
            Assert.True(Ui.PumpUntil(() => pump.Latest is not null));
            Assert.Empty(sessions);

            context.Navigate("performance", argument: "memory");
            var performance = Assert.IsType<PerformancePage>(form.CurrentPage);
            Assert.Equal(PerfKind.Memory, performance.Current?.Kind);
            Assert.Null(performance.CpuLive);
            Assert.Empty(sessions);

            performance.Select("cpu");
            CheckFirst(1);
            Assert.True(Ui.PumpUntil(() => performance.CpuLive?.RowsText.Contains("[estimated]", StringComparison.Ordinal) == true));
            form.WindowState = FormWindowState.Minimized;
            Assert.True(Ui.PumpUntil(() => sessions.First().Disposed));
            form.WindowState = FormWindowState.Normal;
            CheckFirst(2);

            BroadcastCpuPower(form, 0x0004);
            Assert.True(Ui.PumpUntil(() => sessions.Last().Disposed));
            Assert.True(form.ShowPage("overview"));
            BroadcastCpuPower(form, 0x0012);
            Assert.True(form.ShowPage("performance"));
            CheckFirst(3);
            Assert.True(Ui.PumpUntil(() => performance.CpuLive?.RowsText.Contains("[estimated]", StringComparison.Ordinal) == true));

            pump.SetPaused(true);
            Assert.True(Ui.PumpUntil(() => sessions.Last().Disposed));
            pump.SetPaused(false);
            CheckFirst(4);

            performance.Select("memory");
            Assert.True(Ui.PumpUntil(() => sessions.Last().Disposed));
            performance.Select("cpu");
            CheckFirst(5);
            Assert.True(form.ShowPage("overview"));
            Assert.True(Ui.PumpUntil(() => sessions.Last().Disposed));
            Assert.True(form.ShowPage("performance"));
            CheckFirst(6);
            pump.Stop();
            Assert.True(Ui.PumpUntil(() => sessions.Last().Disposed));

            void CheckFirst(int count)
            {
                var page = Assert.IsType<PerformancePage>(form.CurrentPage);
                Assert.True(Ui.PumpUntil(() => sessions.Count == count && sessions.Last().Reads > 0
                    && page.CpuLive?.RowsText.Contains("Access denied", StringComparison.Ordinal) == true));
                var panel = Assert.IsType<CpuLivePanel>(page.CpuLive);
                Assert.Contains("Not collected (no interval baseline)", panel.RowsText, StringComparison.Ordinal);
                Assert.DoesNotContain("[estimated]", panel.RowsText, StringComparison.Ordinal);
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Blocked_pdh_does_not_hold_the_ui_or_draw_after_minimize_or_leaving(bool minimize)
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            using var release = new ManualResetEventSlim();
            using var entered = new ManualResetEventSlim();
            var readGuardExpired = 0;
            var old = new LiveSessionFixture(_ =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(30)))
                {
                    Volatile.Write(ref readGuardExpired, 1);
                }
                return LivePoint(first: false, watts: 987);
            });
            var opens = 0;
            var current = new LiveSessionFixture();
            var clock = new CpuSamplingClock();
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveClock = clock.Read,
                CpuLiveSessionFactory = () => Interlocked.Increment(ref opens) == 1 ? old : current,
            };
            Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            using var form = new MainForm(context);
            form.Show();
            context.Navigate("performance", argument: "cpu");
            var performance = Assert.IsType<PerformancePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => entered.IsSet));
            var panel = Assert.IsType<CpuLivePanel>(performance.CpuLive);
            var redraws = 0;
            Assert.Single(panel.Controls.Find("cpuLiveRows", false)).TextChanged += (_, _) => redraws++;
            try
            {
                // The transition must finish with the old read held, regardless of UI thread scheduling.
                if (minimize)
                {
                    form.WindowState = FormWindowState.Minimized;
                }
                else
                {
                    Assert.True(form.ShowPage("overview"));
                }

                Assert.Equal(0, Volatile.Read(ref readGuardExpired));
                Assert.Null(performance.CpuLive);
                Assert.True(panel.IsDisposed);
                Assert.False(old.Disposed);

                // Pump actual timer messages while hidden, with enough virtual time for a new sample.
                using var hiddenTimer = new System.Windows.Forms.Timer { Interval = 100 };
                var hiddenTicks = 0;
                hiddenTimer.Tick += (_, _) =>
                {
                    clock.Advance(panel, 1000);
                    hiddenTicks++;
                };
                hiddenTimer.Start();
                Assert.True(Ui.PumpUntil(() => hiddenTicks >= 3));
                hiddenTimer.Stop();
                Assert.Equal(1, Volatile.Read(ref opens));
                Assert.Equal(1, old.Reads);
                Assert.Equal(0, current.Reads);
                Assert.Equal(0, redraws);

                if (minimize)
                {
                    form.WindowState = FormWindowState.Normal;
                }
                else
                {
                    Assert.True(form.ShowPage("performance"));
                }

                Assert.Contains("Not collected", performance.CpuLive!.RowsText, StringComparison.Ordinal);
                Assert.DoesNotContain("Timed out", performance.CpuLive.RowsText, StringComparison.Ordinal);
                clock.Advance(performance.CpuLive, 2001);
                Assert.Contains("Timed out", performance.CpuLive.RowsText, StringComparison.Ordinal);
                Assert.Equal(0, current.Reads);
                release.Set();
                Assert.True(Ui.PumpUntil(() => old.Disposed));
                Assert.True(Ui.PumpUntil(() =>
                {
                    if (current.Reads == 0)
                    {
                        clock.Advance(performance.CpuLive, 100);
                    }
                    return current.Reads > 0
                        && performance.CpuLive?.RowsText.Contains("Access denied", StringComparison.Ordinal) == true;
                }));
                clock.Advance(performance.CpuLive, 2000);
                Assert.True(Ui.PumpUntil(() => performance.CpuLive?.RowsText.Contains("55 W", StringComparison.Ordinal) == true));
                Assert.DoesNotContain("987 W", performance.CpuLive!.RowsText, StringComparison.Ordinal);
                Assert.Equal(0, redraws);
            }
            finally
            {
                release.Set();
            }
        });
    }

    [Fact]
    public void Thermal_deadline_leaves_pdh_running_and_reopening_caches_missing_class()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var samples = new ConcurrentQueue<long>();
            var calls = 0;
            var clock = new CpuSamplingClock();
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveClock = clock.Read,
                CpuLiveSessionFactory = () => new LiveSessionFixture(read =>
                {
                    samples.Enqueue(clock.Read());
                    return LivePoint(first: read == 1, watts: 50 + read);
                }),
                CpuThermalReader = _ =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        release.Task.GetAwaiter().GetResult();
                    }

                    return CpuThermalZones.Format(unchecked((int)0x8004100C), false, [], DateTimeOffset.UtcNow);
                },
            };
            using var form = new MainForm(context);
            try
            {
                form.Show();
                context.Navigate("performance", argument: "cpu");
                var performance = Assert.IsType<PerformancePage>(form.CurrentPage);
                var start = clock.Read();
                Assert.True(Ui.PumpUntil(() => Contains("Physical core 0") && Volatile.Read(ref calls) == 1));
                // Advance the sampling clock after each delivered PDH result so worker scheduling cannot stretch the beat.
                clock.Advance(performance.CpuLive, 1999);
                Assert.False(Contains("Timed out"));
                clock.Advance(performance.CpuLive, 1);
                Assert.True(Ui.PumpUntil(() => Contains("52 W")));
                Assert.False(Contains("Timed out"));
                clock.Advance(performance.CpuLive, 1);
                Assert.True(Contains("Timed out"));
                clock.Advance(performance.CpuLive, 1999);
                Assert.True(Ui.PumpUntil(() => Contains("53 W")));
                Assert.Equal([start, start + 2000, start + 4000], samples.ToArray());
                Assert.Equal(1, Volatile.Read(ref calls));

                Assert.True(form.ShowPage("overview"));
                Assert.True(form.ShowPage("performance"));
                Assert.True(Ui.PumpUntil(() =>
                {
                    performance.CpuLive?.RefreshSampling();
                    return Contains("Physical core 0");
                }));
                clock.Advance(performance.CpuLive, 2001);
                Assert.True(Contains("Timed out"));
                Assert.Equal(1, Volatile.Read(ref calls));
                release.SetResult();
                Assert.True(Ui.PumpUntil(() =>
                {
                    performance.CpuLive?.RefreshSampling();
                    return Contains("WMI thermal zone class unavailable") && Contains("52 W");
                }));
                clock.Advance(performance.CpuLive, 2000);
                Assert.True(Ui.PumpUntil(() => Contains("53 W")));
                Assert.Equal(2, Volatile.Read(ref calls));

                bool Contains(string text) => performance.CpuLive?.RowsText.Contains(text, StringComparison.Ordinal) == true;
            }
            finally
            {
                release.TrySetResult();
            }
        });
    }

    [Fact]
    public void Open_cpu_panel_expires_the_last_pdh_and_wmi_values_when_the_next_reads_stall()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            using var release = new ManualResetEventSlim();
            var thermalCalls = 0;
            var clock = new CpuSamplingClock();
            var session = new LiveSessionFixture(read =>
            {
                if (read > 1)
                {
                    release.Wait(TimeSpan.FromSeconds(10));
                }

                var sample = LivePoint(first: false);
                var performance = sample.ClockState with { Measurement = Value.Ok(130.0, "PDH") };
                return sample with { InstanceClocks = [new("12,0", sample.ClockState, performance)] };
            });
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveClock = clock.Read,
                CpuLiveSessionFactory = () => session,
                CpuThermalReader = _ =>
                {
                    if (Interlocked.Increment(ref thermalCalls) > 1)
                    {
                        release.Wait(TimeSpan.FromSeconds(10));
                    }

                    return CpuThermalZones.Format(0, true, [new("TZ00", 3000)], DateTimeOffset.UtcNow);
                },
            };
            Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            using var form = new MainForm(context);
            try
            {
                form.Show();
                context.Navigate("performance", argument: "cpu");
                var page = Assert.IsType<PerformancePage>(form.CurrentPage);
                var readings = new[] { "55 W", "4900 MHz", "130 %", "26.9 °C" };
                string Rows() => page.CpuLive?.RowsText ?? "";
                Assert.True(Ui.PumpUntil(() => readings.All(value => Rows().Contains(value, StringComparison.Ordinal))));
                Assert.DoesNotContain("Timed out", Rows(), StringComparison.Ordinal);
                clock.Advance(page.CpuLive, 2000);
                Assert.True(Ui.PumpUntil(() => session.Reads == 2 && Volatile.Read(ref thermalCalls) == 2));
                clock.Advance(page.CpuLive, 2000);
                Assert.All(readings, value => Assert.Contains(value, Rows(), StringComparison.Ordinal));
                clock.Advance(page.CpuLive, 1);
                Assert.Equal(3, Rows().Split(Environment.NewLine).Count(row => row.Contains("Timed out", StringComparison.Ordinal)));
                Assert.All(readings, value => Assert.DoesNotContain(value, Rows(), StringComparison.Ordinal));
            }
            finally
            {
                release.Set();
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Five_cpu_overview_round_trips_keep_one_blocked_call_per_source_and_stop_the_timer(bool waitForDeadline)
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            using var release = new ManualResetEventSlim();
            var sessions = new ConcurrentQueue<LiveSessionFixture>();
            var thermalCalls = 0;
            var clock = new CpuSamplingClock();
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveClock = clock.Read,
                CpuLiveSessionFactory = () =>
                {
                    var session = new LiveSessionFixture(read =>
                    {
                        release.Wait(TimeSpan.FromSeconds(30));
                        return LivePoint(first: read == 1);
                    });
                    sessions.Enqueue(session);
                    return session;
                },
                CpuThermalReader = _ =>
                {
                    Interlocked.Increment(ref thermalCalls);
                    release.Wait(TimeSpan.FromSeconds(30));
                    return CpuThermalZones.Format(unchecked((int)0x8004100C), false, [], DateTimeOffset.UtcNow);
                },
            };
            Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            using var form = new MainForm(context);
            try
            {
                form.Show();
                context.Navigate("performance", argument: "cpu");
                var page = Assert.IsType<PerformancePage>(form.CurrentPage);
                Assert.True(Ui.PumpUntil(() => sessions.TryPeek(out var session) && session.Reads == 1
                    && Volatile.Read(ref thermalCalls) == 1));
                Assert.Equal(1, CpuLivePanel.ActiveSamplingTimers);
                for (var i = 0; i < 5; i++)
                {
                    Assert.True(form.ShowPage("overview"));
                    Assert.Null(page.CpuLive);
                    Assert.Equal(0, CpuLivePanel.ActiveSamplingTimers);
                    Assert.True(form.ShowPage("performance"));
                    Assert.Equal(1, CpuLivePanel.ActiveSamplingTimers);
                    var panel = Assert.IsType<CpuLivePanel>(page.CpuLive);
                    Assert.Equal(3, CountRows(panel, "Not collected"));
                    Assert.Equal(0, CountRows(panel, "Timed out"));
                    Assert.False(Assert.Single(sessions).Disposed);
                    Assert.Equal(1, Volatile.Read(ref thermalCalls));
                }

                var current = Assert.IsType<CpuLivePanel>(page.CpuLive);
                if (waitForDeadline)
                {
                    clock.Advance(current, 2001);
                    Assert.Equal(3, CountRows(current, "Timed out"));
                    Assert.Equal(0, CountRows(current, "Not collected"));
                    Assert.Single(sessions);
                    Assert.Equal(1, Volatile.Read(ref thermalCalls));
                }

                release.Set();
                Assert.True(Ui.PumpUntil(() =>
                {
                    if (sessions.Count < 2 || Volatile.Read(ref thermalCalls) < 2)
                    {
                        clock.Advance(current, 100);
                    }
                    return sessions.Count == 2 && sessions.First().Disposed
                        && page.CpuLive?.RowsText.Contains("WMI thermal zone class unavailable", StringComparison.Ordinal) == true;
                }));
                Assert.True(form.ShowPage("overview"));
                Assert.Equal(0, CpuLivePanel.ActiveSamplingTimers);
                Assert.True(Ui.PumpUntil(() => sessions.Last().Disposed));
            }
            finally
            {
                release.Set();
            }
        });

        static int CountRows(CpuLivePanel panel, string status) => panel.RowsText.Split(Environment.NewLine)
            .Count(row => row.Contains(status, StringComparison.Ordinal));
    }

    [Fact]
    public void Leaving_cpu_releases_the_panel_session_and_last_sample()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            WeakReference? sessionRef = null;
            WeakReference? sampleRef = null;
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveSessionFactory = () =>
                {
                    var session = new LiveSessionFixture(_ =>
                    {
                        var sample = LivePoint(first: false);
                        sampleRef = new WeakReference(sample);
                        return sample;
                    });
                    sessionRef = new WeakReference(session);
                    return session;
                },
            };
            using var form = new MainForm(context);
            form.Show();
            context.Navigate("performance", argument: "cpu");
            var page = Assert.IsType<PerformancePage>(form.CurrentPage);
            Assert.True(Ui.PumpUntil(() => page.CpuLive?.RowsText.Contains("55 W", StringComparison.Ordinal) == true));
            var panelRef = LeaveCpu(form, page);
            Assert.NotNull(sessionRef);
            Assert.NotNull(sampleRef);
            Assert.True(Ui.PumpUntil(() =>
            {
                // Let normal allocation pressure collect short-lived and promoted objects.
                for (var i = 0; i < 16; i++)
                {
                    GC.KeepAlive(GC.AllocateUninitializedArray<byte>(128 * 1024));
                }

                return !panelRef.IsAlive && !sessionRef.IsAlive && !sampleRef.IsAlive;
            }, 5000), $"Still alive: panel={panelRef.IsAlive}, session={sessionRef.IsAlive}, sample={sampleRef.IsAlive}");
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LeaveCpu(MainForm form, PerformancePage page)
    {
        var panel = Assert.IsType<CpuLivePanel>(page.CpuLive);
        Assert.True(form.ShowPage("overview"));
        Assert.Null(page.CpuLive);
        Assert.True(panel.IsDisposed);
        return new WeakReference(panel);
    }

    [Fact]
    public void Cpu_live_details_accept_tab_and_scroll_keys()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            using var form = new Form { ClientSize = new Size(380, 160) };
            using var previous = new Button { TabIndex = 0, Text = "CPU" };
            using var panel = new CpuLivePanel(new GuiContext(services, pump, theme, new GuiSettings()), 8)
            {
                Height = 94,
                TabIndex = 1,
            };
            form.Controls.Add(previous);
            form.Controls.Add(panel);
            panel.ApplyLanguage();
            form.Show();
            Assert.True(Ui.PumpUntil(() => panel.VerticalScroll.Visible));
            Assert.True(previous.Focus());
            Assert.True(form.SelectNextControl(previous, true, true, true, true));
            Assert.True(panel.Focused);

            Scroll(Keys.PageDown);
            var page = -panel.AutoScrollPosition.Y;
            Assert.True(page > 0);
            Scroll(Keys.Down);
            Assert.True(-panel.AutoScrollPosition.Y > page);
            Scroll(Keys.Up);
            Assert.Equal(page, -panel.AutoScrollPosition.Y);
            Scroll(Keys.PageUp);
            Assert.Equal(0, panel.AutoScrollPosition.Y);

            void Scroll(Keys key)
            {
                var input = typeof(CpuLivePanel).GetMethod("IsInputKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.True((bool)input.Invoke(panel, [key])!);
                var args = new KeyEventArgs(key);
                typeof(CpuLivePanel).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, [args]);
                Assert.True(args.Handled);
            }
        });
    }

    private static void BroadcastCpuPower(MainForm form, int code)
    {
        var message = Message.Create(form.Handle, 0x0218, (nint)code, 0);
        typeof(MainForm).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [message]);
    }

    private static CpuLiveSample LivePoint(bool first, double watts = 55.0)
    {
        var time = DateTimeOffset.UtcNow;
        var pending = Value.NotCollected<double>("fixture", "baseline");
        var a = new CpuLiveValue("cpu:0:0", time, first ? 0 : 2000, first ? pending : Value.Ok(4900.0, "fixture"), first ? null : "estimated");
        var b = new CpuLiveValue("cpu:0:1", time, a.IntervalMs, first ? pending : Value.Unsupported<double>("fixture", "nominal"));
        var c = new CpuLiveValue("cpu:1:0", time, a.IntervalMs, first ? pending : Value.Ok(3200.0, "fixture"), first ? null : "estimated");
        var power = new CpuLiveValue("cpu:packages", time, a.IntervalMs, first ? pending : Value.Ok(watts, "fixture"));
        var zones = new CpuLiveValue("acpi:zones", time, 0, Value.Denied<double>("fixture"));
        return new CpuLiveSample([new(0, 0, 0, 1, "0,0", a), new(0, 0, 1, 1, "0,1", b), new(1, 1, 0, 0, "8,0", c)], a, power, [], zones);
    }

    private sealed class LiveSessionFixture(Func<int, CpuLiveSample>? read = null, Action? dispose = null) : ICpuLiveSession
    {
        private readonly object _gate = new();
        private int _reads;
        private int _disposed;
        public int Reads => Volatile.Read(ref _reads);
        public bool Disposed => Volatile.Read(ref _disposed) != 0;

        public CpuLiveSample Sample(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                var count = Interlocked.Increment(ref _reads);
                return read?.Invoke(count) ?? LivePoint(count == 1);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                dispose?.Invoke();
                Volatile.Write(ref _disposed, 1);
            }
        }
    }

    [Theory]
    [InlineData(500, "30")]
    [InlineData(1000, "60")]
    [InlineData(2000, "2")]
    [InlineData(5000, "5")]
    [InlineData(10000, "10")]
    public void The_graph_span_follows_the_interval(int intervalMs, string number)
    {
        // The strings must be registered (and the language fixed) for this to run on its own, not only after another test did it.
        using var locale = Harness.Locale();
        var span = PerfMetrics.Span(PerfMetrics.HistorySeconds(intervalMs));
        Assert.Contains(number, span, StringComparison.Ordinal);
        var minutes = PerfMetrics.HistorySeconds(intervalMs) >= 120;
        Assert.Equal(minutes, span.Contains(Strings.Format("gui.perf.span.min", Fmt.Dict(("n", number))), StringComparison.Ordinal));
    }

    [Fact]
    public void A_graph_with_no_readings_is_collecting_and_one_with_a_line_is_not()
    {
        using var graph = new GraphControl();
        Assert.True(graph.Collecting);
        graph.SetSeries(0, new double[SnapshotPump.HistoryLength], 1);
        Assert.True(graph.Collecting);
        graph.SetSeries(0, new double[SnapshotPump.HistoryLength], 2);
        Assert.False(graph.Collecting);
    }

    // ---- Services / settings / pump ----

    private static ServiceInfo Service(ServiceState state, ServiceStartType start) =>
        new("svc", "Service", state, start, null, Value.NotCollected<string>("t"), [], []);

    [Theory]
    [InlineData(ServiceState.Stopped, ServiceStartType.Manual, true, false)]
    [InlineData(ServiceState.Stopped, ServiceStartType.Disabled, false, false)]
    [InlineData(ServiceState.Running, ServiceStartType.Automatic, false, true)]
    [InlineData(ServiceState.Paused, ServiceStartType.Manual, false, true)]
    [InlineData(ServiceState.StartPending, ServiceStartType.Manual, false, false)]
    public void Start_and_stop_are_offered_only_where_they_can_work(ServiceState state, ServiceStartType start, bool canStart, bool canStop)
    {
        var service = Service(state, start);
        Assert.Equal(canStart, ServicesPage.CanStart(service));
        Assert.Equal(canStop, ServicesPage.CanStop(service));
    }

    [Theory]
    [InlineData(0, 500)]
    [InlineData(600, 500)]
    [InlineData(1400, 1000)]
    [InlineData(1600, 2000)]
    [InlineData(3000, 2000)]
    [InlineData(4000, 5000)]
    [InlineData(60000, 5000)]
    public void Settings_snap_any_interval_to_one_of_the_four_choices(int requested, int expected)
    {
        Assert.Equal(expected, GuiSettings.Snap(requested));
        Assert.Equal(expected, new GuiSettings { IntervalMs = requested }.IntervalMs);
    }

    [Fact]
    public void Settings_keep_page_values_and_do_not_remember_the_pause()
    {
        var settings = new GuiSettings { Paused = true };
        settings.SetInt("win.w", 1234);
        settings.SetBool("proc.tree", true);
        var again = new GuiSettings();
        foreach (var line in settings.ToLines())
        {
            again.Apply(line);
        }

        Assert.Equal(1234, again.GetInt("win.w", 0));
        Assert.True(again.GetBool("proc.tree", false));
        Assert.False(again.Paused);
        Assert.Equal(7, again.GetInt("missing", 7));
    }

    [Fact]
    public void Pump_slow_mode_never_makes_a_slow_choice_faster_and_never_a_fast_one_slower_than_five_seconds()
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        using var pump = new SnapshotPump(services, 500);
        Assert.Equal(500, pump.EffectiveIntervalMs);
        pump.SetSlowMode(true);
        Assert.Equal(SnapshotPump.SlowIntervalMs, pump.EffectiveIntervalMs);
        pump.SetSlowMode(false);
        Assert.Equal(500, pump.EffectiveIntervalMs);
        pump.SetInterval(5000);
        pump.SetSlowMode(true);
        Assert.Equal(5000, pump.EffectiveIntervalMs);
    }

    [Fact]
    public void Pump_reports_a_change_of_interval_pause_or_slow_mode_once_each_and_nothing_for_a_repeat()
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        using var pump = new SnapshotPump(services, 1000);
        var changes = 0;
        pump.StateChanged += () => changes++;
        pump.SetInterval(1000);
        pump.SetPaused(false);
        pump.SetSlowMode(false);
        Assert.Equal(0, changes);
        pump.SetInterval(2000);
        pump.SetPaused(true);
        pump.SetSlowMode(true);
        Assert.Equal(3, changes);
        Assert.True(pump.Paused);
        Assert.False(pump.Running);
    }

    [Fact]
    public async Task Performance_graph_keeps_disk_read_write_order_and_missing_points()
    {
        var snapshot = await Harness.FakeSnapshotAsync();
        var missing = Value.NotCollected<double>("test");
        var system = snapshot.System with
        {
            Disks = [new DiskInfo("one", "One", Value.Ok(17.0, "test"), Value.Ok(42.0, "test"), missing, missing)],
        };

        var point = PerfMetrics.GraphPoint(new PerfPanel(PerfKind.Disk, "one", "One"), system);
        Assert.Equal(17.0, point.Primary);
        Assert.Equal(42.0, point.Secondary);
        Assert.True(double.IsNaN(point.PrimaryOther));
        Assert.True(double.IsNaN(point.SecondaryOther));
        Assert.True(double.IsNaN(PerfMetrics.GraphPoint(new PerfPanel(PerfKind.Disk, "gone", "Gone"), system).Primary));
    }

    // ---- PerfMetrics: the AMD driver's GPU power ----

    private static async Task<(Snapshot Snapshot, PerfPanel Panel)> SnapshotWithGpuPowerAsync(Value<double> power)
    {
        var snapshot = await Harness.FakeSnapshotAsync();
        var gpus = snapshot.System.Gpus.Select(g => g with { PowerWatts = power }).ToArray();
        var changed = snapshot with { System = snapshot.System with { Gpus = gpus } };
        return (changed, new PerfPanel(PerfKind.Gpu, gpus[0].Id, gpus[0].Name));
    }

    [Theory]
    [InlineData(Language.En, "Power (driver report)", "may not be the power the chip really draws")]
    [InlineData(Language.Ja, "消費電力（ドライバーの報告値）", "実際に使っている電力とは限りません")]
    public async Task The_amd_drivers_gpu_power_is_shown_in_the_gpu_fact_list_with_its_note_and_nowhere_else(Language language, string caption, string note)
    {
        using var _ = Harness.Locale(language);
        var (snapshot, panel) = await SnapshotWithGpuPowerAsync(Value.Ok(17.3, GpuPowerSource.DriverReport));

        var power = PerfMetrics.Stats(panel, snapshot, PerfFacts.Empty).Single(l => l.Value == "17.3 W");
        Assert.Equal(caption, power.Label);
        Assert.Contains(note, power.Tip, StringComparison.Ordinal);
        Assert.False(power.Dim);

        // The list on the left and the big number of the graph never carry it.
        var system = snapshot.System;
        Assert.DoesNotContain("17.3", PerfMetrics.Headline(panel, system), StringComparison.Ordinal);
        Assert.DoesNotContain("17.3", PerfMetrics.Detail(panel, system, PerfFacts.Empty), StringComparison.Ordinal);
        Assert.All(PerfMetrics.Panels(system), p =>
        {
            Assert.DoesNotContain("17.3", PerfMetrics.Headline(p, system), StringComparison.Ordinal);
            Assert.DoesNotContain("17.3", PerfMetrics.Detail(p, system, PerfFacts.Empty), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_measured_gpu_power_stays_a_plain_power_line()
    {
        using var _ = Harness.Locale(Language.En);
        foreach (var source in new[] { "nvml:nvmlDeviceGetPowerUsage", "adlx:GPUTotalBoardPower" })
        {
            var (snapshot, panel) = await SnapshotWithGpuPowerAsync(Value.Ok(17.3, source));
            var power = PerfMetrics.Stats(panel, snapshot, PerfFacts.Empty).Single(l => l.Value == "17.3 W");
            Assert.Equal("Power", power.Label);
            Assert.DoesNotContain("driver", power.Tip ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task A_gpu_power_that_could_not_be_read_is_a_dim_dash_with_the_reason_whatever_its_source()
    {
        using var _ = Harness.Locale(Language.En);
        var (snapshot, panel) = await SnapshotWithGpuPowerAsync(Value.Unsupported<double>(GpuPowerSource.DriverReport, "not supported by this GPU"));
        var line = PerfMetrics.Stats(panel, snapshot, PerfFacts.Empty).Single(l => l.Label == "Power");
        Assert.Equal(Fmt.Dash, line.Value);
        Assert.True(line.Dim);
    }

    // ---- PerfMetrics: lists that could not be read ----

    [Theory]
    [InlineData(Language.En, "GPU cannot be listed (Not collected: GPU sampling is off (no GPU view is open))", "Disks cannot be listed (Failed: PDH could not be opened)", "Network adapters cannot be listed (Failed: GetIfTable2 returned 5)")]
    [InlineData(Language.Ja, "GPU を一覧に出せません（未取得: GPU sampling is off (no GPU view is open)）", "ディスク を一覧に出せません（取得に失敗: PDH could not be opened）", "ネットワーク を一覧に出せません（取得に失敗: GetIfTable2 returned 5）")]
    public async Task A_list_that_is_empty_because_it_could_not_be_read_gets_a_notice_with_the_status_and_the_reason(Language language, string gpu, string disks, string nics)
    {
        using var _ = Harness.Locale(language);
        var system = (await Harness.FakeSnapshotAsync()).System with
        {
            Gpus = [],
            Disks = [],
            Nics = [],
            GpusState = Value.NotCollected<int>("PDH GPU Engine", "GPU sampling is off (no GPU view is open)"),
            DisksState = Value.Failed<int>("PDH PhysicalDisk", "PDH could not be opened"),
            NicsState = Value.Failed<int>("GetIfTable2", "GetIfTable2 returned 5"),
        };

        var notices = PerfMetrics.ListNotices(system);

        Assert.Equal([gpu, disks, nics], notices);
    }

    [Fact]
    public async Task A_list_that_was_read_fine_or_has_entries_or_has_no_state_gets_no_notice()
    {
        using var _ = Harness.Locale(Language.En);
        var fake = (await Harness.FakeSnapshotAsync()).System;
        Assert.Empty(PerfMetrics.ListNotices(fake));

        var none = fake with { Gpus = [], Disks = [], Nics = [], GpusState = Value.Ok(0, "t"), DisksState = Value.Ok(0, "t"), NicsState = Value.Ok(0, "t") };
        Assert.Empty(PerfMetrics.ListNotices(none));

        var unset = fake with { Gpus = [], Disks = [], Nics = [], GpusState = default, DisksState = default, NicsState = default };
        Assert.Empty(PerfMetrics.ListNotices(unset));

        var lateFailure = fake with { NicsState = Value.Failed<int>("GetIfTable2", "x") };
        Assert.Empty(PerfMetrics.ListNotices(lateFailure));
    }

    [Fact]
    public void The_performance_page_and_the_overview_cards_use_the_list_states()
    {
        var perf = File.ReadAllText(Path.Combine(Harness.GuiSource, "Pages", "PerformancePage.cs"));
        var overview = File.ReadAllText(Path.Combine(Harness.GuiSource, "Pages", "OverviewPage.cs"));

        Assert.Contains("PerfMetrics.ListNotices(", perf, StringComparison.Ordinal);
        Assert.Contains("system.GpusState", overview, StringComparison.Ordinal);
        Assert.Contains("system.DisksState", overview, StringComparison.Ordinal);
        Assert.Contains("system.NicsState", overview, StringComparison.Ordinal);
    }
}
