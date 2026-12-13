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
}
