using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using PcMieru.Core.Siblings;

namespace PcMieru.Gui.Tests;

/// <summary>
/// "Always start as administrator" (docs/ADMIN.md): the decision, the quoting of the arguments, a refused or failed prompt, the setting and its words, and the hint on what administrator rights add.
/// Nothing here shows a UAC prompt: the start is a fake, or a real <see cref="ShellRunasStarter"/> whose process-starting call is replaced by a function that only looks at what it was given.
/// </summary>
public sealed class AdminRelaunchTests
{
    private sealed class FakeStarter(ElevatedStart result) : IElevatedStarter
    {
        public List<(string Exe, string Arguments, string Directory, string Name, string Value)> Calls { get; } = [];

        public ElevatedStart Start(string exePath, string arguments, string workingDirectory, string markName, string markValue)
        {
            Calls.Add((exePath, arguments, workingDirectory, markName, markValue));
            return result;
        }
    }

    private static string Exe => Path.Combine(Path.GetTempPath(), "PC Mieru test", "PCMieru.exe");

    // ---- the decision: every combination ----

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, false)]
    public void The_decision_is_yes_only_for_option_on_not_elevated_and_no_mark(bool optionOn, bool elevated, bool mark, bool expected)
    {
        Assert.Equal(expected, AdminRelaunch.ShouldRelaunch(optionOn, elevated, mark));

        // The same table through the whole routine, with a fake start: it starts exactly when the decision is yes, and then the caller ends.
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var ended = AdminRelaunch.TryRelaunch(["--page", "processes"], optionOn, () => elevated, name => name == AdminRelaunch.MarkVariable && mark ? "1" : null,
            starter, Exe, "C:\\work", _ => Assert.Fail("nothing should be logged"));
        Assert.Equal(expected, ended);
        Assert.Equal(expected ? 1 : 0, starter.Calls.Count);
    }

    [Fact]
    public void With_the_option_off_nothing_is_asked_or_started()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var ended = AdminRelaunch.TryRelaunch(["a"], optionOn: false,
            () => throw new InvalidOperationException("the token must not be read"),
            _ => throw new InvalidOperationException("the environment must not be read"),
            starter, Exe, "C:\\work", _ => throw new InvalidOperationException("nothing is logged"));
        Assert.False(ended);
        Assert.Empty(starter.Calls);
    }

    [Fact]
    public void The_start_gets_the_same_arguments_the_loop_mark_and_the_working_folder()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        Assert.True(AdminRelaunch.TryRelaunch([@"C:\Windows\system32\taskmgr.exe", "/4"], true, () => false, _ => null, starter, Exe, @"C:\work", _ => { }));
        var call = Assert.Single(starter.Calls);
        Assert.Equal(Exe, call.Exe);
        Assert.Equal(@"C:\Windows\system32\taskmgr.exe /4", call.Arguments);
        Assert.Equal(@"C:\work", call.Directory);
        Assert.Equal(("PCMI_ADMIN_RELAUNCH", "1"), (call.Name, call.Value));
    }

    // ---- a refused prompt and other failures: carry on with normal rights ----

    [Fact]
    public void A_refused_prompt_carries_on_without_a_word()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Declined));
        var logged = new List<string>();
        Assert.False(AdminRelaunch.TryRelaunch([], true, () => false, _ => null, starter, Exe, @"C:\work", logged.Add));
        Assert.Single(starter.Calls);
        Assert.Empty(logged);
    }

    [Fact]
    public void Another_failure_carries_on_and_leaves_one_line()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Failed, "Win32Exception the file is gone"));
        var logged = new List<string>();
        Assert.False(AdminRelaunch.TryRelaunch([], true, () => false, _ => null, starter, Exe, @"C:\work", logged.Add));
        var line = Assert.Single(logged);
        Assert.Contains("the file is gone", line, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_program_path_carries_on_and_leaves_one_line()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var logged = new List<string>();
        Assert.False(AdminRelaunch.TryRelaunch([], true, () => false, _ => null, starter, null, @"C:\work", logged.Add));
        Assert.Empty(starter.Calls);
        Assert.Single(logged);
    }

    // ---- the real starter, with the process-starting call replaced ----

    private sealed class FakeEnvironment
    {
        public Dictionary<string, string?> Values { get; } = [];

        public string? Get(string name) => Values.GetValueOrDefault(name);

        public void Set(string name, string? value) => Values[name] = value;
    }

    [Fact]
    public void The_real_starter_asks_for_runas_through_the_shell_with_the_mark_only_while_it_starts()
    {
        var env = new FakeEnvironment();
        ProcessStartInfo? seen = null;
        string? markWhileStarting = "unset";
        var starter = new ShellRunasStarter(info =>
        {
            seen = info;
            markWhileStarting = env.Get(AdminRelaunch.MarkVariable);
            return null;
        }, env.Get, env.Set);

        var result = starter.Start(Exe, "/4", @"C:\work", AdminRelaunch.MarkVariable, "1");

        Assert.Equal(ElevatedStartStatus.Started, result.Status);
        Assert.NotNull(seen);
        Assert.Equal("runas", seen.Verb);
        Assert.True(seen.UseShellExecute);
        Assert.Equal(Exe, seen.FileName);
        Assert.Equal("/4", seen.Arguments);
        Assert.Equal(@"C:\work", seen.WorkingDirectory);
        Assert.Equal("1", markWhileStarting);
        Assert.Null(env.Get(AdminRelaunch.MarkVariable));
    }

    [Fact]
    public void The_real_starter_puts_back_an_earlier_mark_value()
    {
        var env = new FakeEnvironment();
        env.Set(AdminRelaunch.MarkVariable, "earlier");
        new ShellRunasStarter(_ => null, env.Get, env.Set).Start(Exe, "", @"C:\work", AdminRelaunch.MarkVariable, "1");
        Assert.Equal("earlier", env.Get(AdminRelaunch.MarkVariable));
    }

    [Fact]
    public void Error_1223_from_the_shell_is_a_refusal_and_any_other_error_is_a_failure()
    {
        var env = new FakeEnvironment();
        var declined = new ShellRunasStarter(_ => throw new Win32Exception(1223), env.Get, env.Set).Start(Exe, "", @"C:\work", AdminRelaunch.MarkVariable, "1");
        Assert.Equal(ElevatedStartStatus.Declined, declined.Status);
        Assert.Null(env.Get(AdminRelaunch.MarkVariable));

        var failed = new ShellRunasStarter(_ => throw new Win32Exception(2), env.Get, env.Set).Start(Exe, "", @"C:\work", AdminRelaunch.MarkVariable, "1");
        Assert.Equal(ElevatedStartStatus.Failed, failed.Status);
        Assert.False(string.IsNullOrEmpty(failed.Detail));
        Assert.Null(env.Get(AdminRelaunch.MarkVariable));
    }

    // ---- the quoting of the arguments: what goes in is what comes out ----

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);

    /// <summary>What the next program sees: the line read back by the Windows parser (the first word is the program, as on a real command line).</summary>
    private static string[] ReadBack(string line)
    {
        var pointer = CommandLineToArgvW("x.exe " + line, out var count);
        Assert.NotEqual(0, pointer);
        try
        {
            var all = new string[count];
            for (var i = 0; i < count; i++)
            {
                all[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * nint.Size))!;
            }

            return all[1..];
        }
        finally
        {
            LocalFree(pointer);
        }
    }

    public static TheoryData<string[]> ArgumentLists => new()
    {
        new[] { @"C:\Windows\system32\taskmgr.exe", "/4" },
        new[] { @"C:\Program Files\PC Mieru\PCMieru.exe", "--page", "processes" },
        new[] { @"C:\dir with space\", "x" },
        new[] { "a\"b", "c d", "" },
        new[] { @"a\\""b", @"\\server\share name\", "tab\there" },
        new[] { "--measure", @"C:\out dir\marks.txt", "--language", "ja" },
        new[] { "日本語 の パス", "end\\" },
        Array.Empty<string>(),
    };

    [Theory]
    [MemberData(nameof(ArgumentLists))]
    public void Quoting_and_reading_back_gives_the_same_arguments(string[] args)
    {
        Assert.Equal(args, ReadBack(AdminRelaunch.JoinArguments(args)));
    }

    [Fact]
    public void The_task_manager_route_keeps_its_exact_command_line()
    {
        Assert.Equal(@"C:\Windows\system32\taskmgr.exe /4", AdminRelaunch.JoinArguments([@"C:\Windows\system32\taskmgr.exe", "/4"]));
        Assert.Equal("\"C:\\Program Files\\x\\taskmgr.exe\" /4", AdminRelaunch.JoinArguments([@"C:\Program Files\x\taskmgr.exe", "/4"]));
    }

    // ---- the setting ----

    [Fact]
    public void The_setting_is_off_by_default_is_saved_and_read_back_and_unknown_lines_survive()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcmieru-gui-tests-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "gui.ini");
        try
        {
            Assert.False(new GuiSettings().AdminAlways);
            Assert.False(GuiIniFile.ReadAdminAlways(path));

            var settings = new GuiSettings(path) { AdminAlways = true };
            settings.Apply("future.key=kept");
            settings.Save();
            Assert.Contains("admin.always=1", File.ReadAllLines(path));
            Assert.True(GuiSettings.Load(path).AdminAlways);
            Assert.True(GuiIniFile.ReadAdminAlways(path));
            Assert.Contains("future.key=kept", File.ReadAllLines(path));

            new GuiSettings(path) { AdminAlways = false }.Save();
            Assert.Contains("admin.always=0", File.ReadAllLines(path));
            Assert.False(GuiSettings.Load(path).AdminAlways);
            Assert.False(GuiIniFile.ReadAdminAlways(path));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("admin.always=1", true)]
    [InlineData("admin.always=0", false)]
    [InlineData("admin.always=yes", false)]
    [InlineData("admin.always=1\nadmin.always=0", false)]
    [InlineData("admin.always=0\nadmin.always=1", true)]
    [InlineData("language=ja\r\nadmin.always = 1\r\n", true)]
    [InlineData("ADMIN.ALWAYS=1", false)]
    [InlineData("", false)]
    public void The_early_reader_and_the_settings_object_read_the_key_the_same_way(string text, bool expected)
    {
        var path = Path.Combine(Path.GetTempPath(), "pcmieru-adminini-" + Guid.NewGuid().ToString("N") + ".ini");
        try
        {
            File.WriteAllText(path, text);
            Assert.Equal(expected, GuiIniFile.ReadAdminAlways(path));
            Assert.Equal(expected, GuiSettings.Load(path).AdminAlways);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(Language.Ja, "常に管理者で起動する", "UAC", "チェックを外します", "次回の起動から")]
    [InlineData(Language.En, "Always start as administrator", "UAC", "Uncheck to go back", "next start")]
    public void The_check_box_is_off_follows_the_setting_and_says_what_it_does_in_both_languages(Language language, string text, string uac, string undo, string later)
    {
        using var _ = Harness.Locale(language);
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        using var pump = new SnapshotPump(services);
        using var theme = new ThemeService(ThemeMode.Light);
        var context = new GuiContext(services, pump, theme, new GuiSettings());
        using var page = new SettingsPage(context);

        Assert.False(page.AdminAlwaysBox.Checked);
        Assert.StartsWith(text, page.AdminAlwaysBox.Text, StringComparison.Ordinal);
        var tip = Strings.Get("gui.settings.admin.always.tip");
        Assert.Contains(uac, tip, StringComparison.Ordinal);
        Assert.Contains(undo, tip, StringComparison.Ordinal);
        Assert.Contains(later, tip, StringComparison.Ordinal);

        page.AdminAlwaysBox.Checked = true;
        Assert.True(context.Settings.AdminAlways);
        page.AdminAlwaysBox.Checked = false;
        Assert.False(context.Settings.AdminAlways);

        context.Settings.AdminAlways = true;
        context.SetAdminAlways(false);
        Assert.False(context.Settings.AdminAlways);
        Assert.False(string.IsNullOrWhiteSpace(page.AdminList.Text));
        Assert.DoesNotContain("[gui.", page.AdminList.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_new_string_has_both_languages()
    {
        foreach (var key in new[] { "gui.admin.hint", "gui.settings.admin.always", "gui.settings.admin.always.tip", "gui.settings.admin.list" })
        {
            var entry = Assert.Single(SettingsStrings.All, e => e.Key == key);
            Assert.False(string.IsNullOrWhiteSpace(entry.Ja), key);
            Assert.False(string.IsNullOrWhiteSpace(entry.En), key);
            Assert.NotEqual(entry.Ja, entry.En);
        }
    }

    // ---- the hint: only for what the code shows needs administrator rights, never to an elevated process ----

    [Theory]
    [InlineData(NetMeterStatus.Off, true)]
    [InlineData(NetMeterStatus.Declined, true)]
    [InlineData(NetMeterStatus.Failed, true)]
    [InlineData(NetMeterStatus.Starting, false)]
    [InlineData(NetMeterStatus.Running, false)]
    [InlineData(NetMeterStatus.Unsupported, false)]
    public void The_network_hint_is_for_the_states_that_wait_for_a_permission_and_not_when_elevated(NetMeterStatus status, bool hinted)
    {
        using var _ = Harness.Locale(Language.Ja);
        var hint = Strings.Get("gui.admin.hint");
        Assert.Equal("管理者で起動すると読めます", hint);

        var shown = AdminHint.ForNetMeter("tip", status, elevated: false);
        Assert.Equal(hinted, shown.Contains(hint, StringComparison.Ordinal));
        Assert.StartsWith("tip", shown, StringComparison.Ordinal);

        Assert.Equal("tip", AdminHint.ForNetMeter("tip", status, elevated: true));
    }

    [Fact]
    public void The_hint_reads_the_token_through_one_replaceable_probe_and_the_storage_notice_follows_it()
    {
        using var _ = Harness.Locale(Language.En);
        var before = AdminHint.ElevatedProbe;
        try
        {
            AdminHint.ElevatedProbe = () => true;
            Assert.True(AdminHint.Elevated);
            Assert.Equal(string.Empty, AdminHint.ForDeniedDisk(AdminHint.Elevated));
            Assert.Equal("tip", AdminHint.ForNetMeter("tip", NetMeterStatus.Off));

            AdminHint.ElevatedProbe = () => false;
            Assert.Equal("Readable when started as administrator", AdminHint.ForDeniedDisk(AdminHint.Elevated));
            Assert.Equal("tip" + Environment.NewLine + "Readable when started as administrator", AdminHint.ForNetMeter("tip", NetMeterStatus.Declined));
        }
        finally
        {
            AdminHint.ElevatedProbe = before;
        }
    }

    [Fact]
    public void The_meter_button_tip_carries_the_hint_only_without_elevation()
    {
        using var _ = Harness.Locale(Language.En);
        var before = AdminHint.ElevatedProbe;
        try
        {
            var plain = NetMeterUi.ButtonTip(new NetMeterState(NetMeterStatus.Off));
            AdminHint.ElevatedProbe = () => true;
            Assert.Equal(plain, AdminHint.ForNetMeter(plain, NetMeterStatus.Off));
            AdminHint.ElevatedProbe = () => false;
            Assert.EndsWith(Strings.Get("gui.admin.hint"), AdminHint.ForNetMeter(plain, NetMeterStatus.Off), StringComparison.Ordinal);
        }
        finally
        {
            AdminHint.ElevatedProbe = before;
        }
    }
}
