using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using PcMieru.Update.Feed;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;

// TEST ONLY (see the csproj). The doubles of the launch check and of the hand-off:
//   --verify-update <tx> <gate handle> <pipe handle> [<mode> [<report file> <parent pid>]]
//        what PCMieru.exe does in verify mode, with the product's own admission (VerifyAdmission) and session (VerifySession). The mode is the 5th argument or, when it is missing, the first line of txchild-mode.txt beside the
//        exe (a generation of the test's install says in its own files how its "PCMieru.exe" behaves). Modes: good, hang (the UI thread never serves its queue), nopong (draws, never answers), die (ends at once),
//        dielate (draws, answers, then ends), nodrawn (never says drawn), unadmitted (admission only: ends with its code, or 0 when it was admitted).
//   handoff <install> <stage folder> <manifest sha256> <version> <build id> <tag>
//        what the GUI does: the product's GuiHandOff towards I\update\recover.exe; exit 0 when the runner said accepted (like the GUI closing), 5 on a refusal, 6 on no answer.
//   (no arguments) the started program: appends one line to <install>\..\started.log (the first line of generation.txt in the install) and ends.
namespace PcMieru.TxChild;

internal static class ChildModes
{
    public const int Refused = 5;
    public const int NoAnswer = 6;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetHandleInformation(nint handle, out uint flags);

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(nint handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryObject(nint handle, int informationClass, nint buffer, uint length, out uint returned);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryEvent(nint handle, int informationClass, nint buffer, uint length, out uint returned);

    private const uint HandleFlagInherit = 1;

    public static int Verify(string[] args)
    {
        var exe = Environment.ProcessPath!;
        var mode = args.Length > 4 ? args[4] : ModeFile(exe);
        var report = args.Length > 5 ? args[5] : null;

        Report(report, "pid " + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        if (args.Length > 6)
        {
            // The 7th argument (the parent's pid) only says "report the inheritance"; the report no longer depends on the parent still holding anything.
            var inherited = InheritedHandles();
            Report(report, "inherited " + string.Join(',', inherited.Select(h => h.Value.ToString(CultureInfo.InvariantCulture))));
            Report(report, "inheritedkinds " + string.Join('|', inherited.Select(h => FormattableString.Invariant($"{h.Value}:{h.Kind}"))));
        }

        using var entry = VerifyAdmission.Admit([.. args.Take(4)], exe, out var code);
        if (entry is null)
        {
            Report(report, $"refused {code}");
            return code;
        }

        if (mode == "unadmitted")
        {
            return 0;
        }

        var queue = new BlockingCollection<Action>();
        var session = new VerifySession(entry.Channel, queue.Add, queue.CompleteAdding);
        switch (mode)
        {
            case "die":
                return 9;
            case "closepipe":
                entry.Dispose(); // the program lets go of the pipe and stays alive: the runner sees a closed pipe and a program that has not ended
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case "nodrawn":
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case "nopong":
                session.ReportDrawn();
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case "hang":
                session.ReportDrawn();
                session.Start();
                Thread.Sleep(Timeout.Infinite); // the "UI thread" never serves its queue: the reader posts the pongs and nobody sends them
                return 0;
            case "dielate":
                session.ReportDrawn();
                session.Start();
                Pump(queue, TimeSpan.FromSeconds(1));
                return 9;
            default:
                session.ReportDrawn();
                session.Start();
                Pump(queue, Timeout.InfiniteTimeSpan);
                session.Dispose();
                return 0;
        }
    }

    /// <summary>Serves the queue on THIS thread (the "UI thread") until it is closed or the time is up.</summary>
    private static void Pump(BlockingCollection<Action> queue, TimeSpan limit)
    {
        var until = limit == Timeout.InfiniteTimeSpan ? long.MaxValue : Environment.TickCount64 + (long)limit.TotalMilliseconds;
        while (Environment.TickCount64 < until && !queue.IsCompleted)
        {
            if (queue.TryTake(out var action, 50))
            {
                action();
            }
        }
    }

    public static int HandOff(string[] args)
    {
        if (args.Length != 7)
        {
            Console.Error.WriteLine("bad command line");
            return 2;
        }

        var staged = new StagedUpdate { Folder = args[2], ManifestSha256 = args[3], Version = args[4], BuildId = args[5], Tag = args[6] };
        var options = new HandOffOptions { Prepare = _ => new HandOffResult(HandOffStatus.Ready, "the double does not place recover.exe"), AnswerWithin = TimeSpan.FromSeconds(30) };
        var answer = GuiHandOff.Run(args[1], staged, options);
        if (answer.Accepted)
        {
            Console.Out.WriteLine("handoff accepted");
            return 0;
        }

        Console.Out.WriteLine($"handoff refused {answer.Refusal} {answer.Detail}");
        return answer.Refusal == ApplyRefusal.NoAnswer ? NoAnswer : Refused;
    }

    /// <summary>The program that a swap's end starts (the new or the old "GUI"): says which generation it is.</summary>
    public static int Started()
    {
        var folder = Path.GetDirectoryName(Environment.ProcessPath)!;
        var generation = File.Exists(Path.Combine(folder, "generation.txt")) ? File.ReadAllLines(Path.Combine(folder, "generation.txt")).FirstOrDefault() : "unknown";
        var line = $"started {generation} pid={Environment.ProcessId}{Environment.NewLine}";
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetDirectoryName(folder)!, "started.log"), line);
                return 0;
            }
            catch (IOException)
            {
                Thread.Sleep(20);
            }
        }

        return 3;
    }

    private static string ModeFile(string exe)
    {
        var path = Path.Combine(Path.GetDirectoryName(exe)!, "txchild-mode.txt");
        return File.Exists(path) ? File.ReadAllLines(path).FirstOrDefault()?.Trim() ?? "good" : "good";
    }

    private static void Report(string? file, string line)
    {
        if (file is not null)
        {
            File.AppendAllText(file, line + Environment.NewLine);
        }
    }

    /// <summary>
    /// EVERY inheritable handle of this process except the three standard ones, by value (sorted), with a word for what each is ("file", "char", "pipe" by GetFileType; "other" for an event, a mutex, a process...).
    /// The gate and the pipe are reported like any other: a test says which two it expects. It does NOT ask the parent whether it still has a handle of that value: the parent closes its launch copies right after
    /// CreateProcess, so a handle the product leaked and the parent has already closed (or that cannot be duplicated back) would otherwise go unseen.
    /// </summary>
    private static IReadOnlyList<(ulong Value, string Kind)> InheritedHandles()
    {
        var standard = new HashSet<nint> { GetStdHandle(-10), GetStdHandle(-11), GetStdHandle(-12) };
        var found = new List<(ulong, string)>();
        for (var value = 4L; value < 0x40000; value += 4)
        {
            var handle = (nint)value;
            if (!GetHandleInformation(handle, out var flags) || (flags & HandleFlagInherit) == 0 || standard.Contains(handle))
            {
                continue;
            }

            found.Add(((ulong)value, KindOf(handle)));
        }

        return found;
    }

    private static string KindOf(nint handle) => GetFileType(handle) switch
    {
        1 => "file",
        2 => "char",
        3 => "pipe",
        _ => "other-" + DescribeOther(handle),
    };

    /// <summary>
    /// What is known of a handle that is neither a file, a pipe nor a console: its kernel type, its name ("unnamed" when it has none; a name is what a parent's object would show) and, for an Event, whether it is a
    /// notification or a synchronization event, in the form "Event(unnamed,notification)". A part that cannot be asked is "?". A test pins this whole string, so an event that gets a name, or changes its kind, is seen.
    /// </summary>
    private static string DescribeOther(nint handle)
    {
        var type = TypeNameOf(handle);
        var name = NameOf(handle);
        return type == "Event" ? FormattableString.Invariant($"{type}({name},{EventKindOf(handle)})") : FormattableString.Invariant($"{type}({name})");
    }

    /// <summary>The object name by NtQueryObject(ObjectNameInformation): "unnamed" for an object without one, "?" when it cannot be asked.</summary>
    private static string NameOf(nint handle)
    {
        const int objectNameInformation = 1;
        var buffer = Marshal.AllocHGlobal(2048);
        try
        {
            if (NtQueryObject(handle, objectNameInformation, buffer, 2048, out _) != 0)
            {
                return "?";
            }

            var length = Marshal.ReadInt16(buffer);
            var characters = Marshal.ReadIntPtr(buffer, nint.Size);
            return length == 0 ? "unnamed" : Marshal.PtrToStringUni(characters, length / 2).Replace('|', ';');
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>"notification" (manual reset) or "synchronization" (auto reset) by NtQueryEvent(EventBasicInformation: EventType, EventState); "?" when it cannot be asked. The state (signaled or not) is not reported: it changes.</summary>
    private static string EventKindOf(nint handle)
    {
        const int eventBasicInformation = 0;
        var buffer = Marshal.AllocHGlobal(16);
        try
        {
            if (NtQueryEvent(handle, eventBasicInformation, buffer, 8, out _) != 0)
            {
                return "?";
            }

            return Marshal.ReadInt32(buffer) switch
            {
                0 => "notification",
                1 => "synchronization",
                _ => "?",
            };
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>The kernel object type of a handle ("Event", "Mutant", "Process", ...), by NtQueryObject(ObjectTypeInformation); "unknown" when it cannot be asked.</summary>
    private static string TypeNameOf(nint handle)
    {
        const int objectTypeInformation = 2;
        var buffer = Marshal.AllocHGlobal(1024);
        try
        {
            if (NtQueryObject(handle, objectTypeInformation, buffer, 1024, out _) != 0)
            {
                return "unknown";
            }

            // The buffer starts with a UNICODE_STRING (length, maximum length, then the pointer to the characters).
            var length = Marshal.ReadInt16(buffer);
            var characters = Marshal.ReadIntPtr(buffer, nint.Size);
            return length == 0 ? "unknown" : Marshal.PtrToStringUni(characters, length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
