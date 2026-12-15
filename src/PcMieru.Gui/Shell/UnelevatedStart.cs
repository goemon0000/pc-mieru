using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using PcMieru.Update.Feed;

namespace PcMieru.Gui;

/// <summary>
/// Starts a program with the rights of the person who is signed in (medium integrity), from a process that is running elevated: by asking the desktop's explorer.exe, which is not elevated, to do the start.
/// Raymond Chen's route (the shell windows, the top-level browser of the desktop, the folder view's automation object, <c>Shell.Application.ShellExecute</c>). Nothing about the target is read or decided
/// here: the caller names a path and a fixed argument string.
/// </summary>
internal interface IUnelevatedShell
{
    /// <summary>True when explorer was asked and took the request (it says nothing about whether the program then ran). False when there is no shell to ask, it is not reachable, or it refused; <paramref name="detail"/> says why.</summary>
    bool TryStart(string exePath, string arguments, string workingDirectory, out string detail);
}

/// <summary>
/// The real start through the desktop shell (COM, on a thread of its own in a single-threaded apartment, with a limit). Every failure (no explorer, an explorer that is itself elevated and so cannot be reached with
/// these interfaces, a COM error) is a <c>false</c> with a reason, never an exception. A shell that is itself elevated is still a "shell": the helper it starts finds out it is elevated and refuses (see
/// <see cref="UpdateNowEntry"/>), so no update is ever swapped in by an elevated process.
/// </summary>
internal sealed class ExplorerUnelevatedShell : IUnelevatedShell
{
    private const int DesktopCsidl = 0x0000; // CSIDL_DESKTOP
    private const int ShellWindowsDesktop = 8; // SWC_DESKTOP
    private const int NeedDispatch = 1; // SWFO_NEEDDISPATCH
    private const int ShowNormal = 1; // SW_SHOWNORMAL
    private const uint BackgroundAspect = 0; // SVGIO_BACKGROUND
    private static readonly Guid ShellWindowsClass = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid TopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837"); // SID_STopLevelBrowser
    private static readonly Guid ShellBrowserInterface = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid DispatchInterface = new("00020400-0000-0000-C000-000000000046");

    /// <summary>How long explorer may take. Past it the start is reported as not made (the thread is a background thread and ends with the process).</summary>
    private readonly TimeSpan _limit;

    private readonly Func<string, string, string, ShellStartGate, (bool Started, string? Reason)> _run;

    private readonly Func<ShellStartGate> _newGate;

    public ExplorerUnelevatedShell(TimeSpan? limit = null)
        : this(limit ?? TimeSpan.FromSeconds(15), RunReal)
    {
    }

    /// <summary>A test gives its own <paramref name="run"/> (the COM part): it must ask the gate before it asks explorer to start anything.</summary>
    internal ExplorerUnelevatedShell(TimeSpan limit, Func<string, string, string, ShellStartGate, (bool Started, string? Reason)> run, Func<ShellStartGate>? newGate = null)
    {
        _limit = limit;
        _run = run;
        _newGate = newGate ?? (static () => new ShellStartGate());
    }

    public bool TryStart(string exePath, string arguments, string workingDirectory, out string detail)
    {
        var done = new ManualResetEventSlim();
        var gate = _newGate();
        string? reason = null;
        var started = false;
        var thread = new Thread(() =>
        {
            try
            {
                (started, reason) = _run(exePath, arguments, workingDirectory, gate);
            }
            catch (Exception e)
            {
                started = false;
                reason = e.GetType().Name + " " + e.Message;
            }
            finally
            {
                done.Set();
            }
        })
        {
            IsBackground = true,
            Name = "unelevated-start",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!done.Wait(_limit))
        {
            // Past the limit the thread must not go on to start anything later (the caller has been told "not started" and keeps its window). If it had already begun the start, it is given the limit once more.
            if (gate.TryAbandon())
            {
                detail = "explorer-timeout";
                return false;
            }

            // The start had begun: it may still finish after this report, and then the helper it starts waits for this window to close (60 s) and does nothing (nothing is closed here). Said apart from the first timeout.
            if (!done.Wait(_limit))
            {
                detail = "explorer-late";
                return false;
            }
        }

        detail = reason ?? string.Empty;
        return started;
    }

