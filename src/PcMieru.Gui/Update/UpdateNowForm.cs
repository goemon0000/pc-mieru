using System.Globalization;
using PcMieru.Update.Feed;

namespace PcMieru.Gui;

/// <summary>
/// What an entry that shows a window before the main window exists (the start-up apply, the update helper) needs first: the strings, the language, and WinForms' own start-up (once: asking for it again after a
/// window was made throws). Program.Main calls the same method, so a start that falls through to the normal window never initializes twice.
/// </summary>
internal static class UiBootstrap
{
    private static bool _initialized;

    public static void Prepare(Language language)
    {
        Strings.Register(GuiStrings.All);
        Strings.Current = language;
        EnsureInitialized();
    }

    public static void EnsureInitialized()
    {
        if (!_initialized)
        {
            _initialized = true;
            ApplicationConfiguration.Initialize();
        }
    }
}

/// <summary>
/// The small borderless window of the update entries: one sentence about what is going on, a bar, and (the helper before the hand-off) a cancel button. It is the same window for "switching to version X" at
/// start-up and for the helper's steps, so a start that must apply an update does not look frozen. Plain system colours, no settings read, nothing written. Safe to call from any thread.
/// </summary>
internal sealed class UpdateNowForm : Form, IUpdateNowView
{
    private readonly Label _text = new() { Name = "updateNowText", AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 8) };
    private readonly ProgressBar _bar = new() { Name = "updateNowBar", Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30, Dock = DockStyle.Top, Height = 8, Margin = new Padding(0, 0, 0, 8) };
    private readonly Button _cancel = new() { Name = "updateNowCancel", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly CancellationTokenSource _cancelled = new();
    private bool _cancelOff;
    private bool _finished;

    public UpdateNowForm(bool withCancel = false)
    {
        Name = "UpdateNowForm";
        Text = Strings.Get("core.app.name");
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        Padding = new Padding(1);

        var inner = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(20, 16, 20, 16),
            MinimumSize = new Size(360, 0),
            BackColor = SystemColors.Window,
        };
        inner.Controls.Add(_text);
        inner.Controls.Add(_bar);
        _bar.Width = 360;
        if (withCancel)
        {
            _cancel.Text = Strings.Get("gui.update.cancel.button");
            _cancel.Click += (_, _) => Cancel();
            inner.Controls.Add(_cancel);
        }

        Controls.Add(inner);
        Paint += static (sender, e) =>
        {
            var form = (Form)sender!;
            ControlPaint.DrawBorder(e.Graphics, form.ClientRectangle, SystemColors.ControlDark, ButtonBorderStyle.Solid);
        };
    }

    public CancellationToken Cancelled => _cancelled.Token;

    /// <summary>The owner's end of the window. Only this closes it: Form.Close() carries <see cref="CloseReason.UserClosing"/> too, so the reason alone cannot tell the owner from the person.</summary>
    public void Finish()
    {
        _finished = true;
        Close();
    }

    /// <summary>
    /// The person closing the window (Alt+F4, the taskbar) is the cancel button: the update is given up, the window stays until the helper ends it. Letting it close would end the message loop with the outcome
    /// still undecided, and the entry would go on to a second window or a hand-off nobody sees.
    /// </summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_finished && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Cancel();
        }

        base.OnFormClosing(e);
    }

    public void NoMoreCancel()
    {
        _cancelOff = true;
        OnUi(() => _cancel.Enabled = false);
    }

    public void Say(UpdateNowStep step, string? version = null, long bytes = 0, long total = 0, StageSource source = StageSource.Full, bool fellBack = false)
    {
        var versionText = version ?? string.Empty;
        var shown = AppVersion.TryParse(versionText, out var parsed) ? parsed : (AppVersion?)null;
        var text = step switch
        {
            UpdateNowStep.Waiting => Strings.Get("gui.update.helper.waiting"),
            UpdateNowStep.ParentOpen => Strings.Get("gui.update.helper.parentopen"),
            UpdateNowStep.Checking => Strings.Get("gui.update.state.checking"),
            UpdateNowStep.Downloading => UpdateText.Downloading(new UpdateView(UpdatePhase.Downloading, bytes, total, shown, Source: source, FellBack: fellBack)),
            UpdateNowStep.Verifying => UpdateText.Verifying(new UpdateView(UpdatePhase.Verifying, bytes, total, shown, Source: source, FellBack: fellBack)),
            _ => Strings.Format("gui.update.state.startupapply", Fmt.Dict(("version", versionText))),
        };
        OnUi(() =>
        {
            _text.Text = text;
            if (step == UpdateNowStep.Downloading && total > 0)
            {
                _bar.Style = ProgressBarStyle.Continuous;
                _bar.Value = Math.Clamp(UpdateText.Percent(bytes, total), 0, 100);
            }
            else
            {
                _bar.Style = ProgressBarStyle.Marquee;
            }
        });
    }

    private void Cancel()
    {
        if (!_cancelOff)
        {
            _cancel.Enabled = false;
            _cancelled.Cancel();
        }
    }

    private void OnUi(Action action)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (!IsHandleCreated)
        {
            action();
            return;
        }

        try
        {
            if (InvokeRequired)
            {
                BeginInvoke(action);
            }
            else
            {
                action();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // the window ended while the work was reporting: nothing is left to draw
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cancelled.Dispose();
        }

        base.Dispose(disposing);
    }
}
