using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PcMieru.Link.Tests;

/// <summary>The product client against the real server of the USB side (tests/Shared/usb-link/real_server.py) on loopback.</summary>
public sealed class RealServerTests
{
    private static readonly LinkSettings Settings = Samples.Settings with
    {
        Connect = TimeSpan.FromMinutes(1),
        Request = TimeSpan.FromMinutes(1),
        Transfer = TimeSpan.FromMinutes(2),
        Poll = TimeSpan.FromMilliseconds(100),
        ReconnectWaits = [.. Enumerable.Repeat(TimeSpan.FromMilliseconds(500), 60)],
    };

    [RealServerFact]
    public async Task A_whole_visit_from_hello_to_bye_brings_the_results_home()
    {
        await using var device = await RealServer.StartAsync();
        var folder = Directory.CreateTempSubdirectory("pcmieru-link-real-");
        try
        {
            await using (var pc = await device.ConnectAsync(Settings))
            {
                Assert.Equal(LinkMode.Check, pc.Info.Mode);
                Assert.Null(pc.Status.Erase);
                Assert.Equal("Example Maker", pc.Info.Vendor);
                Assert.Equal("Example Model", pc.Info.Product);
                Assert.NotEmpty(pc.Info.Version);
                Assert.Equal(
                    [new LinkModule("demo", "Sample demo", true), new LinkModule("hand", "Sample hand", false), new LinkModule("link", "Connect to the main PC", false)],
                    pc.Info.Modules);
                Assert.False(pc.Status.Measured);
                Assert.False(pc.Status.Busy);
                Assert.Null(pc.Status.Job);
                await Refused(LinkError.NotMeasured, () => pc.ResultsAsync());
                await Refused(LinkError.NotFound, () => pc.FileAsync(new LinkFile("pcm-condition-20000101-000000.json", 1, new string('0', 64))));
                // The screen with the code must not leave the device.
                await Refused(LinkError.Private, () => pc.PictureAsync());
                await device.SendAsync("home");

                await pc.StartAsync("all");
                await Until(() => pc.Status.Job is { What: "all", Fraction: not null });
                await Refused(LinkError.Busy, () => pc.StartAsync("all"));
                await Refused(LinkError.Busy, () => pc.ResultsAsync());
                await device.SendAsync("release");
                await Until(() => pc.Status is { Job: null, Measured: true, Saved: true });
                Assert.Equal(LinkRecordStatus.Passed, pc.Status.Records["demo"]);

                var revision = pc.Status.Revision;
                await device.SendAsync("shot");
                await Until(() => pc.Status.Revision > revision);

                var files = await pc.ResultsAsync();
                Assert.Equal(["card", "checkup", "condition", "listing", "screen"], files.Select(f => f.Name.Split('-')[1]).Order());
                foreach (var file in files)
                {
                    Assert.Equal(file.Bytes, (await pc.FileAsync(file)).Length);
                }

                Assert.True(LinkReplies.IsPng((await pc.PictureAsync()).Png));

                var saved = await pc.SaveListingAsync(folder.FullName);
                Assert.Empty(saved.Missing);
                Assert.True(saved.HasText);
                Assert.True(saved.HasCard);
                Assert.Null(saved.ConditionError);
                Assert.Equal(ListingCondition.Accepted, saved.ConditionState);
                Assert.Equal(files.Count, saved.Written.Count);
                Assert.Contains("Example Model", Path.GetFileName(saved.Folder), StringComparison.Ordinal);
                Assert.All(saved.Written, name => Assert.True(File.Exists(Path.Combine(saved.Folder, name))));
                Assert.Equal(LinkState.Connected, pc.State);
                Assert.Null(pc.Error);
            }

            // After the goodbye the device takes the next connection.
            await using var next = await device.ConnectWhenFreeAsync(Settings);
            Assert.True(next.Status.Measured);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [RealServerFact]
    public async Task A_running_check_is_cancelled_from_the_main_pc()
    {
        await using var device = await RealServer.StartAsync();
        await using var pc = await device.ConnectAsync(Settings);
        // From the screen of the connection, where a person leaves the device.
        await Refused(LinkError.Refused, () => pc.StartAsync("hand"));
        await pc.StartAsync("demo");
        await Until(() => pc.Status.Job is { What: "demo" });
        await pc.CancelAsync();
        await Until(() => pc.Status.Job is null && pc.Status.Records.Count > 0);
        Assert.Equal(LinkRecordStatus.Cancelled, pc.Status.Records["demo"]);
        await pc.CancelAsync(); // nothing to stop
        Assert.Equal(LinkState.Connected, pc.State);
    }

    [RealServerFact]
    public async Task A_wrong_code_is_told_apart_and_five_of_them_end_the_server()
    {
        await using var device = await RealServer.StartAsync();
        var wrong = ((int.Parse(device.Code) + 1) % 100_000_000).ToString("D8");
        await Refused(LinkError.WrongCode, () => device.ConnectAsync(Settings, wrong));
        await using (var pc = await device.ConnectAsync(Settings))
        {
            Assert.Equal(LinkState.Connected, pc.State);
        }

        for (var i = 0; i < 4; i++)
        {
            await Refused(LinkError.WrongCode, () => device.ConnectAsync(Settings, wrong));
        }

        // The device closes by itself; the right code no longer helps.
        var end = Environment.TickCount64 + 60_000;
        while (true)
        {
            var refused = await Assert.ThrowsAsync<LinkException>(() => device.ConnectAsync(Settings));
            if (refused.Error == LinkError.Unreachable)
            {
                break;
            }

            Assert.True(Environment.TickCount64 < end, "the server did not close");
            await Task.Delay(100);
        }
    }

    [RealServerFact]
    public async Task A_second_connection_is_told_that_the_device_is_in_use()
    {
        await using var device = await RealServer.StartAsync();
        await using var first = await device.ConnectAsync(Settings);
        await Refused(LinkError.InUse, () => device.ConnectAsync(Settings));
        await first.CancelAsync();
        Assert.Equal(LinkState.Connected, first.State);
    }

    [RealServerFact]
    public async Task A_cut_connection_is_remade_with_the_same_code_and_the_job_goes_on()
    {
        await using var device = await RealServer.StartAsync();
        await using var pc = await device.ConnectAsync(Settings);
        var states = new ConcurrentQueue<LinkState>();
        pc.StateChanged += (state, _) => states.Enqueue(state);
        await pc.StartAsync("demo");
        await Until(() => pc.Status.Job is not null);
        await device.SendAsync("cut");
        await Until(() => states.Contains(LinkState.Connected));
        Assert.Equal([LinkState.Reconnecting, LinkState.Connected], states);
        Assert.Equal("demo", pc.Status.Job?.What);
        await device.SendAsync("release");
        await Until(() => pc.Status.Job is null);
        Assert.Equal(LinkRecordStatus.Passed, pc.Status.Records["demo"]);
    }

    [RealServerFact]
    public async Task The_end_of_the_server_closes_the_connection_after_the_tries()
    {
        await using var device = await RealServer.StartAsync();
        await using var pc = await device.ConnectAsync(Settings with { ReconnectWaits = [.. Enumerable.Repeat(TimeSpan.FromMilliseconds(100), 3)] });
        await device.SendAsync("end");
        await Until(() => pc.State == LinkState.Closed);
        Assert.Equal(LinkError.Unreachable, pc.Error);
        await Refused(LinkError.Closed, () => pc.ResultsAsync());
    }

    [RealServerFact]
    public async Task One_permission_erases_one_drive_once_and_the_record_comes_home()
    {
        await using var device = await RealServer.StartAsync("--erase");
        await using var pc = await device.ConnectAsync(Settings);
        var states = new ConcurrentQueue<LinkState>();
        pc.StateChanged += (state, _) => states.Enqueue(state);
        Assert.Equal(LinkMode.Erase, pc.Info.Mode);
        Assert.Equal("Example Model", pc.Info.Product);
        Assert.Empty(pc.Info.Modules);
        Assert.Null(pc.Status.Erase!.Permit);
        Assert.Empty(pc.Status.Erase.Done);

        await device.SendAsync("home");
        await device.SendAsync("allow");
        await Until(() => pc.Status.Erase?.Permit is not null);
        var permit = pc.Status.Erase.Permit!;
        Assert.Equal(256, permit.Drive.Gb);
        Assert.Equal(4, permit.Drive.SerialLast4!.Length);
        Assert.InRange(permit.Seconds, 7100, 7200);
        await Refused(LinkError.Private, () => pc.PictureAsync()); // the whole serial number is near
        // Without the look of this side, so that it is the device that refuses.
        await Refused(LinkError.NotAllowed, () => pc.SendEraseAsync(new string('0', 32), look: null));

        await pc.EraseAsync(permit);
        await Refused(LinkError.NotAllowed, () => pc.SendEraseAsync(permit.Id, look: null)); // used up
        await Until(() => pc.Status.Erase is { Permit: null, Running: not null });
        Assert.Equal(permit.Drive, pc.Status.Erase.Running);
        Assert.Equal("erase", pc.Status.Job?.What);

        // The erasure belongs to the device: it goes on without the connection.
        await device.SendAsync("cut");
        await Until(() => states.Contains(LinkState.Connected));
        Assert.Equal(permit.Drive, pc.Status.Erase!.Running);
        await device.SendAsync("release");
        await Until(() => pc.Status is { Job: null, Saved: true, Erase: { Running: null, Done.Count: 1 } });
        var done = pc.Status.Erase.Done[0];
        Assert.Equal(LinkVerdict.Completed, done.Verdict);
        Assert.Equal(permit.Drive with { Method = done.Drive.Method }, done.Drive);

        var folder = Directory.CreateTempSubdirectory("pcmieru-link-real-");
        try
        {
            var first = await pc.SaveRecordsAsync(folder.FullName);
            Assert.Equal([".json", ".txt"], first.Written.Select(Path.GetExtension).Order());
            Assert.Empty(first.Missing);
            var json = first.Written.Single(name => name.EndsWith(".json", StringComparison.Ordinal));
            using var record = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(first.Folder, json)));
            Assert.Equal("completed", record.RootElement.GetProperty("verdict").GetString());

            var again = await pc.SaveRecordsAsync(folder.FullName);
            Assert.Empty(again.Written);
            Assert.Equal(first.Written, again.Kept);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [RealServerFact]
    public async Task A_permission_ends_with_its_screen_and_with_its_connection()
    {
        await using var device = await RealServer.StartAsync("--erase");
        await using var pc = await device.ConnectAsync(Settings);
        var states = new ConcurrentQueue<LinkState>();
        pc.StateChanged += (state, _) => states.Enqueue(state);
        await device.SendAsync("release"); // an erasure that starts by mistake would end, and show below
        await device.SendAsync("home");

        await device.SendAsync("allow");
        await Until(() => pc.Status.Erase?.Permit is not null);
        var cancelled = pc.Status.Erase!.Permit!;
        await device.SendAsync("back");
        await Refused(LinkError.NotAllowed, () => pc.SendEraseAsync(cancelled.Id, look: null));
        await Until(() => pc.Status.Erase?.Permit is null);

        // The drive and its size are confirmed, but nothing is allowed.
        await device.SendAsync("confirm");
        await Refused(LinkError.NotAllowed, () => pc.SendEraseAsync(cancelled.Id, look: null));
        Assert.Null(pc.Status.Erase?.Permit);
        await device.SendAsync("back");

        await device.SendAsync("allow");
        await Until(() => pc.Status.Erase?.Permit is not null);
        var cut = pc.Status.Erase!.Permit!;
        Assert.NotEqual(cancelled.Id, cut.Id);
        await device.SendAsync("cut");
        await Until(() => states.Contains(LinkState.Connected));
        await Refused(LinkError.NotAllowed, () => pc.SendEraseAsync(cut.Id, look: null));

        Assert.Null(pc.Status.Erase.Permit);
        Assert.Null(pc.Status.Erase.Running);
        Assert.Empty(pc.Status.Erase.Done);
        Assert.Equal(LinkState.Connected, pc.State);
    }

    private static async Task Refused(LinkError why, Func<Task> ask) =>
        Assert.Equal(why, (await Assert.ThrowsAsync<LinkException>(ask)).Error);

    private static async Task Until(Func<bool> condition)
    {
        var end = Environment.TickCount64 + 60_000;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < end, "the expected event did not come");
            await Task.Delay(20);
        }
    }
}

