namespace PcMieru.Gui;

/// <summary>
/// The few settings there are: the interval at which the display is read again and pause, theme, language, always on top. Each takes effect at once and is
/// written to gui.ini; there is no Apply button. The same pause switch is in the status bar and the two stay in step.
/// The "Updates" section (what the check of new versions does and whether it may run) is in <c>SettingsPage.Update.cs</c>.
/// </summary>
internal sealed partial class SettingsPage : PageBase
{
    private readonly Label _intervalLabel = new() { AutoSize = true };
    private readonly ComboBox _interval = new() { DropDownStyle = ComboBoxStyle.DropDownList, Name = "settingsInterval" };
    private readonly ToneLabel _intervalHint = new() { AutoSize = true, Name = "settingsIntervalHint" };
    private readonly CheckBox _pause = new() { AutoSize = true, Name = "settingsPause" };
    private readonly Label _themeLabel = new() { AutoSize = true };
    private readonly ComboBox _theme = new() { DropDownStyle = ComboBoxStyle.DropDownList, Name = "settingsTheme" };
    private readonly Label _languageLabel = new() { AutoSize = true };
    private readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Name = "settingsLanguage" };

    /// <summary>What the language box lists, in its order: the provided languages with their endonyms. Refilled by <see cref="ApplyLanguage"/>; the entry at an index is what that index of the box means.</summary>
    private IReadOnlyList<(Language Language, string Name)> _languageChoices = [];

    private readonly Label _textSizeLabel = new() { AutoSize = true };
    private readonly ComboBox _textSize = new() { DropDownStyle = ComboBoxStyle.DropDownList, Name = "settingsTextSize" };
    private readonly Label _netUnitLabel = new() { AutoSize = true };
    private readonly ComboBox _netUnit = new() { DropDownStyle = ComboBoxStyle.DropDownList, Name = "settingsNetUnit" };
    private readonly CheckBox _onTop = new() { AutoSize = true, Name = "settingsOnTop" };
    private readonly CheckBox _netAutostart = new() { AutoSize = true, Name = "settingsNetAutostart" };
    private readonly CheckBox _adminAlways = new() { AutoSize = true, Name = "settingsAdminAlways" };
    private readonly ToneLabel _adminList = new() { AutoSize = true, Name = "settingsAdminList" };
    private readonly Label _about = new() { AutoSize = true, Name = "settingsAbout" };
    private readonly Button _support = new() { AutoSize = true, Name = "settingsSupportLink" };
    private readonly ToneLabel _privacy = new() { AutoSize = true, Name = "settingsPrivacy" };
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private bool _filling;

    /// <summary>
    /// True from <see cref="OnActivated"/> to <see cref="OnDeactivated"/>: the page is the one on show. The update section is drawn only then (an hourly tick or a
    /// language change while another page is open must not make this one do work nobody sees); activation draws it. An explicit flag, because a control that has no
    /// parent yet (a page a test builds, the shell building all pages at start) reports Visible false although nothing is hidden.
    /// </summary>
    private bool _active;

    public SettingsPage(GuiContext context)
        : base(context, "settings", "gui.nav.settings")
    {
        var pad = Px(24);
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = new Padding(pad, pad, pad, Px(8)),
            Name = "settingsGrid",
        };
        // Every control added and every text set below would lay the whole grid out again (about 60 cells with wrapping text): one layout, when the page is shown.
        _batch++;
        SuspendLayout();
        grid.SuspendLayout();
        grid.Layout += (_, _) => LayoutPasses++;
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        // Explicit cells: a hidden spacer would be skipped by the automatic flow and shift every control after it.
        foreach (var box in new[] { _interval, _theme, _language, _textSize, _netUnit })
        {
            box.Width = Px(260);
        }

        AddRow(grid, _intervalLabel, _interval, 0);
        // The one place the interval is set: a line under the box says what it is (the status bar has only the pause button).
        _interval.Margin = new Padding(0, 0, 0, Px(4));
        _intervalHint.SetTone(CellTone.Dim);
        _intervalHint.Anchor = AnchorStyles.Left;
        _intervalHint.Margin = new Padding(0, 0, 0, Px(14));
        grid.Controls.Add(_intervalHint, 1, 1);
        AddWide(grid, _pause, 2);
        AddRow(grid, _themeLabel, _theme, 3);
        AddRow(grid, _languageLabel, _language, 4);
        AddRow(grid, _textSizeLabel, _textSize, 5);
        AddRow(grid, _netUnitLabel, _netUnit, 6);
        AddWide(grid, _onTop, 7);
        AddWide(grid, _netAutostart, 8);
        BuildLogonRow(grid, 9);
        var next = BuildUpdateSection(grid, 10);
        AddWide(grid, _adminAlways, next);
        _adminList.SetTone(CellTone.Dim);
        _adminList.MaximumSize = new Size(Px(640), 0);
        _adminList.Margin = new Padding(0, 0, 0, Px(14));
        grid.Controls.Add(_adminList, 0, next + 1);
        grid.SetColumnSpan(_adminList, 2);
        next += 2;
        _about.Margin = new Padding(0, Px(20), 0, Px(4));
        _support.Margin = new Padding(0, 0, 0, Px(8));
        _support.TabIndex = 13;
        _privacy.Margin = new Padding(0, 0, 0, 0);
        _privacy.SetTone(CellTone.Dim);
        _privacy.MaximumSize = new Size(Px(640), 0);
        grid.Controls.Add(_about, 0, next);
        grid.SetColumnSpan(_about, 2);
        grid.Controls.Add(_support, 0, next + 1);
        grid.SetColumnSpan(_support, 2);
        grid.Controls.Add(_privacy, 0, next + 2);
        grid.SetColumnSpan(_privacy, 2);
        Controls.Add(grid);
        // The update section made the page taller than a small window: it scrolls instead of cutting rows off.
        AutoScroll = true;

        _interval.TabIndex = 0;
        _pause.TabIndex = 1;
        _theme.TabIndex = 2;
        _language.TabIndex = 3;
        _textSize.TabIndex = 4;
        _netUnit.TabIndex = 5;
        _onTop.TabIndex = 6;
        _netAutostart.TabIndex = 7;
        _adminAlways.TabIndex = 12;
        // The only way to the support page: a press opens it in the default browser; nothing is opened or sent before that.
        _support.Click += (_, _) => Context.OpenSupportPage();
        _interval.SelectedIndexChanged += (_, _) =>
        {
            if (!_filling && _interval.SelectedIndex >= 0)
            {
                Context.SetInterval(GuiSettings.IntervalChoices[_interval.SelectedIndex]);
            }
        };
        _pause.CheckedChanged += (_, _) =>
        {
            if (!_filling && Context.Pump.Paused != _pause.Checked)
            {
                Context.SetPaused(_pause.Checked);
            }
        };
        _theme.SelectedIndexChanged += (_, _) =>
        {
            if (!_filling && _theme.SelectedIndex >= 0)
            {
                Context.SetTheme((ThemeMode)_theme.SelectedIndex);
            }
        };
        _language.SelectedIndexChanged += (_, _) =>
        {
            // Only the choices of the list change the language; the extra entry that names a language the list does not offer (--lang qps) is a display, picking it again changes nothing.
            if (!_filling && _language.SelectedIndex >= 0 && _language.SelectedIndex < _languageChoices.Count)
            {
                Context.SetLanguage(_languageChoices[_language.SelectedIndex].Language);
            }
        };
        _textSize.SelectedIndexChanged += (_, _) =>
        {
            if (!_filling && _textSize.SelectedIndex >= 0)
            {
                Context.SetTextSize((TextSize)_textSize.SelectedIndex);
            }
        };
        _onTop.CheckedChanged += (_, _) =>
        {
            if (!_filling)
            {
                Context.SetAlwaysOnTop(_onTop.Checked);
            }
        };
        _netUnit.SelectedIndexChanged += (_, _) =>
        {
            if (!_filling && _netUnit.SelectedIndex >= 0)
            {
                Context.SetNetworkUnit(NetworkUnits.All[_netUnit.SelectedIndex]);
            }
        };
        _netAutostart.CheckedChanged += (_, _) =>
        {
            if (!_filling)
            {
                Context.SetNetMeterAutostart(_netAutostart.Checked);
            }
        };
        _adminAlways.CheckedChanged += (_, _) =>
        {
            if (!_filling)
            {
                Context.SetAdminAlways(_adminAlways.Checked);
            }
        };
        context.NetworkUnitChanged += Sync;
        // The theme box follows the theme however it was changed (this box, a command-line option, the Windows setting in "Follow Windows", the smoke run's looks).
        context.Theme.Changed += OnThemeChanged;
        context.Pump.StateChanged += OnPumpState;
        ConnectUpdateSection();
        ConnectLogon();
        _grid = grid;
        ClientSizeChanged += (_, _) => FitWidths();
        FontChanged += (_, _) => FitWidths();
        ApplyLanguage();
        grid.ResumeLayout(false);
        ResumeLayout(false);
        _batch--;
        FitWidths();
    }

    /// <summary>
    /// Runs <paramref name="change"/> (a run of texts and states set one after the other) with the grid's layout held, then lays it out once: each text of an auto-sized label laid the whole grid out
    /// again, which was most of the time the page took to open.
    /// </summary>
    private void Batched(Action change)
    {
        if (_grid is not { } grid)
        {
            change();
            return;
        }

        _batch++;
        grid.SuspendLayout();
        try
        {
            change();
        }
        finally
        {
            _batch--;

            // The last one out lays the grid out: once here, or in the fit of the widths when the change asked for it (that pass starts with a layout of its own).
            var fit = _batch == 0 && _fitPending;
            grid.ResumeLayout(!fit);
            if (fit)
            {
                FitWidths();
            }
        }
    }

    /// <summary>Above 0 while a run of changes is going on (the constructor, <see cref="Batched"/>): the grid is not laid out and the widths are not fitted until it ends.</summary>
    private int _batch;

    private bool _fitPending;

    private TableLayoutPanel? _grid;

    /// <summary>How many times the grid has laid itself out since the page was made (a test holds it to a few: it was dozens, and each one took tens of milliseconds).</summary>
    internal int LayoutPasses { get; private set; }

    /// <summary>
    /// What wraps (the check boxes, the notes, the update buttons) never gets wider than the room the page has: the grid is as wide as the page, so a line that is longer was cut off at the page's
    /// edge (a longer text of another language, a narrow window). Where the room is more than the limits the notes already had (640 and 520 pixels) nothing changes, so a window of the usual size
    /// looks as it did.
    /// </summary>
    private void FitWidths()
    {
        if (_grid is not { } grid || IsDisposed || ClientSize.Width <= 0)
        {
            return;
        }

        // Not in the middle of a run of changes: the grid is not laid out then, and the width of the first column would be the old one.
        if (_batch > 0)
        {
            _fitPending = true;
            return;
        }

        // One pass at a time: a limit that changes a size makes the grid lay itself out again, which can change the size of the page (a scroll bar) and ask for this pass again.
        if (_fitting)
        {
            return;
        }

        _fitPending = false;
        _fitting = true;
        try
        {
            var room = ClientSize.Width - grid.Padding.Horizontal;
            // The width of the first column as the grid has laid it out for the labels in it as they are now (not worked out again from the labels here, which could differ from what the grid did).
            grid.PerformLayout();
            var labels = grid.GetColumnWidths() is { Length: > 0 } columns ? columns[0] : 0;
            grid.SuspendLayout();
            try
            {
                FitWidthsIn(grid, room, labels);
            }
            finally
            {
                // One layout for all the limits together (each one alone laid the whole grid out again: this pass was the larger part of the time the page took to open).
                grid.ResumeLayout(true);
            }
        }
        finally
        {
            _fitting = false;
        }
    }

    private bool _fitting;

    private void FitWidthsIn(TableLayoutPanel grid, int room, int labels)
    {
        void Limit(Control control, bool second, int old)
        {
            var width = Math.Max(Px(120), (second ? room - labels : room) - control.Margin.Horizontal);
            var limit = new Size(old > 0 ? Math.Min(width, old) : width, 0);
            if (control.MaximumSize != limit)
            {
                control.MaximumSize = limit;
            }
        }

        foreach (var box in new Control[] { _pause, _onTop, _netAutostart, _adminAlways, _partyLogon })
        {
            Limit(box, second: false, old: 0);
        }

        Limit(_adminList, second: false, old: Px(640));
        Limit(_privacy, second: false, old: Px(640));
        Limit(_partyLogonLine, second: false, old: Px(520));
        Limit(_intervalHint, second: true, old: Px(520));
        Limit(_updatePlacement, second: true, old: Px(520));
        Limit(_updateStatus, second: true, old: Px(520));
        Limit(_updateResult, second: true, old: Px(520));
        SizeUpdateButtonColumns();
        if (grid.Controls.Find("settingsUpdateButtons", false).FirstOrDefault() is FlowLayoutPanel buttons)
        {
            // The three buttons side by side while they fit; the next goes under when they do not (a matter of the window's width, never of the state: the columns keep their width).
            buttons.WrapContents = true;
            Limit(buttons, second: false, old: 0);
        }
    }

    internal ComboBox IntervalBox => _interval;

    internal CheckBox PauseBox => _pause;

    internal ComboBox ThemeBox => _theme;

    internal ComboBox LanguageBox => _language;

    internal ComboBox TextSizeBox => _textSize;

    internal CheckBox OnTopBox => _onTop;

    internal ComboBox NetUnitBox => _netUnit;

    internal CheckBox NetAutostartBox => _netAutostart;

    /// <summary>The "always start as administrator" check box and the list of what administrator rights add (for the smoke run and tests).</summary>
    internal CheckBox AdminAlwaysBox => _adminAlways;

    internal ToneLabel AdminList => _adminList;

    /// <summary>The quiet "Support development" button under the version line (for tests).</summary>
    internal Button SupportButton => _support;

    /// <summary>The controls are brought back in line with the live state every time the page opens (the theme or language may have been changed by a switch, a command-line option or the status bar).</summary>
    public override void OnActivated()
    {
        _active = true;
        Sync();

        // The write probe of the install folder: once per activation, off the UI thread, remembered (the page shows "checking" until it ends, then the answer).
        _ = Context.Updates.RefreshPlacement();

        // The sign-in entry may have been changed in Task Manager or by another copy since the page was last shown: read it again (off the UI thread).
        RefreshLogon();
    }

    public override void OnDeactivated() => _active = false;

    public override void ApplyLanguage() => Batched(ApplyTexts);

    private void ApplyTexts()
    {
        _filling = true;
        try
        {
            _intervalLabel.Text = Strings.Get("gui.interval.label");
            _intervalHint.Text = Strings.Get("gui.interval.hint");
            _interval.Items.Clear();
            foreach (var choice in GuiSettings.IntervalChoices)
            {
                _interval.Items.Add(Strings.Get("gui.interval." + choice));
            }

            _pause.Text = Strings.Get("gui.settings.pause");
            _themeLabel.Text = Strings.Get("gui.settings.theme");
            _theme.Items.Clear();
            _theme.Items.AddRange([Strings.Get("gui.settings.theme.system"), Strings.Get("gui.settings.theme.light"), Strings.Get("gui.settings.theme.dark")]);
            _languageLabel.Text = Strings.Get("gui.settings.language");
            _language.Items.Clear();
            _languageChoices = LanguageTags.PickerEntries(Strings.ProvidedLanguages);
            _language.Items.AddRange([.. _languageChoices.Select(choice => choice.Name).Cast<object>()]);
            _textSizeLabel.Text = Strings.Get("gui.settings.textsize");
            _textSize.Items.Clear();
            _textSize.Items.AddRange([Strings.Get("gui.settings.textsize.small"), Strings.Get("gui.settings.textsize.normal"), Strings.Get("gui.settings.textsize.large")]);
            _onTop.Text = Strings.Get("gui.settings.ontop");
            _netUnitLabel.Text = Strings.Get("gui.settings.netunit");
            _netUnit.Items.Clear();
            _netUnit.Items.AddRange([.. NetworkUnits.All.Select(NetworkUnits.Label).Cast<object>()]);
            _netAutostart.Text = Strings.Get("gui.settings.netmeter.autostart");
            _adminAlways.Text = Strings.Get("gui.settings.admin.always");
            _adminList.Text = Strings.Get("gui.settings.admin.list");
            ApplyLogonLanguage();
            ApplyUpdateLanguage();
            ShowCurrent();
            _about.Text = Strings.Format("gui.settings.about", Fmt.Dict(("version", AppInfo.Version)));
            _support.Text = Strings.Get("gui.settings.support");
            _tips.SetToolTip(_support, Strings.Get("gui.settings.support.tip"));
            _privacy.Text = Strings.Get("gui.settings.privacy");
            _interval.AccessibleName = _intervalLabel.Text;
            _theme.AccessibleName = _themeLabel.Text;
            _language.AccessibleName = _languageLabel.Text;
            _textSize.AccessibleName = _textSizeLabel.Text;
            _netUnit.AccessibleName = _netUnitLabel.Text;
            _tips.SetToolTip(_textSize, Strings.Get("gui.settings.textsize.tip"));
            _tips.SetToolTip(_netUnit, Strings.Get("gui.settings.netunit.tip"));
            _tips.SetToolTip(_netAutostart, Strings.Get("gui.settings.netmeter.autostart.tip"));
            _tips.SetToolTip(_adminAlways, Strings.Get("gui.settings.admin.always.tip"));
            _tips.SetToolTip(_pause, Strings.Get("gui.pause.tip"));
            _tips.SetToolTip(_onTop, Strings.Get("gui.settings.ontop.tip"));
        }
        finally
        {
            _filling = false;
        }

        // The texts changed, so the room the first column needs did too.
        FitWidths();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Context.Pump.StateChanged -= OnPumpState;
            Context.NetworkUnitChanged -= Sync;
            Context.Theme.Changed -= OnThemeChanged;
            DisconnectUpdateSection();
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    private void OnThemeChanged()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired && IsHandleCreated)
        {
            BeginInvoke(Sync);
            return;
        }

        Sync();
    }

    private void Sync()
    {
        _filling = true;
        try
        {
            ShowCurrent();
        }
        finally
        {
            _filling = false;
        }
    }

    /// <summary>
    /// The language box shows the language the app really uses. A language the list does not offer (<c>--lang qps</c> leaves qps-ploc in gui.ini) gets one more entry with its tag instead of being
    /// shown as "English"; nothing is written back to the settings by showing it.
    /// </summary>
    private void ShowLanguage()
    {
        while (_language.Items.Count > _languageChoices.Count)
        {
            _language.Items.RemoveAt(_languageChoices.Count);
        }

        var current = Strings.Current;
        for (var i = 0; i < _languageChoices.Count; i++)
        {
            if (_languageChoices[i].Language == current)
            {
                _language.SelectedIndex = i;
                return;
            }
        }

        _language.Items.Add(LanguageTags.TagOrNull(current) ?? current.ToString());
        _language.SelectedIndex = _languageChoices.Count;
    }

    /// <summary>Puts every control on the value the app has now. The caller holds <c>_filling</c>.</summary>
    private void ShowCurrent() => Batched(ShowCurrentUnbatched);

    private void ShowCurrentUnbatched()
    {
        _interval.SelectedIndex = Math.Max(0, Array.IndexOf(GuiSettings.IntervalChoices, Context.Settings.IntervalMs));
        _pause.Checked = Context.Pump.Paused;
        _theme.SelectedIndex = (int)Context.Theme.Mode;
        ShowLanguage();
        _textSize.SelectedIndex = (int)Context.Settings.TextSize;
        _onTop.Checked = Context.Settings.AlwaysOnTop;
        _netUnit.SelectedIndex = Math.Max(0, Array.IndexOf(NetworkUnits.All, Context.Settings.NetworkUnit));
        _netAutostart.Checked = Context.Settings.NetMeterAutostart;
        _adminAlways.Checked = Context.Settings.AdminAlways;
        ShowLogon();
        ShowUpdate();
    }

    private void OnPumpState()
    {
        _filling = true;
        try
        {
            _pause.Checked = Context.Pump.Paused;
        }
        finally
        {
            _filling = false;
        }
    }

    private void AddRow(TableLayoutPanel grid, Control label, Control field, int row)
    {
        label.Anchor = AnchorStyles.Left;
        label.Margin = new Padding(0, 0, Px(24), Px(14));
        field.Anchor = AnchorStyles.Left;
        field.Margin = new Padding(0, 0, 0, Px(14));
        grid.Controls.Add(label, 0, row);
        grid.Controls.Add(field, 1, row);
    }

    /// <summary>A check box on its own line, under the label column too, so the check boxes line up with the labels.</summary>
    private void AddWide(TableLayoutPanel grid, Control control, int row)
    {
        control.Anchor = AnchorStyles.Left;
        control.Margin = new Padding(0, 0, 0, Px(14));
        grid.Controls.Add(control, 0, row);
        grid.SetColumnSpan(control, 2);
    }
}

