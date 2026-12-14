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

    private sealed class ThrowingStarter : IElevatedStarter
    {
        public ElevatedStart Start(string exePath, string arguments, string workingDirectory, string markName, string markValue) =>
            throw new InvalidOperationException("the start blew up");
    }

    private sealed class FakeMark(bool fresh = false) : IRelaunchMark
    {
        public bool Fresh { get; set; } = fresh;

        public int Writes { get; private set; }

        public int Clears { get; private set; }

        public int FreshChecks { get; private set; }

        public bool IsFresh()
        {
            FreshChecks++;
            return Fresh;
        }

        public void Write()
        {
            Writes++;
            Fresh = true;
        }

        public void Clear()
        {
            Clears++;
            Fresh = false;
        }
    }

    private static string Exe => Path.Combine(Path.GetTempPath(), "PC Mieru test", "PCMieru.exe");

    // ---- the decision: every combination (option x elevated x environment mark x marker file) ----

    public static TheoryData<bool, bool, bool, bool, bool> DecisionTable()
    {
        var data = new TheoryData<bool, bool, bool, bool, bool>();
        foreach (var optionOn in new[] { true, false })
        {
            foreach (var elevated in new[] { true, false })
            {
                foreach (var environmentMark in new[] { true, false })
                {
                    foreach (var fileMark in new[] { true, false })
                    {
                        // Yes only when the option is on, this process is NOT elevated, and neither helper mark is present.
                        data.Add(optionOn, elevated, environmentMark, fileMark, optionOn && !elevated && !environmentMark && !fileMark);
                    }
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(DecisionTable))]
    public void The_decision_is_yes_only_for_option_on_not_elevated_and_no_mark_of_either_kind(bool optionOn, bool elevated, bool environmentMark, bool fileMark, bool expected)
    {
        Assert.Equal(expected, AdminRelaunch.ShouldRelaunch(optionOn, elevated, environmentMark, fileMark));

        // The same table through the whole routine, with a fake start: it starts exactly when the decision is yes, and then the caller ends.
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var mark = new FakeMark(fileMark);
        var logged = new List<string>();
        var ended = AdminRelaunch.TryRelaunch(["--page", "processes"], () => optionOn, () => elevated, name => name == AdminRelaunch.MarkVariable && environmentMark ? "1" : null,
            mark, starter, Exe, "C:\\work", logged.Add);
        Assert.Equal(expected, ended);
        Assert.Empty(logged);
        Assert.Equal(expected ? 1 : 0, starter.Calls.Count);
    }

    [Fact]
    public void An_elevated_process_is_the_main_guard_even_when_no_mark_of_any_kind_arrived()
    {
        // Windows rebuilt the child's environment and no file is there: the child is elevated, so it stops by itself.
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var logged = new List<string>();
        Assert.False(AdminRelaunch.TryRelaunch(["a"], () => true, () => true, _ => null, new FakeMark(), starter, Exe, @"C:\work", logged.Add));
        Assert.Empty(starter.Calls);
        Assert.Empty(logged);
    }

    [Fact]
    public void With_the_option_off_nothing_is_asked_or_started()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var mark = new FakeMark(fresh: true);
        var logged = new List<string>();

        // Counted, not thrown: TryRelaunch swallows every exception, so a throw here would pass unseen.
        var tokenReads = 0;
        var environmentReads = 0;
        var ended = AdminRelaunch.TryRelaunch(["a"], () => false,
            () =>
            {
                tokenReads++;
                return false;
            },
            _ =>
            {
                environmentReads++;
                return null;
            },
            mark, starter, Exe, "C:\\work", logged.Add);
        Assert.False(ended);
        Assert.Empty(starter.Calls);
        Assert.Equal(0, tokenReads);
        Assert.Equal(0, environmentReads);
        Assert.Empty(logged);
        Assert.Equal((0, 0, 0), (mark.Writes, mark.Clears, mark.FreshChecks));
        Assert.True(mark.Fresh);
    }

    [Fact]
    public void The_start_gets_the_same_arguments_the_loop_mark_and_the_working_folder()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var mark = new FakeMark();
        Assert.True(AdminRelaunch.TryRelaunch([@"C:\Windows\system32\taskmgr.exe", "/4"], () => true, () => false, _ => null, mark, starter, Exe, @"C:\work", _ => { }));
        var call = Assert.Single(starter.Calls);
        Assert.Equal(Exe, call.Exe);
        Assert.Equal(@"C:\Windows\system32\taskmgr.exe /4", call.Arguments);
        Assert.Equal(@"C:\work", call.Directory);
        Assert.Equal(("PCMI_ADMIN_RELAUNCH", "1"), (call.Name, call.Value));

        // The marker file is written before the start and stays for the elevated copy, which removes it.
        Assert.Equal(1, mark.Writes);
        Assert.True(mark.Fresh);
    }

    [Fact]
    public void An_elevated_copy_removes_the_marker_file_when_it_starts()
    {
        var mark = new FakeMark(fresh: true);
        Assert.False(AdminRelaunch.TryRelaunch([], () => true, () => true, _ => null, mark, new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started)), Exe, @"C:\work", _ => { }));
        Assert.False(mark.Fresh);
        Assert.Equal(1, mark.Clears);
    }

    [Fact]
    public void A_fresh_marker_file_stops_a_start_with_normal_rights_without_asking_again()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var mark = new FakeMark(fresh: true);
        var logged = new List<string>();
        Assert.False(AdminRelaunch.TryRelaunch([], () => true, () => false, _ => null, mark, starter, Exe, @"C:\work", logged.Add));
        Assert.Empty(starter.Calls);
        Assert.Empty(logged);
        Assert.Equal(0, mark.Writes);
    }

    // ---- a refused prompt and other failures: carry on with normal rights ----

    [Fact]
    public void A_refused_prompt_carries_on_without_a_word_and_takes_the_marker_back()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Declined));
        var logged = new List<string>();
        var mark = new FakeMark();
        Assert.False(AdminRelaunch.TryRelaunch([], () => true, () => false, _ => null, mark, starter, Exe, @"C:\work", logged.Add));
        Assert.Single(starter.Calls);
        Assert.Empty(logged);
        Assert.False(mark.Fresh);
    }

    [Fact]
    public void Another_failure_carries_on_leaves_one_line_and_takes_the_marker_back()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Failed, "Win32Exception the file is gone"));
        var logged = new List<string>();
        var mark = new FakeMark();
        Assert.False(AdminRelaunch.TryRelaunch([], () => true, () => false, _ => null, mark, starter, Exe, @"C:\work", logged.Add));
        var line = Assert.Single(logged);
        Assert.Contains("the file is gone", line, StringComparison.Ordinal);
        Assert.False(mark.Fresh);
    }

    [Fact]
    public void An_unknown_program_path_carries_on_and_leaves_one_line()
    {
        var starter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var logged = new List<string>();
        Assert.False(AdminRelaunch.TryRelaunch([], () => true, () => false, _ => null, new FakeMark(), starter, null, @"C:\work", logged.Add));
        Assert.Empty(starter.Calls);
        Assert.Single(logged);
    }

    // ---- the catch-all: whatever throws, the start carries on as a normal one with one log line ----

    [Fact]
    public void An_exception_from_the_start_the_token_the_option_the_environment_or_the_marker_never_escapes()
    {
        var okStarter = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
        var cases = new (string Name, Func<List<string>, bool> Run)[]
        {
            ("start", log => AdminRelaunch.TryRelaunch(["a"], () => true, () => false, _ => null, new FakeMark(), new ThrowingStarter(), Exe, @"C:\work", log.Add)),
            ("token", log => AdminRelaunch.TryRelaunch(["a"], () => true, () => throw new UnauthorizedAccessException("token"), _ => null, new FakeMark(), okStarter, Exe, @"C:\work", log.Add)),
            ("option", log => AdminRelaunch.TryRelaunch(["a"], () => throw new IOException("gui.ini"), () => false, _ => null, new FakeMark(), okStarter, Exe, @"C:\work", log.Add)),
            ("environment", log => AdminRelaunch.TryRelaunch(["a"], () => true, () => false, _ => throw new InvalidOperationException("env"), new FakeMark(), okStarter, Exe, @"C:\work", log.Add)),
            ("marker", log => AdminRelaunch.TryRelaunch(["a"], () => true, () => false, _ => null, new ThrowingMark(), okStarter, Exe, @"C:\work", log.Add)),
        };

        foreach (var (name, run) in cases)
        {
            var logged = new List<string>();
            Assert.False(run(logged), name);
            var line = Assert.Single(logged);
            Assert.Contains("admin relaunch failed", line, StringComparison.Ordinal);
        }

        Assert.Empty(okStarter.Calls);
    }

    [Fact]
    public void Even_a_log_that_throws_does_not_stop_the_normal_start()
    {
        Assert.False(AdminRelaunch.TryRelaunch(["a"], () => true, () => false, _ => null, new FakeMark(), new ThrowingStarter(), Exe, @"C:\work",
            _ => throw new IOException("the log is gone")));
    }

    private sealed class ThrowingMark : IRelaunchMark
    {
        public bool IsFresh() => throw new IOException("marker");

        public void Write() => throw new IOException("marker");

        public void Clear() => throw new IOException("marker");
    }

    // ---- the marker file: fresh for 30 s, never throws ----

    private static string TempFolder() => Path.Combine(Path.GetTempPath(), "pcmieru-gui-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_marker_file_is_fresh_for_thirty_seconds_and_then_not_and_clear_removes_it()
    {
        var folder = TempFolder();
        try
        {
            var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
            var mark = new FileRelaunchMark(folder, () => now);
            Assert.False(mark.IsFresh());

            mark.Write();
            Assert.True(File.Exists(Path.Combine(folder, FileRelaunchMark.FileName)));
            Assert.True(mark.IsFresh());

            now += TimeSpan.FromSeconds(29);
            Assert.True(mark.IsFresh());
            now += TimeSpan.FromSeconds(2);
            Assert.False(mark.IsFresh());

            now = new DateTime(2026, 12, 14, 11, 59, 59, DateTimeKind.Utc); // a clock a second behind: still within the skew
            Assert.True(mark.IsFresh());
            now = new DateTime(2026, 12, 14, 11, 0, 0, DateTimeKind.Utc); // an hour behind: not
            Assert.False(mark.IsFresh());

            now = new DateTime(2026, 12, 14, 12, 0, 5, DateTimeKind.Utc);
            Assert.True(mark.IsFresh());
            mark.Clear();
            Assert.False(File.Exists(Path.Combine(folder, FileRelaunchMark.FileName)));
            Assert.False(mark.IsFresh());
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public void A_marker_file_with_garbage_in_it_is_not_fresh_and_a_bad_folder_never_throws()
    {
        var folder = TempFolder();
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, FileRelaunchMark.FileName), "not a time");
            Assert.False(new FileRelaunchMark(folder, () => DateTime.UtcNow).IsFresh());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        var bad = new FileRelaunchMark("Z:\\no*such?folder", () => DateTime.UtcNow);
        bad.Write();
        bad.Clear();
        Assert.False(bad.IsFresh());
    }

    [Fact]
    public void The_start_writes_the_marker_before_the_prompt_and_a_second_start_in_that_window_does_not_ask_again()
    {
        var folder = TempFolder();
        try
        {
            var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
            var mark = new FileRelaunchMark(folder, () => now);
            var seenDuringPrompt = false;
            var starter = new DuringStarter(() => seenDuringPrompt = File.Exists(Path.Combine(folder, FileRelaunchMark.FileName)));
            Assert.True(AdminRelaunch.TryRelaunch([], () => true, () => false, _ => null, mark, starter, Exe, @"C:\work", _ => { }));
            Assert.True(seenDuringPrompt);

            // A second, normal-rights start while the first prompt is still open (or just after it): the marker is fresh, so it does not ask again.
            var second = new FakeStarter(new ElevatedStart(ElevatedStartStatus.Started));
            Assert.False(AdminRelaunch.TryRelaunch([], () => true, () => false, _ => null, mark, second, Exe, @"C:\work", _ => { }));
            Assert.Empty(second.Calls);

            // After 30 s with no answer the marker has expired and a later start asks again.
            now += TimeSpan.FromSeconds(31);
            Assert.True(AdminRelaunch.TryRelaunch([], () => true, () => false, _ => null, mark, second, Exe, @"C:\work", _ => { }));
            Assert.Single(second.Calls);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private sealed class DuringStarter(Action during) : IElevatedStarter
    {
        public ElevatedStart Start(string exePath, string arguments, string workingDirectory, string markName, string markValue)
        {
            during();
            return new ElevatedStart(ElevatedStartStatus.Started);
        }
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

    private sealed class ThrowingDispose : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("handle");
    }

    [Fact]
    public void A_failed_release_of_the_handle_after_a_good_start_is_still_a_start()
    {
        var env = new FakeEnvironment();
        var result = new ShellRunasStarter(_ => new ThrowingDispose(), env.Get, env.Set).Start(Exe, "", @"C:work", AdminRelaunch.MarkVariable, "1");
        Assert.Equal(ElevatedStartStatus.Started, result.Status);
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
        foreach (var key in new[] { "gui.admin.hint.net", "gui.admin.hint.disk", "gui.settings.admin.always", "gui.settings.admin.always.tip", "gui.settings.admin.list" })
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
    [InlineData(NetMeterStatus.Failed, false)]
    [InlineData(NetMeterStatus.Starting, false)]
    [InlineData(NetMeterStatus.Running, false)]
    [InlineData(NetMeterStatus.Unsupported, false)]
    public void The_network_hint_is_for_the_states_that_wait_for_a_permission_not_for_a_failure_and_not_when_elevated(NetMeterStatus status, bool hinted)
    {
        using var _ = Harness.Locale(Language.Ja);
        var hint = Strings.Get(AdminHint.NetKey);
        Assert.Equal("管理者で起動すると、計測のたびの Windows の確認（UAC）が出なくなります", hint);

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
            Assert.Equal("May be readable when started as administrator", AdminHint.ForDeniedDisk(AdminHint.Elevated));
            Assert.Equal("tip" + Environment.NewLine + "When started as administrator, Windows no longer asks (UAC) each time you measure", AdminHint.ForNetMeter("tip", NetMeterStatus.Declined));
            Assert.Equal("tip", AdminHint.ForNetMeter("tip", NetMeterStatus.Failed));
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
            Assert.EndsWith(Strings.Get(AdminHint.NetKey), AdminHint.ForNetMeter(plain, NetMeterStatus.Off), StringComparison.Ordinal);
        }
        finally
        {
            AdminHint.ElevatedProbe = before;
        }
    }
}
