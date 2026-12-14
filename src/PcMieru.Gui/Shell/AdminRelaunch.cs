using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using PcMieru.Core.Siblings;
using PcMieru.Update.Transaction;

namespace PcMieru.Gui;

/// <summary>How one try to start the elevated copy ended.</summary>
internal enum ElevatedStartStatus
{
    /// <summary>The elevated copy was started (the user said yes at the UAC prompt).</summary>
    Started,

    /// <summary>The user said no at the UAC prompt (Win32 error 1223).</summary>
    Declined,

    /// <summary>Anything else; <see cref="ElevatedStart.Detail"/> says what.</summary>
    Failed,
}

internal readonly record struct ElevatedStart(ElevatedStartStatus Status, string? Detail = null);

/// <summary>The one call that can raise a UAC prompt. The app uses <see cref="ShellRunasStarter"/>; the tests use a fake, so no test ever shows a prompt.</summary>
internal interface IElevatedStarter
{
    /// <summary>Starts <paramref name="exePath"/> with <paramref name="arguments"/> elevated, with the loop-guard variable in the CHILD's environment (a helper: it may not arrive).</summary>
    ElevatedStart Start(string exePath, string arguments, string workingDirectory, string markName, string markValue);
}

/// <summary>
/// The short-lived marker file that helps stop a relaunch loop (a helper, never the main guard: the main guard is "this process is already elevated"). It is written right before the elevated copy is asked for
/// and removed when that copy has started (it sees it is elevated), when the prompt was refused, or when the start failed. While it is fresh a start with normal rights does not relaunch.
/// </summary>
internal interface IRelaunchMark
{
    /// <summary>A marker that is not older than <see cref="FileRelaunchMark.MaxAge"/>.</summary>
    bool IsFresh();

    void Write();

    void Clear();
}

/// <summary>The marker as a file in the per-user folder (%LOCALAPPDATA%\PCMieru, where gui.ini is). Every call is best effort: none throws.</summary>
internal sealed class FileRelaunchMark(string folder, Func<DateTime> utcNow) : IRelaunchMark
{
    internal const string FileName = "admin-relaunch.txt";
    internal static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(2);

    private string PathOfFile => Path.Combine(folder, FileName);

