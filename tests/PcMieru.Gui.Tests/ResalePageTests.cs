using System.Reflection;
using System.Runtime.InteropServices;
using PcMieru.Core.Resale;

namespace PcMieru.Gui.Tests;

public class ResalePageTests
{
    private static string Fixture(string name) => Path.Combine(Harness.Root, "tests", "Shared", "condition", name + ".json");
    private static ConditionDocument LocalDocument() => ConditionImporter.Import(File.ReadAllBytes(Fixture("windows-laptop")));

    [Fact]
    public void Every_new_GUI_text_has_a_translation_in_all_ten_languages()
    {
        using var locale = Harness.Locale();
        foreach (var language in Strings.ProvidedLanguages.Where(l => l != Language.En))
        {
            foreach (var entry in ResalePageStrings.All)
            {
                var text = Strings.Get(entry.Key, language);
                Assert.NotEqual(entry.En, text);
                Assert.DoesNotContain("[" + entry.Key + "]", text);
            }
        }
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    [InlineData(Language.De)]
    public void Layout_fits_the_local_and_imported_results_at_two_window_sizes(Language language)
    {
        Ui.Run(ui =>
        {
            using var locale = Harness.Locale(language);
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var context = new GuiContext(services, pump, theme, new GuiSettings());
            using var page = new ResalePage(context, _ => Task.FromResult((LocalDocument(), false)));
            page.Size = new Size(900, 550);
            page.OnActivated();
            Assert.True(ui.Until(() => page.IsReady));
            Assert.Empty(SmokeRun.ResaleLayoutProblems(page));
            foreach (var name in new[] { "windows-laptop", "usb-desktop-warnings" })
            {
                var open = page.OpenResultAsync(Fixture(name));
                Assert.True(ui.Until(() => open.IsCompleted));
                open.GetAwaiter().GetResult();
                Assert.True(page.IsImported);
                foreach (var size in new[] { new Size(900, 550), new Size(550, 390) })
                {
                    page.Size = size;
                    page.PerformLayout();
                    Assert.Empty(SmokeRun.ResaleLayoutProblems(page));
                }
            }
            // The comparison takes the place of the draft: same page, same sizes, folded and with all matches.
            Finish(ui, page.CompareAsync(Fixture("windows-laptop")));
            foreach (var size in new[] { new Size(900, 550), new Size(550, 390) })
            {
                page.Size = size;
                foreach (var _ in new[] { "folded", "all" })
                {
                    page.PerformLayout();
                    Assert.Empty(SmokeRun.ResaleLayoutProblems(page));
                    page.FoldButton.PerformClick();
                }
            }
            page.OpenClaims();
            page.ClaimInput("memory").Text = "8 GB";
            foreach (var size in new[] { new Size(900, 550), new Size(550, 390) })
            {
                page.Size = size;
                page.PerformLayout();
                Assert.Empty(SmokeRun.ResaleLayoutProblems(page));
            }
            CaptureControlIfRequested(context, ui, theme, language);
        });
    }

    // The real-window smoke uses PrintWindow at actual emulated DPI. For a
    // test host with no desktop, this optional render exercises the controls
    // at scaled fonts and sizes without opening the application window.
    private static void CaptureControlIfRequested(GuiContext context, QueueContext ui, ThemeService theme, Language language)
    {
        if (Environment.GetEnvironmentVariable("PCM_RESALE_CONTROL_SHOTS") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        var originalTheme = theme.Mode;
        try
        {
            foreach (var scale in new[] { 1f, 1.5f, 2f })
            {
                using var font = new Font(SystemFonts.DefaultFont.FontFamily, SystemFonts.DefaultFont.Size * scale);
                using var page = new ResalePage(context);
                page.Scale(new SizeF(scale, scale));
                page.Font = font;
                page.Size = new Size((int)(900 * scale), (int)(550 * scale));
                page.OnActivated();
                Assert.True(ui.Until(() => page.IsReady));
                foreach (var source in new[] { "this-pc", "windows-laptop", "usb-desktop-warnings" })
                {
                    if (source != "this-pc")
                    {
                        var open = page.OpenResultAsync(Fixture(source));
                        Assert.True(ui.Until(() => open.IsCompleted));
                        open.GetAwaiter().GetResult();
                    }
                    Assert.NotEmpty(page.VisibleDraft);
                    page.PerformLayout();
                    var faults = SmokeRun.ResaleLayoutProblems(page).ToArray();
                    Assert.True(faults.Length == 0, string.Join(Environment.NewLine, faults));
                    foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark })
                    {
                        theme.Mode = mode;
                        theme.Apply(page);
                        using var bitmap = new Bitmap(page.Width, page.Height);
                        page.DrawToBitmap(bitmap, page.ClientRectangle);
                        bitmap.Save(Path.Combine(directory, $"{language}-{mode}-{source}@{scale * 100:0}.png"));
                    }
                }
                Finish(ui, page.CompareAsync(Fixture("windows-laptop")));
                foreach (var state in new[] { "compare", "compare-all", "claims" })
                {
                    if (state == "claims")
                    {
                        page.OpenClaims();
                        page.ClaimInput("cpu").Text = "Ryzen 5 9999";
                        page.ClaimInput("memory").Text = "16 GB";
                        page.ClaimInput("storage").Text = "SSD 512 GB";
                    }
                    page.PerformLayout();
                    Assert.Empty(SmokeRun.ResaleLayoutProblems(page));
                    foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark })
                    {
                        theme.Mode = mode;
                        theme.Apply(page);
                        using var bitmap = new Bitmap(page.Width, page.Height);
                        page.DrawToBitmap(bitmap, page.ClientRectangle);
                        bitmap.Save(Path.Combine(directory, $"{language}-{mode}-{state}@{scale * 100:0}.png"));
                    }
                    page.FoldButton.PerformClick();
                }
            }
        }
        finally
        {
            theme.Mode = originalTheme;
        }
    }

    [Fact]
    public void Draft_gates_actions_and_copy_is_exactly_the_preview()
    {
        Ui.Run(ui =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var context = new GuiContext(services, pump, theme, new GuiSettings());
            var held = new TaskCompletionSource<(ConditionDocument, bool)>();
            var started = new TaskCompletionSource<CancellationToken>();
            using var page = new ResalePage(context, ct =>
            {
                started.SetResult(ct);
                return held.Task;
            });
            Assert.False(page.CopyButton.Enabled);
            Assert.False(page.SaveTextButton.Enabled);
            Assert.False(page.SaveMeasurementButton.Enabled);
            page.OnActivated();
            Assert.False(page.CopyButton.Enabled);
            Assert.True(ui.Until(() => started.Task.IsCompleted));
            var rejected = page.OpenResultAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"));
            Assert.True(ui.Until(() => rejected.IsCompleted));
            rejected.GetAwaiter().GetResult();
            Assert.False(started.Task.Result.IsCancellationRequested);
            Assert.Equal(ResaleStrings.Error(ResaleErrorCode.Read, Language.En), page.StatusText);
            held.SetResult((LocalDocument(), true));
            Assert.True(ui.Until(() => page.IsReady));
            Assert.True(page.CopyButton.Enabled);
            Assert.True(page.SaveTextButton.Enabled);
            Assert.True(page.SaveMeasurementButton.Enabled);
            Assert.Equal(Strings.Get("report.resale.historyUnread"), page.HistoryText);
            Assert.InRange(page.VisibleDraft.Length, 1, 1000);
            string? copied = null;
            context.ClipboardWriter = text => copied = text;
            page.CopyButton.PerformClick();
            Assert.Equal(page.VisibleDraft, copied);
            var shortDraft = page.VisibleDraft;
            var mode = Assert.IsType<ComboBox>(page.Controls.Find("resaleMode", true).Single());
            mode.SelectedIndex = 1;
            Assert.True(page.VisibleDraft.Length > shortDraft.Length);
            page.Input("usage").Text = "seller@example.com";
            Assert.True(page.CopyButton.Enabled);
            Assert.Contains("seller@example.com", page.VisibleDraft);
            Assert.Contains(Strings.Get("report.resale.notesPrivacy"), page.Controls.Find("resale.warning.usage", true).Single().Text);
            page.CopyButton.PerformClick();
            Assert.Equal(page.VisibleDraft, copied);
            page.Input("usage").Text = "\u200d";
            Assert.Equal("\u200d", page.Input("usage").Text);
            Assert.False(page.CopyButton.Enabled);
            Assert.False(page.SaveTextButton.Enabled);
            Assert.False(page.SaveMeasurementButton.Enabled);
            page.Input("usage").Text = new string('x', 201);
            Assert.Equal(201, page.Input("usage").Text.Length);
            Assert.Contains("200", page.Controls.Find("resale.warning.usage", true).Single().Text);
            page.Input("usage").Text = "working";
            page.Input("purchasedAt").Text = "9999";
            Assert.False(page.CopyButton.Enabled);
            Assert.Equal(Strings.Get("gui.resale.purchaseDate"), page.Controls.Find("resale.warning.purchasedAt", true).Single().Text);
            page.Input("purchasedAt").Text = "2020";
            Assert.True(page.CopyButton.Enabled);
        });
    }

    [Fact]
    public void Notes_are_separate_and_rejected_import_keeps_the_old_result()
    {
        Ui.Run(ui =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var directory = Path.Combine(Path.GetTempPath(), "pcm-resale-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var settings = new GuiSettings(Path.Combine(directory, "gui.ini"));
                var context = new GuiContext(services, pump, theme, settings);
                using var page = new ResalePage(context, _ => Task.FromResult((LocalDocument(), false)));
                page.OnActivated();
                Assert.True(ui.Until(() => page.IsReady));
                page.Input("usage").Text = "local\r\nnotes";
                page.SaveState();
                var store = new ResaleNotesStore(settings.ResaleNotesPath);
                Assert.Equal("local notes", store.Read().Usage);
                var open = page.OpenResultAsync(Fixture("usb-desktop-warnings"));
                Assert.True(ui.Until(() => open.IsCompleted));
                open.GetAwaiter().GetResult();
                Assert.True(page.IsImported);
                Assert.False(page.SaveMeasurementButton.Enabled);
                Assert.Empty(page.Input("usage").Text);
                page.Input("usage").Text = "opened notes";
                var before = page.VisibleDraft;
                var badPath = Path.Combine(directory, "bad.json");
                File.WriteAllText(badPath, """{"format":"pcm-condition/99"}""");
                var rejected = page.OpenResultAsync(badPath);
                Assert.True(ui.Until(() => rejected.IsCompleted));
                rejected.GetAwaiter().GetResult();
                Assert.Equal(before, page.VisibleDraft);
                Assert.Equal("opened notes", page.Input("usage").Text);
                Assert.Equal(ResaleStrings.Error(ResaleErrorCode.FutureFormat, Language.En), page.StatusText);
                Assert.Equal("local notes", store.Read().Usage);
                var reload = page.MeasureAsync();
                Assert.True(ui.Until(() => reload.IsCompleted));
                reload.GetAwaiter().GetResult();
                Assert.Equal("local\r\nnotes", page.Input("usage").Text);
                Assert.False(page.IsImported);
                Assert.True(page.SaveMeasurementButton.Enabled);
                var reopen = page.OpenResultAsync(Fixture("usb-desktop-warnings"));
                Assert.True(ui.Until(() => reopen.IsCompleted));
                reopen.GetAwaiter().GetResult();
                Assert.Equal("opened notes", page.Input("usage").Text);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
    }

    /// <summary>A page over the sample PC, with its settings in a folder of its own.</summary>
    private static void WithPage(Action<QueueContext, ResalePage, GuiContext, string> test) => Ui.Run(ui =>
    {
        using var locale = Harness.Locale();
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        using var pump = new SnapshotPump(services);
        using var theme = new ThemeService(ThemeMode.Light);
        var directory = Path.Combine(Path.GetTempPath(), "pcm-resale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var context = new GuiContext(services, pump, theme, new GuiSettings(Path.Combine(directory, "gui.ini")));
            using var page = new ResalePage(context, _ => Task.FromResult((LocalDocument(), false)));
            page.OnActivated();
            Assert.True(ui.Until(() => page.IsReady));
            test(ui, page, context, directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    });

    private static void Finish(QueueContext ui, Task task)
    {
        Assert.True(ui.Until(() => task.IsCompleted));
        task.GetAwaiter().GetResult();
    }

    [Fact]
    public void Two_windows_keep_the_fields_each_of_them_changed()
    {
        var directory = Path.Combine(Path.GetTempPath(), "pcm-resale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "notes.json");
            new ResaleNotesStore(path).Write(new(Usage: "old", Defects: "old"));
            var first = new ResaleNotesStore(path);
            var second = new ResaleNotesStore(path);
            var a = first.Read();
            var b = second.Read();
            first.Save(a with { Usage = "from the first" });
            var shown = second.Save(b with { Defects = "from the second" });
            Assert.Equal(new ListingDocument(Usage: "from the first", Defects: "from the second"), new ResaleNotesStore(path).Read());
            Assert.Equal("from the first", shown.Usage); // the second window shows what the first one wrote
            // The same field: the last save stands, and an unchanged window does not undo it.
            shown = second.Save(shown with { Usage = "changed again" });
            Assert.Equal("changed again", first.Save(a with { Usage = "from the first" }).Usage);
            Assert.Equal("changed again", new ResaleNotesStore(path).Read().Usage);
            Assert.False(first.SetAside || second.SetAside);
            Assert.Equal([path], Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Notes_that_cannot_be_read_are_set_aside_and_never_overwritten()
    {
        var directory = Path.Combine(Path.GetTempPath(), "pcm-resale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "notes.json");
            File.WriteAllText(path, "{ my old text");
            var store = new ResaleNotesStore(path);
            Assert.Throws<ResaleImportException>(() => store.Read());
            store.Save(new(Usage: "new"));
            Assert.True(store.SetAside);
            Assert.Equal("new", new ResaleNotesStore(path).Read().Usage);
            Assert.Equal("{ my old text", File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "*.unread-*"))));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void The_seller_is_compared_with_the_chosen_pc_and_matches_are_folded() => WithPage((ui, page, context, _) =>
    {
        Assert.False(page.IsComparing);
        Assert.False(page.CopyComparisonButton.Enabled);
        var draft = page.VisibleDraft;
        Finish(ui, page.CompareAsync(Fixture("usb-desktop-warnings")));
        Assert.True(page.IsComparing);
        Assert.Empty(page.StatusText);
        // The PC chosen on the left is the one that arrived.
        Assert.Contains("when listed Example Ryzen 5 9999 → after arrival Example Core 7 1000U", page.VisibleComparison);
        Assert.Contains(Strings.Get("report.resale.disclaimer"), page.VisibleComparison);
        // Another PC on the left changes the other half; it is the seller's own file now, so everything matches.
        Finish(ui, page.OpenResultAsync(Fixture("usb-desktop-warnings")));
        Assert.True(page.IsComparing);
        var same = "【" + Strings.Get("report.resale.compare.same") + "】";
        Assert.Contains(Strings.Get("report.resale.compare.noDifference"), page.VisibleComparison);
        Assert.DoesNotContain(same, page.VisibleComparison);
        Assert.Matches(@"\([1-9][0-9]*\)", page.FoldButton.Text);
        string? copied = null;
        context.ClipboardWriter = text => copied = text;
        page.CopyComparisonButton.PerformClick();
        Assert.Equal(page.VisibleComparison, copied);
        page.FoldButton.PerformClick();
        Assert.Contains(same, page.VisibleComparison);
        page.CopyComparisonButton.PerformClick();
        Assert.Equal(page.VisibleComparison, copied);
        page.FoldButton.PerformClick();
        Assert.DoesNotContain(same, page.VisibleComparison);
        Finish(ui, page.MeasureAsync());
        page.CloseComparison();
        Assert.False(page.IsComparing);
        Assert.Empty(page.VisibleComparison);
        Assert.False(page.CopyComparisonButton.Enabled);
        Assert.Equal(draft, page.VisibleDraft);
    });

    [Fact]
    public void A_rejected_seller_file_keeps_the_comparison_that_is_open() => WithPage((ui, page, _, directory) =>
    {
        var bad = Path.Combine(directory, "bad.json");
        File.WriteAllText(bad, """{"format":"pcm-condition/99"}""");
        Finish(ui, page.CompareAsync(bad));
        Assert.False(page.IsComparing);
        Assert.Equal(ResaleStrings.Error(ResaleErrorCode.FutureFormat, Language.En), page.StatusText);
        Finish(ui, page.CompareAsync(Fixture("usb-desktop-warnings")));
        Assert.Empty(page.StatusText);
        var shown = page.VisibleComparison;
        Finish(ui, page.CompareAsync(bad));
        Assert.Equal(shown, page.VisibleComparison);
        Assert.Equal(ResaleStrings.Error(ResaleErrorCode.FutureFormat, Language.En), page.StatusText);
    });

    [Fact]
    public void The_file_of_the_seller_is_never_overwritten() => WithPage((ui, page, _, directory) =>
    {
        var seller = Path.Combine(directory, "seller.json");
        File.Copy(Fixture("usb-desktop-warnings"), seller);
        var before = File.ReadAllBytes(seller);
        Finish(ui, page.CompareAsync(seller));
        page.WriteFile(seller, () => [1]);
        Assert.Equal(before, File.ReadAllBytes(seller));
        Assert.Equal(Strings.Get("gui.resale.noWrite"), page.StatusText);
    });

    [Fact]
    public void Leaving_the_page_stops_the_actions_of_the_comparison() => WithPage((ui, page, _, _) =>
    {
        Finish(ui, page.CompareAsync(Fixture("usb-desktop-warnings")));
        page.OnDeactivated();
        Assert.False(page.CopyComparisonButton.Enabled);
        Assert.False(page.SaveComparisonButton.Enabled);
        Finish(ui, page.CompareAsync(Fixture("windows-laptop")));
        Assert.Contains("Example Ryzen 5 9999", page.VisibleComparison);
    });

    [Fact]
    public void A_listing_is_compared_without_a_file_and_stays_with_its_own_result() => WithPage((ui, page, context, directory) =>
    {
        var draft = page.VisibleDraft;
        Assert.False(page.CopyClaimsButton.Enabled);
        page.OpenClaimsButton.PerformClick();
        Assert.True(page.IsClaiming);
        Assert.False(page.CopyClaimsButton.Enabled);
        page.ClaimInput("cpu").Text = "typed-cpu";
        page.ClaimInput("memory").Text = "8GB";
        Assert.Contains(": typed-cpu", page.VisibleClaims);
        Assert.Contains(": " + Strings.Get("report.resale.claims.different"), page.VisibleClaims);
        page.ClaimInput("memory").Text = "16GB";
        Assert.Contains(": " + Strings.Get("report.resale.claims.same"), page.VisibleClaims);
        Assert.DoesNotContain(": " + Strings.Get("report.resale.claims.different"), page.VisibleClaims);
        string? copied = null;
        context.ClipboardWriter = text => copied = text;
        page.CopyClaimsButton.PerformClick();
        Assert.Equal(page.VisibleClaims, copied);

        // Another PC starts empty; measuring this one again brings its own text back.
        Finish(ui, page.OpenResultAsync(Fixture("usb-desktop-warnings")));
        Assert.Empty(page.ClaimInput("cpu").Text);
        Assert.DoesNotContain("typed-cpu", page.VisibleClaims);
        Assert.Contains("Example Ryzen 5 9999", page.VisibleClaims);
        Finish(ui, page.MeasureAsync());
        Assert.Equal("typed-cpu", page.ClaimInput("cpu").Text);
        Assert.Contains("typed-cpu", page.VisibleClaims);

        // It is in no draft and in no file.
        page.CloseClaims();
        Assert.False(page.IsClaiming);
        Assert.Empty(page.VisibleClaims);
        Assert.Equal(draft, page.VisibleDraft);
        page.Input("usage").Text = "a note";
        page.SaveState();
        var measurement = Path.Combine(directory, "measurement.json");
        page.WriteFile(measurement, () => ConditionImporter.Export(page.Document!));
        Assert.True(new FileInfo(measurement).Length > 0);
        Assert.NotEmpty(Directory.GetFiles(directory, "*", SearchOption.AllDirectories));
        Assert.All(Directory.GetFiles(directory, "*", SearchOption.AllDirectories), f => Assert.DoesNotContain("typed-cpu", File.ReadAllText(f)));
    });

    [Fact]
    public void Only_one_comparison_is_open_at_a_time() => WithPage((ui, page, _, directory) =>
    {
        Finish(ui, page.CompareAsync(Fixture("usb-desktop-warnings")));
        page.OpenClaims();
        Assert.True(page.IsClaiming);
        Assert.False(page.IsComparing);
        // A refused file leaves what is open.
        var bad = Path.Combine(directory, "bad.json");
        File.WriteAllText(bad, "{}");
        Finish(ui, page.CompareAsync(bad));
        Assert.True(page.IsClaiming);
        Finish(ui, page.CompareAsync(Fixture("usb-desktop-warnings")));
        Assert.False(page.IsClaiming);
        Assert.True(page.IsComparing);
        page.OpenClaims();
        page.ClaimInput("cpu").Text = "x";
        page.OnDeactivated();
        Assert.False(page.CopyClaimsButton.Enabled);
    });

    [Fact]
    public void A_file_that_is_still_being_read_does_not_close_the_typed_listing() => WithPage((ui, page, _, _) =>
    {
        // The end of each read waits for the message loop, so the listing is always opened first.
        var compare = page.CompareAsync(Fixture("usb-desktop-warnings"));
        page.OpenClaims();
        Finish(ui, compare);
        Assert.True(page.IsClaiming);
        Assert.False(page.IsComparing);
        Assert.True(page.IsReady);

        // Opening another result is not stopped by it.
        var open = page.OpenResultAsync(Fixture("usb-desktop-warnings"));
        page.OpenClaims();
        Finish(ui, open);
        Assert.True(page.IsClaiming);
        Assert.Contains("Example Ryzen 5 9999", page.VisibleClaims);
    });

    [Fact]
    public void An_invalid_field_does_not_stop_the_others_from_being_saved() => WithPage((_, page, context, _) =>
    {
        page.Input("purchasedAt").Text = "last spring";
        page.Input("usage").Text = "kept";
        page.SaveState();
        Assert.False(page.CopyButton.Enabled);
        var saved = new ResaleNotesStore(context.Settings.ResaleNotesPath).Read();
        Assert.Equal("kept", saved.Usage);
        Assert.Null(saved.PurchasedAt);
        Assert.Equal("last spring", page.Input("purchasedAt").Text);
    });

    [Fact]
    public void A_save_that_failed_is_tried_again() => WithPage((_, page, context, _) =>
    {
        var path = context.Settings.ResaleNotesPath!;
        using (new FileStream(path + ".lock", FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
        {
            page.Input("usage").Text = "typed while locked";
            page.SaveState();
            Assert.Contains(Strings.Get("gui.resale.saveFailed"), SmokeText.Texts(page));
        }

        Assert.False(File.Exists(path));
        Assert.Equal("typed while locked", page.Input("usage").Text);
        page.SaveState();
        Assert.Equal("typed while locked", new ResaleNotesStore(path).Read().Usage);
        Assert.DoesNotContain(Strings.Get("gui.resale.saveFailed"), SmokeText.Texts(page));
    });

    [Fact]
    public void Typing_does_not_write_on_every_key_but_is_saved_without_a_pause() => WithPage((_, page, context, _) =>
    {
        var path = context.Settings.ResaleNotesPath!;
        foreach (var text in new[] { "w", "wo", "wor" }) page.Input("usage").Text = text;
        Assert.False(File.Exists(path));
        Assert.Contains("wor", page.VisibleDraft);
        // A key at every turn: a wait that began again at each of them would never end.
        var keys = 0;
        Assert.True(Ui.PumpUntil(() =>
        {
            page.Input("usage").Text = "key " + ++keys;
            return File.Exists(path);
        }));
        Assert.StartsWith("key ", new ResaleNotesStore(path).Read().Usage);
    });

    [Theory]
    [InlineData("another field")]
    [InlineData("another page")]
    [InlineData("the window closes")]
    [InlineData("the page is dropped")]
    public void Leaving_saves_what_was_typed_at_once(string way) => WithPage((_, page, context, _) =>
    {
        page.Input("usage").Select();
        page.Input("usage").Text = "just typed";
        Assert.False(File.Exists(context.Settings.ResaleNotesPath));
        switch (way)
        {
            case "another field": page.Input("defects").Select(); break;
            case "another page": page.OnDeactivated(); break;
            case "the window closes": page.SaveState(); break;
            default: page.Dispose(); break;
        }
        Assert.Equal("just typed", new ResaleNotesStore(context.Settings.ResaleNotesPath).Read().Usage);
    });

    [Fact]
    public void Notes_typed_before_another_result_is_opened_are_saved_with_their_own_result() => WithPage((ui, page, context, _) =>
    {
        page.Input("usage").Text = "local";
        Finish(ui, page.OpenResultAsync(Fixture("usb-desktop-warnings")));
        page.Input("usage").Text = "opened";
        page.SaveState();
        Assert.Equal("local", new ResaleNotesStore(context.Settings.ResaleNotesPath).Read().Usage);
        Assert.Equal("opened", page.Input("usage").Text);
    });

    [Fact]
    public void A_line_of_not_written_yet_goes_to_its_field_in_every_language() => WithPage((_, page, _, _) =>
    {
        page.Size = new Size(1200, 1600); // every line in view: a click is always inside the list
        foreach (var language in Strings.ProvidedLanguages)
        {
            using var locale = Harness.Locale(language);
            page.ApplyLanguage();
            var list = page.UnfilledList;
            var reached = new List<string>();
            var start = 0;
            foreach (var line in list.Text.Split(Environment.NewLine))
            {
                // Once with the key, once with the mouse, from another field each time.
                list.Select(start, 0);
                SendMessage(list.Handle, 0x100, 0x0D, 0); // WM_KEYDOWN, VK_RETURN
                var byKey = page.ActiveControl!;
                list.Select();
                RaiseClick(list, list.GetPositionFromCharIndex(start));
                Assert.True(byKey == page.ActiveControl, $"{language} '{line}' {byKey.Name} / {page.ActiveControl?.Name} at {list.GetPositionFromCharIndex(start)} in {list.ClientSize}");
                reached.Add(byKey.Name);
                start += line.Length + Environment.NewLine.Length;
            }
            Assert.Equal(ResaleNotesStore.Fields.Select(f => "resale." + f.Name), reached);
        }
    });

    [Fact]
    public void The_field_that_was_asked_for_is_scrolled_into_view() => WithPage((_, page, _, _) =>
    {
        page.Size = new Size(900, 550);
        var list = page.UnfilledList;
        // The last one and then the first one: down and up again.
        foreach (var (start, name) in new[] { (list.Text.LastIndexOf('\n') + 1, "wipeMethod"), (0, "purchasedAt") })
        {
            list.Select(start, 0);
            SendMessage(list.Handle, 0x100, 0x0D, 0); // WM_KEYDOWN, VK_RETURN
            var input = page.Input(name);
            Assert.Same(input, page.ActiveControl);
            var shown = page.RectangleToClient(input.RectangleToScreen(input.ClientRectangle));
            Assert.True(page.ClientRectangle.Contains(shown), name + " " + shown);
        }
    });

    [Fact]
    public void Only_a_click_on_a_line_leaves_the_list() => WithPage((_, page, _, _) =>
    {
        page.Size = new Size(1200, 1600);
        var list = page.UnfilledList;
        foreach (var (name, _, _) in ResaleNotesStore.Fields.Skip(1))
        {
            if (page.Input(name) is ComboBox combo) combo.SelectedIndex = 1;
            else page.Input(name).Text = name == "warrantyUntil" ? "2027-01" : "x";
        }
        Assert.Single(list.Lines);
        list.Select();
        Assert.True(list.ClientSize.Height > list.Font.Height * 6, list.ClientSize.ToString());
        RaiseClick(list, new Point(4, list.Font.Height * 4)); // the empty space under the last line
        Assert.Same(list, page.ActiveControl);
        list.SelectAll(); // a drag, to copy the text
        RaiseClick(list, new Point(4, 4));
        Assert.Same(list, page.ActiveControl);
        page.Input("purchasedAt").Text = "2020";
        list.Select(0, 0);
        RaiseClick(list, new Point(4, 4)); // "none"
        Assert.Same(list, page.ActiveControl);
    });

    // A click needs a window on the screen to reach the control; the handler is what is tested.
    private static void RaiseClick(Control control, Point at) =>
        typeof(Control).GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, [new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0)]);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    [Fact]
    public void Notes_of_an_opened_result_follow_its_content_not_its_name() => WithPage((ui, page, _, directory) =>
    {
        var copy = Path.Combine(directory, "result.json");
        File.Copy(Fixture("usb-desktop-warnings"), copy);
        Finish(ui, page.OpenResultAsync(Fixture("usb-desktop-warnings")));
        page.Input("usage").Text = "about the desktop";
        Finish(ui, page.OpenResultAsync(copy));
        Assert.Equal("about the desktop", page.Input("usage").Text);
        File.Copy(Fixture("windows-laptop"), copy, overwrite: true);
        Finish(ui, page.OpenResultAsync(copy));
        Assert.Empty(page.Input("usage").Text);
    });

    [Fact]
    public void Clearing_notes_clears_only_the_result_the_question_was_about() => WithPage((ui, page, context, _) =>
    {
        page.Input("usage").Text = "local";
        Finish(ui, page.OpenResultAsync(Fixture("usb-desktop-warnings")));
        page.Input("usage").Text = "opened";
        Finish(ui, page.MeasureAsync());
        page.ConfirmClear = () =>
        {
            Finish(ui, page.OpenResultAsync(Fixture("usb-desktop-warnings")));
            return true;
        };
        page.ClearNotes();
        Assert.Equal("opened", page.Input("usage").Text);
        page.SaveState();
        Assert.Equal("local", new ResaleNotesStore(context.Settings.ResaleNotesPath).Read().Usage);
        page.ConfirmClear = () => false;
        page.ClearNotes();
        Assert.Equal("opened", page.Input("usage").Text);
        page.ConfirmClear = () => true;
        page.ClearNotes();
        Assert.Empty(page.Input("usage").Text);
        Assert.Equal("local", new ResaleNotesStore(context.Settings.ResaleNotesPath).Read().Usage);
    });

    [Fact]
    public void Measuring_again_drops_the_values_kept_from_earlier_pages() => WithPage((ui, page, context, _) =>
    {
        var invalidated = 0;
        context.HardwareInvalidated += () => invalidated++;
        Finish(ui, page.MeasureAsync());
        Assert.Equal(1, invalidated);
    });

    [Theory]
    [InlineData(@"E:\resale.txt", @"E:\PCMieru\r.json", true)]
    [InlineData(@"F:\resale.txt", @"E:\PCMieru\r.json", false)]
    [InlineData(@"G:\resale.txt", @"E:\PCMieru\r.json", true)]
    [InlineData(@"C:\Docs\resale.txt", @"C:\Docs\r.json", false)]
    [InlineData(@"C:\Docs\R.json", @"C:\Docs\r.json", true)]
    [InlineData(@"\\nas\pc\resale.txt", @"E:\PCMieru\r.json", false)]
    [InlineData(@"\\nas\pc\resale.txt", @"\\nas\pc\r.json", false)]
    public void Only_the_opened_file_and_its_usb_stick_are_refused(string target, string opened, bool refused) =>
        Assert.Equal(refused, ResalePage.OnOpenedMedia(target, opened, path => path[0] switch
        {
            'C' => new("c", [0], External: false),
            'E' => new("e", [1], External: true),
            'F' => new("f", [2], External: true),
            'G' => new("g", [1], External: true), // the second partition of the stick E:
            _ => null,
        }));

    [Fact]
    public void Notes_that_could_not_be_read_are_set_aside_before_the_first_save()
    {
        var directory = Path.Combine(Path.GetTempPath(), "pcm-resale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "resale-listing.json");
            File.WriteAllText(path, "written by a newer version");
            var store = new ResaleNotesStore(path);
            Assert.Throws<ResaleImportException>(() => store.Read());
            store.Write(new(Usage: "new"));
            store.Write(new(Usage: "newer"));
            Assert.Equal("newer", store.Read().Usage);
            var aside = Assert.Single(Directory.GetFiles(directory, "*.unread-*"));
            Assert.Equal("written by a newer version", File.ReadAllText(aside));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Leaving_cancels_the_worker_and_late_results_do_not_enable_actions()
    {
        Ui.Run(ui =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var context = new GuiContext(services, pump, theme, new GuiSettings());
            var started = new TaskCompletionSource<CancellationToken>();
            var held = new TaskCompletionSource<(ConditionDocument, bool)>();
            var uiThread = Environment.CurrentManagedThreadId;
            using var page = new ResalePage(context, token =>
            {
                Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
                started.SetResult(token);
                return held.Task;
            });
            page.OnActivated();
            Assert.True(ui.Until(() => started.Task.IsCompleted));
            page.OnDeactivated();
            Assert.True(started.Task.Result.IsCancellationRequested);
            held.SetResult((LocalDocument(), false));
            Assert.True(ui.Until(() => !page.HasPendingWork));
            Assert.Empty(page.VisibleDraft);
            Assert.False(page.CopyButton.Enabled);
        });
    }
}
