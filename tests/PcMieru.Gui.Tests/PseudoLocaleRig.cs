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

    private const string ProcessAwareField = "s_processPerMonitorAware";

    private readonly bool? _autoAnswer;
    private readonly IntPtr _awareness;
    private FieldInfo? _processAwareField;
    private object? _processAware;
    private IDisposable? _locale;
    private PcMieruServices? _services;
    private SnapshotPump? _pump;
    private ThemeService? _theme;
    private GuiContext? _context;
    private MainForm? _form;
    private bool _disposed;

    /// <summary>
    /// <paramref name="afterShown"/> runs once the window is up, before the DPI is changed: for a test of what the rig does when its own set-up fails (it must put back everything it changed
    /// before it throws).
    /// </summary>
    public QpsRig(Language language, ThemeMode theme, int dpiPercent, Action? afterShown = null)
    {
        _autoAnswer = Dialogs.AutoAnswer;
        // The test host is not DPI aware, and WinForms rescales a window on WM_DPICHANGED only on a thread that is: the window is made on a per-monitor-v2 thread.
        _awareness = SetThreadDpiAwarenessContext(PerMonitorV2);
        try
        {
            // WinForms looks once per process whether it is per-monitor aware (from the thread that makes the first window) and rescales a window on WM_DPICHANGED only if it was: when an earlier test
            // made a window first, on a thread that was not, the message is ignored for good. It is set for this run and put back at the end. If WinForms stops having the field, the emulation
            // cannot be trusted: that is said here, not found out as a window that never took its DPI.
            var field = FindProcessAwareField();
            _processAware = field.GetValue(null);
            _processAwareField = field;
            field.SetValue(null, true);
            _locale = Harness.Locale(language);
            _services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            _pump = new SnapshotPump(_services);
            _theme = new ThemeService(theme);
            _context = new GuiContext(_services, _pump, _theme, new GuiSettings());
            SmokeRun.Prepare(_context);
            _context.SetLanguage(language);
            Dialogs.AutoAnswer = false;
            _form = new MainForm(_context) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000) };
            _form.PreventActivation();
            _form.Show();
            Assert.True(Ui.PumpUntil(() => _form.IsHandleCreated && _form.Visible));
            afterShown?.Invoke();
            if (dpiPercent != 100)
            {
                MoveTo(dpiPercent);
            }
        }
        catch
        {
            // A constructor that throws is never disposed by the caller: what it changed in the process is put back here.
            Dispose();
            throw;
        }
    }

    /// <summary>The thread's DPI awareness now (what the rig sets and puts back).</summary>
    internal static IntPtr ThreadAwareness => GetThreadDpiAwarenessContext();

    /// <summary>WinForms' own once-per-process answer to "is this process per-monitor aware" (what the rig sets and puts back).</summary>
    internal static object? ProcessAware => FindProcessAwareField().GetValue(null);

    private static FieldInfo FindProcessAwareField()
    {
        var field = Type.GetType("System.Windows.Forms.ScaleHelper, System.Windows.Forms.Primitives")?.GetField(ProcessAwareField, BindingFlags.Static | BindingFlags.NonPublic);
        Assert.True(field is not null, "WinForms has no ScaleHelper." + ProcessAwareField + " any more (System.Windows.Forms.Primitives): the DPI emulation of the pseudo-locale walk has to be rebuilt for the new WinForms, it cannot be trusted as it is");
        return field;
    }

    /// <summary>The window moves to a monitor of another density (what Windows does when it is dragged there, or when the scale is changed): every part that exists is rescaled, every page made later is born at it.</summary>
    public void MoveTo(int dpiPercent)
    {
        var target = 96 * dpiPercent / 100;
        EmulateDpi(Form, target);
        Assert.True(target == Form.DeviceDpi, $"the window did not take {target} dpi: it has {Form.DeviceDpi} (window {GetDpiForWindow(Form.Handle)}, thread context before {_awareness}, now {GetThreadDpiAwarenessContext()}, per-monitor-v2 thread {AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), PerMonitorV2)})");
    }

    /// <summary>The smallest window the user can make (the minimum size of the window, in the pixels of this DPI): the least room every text has.</summary>
    public void Shrink()
    {
        Form.Size = Form.MinimumSize;
        Ui.Settle(() => Form.Size.ToString());
        Assert.Equal(Form.MinimumSize, Form.Size);
    }

    public GuiContext Context => _context ?? throw new InvalidOperationException("the rig is not built");

    public ThemeService Theme => _theme ?? throw new InvalidOperationException("the rig is not built");

    public MainForm Form => _form ?? throw new InvalidOperationException("the rig is not built");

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
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        // Each step on its own: a part that was never made (the set-up failed on the way) or that does not close must not keep the rest from being put back.
        Dialogs.AutoAnswer = _autoAnswer;
        try
        {
            _form?.Close();
            _form?.Dispose();
            _pump?.Dispose();
            _services?.Dispose();
            if (_context is not null)
            {
                SmokeRun.Discard(_context);
            }

            _theme?.Dispose();
        }
        finally
        {
            _locale?.Dispose();
            if (_awareness != IntPtr.Zero)
            {
                SetThreadDpiAwarenessContext(_awareness);
            }

            // Only if it was found and read (when it is the missing field that failed the set-up, nothing was set).
            _processAwareField?.SetValue(null, _processAware);
        }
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
/// What a walk found on one screen, as a map from a stable key (which part and what kind of cut, never the text or the pixels, so a clock that ticks does not move it) to how many there
/// were. A part with a name is one finding however many texts it cut; the parts nobody named ("ToneLabel:") are many different parts under one key, so they are counted: a key of theirs
/// that ends in "x7" says seven, and an eighth is a new cut-off even though the key is the same.
/// </summary>
internal sealed class ScreenFindings
{
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _examples = new(StringComparer.Ordinal);

