using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcMieru.Gui.Tests;

/// <summary>
/// Does a translated text really fit the part it is shown in? The pseudo-locale walk (<see cref="PseudoLocaleLayoutTests"/>) asks that of Qps only, which is 1.4 times as many Latin
/// characters; the real languages differ in width per character (German words, Russian and Spanish are long, Korean and Chinese are wide per glyph but short in count). This builds every screen of
/// the real app (every page, every Checks tab, every window the app opens) under each language with the real fonts of this machine, at the real size of each control, and collects what
/// <see cref="SmokeClip"/> and <see cref="DrawnText"/> find that does not fit: a wrapped label, button or check box taller than its control, a column header wider than its column,
/// a combo box text wider than its field, a part that sticks out of its parent, a label cut to an ellipsis, and the text the custom-drawn parts (the navigation, the cards, the tables) cut.
///
/// REPORT MODE: nothing here fails on a finding. If the environment variable PCM_FIT_REPORT names a file, a UTF-8 report is written there (nothing is written when it is unset).
/// PCM_FIT_DPIS (default "100"; for example "100,150") chooses the DPIs. The baseline languages (Ja, En) are in the report as well, and the translation-attributable candidates are the
/// ones that are not found in English, or found there but not as bad.
/// </summary>
public sealed class UiFitReportTests
{
    private static readonly Language[] Shipped = [Language.ZhHans, Language.ZhHant, Language.Ko, Language.Es, Language.PtBr, Language.De, Language.Fr, Language.Ru];

