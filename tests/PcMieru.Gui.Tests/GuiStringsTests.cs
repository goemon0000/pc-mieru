using System.Text.RegularExpressions;
using PcMieru.Update.Feed;

namespace PcMieru.Gui.Tests;

public partial class GuiStringsTests
{
    [GeneratedRegex("\"(gui\\.[a-zA-Z0-9_]+(?:\\.[a-zA-Z0-9_]+)*\\.?)\"")]
    private static partial Regex KeyLiteral();

    [GeneratedRegex("\\{([a-zA-Z0-9_]+)\\}")]
    private static partial Regex Placeholder();

    private static readonly StringEntry[] All = [.. GuiStrings.All, .. StaticHardwareStrings.CreateEntries(), .. PcMieru.Checks.RecordStrings.All];

    private static readonly HashSet<string> Registered = All.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Keys_are_unique_and_owned_by_gui()
    {
        Assert.Equal(All.Length, Registered.Count);
        Assert.All(All, e => Assert.StartsWith("gui.", e.Key, StringComparison.Ordinal));
    }

    [Fact]
    public void Both_languages_have_text_and_use_the_same_placeholders()
    {
        foreach (var entry in All)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Ja), entry.Key + " ja");
            Assert.False(string.IsNullOrWhiteSpace(entry.En), entry.Key + " en");
            Assert.Equal(PlaceholdersOf(entry.Ja), PlaceholdersOf(entry.En));
        }
    }

    [Fact]
    public void Cpu_live_sources_are_valid_utf8_without_replacement_characters()
    {
        var corePages = Path.Combine(Directory.GetParent(Harness.GuiSource)!.FullName, "PcMieru.Core", "Collection");
        var guiPages = Path.Combine(Harness.GuiSource, "Pages");
        var encoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        foreach (var (directory, file) in new[]
        {
            (corePages, "CpuLiveRules.cs"), (corePages, "CpuLiveSession.cs"), (corePages, "CpuThermalZones.cs"),
            (guiPages, "CpuLivePanel.cs"), (guiPages, "CpuLivePanel.Sampling.cs"), (guiPages, "PerformancePage.cs"),
        })
        {
            var source = encoding.GetString(File.ReadAllBytes(Path.Combine(directory, file)));
            Assert.DoesNotContain("\uFFFD", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Registering_twice_is_harmless()
    {
        Strings.Register(GuiStrings.All);
        Strings.Register(GuiStrings.All);
        Assert.Equal("Processes", Strings.Get("gui.nav.processes", Language.En));
    }

    [Fact]
    public void Cpu_live_texts_use_the_common_startup_registration()
    {
        Strings.Register(GuiStrings.All);
        var entries = GuiStrings.All.Where(e => e.Key.StartsWith("gui.perf.live.", StringComparison.Ordinal)).ToArray();
        Assert.Contains(entries, e => e.Key == "gui.perf.live.details");
        Assert.Contains(entries, e => e.Key == "gui.perf.live.celsius");
        Assert.All(entries, entry =>
        {
            Assert.Equal(entry.Ja, Strings.Get(entry.Key, Language.Ja));
            Assert.Equal(entry.En, Strings.Get(entry.Key, Language.En));
        });
    }

    [Fact]
    public void Recording_texts_are_registered_on_demand_in_both_languages()
    {
        var entries = PcMieru.Checks.RecordStrings.All;
        Assert.DoesNotContain(GuiStrings.All, e => e.Key.StartsWith("gui.rec.", StringComparison.Ordinal));
        RecordingHub.RegisterStrings();
        RecordingHub.RegisterStrings();
        Assert.All(entries, e =>
        {
            Assert.Equal(e.Ja, Strings.Get(e.Key, Language.Ja));
            Assert.Equal(e.En, Strings.Get(e.Key, Language.En));
        });
    }

    [Fact]
    public void Every_gui_key_written_in_the_source_is_registered()
    {
        var files = Directory.GetFiles(Harness.GuiSource, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && Path.GetFileName(f) != "GuiStrings.cs")
            .ToArray();
        Assert.NotEmpty(files);

        var problems = new List<string>();
        var seen = 0;
        foreach (var file in files)
        {
            foreach (Match match in KeyLiteral().Matches(File.ReadAllText(file)))
            {
                seen++;
                var key = match.Groups[1].Value;
                if (key == "gui.ini")
                {
                    continue; // the settings file name, not a string key
                }

                var known = key.EndsWith('.')
                    ? Registered.Any(r => r.StartsWith(key, StringComparison.Ordinal))
                    : Registered.Contains(key);
                if (!known)
                {
                    problems.Add(Path.GetFileName(file) + ": " + key);
                }
            }
        }

        Assert.True(seen > 20, "the scan found only " + seen + " keys; the pattern is probably broken");
        Assert.Empty(problems);
    }

    [Fact]
    public void Texts_built_from_an_enum_exist_for_every_member()
    {
        using var _ = Harness.Locale();
        Check("gui.proc.state.", Enum.GetValues<ProcessState>());
        Check("gui.svc.state.", Enum.GetValues<ServiceState>());
        Check("gui.svc.start.", Enum.GetValues<ServiceStartType>());
        Check("gui.startup.state.", Enum.GetValues<StartupState>());
        Check("gui.overview.certainty.", Enum.GetValues<ObservationCertainty>());
        Check("gui.update.mode.", Enum.GetValues<UpdateMode>());
        Check("gui.update.placement.", Enum.GetValues<PlacementKind>());
        // None means "no refusal" and has no text; every other reason has one (ja and en), because the settings page says it to the owner.
        Check("gui.update.refusal.", Enum.GetValues<UpdateRefusal>().Where(reason => reason != UpdateRefusal.None).ToArray());
    }

    [Fact]
    public void Every_reason_the_last_stage_may_name_for_not_using_the_delta_has_a_sentence_in_both_languages()
    {
        using var _ = Harness.Locale();
        Assert.NotEmpty(StageDiagnostics.SkipReasons);
        foreach (var reason in StageDiagnostics.SkipReasons)
        {
            var key = "gui.update.laststage.reason." + reason.ToLowerInvariant();
            Assert.Contains(key, Registered);
            foreach (var language in new[] { Language.Ja, Language.En })
            {
                Assert.NotEqual("[" + key + "]", Strings.Get(key, language));
            }
        }

        // and no sentence is left over for a reason the stage cannot write
        var known = StageDiagnostics.SkipReasons.Select(r => "gui.update.laststage.reason." + r.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(known.Order(StringComparer.Ordinal), Registered.Where(k => k.StartsWith("gui.update.laststage.reason.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_missing_key_shows_as_a_bracketed_placeholder_which_the_smoke_run_looks_for()
    {
        Assert.True(SmokeText.IsPlaceholder(Strings.Get("gui.no.such.key")));
        Assert.False(SmokeText.IsPlaceholder(Strings.Get("gui.nav.processes", Language.En)));
    }

    private static void Check<T>(string prefix, T[] members)
        where T : struct, Enum
    {
        foreach (var member in members)
        {
            var key = prefix + member.ToString().ToLowerInvariant();
            foreach (var language in new[] { Language.Ja, Language.En })
            {
                var text = Strings.Get(key, language);
                Assert.NotEqual("[" + key + "]", text);
            }
        }
    }

    private static string[] PlaceholdersOf(string text) =>
        [.. Placeholder().Matches(text).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal)];
}
