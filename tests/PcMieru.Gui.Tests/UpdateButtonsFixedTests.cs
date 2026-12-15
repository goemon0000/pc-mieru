using PcMieru.Update.Feed;
using PcMieru.Update.Transaction;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The three buttons of the "Updates" section (0.8.3): 今すぐ確認, 更新, 更新内容をブラウザーで開く are in this order, all three always on the page, and none of them changes its place or its width with the state;
/// 更新 is grey until there is something to install and says why under it (never an empty line while it is grey). The state to sentence table is walked as a pure function
/// (<see cref="UpdateText.ApplyReason"/>) and the layout is measured on the page shown in a window, in both languages, through every state the page has.
/// </summary>
public sealed class UpdateButtonsFixedTests
{
    private const long Megabyte = 1048576;

    private static readonly DateTimeOffset Now = new(2026, 11, 22, 9, 0, 0, TimeSpan.Zero);

    private static UpdateStatus Checked => UpdateStatus.Empty with { LastCheckUtc = Now.AddHours(-1) };

    // ---- the sentence for each state: a pure function ----

    public static TheoryData<string, string> Reasons() => new()
    {
        { "enabled", string.Empty },
        { "ask", "gui.update.reason.choosemode" },
        { "off", "gui.update.reason.choosemode" },
        { "notsaved", "gui.update.reason.notsaved" },
        { "applying", "gui.update.reason.apply.applying" },
        { "downloading", "gui.update.reason.apply.downloading" },
        { "verifying", "gui.update.reason.apply.verifying" },
        { "checkphase", "gui.update.reason.checking" },
        { "checkflag", "gui.update.reason.checking" },
        { "neverchecked", "gui.update.reason.apply.notchecked" },
        { "checkednone", "gui.update.reason.apply.none" },
        { "checkednonefresh", "gui.update.reason.apply.none" },
        { "checkfailed", "gui.update.reason.apply.notchecked" },
        { "refused", "gui.update.reason.apply.refused" },
        { "backoff", "gui.update.reason.backoff" },
        { "readonly", "gui.update.now.readonly" },
        { "unavailable", "gui.update.reason.apply.unavailable" },
    };

