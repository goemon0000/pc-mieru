using PcMieru.Update.Feed;

namespace PcMieru.Gui;

/// <summary>
/// The "Updates" section of the settings page (DESIGN-B 4): this version, the mode (changeable here at any time), the last check, whether this install could
/// be updated in place (the §5 probe; if not, "notify only" and why), the newer version found, where the check stands, 「今すぐ確認」 and 「更新内容をブラウザーで開く」.
/// Everything shown comes from <see cref="UpdateController"/>; nothing here asks the network. 「今すぐ確認」 is the one button that does, and it is
/// off in Ask and Off, during a wait that GitHub asked for and while a check runs; every button that is off has a short line under it saying why. A choice is written first
/// (<see cref="UpdateController.ChooseMode"/>): when it cannot be saved the page says so and shows the mode as it really is.
///
/// Stage B step 2 review: the section is drawn only while the page is the one on show (<c>_active</c>, see <see cref="OnActivated"/>); the write probe of the install
/// folder runs when the page is activated and when the mode is chosen, off the UI thread, and the section shows what the controller remembers of it.
/// </summary>
internal sealed partial class SettingsPage
{
    /// <summary>The order of the mode box: the three choices of the first-run dialog, then "choose later" (Ask).</summary>
    private static readonly UpdateMode[] UpdateModeOrder = [UpdateMode.Automatic, UpdateMode.Notify, UpdateMode.Off, UpdateMode.Ask];