/// <summary>Skipped, with the reason, on a PC that cannot run the Python side.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class RealServerFactAttribute : FactAttribute
{
    public RealServerFactAttribute()
    {
        // ci.yml installs what is needed and sets this, so a missing piece fails there. Skipped on CI, these tests had stayed broken for days.
        Skip = Environment.GetEnvironmentVariable("PCM_REQUIRE_USB_SIDE") == "1" ? null : RealServer.Missing;
    }
}

/// <summary>One run of real_server.py. Disposing ends it.</summary>
internal sealed class RealServer : IAsyncDisposable
{
    private static readonly Lazy<(string? Python, string? Openssl, string? Why)> Tools = new(Find);
    private readonly Process _process;
    private readonly StringBuilder _errors;
    private int _port;

    private RealServer(Process process, StringBuilder errors)
    {
        _process = process;
        _errors = errors;
    }

    public static string? Missing => Tools.Value.Why;

    public string Code { get; private set; } = "";

    public static async Task<RealServer> StartAsync(params string[] more)
    {
        Assert.True(Missing is null, Missing);
        var (process, errors) = Run(Tools.Value.Python!, Tools.Value.Openssl!, more);
        var server = new RealServer(process, errors);
        try
        {
            var hello = await server.ReadAsync();
            server._port = hello.GetProperty("port").GetInt32();
            server.Code = hello.GetProperty("code").GetString()!;
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    public Task<LinkedPc> ConnectAsync(LinkSettings settings, string? code = null) =>
        LinkedPc.ConnectAsync("127.0.0.1", _port, code ?? Code, LinkLanguage.English, settings, CancellationToken.None);

    /// <summary>The device notices a closed connection a moment later and answers "inUse" until then.</summary>
    public async Task<LinkedPc> ConnectWhenFreeAsync(LinkSettings settings)
    {
        var end = Environment.TickCount64 + 60_000;
        while (true)
        {
            try
            {
                return await ConnectAsync(settings);
            }
            catch (LinkException e) when (e.Error == LinkError.InUse && Environment.TickCount64 < end)
            {
                await Task.Delay(50);
            }
        }
    }

    public async Task SendAsync(string word)
    {
        await _process.StandardInput.WriteLineAsync(word);
        await _process.StandardInput.FlushAsync();
        Assert.Equal(word, (await ReadAsync()).GetProperty("done").GetString());
    }

    public async ValueTask DisposeAsync()
    {
        using (_process)
        {
            _process.StandardInput.Close();
            try
            {
                await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(1));
            }
            finally
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
        }
    }

    private async Task<JsonElement> ReadAsync()
    {
        var line = await _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(1));
        if (line is null)
        {
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(1));
            lock (_errors)
            {
                Assert.Fail("the Python side ended: " + _errors);
            }
        }

