using System.ComponentModel;
using System.Diagnostics;
using System.Text;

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
    /// <summary>Starts <paramref name="exePath"/> with <paramref name="arguments"/> elevated, with the loop-guard variable in the CHILD's environment.</summary>
    ElevatedStart Start(string exePath, string arguments, string workingDirectory, string markName, string markValue);
}

/// <summary>
/// "Always start as administrator" (opt-in, default off). At the very start, before the start-up mutex, a start with normal rights opens the same program again with <c>runas</c>
/// (one UAC prompt per start) and ends. The decision, the argument quoting and the start are separate parts so each is tested alone; the start is an interface, so no test shows a prompt.
///
/// <b>The existing window</b> (decision, one line): the task-manager route already fronts an existing PCMieru window BEFORE this runs (<c>SiblingWindows.ActivateForTaskManager</c> uses
/// SetForegroundWindow, which UIPI does not stop, and flashes the taskbar button when the system refuses to bring it forward), so an open window, elevated or not, is shown instead of
/// asking again; every other start is not single-instance today and is left that way (a new elevated window is opened).
/// </summary>
internal static class AdminRelaunch
{
    /// <summary>Set in the environment of the elevated copy only; a start that finds it never relaunches, so there is no loop.</summary>
    internal const string MarkVariable = "PCMI_ADMIN_RELAUNCH";

    private const string MarkValue = "1";

    /// <summary>The whole decision: the option is on, this process is NOT elevated, and the loop-guard mark is absent.</summary>
    internal static bool ShouldRelaunch(bool optionOn, bool elevated, bool markPresent) => optionOn && !elevated && !markPresent;

    /// <summary>
    /// Runs the decision and, when it says yes, the start. True = the elevated copy runs: the caller ends this process at once. False = carry on as usual (option off, already elevated,
    /// mark present, the prompt answered no, or any failure); a refusal at the prompt is silent, any other failure leaves one line through <paramref name="log"/>.
    /// With the option off nothing else is asked: <paramref name="isElevated"/> and <paramref name="getEnvironment"/> are not even called.
    /// </summary>
    internal static bool TryRelaunch(
        string[] args,
        bool optionOn,
        Func<bool> isElevated,
        Func<string, string?> getEnvironment,
        IElevatedStarter starter,
        string? exePath,
        string workingDirectory,
        Action<string> log)
    {
        if (!optionOn)
        {
            return false;
        }

        if (!ShouldRelaunch(optionOn, isElevated(), !string.IsNullOrEmpty(getEnvironment(MarkVariable))))
        {
            return false;
        }

        if (string.IsNullOrEmpty(exePath))
        {
            log("admin relaunch skipped: the path of this program is unknown");
            return false;
        }

        var result = starter.Start(exePath, JoinArguments(args), workingDirectory, MarkVariable, MarkValue);
        switch (result.Status)
        {
            case ElevatedStartStatus.Started:
                return true;
            case ElevatedStartStatus.Declined:
                return false;
            default:
                log("admin relaunch failed: " + (result.Detail ?? "unknown"));
                return false;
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
/// answered). The child inherits this process's environment, so the loop-guard variable is set for the one call and put back afterwards: the mark lives in the child's environment only.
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
            _start(info)?.Dispose();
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