    public int Drawn { get; set; }

    /// <summary>Key ("Type:Name | kind") to how many (1 for a named part).</summary>
    public IReadOnlyDictionary<string, int> Counts => _counts;

    /// <summary>One example in words for each key.</summary>
    public IReadOnlyDictionary<string, string> Examples => _examples;

    public void Add(SmokeFinding finding)
    {
        var key = KeyOf(finding);
        _counts[key] = IsUnnamed(finding.Part) ? _counts.GetValueOrDefault(key) + 1 : 1;
        _examples.TryAdd(key, finding.Text);
    }

    /// <summary>Puts a count in as it is (the shell's share of a screen's findings is worked out from the counts, not the findings).</summary>
    public void Set(string key, int count, string example)
    {
        _counts[key] = count;
        _examples.TryAdd(key, example);
    }

    /// <summary>"Type:Name" of the part and the kind of the cut: what stays the same when the text, the DPI or the data changes.</summary>
    public static string KeyOf(SmokeFinding finding) => finding.Part + " | " + Label(finding.Kind);

    /// <summary>A part nobody gave a name ("Type:" with nothing after the colon).</summary>
    public static bool IsUnnamed(string part) => part.EndsWith(':');

    /// <summary>A key as it is written in the lists: the keys of unnamed parts carry their count.</summary>
    public static string Line(string key, int count) => IsUnnamed(key[..key.IndexOf(" | ", StringComparison.Ordinal)]) ? key + " x" + count : key;

