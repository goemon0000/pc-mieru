using System.Text.RegularExpressions;

namespace PcMieru.Update.Tests;

/// <summary>
/// What the build files promise about the release floor and the zip path (DESIGN-B 11 step 1): they are text, they were wrong once without any test
/// noticing, and the only way to see the mistake is to read them. A step that says one thing in a comment and another in the command is what these tests are for.
/// </summary>
public partial class WorkflowPolicyTests
{
    private static string Read(params string[] relative) => File.ReadAllText(Path.Combine([RepoRoot(), .. relative]));

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>The steps of a workflow: the text from one "      - " line (6 spaces) to the next, with the job's lines before the first one left out.</summary>
    private static List<string> Steps(string yaml)
    {
        var steps = new List<string>();
        var current = new List<string>();
        foreach (var line in Lines(yaml))
        {
            if (StepStart().IsMatch(line))
            {
                if (current.Count > 0)
                {
                    steps.Add(string.Join("\n", current));
                }

                current = [];
            }

            if (current.Count > 0 || StepStart().IsMatch(line))
            {
                current.Add(line);
            }
        }

        if (current.Count > 0)
        {
            steps.Add(string.Join("\n", current));
        }

        return steps;
    }

    [GeneratedRegex(@"^      - ")]
    private static partial Regex StepStart();

    private static string CodeOf(string step) => string.Join("\n", Lines(step).Where(l => !l.TrimStart().StartsWith('#')));

    // The step that starts the shipped zip runs one test class on its own (PCM_VERIFY_FOLDER), in the job that publishes, which does not build the solution: it is not one of the steps the policy is about.
    private static bool IsShippedZipStep(string step) => CodeOf(step).Contains("PCM_VERIFY_FOLDER", StringComparison.Ordinal);

    private static string[] TestSteps(string yaml) => Steps(yaml).Where(s => !IsShippedZipStep(s) && CodeOf(s).Contains("dotnet test", StringComparison.Ordinal)).ToArray();

    private static string[] PublishSteps(string yaml) => Steps(yaml).Where(s => CodeOf(s).Contains("publish.ps1", StringComparison.Ordinal)).ToArray();

    // ----------------------------------------------------------------------------------------------------------------------------- ci.yml

    [Fact]
    public void Ci_publishes_the_zip_it_no_longer_skips_it()
    {
        var yaml = Read(".github", "workflows", "ci.yml");
        foreach (var step in PublishSteps(yaml))
        {
            Assert.DoesNotContain("-SkipZip", CodeOf(step), StringComparison.Ordinal);
        }

        Assert.DoesNotContain("-SkipZip", yaml, StringComparison.Ordinal); // not even in a comment that says it still does
    }

