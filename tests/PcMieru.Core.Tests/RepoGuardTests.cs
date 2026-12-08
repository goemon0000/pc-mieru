using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PcMieru.Core.Tests;

/// <summary>Rules about how the app may be built that no compiler checks: no UAC prompt at start, a tiny Helper.</summary>
public class RepoGuardTests
{
    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PcMieru.slnx")))
            {
                dir = dir.Parent;
            }

            Assert.NotNull(dir);
            return dir.FullName;
        }
    }

    [Fact]
    public void Every_manifest_is_asInvoker_and_never_asks_for_administrator()
    {
        var manifests = Directory.GetFiles(Path.Combine(Root, "src"), "app.manifest", SearchOption.AllDirectories);
        Assert.NotEmpty(manifests);
        foreach (var path in manifests)
        {
            var text = File.ReadAllText(path);
            Assert.Contains("level=\"asInvoker\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("requireAdministrator", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("highestAvailable", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The two elevated, NativeAOT helper exes: the Helper (one-shot, asked for per action) and the network meter (opt-in,
    /// long-lived). Both are small on purpose: Wire is all they know of the app, they take no NuGet package, they are AOT,
    /// and the linker is told to load DLLs from System32 only (tools/publish.ps1 then checks the flag in the built exe).
    /// </summary>
    [Theory]
    [InlineData("PcMieru.Helper")]
    [InlineData("PcMieru.NetMeter")]
    public void Elevated_helper_exes_reference_only_Wire_and_are_NativeAOT_with_a_System32_only_search(string project)
    {
        var text = File.ReadAllText(Path.Combine(Root, "src", project, project + ".csproj"));
        var references = Regex.Matches(text, "<(?:Project|Package)Reference\\s+Include=\"([^\"]+)\"")
            .Select(m => Path.GetFileNameWithoutExtension(m.Groups[1].Value.Replace('\\', '/').Split('/')[^1]))
            .ToArray();
        Assert.Equal(["PcMieru.Wire"], references);
        Assert.Contains("<PublishAot>true</PublishAot>", text, StringComparison.Ordinal);
        Assert.Contains("<LinkerArg Include=\"/DEPENDENTLOADFLAG:0x800\" />", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_release_script_publishes_and_checks_both_helper_exes_and_ships_neither_as_a_managed_dll()
    {
        var script = File.ReadAllText(Path.Combine(Root, "tools", "publish.ps1"));
        foreach (var exe in new[] { "PCMieru.Helper", "PCMieru.NetMeter" })
        {
            Assert.Contains($"'{exe}.exe'", script, StringComparison.Ordinal);
            Assert.Contains($"'{exe}.dll'", script, StringComparison.Ordinal);
        }

        Assert.Contains("Publish-AotExe 'Helper'", script, StringComparison.Ordinal);
        Assert.Contains("Publish-AotExe 'NetMeter'", script, StringComparison.Ordinal);

        // The dev-time reference to the managed meter is switched off for the app publishes, so only the NativeAOT exe ships.
        Assert.Contains("-p:NetMeterNextToApp=false", script, StringComparison.Ordinal);
        var targets = File.ReadAllText(Path.Combine(Root, "build", "NetMeterNextToApp.targets"));
        Assert.Contains("'$(NetMeterNextToApp)' != 'false'", targets, StringComparison.Ordinal);
    }

    [Fact]
    public void Dev_builds_of_the_apps_and_the_tests_put_the_network_meter_next_to_themselves()
    {
        var shared = File.ReadAllText(Path.Combine(Root, "build", "SensorHostNextToApp.targets"));
        Assert.Contains("NetMeterNextToApp.targets", shared, StringComparison.Ordinal);
        var meter = File.ReadAllText(Path.Combine(Root, "build", "NetMeterNextToApp.targets"));
        Assert.Matches(@"<ProjectReference Include=""[^""]*PcMieru\.NetMeter\.csproj"" ReferenceOutputAssembly=""false"" />", meter);
        var tests = File.ReadAllText(Path.Combine(Root, "tests", "PcMieru.Core.Tests", "PcMieru.Core.Tests.csproj"));
        Assert.Contains("NetMeterNextToApp.targets", tests, StringComparison.Ordinal);
    }

    [Fact]
    public void Gui_is_a_per_monitor_dpi_windows_exe_named_PCMieru()
    {
        var project = File.ReadAllText(Path.Combine(Root, "src", "PcMieru.Gui", "PcMieru.Gui.csproj"));
        Assert.Contains("<AssemblyName>PCMieru</AssemblyName>", project, StringComparison.Ordinal);
        Assert.Contains("<OutputType>WinExe</OutputType>", project, StringComparison.Ordinal);
        var manifest = File.ReadAllText(Path.Combine(Root, "src", "PcMieru.Gui", "app.manifest"));
        Assert.Contains("PerMonitorV2", manifest, StringComparison.Ordinal);
        Assert.Contains("level=\"asInvoker\"", manifest, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_is_named_pcmi()
    {
        var project = File.ReadAllText(Path.Combine(Root, "src", "PcMieru.Cli", "PcMieru.Cli.csproj"));
        Assert.Contains("<AssemblyName>pcmi</AssemblyName>", project, StringComparison.Ordinal);
    }

    [Fact]
    public void Wire_references_nothing()
    {
        var text = File.ReadAllText(Path.Combine(Root, "src", "PcMieru.Wire", "PcMieru.Wire.csproj"));
        Assert.DoesNotContain("<ProjectReference", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<PackageReference", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_source_that_names_an_origin_is_listed_in_NOTICE()
    {
        var notice = File.ReadAllText(Path.Combine(Root, "NOTICE.txt"));
        var origin = new Regex("parts-life|pl-sensors|PartsLife", RegexOptions.IgnoreCase);
        var named = new List<string>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Root, path).Replace('\\', '/');
            if ((!path.EndsWith(".cs", StringComparison.Ordinal) && !path.EndsWith(".csproj", StringComparison.Ordinal))
                || rel.Contains("/obj/", StringComparison.Ordinal) || rel.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            if (origin.IsMatch(File.ReadAllText(path)))
            {
                named.Add(rel);
            }
        }

        Assert.NotEmpty(named);
        Assert.All(named, rel => Assert.True(notice.Contains(rel, StringComparison.Ordinal), $"{rel} names its origin but NOTICE.txt does not list it"));
    }

    /// <summary>
    /// DESIGN-D step 2: the sensor host and the GPU check share ONE nvml.dll binding, so which library loads is decided by one search. A second
    /// binding would silently load a different DLL for the check than the monitor shows.
    /// </summary>
    [Fact]
    public void Nvml_is_bound_in_exactly_one_source_file()
    {
        var binding = new Regex("\"nvml\\.dll\"|DllImport\\(\\s*\"nvml|GetExport\\([^)]*\"nvml|LoadLibrary\\w*\\([^)]*nvml", RegexOptions.IgnoreCase);
        var bound = new List<string>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Root, path).Replace('\\', '/');
            if (rel.Contains("/obj/", StringComparison.Ordinal) || rel.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            if (binding.IsMatch(File.ReadAllText(path)))
            {
                bound.Add(rel);
            }
        }

        Assert.Equal(["src/PcMieru.Core/Hardware/Sensors/Nvml.cs"], bound);
    }

    [Theory]
    [InlineData("PcMieru.Gui")]
    [InlineData("PcMieru.Cli")]
    public void Apps_build_SensorHost_and_copy_it_next_to_themselves(string project)
    {
        var text = File.ReadAllText(Path.Combine(Root, "src", project, project + ".csproj"));
        Assert.Matches(@"<ProjectReference Include=""[^""]*PcMieru\.SensorHost\.csproj"" ReferenceOutputAssembly=""false"" />", text);
        Assert.Contains("SensorHostNextToApp.targets", text, StringComparison.Ordinal);
        var targets = File.ReadAllText(Path.Combine(Root, "build", "SensorHostNextToApp.targets"));
        Assert.Contains("PCMieru.SensorHost", targets, StringComparison.Ordinal);
    }

    [Fact]
    public void Product_and_measurement_sources_do_not_bind_working_set_trimming_APIs()
    {
        foreach (var folder in new[] { "src", "tools" })
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, folder), "*.*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(Root, path).Replace('\\', '/');
                if (Path.GetExtension(path) is not (".cs" or ".ps1") ||
                    relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal))
                {
                    continue;
                }

                var source = File.ReadAllText(path);
                AssertMemoryGuard(relative, source);
                if (relative == "src/PcMieru.Gui/Shell/MeasureRecording.cs")
                {
                    // The existing diagnostic collection must stay confined to this method.
                    source = Regex.Replace(source, @"(?s)private static void CompactingCollection\(\)\s*\{[^}]*\}", "");
                }

                Assert.DoesNotMatch(new Regex(@"\bGC\s*\.\s*Collect\s*\(|\bGC\s*\.\s*GetTotalMemory\s*\(\s*(?:forceFullCollection\s*:\s*)?true\b"), source);
            }
        }
    }

    [Theory]
    [InlineData("[DllImport(\"psapi.dll\")] static extern bool EmptyWorkingSet(nint process);")]
    [InlineData("GetProcAddress(module, \"SetProcessWorkingSetSizeEx\");")]
    [InlineData("NativeLibrary.GetExport(module, \"SetProcess\" + \"WorkingSetSize\");")]
    public void Memory_guard_rejects_native_imports_and_dynamic_exports(string source)
    {
        Assert.Throws<Xunit.Sdk.FalseException>(() => AssertMemoryGuard("example.cs", source));
    }

    [Theory]
    [InlineData("limit.LimitFlags = JOB_OBJECT_LIMIT_PROCESS_MEMORY;")]
    [InlineData("limit.Basic.LimitFlags |= 0x100;")]
    [InlineData("LimitFlags = 0x200u | 0x2000u,")]
    [InlineData("$limit.LimitFlags = 0x2300")]
    [InlineData("limit.LimitFlags = 512;")]
    [InlineData("limit.LimitFlags |= 1u << 8;")]
    [InlineData("limit.LimitFlags = JobObjectLimitKillOnJobClose |\r\n    0x200;")]
    [InlineData("limit.Basic.LimitFlags |=\n    0x2000 |\n    (1u << 8);")]
    [InlineData("limit.ProcessMemoryLimit = bytes;")]
    public void Memory_guard_rejects_named_and_numeric_job_memory_limits(string source)
    {
        Assert.Throws<Xunit.Sdk.FalseException>(() => AssertMemoryGuard("example", source));
    }

    [Fact]
    public void Memory_guard_allows_multiline_kill_on_close_and_unrelated_numeric_literals()
    {
        AssertMemoryGuard("example.cs", """
            limit.Basic.LimitFlags = OtherJobFlag |
                0x2000;
            var unrelated = 0x200;
            """);
        const string launch = "src/PcMieru.Update/Launch/LaunchNative.cs";
        AssertMemoryGuard(launch, File.ReadAllText(Path.Combine(Root, launch)));
    }

    [Fact]
    public void Publish_rejects_inherited_gc_heap_limit_names()
    {
        var publish = Path.Combine(Root, "tools", "publish.ps1").Replace("'", "''", StringComparison.Ordinal);
        // Exercise the startup guard with synthetic names only, without modifying the real environment or publishing.
        var command = $$"""
            $ErrorActionPreference = 'Stop'
            function Get-Item([string[]]$Path) {
                if (($Path -join ',') -ne 'Env:DOTNET_GCHeapHardLimit*,Env:COMPlus_GCHeapHardLimit*') {
                    throw 'Expected both inherited environment name patterns'
                }
                foreach ($name in $names) { [pscustomobject]@{ Name = $name } }
            }
            $prefix = [IO.File]::ReadAllText('{{publish}}').Split([string[]]@('$root = Split-Path'), 2, 'None')[0]
            $toolsDir = Split-Path -Parent '{{publish}}'
            $startup = [scriptblock]::Create($prefix.Replace('$PSScriptRoot', '$toolsDir'))
            $names = @('DOTNET_GCServer')
            & $startup
            foreach ($name in @('DOTNET_GCHeapHardLimit', 'ComPlus_GCHeapHardLimitPercent', 'DOTNET_GCHeapHardLimitSOH', 'COMPlus_GCHeapHardLimitLOHPercent')) {
                $names = @($name)
                try { & $startup } catch {
                    if ($_.Exception.Message -ne "A GC heap hard limit is inherited from $name") { throw }
                    continue
                }
                throw "Publish accepted $name"
            }
            exit 0
            """;
        AssertPowerShellGuard(command);
    }

    [Theory]
    [InlineData("gui", "DOTNET_GCHeapHardLimit")]
    [InlineData("gui", "ComPlus_GCHeapHardLimitPercent")]
    [InlineData("party", "DOTNET_GCHeapHardLimitSOH")]
    [InlineData("legacy", "COMPlus_GCHeapHardLimitLOHPercent")]
    public void Measure_rejects_gc_heap_limits_in_the_target_start_environment(string role, string name)
    {
        var toolsDir = Path.Combine(Root, "tools").Replace("'", "''", StringComparison.Ordinal);
        // Load only the launch functions. The fake start info cannot launch a process and the environment is untouched.
        var command = $$"""
            $ErrorActionPreference = 'Stop'
            . (Join-Path '{{toolsDir}}' 'gc-heap-limit-guard.ps1')
            $ast = [System.Management.Automation.Language.Parser]::ParseFile(
                (Join-Path '{{toolsDir}}' 'measure.ps1'), [ref]$null, [ref]$null)
            foreach ($launch in 'Start-App', 'Start-FormProcess') {
                $definition = $ast.Find({ param($node)
                    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $launch
                }, $false)
                . ([scriptblock]::Create($definition.Extent.Text))
            }
            $psi = [pscustomobject]@{ EnvironmentVariables = @{ '{{name}}' = 'test' } }
            function New-AppStartInfo { $psi }
            try {
                if ('{{role}}' -eq 'gui') { Start-App 'unused' }
                else { Start-FormProcess '{{role}}' $psi $null $null }
            } catch {
                if ($_.Exception.Message -ne 'A GC heap hard limit is inherited from {{name}}') { throw }
                exit 0
            }
            throw 'Measurement accepted {{name}}'
            """;
        AssertPowerShellGuard(command);
    }

    private static void AssertPowerShellGuard(string command)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-EncodedCommand");
        info.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        var result = BoundedProcess.Run(info);
        Assert.True(result.ExitCode == 0, result.Output);
    }

    private static void AssertMemoryGuard(string path, string source)
    {
        // Imports can use a managed name or EntryPoint. Lookups can join constant strings.
        source = Regex.Replace(source, "\"\\s*\\+\\s*\"", string.Empty);
        var banned = Regex.Match(source, @"\b(?:EmptyWorkingSet|SetProcessWorkingSetSize(?:Ex)?|(?:DOTNET|COMPlus)_GCHeapHardLimit\w*|JOB_OBJECT_LIMIT_(?:PROCESS|JOB)_MEMORY|JobObjectLimit(?:Process|Job)Memory)\b|\b(?:Process|Job)MemoryLimit\s*=",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        Assert.False(banned.Success, $"{path} uses {banned.Value}");

        // Check job flag assignments and named job flag constants, so unrelated uses of 0x100/0x200 are allowed.
        const uint jobMemoryLimits = 0x100 | 0x200;
        foreach (Match flags in Regex.Matches(source, @"\b(?:LimitFlags|JobObjectLimit\w+)\s*(?:\|)?=(?!=)\s*([^;,}]+)", RegexOptions.IgnoreCase))
        {
            var expression = flags.Groups[1].Value.Replace("_", "", StringComparison.Ordinal);
            foreach (Match literal in Regex.Matches(expression, @"\b(0x[0-9a-f]+|0b[01]+|[0-9]+)[ul]*\b", RegexOptions.IgnoreCase))
            {
                var number = literal.Groups[1].Value;
                var bits = number.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt64(number[2..], 16)
                    : number.StartsWith("0b", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt64(number[2..], 2)
                    : ulong.Parse(number, CultureInfo.InvariantCulture);
                Assert.False((bits & jobMemoryLimits) != 0, $"{path} uses job memory limit flags in {flags.Value}");
            }

            Assert.False(Regex.IsMatch(expression, @"<<\s*(?:8|9)\b"), $"{path} uses job memory limit flags in {flags.Value}");
        }
    }
}
