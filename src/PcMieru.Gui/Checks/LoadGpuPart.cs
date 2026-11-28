using PcMieru.Checks;

namespace PcMieru.Gui;

/// <summary>
/// The window's way to the GPU check (DESIGN-D 4.1): what makes the cards listable. It exists only when the GPU gate is open
/// (<see cref="CheckFeatures.GpuLoadOpen"/>; a test assembly may pass another value to <see cref="CheckComposition"/>), and the source of the cards is
/// made the first time somebody asks, on a thread of its own, never while the page is built.
/// </summary>
internal sealed class GpuOffer(Func<IGpuPickerSource> factory)
{
    private readonly Lazy<IGpuPickerSource> _source = new(factory, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>How long the window waits for the list of cards (NVML and DXGI calls that may never return) before it goes back to not having asked. A test shortens it.</summary>
    public TimeSpan AskBound { get; init; } = TimeSpan.FromSeconds(5);

    public IGpuPickerSource Source => _source.Value;
}

/// <summary>
/// What the load tab adds when the GPU check is offered: the GPU kind button, the cards to pick from (shown whenever the listing gives two or more;
/// one card is chosen and named; none, or a refusal, leaves the button and refuses the start with the reason in words) and the line that says so.
/// The tab never makes this when the GPU is not offered, so a closed build has none of these controls.
/// </summary>
internal sealed class LoadGpuPart
{
    private enum Phase
    {
        NotAsked,
        Asking,
        Known,
    }