    [Fact]
    public void Ci_publishes_twice_once_in_pwsh_and_once_in_windows_powershell_5_1_each_into_its_own_folder_against_the_full_floor()
    {
        // Three publishes since WP5: the two of every PR (this test) and the third one that makes a delta (Ci_third_publish_makes_a_delta_...).
        var all = PublishSteps(Read(".github", "workflows", "ci.yml"));
        Assert.Equal(3, all.Length);
        var pwsh = all.Single(s => StepName(s) == "Publish, zip and validate (pwsh)");
        var legacy = all.Single(s => StepName(s) == "Publish, zip and validate (Windows PowerShell 5.1)");
        Assert.Contains("shell: pwsh", pwsh, StringComparison.Ordinal);
        Assert.Contains("shell: powershell", legacy, StringComparison.Ordinal);
        Assert.NotEqual(pwsh, legacy);
        Assert.DoesNotContain("-Delta", CodeOf(pwsh) + CodeOf(legacy), StringComparison.Ordinal); // the two stay what they were: no delta, byte-for-byte

        // All three: verified, the full floor, an output folder of their own.
        var steps = all;
        foreach (var step in steps)
        {
            var code = CodeOf(step);
            Assert.Contains("-Verify", code, StringComparison.Ordinal);
            Assert.DoesNotContain("-PartialFloor", code, StringComparison.Ordinal); // the swapper ships: the full floor is the only floor
            Assert.Contains("-Output", code, StringComparison.Ordinal);
        }

        // Two different output folders, or the second publish would only clean up after the first and the lists would be of one zip twice.
        var outputs = steps.Select(s => OutputOf(CodeOf(s))).ToArray();
        Assert.All(outputs, o => Assert.False(string.IsNullOrWhiteSpace(o), "a publish step has no -Output"));
        Assert.Equal(outputs.Length, outputs.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Ci_runs_the_tests_with_a_hang_timeout_that_names_the_test_and_writes_no_dump()
    {
        // 2026-11-22: the Update tests used the whole 20 minutes of the job and the log said nothing about where. A hung test is now stopped after the blame time and named.
        var yaml = Read(".github", "workflows", "ci.yml");
        var tests = TestSteps(yaml);
        Assert.Equal(2, tests.Length); // the rest, then the WARP tests alone (Ci_and_release_run_the_warp_tests_after_the_rest_in_a_step_of_their_own)

        // The hang timeout of every step must come before the job's own limit, or it can never be the one that speaks.
        var limit = int.Parse(Regex.Match(yaml, @"^  test:\s*\r?\n(?:    .*\r?\n)*?    timeout-minutes:\s*(?<n>\d+)", RegexOptions.Multiline).Groups["n"].Value);

        foreach (var test in tests)
        {
            var code = CodeOf(test);
            var hang = Regex.Match(code, @"--blame-hang-timeout\s+(?<n>\d+)(?<unit>m|min|s|h)\b");
            Assert.True(hang.Success, "a test step has no --blame-hang-timeout");
            var minutes = int.Parse(hang.Groups["n"].Value) * hang.Groups["unit"].Value switch { "s" => 1.0 / 60, "h" => 60.0, _ => 1.0 };
            Assert.InRange(minutes, 1, 10);
            Assert.Matches(@"--blame-hang-dump-type\s+none\b", code);
            Assert.True(minutes < limit, "the hang timeout is not shorter than the limit of the job");
        }
    }

    [Fact]
    public void Ci_and_release_run_the_warp_tests_after_the_rest_in_a_step_of_their_own()
    {
        // 2026-11-29: the v0.7.0 Release failed again and again, each time on a timing assert. The tests that create a WARP (software D3D11) device use every CPU
        // of a small runner, and the tests that assert on the wall clock (samples in a window, elapsed time) starve beside any other test project. So the rest runs
        // without both, then the WARP tests run in one step, alone, then the timing tests in one step, alone.
        // 2026-11-30: the timing tests now run on a hand-moved clock or on signals, so they are back with the rest and their step is gone (No_test_asserts_on_the_wall_clock_in_a_step_of_its_own).
        foreach (var name in new[] { "ci.yml", "release.yml" })
        {
            var tests = TestSteps(Read(".github", "workflows", name));
            Assert.True(tests.Length == 2, $"{name}: expected the test step and the WARP step, found {tests.Length} dotnet test steps");

            // RealMachine stays out of the first (nothing of the rest is taken away), the others run only their own category, on the same solution, in this order.
            Assert.Contains("--filter \"Category!=RealMachine&Category!=Warp\"", CodeOf(tests[0]), StringComparison.Ordinal);
            Assert.Contains("--filter \"Category=Warp\"", CodeOf(tests[1]), StringComparison.Ordinal);

            // 2026-11-30: the rest runs its test projects side by side again. The waits that starved beside seven test hosts (CI 46251082268) no longer
            // depend on how fast the runner is, so -m:1 (one project at a time) is gone.
            Assert.DoesNotMatch(@"\s-m:1\s", CodeOf(tests[0]));
            foreach (var test in tests)
            {
                Assert.Contains("PcMieru.slnx", CodeOf(test), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void No_test_asserts_on_the_wall_clock_in_a_step_of_its_own()
    {
        // 2026-11-30: 21 tests that asserted on the wall clock failed on a slow runner and were set apart in a step of their own (11-29); they were then
        // rewritten on a hand-moved clock (TimeProvider) or on signals. A test that needs the real clock is a test to rewrite, not one to set apart again.
        var marked = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                     && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("\"Category\", \"Timing\"", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(RepoRoot(), f))
            .ToArray();
        Assert.Empty(marked);
    }

    [Fact]
    public void Ci_and_release_build_once_before_the_tests_and_no_test_step_builds()
    {
        // A test step that builds compiles beside the tests of the other projects and starves the wall-clock asserts (release.yml's test step used to build).
        foreach (var name in new[] { "ci.yml", "release.yml" })
        {
            var steps = Steps(Read(".github", "workflows", name));
            var builds = steps.Where(s => CodeOf(s).Contains("dotnet build PcMieru.slnx -c Release", StringComparison.Ordinal)).ToArray();
            var tests = steps.Where(s => !IsShippedZipStep(s) && CodeOf(s).Contains("dotnet test", StringComparison.Ordinal)).ToArray();
            Assert.True(builds.Length == 1, $"{name}: expected one solution build step, found {builds.Length}");
            Assert.True(tests.Length > 0, $"{name}: no test step");

            Assert.All(tests, test =>
            {
                Assert.Matches(@"\s--no-build\s", CodeOf(test));
                Assert.True(steps.IndexOf(builds[0]) < steps.IndexOf(test), $"{name}: a test step comes before the build step");
            });
        }
    }

    [Fact]
    public void Ci_and_release_count_the_tests_the_shipped_zip_really_ran()
    {
        // A filter that matches nothing exits 0: the step reads the trx and fails below three executed tests or on any failed one.
        foreach (var name in new[] { "ci.yml", "release.yml" })
        {
            // The step that starts the shipped zip (by name: the composed folder of the delta is started by a step of its own, with its own pins).
            var steps = Steps(Read(".github", "workflows", name)).Where(s => IsShippedZipStep(s) && StepName(s) == "Start the shipped zip as an update does").ToArray();
            Assert.Single(steps);
            var code = CodeOf(steps[0]);
            Assert.Contains("--logger \"trx;LogFileName=shipped-zip.trx\"", code, StringComparison.Ordinal);
            Assert.Matches(@"executed\s+-lt\s+3", code);
            Assert.Matches(@"failed\s+-ne\s+0", code);

            // The step is outside the hang-timeout policy of the test steps (it builds nothing and runs one class), but a hang in the started zip must be stopped and named, before the limit of its job.
            var hang = Regex.Match(code, @"--blame-hang-timeout\s+(?<n>\d+)(?<unit>m|min|s|h)\b");
            Assert.True(hang.Success, $"{name}: the shipped-zip step has no --blame-hang-timeout");
            Assert.Matches(@"--blame-hang-dump-type\s+none\b", code);
            var minutes = int.Parse(hang.Groups["n"].Value) * hang.Groups["unit"].Value switch { "s" => 1.0 / 60, "h" => 60.0, _ => 1.0 };
            var yaml = Read(".github", "workflows", name);
            var at = yaml.IndexOf("Start the shipped zip", StringComparison.Ordinal);
            Assert.True(at > 0, $"{name}: cannot find the shipped-zip step in the file");
            var limit = Regex.Matches(yaml[..at], @"^    timeout-minutes:\s*(?<n>\d+)", RegexOptions.Multiline).Last().Groups["n"].Value;
            Assert.InRange(minutes, 1, 10);
            Assert.True(minutes < int.Parse(limit), $"{name}: the hang timeout ({minutes} min) is not shorter than the limit of the job ({limit} min)");
        }
    }

    [Fact]
    public void Ci_compares_the_entry_names_of_the_two_zips_and_fails_when_they_differ()
    {
        var yaml = Read(".github", "workflows", "ci.yml");
        var compare = Steps(yaml).Where(s => CodeOf(s).Contains("--list", StringComparison.Ordinal)).ToArray();
        Assert.Single(compare);
        var code = CodeOf(compare[0]);

        // The two lists come from the validator tool (the code the client uses), one per zip, and the step throws on a difference.
        Assert.Equal(2, Regex.Matches(code, @"--list").Count);
        Assert.Contains("throw", code, StringComparison.Ordinal);
        Assert.Contains("BundleCheck", code, StringComparison.Ordinal);

        // After the two publishes, not before: the lists are of zips that exist.
        var steps = Steps(yaml);
        var last = steps.IndexOf(compare[0]);
        foreach (var publish in PublishSteps(yaml).Where(p => StepName(p).StartsWith("Publish, zip and validate", StringComparison.Ordinal)))
        {
            Assert.True(steps.IndexOf(publish) < last, "the comparison runs before a publish");
        }
    }

    [Fact]
    public void Neither_a_workflow_nor_the_publish_script_has_a_partial_floor_any_more()
    {
        // Step 4 shipped PCMieru.Swap.exe, BundleFloor.NotYetBuilt is empty, and -PartialFloor is gone from the two workflows and from the script (not even a comment that still offers it).
        foreach (var name in new[] { "ci.yml", "release.yml" })
        {
            Assert.DoesNotContain("PartialFloor", Read(".github", "workflows", name), StringComparison.Ordinal);
        }

        Assert.DoesNotContain("PartialFloor", Read("tools", "publish.ps1"), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------------- release.yml

    [Fact]
    public void Release_publishes_against_the_full_floor()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var steps = PublishSteps(yaml);
        Assert.Single(steps);
        Assert.Contains("-Verify", CodeOf(steps[0]), StringComparison.Ordinal);
        Assert.DoesNotContain("-PartialFloor", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("-SkipZip", yaml, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------------- publish.ps1

    [Fact]
    public void Publish_always_asks_the_validator_for_the_full_floor_and_has_no_switch_for_a_smaller_one()
    {
        var script = Read("tools", "publish.ps1");
        Assert.DoesNotMatch(@"\[switch\]\s*\$PartialFloor", script);

        var code = Lines(script).Where(l => !l.TrimStart().StartsWith('#')).ToArray();
        Assert.DoesNotContain(code, l => l.Contains("this-build", StringComparison.Ordinal)); // the smaller floor is not named by any line of code
        Assert.Contains(code, l => l.Trim() == "$floorName = 'full'");

        // The floor is always spelled out for the validator, never left to its own default.
        Assert.Contains("'--floor'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Publish_builds_the_swapper_checks_it_for_network_code_and_expects_it_in_the_folder()
    {
        var script = Read("tools", "publish.ps1");
        Assert.Contains("PCMieru.Swap.exe", script, StringComparison.Ordinal);
        Assert.Contains("PcMieru.Swap.csproj", script, StringComparison.Ordinal);
        Assert.Contains("Test-SwapExe", script, StringComparison.Ordinal);       // the check on the built exe: imports, type names, manifest
        Assert.Contains("Find-NetworkMarkers", script, StringComparison.Ordinal); // and the scan it uses
        Assert.Contains("System.Net.Http", script, StringComparison.Ordinal);     // which is first proved on PcMieru.Update.dll, where the names are
    }

    [Fact]
    public void Publish_asserts_that_the_swapper_has_no_test_entry_and_proves_the_scan_on_made_samples_first()
    {
        var script = Read("tools", "publish.ps1");
        Assert.Contains("$TestEntryNames = @('--test-swap', 'PCMIERU_SWAP_TEST')", script, StringComparison.Ordinal);
        Assert.Contains("Test-NoTestEntry $Path", script, StringComparison.Ordinal); // Test-SwapExe runs it on the built exe
        Assert.Contains("[Text.Encoding]::ASCII.GetBytes($name)", script, StringComparison.Ordinal);   // the control makes both spellings itself
        Assert.Contains("[Text.Encoding]::Unicode.GetBytes($name)", script, StringComparison.Ordinal);

        // The control comes before the scan of the exe, so a scan that sees nothing stops the script before it can say "none".
        var control = script.IndexOf("the test-entry scan cannot see", StringComparison.Ordinal);
        var scan = script.IndexOf("Find-NamesInBytes ([IO.File]::ReadAllBytes($Path)) $TestEntryNames", StringComparison.Ordinal);
        Assert.True(control > 0 && scan > control, "the control of the test-entry scan must come before the scan of the exe");

        // The map: a method of the test entry is not compiled in. And the script does not know the test-only build at all (its own test is in TestBuildSeparationTests).
        Assert.Contains("$TestEntryMapFragments = @('TestEntry', 'StopHere', 'WriteTestMarker')", script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_test_entry_scan_of_publish_finds_either_name_in_either_encoding_whatever_the_case_and_passes_a_clean_file()
    {
        // The functions are taken out of publish.ps1 as they are and run by Windows PowerShell 5.1 on made files: a scan that is not what the script says it is would show here.
        var lines = Lines(Read("tools", "publish.ps1"));
        var start = Array.FindIndex(lines, l => l.StartsWith("function Find-NamesInBytes", StringComparison.Ordinal));
        var test = Array.FindIndex(lines, l => l.StartsWith("function Test-NoTestEntry", StringComparison.Ordinal));
        Assert.True(start >= 0 && test > start);
        var end = Array.FindIndex(lines, test, l => l == "}");
        Assert.True(end > test);
        var functions = string.Join("\r\n", lines[start..(end + 1)]);

        var dir = Scratch.NewFolder("pub-scan");
        try
        {
            var noise = Enumerable.Range(0, 4096).Select(i => (byte)(i * 7 % 251 + (i % 3 == 0 ? 0 : 1))).ToArray();
            File.WriteAllBytes(Path.Combine(dir, "clean.bin"), noise);
            File.WriteAllBytes(Path.Combine(dir, "ascii.bin"), [.. noise, .. System.Text.Encoding.ASCII.GetBytes("--test-swap"), .. noise]);
            File.WriteAllBytes(Path.Combine(dir, "wide.bin"), [.. noise, .. System.Text.Encoding.Unicode.GetBytes("PCMIERU_SWAP_TEST"), .. noise]);
            File.WriteAllBytes(Path.Combine(dir, "case.bin"), [.. noise, .. System.Text.Encoding.ASCII.GetBytes("pcmieru_swap_test"), .. noise]);
            File.WriteAllBytes(Path.Combine(dir, "wideoption.bin"), [.. noise, .. System.Text.Encoding.Unicode.GetBytes("--TEST-SWAP"), .. noise]);
            var scriptPath = Path.Combine(dir, "scan.ps1");
            File.WriteAllText(scriptPath, "Set-StrictMode -Version Latest\r\n$ErrorActionPreference = 'Stop'\r\n$TestEntryNames = @('--test-swap', 'PCMIERU_SWAP_TEST')\r\n" + functions
                + "\r\nforeach ($case in 'clean', 'ascii', 'wide', 'case', 'wideoption') {\r\n"
                + "    try { Test-NoTestEntry (Join-Path $args[0] ($case + '.bin')); Write-Output ('RESULT ' + $case + ' passed') }\r\n"
                + "    catch { Write-Output ('RESULT ' + $case + ' refused ' + $_.Exception.Message) }\r\n}\r\n", new System.Text.UTF8Encoding(false));

            var info = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\" \"{dir}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            var scan = BoundedProcess.Run(info, TimeSpan.FromSeconds(120)); // the streams were read BEFORE the wait: a PowerShell that did not end held the test forever
            var output = scan.Output;
            var error = string.Empty;

            var results = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => l.StartsWith("RESULT ", StringComparison.Ordinal)).ToList();
            Assert.True(results.Count == 5, "five results expected, got: " + output + error);
            Assert.Contains(results, l => l == "RESULT clean passed");
            foreach (var (name, found) in new[] { ("ascii", "--test-swap"), ("wide", "PCMIERU_SWAP_TEST"), ("case", "PCMIERU_SWAP_TEST"), ("wideoption", "--test-swap") })
            {
                Assert.Contains(results, l => l.StartsWith("RESULT " + name + " refused ", StringComparison.Ordinal) && l.Contains("has the test entry in it: " + found, StringComparison.Ordinal));
            }
        }
        finally
        {
            Scratch.Delete(dir);
        }
    }

    [Fact]
    public void Publish_takes_the_ilc_map_by_its_exact_path_and_ties_it_to_the_linked_exe_and_does_not_pick_the_newest_map_under_obj()
    {
        var script = Read("tools", "publish.ps1");
        var csproj = Read("src", "PcMieru.Swap", "PcMieru.Swap.csproj");
        var framework = Regex.Match(csproj, "<TargetFramework>([^<]+)</TargetFramework>").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(framework));

        Assert.DoesNotContain("-Filter 'PCMieru.Swap.map.xml'", script, StringComparison.Ordinal);                       // no search, no "newest of many"
        Assert.DoesNotContain("Sort-Object LastWriteTime -Descending", script, StringComparison.Ordinal);
        Assert.Contains(@"src\PcMieru.Swap\obj\Release\" + framework + @"\' + $Runtime + '\native\PCMieru.Swap.map.xml", script, StringComparison.Ordinal);
        Assert.Contains(@"src\PcMieru.Swap\bin\Release\" + framework + @"\' + $Runtime + '\native\PCMieru.Swap.exe", script, StringComparison.Ordinal);
        Assert.Contains("(Get-Sha256 $linked) -ne (Get-Sha256 $ExePath)", script, StringComparison.Ordinal);                // the exe in the folder is the linker's output
        Assert.Contains("$map.LastWriteTimeUtc -gt $linkedItem.LastWriteTimeUtc", script, StringComparison.Ordinal);       // the map is written first, never after the exe
        Assert.Contains("$age.TotalMinutes -gt 10", script, StringComparison.Ordinal);                                    // and not a leftover from long before
        Assert.Contains("Test-SwapMap $Path", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Publish_looks_at_hidden_and_system_files_every_time_it_lists_a_folder()
    {
        var script = Read("tools", "publish.ps1");
        var listings = Lines(script).Where(l => l.Contains("Get-ChildItem", StringComparison.Ordinal) && l.Contains("-Recurse", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(listings);
        foreach (var line in listings)
        {
            Assert.True(line.Contains("-Force", StringComparison.Ordinal), "a recursive listing without -Force skips hidden and system files: " + line.Trim());
        }

        Assert.Contains("[IO.FileAttributes]::Hidden", script, StringComparison.Ordinal);
        Assert.Contains("[IO.FileAttributes]::System", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Publish_takes_the_same_versions_as_the_client_each_part_of_one_to_six_digits_with_no_leading_zero()
    {
        var script = Read("tools", "publish.ps1");
        var line = Lines(script).Single(l => l.Contains("Version must look like", StringComparison.Ordinal));
        var pattern = Regex.Match(line, @"-notmatch '(?<p>[^']+)'").Groups["p"].Value;
        Assert.False(string.IsNullOrEmpty(pattern), "the version check was not found: " + line);

        var version = new Regex(pattern);
        foreach (var good in new[] { "0.0.0", "0.5.0", "1.2.3", "10.20.30", "999999.999999.999999", "0.0.100000" })
        {
            Assert.Matches(version, good);
        }

        foreach (var bad in new[] { "1.2", "1.2.3.4", "01.2.3", "1.02.3", "1.2.03", "1234567.0.0", "0.1234567.0", "0.0.1234567", "1.2.3-beta", "v1.2.3","١.2.3", "" })
        {
            Assert.DoesNotMatch(version, bad);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------------- the floor

    [Fact]
    public void The_floor_has_nothing_left_that_is_not_built()
    {
        var source = Read("src", "PcMieru.Update", "Bundle", "BundleFloor.cs");
        var at = source.IndexOf("public static IReadOnlyList<string> NotYetBuilt", StringComparison.Ordinal);
        Assert.True(at > 0);
        Assert.Contains("= [];", source[at..Math.Min(source.Length, at + 160)], StringComparison.Ordinal); // empty: the swapper is on the floor and in every publish
        Assert.Contains("\"PCMieru.Swap.exe\"", source, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------------- helpers

    private static string OutputOf(string code)
    {
        var match = Regex.Match(code, @"-Output\s+(?<o>""[^""]*""|'[^']*'|\S+)");
        return match.Success ? match.Groups["o"].Value : string.Empty;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PcMieru.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("PcMieru.slnx not found above " + AppContext.BaseDirectory);
    }
}
