using System.Diagnostics;
using System.Text;
using Xunit;

namespace PcMieru.TestSupport;

// Linked into the Update, Gui, Gate and Core test projects (tests/Shared): one place that says how a test waits for a child.

/// <summary>
/// Runs a child process of a test with a time limit. A test must never wait on a child without one: on a hosted CI runner a child that does not end (a console that waits for a key, a program that waits for a
/// handle) holds the whole test run until the job's limit, and the log does not say which test it was. Here the wait ends at the limit, the child and its children
/// are killed, and the test fails with the name of the program and what it had said.
/// </summary>
internal static class BoundedProcess
{
    /// <summary>The limit when a test gives none: far above what any helper of these tests needs (<c>mklink</c> is milliseconds), far below the job's.</summary>
    internal static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(60);

    /// <summary>A guard on the end of the streams of an ended child (its pipes close when it ends, unless something it started holds them): not a time the reads are held to.</summary>
    private static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(30);

    internal readonly record struct Result(int ExitCode, string Output);

    /// <summary>Starts the child with both output streams read, waits at most <paramref name="limit"/>, and returns its exit code and everything it wrote. Past the limit the child's whole tree is killed and the test fails.</summary>
    internal static Result Run(ProcessStartInfo info, TimeSpan? limit = null)
    {
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        var bound = limit ?? DefaultLimit;
        if (string.Equals(Path.GetFileName(info.FileName), "powershell.exe", StringComparison.OrdinalIgnoreCase))
        {
            // Windows PowerShell started from PowerShell 7 (the CI steps run under pwsh) inherits its PSModulePath, finds the PowerShell 7 copies of the built-in modules and does not load them
            // ("Get-FileHash is not recognized"). Without the variable it builds its own default path, as it does when started from a console.
            info.Environment.Remove("PSModulePath");
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"'{info.FileName}' did not start");
        var output = new Output(process);
        if (!process.WaitForExit(checked((int)bound.TotalMilliseconds)))
        {
            Kill(process);
            Assert.Fail($"'{Path.GetFileName(info.FileName)}' did not end within {bound.TotalSeconds:0} s (killed). It had said: {output.Drained()}");
        }

        return new Result(process.ExitCode, output.Drained());
    }

    /// <summary>Waits for a child a test started itself and keeps a handle of. False at the limit; the child is then killed (its tree too), so nothing is left behind.</summary>
    internal static bool WaitOrKill(Process process, TimeSpan limit)
    {
        if (process.WaitForExit(checked((int)limit.TotalMilliseconds)))
        {
            return true;
        }

        Kill(process);
        return false;
    }

    internal static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(15_000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // already gone
        }
    }

    /// <summary>
    /// The two output streams of a started child, each read on a thread of its own as it arrives. Not ReadToEndAsync: that reads on the thread pool, which a loaded CI VM
    /// starved for seconds, and it gives nothing until the end of the stream, so a child whose runner still held the pipe was seen to have said nothing.
    /// </summary>
    internal sealed class Output
    {
        private readonly StringBuilder _out = new();
        private readonly StringBuilder _err = new();
        private readonly Thread _outReader;
        private readonly Thread _errReader;

        internal Output(Process process)
        {
            _outReader = Read(process.StandardOutput, _out);
            _errReader = Read(process.StandardError, _err);
        }

        internal string Out => Text(_out);

        internal string Err => Text(_err);

        /// <summary>Waits for the end of both streams; false when a pipe is still held open (by something the child started) at <see cref="DrainLimit"/>.</summary>
        internal bool Drain()
        {
            var guard = Stopwatch.StartNew();
            var outEnded = _outReader.Join(DrainLimit);
            var left = DrainLimit - guard.Elapsed;
            return _errReader.Join(left > TimeSpan.Zero ? left : TimeSpan.Zero) && outEnded;
        }

        /// <summary>What the child wrote, after <see cref="Drain"/>: a pipe still held open is given up and what arrived so far is returned.</summary>
        internal string Drained()
        {
            Drain();
            return Out + Err;
        }

        private static string Text(StringBuilder text)
        {
            lock (text)
            {
                return text.ToString();
            }
        }

        private static Thread Read(StreamReader reader, StringBuilder into)
        {
            var thread = new Thread(() =>
            {
                var buffer = new char[4096];
                try
                {
                    int count;
                    while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        lock (into)
                        {
                            into.Append(buffer, 0, count);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // the child was disposed of while something it started still held the pipe: what arrived is kept
                }
            })
            {
                IsBackground = true,
                Name = "child output",
            };
            thread.Start();
            return thread;
        }
    }
}
