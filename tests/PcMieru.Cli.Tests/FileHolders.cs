using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PcMieru.Cli.Tests;

/// <summary>
/// Test-only diagnostics: which processes hold a file open right now, by the Windows Restart Manager (RmGetList). Used to put the culprit
/// (an antivirus, the indexer, this very process) into the message of a failed file test. Best effort: it never throws, and it says so
/// when it could not ask. A holder that let go before the question is asked is not listed.
/// </summary>
internal static class FileHolders
{
    private const int ErrorMoreData = 234;
    private const int CchRmSessionKey = 32;

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int ProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string AppName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string ServiceShortName;

        public int ApplicationType;
        public uint AppStatus;
        public uint TsSessionId;

        [MarshalAs(UnmanagedType.Bool)]
        public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, System.Text.StringBuilder key);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint files, string[] fileNames, uint apps, RmUniqueProcess[]? applications, uint services, string[]? serviceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[]? info, out uint rebootReasons);

    /// <summary>One line per file: the names (and ids) of the processes holding it, "none" or "could not ask (code)".</summary>
    public static string Describe(params string[] files)
    {
        var lines = new List<string>();
        foreach (var file in files)
        {
            lines.Add(Path.GetFileName(file) + ": " + Holders(file));
        }

        return string.Join("; ", lines);
    }

    private static string Holders(string file)
    {
        uint session = 0;
        try
        {
            var key = new System.Text.StringBuilder(CchRmSessionKey + 1);
            var rc = RmStartSession(out session, 0, key);
            if (rc != 0)
            {
                return "could not ask (RmStartSession " + rc + ")";
            }

            rc = RmRegisterResources(session, 1, [file], 0, null, 0, null);
            if (rc != 0)
            {
                return "could not ask (RmRegisterResources " + rc + ")";
            }

            uint count = 0;
            rc = RmGetList(session, out var needed, ref count, null, out _);
            if (rc == 0)
            {
                return "none";
            }

            if (rc != ErrorMoreData)
            {
                return "could not ask (RmGetList " + rc + ")";
            }

            var info = new RmProcessInfo[needed + 4];
            count = (uint)info.Length;
            rc = RmGetList(session, out _, ref count, info, out _);
            if (rc != 0)
            {
                return "could not ask (RmGetList " + rc + ")";
            }

            var self = Environment.ProcessId;
            return count == 0
                ? "none"
                : string.Join(", ", info.Take((int)count).Select(p => p.AppName + " (pid " + p.Process.ProcessId + (p.Process.ProcessId == self ? ", this test process" : "") + ")"));
        }
        catch (Exception e)
        {
            return "could not ask (" + e.GetType().Name + ")";
        }
        finally
        {
            if (session != 0)
            {
                _ = RmEndSession(session);
            }
        }
    }
}