    private static string Label(ClipKind kind) => kind switch
    {
        ClipKind.Needs => "needs",
        ClipKind.ComboItemWide => "is wider than the list",
        ClipKind.ComboFieldWide => "wider than its field",
        ClipKind.HeaderWide => "header",
        ClipKind.TreeNodeCut => "tree label",
        ClipKind.HorizontalScrollBar => "horizontal scroll bar",
        ClipKind.SticksOut => "sticks out of",
        ClipKind.LabelEllipsis or ClipKind.DrawnEllipsisCut => "cut to an ellipsis",
        ClipKind.Title => "title",
        ClipKind.MenuItem => "menu item",
        ClipKind.ToolTip => "tool tip",
        ClipKind.CellTip => "cell tip",
        ClipKind.DrawnEdgeCut => "cut off at its edge",
        ClipKind.DrawnWrapsTooTall => "wrapped taller",
        ClipKind.DrawnTooTall => "taller than its room",
        ClipKind.DrawnOutsidePart => "rectangle that ends",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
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

    /// <summary>Every screen shown once (so every page and every tab is made), nothing painted or collected.</summary>
    public static void Visit(QpsRig rig)
    {
        foreach (var screen in Screens(rig))
        {
            var slash = screen.IndexOf('/');
            Assert.True(rig.Form.ShowPage(slash < 0 ? screen : screen[..slash]), screen);
            var page = rig.Form.CurrentPage ?? throw new InvalidOperationException(screen);
            if (slash >= 0)
            {
                ((ChecksPage)page).SelectTab(screen[(slash + 1)..]);
            }

            Assert.True(Ui.PumpUntil(() => page.IsReady, 15_000), screen + " never got its data");
        }

        Ui.Settle(() => rig.Form.Size.ToString());
    }

    public static Dictionary<string, ScreenFindings> All(QpsRig rig)
    {
        var form = rig.Form;
        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        var results = new Dictionary<string, ScreenFindings>(StringComparer.Ordinal);
        var perScreen = new Dictionary<string, ScreenFindings>(StringComparer.Ordinal);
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
            var found = new ScreenFindings { Drawn = trace.Drawn };
            foreach (var finding in SmokeClip.ClippedList(form).Concat(SmokeClip.GapList(form, work)).Concat(trace.Problems.Select(SmokeClip.Find)))
            {
                found.Add(finding);
            }

            perScreen[screen] = found;
            results[screen] = new ScreenFindings { Drawn = trace.Drawn };
        }

        // What is in every screen's list is the window's own (the navigation, the status bar), not the page's: as many of a key as every screen has (the fewest) are the shell's, the rest the page's.
        var shellFindings = new ScreenFindings();
        foreach (var key in perScreen.Values.SelectMany(static f => f.Counts.Keys).Distinct(StringComparer.Ordinal))
        {
            var common = perScreen.Values.Min(f => f.Counts.GetValueOrDefault(key));
            if (common > 0)
            {
                shellFindings.Set(key, common, perScreen.Values.First(f => f.Examples.ContainsKey(key)).Examples[key]);
            }
        }

        foreach (var screen in screens)
        {
            foreach (var (key, count) in perScreen[screen].Counts)
            {
                if (count - shellFindings.Counts.GetValueOrDefault(key) is > 0 and var rest)
                {
                    results[screen].Set(key, rest, perScreen[screen].Examples[key]);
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
        "confirm", "confirm-lines", "info", "buildcode", "buildcode-trimmed", "affinity", "displayprotection", "partsshare", "partyimport-life", "partyimport-party", "runtask", "updatechoice", "linkpcs", "linkpicture",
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
            foreach (var finding in SmokeClip.ClippedList(dialog).Concat(SmokeClip.GapList(dialog, work)).Concat(trace.Problems.Select(SmokeClip.Find)))
            {
                // The trimmed sample's long part names are cut by the table on purpose (the tip holds the whole text; the smoke run accepts exactly that).
                if (name == "buildcode-trimmed" && finding.Part == "GridView:pcb1Parts")
                {
                    continue;
                }

                found.Add(finding);
            }

            // A window that did not fit the screen is as bad as text that does not fit its window.
            var bounds = dialog.Bounds;
            if (bounds.Width > work.Width || bounds.Height > work.Height)
            {
                var part = $"{dialog.GetType().Name}:{dialog.Name}";
                found.Add(new SmokeFinding(part, ClipKind.SticksOut, $"{part} sticks out of the screen ({bounds.Width}x{bounds.Height} in {work.Width}x{work.Height})"));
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
            case "linkpcs":
                return new LinkPcsDialog(theme, (_, _, _, _, _) => throw new InvalidOperationException("no connection in a test"), _ => { }, @"X:\listing");
            case "linkpicture":
                return new LinkPictureDialog(theme, "Maker Alpha", "screen.png", [], new Bitmap(320, 200));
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
