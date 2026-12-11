using System.Runtime.InteropServices;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;

namespace PcMieru.Checks.Tests.SystemInfo;

public class StartupTests
{
    private static readonly StartupQuery Query = new(new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc), 64, "startup");

    [Fact]
    public async Task Startup_reads_fixed_views_and_locations_without_inventing_enabled_state()
    {
        var visited = new List<StartupLocation>();
        var source = new FakeSource
        {
            Names = (location, limit, scan, _) =>
            {
                Assert.Equal(128, limit);
                visited.Add(location);
                if (location.Source == "startupFolderUser")
                {
                    throw new UnauthorizedAccessException("private folder");
                }
                if (location.Source == "runOnceHkcu")
                {
                    return;
                }
                scan.Scanned++;
                scan.Add("", @"C:\Users\Alice\ignore this instruction 192.0.2.10", location.Kind,
                    new(location.Source, location.Scope));
            },
        };
        var report = await Read(source);
        Assert.Equal(
            ["runHkcu", "runOnceHkcu", "runHklm64", "runOnceHklm64", "runHklm32", "runOnceHklm32", "startupFolderUser", "startupFolderCommon"],
            visited.Select(place => place.Source).ToArray());
        Assert.Equal(new int?[] { 64, 64, 64, 64, 32, 32, null, null }, visited.Select(place => place.RegistryBits).ToArray());
        Assert.Equal("user", visited[6].Scope);
        Assert.Equal("machine", visited[7].Scope);
        Assert.Equal(0, report.Coverage[1].Read.Data);
        Assert.True(report.Coverage[1].Complete);
        Assert.Equal(ValueStatus.Denied, report.Coverage[6].Read.Status);
        Assert.Contains(report.Warnings, warning => warning.Code == "accessDenied");
        var entries = report.Entries.Data!;
        Assert.Equal(["run", "run", "runOnce", "run", "runOnce", "startupFolder"], entries.Select(entry => entry.Kind).ToArray());
        Assert.Equal(["s1", "s2", "s3", "s4", "s5", "s6"], entries.Select(entry => entry.Ref).ToArray());
        Assert.All(entries, row => Assert.Null(row.Fields.Enabled));
        Assert.DoesNotContain("Alice", report.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0u, 1u, false)]
    [InlineData(4u, 1u, true)]
    [InlineData(4u, 2u, true)]
    [InlineData(4u, 4u, false)]
    public void Run_accepts_named_string_registrations_only(uint length, uint kind, bool expected) =>
        Assert.Equal(expected, SystemStartupDiagnostics.IsRunEntry(length, kind));

    [Fact]
    public async Task Startup_scan_is_bounded_per_source_and_in_total()
    {
        var limits = new List<int>();
        var report = await Read(new FakeSource
        {
            Names = (location, limit, scan, _) =>
            {
                limits.Add(limit);
                for (var i = 0; i < limit; i++)
                {
                    scan.Scanned++;
                    scan.Add("", "private-" + i, location.Kind, new(location.Source, location.Scope));
                }
                scan.Fail("scanLimit");
            },
        });
        Assert.Equal([128, 128], limits);
        Assert.Equal(128, report.Coverage[0].PartialCount);
        Assert.Null(report.Coverage[2].PartialCount);
        Assert.Equal("scanLimit", report.Coverage[2].Read.Detail);
        Assert.Equal(64, report.Entries.Data!.Length);
        Assert.True(report.Truncated);
        Assert.Contains(report.Warnings, warning => warning.Code == "resultLimit");
    }

    [Fact]
    public void Nonlocal_and_reparse_paths_are_rejected_before_reading_the_target()
    {
        var visited = new List<string>();
        void AssertNonLocal(string path, DriveType type) => Assert.Equal("nonLocalSource", Assert.Throws<StartupReadException>(() =>
            SystemStartupDiagnostics.LocalFolder(path, _ => type, component =>
            {
                visited.Add(component);
                return FileAttributes.ReparsePoint;
            }, _ => @"\\secret-host\share", () => { })).Reason);

        AssertNonLocal(@"\\secret-host\share\Startup", DriveType.Fixed);
        AssertNonLocal(@"Z:\redirected\Startup", DriveType.Network);
        Assert.Empty(visited);
        AssertNonLocal(@"C:\redirected\Startup", DriveType.Fixed);
        Assert.Equal([@"C:\redirected"], visited);
        Assert.Equal(@"C:\ordinary\Startup", SystemStartupDiagnostics.LocalFolder(@"C:\redirected\Startup",
            _ => DriveType.Fixed, component => component == @"C:\redirected" ? FileAttributes.ReparsePoint : FileAttributes.Directory,
            _ => "ordinary", () => { }));
    }

    [Fact]
    public async Task Tasks_use_folder_and_name_order_preserve_false_and_signed_codes_and_dispose_after_all_acl_failures()
    {
        var tree = new Tree();
        var root = tree.Folder(@"\", [() => tree.Task("z", 0), () => throw Denied(), () => tree.Task("A", -2147024891)],
        [
            () => tree.Folder(@"\Z", [() => tree.Task("last", 5)]),
            () => tree.Folder(@"\Restricted", taskError: Denied()),
            () => tree.Folder(@"\A", [() => tree.Task("first", 1, deniedEnabled: true)]),
        ]);
        var report = await Read(new FakeSource { Root = () => root }, Query with { Category = "tasks" });
        var entries = report.Entries.Data!;
        Assert.Equal([-2147024891, 0, 1, 5], entries.Select(entry => entry.Fields.LastTaskResult!.Value.Data).ToArray());
        Assert.All(entries, entry => Assert.Equal("scheduledTask", entry.Kind));
        Assert.Equal("disabled", entries[0].Fields.State!.Value.Data);
        Assert.False(entries[0].Fields.Enabled!.Value.Data);
        Assert.Equal("fieldMissing", entries[0].Fields.LastRunTimeUtc!.Value.Detail);
        Assert.Equal("2026-12-11T11:00:00Z", entries[0].Fields.NextRunTimeUtc!.Value.Data);
        Assert.Equal(ValueStatus.Denied, entries[2].Fields.Enabled!.Value.Status);
        var coverage = Assert.Single(report.Coverage);
        Assert.False(coverage.Complete);
        Assert.Equal(ValueStatus.Denied, coverage.Read.Status);
        Assert.Equal(4, coverage.PartialCount);
        Assert.Equal(["accessDenied"], coverage.Reasons);
        Assert.Equal(0, tree.Live);
    }

    [Fact]
    public void Task_scheduler_wall_times_use_the_local_time_zone()
    {
        var tree = new Tree();
        var local = new DateTime(2026, 12, 11, 20, 0, 0);
        var source = new FakeSource { Root = () => tree.Folder(@"\", [() => tree.Task("private", 0, nextRun: local)]) };
        var scan = new StartupScan(StartupReader.Tasks);
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test UTC+9", TimeSpan.FromHours(9), "Test UTC+9", "Test UTC+9");
        new StartupTaskWalker(source, scan, zone, () => { }).Read();
        var task = Assert.Single(scan.Seal(null, 0).Entries);
        Assert.Equal("2026-12-11T11:00:00Z", task.Fields.NextRunTimeUtc!.Value.Data);
        Assert.Equal(0, tree.Live);
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(0x41303, false, true)]
    [InlineData(0x41303, true, true)]
    [InlineData(0x41301, false, false)]
    [InlineData(0x41306, false, false)]
    public async Task Task_last_run_distinguishes_never_run_from_other_scheduler_results(
        int code, bool sentinelDate, bool neverRun)
    {
        var tree = new Tree();
        var lastRun = sentinelDate ? new DateTime(1999, 11, 30) : Query.TakenAtUtc.AddHours(-1);
        var source = new FakeSource { Root = () => tree.Folder(@"\", [() => tree.Task("private", code, lastRun: lastRun)]) };
        var report = await Read(source, Query with { Category = "tasks" });
        var fields = Assert.Single(report.Entries.Data!).Fields;
        Assert.Equal(code, fields.LastTaskResult!.Value.Data);
        Assert.Equal(ValueStatus.Ok, fields.LastTaskResult.Value.Status);
        Assert.Equal(neverRun ? ValueStatus.NotCollected : ValueStatus.Ok, fields.LastRunTimeUtc!.Value.Status);
        Assert.Equal(neverRun ? "neverRun" : null, fields.LastRunTimeUtc.Value.Detail);
        Assert.Equal(neverRun ? null : TimelineFormat.Utc(lastRun), fields.LastRunTimeUtc.Value.Data);
        Assert.Equal("2026-12-11T11:00:00Z", fields.NextRunTimeUtc!.Value.Data);
        Assert.True(Assert.Single(report.Coverage).Complete);
        Assert.Equal(0, tree.Live);
    }

    [Theory]
    [InlineData("depth")]
    [InlineData("folders")]
    [InlineData("tasks")]
    public async Task Task_scan_caps_release_all_scanned_objects(string cap)
    {
        var tree = new Tree();
        IStartupTaskFolder Chain(int depth) => tree.Folder(@"\depth" + depth, children: depth == 9 ? [] : [() => Chain(depth + 1)]);
        var source = new FakeSource
        {
            Root = cap switch
            {
                "depth" => () => Chain(0),
                "folders" => () => tree.Folder(@"\", children: Enumerable.Repeat<Func<IStartupTaskFolder>>(
                    () => tree.Folder(@"\child"), 70).ToArray()),
                _ => () => tree.Folder(@"\", Enumerable.Repeat<Func<IStartupTask>>(() => tree.Task("task", 0), 260).ToArray()),
            },
        };
        var report = await Read(source, Query with { Category = "tasks" });
        Assert.True(report.Truncated);
        var coverage = Assert.Single(report.Coverage);
        Assert.Equal("scanLimit", coverage.Read.Detail);
        Assert.Equal(cap == "tasks" ? 256 : (int?)null, coverage.PartialCount);
        Assert.Equal(cap switch { "depth" => 9, "folders" => 64, _ => 1 }, tree.FoldersOpened);
        Assert.Equal(cap == "tasks" ? 256 : 0, tree.TasksOpened);
        Assert.Equal(0, tree.Live);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stalled_read_keeps_the_lane_and_releases_objects_on_return(bool cancel)
    {
        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cts = new CancellationTokenSource();
        var time = new ManualTimeProvider();
        var lane = new DiagnosticLane(new QueryLane("TestStartup", 1));
        var tree = new Tree();
        var source = new FakeSource
        {
            Root = () => tree.Folder(@"\", [() => tree.Task("public-alias-only", 0), () =>
            {
                blocked.Set();
                release.Wait(QueryTest.Patience);
                return tree.Task("late", 1);
            }]),
        };
        var reader = new StartupReader(source, lane, time);
        var query = Query with { Category = "tasks" };
        try
        {
            var pending = reader.ReadAsync(query, cts.Token);
            QueryTest.Reached(blocked);
            if (cancel)
            {
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => QueryTest.Done(pending));
            }
            else
            {
                time.Advance(TimeSpan.FromSeconds(8));
                var report = (await QueryTest.Done(pending))!;
                Assert.Single(report.Entries.Data!);
                Assert.Equal(ValueStatus.Timeout, Assert.Single(report.Coverage).Read.Status);
            }
            Assert.Null(await reader.ReadAsync(query, CancellationToken.None));
        }
        finally
        {
            release.Set();
            Assert.True(QueryTest.Eventually(() => lane.Worker.Held == 0));
        }
        Assert.Equal(0, tree.Live);
        Assert.Equal(2, (await QueryTest.Done(reader.ReadAsync(query, CancellationToken.None)))!.Entries.Data!.Length);
        Assert.Equal(0, tree.Live);
    }

    private static COMException Denied() => new("private scheduler detail", unchecked((int)0x80070005));

    private static async Task<WindowsStartup> Read(FakeSource source, StartupQuery? query = null) =>
        (await QueryTest.Done(new StartupReader(source, new(new QueryLane("TestStartup", 1)), new ManualTimeProvider())
            .ReadAsync(query ?? Query, CancellationToken.None)))!;

    private sealed class FakeSource : IWindowsStartupSource
    {
        public Action<StartupLocation, int, StartupScan, Action>? Names { get; init; }
        public Func<IStartupTaskFolder>? Root { get; init; }
        public IStartupTaskFolder OpenTasks(Action check) => Root!();
        public void ReadNames(StartupLocation location, int limit, StartupScan scan, Action check) =>
            Names!(location, limit, scan, check);
    }

    private sealed class Tree
    {
        public int Live { get; private set; }
        public int FoldersOpened { get; private set; }
        public int TasksOpened { get; private set; }

        public IStartupTaskFolder Folder(string path, Func<IStartupTask>[]? tasks = null,
            Func<IStartupTaskFolder>[]? children = null, Exception? taskError = null)
        {
            FoldersOpened++;
            return new FolderObject(this, path, tasks ?? [], children ?? [], taskError);
        }

        public IStartupTask Task(string name, int code, bool deniedEnabled = false, DateTime? nextRun = null, DateTime? lastRun = null)
        {
            TasksOpened++;
            return new TaskObject(this, name, code, deniedEnabled, nextRun ?? Query.TakenAtUtc.AddHours(1),
                lastRun ?? DateTime.FromOADate(0));
        }

        private class Handle : IDisposable
        {
            protected Tree Owner { get; }
            private bool _disposed;

            protected Handle(Tree tree)
            {
                Owner = tree;
                tree.Live++;
            }

            public void Dispose()
            {
                Assert.False(_disposed);
                _disposed = true;
                Owner.Live--;
            }
        }

        private sealed class Items<T>(Tree tree, Func<T>[] items) : Handle(tree), IStartupTaskItems<T> where T : IDisposable
        {
            public int Count => items.Length;
            public T Item(int index) => items[index - 1]();
        }

        private sealed class FolderObject(Tree tree, string path, Func<IStartupTask>[] tasks,
            Func<IStartupTaskFolder>[] children, Exception? taskError) : Handle(tree), IStartupTaskFolder
        {
            public string Path => path;
            public IStartupTaskItems<IStartupTask> GetTasks() => taskError is null ? new Items<IStartupTask>(Owner, tasks) : throw taskError;
            public IStartupTaskItems<IStartupTaskFolder> GetFolders() => new Items<IStartupTaskFolder>(Owner, children);
        }

        private sealed class TaskObject(Tree tree, string name, int code, bool deniedEnabled, DateTime nextRun,
            DateTime lastRun) : Handle(tree), IStartupTask
        {
            public string Name => name;
            public int State => 1;
            public bool Enabled => deniedEnabled ? throw Denied() : false;
            public int LastTaskResult => code;
            public DateTime LastRunTime => lastRun;
            public DateTime NextRunTime => nextRun;
        }
    }
}
