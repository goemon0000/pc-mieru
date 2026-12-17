using PcMieru.Update.Feed;

namespace PcMieru.Gui.Tests;

/// <summary>
/// WP5 5h, the settings row 「前回の準備」: how the last stage got its files. It is there for a delta stage (and the size it downloaded) and for a full stage that was made although the delta path was on (and why the
/// delta was not used); with nothing to say it is not there. The detail the code keeps of an internal problem is for the log and never reaches the page.
/// </summary>
public sealed class UpdateStageDiagnosticsTests
{
    private const long Mb = 1048576;

    /// <summary>The sentence for each reason, as written out (ja, en): a swap of two reasons in the code fails here, not only a missing key.</summary>
    private static readonly Dictionary<string, (string Ja, string En)> Reasons = new()
    {
        ["None"] = ("この版では使える差分が見つからなかった", "no usable changes-only update was found for this version"),
        ["NotApplicable"] = ("入っているファイルが前の版と違う", "the installed files differ from the previous version"),
        ["Broken"] = ("差分のファイルが壊れていた", "the changes-only update was damaged"),
        ["Transient"] = ("差分の準備中にファイルや回線が使えなかった", "a file or the connection could not be used while preparing the changes-only update"),
        ["Internal"] = ("差分の準備で内部の問題が起きた（記録しました）", "an internal problem occurred while preparing the changes-only update (it was logged)"),
        ["NoSpace"] = ("差分の準備に必要な空きが足りなかった", "there was not enough free space to prepare the changes-only update"),
    };

    private static string Words(Language language, string ja, string en) => language == Language.Ja ? ja : en;

    private static UpdateStatus Full(string? skip) => UpdateStatus.Empty with { LastStageSource = "full", LastDeltaSkip = skip };

    private static UpdateStatus Delta(long? bytes) => UpdateStatus.Empty with { LastStageSource = "delta", LastStageDeltaBytes = bytes };

    private static void Show(UpdateUiTests.PageRig rig, UpdateStatus status)
    {
        rig.Fake.SetStatus(status);
        rig.Page.OnActivated();

        // the label and the value go and come together: never a label with nothing beside it, never a value with no label
        var (label, value) = rig.Page.UpdatePreparedParts;
        Assert.Equal(label, value);
    }