internal static class SettingsStrings
{
    public static readonly StringEntry[] All =
    [
        new("gui.settings.pause", "表示を一時停止する", "Pause display"),
        new("gui.settings.language", "表示言語", "Language"),
        new("gui.settings.theme", "テーマ", "Theme"),
        new("gui.settings.theme.system", "Windows の設定に合わせる", "Follow Windows"),
        new("gui.settings.theme.light", "ライト", "Light"),
        new("gui.settings.theme.dark", "ダーク", "Dark"),
        new("gui.settings.textsize", "文字サイズ", "Text size"),
        new("gui.settings.textsize.small", "小（密度が高い）", "Small (dense)"),
        new("gui.settings.textsize.normal", "標準", "Normal"),
        new("gui.settings.textsize.large", "大", "Large"),
        new("gui.settings.textsize.tip", "画面全体の文字の大きさです。表と詳細欄も一緒に変わります", "The size of the text everywhere. Tables and detail panes follow"),
        new("gui.settings.netunit", "ネットワークの単位", "Network unit"),
        new("gui.settings.netunit.tip", "ネットワークの速さの書き方です。「自動」は大きさに合わせて単位が変わり、「固定」はいつも同じ単位にそろえます。プロセス・パフォーマンス・概要のすべてに効きます", "How network speeds are written. Auto changes the unit to fit the size; fixed always uses the same unit. It applies to Processes, Performance and Overview"),
        new("gui.settings.netmeter.autostart", "起動時に通信量の計測を始める（管理者の確認が出ます）", "Start measuring network traffic when the app opens (asks for administrator permission)"),
        new("gui.settings.netmeter.autostart.tip", "オンにすると、PCミエルを開くたびに Windows の管理者の確認が出て、許可するとプロセスごとの通信量が計測されます。オフのままなら、プロセス画面の「通信量を計測」を押したときだけ計測します", "When on, Windows asks for administrator permission each time PC Mieru opens, and if you allow it, traffic is measured per process. When off, it is measured only after you press Measure network on the Processes page"),
        new("gui.admin.hint.net", "管理者で起動すると、計測のたびの Windows の確認（UAC）が出なくなります", "When started as administrator, Windows no longer asks (UAC) each time you measure"),
        new("gui.admin.hint.disk", "管理者で起動すると読める場合があります", "May be readable when started as administrator"),
        new("gui.settings.admin.always", "常に管理者で起動する（起動のたびに Windows の確認が出ます）", "Always start as administrator (Windows asks each time it starts)"),
        new("gui.settings.admin.always.tip", "オンにすると、通常の権限で開いたときに PCミエル自身が管理者として開き直します。起動のたびに Windows の確認（UAC）が 1 回出ます。「いいえ」を選ぶと、通常の権限のまま開きます。元に戻すにはチェックを外します。次回の起動から効きます", "When on, PC Mieru that was opened with normal rights opens itself again as administrator. Windows (UAC) asks once each time it starts; if you answer No, it opens with normal rights. Uncheck to go back. It takes effect from the next start"),
        new("gui.settings.admin.list", "管理者で起動すると増える項目\n・プロセスごとの通信量（計測のたびの確認が要らなくなります）\n・通常の権限では読めなかったディスクの健康状態（SMART）が、読める場合があります\n・プロセス・サービス・スタートアップの操作（その都度の確認が要らなくなります）\n管理者で開いている間は、自動更新と、更新が途中で止まったときの回復はできません。メモリのタイミングや CPU パッケージ・コアの温度など、ドライバが要るものは管理者でも読めません", "What you get when started as administrator\n- Network traffic per process (no prompt each time you measure)\n- The health (SMART) of disks that normal rights could not read may become readable\n- Actions on processes, services and startup items (no prompt each time)\nWhile it is open as administrator, automatic update and the recovery of an interrupted update are not available. Anything that needs a driver, such as memory timings or CPU package and core temperatures, is not readable even as administrator"),
        new("gui.settings.ontop", "常に最前面に表示", "Always on top"),
        new("gui.settings.ontop.tip", "ほかのウィンドウの前に出したままにします", "Keeps this window in front of the others"),
        // The sign-in setting (DESIGN-C 3 item 5). "Parts Life" is the product's own name; the status lines say why the box is not simply on or off.
        new("gui.settings.partylogon", "ログオン時にパーツぐらしを起動", "Start Parts Life at sign-in"),
        new("gui.settings.partylogon.tip", "Windows にサインインしたときに、パーツぐらしを自動で開きます。オフにすると登録を消します", "Opens Parts Life by itself when you sign in to Windows. Turning it off removes the entry"),
        new("gui.settings.partylogon.disabled", "Windows の設定で無効になっています。チェックを入れると、ログオン時に起動するよう戻します", "It is turned off in Windows settings. Tick the box to start it at sign-in again"),
        new("gui.settings.partylogon.other", "別の場所のパーツぐらしが登録されています。チェックを入れると、こちらに置き換えます", "A Parts Life in another folder is registered. Tick the box to use this one instead"),
        new("gui.settings.partylogon.unknown", "ログオンの設定を読めませんでした。ほかのページを開いてから戻ると、もう一度読みます", "Could not read the sign-in setting. Open another page and come back to try again"),
        new("gui.settings.partylogon.failed", "ログオンの設定を変えられませんでした", "Could not change the sign-in setting"),
        new("gui.settings.partylogon.check", "ログオン設定の復元を確認してください", "Please check the sign-in setting"),
        // Ticking the box while the old Parts Life still starts at sign-in switches that start over (never two starts): how it ended.
        new("gui.settings.partylogon.switched", "切り替えました。次のログオンから、旧パーツぐらしの代わりにこちらが起動します", "Switched: from your next sign-in, this one starts instead of the old Parts Life"),
        new("gui.settings.partylogon.notswitched", "切り替えられませんでした。ログオン時は旧パーツぐらしのままです。チェックを入れると、もう一度試します", "Could not switch; the old Parts Life still starts at sign-in. Tick the box to try again"),
        new("gui.settings.about", "PCミエル {version}", "PC Mieru {version}"),
        // A quiet button under the version line. It opens the page in the default browser only when pressed; the app sends nothing.
        new("gui.settings.support", "開発を支援する（Ko-fi）", "Support development (Ko-fi)"),
        new("gui.settings.support.tip", "Ko-fi のページを既定のブラウザーで開きます。", "Opens the Ko-fi page in your default browser."),
        // The one exception to "sends nothing" is the update check (DESIGN-B 4): it asks GitHub whether a new version exists, and only when it is switched on.
        new(
            "gui.settings.privacy",
            "集めた情報は、このアプリからどこにも送りません。診断レポートは、コピーや保存をしたときだけ外に出ます。ただし、更新の確認を「自動」か「知らせるだけ」にしたときは、新しい版が出ていないかを GitHub に問い合わせます。送るのはアプリの名前と版だけで、このPCの情報や測定値は送りません。問い合わせは 1 日に 1 回ほどで、GitHub にはこのPCの IP アドレスが分かります。新しい版があるときは、確かめるための小さなファイル（SHA256.txt とマニフェスト）も GitHub から受け取ります。",
            "Nothing this app collects is sent anywhere. A diagnostic report leaves the app only when you copy or save it. The one exception is the update check: when it is set to Automatic or Notify only, the app asks GitHub whether a new version is out. It sends only the app name and version, nothing about this PC and no measurements. It asks about once a day, and GitHub sees this PC's IP address. When a newer version exists, two small files used to verify it (SHA256.txt and the manifest) are also fetched from GitHub."),
    ];
}