    public bool IsFresh()
    {
        try
        {
            if (!File.Exists(PathOfFile))
            {
                return false;
            }

            if (!DateTimeOffset.TryParse(File.ReadAllText(PathOfFile).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var written))
            {
                return false;
            }

            var age = utcNow() - written.UtcDateTime;
            return age >= -ClockSkew && age <= MaxAge;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Write()
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(PathOfFile, utcNow().ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
        }
        catch (Exception)
        {
        }
    }

    public void Clear()
    {
        try
        {
            File.Delete(PathOfFile);
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>
/// "Always start as administrator" (opt-in, default off). At the very start, before the start-up mutex, a start with normal rights opens the same program again with <c>runas</c>
/// (one UAC prompt per start) and ends. The decision, the argument quoting and the start are separate parts so each is tested alone; the start is an interface, so no test shows a prompt.
///
/// <b>The loop guard</b>: the main guard is that the process is NOT elevated (an elevated copy never relaunches). Two helpers stand beside it, because a different way of elevating (another administrator account,
/// the AIS/Appinfo service) may rebuild the child's environment and so lose a variable: the variable <see cref="MarkVariable"/> (set around the start call, so a normal child inherits it) and a short-lived
/// marker file (<see cref="FileRelaunchMark"/>, fresh for 30 s). Either one present stops a relaunch.
///
/// <b>The existing window</b> (decision, one line): the task-manager route already fronts an existing PCMieru window BEFORE this runs (<c>SiblingWindows.ActivateForTaskManager</c> uses
/// SetForegroundWindow, which UIPI does not stop, and flashes the taskbar button when the system refuses to bring it forward), so an open window, elevated or not, is shown instead of
/// asking again; every other start is not single-instance today and is left that way (a new elevated window is opened). Whether a non-elevated start can front an ELEVATED window is not confirmed on a real machine.
///
/// <b>Never a failure</b>: the whole routine is inside a catch-all. Whatever goes wrong, the start carries on as a normal one (one log line).
/// </summary>
internal static class AdminRelaunch
{
    /// <summary>A helper for the loop guard: set in the environment of the elevated copy (around the start call); a start that finds it never relaunches. It may not arrive (see above), so it is never the only guard.</summary>
    internal const string MarkVariable = "PCMI_ADMIN_RELAUNCH";

    private const string MarkValue = "1";

    /// <summary>The whole decision: the option is on, this process is NOT elevated, the environment mark is absent and no fresh marker file exists.</summary>
    internal static bool ShouldRelaunch(bool optionOn, bool elevated, bool environmentMark, bool fileMark) => optionOn && !elevated && !environmentMark && !fileMark;

    /// <summary>The real start, from Program.Main: the real settings file, token, environment, marker folder and shell start. Never throws.</summary>
    internal static bool RunAtStart(string[] args)
    {
        try
        {
            return TryRelaunch(args, static () => GuiIniFile.ReadAdminAlways(GuiIniFile.DefaultPath), ProcessElevation.IsElevated, static name => Environment.GetEnvironmentVariable(name),
                new FileRelaunchMark(TaskManagerHandOff.MarkerFolder(), static () => DateTime.UtcNow), new ShellRunasStarter(), Environment.ProcessPath, Environment.CurrentDirectory,
                static line => Trace.TraceWarning(line));
        }
        catch (Exception e)
        {
            Log(static line => Trace.TraceWarning(line), e);
            return false;
        }
    }

    /// <summary>
    /// Runs the decision and, when it says yes, the start. True = the elevated copy runs: the caller ends this process at once. False = carry on as usual (option off, already elevated,
    /// a mark present, the prompt answered no, or any failure, including an exception from any part); a refusal at the prompt is silent, any other failure leaves one line through <paramref name="log"/>.
    /// With the option off nothing else is asked: no token, environment or marker is touched. A process that is already elevated removes the marker file (its job is done).
    /// </summary>
    internal static bool TryRelaunch(
        string[] args,
        Func<bool> optionOn,
        Func<bool> isElevated,
        Func<string, string?> getEnvironment,
        IRelaunchMark mark,
        IElevatedStarter starter,
        string? exePath,
        string workingDirectory,
        Action<string> log)
    {
        try
        {
            if (!optionOn())
            {
                return false;
            }

            if (isElevated())
            {
                mark.Clear();
                return false;
            }

            if (!ShouldRelaunch(true, false, !string.IsNullOrEmpty(getEnvironment(MarkVariable)), mark.IsFresh()))
            {
                return false;
            }

            if (string.IsNullOrEmpty(exePath))
            {
                log("admin relaunch skipped: the path of this program is unknown");
                return false;
            }

            mark.Write();
            var result = starter.Start(exePath, JoinArguments(args), workingDirectory, MarkVariable, MarkValue);
            switch (result.Status)
            {
                case ElevatedStartStatus.Started:
                    return true;
                case ElevatedStartStatus.Declined:
                    mark.Clear();
                    return false;
                default:
                    mark.Clear();
                    log("admin relaunch failed: " + (result.Detail ?? "unknown"));
                    return false;
            }
        }
        catch (Exception e)
        {
            Log(log, e);
            return false;
        }
    }

    private static void Log(Action<string> log, Exception e)
    {
        try
        {
            log("admin relaunch failed: " + e.GetType().Name + " " + e.Message);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The arguments as one command line that the other side reads back as the same list (CommandLineToArgvW and the .NET runtime agree on these rules).</summary>
    internal static string JoinArguments(IEnumerable<string> args) => string.Join(' ', args.Select(Quote));

    /// <summary>One argument, quoted only when it has to be: empty, or with a space, tab, line break or quote. Backslashes are doubled only in front of a quote (or the closing quote).</summary>
    internal static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.AsSpan().IndexOfAny(" \t\n\v\"") < 0)
        {
            return arg;
        }

        var text = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                text.Append('\\', (backslashes * 2) + 1).Append('"');
            }
            else
            {
                text.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        return text.Append('\\', backslashes * 2).Append('"').ToString();
    }
}

/// <summary>
/// The real start: <c>runas</c> through the shell, the same way the Helper and the network meter are started (ShellExecuteEx under Process.Start; one UAC prompt, the call returns once it is
/// answered). The child normally inherits this process's environment, so the loop-guard variable is set for the one call and put back afterwards. It is a helper only: it may not arrive when
/// Windows rebuilds the child's environment (the file marker and "already elevated" stand beside it).
/// The call that starts the process is a parameter, so a test can look at what would be started without starting anything.
/// </summary>
internal sealed class ShellRunasStarter : IElevatedStarter
{
    private const int ErrorCancelled = 1223; // ERROR_CANCELLED: the UAC prompt was answered no

    private readonly Func<ProcessStartInfo, IDisposable?> _start;
    private readonly Func<string, string?> _get;
    private readonly Action<string, string?> _set;

    public ShellRunasStarter()
        : this(static info => Process.Start(info), static name => Environment.GetEnvironmentVariable(name), static (name, value) => Environment.SetEnvironmentVariable(name, value))
    {
    }

    internal ShellRunasStarter(Func<ProcessStartInfo, IDisposable?> start, Func<string, string?> getEnvironment, Action<string, string?> setEnvironment)
    {
        _start = start;
        _get = getEnvironment;
        _set = setEnvironment;
    }

    public ElevatedStart Start(string exePath, string arguments, string workingDirectory, string markName, string markValue)
    {
        var before = _get(markName);
        try
        {
            _set(markName, markValue);
            var info = new ProcessStartInfo(exePath, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = workingDirectory,
            };
            var started = _start(info);
            try
            {
                started?.Dispose();
            }
            catch (Exception)
            {
                // The elevated copy is already running; a failed release of our handle must not make the caller start a second window.
            }

            return new ElevatedStart(ElevatedStartStatus.Started);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorCancelled)
        {
            return new ElevatedStart(ElevatedStartStatus.Declined);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            return new ElevatedStart(ElevatedStartStatus.Failed, e.GetType().Name + " " + e.Message);
        }
        finally
        {
            _set(markName, before);
        }
    }
}