        using var document = JsonDocument.Parse(line!);
        return document.RootElement.Clone();
    }

    private static (Process Process, StringBuilder Errors) Run(string python, string openssl, params string[] more)
    {
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in (string[])["-X", "utf8", "-B", Path.Combine(Samples.Root, "tests", "Shared", "usb-link", "real_server.py"), openssl, .. more])
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start)!;
        var errors = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            lock (errors)
            {
                errors.AppendLine(e.Data);
            }
        };
        process.BeginErrorReadLine();
        return (process, errors);
    }

    private static (string?, string?, string?) Find()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var git = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git");
        var openssl = folders.Prepend(Path.Combine(git, "usr", "bin")).Prepend(Path.Combine(git, "mingw64", "bin"))
            .FirstOrDefault(f => File.Exists(Path.Combine(f, "openssl.exe")));
        if (openssl is null)
        {
            return (null, null, "openssl.exe was not found (Git for Windows or PATH)");
        }

        // The App Execution Alias of the Store is not a Python.
        var python = folders.Where(f => !f.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.Combine(f, "python.exe"))
            .FirstOrDefault(File.Exists);
        if (python is null)
        {
            return (null, null, "python.exe was not found on PATH");
        }

        var (process, errors) = Run(python, openssl, "--check");
        using (process)
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(120_000))
            {
                process.Kill(entireProcessTree: true);
                return (null, null, "the Python side did not answer the check");
            }

            process.WaitForExit();
            var last = errors.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            return process.ExitCode == 0 ? (python, openssl, null) : (null, null, $"Python cannot run the USB side here: {last}");
        }
    }
}