    private static (bool Started, string? Reason) RunReal(string exePath, string arguments, string workingDirectory, ShellStartGate gate)
    {
        var type = Type.GetTypeFromCLSID(ShellWindowsClass, throwOnError: false);
        if (type is null || Activator.CreateInstance(type) is not IShellWindows windows)
        {
            return (false, "the shell windows object is not there");
        }

        object? desktop = null;
        object? browser = null;
        object? shellView = null;
        object? view = null;
        object? application = null;
        try
        {
            object location = DesktopCsidl;
            object? root = null; // an empty VARIANT
            desktop = windows.FindWindowSW(ref location, ref root, ShellWindowsDesktop, out _, NeedDispatch);
            if (desktop is not IShellServiceProvider provider)
            {
                return (false, "the desktop window of the shell was not found");
            }

            var service = TopLevelBrowser;
            var iid = ShellBrowserInterface;
            browser = provider.QueryService(ref service, ref iid);
            if (browser is not IShellBrowser shellBrowser)
            {
                return (false, "the desktop has no shell browser");
            }

            shellBrowser.QueryActiveShellView(out var activeView);
            shellView = activeView;
            var dispatchIid = DispatchInterface;
            activeView.GetItemObject(BackgroundAspect, ref dispatchIid, out view);
            if (view is null)
            {
                return (false, "the desktop view has no automation object");
            }

            // IShellFolderViewDual.Application is the Shell.Application object (IShellDispatch2). Both are dual interfaces, so the two calls are made through IDispatch.
            application = view.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, view, null, CultureInfo.InvariantCulture);
            if (application is null)
            {
                return (false, "the desktop view has no shell application");
            }

            // The caller gave up while explorer was slow: it has been told "not started", so nothing may be started now.
            if (!gate.TryBeginExecute())
            {
                return (false, "abandoned");
            }

            // ShellExecute(file, arguments, directory, operation, show): explorer starts the program, so it runs with explorer's token and not with this one's.
            application.GetType().InvokeMember(
                "ShellExecute",
                BindingFlags.InvokeMethod,
                null,
                application,
                [exePath, arguments, workingDirectory, "open", ShowNormal],
                CultureInfo.InvariantCulture);
            return (true, null);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or TargetInvocationException or MissingMemberException or InvalidComObjectException)
        {
            return (false, e.GetType().Name + " " + (e.InnerException?.Message ?? e.Message));
        }
        finally
        {
            Release(application);
            Release(view);
            Release(shellView);
            Release(browser);
            Release(desktop);
            Release(windows);
        }
    }

    private static void Release(object? com)
    {
        try
        {
            if (com is not null && Marshal.IsComObject(com))
            {
                Marshal.ReleaseComObject(com);
            }
        }
        catch (Exception)
        {
            // letting go is best effort
        }
    }
}

/// <summary>
/// Settles, atomically, who wins between "the start was asked of explorer" and "the caller gave up waiting": the start thread asks <see cref="TryBeginExecute"/> just before <c>ShellExecute</c> and does not go on
/// when the caller has already given up; the caller asks <see cref="TryAbandon"/> at its limit and, when it wins, knows nothing will be started afterwards.
/// </summary>
internal sealed class ShellStartGate
{
    private const int Waiting = 0;
    private const int Abandoned = 1;
    private const int Executing = 2;

    private int _state;

    public bool TryBeginExecute() => Interlocked.CompareExchange(ref _state, Executing, Waiting) == Waiting;

    public bool TryAbandon() => Interlocked.CompareExchange(ref _state, Abandoned, Waiting) == Waiting;
}

[ComImport]
[Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IShellWindows
{
    // The slots before FindWindowSW stay declared so that its place in the table is right; none of them is called.
    [DispId(0x60020000)]
    int GetCount();

    [DispId(0)]
    [return: MarshalAs(UnmanagedType.IDispatch)]
    object Item(object index);

    [DispId(-4)]
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object NewEnum();

    [DispId(0x60020003)]
    int Register([MarshalAs(UnmanagedType.IDispatch)] object window, int hwnd, int swClass);

    [DispId(0x60020004)]
    int RegisterPending(int threadId, ref object location, ref object? root, int swClass);

    [DispId(0x60020005)]
    void Revoke(int cookie);

    [DispId(0x60020006)]
    void OnNavigate(int cookie, ref object location);

    [DispId(0x60020007)]
    void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);

    [DispId(0x60020008)]
    [return: MarshalAs(UnmanagedType.IDispatch)]
    object FindWindowSW(ref object location, ref object? root, int swClass, out int hwnd, int options);

    [DispId(0x60020009)]
    void OnCreated(int cookie, [MarshalAs(UnmanagedType.IUnknown)] object unknown);

    [DispId(0x6002000A)]
    void ProcessAttachDetach([MarshalAs(UnmanagedType.VariantBool)] bool attach);
}