    private static string ReasonFor(string state)
    {
        var fresh = UpdateStatus.Empty;
        var none = UpdateCheck.NoCandidate(fetched: true);
        var failed = UpdateCheck.Refuse(UpdateRefusal.NetworkFailure, "x", fetched: true);
        var idle = new UpdateView();
        return state switch
        {
            "enabled" => UpdateText.ApplyReason(true, UpdateMode.Notify, true, false, null, Checked, idle with { ButtonAvailable = true }, true, false, false),
            "ask" => UpdateText.ApplyReason(false, UpdateMode.Ask, false, false, null, fresh, idle, false, false, false),
            "off" => UpdateText.ApplyReason(false, UpdateMode.Off, false, false, null, Checked, idle, true, false, false),
            "notsaved" => UpdateText.ApplyReason(false, UpdateMode.Notify, false, false, null, fresh, idle, false, false, false),
            "applying" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, false, null, Checked, idle with { Phase = UpdatePhase.Applying }, true, false, false),
            "downloading" => UpdateText.ApplyReason(false, UpdateMode.Automatic, true, true, null, Checked, idle with { Phase = UpdatePhase.Downloading }, true, false, false),
            "verifying" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, true, null, Checked, idle with { Phase = UpdatePhase.Verifying }, true, false, false),
            "checkphase" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, true, null, Checked, idle with { Phase = UpdatePhase.Checking }, false, false, false),
            "checkflag" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, true, null, Checked, idle, false, false, false),
            "neverchecked" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, false, null, fresh, idle, false, false, false),
            "checkednone" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, false, none, fresh, idle, false, false, false),
            "checkednonefresh" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, false, null, Checked, idle, false, false, false),
            "checkfailed" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, false, failed, fresh with { LastRefusal = UpdateRefusal.NetworkFailure }, idle, false, false, false),
            "backoff" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, false, UpdateCheck.Wait(Now.AddHours(5), fetched: true), Checked, idle, false, false, false, Now),
            "refused" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, false, null, fresh, idle, false, false, versionRefused: true),
            "readonly" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, false, null, Checked, idle, true, true, false),
            "unavailable" => UpdateText.ApplyReason(false, UpdateMode.Notify, true, false, null, Checked, idle, true, false, false),
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        };
    }

    [Theory]
    [MemberData(nameof(Reasons))]
    public void Every_state_of_the_update_button_has_its_sentence_in_both_languages(string state, string key)
    {
        foreach (var language in new[] { Language.Ja, Language.En })
        {
            using var locale = Harness.Locale(language);
            var said = ReasonFor(state);
            if (key.Length == 0)
            {
                Assert.Equal(string.Empty, said);
            }
            else
            {
                Assert.Equal(key == "gui.update.reason.backoff" ? Strings.Format(key, Fmt.Dict(("time", UpdateText.When(Now.AddHours(5), Now)))) : Strings.Get(key), said);
                Assert.NotEqual(string.Empty, said);
                Assert.DoesNotContain("gui.update", said, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_sentences_of_the_two_languages_differ_and_the_new_keys_all_say_something()
    {
        var keys = Reasons().Select(row => (string)row[1]).Where(static key => key.Length > 0).Distinct().ToArray();
        Assert.Equal(12, keys.Length);
        foreach (var key in keys)
        {
            Assert.NotEqual(string.Empty, Strings.Get(key, Language.Ja));
            Assert.NotEqual(Strings.Get(key, Language.Ja), Strings.Get(key, Language.En));
        }
    }

    [Fact]
    public void A_grey_button_always_says_why_whatever_the_state_is()
    {
        using var locale = Harness.Locale();
        var statuses = new[] { UpdateStatus.Empty, Checked, Checked with { LastRefusal = UpdateRefusal.NetworkFailure }, Checked with { Staged = new StagedUpdate { Folder = "s", Version = "0.5.0", BuildId = "b", Tag = "v0.5.0", ManifestSha256 = new string('b', 64) } } };
        var lasts = new UpdateCheck?[] { null, UpdateCheck.NoCandidate(fetched: true), UpdateCheck.NoCandidate(fetched: false), UpdateCheck.Refuse(UpdateRefusal.AssetMissing, "x", fetched: true), UpdateCheck.Wait(Now.AddHours(1), fetched: true) };
        var count = 0;
        foreach (var mode in Enum.GetValues<UpdateMode>())
        {
            foreach (var allowed in new[] { true, false })
            {
                foreach (var checking in new[] { true, false })
                {
                    foreach (var phase in Enum.GetValues<UpdatePhase>())
                    {
                        foreach (var status in statuses)
                        {
                            foreach (var last in lasts)
                            {
                                foreach (var hasOffer in new[] { true, false })
                                {
                                    foreach (var cannotSwap in new[] { true, false })
                                    {
                                        foreach (var refused in new[] { true, false })
                                        {
                                            count++;
                                            var grey = UpdateText.ApplyReason(false, mode, allowed, checking, last, status, new UpdateView(Phase: phase), hasOffer, cannotSwap, refused);
                                            Assert.NotEqual(string.Empty, grey);
                                            Assert.Equal(string.Empty, UpdateText.ApplyReason(true, mode, allowed, checking, last, status, new UpdateView(Phase: phase), hasOffer, cannotSwap, refused));
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        Assert.True(count > 1000);
    }

    // ---- the layout: the page in a window, through every state, in both languages ----

    private sealed class QuietForm : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    /// <summary>Where a button is (in the grid of the page, whatever the scroll), its state and the line under it.</summary>
    private sealed record Seen(string State, Rectangle Check, Rectangle Apply, Rectangle Notes, bool CheckVisible, bool ApplyVisible, bool NotesVisible, bool ApplyEnabled, string Reason, string Tip);

    private static Rectangle InGrid(Control grid, Control button) => UpdateButtonRules.In(grid, button);

    private static Seen Look(UpdateUiTests.PageRig rig, Form form, string state)
    {
        rig.Page.PerformLayout();
        form.PerformLayout();
        Ui.Settle(() => rig.Page.UpdateApplyButton.Bounds + "|" + rig.Page.UpdateCheckNowButton.Bounds + "|" + rig.Page.UpdateNotesButton.Bounds + "|" + rig.Page.UpdateApplyReasonText);
        var grid = rig.Page.Controls.Find("settingsGrid", true).Single();
        var page = rig.Page;
        var tip = typeof(SettingsPage).GetField("_tips", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(page) as ToolTip;
        return new Seen(
            state,
            InGrid(grid, page.UpdateCheckNowButton),
            InGrid(grid, page.UpdateApplyButton),
            InGrid(grid, page.UpdateNotesButton),
            page.UpdateCheckNowButton.Visible,
            page.UpdateApplyButton.Visible,
            page.UpdateNotesButton.Visible,
            page.UpdateApplyButton.Enabled,
            page.UpdateApplyReasonText,
            tip?.GetToolTip(page.UpdateApplyButton) ?? string.Empty);
    }

    private static UpdateUiTests.PageRig Hosted(Language language, out Form form, string mode = "notify", IUpdateService? service = null)
    {
        var rig = new UpdateUiTests.PageRig(mode, language: language, service: service);
        var host = new QuietForm { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000), ClientSize = new Size(1100, 1000) };
        form = host;
        rig.Page.Dock = DockStyle.Fill;
        host.Controls.Add(rig.Page);
        host.Show();
        Assert.True(Ui.PumpUntil(() => host.IsHandleCreated && host.Visible));
        rig.Page.OnActivated();
        return rig;
    }

    [Theory]
    [InlineData(Language.Ja, 1100)]
    [InlineData(Language.En, 1100)]
    [InlineData(Language.Ja, 640)]
    [InlineData(Language.En, 640)]
    public void The_smoke_rules_hold_for_the_page_as_built_in_a_wide_and_a_narrow_window_and_a_swap_of_the_buttons_is_caught(Language language, int width)
    {
        Ui.Run(_ =>
        {
            using var rig = Hosted(language, out var form);
            using (form)
            {
                form.ClientSize = new Size(width, 1000);
                form.PerformLayout();
                rig.Page.PerformLayout();
                Ui.Settle(() => UpdateButtonRules.Look(rig.Page).ToString());
                Assert.Empty(UpdateButtonRules.StructureProblems(rig.Page, "ask"));
                Assert.Empty(UpdateButtonRules.Problems(UpdateButtonRules.Look(rig.Page)));

                // 更新 and 今すぐ確認 swapped in the row: the structure check names it, without measuring anything.
                var row = rig.Page.UpdateButtonRow!;
                row.Controls.SetChildIndex(row.Controls[1], 0);
                row.PerformLayout();
                Assert.NotEmpty(UpdateButtonRules.StructureProblems(rig.Page, "ask"));
                Assert.NotEmpty(UpdateButtonRules.Problems(UpdateButtonRules.Look(rig.Page)));
            }
        });
    }

    /// <summary>The order Tab visits the controls in: a container's children by TabIndex, depth first.</summary>
    private static IEnumerable<Control> TabOrder(Control root) =>
        root.Controls.Cast<Control>().OrderBy(static c => c.TabIndex).SelectMany(c => new[] { c }.Concat(TabOrder(c)));

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void The_three_buttons_keep_their_place_and_width_through_every_state_and_grey_ones_say_why(Language language)
    {
        var seen = new List<Seen>();
        var failures = new List<string>();
        void Expect(Seen look, bool enabled, string? key)
        {
            var reason = key is null ? string.Empty : Strings.Get(key);
            if (look.ApplyEnabled != enabled)
            {
                failures.Add($"{look.State}: enabled {look.ApplyEnabled}, wanted {enabled}");
            }

            if (look.Reason != reason)
            {
                failures.Add($"{look.State}: reason '{look.Reason}', wanted '{reason}'");
            }

            if (enabled == (look.Reason.Length > 0))
            {
                failures.Add($"{look.State}: the reason line is '{look.Reason}' while the button is {(enabled ? "on" : "grey")}");
            }

            if (!enabled && !look.Tip.Contains(reason, StringComparison.Ordinal))
            {
                failures.Add($"{look.State}: the tooltip '{look.Tip}' does not say '{reason}'");
            }

            if (enabled && look.Tip.Contains(Environment.NewLine, StringComparison.Ordinal))
            {
                failures.Add($"{look.State}: the tooltip '{look.Tip}' has a reason while the button is on");
            }

            seen.Add(look);
        }

        // --- the checking state needs its own gated service ---
        var gated = new GatedUpdateService();
        using (var gatedRig = Hosted(language, out var gatedForm, service: gated))
        {
            using (gatedForm)
            {
                gatedRig.Controller.Start();
                gatedRig.Page.UpdateCheckNowButton.PerformClick();
                UpdateUiTests.WaitUntil(() => gated.Calls == 1);
                Expect(Look(gatedRig, gatedForm, "checking"), enabled: false, "gui.update.reason.checking");
                gated.Release(UpdateCheck.NoCandidate(fetched: true));
                UpdateUiTests.Finish(gatedRig.Controller.Pending);
            }
        }

        using var rig = Hosted(language, out var form);
        using (form)
        {
            var fake = rig.Fake;
            var controller = rig.Controller;
            var page = rig.Page;
            controller.Start();
            var candidate = fake.Candidate(1);

            void PressCheck(UpdateCheck answer)
            {
                fake.Answer = (_, _) => answer;
                page.UpdateCheckNowButton.PerformClick();
                UpdateUiTests.Finish(controller.Pending);
            }

            Expect(Look(rig, form, "never checked"), enabled: false, "gui.update.reason.apply.notchecked");

            PressCheck(UpdateCheck.NoCandidate(fetched: true));
            Expect(Look(rig, form, "checked, nothing new"), enabled: false, "gui.update.reason.apply.none");

            PressCheck(UpdateCheck.Refuse(UpdateRefusal.NetworkFailure, "x", fetched: true));
            Expect(Look(rig, form, "check failed"), enabled: false, "gui.update.reason.apply.notchecked");

            PressCheck(UpdateCheck.Refuse(UpdateRefusal.AssetMissing, "SHA256.txt", fetched: true, candidate.Version));
            Expect(Look(rig, form, "release refused"), enabled: false, "gui.update.reason.apply.refused");

            PressCheck(candidate);
            Expect(Look(rig, form, "version found"), enabled: true, null);

            // A download held at 4 of 10 MB.
            var held = new TaskCompletionSource<UpdateStageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.StageRun = (progress, _, ct) =>
            {
                progress!.Report(new StageProgress(StagePhase.Downloading, 4 * Megabyte, 10 * Megabyte));
                ct.Register(() => held.TrySetResult(UpdateStageResult.Cancelled("cancelled by the test")));
                return held.Task;
            };
            page.UpdateApplyButton.PerformClick();
            UpdateUiTests.WaitUntil(() => controller.Progress.Bytes == 4 * Megabyte);
            Expect(Look(rig, form, "downloading"), enabled: false, "gui.update.reason.apply.downloading");
            // 今すぐ確認 says what really runs, with the same words (it is a download, not a check).
            Assert.Equal(Strings.Get("gui.update.reason.apply.downloading"), page.UpdateCheckNowReasonText);
            Assert.True(page.UpdateProgressBar.Visible);
            page.UpdateCancelButton.PerformClick();
            UpdateUiTests.Finish(controller.Pending);
            Expect(Look(rig, form, "cancelled"), enabled: true, null);

            // The check of the download.
            held = new TaskCompletionSource<UpdateStageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.StageRun = (progress, _, ct) =>
            {
                progress!.Report(new StageProgress(StagePhase.Downloading, 10 * Megabyte, 10 * Megabyte));
                progress.Report(new StageProgress(StagePhase.Verifying, 10 * Megabyte, 10 * Megabyte));
                ct.Register(() => held.TrySetResult(UpdateStageResult.Cancelled("cancelled by the test")));
                return held.Task;
            };
            page.UpdateApplyButton.PerformClick();
            UpdateUiTests.WaitUntil(() => controller.Phase == UpdatePhase.Verifying);
            Expect(Look(rig, form, "verifying"), enabled: false, "gui.update.reason.apply.verifying");
            Assert.Equal(Strings.Get("gui.update.reason.apply.verifying"), page.UpdateCheckNowReasonText);
            page.UpdateCancelButton.PerformClick();
            UpdateUiTests.Finish(controller.Pending);

            // A stage that failed leaves the version on offer.
            fake.StageRun = (_, _, _) => Task.FromResult(UpdateStageResult.Refuse(UpdateRefusal.StageFailed, "disk"));
            page.UpdateApplyButton.PerformClick();
            UpdateUiTests.Finish(controller.Pending);
            Expect(Look(rig, form, "stage failed"), enabled: true, null);

            // A folder that cannot take a swap.
            fake.Placement = new Placement(PlacementKind.ReadOnly, "sample");
            UpdateUiTests.Finish(controller.RefreshPlacement());
            Expect(Look(rig, form, "read-only"), enabled: false, "gui.update.now.readonly");
            fake.Placement = new Placement(PlacementKind.CanSwap, "sample");
            UpdateUiTests.Finish(controller.RefreshPlacement());
            Expect(Look(rig, form, "writable again"), enabled: true, null);

            // The modes that check nothing (the version found earlier stays in the state file).
            Assert.True(controller.ChooseMode(UpdateMode.Off));
            Expect(Look(rig, form, "off"), enabled: false, "gui.update.reason.choosemode");
            Assert.True(controller.ChooseMode(UpdateMode.Ask));
            Expect(Look(rig, form, "ask (choose later)"), enabled: false, "gui.update.reason.choosemode");
            Assert.True(controller.ChooseMode(UpdateMode.Automatic));
            Expect(Look(rig, form, "automatic"), enabled: true, null);
            Assert.True(controller.ChooseMode(UpdateMode.Notify));

            // The hand-off took over.
            controller.BeginApplying();
            Expect(Look(rig, form, "applying"), enabled: false, "gui.update.reason.apply.applying");
        }

        Assert.Empty(failures);
        Assert.True(seen.Count >= 15, "the walk looked at " + seen.Count + " states");

        var first = seen[0];
        foreach (var look in seen)
        {
            Assert.True(look.CheckVisible && look.ApplyVisible && look.NotesVisible, look.State + ": a button is not visible");
            Assert.Equal(first.Check.Left, look.Check.Left);
            Assert.Equal(first.Check.Width, look.Check.Width);
            Assert.Equal(first.Apply.Left, look.Apply.Left);
            Assert.Equal(first.Apply.Width, look.Apply.Width);
            Assert.Equal(first.Notes.Left, look.Notes.Left);
            Assert.Equal(first.Notes.Width, look.Notes.Width);

            // Left to right, none over another, all on one line.
            Assert.False(look.Check.IntersectsWith(look.Apply), look.State + ": 今すぐ確認 and 更新 overlap");
            Assert.False(look.Apply.IntersectsWith(look.Notes), look.State + ": 更新 and 更新内容 overlap");
            Assert.False(look.Check.IntersectsWith(look.Notes), look.State + ": 今すぐ確認 and 更新内容 overlap");
            Assert.True(look.Check.Right <= look.Apply.Left && look.Apply.Right <= look.Notes.Left, look.State + ": the order is not 今すぐ確認, 更新, 更新内容");
            Assert.Equal(look.Check.Top, look.Apply.Top);
            Assert.Equal(look.Apply.Top, look.Notes.Top);
        }
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void Tab_goes_from_Check_now_to_Update_to_the_notes(Language language)
    {
        using var rig = Hosted(language, out var form);
        using (form)
        {
            var order = TabOrder(rig.Page).ToList();
            var check = order.IndexOf(rig.Page.UpdateCheckNowButton);
            var apply = order.IndexOf(rig.Page.UpdateApplyButton);
            var notes = order.IndexOf(rig.Page.UpdateNotesButton);
            Assert.True(check >= 0 && check < apply && apply < notes, $"check {check}, apply {apply}, notes {notes}");
            Assert.True(rig.Page.UpdateApplyButton.TabStop && rig.Page.UpdateCheckNowButton.TabStop && rig.Page.UpdateNotesButton.TabStop);
        }
    }

    [Fact]
    public void The_check_now_button_keeps_the_designs_rules_in_the_modes_that_check_nothing()
    {
        // Not changed by this step: in Ask and Off, and during a wait GitHub asked for, 今すぐ確認 is off with its own line.
        using var rig = new UpdateUiTests.PageRig("notify");
        rig.Controller.Start();
        Assert.True(rig.Page.UpdateCheckNowButton.Enabled);
        Assert.True(rig.Controller.ChooseMode(UpdateMode.Ask));
        Assert.False(rig.Page.UpdateCheckNowButton.Enabled);
        Assert.Equal(Strings.Get("gui.update.reason.choosemode"), rig.Page.UpdateCheckNowReasonText);
        Assert.True(rig.Page.UpdateApplyButton.Visible);
        Assert.False(rig.Page.UpdateApplyButton.Enabled);
        Assert.Equal(Strings.Get("gui.update.reason.choosemode"), rig.Page.UpdateApplyReasonText);
    }
}
