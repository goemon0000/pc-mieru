using System.Reflection;
using PcMieru.Core.Siblings;
using PcMieru.Checks.Build;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The main window in one language, theme and DPI, in the way of the smoke run: shown at (-24000, -24000) without being activated (never in front of anyone, never in the task bar),
/// with sample data (no real machine is read), and with the sign-in setting and the Parts Life launcher on stand-ins. For the pseudo-locale walk
/// (<see cref="PseudoLocaleLayoutTests"/>).
/// </summary>
internal sealed class QpsRig : IDisposable
{
    private const int WmDpiChanged = 0x02E0;
    private static readonly IntPtr PerMonitorV2 = new(-4);

    private readonly IDisposable _locale;
    private readonly PcMieruServices _services;
    private readonly SnapshotPump _pump;
    private readonly IntPtr _awareness;
    private readonly FieldInfo? _processAwareField;
    private readonly object? _processAware;

    public QpsRig(Language language, ThemeMode theme, int dpiPercent)
    {
        // The test host is not DPI aware, and WinForms rescales a window on WM_DPICHANGED only on a thread that is: the window is made on a per-monitor-v2 thread.
        _awareness = SetThreadDpiAwarenessContext(PerMonitorV2);
        _processAwareField = Type.GetType("System.Windows.Forms.ScaleHelper, System.Windows.Forms.Primitives")?.GetField("s_processPerMonitorAware", BindingFlags.Static | BindingFlags.NonPublic);
        _processAware = _processAwareField?.GetValue(null);
        // WinForms looks once per process whether it is per-monitor aware (from the thread that makes the first window) and rescales a window on WM_DPICHANGED only if it was: when an earlier test made
        // a window first, on a thread that was not, the message is ignored for good. It is set for this run and put back at the end.
        _processAwareField?.SetValue(null, true);
        _locale = Harness.Locale(language);
        _services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        _pump = new SnapshotPump(_services);
        Theme = new ThemeService(theme);
        Context = new GuiContext(_services, _pump, Theme, new GuiSettings());
        SmokeRun.Prepare(Context);
        Context.SetLanguage(language);
        Dialogs.AutoAnswer = false;
        Form = new MainForm(Context) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000) };
        Form.PreventActivation();
        Form.Show();
        Assert.True(Ui.PumpUntil(() => Form.IsHandleCreated && Form.Visible));
        if (dpiPercent != 100)
        {
            EmulateDpi(Form, 96 * dpiPercent / 100);
            Assert.True(96 * dpiPercent / 100 == Form.DeviceDpi, $"the window did not take {96 * dpiPercent / 100} dpi: it has {Form.DeviceDpi} (window {GetDpiForWindow(Form.Handle)}, thread context before {_awareness}, now {GetThreadDpiAwarenessContext()}, per-monitor-v2 thread {AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), PerMonitorV2)})");
        }
    }

    /// <summary>The smallest window the user can make (the minimum size of the window, in the pixels of this DPI): the least room every text has.</summary>
    public void Shrink()
    {
        Form.Size = Form.MinimumSize;
        Ui.Settle(() => Form.Size.ToString());
        Assert.Equal(Form.MinimumSize, Form.Size);
    }

    public GuiContext Context { get; }

    public ThemeService Theme { get; }

    public MainForm Form { get; }

    /// <summary>The message Windows sends a window that moves to a denser monitor; the window keeps its place and grows by the factor, up to the work area.</summary>
    public static void EmulateDpi(Form window, int target)
    {
        var scale = (double)target / window.DeviceDpi;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        var rect = new NativeRect
        {
            Left = window.Left,
            Top = window.Top,
            Right = window.Left + Math.Min((int)(window.Width * scale), area.Width),
            Bottom = window.Top + Math.Min((int)(window.Height * scale), area.Height),
        };
        var memory = Marshal.AllocHGlobal(Marshal.SizeOf<NativeRect>());
        try
        {
            Marshal.StructureToPtr(rect, memory, false);
            SendMessage(window.Handle, WmDpiChanged, (IntPtr)((target << 16) | target), memory);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }

        Ui.Settle(() => window.DeviceDpi + "|" + window.Size);
    }

    /// <summary>
    /// The window painted once (PrintWindow asks the compositor for the real content, which works off screen where a paint message would not come), with the text
    /// the custom-drawn parts hand to the screen collected. What came back is what did not fit its rectangle.
    /// </summary>
    public static DrawnTextTrace Paint(Form window)
    {
        var trace = new DrawnTextTrace();
        DrawnText.Trace = trace;
        try
        {
            using var picture = new Bitmap(Math.Max(window.Width, 1), Math.Max(window.Height, 1), PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(picture);
            var dc = g.GetHdc();
            try
            {
                PrintWindow(window.Handle, dc, 2);
            }
            finally
            {
                g.ReleaseHdc(dc);
            }
        }
        finally
        {
            DrawnText.Trace = null;
        }

        return trace;
    }

    public void Dispose()
    {
        Dialogs.AutoAnswer = null;
        Form.Close();
        Form.Dispose();
        _pump.Dispose();
        _services.Dispose();
        SmokeRun.Discard(Context);
        Theme.Dispose();
        _locale.Dispose();
        if (_awareness != IntPtr.Zero)
        {
            SetThreadDpiAwarenessContext(_awareness);
        }

        _processAwareField?.SetValue(null, _processAware);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDpiAwarenessContext();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
}

/// <summary>
/// What a walk found on one screen, as a map from a stable key (which part and what kind of cut, never the text or the pixels, so a clock that ticks does not move it)
/// to one example in words.
/// </summary>
internal sealed class ScreenFindings
{
    private readonly Dictionary<string, string> _found = new(StringComparer.Ordinal);

    public int Drawn { get; set; }

    public IReadOnlyDictionary<string, string> Found => _found;

    public void Add(string message)
    {
        _found.TryAdd(KeyOf(message), message);
    }

    /// <summary>"Type:Name" of the part and the kind of the cut: what stays the same when the text, the DPI or the data changes.</summary>
    public static string KeyOf(string message)
    {
        var space = message.IndexOf(' ');
        var who = space < 0 ? message : message[..space];
        string[] kinds =
        [
            "sticks out of", "horizontal scroll bar", "header \"", "is wider than the list", "wider than its field", "wrapped taller", "taller than its room", "cut to an ellipsis",
            "cut off at its edge", "rectangle that ends", "tool tip", "cell tip", "menu item", "title", "needs ",
        ];
        foreach (var kind in kinds)
        {
            if (message.Contains(kind, StringComparison.Ordinal))
            {
                return who + " | " + kind.Trim('"', ' ');
            }
        }

        return who + " | other";
    }
}

/// <summary>A walk of every page of the window, collecting what does not fit.</summary>
internal static class PseudoLocaleWalk
{
    /// <summary>The ids of the screens: every page of the catalogue, and the tabs of the Checks page as their own screens (a tab is not painted while another is on show).</summary>
    public static IReadOnlyList<string> Screens(QpsRig rig)
    {
        var screens = new List<string>();
        foreach (var entry in PageCatalog.All)
        {
            if (entry.Id == "checks")
            {
                screens.AddRange(((ChecksPage)rig.Form.EnsurePage("checks")!).TabIds.Select(static t => "checks/" + t));
            }
            else
            {
                screens.Add(entry.Id);
            }
        }

        return screens;
    }

    public static Dictionary<string, ScreenFindings> All(QpsRig rig)
    {
        var form = rig.Form;
        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        var results = new Dictionary<string, ScreenFindings>(StringComparer.Ordinal);
        var shell = new Dictionary<string, int>(StringComparer.Ordinal);
        var perScreen = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var screens = Screens(rig);
        foreach (var screen in screens)
        {
            var slash = screen.IndexOf('/');
            var pageId = slash < 0 ? screen : screen[..slash];
            Assert.True(form.ShowPage(pageId), screen);
            var page = form.CurrentPage ?? throw new InvalidOperationException(screen);
            if (slash >= 0)
            {
                ((ChecksPage)page).SelectTab(screen[(slash + 1)..]);
            }

            Assert.True(Ui.PumpUntil(() => page.IsReady, 15_000), screen + " never got its data");
            Ui.Settle(() => form.Size + "|" + page.Size + "|" + page.IsReady);
            var trace = QpsRig.Paint(form);
            var messages = SmokeClip.Clipped(form).Concat(SmokeClip.Gaps(form, work)).Concat(trace.Problems.Select(SmokeClip.Describe)).ToList();
            var found = new ScreenFindings { Drawn = trace.Drawn };
            perScreen[screen] = messages;
            results[screen] = found;
            foreach (var key in messages.Select(ScreenFindings.KeyOf).Distinct())
            {
                shell[key] = shell.GetValueOrDefault(key) + 1;
            }
        }

        // What is in every screen's list is the window's own (the navigation, the status bar), not the page's.
        var shellKeys = shell.Where(p => p.Value == screens.Count).Select(static p => p.Key).ToHashSet(StringComparer.Ordinal);
        var shellFindings = new ScreenFindings();
        foreach (var screen in screens)
        {
            foreach (var message in perScreen[screen])
            {
                if (shellKeys.Contains(ScreenFindings.KeyOf(message)))
                {
                    shellFindings.Add(message);
                }
                else
                {
                    results[screen].Add(message);
                }
            }
        }

        results["shell"] = shellFindings;
        return results;
    }
}

/// <summary>Every window the app opens besides the main one, shown off screen and without being activated, in one language and at one DPI.</summary>
internal static class PseudoLocaleDialogs
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;

    /// <summary>The names of the windows, in the order <see cref="All"/> walks them.</summary>
    public static readonly string[] Names =
    [
        "confirm", "confirm-lines", "info", "buildcode", "buildcode-trimmed", "affinity", "displayprotection", "partsshare", "partyimport-life", "partyimport-party", "runtask", "updatechoice",
    ];

    public static Dictionary<string, ScreenFindings> All(QpsRig rig, int dpiPercent)
    {
        var results = new Dictionary<string, ScreenFindings>(StringComparer.Ordinal);
        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        foreach (var name in Names)
        {
            using var dialog = Make(rig, name);
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = new Point(-24000, -24000);
            dialog.ShowInTaskbar = false;
            // The window is made, marked so that showing it does not activate it (a dialog that has no switch of its own), and then shown.
            _ = dialog.Handle;
            SetWindowLong(dialog.Handle, GwlExStyle, GetWindowLong(dialog.Handle, GwlExStyle) | WsExNoActivate);
            dialog.Show();
            Assert.True(Ui.PumpUntil(() => dialog.IsHandleCreated && dialog.Visible), name);
            if (dpiPercent != 100)
            {
                QpsRig.EmulateDpi(dialog, 96 * dpiPercent / 100);
                Assert.Equal(96 * dpiPercent / 100, dialog.DeviceDpi);
            }

            Ui.Settle(() => dialog.Size.ToString());
            var trace = QpsRig.Paint(dialog);
            var found = new ScreenFindings { Drawn = trace.Drawn };
            foreach (var message in SmokeClip.Clipped(dialog).Concat(SmokeClip.Gaps(dialog, work)).Concat(trace.Problems.Select(SmokeClip.Describe)))
            {
                // The trimmed sample's long part names are cut by the table on purpose (the tip holds the whole text; the smoke run accepts exactly that).
                if (name == "buildcode-trimmed" && message.StartsWith("GridView:pcb1Parts ", StringComparison.Ordinal))
                {
                    continue;
                }

                found.Add(message);
            }

            // A window that did not fit the screen is as bad as text that does not fit its window.
            var bounds = dialog.Bounds;
            if (bounds.Width > work.Width || bounds.Height > work.Height)
            {
                found.Add($"{dialog.GetType().Name}:{dialog.Name} sticks out of the screen ({bounds.Width}x{bounds.Height} in {work.Width}x{work.Height})");
            }

            results["dialog/" + name] = found;
            dialog.Close();
        }

        return results;
    }

    private static Form Make(QpsRig rig, string name)
    {
        var theme = rig.Theme;
        var context = rig.Context;
        switch (name)
        {
            case "confirm":
                return Dialogs.Build(theme, Strings.Get("gui.proc.confirm.terminate.title"), Strings.Get("gui.proc.confirm.terminate.msg"), Facts(), null, Strings.Get("gui.proc.confirm.terminate.ok"), Strings.Get("gui.common.cancel"), destructive: true);
            case "confirm-lines":
                return Dialogs.Build(theme, Strings.Get("gui.proc.confirm.tree.title"), Strings.Get("gui.proc.confirm.tree.msg") + " " + Strings.Get("gui.proc.confirm.tree.skipped"), Facts(), ["chrome.exe (4100)", "chrome.exe (4204)", "a-very-long-process-name-that-goes-on-and-on-and-on.exe (99999)"], Strings.Get("gui.proc.confirm.tree.ok"), Strings.Get("gui.common.cancel"), destructive: true);
            case "info":
                return Dialogs.Build(theme, Strings.Get("gui.proc.result.tree.title"), Strings.Get("gui.proc.plan.empty"), Facts(), ["chrome.exe (4100)"], Strings.Get("gui.common.close"), null, destructive: false);
            case "buildcode":
                return new BuildCodeDialog(theme, Sample(SampleVariant.Plain), _ => true);
            case "buildcode-trimmed":
                return new BuildCodeDialog(theme, Sample(SampleVariant.Trimmed), _ => true);
            case "affinity":
                return new AffinityDialog(theme, "chrome.exe (4100)", new AffinityInfo(0xFF, 0xFFFF));
            case "displayprotection":
                return new DisplayProtectionDialog(theme, null);
            case "partsshare":
                return new PartsShareDialog(theme, "{\n  \"cpu\": \"AMD Ryzen 9 7950X 16-Core Processor\",\n  \"gpu\": \"NVIDIA GeForce RTX 5070\",\n  \"memory\": \"64 GB\"\n}", _ => true);
            case "partyimport-life":
                return new PartyImportDialog(theme, PartyImportHintState.FromPartsLife);
            case "partyimport-party":
                return new PartyImportDialog(theme, PartyImportHintState.FromPartsParty);
            case "runtask":
                return new RunTaskDialog(theme);
            case "updatechoice":
                return new UpdateChoiceDialog(theme, context.Updates);
            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    private static IReadOnlyList<DialogFact> Facts() =>
    [
        new DialogFact(Strings.Get("gui.proc.col.name"), "chrome.exe"),
        new DialogFact(Strings.Get("gui.proc.col.pid"), "4100"),
    ];

    private static BuildCodeResult Sample(SampleVariant variant) =>
        Task.Run(() => new FakeBuildCode(variant).CreateAsync(CancellationToken.None)).GetAwaiter().GetResult();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