    [Trait("Category", "RealMachine")]
    [Fact]
    public void Fit_report_for_the_eight_new_languages_and_the_baselines()
    {
        var dpis = (Environment.GetEnvironmentVariable("PCM_FIT_DPIS") ?? "100").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
        var report = Environment.GetEnvironmentVariable("PCM_FIT_REPORT");
        var results = new List<LanguageResult>();
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            foreach (var language in new[] { Language.En, Language.Ja }.Concat(Shipped))
            {
                results.Add(UiFit.Walk(language, dpis));
            }
        }));

        // The machinery ran: every language walked every screen and the custom-drawn parts handed their text over (a walk that looks at nothing finds nothing).
        foreach (var result in results)
        {
            Assert.True(result.Screens >= 15, $"{result.Tag}: only {result.Screens} screens were walked");
            // The count is what the pages show on THIS machine (rows of the process, service and drive tables), so it moves: 2026-12-17 on one machine, same sha, en drew 970 in a run with other tests
            // before it and 1000 alone, and every other language 967-973. 900 sits just under that observed minimum (967): a real drop of more than a few percent in what the walk draws now fails, while the machine-to-machine spread passes.
            Assert.True(result.Drawn > 900, $"{result.Tag}: the walk drew only {result.Drawn} texts");
            if (result.Language is not (Language.En or Language.Ja))
            {
                // The language was really shown (a shipped file that fell back to English as a whole would make the walk a second English one).
                Assert.True(result.TranslatedGuiKeys > 100, $"{result.Tag}: only {result.TranslatedGuiKeys} gui texts differ from English");
            }
        }

        if (!string.IsNullOrEmpty(report))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
            File.WriteAllText(report, UiFit.Format(results, dpis), new UTF8Encoding(false));
        }
    }

    /// <summary>
    /// The proof that the measurement sees what it is for: one real label of the real app (the "build code" button of the Hardware page, key gui.hw.pcb1) is given a deliberately overlong
    /// German text through a translation overlay, and has to come out as a finding that names that very key; the same overlay with the English text there has to come out clean. Without this
    /// a report with nothing in it could mean "all fits" or "looks at nothing".
    /// </summary>
    [Trait("Category", "RealMachine")]
    [Fact]
    public void A_deliberately_overlong_translation_is_found_and_named_by_its_key()
    {
        const string Key = "gui.hw.pcb1";
        var overlong = string.Join(" ", Enumerable.Repeat("Ueberlangerbeschriftungswort", 12));
        LanguageResult? withLong = null;
        LanguageResult? control = null;
        PseudoLocaleLayoutTests.OnFreshThread(() => Ui.Run(_ =>
        {
            using (Strings.UseOverlay(Overlay(Language.De, Key, overlong)))
            {
                withLong = UiFit.Walk(Language.De, [100]);
            }

            using (Strings.UseOverlay(Overlay(Language.De, Key, Strings.Get(Key, Language.En))))
            {
                control = UiFit.Walk(Language.De, [100]);
            }
        }));

        var hits = withLong!.Rows.Where(r => r.Part == "Button:partsBuildCode").ToList();
        Assert.NotEmpty(hits);
        Assert.Contains(hits, r => UiFit.KeysOf(r.Text, withLong!.Texts).Contains(Key));
        Assert.DoesNotContain(control!.Rows, r => r.Part == "Button:partsBuildCode");
    }

    /// <summary>The measurement is not blind to what a row says: severity is read out of the words of the finding (how many pixels were needed, how many there were).</summary>
    [Fact]
    public void Severity_is_read_from_the_words_of_a_finding()
    {
        Assert.Equal(2.0, UiFit.Severity("Button:x \"abc\" needs 60px, has 30px").Ratio, 3);
        Assert.Equal(1.5, UiFit.Severity("MetricCard:c draws \"abc\" cut to an ellipsis (150px in 100px)").Ratio, 3);
        Assert.Equal(1.25, UiFit.Severity("ListView:l header \"abc\" is wider than its column (80px, needs 100px at 96 dpi)").Ratio, 3);
        Assert.Equal(1.5, UiFit.Severity("Button:b sticks out of p (300x40 in 200x50)").Ratio, 3);
        Assert.Equal(1.0, UiFit.Severity("something else entirely").Ratio, 3);
    }

    private static TranslationOverlay Overlay(Language language, string key, string text)
    {
        // The English text the hash is made from has to be registered (the rig does it too; a key nobody registered reads "[key]" and the overlay would be judged stale).
        Strings.Register(GuiStrings.All);
        var entries = new JsonObject
        {
            [key] = new JsonObject { ["t"] = text, ["src"] = TranslationOverlay.SourceHash(Strings.Get(key, Language.En)) },
        };
        var json = new JsonObject { ["_lang"] = LanguageTags.ToTag(language), ["entries"] = entries }.ToJsonString();
        return new TranslationOverlay(l => l == language ? new MemoryStream(Encoding.UTF8.GetBytes(json)) : null);
    }

    internal sealed record LanguageResult(Language Language, string Tag, int Screens, int Drawn, int TranslatedGuiKeys, IReadOnlyList<FitRow> Rows, IReadOnlyList<(string Key, string Text)> Texts);

    internal sealed record FitRow(string Dpi, string Scene, string Screen, string Part, string Kind, string Text)
    {
        public string Key => Part + " | " + Kind;
    }

    internal static class UiFit
    {
        private static readonly Regex Quoted = new("\"([^\"]*)\"", RegexOptions.Compiled);

        public static LanguageResult Walk(Language language, IReadOnlyList<int> dpis)
        {
            var rows = new List<FitRow>();
            var screens = 0;
            var drawn = 0;
            foreach (var dpi in dpis)
            {
                // Light theme only: the colours do not change a width.
                using var rig = new QpsRig(language, ThemeMode.Light, dpi);
                Assert.Equal(language, Strings.Current);
                Assert.Equal(96 * dpi / 100, rig.Form.DeviceDpi);
                screens += Screens(rig, dpi + "dpi", "std", rows, ref drawn);
                foreach (var (name, found) in PseudoLocaleDialogs.All(rig, dpi))
                {
                    foreach (var (key, count) in found.Counts)
                    {
                        var split = key.IndexOf(" | ", StringComparison.Ordinal);
                        rows.Add(new FitRow(dpi + "dpi", "std", name, key[..split], key[(split + 3)..], found.Examples[key] + (count > 1 ? " (x" + count + ")" : string.Empty)));
                    }

                    screens++;
                    drawn += found.Drawn;
                }

                rig.Shrink();
                screens += Screens(rig, dpi + "dpi", "min", rows, ref drawn);
            }

            var texts = Strings.All.Select(e => (e.Key, Text: Strings.Get(e.Key, language))).ToArray();
            var translated = language is Language.En or Language.Ja ? 0 : Strings.All.Count(e => e.Key.StartsWith("gui.", StringComparison.Ordinal) && Strings.Get(e.Key, language) != e.En);
            return new LanguageResult(language, LanguageTags.ToTag(language), screens, drawn, translated, rows, texts);
        }

        private static int Screens(QpsRig rig, string dpi, string scene, List<FitRow> rows, ref int drawn)
        {
            var form = rig.Form;
            var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
            var count = 0;
            foreach (var screen in PseudoLocaleWalk.Screens(rig))
            {
                var slash = screen.IndexOf('/');
                Assert.True(form.ShowPage(slash < 0 ? screen : screen[..slash]), screen);
                var page = form.CurrentPage ?? throw new InvalidOperationException(screen);
                if (slash >= 0)
                {
                    ((ChecksPage)page).SelectTab(screen[(slash + 1)..]);
                }

                Assert.True(Ui.PumpUntil(() => page.IsReady, 15_000), screen + " never got its data");
                Ui.Settle(() => form.Size + "|" + page.Size + "|" + page.IsReady);
                var trace = QpsRig.Paint(form);
                drawn += trace.Drawn;
                foreach (var finding in SmokeClip.ClippedList(form).Concat(SmokeClip.GapList(form, work)).Concat(trace.Problems.Select(SmokeClip.Find)))
                {
                    var split = ScreenFindings.KeyOf(finding);
                    var at = split.IndexOf(" | ", StringComparison.Ordinal);
                    var words = finding.Text;
                    if (!words.Contains('"', StringComparison.Ordinal) && !ScreenFindings.IsUnnamed(split[..at]) && At(form, split[..at]) is { Text.Length: > 0 } owner)
                    {
                        // A part that sticks out says which part, not what it says: its own text is added (28 characters and "...", as the other findings quote), so the string key can be found.
                        words += " [text \"" + (owner.Text.Length <= 28 ? owner.Text : owner.Text[..28] + "...") + "\"]";
                    }

                    rows.Add(new FitRow(dpi, scene, screen, split[..at], split[(at + 3)..], words));
                }

                count++;
            }

            return count;
        }

        /// <summary>The visible part of a window named "Type:Name" (the first, when there are several), or null.</summary>
        private static Control? At(Control root, string part)
        {
            foreach (Control child in root.Controls)
            {
                if (child.Visible && $"{child.GetType().Name}:{child.Name}" == part)
                {
                    return child;
                }

                if (At(child, part) is { } inner)
                {
                    return inner;
                }
            }

            return null;
        }

        /// <summary>How much more room the text needed than it had (1.0 when the words do not say), and by how many pixels.</summary>
        public static (double Ratio, int Extra) Severity(string words)
        {
            static (double, int) Of(int need, int had) => (had <= 0 ? 1.0 : (double)need / had, need - had);

            if (Regex.Match(words, @"needs (\d+)px, has (\d+)px") is { Success: true } a)
            {
                return Of(int.Parse(a.Groups[1].Value), int.Parse(a.Groups[2].Value));
            }

            if (Regex.Match(words, @"\((\d+)px in (\d+)px\)") is { Success: true } b)
            {
                return Of(int.Parse(b.Groups[1].Value), int.Parse(b.Groups[2].Value));
            }

            if (Regex.Match(words, @"\((\d+)px, has (\d+)px\)") is { Success: true } c)
            {
                return Of(int.Parse(c.Groups[1].Value), int.Parse(c.Groups[2].Value));
            }

            if (Regex.Match(words, @"\((\d+)px, needs (\d+)px at") is { Success: true } d)
            {
                return Of(int.Parse(d.Groups[2].Value), int.Parse(d.Groups[1].Value));
            }

            if (Regex.Match(words, @"ends at (\d+)px of (\d+)px") is { Success: true } e)
            {
                return Of(int.Parse(e.Groups[1].Value), int.Parse(e.Groups[2].Value));
            }

            if (Regex.Match(words, @"\((\d+)x(\d+) in (\d+)x(\d+)\)") is { Success: true } f)
            {
                var x = Of(int.Parse(f.Groups[1].Value), int.Parse(f.Groups[3].Value));
                var y = Of(int.Parse(f.Groups[2].Value), int.Parse(f.Groups[4].Value));
                return x.Item1 >= y.Item1 ? x : y;
            }

            return (1.0, 0);
        }

        /// <summary>The string keys whose text in the language is the text a finding quotes (the finding keeps 28 characters and "..."); empty when none is (a text made of parts).</summary>
        public static IReadOnlyList<string> KeysOf(string words, IReadOnlyList<(string Key, string Text)> texts)
        {
            if (Quoted.Match(words) is not { Success: true } m)
            {
                return [];
            }

            var quoted = m.Groups[1].Value;
            var cut = quoted.EndsWith("...", StringComparison.Ordinal) && quoted.Length == 31;
            var prefix = cut ? quoted[..28] : quoted;
            if (prefix.Length == 0)
            {
                return [];
            }

            return texts.Where(t => cut ? t.Text.StartsWith(prefix, StringComparison.Ordinal) : string.Equals(t.Text, prefix, StringComparison.Ordinal))
                .Select(static t => t.Key).Distinct(StringComparer.Ordinal).Take(3).ToList();
        }

        public static string Format(IReadOnlyList<LanguageResult> results, IReadOnlyList<int> dpis)
        {
            var sb = new StringBuilder();
            var english = results.First(static r => r.Language == Language.En);
            // The worst English ratio of each key: a language's finding is a translation's doing when English does not have it, or has it with less to spare.
            var englishWorst = english.Rows.GroupBy(static r => r.Key).ToDictionary(static g => g.Key, static g => g.Max(r => Severity(r.Text).Ratio), StringComparer.Ordinal);
            sb.AppendLine("PC Mieru UI-fit report (report mode: nothing fails). DPIs: " + string.Join(", ", dpis) + "; light theme; sizes: usual window (std) and the smallest window the user can make (min).");
            sb.AppendLine("A row is a part whose text does not fit its real size here (clipped, cut to an ellipsis, wrapped taller than its control, header wider than its column, part sticking out of its parent).");
            sb.AppendLine("attributable = not found in English at all, or found there with a smaller overflow ratio (+0.05). ratio = needed / available (width or height as the kind says).");
            sb.AppendLine("Controls whose rows carry no ratio (1.00) have no pixel figures in the finding. Strings come from the real files; sample data is the fake machine of the smoke run (English/Latin sample text).");
            sb.AppendLine();
            sb.AppendLine("SUMMARY (unique part|kind|text rows; attributable = rows that a translation caused or worsened)");
            sb.AppendLine("lang      screens  drawn   rows  unique  attributable  attributable-keys-of-the-same-part-and-kind");
            var perLanguage = new Dictionary<LanguageResult, List<(FitRow Row, double Ratio, int Extra, IReadOnlyList<string> Keys, bool Attributable)>>();
            foreach (var result in results)
            {
                var unique = result.Rows.GroupBy(static r => r.Part + "|" + r.Kind + "|" + r.Text).Select(static g => g.First()).ToList();
                var list = unique.Select(r =>
                {
                    var (ratio, extra) = Severity(r.Text);
                    var attributable = result.Language != Language.En && (!englishWorst.TryGetValue(r.Key, out var baseline) || ratio > baseline + 0.05);
                    return (Row: r, Ratio: ratio, Extra: extra, Keys: KeysOf(r.Text, result.Texts), Attributable: attributable);
                }).ToList();
                perLanguage[result] = list;
                var partKinds = list.Where(static x => x.Attributable).Select(static x => x.Row.Key).Distinct(StringComparer.Ordinal).Count();
                sb.AppendLine($"{result.Tag,-9} {result.Screens,7} {result.Drawn,6} {result.Rows.Count,6} {list.Count,7} {(result.Language == Language.En ? "baseline" : list.Count(static x => x.Attributable).ToString()),12}  {(result.Language == Language.En ? "-" : partKinds.ToString())}");
            }

            sb.AppendLine();
            foreach (var result in results)
            {
                var list = perLanguage[result];
                sb.AppendLine("=== " + result.Tag + " ===");
                if (result.Language == Language.En)
                {
                    sb.AppendLine("baseline: every finding in English (what the layout does before any translation); " + list.Count + " unique rows.");
                }
                else
                {
                    sb.AppendLine($"gui texts that differ from English: {result.TranslatedGuiKeys}; unique rows {list.Count}; attributable {list.Count(static x => x.Attributable)}; also in English as bad or worse {list.Count(static x => !x.Attributable)}.");
                    sb.AppendLine("10 worst attributable (grouped by string key, else by quoted text), by ratio then pixels:");
                    var worst = list.Where(static x => x.Attributable)
                        .GroupBy(static x => x.Keys.Count > 0 ? string.Join("|", x.Keys) : "? " + Quoted.Match(x.Row.Text).Groups[1].Value + " @" + x.Row.Part)
                        .Select(static g => g.OrderByDescending(static x => x.Ratio).ThenByDescending(static x => x.Extra).First())
                        .OrderByDescending(static x => x.Ratio).ThenByDescending(static x => x.Extra).Take(10).ToList();
                    foreach (var x in worst)
                    {
                        sb.AppendLine("  " + Line(x.Row, x.Ratio, x.Extra, x.Keys));
                    }

                    if (worst.Count == 0)
                    {
                        sb.AppendLine("  (none)");
                    }
                }

                sb.AppendLine(result.Language == Language.En ? "all rows:" : "all attributable rows (by ratio):");
                foreach (var x in list.Where(x => result.Language == Language.En || x.Attributable).OrderByDescending(static x => x.Ratio).ThenBy(static x => x.Row.Key, StringComparer.Ordinal))
                {
                    sb.AppendLine("  " + Line(x.Row, x.Ratio, x.Extra, x.Keys));
                }

                sb.AppendLine();
            }

            return sb.ToString();
        }

        private static string Line(FitRow r, double ratio, int extra, IReadOnlyList<string> keys) =>
            $"{ratio:0.00}x +{extra,3}px  {(keys.Count > 0 ? string.Join("|", keys) : "?")}  [{r.Dpi} {r.Scene} {r.Screen}] {r.Key}  {r.Text}";
    }
}
