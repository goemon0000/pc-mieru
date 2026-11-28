using PcMieru.Checks;

namespace PcMieru.Gui;

/// <summary>
/// The load check: it puts a load on the CPU or on the memory for 30 seconds, 2 minutes or 5 minutes and judges whether the PC ran it
/// steadily. While it runs the tab shows how far it is, the rate it measures right now with its unit, and a stop button.
/// What is chosen is locked while any check runs.
/// When the GPU check is offered (<see cref="CheckController.Gpu"/> is set; the product does that only when the release gate is open) the tab also
/// has a GPU kind, the cards to pick from and the reason a start is refused. When it is not offered none of those controls is created.
/// </summary>
internal sealed class LoadCheckTab : RunCheckTab
{
    /// <summary>The lengths the request may name, in seconds (the same list as <see cref="CheckRequest.AllowedDurations"/>).</summary>
    internal static readonly int[] DurationSeconds = [30, 120, 300];

    private readonly Label _kindLabel = new() { AutoSize = true, Name = "checksLoadKindLabel" };
    private readonly ToggleButton _cpu = new() { Name = "checksLoadCpu" };
    private readonly ToggleButton _memory = new() { Name = "checksLoadMemory" };
    private readonly LoadGpuPart? _gpu;
    private readonly FlowLayoutPanel _kinds = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Name = "checksLoadKinds" };
    private readonly Label _durationLabel = new() { AutoSize = true, Name = "checksLoadDurationLabel" };
    private readonly ComboBox _duration = new() { DropDownStyle = ComboBoxStyle.DropDownList, Name = "checksLoadDuration" };
    private readonly TableLayoutPanel _strip = new() { Name = "checksLoadStrip", Visible = false };
    private readonly CheckProgressBar _bar = new() { Name = "checksLoadBar" };
    private readonly Label _elapsed = new() { AutoSize = true, Name = "checksLoadElapsed" };
    private readonly ToneLabel _rate = new() { AutoSize = true, Name = "checksLoadRate" };
    private readonly Dictionary<Guid, string> _places = [];
    private CheckKind _kind = CheckKind.Cpu;

    public LoadCheckTab(CheckController controller, Func<int, int> px, Action<Control>? themed = null)
        : base(controller, px, "checksLoad", controller.Gpu is null ? "gui.chk.load.intro" : "gui.chk.load.intro.gpu")
    {
        _gpu = controller.Gpu is { } offer ? new LoadGpuPart(offer, px, RefreshState, themed) : null;
        _cpu.Click += (_, _) => SelectKind(CheckKind.Cpu);
        _memory.Click += (_, _) => SelectKind(CheckKind.Memory);
        _gpu?.Button.Click += (_, _) => SelectKind(CheckKind.Gpu);
        _duration.Width = Px(110);
        Grid.PlaceOf = id => _places.GetValueOrDefault(id);
        _rate.SetTone(CellTone.Dim);
        List<ToggleButton> toggles = [_cpu, _memory];
        if (_gpu is not null)
        {
            toggles.Add(_gpu.Button);
        }

        foreach (var toggle in toggles)
        {
            toggle.Margin = new Padding(0, 0, Px(4), 0);
            toggle.Padding = new Padding(Px(6), 0, Px(6), 0);
            toggle.MinimumSize = new Size(0, Px(30));
            _kinds.Controls.Add(toggle);
        }

        _kinds.Margin = new Padding(0);
        _kinds.AccessibleRole = AccessibleRole.Grouping;
        _cpu.TabIndex = 0;
        _memory.TabIndex = 1;
        if (_gpu is not null)
        {
            _gpu.Button.TabIndex = 2;
        }

        _duration.TabIndex = 3;
        StartButton.TabIndex = 4;
        StopButton.TabIndex = 5;
        Grid.TabIndex = 6;

        var pad = Px(12);
        _bar.Dock = DockStyle.Fill;
        _bar.Margin = new Padding(0, Px(4), pad, Px(4));
        _bar.Height = Px(12);
        _elapsed.Margin = new Padding(0, 0, pad, 0);
        _elapsed.Anchor = AnchorStyles.Left;
        _rate.Anchor = AnchorStyles.Left;
        _strip.Dock = DockStyle.Top;
        _strip.AutoSize = true;
        _strip.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _strip.ColumnCount = 3;
        _strip.RowCount = 1;
        _strip.Padding = new Padding(pad, 0, pad, pad / 2);
        _strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _strip.Controls.Add(_bar, 0, 0);
        _strip.Controls.Add(_elapsed, 1, 0);
        _strip.Controls.Add(_rate, 2, 0);

        Control[] between = _gpu is null ? [_strip] : [_gpu.Panel, _strip];
        Compose([_kindLabel, _kinds, _durationLabel, _duration, StartButton, StopButton], [], between);
        FillDurations(DurationSeconds[0]);
        ShowKind();
        ApplyLanguage();
    }

    internal ToggleButton CpuButton => _cpu;

    internal ToggleButton MemoryButton => _memory;

    /// <summary>The GPU kind and its picker. Null when the GPU check is not offered: then none of its controls exists.</summary>
    internal LoadGpuPart? GpuPart => _gpu;

    internal ComboBox Duration => _duration;

    internal Control Strip => _strip;

    /// <summary>True while a load is going and the progress strip is on show (what the tab decided; a hidden window's Visible says nothing).</summary>
    internal bool ProgressShown { get; private set; }

    internal CheckProgressBar Bar => _bar;

    internal Label ElapsedLabel => _elapsed;

    internal ToneLabel RateLabel => _rate;

    /// <summary>A toggle, pressed (a test presses it without a window that could take the click). Refused while a check runs, like the toggle itself.</summary>
    internal void PressKind(CheckKind kind) => SelectKind(kind);

    /// <summary>The kind the toggles are on now (CPU, memory or, when offered, GPU).</summary>
    internal CheckKind SelectedKind => _kind;

    /// <summary>The seconds the selector is on now.</summary>
    internal int Seconds => _duration.SelectedIndex >= 0 ? DurationSeconds[_duration.SelectedIndex] : DurationSeconds[0];

    protected override CheckKind CurrentKind => _kind;

    protected override string StartKey => "gui.chk.load.start";

    // In GPU mode the intro also says when the check does not start and when it stops (the temperature limits are not a surprise after the press).
    protected override string IntroText =>
        _kind == CheckKind.Gpu && _gpu is not null
            ? Strings.Format("gui.chk.load.intro.join", Fmt.Dict(("first", Strings.Get("gui.chk.load.intro.gpu")), ("second", Strings.Get("gui.chk.load.intro.gpu.limits"))))
            : base.IntroText;

    protected override bool CanStart => _kind != CheckKind.Gpu || (_gpu?.CanStart ?? false);

    protected override CheckRequest? BuildRequest() =>
        _kind == CheckKind.Gpu ? _gpu?.BuildRequest(TimeSpan.FromSeconds(Seconds)) : new(_kind, TimeSpan.FromSeconds(Seconds));

    protected override void StartClicked()
    {
        if (_kind == CheckKind.Gpu && (_gpu is null || _gpu.RefuseStart()))
        {
            // Nothing is started: there is no card to run on (the line says why), or the cards are still being listed.
            RefreshState();
            return;
        }

        base.StartClicked();
    }

    protected override void LanguageApplied()
    {
        _kindLabel.Text = Strings.Get("gui.chk.load.kind");
        _durationLabel.Text = Strings.Get("gui.chk.load.duration");
        _cpu.Text = CheckFormat.KindName(CheckKind.Cpu);
        _memory.Text = CheckFormat.KindName(CheckKind.Memory);
        _gpu?.ApplyLanguage();
        _duration.AccessibleName = Strings.Get("gui.chk.load.duration");
        _kinds.AccessibleName = Strings.Get("gui.chk.load.kind");
        _bar.AccessibleName = Strings.Get("gui.chk.load.duration");
        FillDurations(Seconds);
    }

    protected override void StateRefreshed(CheckKindState state)
    {
        var active = Controller.Active;
        var busy = active is not null;
        var loading = active is CheckKind.Cpu or CheckKind.Memory || (active is CheckKind.Gpu && _gpu is not null);
        if (active is { } load && load is CheckKind.Cpu or CheckKind.Memory or CheckKind.Gpu && load != _kind && (load != CheckKind.Gpu || _gpu is not null))
        {
            // The load that is going is the one the tab shows, whatever the toggles said before.
            _kind = load;
            ShowKind();
        }

        RememberPlace(state);
        _cpu.Enabled = !busy;
        _memory.Enabled = !busy;
        _gpu?.SetLocked(busy);
        _duration.Enabled = !busy;

        ProgressShown = loading;
        _strip.Visible = loading;
        if (loading)
        {
            var progress = Controller.Progress;
            _bar.SetFraction(CheckFormat.Fraction(progress));
            if (active == CheckKind.Gpu)
            {
                ShowGpuProgress(progress, state.State == CheckRunState.Stopping);
            }
            else
            {
                _elapsed.Text = progress is null ? Strings.Get("gui.chk.load.stage.collecting") : CheckFormat.ProgressText(progress);
                _rate.Text = CheckFormat.RateText(progress);
            }
        }
        else
        {
            _bar.SetFraction(null);
            _elapsed.Text = string.Empty;
            _rate.Text = string.Empty;
        }
    }

    // DESIGN-D 4.1: "reading" while the card is matched and the start temperature is read, the rate of the last second while loading (blank during the
    // calibration, when there is none yet), and "stopping" from the stop request until the run has ended.
    private void ShowGpuProgress(CheckProgress? progress, bool stopping)
    {
        if (stopping)
        {
            _elapsed.Text = Strings.Get("gui.chk.load.stage.stopping");
            _rate.Text = string.Empty;
        }
        else if (progress is null || progress.Stage is CheckStage.Starting or CheckStage.Collecting)
        {
            _elapsed.Text = Strings.Get("gui.chk.load.stage.gpu_collecting");
            _rate.Text = string.Empty;
        }
        else
        {
            _elapsed.Text = CheckFormat.ProgressText(progress);
            _rate.Text = CheckFormat.RateText(progress);
        }
    }

    private void SelectKind(CheckKind kind)
    {
        if (Controller.IsBusy || _kind == kind || (kind == CheckKind.Gpu && _gpu is null))
        {
            ShowKind();
            return;
        }

        _kind = kind;
        ShowKind();
        if (kind == CheckKind.Gpu)
        {
            _gpu?.Ask();
        }

        RefreshState();
    }

    private void ShowKind()
    {
        _cpu.Checked = _kind == CheckKind.Cpu;
        _memory.Checked = _kind == CheckKind.Memory;
        _gpu?.ShowSelected(_kind == CheckKind.Gpu);
        IntroLabel.Text = IntroText;
    }

    // The card a finished GPU run used, by that run's ID: only the state when the run is over names it (while a run goes again, Request is the new run's and Run is still the old result).
    private void RememberPlace(CheckKindState state)
    {
        if (state.State is CheckRunState.Running or CheckRunState.Stopping
            || CheckFormat.DisplayResult(state.Run) is not { Kind: CheckKind.Gpu } result
            || state.Request?.GpuAdapter is not { } adapter
            || _places.ContainsKey(result.RunId)
            || _gpu?.LocationOf(adapter) is not { } where)
        {
            return;
        }

        _places[result.RunId] = where;
        Grid.Reload();
    }

    private void FillDurations(int select)
    {
        _duration.BeginUpdate();
        _duration.Items.Clear();
        foreach (var seconds in DurationSeconds)
        {
            _duration.Items.Add(Strings.Get("gui.chk.load.dur." + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        var index = Array.IndexOf(DurationSeconds, select);
        _duration.SelectedIndex = index >= 0 ? index : 0;
        _duration.EndUpdate();
    }
}
