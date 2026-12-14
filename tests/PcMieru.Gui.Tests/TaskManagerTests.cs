using System.ComponentModel;

namespace PcMieru.Gui.Tests;

public class TaskManagerTests
{
    [Theory]
    [InlineData(@"C:\Windows\System32\taskmgr.exe", new string[] { "/4" })]
    [InlineData(@"C:\Different Folder\TASKMGR.EXE", new string[] { "/0", "/1", "/9" })]
    [InlineData("TaskMgr.exe", new string[0])]
    public void Task_manager_shortcuts_start_on_processes(string path, string[] suffix)
    {
        Assert.True(GuiArgs.TryParse([path, .. suffix], out var options, out var problem), problem);
        Assert.True(options.FromTaskManager);
        Assert.Equal("processes", options.StartPage);
    }

    [Theory]
    [InlineData(@"C:\Windows\other.exe", "/4")]
    [InlineData("/4")]
    [InlineData("taskmgr.exe", "/10")]
    [InlineData("taskmgr.exe", "--page", "processes")]
    [InlineData("taskmgr.exe", "--measure", "output")]
    public void Unexpected_arguments_are_refused(params string[] args)
    {
        Assert.False(GuiArgs.TryParse(args, out _, out var problem));
        Assert.StartsWith("unknown argument: ", problem);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Only_task_manager_shortcuts_reuse_an_existing_window(bool shortcut, bool found)
    {
        string[] args = shortcut ? ["taskmgr.exe", "/4"] : ["--page", "processes"];
        Assert.True(GuiArgs.TryParse(args, out var options, out _));
        var calls = 0;
        Assert.Equal(shortcut && found, options.TryActivateTaskManagerWindow(() =>
        {
            calls++;
            return found;
        }));
        Assert.Equal(shortcut ? 1 : 0, calls);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, false)]
    public void Windows_task_manager_is_launched_only_via_the_debug_route(bool exists, bool started, bool throws, bool expected)
    {
        const string directory = @"C:\Windows\System32";
        const string exe = directory + @"\Taskmgr.exe";
        var calls = 0;
        var launcher = new TaskManagerLauncher(directory, path =>
        {
            Assert.Equal(exe, path);
            return exists;
        }, (path, flags) =>
        {
            calls++;
            Assert.Equal(exe, path);
            Assert.Equal(0x00000002u, flags);
            return throws ? throw new Win32Exception(5) : started;
        });

        Assert.Equal(expected, launcher.Open());
        Assert.Equal(exists ? 1 : 0, calls);
    }

    [Theory]
    [InlineData(true, @"C:\Windows\System32\Taskmgr.exe", false, true)]
    [InlineData(true, @"c:\windows\system32\TASKMGR.EXE", false, true)]
    [InlineData(false, @"C:\Windows\System32\Taskmgr.exe", false, false)]
    [InlineData(true, @"C:\Windows\explorer.exe", false, false)]
    [InlineData(true, @"C:\Other\System32\Taskmgr.exe", false, false)]
    [InlineData(true, @"C:\Windows\System32\Taskmgr.exe", true, false)]
    [InlineData(true, null, false, false)]
    public void Elevated_launch_by_the_real_task_manager_is_handed_off_once(bool elevated, string? parent, bool chain, bool expected) =>
        Assert.Equal(expected, TaskManagerHandOff.ShouldHandOffToRealTaskManager(elevated, parent, @"C:\Windows\System32", chain));

    [Theory]
    [InlineData(true, null, false, 0.0, true)]
    [InlineData(true, null, false, 19.9, true)]
    [InlineData(true, null, false, -1.9, true)]
    [InlineData(true, null, false, 20.5, false)]
    [InlineData(true, null, false, -2.5, false)]
    [InlineData(true, null, false, null, false)]
    [InlineData(false, null, false, 1.0, false)]
    [InlineData(false, @"C:\Windows\System32\Taskmgr.exe", false, 1.0, false)]
    [InlineData(true, null, true, 1.0, false)]
    [InlineData(true, @"C:\Windows\explorer.exe", true, 1.0, false)]
    [InlineData(true, @"C:\Windows\explorer.exe", false, 1.0, true)]
    [InlineData(true, @"C:\Windows\System32\Taskmgr.exe", false, 99.0, true)]
    public void A_fresh_marker_stands_in_for_a_parent_that_has_already_exited(bool elevated, string? parent, bool chain, double? seconds, bool expected) =>
        Assert.Equal(expected, TaskManagerHandOff.ShouldHandOffToRealTaskManager(elevated, parent, @"C:\Windows\System32", chain,
            seconds is { } s ? TimeSpan.FromSeconds(s) : null));

    [Fact]
    public void The_marker_is_written_read_and_ignored_when_unusable()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pcmieru-marker-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, TaskManagerHandOff.MarkerFileName);
        try
        {
            var now = new DateTime(2026, 12, 13, 1, 2, 3, DateTimeKind.Utc);
            Assert.Null(TaskManagerHandOff.ReadMarkerAge(folder, now));

            TaskManagerHandOff.WriteMarker(folder, now);
            Assert.StartsWith("2026-12-13T01:02:03", File.ReadAllText(file));
            Assert.Equal(TimeSpan.FromSeconds(5), TaskManagerHandOff.ReadMarkerAge(folder, now.AddSeconds(5)));
            Assert.True(File.Exists(file));
            TaskManagerHandOff.DeleteMarker(folder);
            Assert.False(File.Exists(file));

            TaskManagerHandOff.WriteMarker(folder, now);
            Assert.Null(TaskManagerHandOff.ReadMarkerAge(folder, now.AddSeconds(21)));
            Assert.False(File.Exists(file));

            TaskManagerHandOff.WriteMarker(folder, now.AddSeconds(10));
            Assert.Null(TaskManagerHandOff.ReadMarkerAge(folder, now));
            Assert.False(File.Exists(file));

            File.WriteAllText(file, "not a time");
            Assert.Null(TaskManagerHandOff.ReadMarkerAge(folder, now));
            Assert.False(File.Exists(file));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    [Fact]
    public void Writing_the_marker_never_throws_and_the_button_launcher_writes_it_before_starting()
    {
        TaskManagerHandOff.WriteMarker("Z:\\no*such?folder", DateTime.UtcNow);
        var order = new List<string>();
        var launcher = new TaskManagerLauncher(@"C:\Windows\System32", _ => true, (_, _) => { order.Add("start"); return true; }, () => order.Add("marker"));
        Assert.True(launcher.Open());
        Assert.Equal(["marker", "start"], order);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void The_button_leaves_the_hand_off_marker_only_when_it_is_not_elevated(bool elevated, bool markerExpected)
    {
        var folder = Path.Combine(Path.GetTempPath(), "pcmieru-gui-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var launcher = new TaskManagerLauncher(@"C:WindowsSystem32", _ => true, (_, _) => true,
                TaskManagerLauncher.MarkerBeforeStart(() => elevated, folder, () => DateTime.UtcNow));
            Assert.True(launcher.Open());
            Assert.Equal(markerExpected, File.Exists(Path.Combine(folder, TaskManagerHandOff.MarkerFileName)));
            Assert.Equal(markerExpected, TaskManagerHandOff.ReadMarkerAge(folder, DateTime.UtcNow) is not null);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