    [Fact]
    public void The_test_table_has_exactly_the_reasons_the_stage_can_name()
    {
        Assert.Equal(StageDiagnostics.SkipReasons.Order(StringComparer.Ordinal), Reasons.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void A_full_stage_made_with_the_delta_on_says_why_the_delta_was_not_used_for_every_reason(Language language)
    {
        using var rig = new UpdateUiTests.PageRig("notify", language: language);
        foreach (var reason in StageDiagnostics.SkipReasons)
        {
            Show(rig, Full(reason));

            var (ja, en) = Reasons[reason];
            var expected = Words(language, "全体。差分を使わなかった理由: " + ja, "full package. The changes-only update was not used: " + en);
            Assert.True(rig.Page.UpdatePreparedShown, reason);
            Assert.Equal(expected, rig.Page.UpdatePreparedText);
            Assert.Equal(Words(language, "前回の準備", "Last prepared update"), rig.Page.UpdatePreparedLabelText);
            Assert.DoesNotContain("{", rig.Page.UpdatePreparedText, StringComparison.Ordinal);
            Assert.False(SmokeText.IsPlaceholder(rig.Page.UpdatePreparedText), reason);
        }
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void A_delta_stage_says_so_with_the_size_it_downloaded(Language language)
    {
        using var rig = new UpdateUiTests.PageRig("notify", language: language);

        Show(rig, Delta((long)(5.5 * Mb)));

        Assert.True(rig.Page.UpdatePreparedShown);
        Assert.Equal(Words(language, "差分（5.5 MB）", "changes-only update (5.5 MB)"), rig.Page.UpdatePreparedText);
    }

    [Fact]
    public void A_delta_smaller_than_a_tenth_of_a_megabyte_is_said_to_be_so()
    {
        using var _ = Harness.Locale(Language.En);

        Assert.Equal("changes-only update (<0.1 MB)", UpdateText.LastStageText(Delta(50_000)));
        Assert.Equal("changes-only update (0.1 MB)", UpdateText.LastStageText(Delta(104_858)));
    }

    public static TheoryData<string, UpdateStatus> NothingToSay() => new()
    {
        { "an empty state: nothing was ever staged", UpdateStatus.Empty },
        { "a full stage with the delta off: no reason was written", Full(null) },
        { "a delta stage whose size is not known", Delta(null) },
        { "a delta stage whose size is not a size", Delta(0) },
        { "a reason that is not one of ours", Full("Bogus") },
        { "a reason the stage never writes (a cancel)", Full("Cancelled") },
        { "a reason in other letters", Full("broken") },
        { "a source that is not one of ours", UpdateStatus.Empty with { LastStageSource = "zip", LastDeltaSkip = "Broken", LastStageDeltaBytes = 5 * Mb } },
        { "a reason without a source", UpdateStatus.Empty with { LastDeltaSkip = "Broken" } },
        { "a size without a source", UpdateStatus.Empty with { LastStageDeltaBytes = 5 * Mb } },
    };

    [Theory]
    [MemberData(nameof(NothingToSay))]
    public void With_nothing_to_say_there_is_no_row(string why, UpdateStatus status)
    {
        using var rig = new UpdateUiTests.PageRig("notify");

        Show(rig, status);

        Assert.False(rig.Page.UpdatePreparedShown, why);
        Assert.Equal(string.Empty, rig.Page.UpdatePreparedText);
    }

    [Fact]
    public void The_row_goes_when_the_state_no_longer_has_it_and_comes_back_in_the_other_language_in_that_language()
    {
        using var rig = new UpdateUiTests.PageRig("notify", language: Language.En);
        Show(rig, Full("Broken"));
        Assert.StartsWith("full package.", rig.Page.UpdatePreparedText, StringComparison.Ordinal);

        Show(rig, UpdateStatus.Empty);
        Assert.False(rig.Page.UpdatePreparedShown);

        using var ja = new UpdateUiTests.PageRig("notify", language: Language.Ja);
        Show(ja, Full("Broken"));
        Assert.StartsWith("全体。", ja.Page.UpdatePreparedText, StringComparison.Ordinal);
    }

    [Fact]
    public void The_row_follows_the_record_alone_and_not_the_delta_switch()
    {
        // By design: the page is never told whether the delta switch is on. A record left by a stage made with it on is shown as it stands (even if the switch is off now) until a stage that succeeds
        // with the switch off clears it (UpdateService.StageAsync); a state that never had the switch on has no record and so no row.
        using var rig = new UpdateUiTests.PageRig("notify");
        Show(rig, Delta(2 * Mb));
        Assert.True(rig.Page.UpdatePreparedShown);
        Assert.Contains("2.0", rig.Page.UpdatePreparedText, StringComparison.Ordinal);
    }

    [Fact]
    public void The_row_is_there_for_any_mode_the_state_can_be_read_in()
    {
        // The diagnostics are a record of the last stage, not of the mode: the page shows them in Off and Ask too (nothing is asked of the network to read them).
        foreach (var mode in new string?[] { "off", null, "auto" })
        {
            using var rig = new UpdateUiTests.PageRig(mode);
            Show(rig, Full("NotApplicable"));
            Assert.True(rig.Page.UpdatePreparedShown, mode ?? "ask");
        }
    }

    [Fact]
    public void The_text_comes_from_the_status_and_nothing_in_it_can_carry_the_log_detail()
    {
        using var _ = Harness.Locale(Language.En);

        // LastStageText reads only the three diagnostic fields of the status; with the same three it says the same, whatever else the status holds.
        var plain = UpdateText.LastStageText(Full("Internal"));
        var busy = UpdateText.LastStageText(Full("Internal") with { LastCheckUtc = DateTimeOffset.UtcNow, CandidateVersion = new AppVersion(9, 9, 9), BlockedReason = "launch-failed" });

        Assert.Equal(plain, busy);
        Assert.Null(UpdateText.LastStageText(UpdateStatus.Empty));
    }

    [Theory]
    [InlineData(true, StageSource.Delta, false, 4 * Mb, "Downloading only the files this update changes (about 4.0 MB)…")]
    [InlineData(true, StageSource.Full, true, 30 * Mb, "The changes-only update could not be used, so the full package (about 30.0 MB) is being downloaded.")]
    [InlineData(true, StageSource.Delta, true, 4 * Mb, "Downloading only the files this update changes (about 4.0 MB)…")] // the source of the report wins over an old fallback
    [InlineData(false, StageSource.Delta, false, 4 * Mb, "Checking the changes-only download and copying the unchanged files from the installed version…")]
    [InlineData(false, StageSource.Delta, true, 4 * Mb, "Checking the changes-only download and copying the unchanged files from the installed version…")]
    public void The_status_line_picks_the_sentence_by_the_source_and_the_fallback_of_the_view(bool downloading, StageSource source, bool fellBack, long total, string expected)
    {
        using var _ = Harness.Locale(Language.En);
        var view = new UpdateView(downloading ? UpdatePhase.Downloading : UpdatePhase.Verifying, total / 2, total, new AppVersion(0, 6, 0), Source: source, FellBack: fellBack);

        var line = UpdateText.Describe(UpdateMode.Automatic, true, true, null, UpdateStatus.Empty, UpdateKit.Running, DateTimeOffset.UtcNow, view);

        Assert.Equal(expected, line.Text);
        Assert.Equal(CellTone.Normal, line.Tone);
    }
}
