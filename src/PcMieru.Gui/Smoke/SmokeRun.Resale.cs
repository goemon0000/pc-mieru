namespace PcMieru.Gui;

internal static partial class SmokeRun
{
    private sealed partial class Runner
    {
        public async Task ResaleScript()
        {
            if (dpiPercent > 0) await EmulateDpi();
            foreach (var language in new[] { Language.Ja, Language.En, Language.De })
            {
                context.SetLanguage(language);
                foreach (var theme in new[] { ThemeMode.Light, ThemeMode.Dark })
                {
                    context.SetTheme(theme);
                    var label = $"{language}/{theme}/resale";
                    if (await Open("resale") is not ResalePage page)
                    {
                        Check("resale: page opens (" + label + ")", false, LastOpen);
                        continue;
                    }
                    if (shotsDirectory is not null)
                    {
                        var scale = dpiPercent > 0 ? "@" + dpiPercent : "";
                        _shots.Add(await Capture(shotsDirectory, $"{SmokeLanguages.Tag(language)}-{theme.ToString().ToLowerInvariant()}-resale{scale}.png"));
                    }
                    await ResaleResults(page, language, theme, label, requireFixtures: true);
                }
            }
        }

        private async Task ResaleResults(ResalePage page, Language language, ThemeMode theme, string label, bool requireFixtures = false)
        {
            Check("resale: this PC draft (" + label + ")", page.VisibleDraft.Length > 0 && page.CopyButton.Enabled &&
                page.SaveMeasurementButton.Enabled && page.VisibleDraft.Length <= 1000);
            CheckResaleLayout(page, label);
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "PcMieru.slnx")))
            {
                root = root.Parent;
            }
            if (root is null)
            {
                if (requireFixtures) Check("resale: source fixture directory", false);
                return; // Published smoke runs need no source checkout.
            }

            foreach (var fixture in new[] { "windows-laptop", "usb-desktop-warnings" })
            {
                await page.OpenResultAsync(Path.Combine(root.FullName, "tests", "Shared", "condition", fixture + ".json"));
                var name = label + "/" + fixture;
                // A refused file leaves the earlier result on the page: only text of this very file shows that it was opened.
                string[] expected = fixture == "windows-laptop" ? ["Example Core 7 1000U"]
                    : ["Example Ryzen 5 9999", Strings.Get("report.resale.caution")];
                Check("resale: imported result (" + name + ")", page.IsImported && page.StatusText.Length == 0 &&
                    expected.All(text => page.VisibleDraft.Contains(text, StringComparison.Ordinal)) &&
                    page.CopyButton.Enabled && page.SaveTextButton.Enabled && !page.SaveMeasurementButton.Enabled &&
                    page.VisibleDraft.Length <= 1000, page.StatusText);
                CheckResaleLayout(page, name);
                if (shotsDirectory is not null)
                {
                    var scale = dpiPercent > 0 ? "@" + dpiPercent : "";
                    _shots.Add(await Capture(shotsDirectory, $"{SmokeLanguages.Tag(language)}-{theme.ToString().ToLowerInvariant()}-resale-{fixture}{scale}.png"));
                }
            }

            // The PC that arrived is the USB result opened last; the seller's file is the laptop.
            await page.CompareAsync(Path.Combine(root.FullName, "tests", "Shared", "condition", "windows-laptop.json"));
            foreach (var unfolded in new[] { false, true })
            {
                var name = label + "/compare" + (unfolded ? "-all" : "");
                if (unfolded) page.FoldButton.PerformClick();
                Check("resale: comparison (" + name + ")", page.IsComparing && page.StatusText.Length == 0 && page.CopyComparisonButton.Enabled &&
                    page.VisibleComparison.Contains("Example Core 7 1000U", StringComparison.Ordinal) &&
                    page.VisibleComparison.Contains(Strings.Get("report.resale.disclaimer"), StringComparison.Ordinal), page.StatusText);
                CheckResaleLayout(page, name);
                if (shotsDirectory is not null)
                {
                    var scale = dpiPercent > 0 ? "@" + dpiPercent : "";
                    _shots.Add(await Capture(shotsDirectory,
                        $"{SmokeLanguages.Tag(language)}-{theme.ToString().ToLowerInvariant()}-resale-compare{(unfolded ? "-all" : "")}{scale}.png"));
                }
            }
            page.CloseComparison();
            page.OpenClaims();
            page.ClaimInput("memory").Text = "16 GB";
            Check("resale: listing text (" + label + ")", page.IsClaiming && page.CopyClaimsButton.Enabled &&
                page.VisibleClaims.Contains("Example Ryzen 5 9999", StringComparison.Ordinal) &&
                page.VisibleClaims.Contains(Strings.Get("report.resale.disclaimer"), StringComparison.Ordinal), page.StatusText);
            CheckResaleLayout(page, label + "/claims");
            if (shotsDirectory is not null)
            {
                var scale = dpiPercent > 0 ? "@" + dpiPercent : "";
                _shots.Add(await Capture(shotsDirectory, $"{SmokeLanguages.Tag(language)}-{theme.ToString().ToLowerInvariant()}-resale-claims{scale}.png"));
            }
            page.ClaimInput("memory").Text = "";
            page.CloseClaims();
            await page.MeasureAsync();
        }

        private void CheckResaleLayout(ResalePage page, string label)
        {
            var faults = ResaleLayoutProblems(page).ToArray();
            Check("resale: no clipped or overlapping controls (" + label + ")", faults.Length == 0, string.Join(" | ", faults));
            var missing = SmokeText.Missing(page).Concat(SmokeText.Texts(page).Where(t => t.Contains("[report.resale.", StringComparison.Ordinal))).ToArray();
            Check("resale: all texts (" + label + ")", missing.Length == 0, string.Join(" | ", missing));
            var colors = SmokeTheme.Mismatches(page, context.Theme.Palette).ToArray();
            Check("resale: theme (" + label + ")", colors.Length == 0, string.Join(" | ", colors));
        }

    }

    internal static IEnumerable<string> ResaleLayoutProblems(Control page) => SmokeClip.Clipped(page).Concat(Overlaps(page));

    private static IEnumerable<string> Overlaps(Control parent)
    {
        var children = parent.Controls.Cast<Control>().Where(c => c.Visible && c.Width > 0 && c.Height > 0).ToArray();
        for (var i = 0; i < children.Length; i++)
        {
            for (var j = i + 1; j < children.Length; j++)
            {
                if (children[i].Bounds.IntersectsWith(children[j].Bounds))
                {
                    yield return $"{children[i].GetType().Name}:{children[i].Name} {children[i].Bounds} / " +
                        $"{children[j].GetType().Name}:{children[j].Name} {children[j].Bounds}";
                }
            }
            foreach (var fault in Overlaps(children[i])) yield return fault;
        }
    }
}