    private readonly GpuOffer _offer;
    private readonly Action _changed;
    private readonly ToggleButton _kind = new() { Name = "checksLoadGpu" };
    private readonly FlowLayoutPanel _panel = new() { Name = "checksLoadGpuPanel", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Top, Visible = false };
    private readonly Label _caption = new() { Name = "checksLoadGpuCaption", AutoSize = true };
    private readonly FlowLayoutPanel _cards = new() { Name = "checksLoadGpuCards", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
    private readonly Label _single = new() { Name = "checksLoadGpuDevice", AutoSize = true, Visible = false };
    private readonly ToneLabel _note = new() { Name = "checksLoadGpuNote", AutoSize = true };
    private readonly List<(GpuDeviceChoice Device, ToggleButton Card)> _items = [];
    private readonly Func<int, int> _px;
    private readonly Action<Control>? _themed;
    private Phase _phase;
    private GpuDeviceListing? _listing;
    private string? _chosen;
    private int _generation;
    private bool _locked;
    private bool _refused;

    public LoadGpuPart(GpuOffer offer, Func<int, int> px, Action changed, Action<Control>? themed = null)
    {
        _offer = offer;
        _px = px;
        _themed = themed;
        _changed = changed;
        _caption.Margin = new Padding(0, px(6), px(8), 0);
        _single.Margin = new Padding(0, px(6), px(12), 0);
        _note.Margin = new Padding(px(8), px(6), 0, 0);
        _note.SetTone(CellTone.Dim);
        _cards.Margin = new Padding(0);
        _cards.AccessibleRole = AccessibleRole.Grouping;
        _panel.Padding = new Padding(px(12), 0, px(12), px(6));
        _panel.Controls.Add(_caption);
        _panel.Controls.Add(_cards);
        _panel.Controls.Add(_single);
        _panel.Controls.Add(_note);
        _kind.Margin = new Padding(0, 0, px(4), 0);
        _kind.Padding = new Padding(px(6), 0, px(6), 0);
        _kind.MinimumSize = new Size(0, px(30));
    }

    internal ToggleButton Button => _kind;

    internal Control Panel => _panel;

    internal IReadOnlyList<ToggleButton> Cards => [.. _items.Select(static i => i.Card)];

    /// <summary>The name that stands for the one card there is (empty when there are none or several).</summary>
    internal string SingleText { get; private set; } = string.Empty;

    internal string NoteText => _note.Text;

    internal CellTone NoteTone => _note.Tone;

    /// <summary>The adapter ID the next request carries (null: none chosen, or no card).</summary>
    internal string? Chosen => _chosen;

    /// <summary>Where the card with this adapter ID sits (its PCI location, as the picker shows it), or null when it is not in the listing or has none. Never written to the history.</summary>
    internal string? LocationOf(string adapterId) =>
        _listing?.Devices.FirstOrDefault(d => d.AdapterId == adapterId)?.Location is { Length: > 0 } where ? where : null;

    internal bool Listed => _phase == Phase.Known;

    internal bool Asking => _phase == Phase.Asking;

    /// <summary>The start can be pressed: the cards are known, and one is chosen or there is none to choose (that start is the refusal).</summary>
    internal bool CanStart => _phase == Phase.Known && _listing is { } listing && (listing.Devices.Count == 0 || _chosen is not null);

    internal void ShowSelected(bool selected)
    {
        _kind.Checked = selected;
        _panel.Visible = selected;
    }

    internal void SetLocked(bool locked)
    {
        _locked = locked;
        _kind.Enabled = !locked;
        foreach (var (_, card) in _items)
        {
            card.Enabled = !locked;
        }
    }

    internal void ApplyLanguage()
    {
        _kind.Text = CheckFormat.KindName(CheckKind.Gpu);
        _caption.Text = Strings.Get("gui.chk.gpu.caption");
        _panel.AccessibleName = Strings.Get("gui.chk.gpu.caption");
        _cards.AccessibleName = Strings.Get("gui.chk.gpu.caption");
        Render();
    }

    /// <summary>The GPU kind was picked (or the tab shown again): the cards are listed again, off the UI thread, unless a run is going.</summary>
    internal void Ask()
    {
        if (_locked || _phase == Phase.Asking)
        {
            return;
        }

        _phase = Phase.Asking;
        _refused = false;
        var generation = ++_generation;
        var context = SynchronizationContext.Current;
        var list = Task.Run(() => ListSafely(_offer));
        _ = Task.WhenAny(list, Task.Delay(_offer.AskBound)).ContinueWith(
            _ =>
            {
                if (list.IsCompletedSuccessfully)
                {
                    Deliver(context, generation, list.Result);
                }
                else
                {
                    GiveUp(context, generation);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        Render();
    }

    internal void AskIfNew()
    {
        if (_phase == Phase.NotAsked)
        {
            Ask();
        }
    }

    /// <summary>
    /// The start was pressed. True: it goes no further (the cards are not known yet, or there is none to run on) and the line says why.
    /// </summary>
    internal bool RefuseStart()
    {
        if (_phase != Phase.Known)
        {
            AskIfNew();
            return true;
        }

        if (_listing is { Devices.Count: 0 })
        {
            _refused = true;
            Render();
            return true;
        }

        return _chosen is null;
    }

    internal CheckRequest? BuildRequest(TimeSpan duration) =>
        _chosen is { } adapter ? new CheckRequest(CheckKind.Gpu, duration, GpuAdapter: adapter) : null;

    private static GpuDeviceListing ListSafely(GpuOffer offer)
    {
        try
        {
            return offer.Source.List();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new GpuDeviceListing([], CheckEvidenceCode.GpuTargetUnavailable);
        }
    }

    // The list did not come back in time: the window is not left "asking" for good. It goes back to not having asked (the next press asks again), and
    // an answer that comes late is dropped, because the generation has moved on.
    private void GiveUp(SynchronizationContext? context, int generation)
    {
        Post(context, () =>
        {
            if (generation != _generation || _panel.IsDisposed || _phase != Phase.Asking)
            {
                return;
            }

            _generation++;
            _phase = Phase.NotAsked;
            Render();
            _changed();
        });
    }

    // The answer is applied on the window's thread, always: through the context that asked, or, when there was none, through the control. With neither
    // (no handle yet, or the window is gone) it is dropped, never applied on the worker thread that happens to hold it.
    private void Post(SynchronizationContext? context, Action apply)
    {
        try
        {
            if (context is not null)
            {
                context.Post(static state => ((Action)state!)(), apply);
            }
            else if (_panel.IsHandleCreated && !_panel.IsDisposed)
            {
                _panel.BeginInvoke(apply);
            }
        }
        catch (Exception)
        {
            // The window is gone: nobody is left to draw the cards.
        }
    }

    private void Deliver(SynchronizationContext? context, int generation, GpuDeviceListing listing)
    {
        void Apply()
        {
            if (generation != _generation || _panel.IsDisposed)
            {
                return;
            }

            _listing = listing;
            _phase = Phase.Known;
            if (_chosen is null || !listing.Devices.Any(d => d.AdapterId == _chosen))
            {
                _chosen = listing.Devices.Count == 1 ? listing.Devices[0].AdapterId : null;
            }

            Render();
            _changed();
        }

        Post(context, Apply);
    }

    private void Render()
    {
        foreach (var (_, card) in _items)
        {
            _cards.Controls.Remove(card);
            card.Dispose();
        }

        _items.Clear();
        var devices = _listing?.Devices ?? [];
        var many = _phase == Phase.Known && devices.Count >= 2;
        _cards.Visible = many;
        var single = _phase == Phase.Known && devices.Count == 1;
        _single.Visible = single;
        SingleText = single ? Label(devices[0]) : string.Empty;
        _single.Text = SingleText;

        if (many)
        {
            for (var i = 0; i < devices.Count; i++)
            {
                var device = devices[i];
                var card = new ToggleButton
                {
                    Name = "checksLoadGpuCard." + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Text = Label(device),
                    Checked = device.AdapterId == _chosen,
                    Enabled = !_locked,
                    Margin = new Padding(0, 0, _px(4), 0),
                    Padding = new Padding(_px(6), 0, _px(6), 0),
                    MinimumSize = new Size(0, _px(30)),
                    TabIndex = i,
                };
                card.AccessibleName = card.Text;
                card.Click += (_, _) => Choose(device.AdapterId);
                _items.Add((device, card));
                _cards.Controls.Add(card);
                // The cards are made after the window was painted with the theme: they take it here, or the chosen one would not look chosen.
                _themed?.Invoke(card);
            }
        }

        var (text, tone) = NoteFor(devices);
        _note.Text = text;
        _note.SetTone(tone);
    }

    private (string Text, CellTone Tone) NoteFor(IReadOnlyList<GpuDeviceChoice> devices)
    {
        if (_phase == Phase.Asking)
        {
            return (Strings.Get("gui.chk.gpu.listing"), CellTone.Dim);
        }

        if (_phase != Phase.Known || _listing is not { } listing)
        {
            return (string.Empty, CellTone.Dim);
        }

        if (devices.Count == 0)
        {
            return (CheckFormat.EvidenceCodeText(listing.Refusal ?? CheckEvidenceCode.GpuTargetUnavailable), _refused ? CellTone.Accent : CellTone.Dim);
        }

        return devices.Count >= 2 && _chosen is null ? (Strings.Get("gui.chk.gpu.choose"), CellTone.Accent) : (string.Empty, CellTone.Dim);
    }

    private static string Label(GpuDeviceChoice device) => device.Location is { Length: > 0 } where ? device.Name + " (" + where + ")" : device.Name;

    internal void Choose(string adapterId)
    {
        if (_locked || _chosen == adapterId)
        {
            Render();
            return;
        }

        _chosen = adapterId;
        Render();
        _changed();
    }
}