[ComImport]
[Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellServiceProvider
{
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object QueryService(ref Guid service, ref Guid riid);
}

[ComImport]
[Guid("000214E2-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellBrowser
{
    // IOleWindow
    void GetWindow(out IntPtr hwnd);

    void ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);

    // IShellBrowser: the slots up to QueryActiveShellView, none of them is called.
    void InsertMenusSB(IntPtr shared, IntPtr widths);

    void SetMenuSB(IntPtr menu, IntPtr holder, IntPtr active);

    void RemoveMenusSB(IntPtr shared);

    void SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string? text);

    void EnableModelessSB([MarshalAs(UnmanagedType.Bool)] bool enable);

    [PreserveSig]
    int TranslateAcceleratorSB(IntPtr message, ushort id);

    void BrowseObject(IntPtr pidl, uint flags);

    void GetViewStateStream(uint mode, out IntPtr stream);

    void GetControlWindow(uint id, out IntPtr hwnd);

    [PreserveSig]
    int SendControlMsg(uint id, uint message, IntPtr wParam, IntPtr lParam, out IntPtr result);

    void QueryActiveShellView(out IShellView view);
}

[ComImport]
[Guid("000214E3-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellView
{
    // IOleWindow
    void GetWindow(out IntPtr hwnd);

    void ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);

    // IShellView: the slots up to GetItemObject, none of them is called.
    [PreserveSig]
    int TranslateAccelerator(IntPtr message);

    void EnableModeless([MarshalAs(UnmanagedType.Bool)] bool enable);

    void UIActivate(uint state);

    void Refresh();

    void CreateViewWindow(IntPtr previous, IntPtr settings, IntPtr browser, IntPtr bounds, out IntPtr hwnd);

    void DestroyViewWindow();

    void GetCurrentInfo(out IntPtr settings);

    void AddPropertySheetPages(uint reserved, IntPtr callback, IntPtr lparam);

    void SaveViewState();

    void SelectItem(IntPtr pidl, uint flags);

    void GetItemObject(uint aspect, ref Guid riid, [MarshalAs(UnmanagedType.IDispatch)] out object? result);
}

/// <summary>
/// An elevated window's way to update (DESIGN 3, option 1): it does not update anything itself. It asks the desktop shell to start this same program as <c>PCMieru.exe --update-now &lt;pid&gt;</c>, which runs
/// with normal rights, waits for this window to end, and does the check, the stage and the hand-off to the runner (see <see cref="UpdateNowEntry"/>). This process runs, loads and writes nothing of the update.
/// <list type="bullet">
/// <item>The path is this process's own program file and the argument text is the constant <see cref="UpdateNowEntry.Flag"/> and this process id: nothing that came from the release, a file of the install or the network is on the command line.</item>
/// <item>If the shell cannot be asked, the answer is <see cref="UpdateNowRefusal.ElevatedNoShell"/> and nothing is closed: the window stays open with its sentence, and no swap happens.</item>
/// </list>
/// </summary>
internal sealed class UnelevatedUpdateStarter(IUnelevatedShell shell, Func<string?> exePath, Func<int> processId, Action<string>? log = null) : IElevatedUpdateStarter
{
    /// <summary>The real one: explorer, this program, this process id, one line to the trace for a failure.</summary>
    public static UnelevatedUpdateStarter Real() => new(new ExplorerUnelevatedShell(), static () => Environment.ProcessPath, static () => Environment.ProcessId, static line => Trace.TraceWarning(line));

    public Task<UpdateNowResult> StartAsync(StagedUpdate? stage)
    {
        try
        {
            var path = exePath();
            if (string.IsNullOrEmpty(path))
            {
                log?.Invoke("update helper not started: the path of this program is unknown");
                return Task.FromResult(UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell));
            }

            var arguments = UpdateNowEntry.Flag + " " + processId().ToString(CultureInfo.InvariantCulture);
            var directory = Path.GetDirectoryName(path) ?? string.Empty;
            return Task.Run(() =>
            {
                try
                {
                    if (shell.TryStart(path, arguments, directory, out var detail))
                    {
                        return UpdateNowResult.Done;
                    }

                    log?.Invoke("update helper not started: " + detail);
                }
                catch (Exception e)
                {
                    log?.Invoke("update helper not started: " + e.GetType().Name + " " + e.Message);
                }

                return UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell);
            });
        }
        catch (Exception e)
        {
            log?.Invoke("update helper not started: " + e.GetType().Name + " " + e.Message);
            return Task.FromResult(UpdateNowResult.Refuse(UpdateNowRefusal.ElevatedNoShell));
        }
    }
}