    private readonly Label _updateSection = new() { AutoSize = true, Name = "settingsUpdateSection" };
    private readonly Label _updateVersionLabel = new() { AutoSize = true };
    private readonly Label _updateVersion = new() { AutoSize = true, Name = "settingsUpdateVersion" };
    private readonly Label _updateModeLabel = new() { AutoSize = true };
    private readonly ComboBox _updateMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Name = "settingsUpdateMode" };
    private readonly Label _updateLastLabel = new() { AutoSize = true };
    private readonly Label _updateLast = new() { AutoSize = true, Name = "settingsUpdateLast" };
    private readonly Label _updatePreparedLabel = new() { AutoSize = true };
    private readonly ToneLabel _updatePrepared = new() { AutoSize = true, Name = "settingsUpdatePrepared", Visible = false };
    private readonly Label _updatePlacementLabel = new() { AutoSize = true };
    private readonly ToneLabel _updatePlacement = new() { AutoSize = true, Name = "settingsUpdatePlacement" };
    private readonly Label _updateCandidateLabel = new() { AutoSize = true };
    private readonly Label _updateCandidate = new() { AutoSize = true, Name = "settingsUpdateCandidate" };
    private readonly Label _updateStatusLabel = new() { AutoSize = true };
    private readonly ToneLabel _updateStatus = new() { AutoSize = true, Name = "settingsUpdateStatus" };
    private readonly ToneLabel _updateResult = new() { AutoSize = true, Name = "settingsUpdateResult", Visible = false };
    private readonly Button _updateCheckNow = new() { AutoSize = true, Name = "settingsUpdateCheckNow" };
    private readonly Button _updateNotes = new() { AutoSize = true, Name = "settingsUpdateNotes" };
    private readonly Button _updateApply = new() { AutoSize = true, Name = "settingsUpdateApply" };
    private readonly Button _updateCancel = new() { AutoSize = true, Name = "settingsUpdateCancel", Visible = false };
    private readonly CheckProgressBar _updateProgress = new() { Name = "settingsUpdateProgress", Visible = false };
    private readonly ToneLabel _updateApplyReason = new() { AutoSize = true, Name = "settingsUpdateApplyReason" };
    private FlowLayoutPanel? _updateProgressRow;
    private readonly ToneLabel _updateCheckNowReason = new() { AutoSize = true, Name = "settingsUpdateCheckNowReason" };
    private readonly ToneLabel _updateNotesReason = new() { AutoSize = true, Name = "settingsUpdateNotesReason" };
    private string? _notesUrl;

    /// <summary>The version of this program as the section shows it.</summary>
    internal string UpdateVersionText => _updateVersion.Text;

    internal ComboBox UpdateModeBox => _updateMode;

    internal Button UpdateCheckNowButton => _updateCheckNow;

    internal Button UpdateNotesButton => _updateNotes;

    /// <summary>The 更新 button: always there, between 今すぐ確認 and 更新内容; grey (with its reason under it) until an update can be put in place.</summary>
    internal Button UpdateApplyButton => _updateApply;

    /// <summary>The 取り消し button next to the download's bar (shown only while a download or its check runs).</summary>
    internal Button UpdateCancelButton => _updateCancel;

    internal CheckProgressBar UpdateProgressBar => _updateProgress;

    /// <summary>The short line under 更新 that says why it is grey (nothing found yet, a run in progress, a mode that checks nothing, an install folder that cannot take a swap...); empty while the button is on.</summary>
    internal string UpdateApplyReasonText => _updateApplyReason.Visible ? _updateApplyReason.Text : string.Empty;

    /// <summary>The row that holds the three columns of the buttons, and for each column its button and the reason line under it, in the order they are in the row (for the smoke's structure check).</summary>
    internal FlowLayoutPanel? UpdateButtonRow => _grid?.Controls.Find("settingsUpdateButtons", false).FirstOrDefault() as FlowLayoutPanel;

    internal IReadOnlyList<(Control Column, Control Button, Control Reason)> UpdateButtonColumns =>
        _updateButtonColumns.Select(c => ((Control)c.Column, (Control)c.Button, (Control)c.Reason)).ToList();

    /// <summary>The width the three columns need side by side (each with its right margin) and the width the row may take; the third goes under only when the first is smaller than the second.</summary>
    internal (int Needed, int Room) UpdateButtonRowWidths()
    {
        var needed = _updateButtonColumns.Sum(c => c.Column.Width + c.Column.Margin.Horizontal);
        var room = UpdateButtonRow is { MaximumSize.Width: > 0 } row ? row.MaximumSize.Width : int.MaxValue;
        return (needed, room);
    }

    internal string UpdateLastText => _updateLast.Text;

    /// <summary>The 「前回の準備」 value (a delta stage and its size, or a full stage and why the delta was not used); empty while the row is not shown.</summary>
    internal string UpdatePreparedText => _updatePrepared.Visible ? _updatePrepared.Text : string.Empty;

    /// <summary>Whether the 「前回の準備」 row (label and value) is on show.</summary>
    internal bool UpdatePreparedShown => _updatePrepared.Visible && _updatePreparedLabel.Visible;

    /// <summary>Whether the label and the value are on show, each by itself (they go and come together; a row with one of them alone is a bug).</summary>
    internal (bool Label, bool Value) UpdatePreparedParts => (_updatePreparedLabel.Visible, _updatePrepared.Visible);

    internal string UpdatePreparedLabelText => _updatePreparedLabel.Text;

    /// <summary>The "Install folder" value: "Writable", or that updates can only be announced here and why; "checking" until the first probe ended.</summary>
    internal string UpdatePlacementText => _updatePlacement.Text;

    internal CellTone UpdatePlacementTone => _updatePlacement.Tone;

    internal string UpdateCandidateText => _updateCandidate.Text;
    internal string UpdateCandidateLabelText => _updateCandidateLabel.Text;

    internal string UpdateStatusText => _updateStatus.Text;

    internal CellTone UpdateStatusTone => _updateStatus.Tone;

    /// <summary>The short line under 「今すぐ確認」 that says why it is off; empty while it is on.</summary>
    internal string UpdateCheckNowReasonText => _updateCheckNowReason.Visible ? _updateCheckNowReason.Text : string.Empty;

    /// <summary>The short line under 「更新内容をブラウザーで開く」 that says why it is off; empty while it is on.</summary>
    internal string UpdateNotesReasonText => _updateNotesReason.Visible ? _updateNotesReason.Text : string.Empty;

    /// <summary>The note about the last update (updated, went back); empty while there is none to show.</summary>
    internal string UpdateResultText => _updateResult.Visible ? _updateResult.Text : string.Empty;

    /// <summary>The Release page that 「更新内容をブラウザーで開く」 opens; null when no newer version is known.</summary>
    internal string? NotesUrl => _notesUrl;

    /// <summary>Scrolls the page so that the update section is the first thing on show (the smoke run's pictures of it; a person scrolls with the wheel).</summary>
    internal void ScrollToUpdateSection() => AutoScrollPosition = new Point(0, _updateSection.Top);

    /// <summary>Puts the section's rows in the grid from <paramref name="row"/> on and returns the first free row.</summary>
    private int BuildUpdateSection(TableLayoutPanel grid, int row)
    {
        _updateMode.Width = Px(260);
        _updateMode.FontChanged += (_, _) => FitUpdateModeWidth();
        _updateSection.Margin = new Padding(0, Px(20), 0, Px(10));
        grid.Controls.Add(_updateSection, 0, row);
        grid.SetColumnSpan(_updateSection, 2);

        AddUpdateRow(grid, _updateVersionLabel, _updateVersion, row + 1);
        AddUpdateRow(grid, _updateModeLabel, _updateMode, row + 2);
        AddUpdateRow(grid, _updateLastLabel, _updateLast, row + 3);

        // How the last stage got its files (WP5 3.4): the row is there only when there is something to say (a delta stage, or a full one although the delta path was on); hidden, it takes no room.
        _updatePrepared.MaximumSize = new Size(Px(520), 0);
        _updatePrepared.SetTone(CellTone.Dim);
        _updatePreparedLabel.Visible = false;
        AddUpdateRow(grid, _updatePreparedLabel, _updatePrepared, row + 4);
        _updatePlacement.MaximumSize = new Size(Px(520), 0);
        AddUpdateRow(grid, _updatePlacementLabel, _updatePlacement, row + 5);
        AddUpdateRow(grid, _updateCandidateLabel, _updateCandidate, row + 6);
        _updateStatus.MaximumSize = new Size(Px(520), 0);
        AddUpdateRow(grid, _updateStatusLabel, _updateStatus, row + 7);
        _updateResult.MaximumSize = new Size(Px(520), 0);
        grid.Controls.Add(_updateResult, 1, row + 8);

        // The download's bar and 取り消し: one row that is there only while a download (or its check) runs. The bar has a width of its own, so the row does not stretch with the text.
        _updateProgress.Size = new Size(Px(280), Px(12));
        _updateProgress.Margin = new Padding(0, Px(10), Px(12), Px(10));
        _updateProgress.Anchor = AnchorStyles.Left;
        _updateCancel.MinimumSize = new Size(Px(96), Px(30));
        _updateCancel.Margin = new Padding(0);
        _updateProgressRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 0, 0, Px(4)),
            Anchor = AnchorStyles.Left,
            Name = "settingsUpdateProgressRow",
            Visible = false,
        };
        _updateProgressRow.Controls.Add(_updateProgress);
        _updateProgressRow.Controls.Add(_updateCancel);
        grid.Controls.Add(_updateProgressRow, 1, row + 9);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, Px(2), 0, Px(4)),
            Anchor = AnchorStyles.Left,
            Name = "settingsUpdateButtons",
        };
        // The order is fixed, left to right, and all three buttons are always there: 今すぐ確認, 更新, 更新内容. A button that cannot be pressed is grey and says why in the line under it; it never
        // appears, disappears or changes places. Each column is as wide as its button (or 220 px, for the line under it) and keeps that width in every state, so nothing next to it moves
        // when a line appears or changes (see SizeUpdateButtonColumns).
        var order = 0;
        foreach (var (button, reason) in new[] { (_updateCheckNow, _updateCheckNowReason), (_updateApply, _updateApplyReason), (_updateNotes, _updateNotesReason) })
        {
            // A button with its reason under it: the reason is in the same column, so a person sees which button it belongs to.
            var column = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0, 0, Px(20), 0),
                Padding = Padding.Empty,
                TabIndex = order++,
                Name = "settingsUpdateButtonColumn" + order,
            };
            column.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(220)));
            column.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.AutoSize));
            column.RowStyles.Add(new System.Windows.Forms.RowStyle(SizeType.AutoSize));
            button.MinimumSize = new Size(Px(120), Px(30));
            button.Margin = new Padding(0, 0, 0, Px(2));
            button.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            button.TabIndex = 0;
            reason.SetTone(CellTone.Dim);
            reason.MaximumSize = new Size(Px(220), 0);
            reason.Margin = new Padding(0);
            reason.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            reason.Visible = false;
            column.Controls.Add(button, 0, 0);
            column.Controls.Add(reason, 0, 1);
            buttons.Controls.Add(column);
            _updateButtonColumns.Add((column, button, reason));
        }

        grid.Controls.Add(buttons, 0, row + 10);
        grid.SetColumnSpan(buttons, 2);

        // Tab goes through the buttons from left to right: the columns' TabIndex is their order in the row (the buttons are the only control in theirs).
        _updateMode.TabIndex = 9;
        return row + 11;
    }

    private readonly List<(TableLayoutPanel Column, Button Button, ToneLabel Reason)> _updateButtonColumns = [];

    /// <summary>
    /// Gives every column of the button row the width its button needs (never less than 220 px, the width the line under it wraps at). A button's text is the same in every state, so the widths do not
    /// move while the page is on show; they are worked out again when the language, the font or the scale changes.
    /// </summary>
    private void SizeUpdateButtonColumns()
    {
        foreach (var (column, button, reason) in _updateButtonColumns)
        {
            var width = Math.Max(Px(220), button.GetPreferredSize(Size.Empty).Width);
            if ((int)column.ColumnStyles[0].Width != width)
            {
                column.ColumnStyles[0].Width = width;
            }

            if (reason.MaximumSize.Width != width)
            {
                reason.MaximumSize = new Size(width, 0);
            }
        }
    }

    /// <summary>The rows of this section are closer together than the ones above: eight more rows must still fit a normal window.</summary>
    private void AddUpdateRow(TableLayoutPanel grid, Control label, Control field, int row)
    {
        label.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        label.Margin = new Padding(0, 0, Px(24), Px(8));
        field.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        field.Margin = new Padding(0, 0, 0, Px(8));
        grid.Controls.Add(label, 0, row);
        grid.Controls.Add(field, 1, row);
    }

    private void ConnectUpdateSection()
    {
        _updateMode.SelectedIndexChanged += (_, _) =>
        {
            if (_filling || _updateMode.SelectedIndex < 0)
            {
                return;
            }

            var mode = UpdateModeOrder[_updateMode.SelectedIndex];
            if (mode != Context.Updates.Mode && !Context.Updates.ChooseMode(mode))
            {
                Context.ReportKey("gui.update.savefailed");
            }

            // Whatever was saved (or not), the box shows the mode as it really is. A new mode may change whether the folder matters: the probe is made again (off this thread).
            SyncUpdate();
            _ = Context.Updates.RefreshPlacement();
        };
        _updateCheckNow.Click += (_, _) => Run(async () => await Context.Updates.CheckNowAsync().ConfigureAwait(true));
        _updateApply.Click += (_, _) => Run(async () => await Context.Updates.ApplyNowAsync().ConfigureAwait(true));
        _updateCancel.Click += (_, _) => Context.Updates.CancelStage();
        _updateNotes.Click += (_, _) => Context.OpenReleaseNotes(_notesUrl);
        Context.Updates.Changed += OnUpdateChanged;
        Context.Updates.ProgressChanged += OnUpdateProgress;
    }

    private void DisconnectUpdateSection()
    {
        Context.Updates.Changed -= OnUpdateChanged;
        Context.Updates.ProgressChanged -= OnUpdateProgress;
    }

    /// <summary>
    /// The mode box is never narrower than its longest choice (in any language): the usual width, or the widest item plus the drop-down arrow and the box's
    /// own padding when a language's wording needs more. The list that opens is as wide as the box.
    /// </summary>
    private void FitUpdateModeWidth()
    {
        var widest = 0;
        foreach (var item in _updateMode.Items)
        {
            // Measured the way the box draws (with the text's own side padding), so the width follows what is shown and not a bare run of glyphs.
            widest = Math.Max(widest, TextRenderer.MeasureText(item?.ToString() ?? string.Empty, _updateMode.Font).Width);
        }

        var arrow = SystemInformation.GetVerticalScrollBarWidthForDpi(Math.Max(DeviceDpi, 96));
        var needed = widest + arrow + Px(16);
        var width = Math.Max(Px(260), needed);
        if (_updateMode.Width != width)
        {
            _updateMode.Width = width;
        }

        _updateMode.DropDownWidth = width;
    }

    private void ApplyUpdateLanguage()
    {
        _updateSection.Text = Strings.Get("gui.update.section");
        _updateVersionLabel.Text = Strings.Get("gui.update.version");
        _updateModeLabel.Text = Strings.Get("gui.update.mode.label");
        _updateMode.Items.Clear();
        _updateMode.Items.AddRange([.. UpdateModeOrder.Select(UpdateText.ModeName).Cast<object>()]);
        FitUpdateModeWidth();
        _updateLastLabel.Text = Strings.Get("gui.update.lastcheck");
        _updatePreparedLabel.Text = Strings.Get("gui.update.laststage.label");
        _updatePlacementLabel.Text = Strings.Get("gui.update.placement.label");
        _updateCandidateLabel.Text = Strings.Get("gui.update.candidate.label");
        _updateStatusLabel.Text = Strings.Get("gui.update.status.label");
        _updateCheckNow.Text = Strings.Get("gui.update.checknow");
        _updateNotes.Text = Strings.Get("gui.update.notes");
        _updateApply.Text = Strings.Get("gui.update.apply.button");
        SizeUpdateButtonColumns();
        _updateCancel.Text = Strings.Get("gui.update.cancel.button");
        _updateProgress.AccessibleName = Strings.Get("gui.update.progress.name");
        SetApplyTip(string.Empty);
        _tips.SetToolTip(_updateCancel, Strings.Get("gui.update.cancel.tip"));
        _updateMode.AccessibleName = _updateModeLabel.Text;
        _tips.SetToolTip(_updateCheckNow, Strings.Get("gui.update.checknow.tip"));
        _tips.SetToolTip(_updateNotes, Strings.Get("gui.update.notes.tip"));
    }

    /// <summary>
    /// Shows the controller's state in the section, when this page is the one on show (activation draws it, see <see cref="OnActivated"/>). The caller holds
    /// <c>_filling</c> (the mode box must not choose again).
    /// </summary>
    private void ShowUpdate()
    {
        if (!_active)
        {
            return;
        }

        var updates = Context.Updates;
        var status = updates.Status();
        var placement = updates.PlacementSeen;
        var candidate = updates.Candidate();
        var now = updates.Now;

        _updateVersion.Text = AppInfo.Version;
        _updateMode.SelectedIndex = Array.IndexOf(UpdateModeOrder, updates.Mode);
        _updateLast.Text = status.LastCheckUtc is { } at ? UpdateText.When(at, now) : Strings.Get("gui.update.lastcheck.never");
        var prepared = UpdateText.LastStageText(status);
        _updatePrepared.Text = prepared ?? string.Empty;
        _updatePrepared.Visible = prepared is not null;
        _updatePreparedLabel.Visible = prepared is not null;
        if (placement is { } seen)
        {
            _updatePlacement.Text = UpdateText.PlacementText(seen);
            _updatePlacement.SetTone(seen.CanSwap ? CellTone.Normal : CellTone.Warning);
        }
        else
        {
            _updatePlacement.Text = Strings.Get("gui.update.placement.checking");
            _updatePlacement.SetTone(CellTone.Dim);
        }

        if (candidate is { } found)
        {
            _updateCandidate.Text = found.Version.ToString();
            _notesUrl = found.PageUrl is { } url && UpdateEndpoints.IsReleasePage(url) ? url : UpdateEndpoints.ReleasePageUrl(found.Version.Tag);
        }
        else
        {
            _updateCandidate.Text = Strings.Get("gui.update.candidate.none");
            _notesUrl = null;
        }

        var view = updates.View(status);
        var line = UpdateText.Describe(updates.Mode, updates.Allowed, updates.Checking, updates.Last, status, updates.Running, now, view);

        // What the press of 更新 was told comes first (a sentence of its own, never a silence); then a deferral of the hand-off, a stage that failed, and the line of the state.
        var pressText = updates.NowRefusal is { } said ? UpdateText.NowRefusalText(said) : null;

        // What the start-up apply or the helper of an elevated window remembered (it ran before this window, so the press above cannot have said it); gone with the next press or the release it was for.
        var rememberedText = status.LastUserUpdateRefusal is { } remembered ? UpdateText.UserRefusalText(remembered.Reason) : null;
        _updateStatus.Text = pressText ?? updates.Deferral?.Text ?? rememberedText ?? (updates.StageRefusal is { } refusal
            ? Strings.Format("gui.update.stage.failed", Fmt.Dict(("reason", UpdateText.RefusalText(refusal))))
            : line.Text);
        _updateStatus.SetTone(pressText is not null || rememberedText is not null || updates.StageRefusal is not null ? CellTone.Warning : line.Tone);
        ShowDownload(view, status, line.VersionRefused, line.NotYet, now);
        var result = Context.LastUpdate.Value;
        var failure = updates.HandOffFailure;
        var failureText = failure.Failure switch
        {
            UpdateAttemptFailure.Permanent => Strings.Get("gui.update.apply.permanent"),
            UpdateAttemptFailure.Waiting => Strings.Get("gui.update.apply.waiting"),
            _ => null,
        };
        ShowReason(_updateResult, failureText ?? result?.Text ?? string.Empty);
        if (failure.Failure == UpdateAttemptFailure.Permanent && failure.AttemptId is { } attempt)
        {
            updates.HandOffService.MarkHandOffFailureShown(attempt);
        }
        if (result is not null && Context.Settings.GetValue(result.Key) != result.Stamp)
        {
            Context.Settings.SetValue(result.Key, result.Stamp);
        }

        // Ask and Off never ask the network, so the button that would is off; so is it during a wait GitHub asked for and while a check runs. Each off button says why.
        var checkReason = UpdateText.CheckNowReason(updates.Mode, updates.Allowed, updates.Checking || view.Phase == UpdatePhase.Applying, updates.Last, status, now);
        if (checkReason == Strings.Get("gui.update.reason.checking") && UpdateText.PhaseReason(view.Phase) is { } phaseReason)
        {
            // A download or a swap is what runs (not a check): say so, the same words as under 更新.
            checkReason = phaseReason;
        }

        _updateCheckNow.Enabled = checkReason.Length == 0;
        ShowReason(_updateCheckNowReason, checkReason);
        var notesReason = UpdateText.NotesReason(_notesUrl is not null, line.VersionRefused, line.NotYet);
        _updateNotes.Enabled = notesReason.Length == 0;
        ShowReason(_updateNotesReason, notesReason);
    }

    /// <summary>
    /// 更新 is always on the page; it is on while a version or a stage is there and nothing runs, and grey otherwise, with the reason under it and in its tooltip (<see cref="UpdateText.ApplyReason"/>:
    /// it is never empty while the button is grey). While a download runs the bar and 取り消し are in a row of their own above the buttons.
    /// </summary>
    private void ShowDownload(UpdateView view, UpdateStatus status, bool versionRefused, bool notYet, DateTimeOffset now)
    {
        var updates = Context.Updates;
        var running = view.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying;
        _updateProgressRow!.Visible = running;
        _updateProgress.Visible = running;
        _updateCancel.Visible = running;
        _updateCancel.Enabled = running;
        if (running)
        {
            ShowProgressBar(view);
        }

        var hasOffer = updates.Candidate() is not null || status.Staged is not null;
        var offered = updates.Allowed && updates.Mode is UpdateMode.Notify or UpdateMode.Automatic && !running
            && view.Phase != UpdatePhase.Checking && hasOffer;
        var enabled = offered && view.ButtonAvailable;
        var cannotSwap = updates.PlacementSeen is { Kind: PlacementKind.ReadOnly or PlacementKind.NotFixedDrive or PlacementKind.NotNtfs };
        var reason = UpdateText.ApplyReason(enabled, updates.Mode, updates.Allowed, updates.Checking, updates.Last, status, view, hasOffer, cannotSwap, versionRefused, now, notYet);
        _updateApply.Enabled = enabled;
        ShowReason(_updateApplyReason, reason);
        SetApplyTip(reason);
    }

    /// <summary>The tooltip of 更新: what it does, and while it is grey the reason too (the line under it says the same, but a person pointing at the button sees it here).</summary>
    private void SetApplyTip(string reason)
    {
        var tip = Strings.Get("gui.update.apply.tip");
        _tips.SetToolTip(_updateApply, reason.Length == 0 ? tip : tip + Environment.NewLine + reason);
    }

    private void ShowProgressBar(UpdateView view) =>
        _updateProgress.SetFraction(view.Phase == UpdatePhase.Verifying ? 1 : view.Total > 0 ? Math.Clamp(view.Bytes / (double)view.Total, 0, 1) : null);

    /// <summary>A report of the download arrived (the controller raises it at most five times a second, on the UI thread): only the bar and the status line change, no section is laid out again.</summary>
    private void OnUpdateProgress()
    {
        if (IsDisposed || !_active)
        {
            return;
        }

        if (InvokeRequired && IsHandleCreated)
        {
            BeginInvoke(OnUpdateProgress);
            return;
        }

        var updates = Context.Updates;
        var view = updates.ProgressView();
        if (view.Phase is not (UpdatePhase.Downloading or UpdatePhase.Verifying))
        {
            return;
        }

        ShowProgressBar(view);
        _updateStatus.Text = UpdateText.Describe(updates.Mode, updates.Allowed, true, null, UpdateStatus.Empty, updates.Running, updates.Now, view).Text;
    }

    private static void ShowReason(ToneLabel label, string reason)
    {
        label.Text = reason;
        label.Visible = reason.Length > 0;
    }

    private void SyncUpdate()
    {
        _filling = true;
        try
        {
            ShowUpdate();
        }
        finally
        {
            _filling = false;
        }
    }

    /// <summary>The check started, ended, the probe ended or a mode was chosen. The controller raises it on the UI thread; a call from another thread is handed over.</summary>
    private void OnUpdateChanged()
    {
        if (IsDisposed || !_active)
        {
            return;
        }

        if (InvokeRequired && IsHandleCreated)
        {
            BeginInvoke(() => Batched(SyncUpdate));
            return;
        }

        Batched(SyncUpdate);
    }
}
