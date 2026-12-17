using System.IO.Compression;
using System.Text;
using PcMieru.TestSupport;
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;

namespace PcMieru.Update.Tests;

/// <summary>
/// The delta functions of tools/publish.ps1 (WP5 design 2.2), taken out of the script as they are and run by Windows PowerShell 5.1 on made files, once for the whole class. The script is text that the build runs
/// only at a release, so a function that is not what it says (a descriptor that differs from the C# writer by a byte, a fallback that is not made, a hash list in the wrong order) would show only there.
/// </summary>
public sealed class PublishDeltaScriptTests : IClassFixture<PublishDeltaScriptTests.Run>
{
    private readonly Run _run;

    public PublishDeltaScriptTests(Run run) => _run = run;

    private static readonly string[] Functions =
    [
        "Get-Sha256", "Write-Utf8File", "Get-FolderEntries", "ConvertTo-JsonText", "Get-SortedEntries", "New-BundleZip",
        "Read-DeltaBase", "Get-DeltaEntries", "New-DeltaDescriptorText", "New-HashListText", "New-DeltaAssets",
    ];

    private const string Root = "PCMieru-0.5.0-win-x64";

    // The scenarios. Files f000..f291 are 2 KB of seeded random bytes (they do not compress, so the size of an app.zip follows the share of the files in it), and a base "differs" in the files below its index.
    private const string Scenarios = """
        Set-StrictMode -Version Latest
        $ErrorActionPreference = 'Stop'
        # The long spelling of the folder: Get-FolderEntries cuts the paths by the length of the folder as given, and a temp folder may be given in its 8.3 spelling.
        $dir = (Get-Item -LiteralPath $args[0]).FullName
        $root = 'PCMieru-0.5.0-win-x64'

        # 1. the descriptor text, for 0, 1 and 2 bases and for no files
        $one = [pscustomobject]@{ Version = '0.4.0'; BuildId = '44444444-4444-4444-8444-444444444444' }
        $two = [pscustomobject]@{ Version = '0.3.0'; BuildId = '33333333-3333-4333-8333-333333333333' }
        $unsorted = @('zeta.dll', 'Alpha.dll', 'ja/x.resources.dll', 'PCMieru.bundle.json', 'a.dll')
        Write-Utf8File (Join-Path $dir 'desc-0.json') (New-DeltaDescriptorText '0.5.0' '55555555-5555-4555-8555-555555555555' ('a' * 64) @() $unsorted)
        Write-Utf8File (Join-Path $dir 'desc-1.json') (New-DeltaDescriptorText '0.5.0' '55555555-5555-4555-8555-555555555555' ('a' * 64) @($one) $unsorted)
        Write-Utf8File (Join-Path $dir 'desc-2.json') (New-DeltaDescriptorText '0.5.0' '55555555-5555-4555-8555-555555555555' ('a' * 64) @($one, $two) $unsorted)
        Write-Utf8File (Join-Path $dir 'desc-nofiles.json') (New-DeltaDescriptorText '0.5.0' '55555555-5555-4555-8555-555555555555' ('a' * 64) @($one) @())
        Write-Output 'RESULT descriptors written'

        # 2. a base manifest as the C# writer made it, and the delta set against it
        $b = Read-DeltaBase (Join-Path $dir 'base.manifest.json')
        $names = @(Get-DeltaEntries (Get-FolderEntries (Join-Path $dir 'rel2')) @($b) 'PCMieru.bundle.json' | ForEach-Object { $_.Path })
        [string[]]$sorted = $names
        [Array]::Sort($sorted, [StringComparer]::Ordinal)
        Write-Output ('RESULT readbase version=' + $b.Version + ' build=' + $b.BuildId + ' files=' + $b.Files.Count + ' delta=' + ($sorted -join ','))

        # 3. the thresholds
        $rel = Join-Path $dir 'release'
        New-Item -ItemType Directory -Force -Path $rel | Out-Null
        for ($i = 0; $i -lt 292; $i++) {
            $bytes = New-Object byte[] 2048
            (New-Object System.Random($i)).NextBytes($bytes)
            [IO.File]::WriteAllBytes((Join-Path $rel ('f{0:d3}.dll' -f $i)), $bytes)
        }
        [IO.File]::WriteAllBytes((Join-Path $rel 'PCMieru.bundle.json'), [Text.Encoding]::ASCII.GetBytes('{ "inner": 1 }'))
        $entries = Get-FolderEntries $rel
        $fullZip = Join-Path $dir ($root + '.zip')
        New-BundleZip $fullZip $root $entries
        $fullBytes = [long](Get-Item -LiteralPath $fullZip).Length
        Write-Output ('RESULT full entries=' + $entries.Count +' bytes=' + $fullBytes)

        function New-Base([string]$Ver, [string]$Bid, [int]$Differ) {
            $map = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::Ordinal)
            foreach ($e in $entries) {
                $sha = $e.Sha256
                if ($e.Path -match '^f(\d+)\.dll$' -and [int]$Matches[1] -lt $Differ) { $sha = ('0' * 64) }
                $map[$e.Path] = $sha
            }
            return [pscustomobject]@{ Version = $Ver; BuildId = $Bid; Files = $map }
        }

        function Invoke-Case([string]$Case, $Bases, [long]$Full = $fullBytes) {
            $out = Join-Path $dir ('delta-' + $Case)
            $r = New-DeltaAssets $entries $Bases $out $root 'PCMieru.bundle.json' '0.5.0' '55555555-5555-4555-8555-555555555555' ('b' * 64) ('c' * 64) ($root + '.zip') ($root + '.manifest.json') $Full
            Write-Output ('RESULT ' + $Case + ' built=' + $r.Built + ' fallback=' + $r.Fallback + ' bases=' + @($r.Bases).Count + ' names=' + @($r.Names).Count + ' bytes=' + $r.Bytes + ' dir=' + (Test-Path -LiteralPath $out) + ' line=' + $r.Line)
        }

        Invoke-Case 'both-small' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 21), (New-Base '0.3.0' '33333333-3333-4333-8333-333333333333' 30))
        Invoke-Case 'fallback' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 21), (New-Base '0.3.0' '33333333-3333-4333-8333-333333333333' 285))
        Invoke-Case 'both-huge' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 285), (New-Base '0.3.0' '33333333-3333-4333-8333-333333333333' 285))
        Invoke-Case 'single-huge' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 285))
        Invoke-Case 'single-small' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 21))
        Invoke-Case 'all-differ' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 292))
        Invoke-Case 'no-base' @()
        Invoke-Case 'older-is-the-small-one' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 285), (New-Base '0.3.0' '33333333-3333-4333-8333-333333333333' 21))
        # The union with an older base that shares nothing is every file: N-1 alone is made, and the line must not claim that a union of some size was over half.
        Invoke-Case 'older-shares-nothing' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 21), (New-Base '0.3.0' '33333333-3333-4333-8333-333333333333' 292))

        # 4. exactly half: the rule is "more than 50 %" (-gt), so an app.zip of exactly half of the full zip is kept and one byte more of it is not.
        $probe = New-DeltaAssets $entries @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 21)) (Join-Path $dir 'delta-probe') $root 'PCMieru.bundle.json' '0.5.0' '55555555-5555-4555-8555-555555555555' ('b' * 64) ('c' * 64) ($root + '.zip') ($root + '.manifest.json') $fullBytes
        $half = [long]$probe.Bytes
        Write-Output ('RESULT probe built=' + $probe.Built + ' bytes=' + $half)
        Invoke-Case 'edge-exact' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 21)) (2 * $half)
        Invoke-Case 'edge-over' @((New-Base '0.4.0' '44444444-4444-4444-8444-444444444444' 21)) (2 * $half - 1)
        """;

    /// <summary>Runs the scenarios once; the files they write stay until the class is done.</summary>
    public sealed class Run : IDisposable
    {
        public Run()
        {
            Dir = Scratch.NewFolder("pub-delta");
            var lines = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "publish.ps1")).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var functions = new StringBuilder();
            foreach (var name in Functions)
            {
                var start = Array.FindIndex(lines, l => l.StartsWith("function " + name + "(", StringComparison.Ordinal) || l.StartsWith("function " + name + " ", StringComparison.Ordinal));
                Assert.True(start >= 0, "function " + name + " is not in publish.ps1");
                // A one-line function ends on its own line; the others end at the next line that is a closing brace in column 0.
                var stop = lines[start].TrimEnd().EndsWith('}') ? start : Array.FindIndex(lines, start, l => l == "}");
                Assert.True(stop >= start, "the end of function " + name);
                functions.Append(string.Join("\r\n", lines[start..(stop + 1)])).Append("\r\n");
            }

            // The base manifest and the release folder of the readbase case, made by the C# writers.
            var release = new TestBundle("0.5.0");
            var older = new TestBundle("0.4.0") { BuildId = "11111111-2222-4333-8444-555555555555" };
            foreach (var (name, data) in release.Files)
            {
                older.Files[name] = data;
            }

            older.Files["NOTICE.txt"] = Encoding.ASCII.GetBytes("old notice");
            release.Files["OnlyInRelease.dll"] = Encoding.ASCII.GetBytes("new file");
            File.WriteAllBytes(Path.Combine(Dir, "base.manifest.json"), older.Outer().ToUtf8Bytes());
            var rel2 = Path.Combine(Dir, "rel2");
            foreach (var (name, data) in release.Files)
            {
                var path = Path.Combine(rel2, name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, data);
            }

            File.WriteAllBytes(Path.Combine(rel2, BundleFormat.InnerManifestName), release.InnerBytes());
            ReadBaseVersion = older.Version;
            ReadBaseBuildId = older.BuildId;
            ReadBaseFiles = older.Outer().Files.Count;

            var script = Path.Combine(Dir, "scenarios.ps1");
            File.WriteAllText(script, functions + Scenarios.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal), new UTF8Encoding(false));
            var info = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" \"{Dir}\"");
            Output = BoundedProcess.Run(info, TimeSpan.FromSeconds(300)).Output;
            Results = Output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => l.StartsWith("RESULT ", StringComparison.Ordinal)).ToList();
        }

        public string Dir { get; }

        public string Output { get; }

        public List<string> Results { get; }

        public string ReadBaseVersion { get; }

        public string ReadBaseBuildId { get; }

        public int ReadBaseFiles { get; }

        public void Dispose() => Scratch.Delete(Dir);

        public string Case(string name)
        {
            var line = Results.SingleOrDefault(l => l.StartsWith("RESULT " + name + " ", StringComparison.Ordinal));
            Assert.True(line is not null, "no result for '" + name + "'. The script said: " + Output);
            return line;
        }

        public string Field(string name, string key)
        {
            var line = Case(name);
            // The line is the last field, because it has spaces in it.
            var text = line[("RESULT " + name + " ").Length..];
            var at = text.IndexOf(key + "=", StringComparison.Ordinal);
            Assert.True(at >= 0, key + " is not in: " + line);
            var rest = text[(at + key.Length + 1)..];
            return key == "line" || key == "delta" ? rest : rest.Split(' ')[0];
        }

        public static string RepoRootPath() => RepoRoot();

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

    private static readonly string[] Unsorted = ["zeta.dll", "Alpha.dll", "ja/x.resources.dll", "PCMieru.bundle.json", "a.dll"];

    private static readonly DeltaBase One = new("0.4.0", "44444444-4444-4444-8444-444444444444");

    private static readonly DeltaBase Two = new("0.3.0", "33333333-3333-4333-8333-333333333333");

    // ------------------------------------------------------------------------------------------------------------------- the descriptor text

    [Theory]
    [InlineData("desc-0.json", 0)]
    [InlineData("desc-1.json", 1)]
    [InlineData("desc-2.json", 2)]
    [InlineData("desc-nofiles.json", -1)]
    public void The_descriptor_text_of_publish_is_the_bytes_of_the_csharp_writer(string file, int bases)
    {
        _ = _run.Case("descriptors");
        DeltaBase[] used = bases switch { 0 => [], 1 or -1 => [One], _ => [One, Two] };
        var expected = new DeltaDescriptor("0.5.0", "55555555-5555-4555-8555-555555555555", new string('a', 64), used, bases == -1 ? [] : Unsorted).ToUtf8Bytes();
        var actual = File.ReadAllBytes(Path.Combine(_run.Dir, file));
        Assert.Equal(expected, actual);
        Assert.False(actual.AsSpan().Contains((byte)'\r'));
        Assert.NotEqual(0xEF, actual[0]); // no byte order mark
    }

    [Fact]
    public void The_descriptor_text_with_one_or_two_bases_is_one_the_strict_reader_takes()
    {
        _ = _run.Case("descriptors");
        foreach (var (file, count) in new[] { ("desc-1.json", 1), ("desc-2.json", 2) })
        {
            Assert.True(DeltaDescriptor.TryParse(File.ReadAllBytes(Path.Combine(_run.Dir, file)), Limits.Default, out var parsed, out var verdict), verdict.Detail);
            Assert.Equal(count, parsed.Bases.Count);
            Assert.Equal(Unsorted.Order(StringComparer.Ordinal), parsed.Files);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------- reading a base, the delta set

    [Fact]
    public void A_base_manifest_written_by_the_csharp_writer_is_read_and_the_delta_set_is_what_differs_plus_the_inner_manifest()
    {
        Assert.Equal(_run.ReadBaseVersion, _run.Field("readbase", "version"));
        Assert.Equal(_run.ReadBaseBuildId, _run.Field("readbase", "build"));
        Assert.Equal(_run.ReadBaseFiles.ToString(System.Globalization.CultureInfo.InvariantCulture), _run.Field("readbase", "files"));
        Assert.Equal("NOTICE.txt,OnlyInRelease.dll,PCMieru.bundle.json", _run.Field("readbase", "delta"));
    }

    // ------------------------------------------------------------------------------------------------------------------- the 50 % rule

    [Fact]
    public void The_fixture_is_a_release_of_many_files_that_do_not_compress()
    {
        Assert.Equal("293", _run.Field("full", "entries"));
        Assert.True(long.Parse(_run.Field("full", "bytes"), System.Globalization.CultureInfo.InvariantCulture) > 500_000);
    }

    [Fact]
    public void Two_small_changes_make_one_delta_against_both_bases()
    {
        Assert.Equal("True", _run.Field("both-small", "built"));
        Assert.Equal("False", _run.Field("both-small", "fallback"));
        Assert.Equal("2", _run.Field("both-small", "bases"));
        Assert.Equal("31", _run.Field("both-small", "names")); // the 30 files that differ against either base, and the inner manifest
        Assert.StartsWith("delta: yes (31 files", _run.Field("both-small", "line"), StringComparison.Ordinal);
        var descriptor = ReadDescriptor("both-small");
        Assert.Equal(new[] { new DeltaBase("0.4.0", "44444444-4444-4444-8444-444444444444"), new DeltaBase("0.3.0", "33333333-3333-4333-8333-333333333333") }, descriptor.Bases);
    }

    [Fact]
    public void A_union_over_half_of_the_full_zip_falls_back_to_the_previous_release_only_and_says_so()
    {
        Assert.Equal("True", _run.Field("fallback", "built"));
        Assert.Equal("True", _run.Field("fallback", "fallback"));
        Assert.Equal("1", _run.Field("fallback", "bases"));
        Assert.Equal("22", _run.Field("fallback", "names")); // 21 files and the inner manifest
        Assert.StartsWith("delta: bases N-1 only (union ", _run.Field("fallback", "line"), StringComparison.Ordinal);
        Assert.EndsWith(" > 50 % of full)", _run.Field("fallback", "line"), StringComparison.Ordinal);
        var descriptor = ReadDescriptor("fallback");
        Assert.Equal(new[] { new DeltaBase("0.4.0", "44444444-4444-4444-8444-444444444444") }, descriptor.Bases);
        Assert.Equal(22, descriptor.Files.Count);

        // The size is what is judged: the delta that is kept is under half of the full zip, and the union was over it (the line carries the union's size).
        var full = long.Parse(_run.Field("full", "bytes"), System.Globalization.CultureInfo.InvariantCulture);
        var kept = long.Parse(_run.Field("fallback", "bytes"), System.Globalization.CultureInfo.InvariantCulture);
        var union = long.Parse(System.Text.RegularExpressions.Regex.Match(_run.Field("fallback", "line"), @"union (\d+) ").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(kept * 100 <= full * 50, $"kept {kept} of {full}");
        Assert.True(union * 100 > full * 50, $"union {union} of {full}");
    }

    [Fact]
    public void The_first_base_given_is_the_one_the_fallback_keeps()
    {
        // The caller gives the newest first (N-1). With the small change against the older one and the big one against the newer, the union is too big and N-1 alone is too big: no delta.
        Assert.Equal("False", _run.Field("older-is-the-small-one", "built"));
        Assert.Equal("False", _run.Field("older-is-the-small-one", "dir"));
    }

    [Fact]
    public void When_the_previous_release_alone_is_over_half_there_is_no_delta_and_no_folder_and_no_error()
    {
        foreach (var name in new[] { "both-huge", "single-huge" })
        {
            Assert.Equal("False", _run.Field(name, "built"));
            Assert.Equal("False", _run.Field(name, "fallback"));
            Assert.Equal("0", _run.Field(name, "bases"));
            Assert.Equal("False", _run.Field(name, "dir"));
            Assert.StartsWith("delta: none (", _run.Field(name, "line"), StringComparison.Ordinal);
            Assert.EndsWith(" > 50 % of full)", _run.Field(name, "line"), StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(_run.Dir, "delta-" + name)));
        }
    }

    [Fact]
    public void A_fallback_after_a_union_of_every_file_does_not_name_a_size_of_the_union()
    {
        Assert.Equal("True", _run.Field("older-shares-nothing", "built"));
        Assert.Equal("True", _run.Field("older-shares-nothing", "fallback"));
        Assert.Equal("1", _run.Field("older-shares-nothing", "bases"));
        Assert.Equal("22", _run.Field("older-shares-nothing", "names"));
        var line = _run.Field("older-shares-nothing", "line");
        Assert.Equal("delta: bases N-1 only (the union with the older bases is every file)", line);
        Assert.DoesNotContain("> 50 %", line, StringComparison.Ordinal);
    }

    [Fact]
    public void An_app_zip_of_exactly_half_of_the_full_zip_is_kept_and_one_byte_more_than_half_is_not()
    {
        // The probe is the same delta as the edge cases (one base, 21 files and the inner manifest); only the size of the full zip given to the rule differs.
        Assert.Equal("True", _run.Field("probe", "built"));
        var half = long.Parse(_run.Field("probe", "bytes"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(half > 0);

        // exactly 50 %: app.zip * 100 = full * 50, and "-gt" lets it through ("-ge" would refuse it)
        Assert.Equal("True", _run.Field("edge-exact", "built"));
        Assert.Equal(half.ToString(System.Globalization.CultureInfo.InvariantCulture), _run.Field("edge-exact", "bytes"));
        Assert.StartsWith("delta: yes (", _run.Field("edge-exact", "line"), StringComparison.Ordinal);

        // the full zip one byte smaller: the same app.zip is now just over half
        Assert.Equal("False", _run.Field("edge-over", "built"));
        Assert.Equal("False", _run.Field("edge-over", "dir"));
        Assert.EndsWith(" > 50 % of full)", _run.Field("edge-over", "line"), StringComparison.Ordinal);
    }

    [Fact]
    public void One_small_base_makes_a_delta_without_a_fallback()
    {
        Assert.Equal("True", _run.Field("single-small", "built"));
        Assert.Equal("False", _run.Field("single-small", "fallback"));
        Assert.Equal("1", _run.Field("single-small", "bases"));
        Assert.Equal("22", _run.Field("single-small", "names"));
    }

    [Fact]
    public void A_base_that_differs_in_every_file_and_no_base_at_all_are_no_delta_and_no_error()
    {
        Assert.Equal("False", _run.Field("all-differ", "built"));
        Assert.Equal("False", _run.Field("all-differ", "dir"));
        Assert.Equal("delta: none (every file differs from the base)", _run.Field("all-differ", "line"));
        Assert.Equal("False", _run.Field("no-base", "built"));
        Assert.Equal("False", _run.Field("no-base", "dir"));
        Assert.Equal("delta: none (no base release)", _run.Field("no-base", "line"));
    }

    // ------------------------------------------------------------------------------------------------------------------- the files of a built delta

    [Theory]
    [InlineData("both-small")]
    [InlineData("fallback")]
    [InlineData("single-small")]
    public void A_built_delta_is_an_app_zip_of_the_descriptors_files_and_a_four_line_hash_list_in_the_fixed_order(string name)
    {
        Assert.Equal("True", _run.Field(name, "built"));
        var folder = Path.Combine(_run.Dir, "delta-" + name);
        Assert.Equal(new[] { Root + ".app.json", Root + ".app.zip", "SHA256.txt" }, Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());

        var descriptor = ReadDescriptor(name);
        using (var zip = ZipFile.OpenRead(Path.Combine(folder, Root + ".app.zip")))
        {
            Assert.Equal(descriptor.Files.Select(f => Root + "/" + f).Order(StringComparer.Ordinal), zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
            Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains('\\', StringComparison.Ordinal));
        }

        var bytes = File.ReadAllBytes(Path.Combine(folder, "SHA256.txt"));
        Assert.False(bytes.AsSpan().Contains((byte)'\r'));
        Assert.Equal((byte)'\n', bytes[^1]);
        var lines = Encoding.ASCII.GetString(bytes).TrimEnd('\n').Split('\n');
        Assert.Equal(4, lines.Length);
        string Hash(string file) => Sha256List.HashFile(Path.Combine(folder, file));
        Assert.Equal(new string('c', 64) + "  " + Root + ".zip", lines[0]);
        Assert.Equal(new string('b', 64) + "  " + Root + ".manifest.json", lines[1]);
        Assert.Equal(Hash(Root + ".app.zip") + "  " + Root + ".app.zip", lines[2]);
        Assert.Equal(Hash(Root + ".app.json") + "  " + Root + ".app.json", lines[3]);
    }

    // ------------------------------------------------------------------------------------------------------------------- report mode: a base that cannot be read

    [Fact]
    public void In_report_mode_a_base_manifest_that_cannot_be_read_is_delta_no_in_the_status_file_and_the_script_goes_on_to_remove_its_work_folder()
    {
        var dir = Scratch.NewFolder("pub-delta-broken");
        try
        {
            var lines = File.ReadAllText(Path.Combine(Run.RepoRootPath(), "tools", "publish.ps1")).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var text = new StringBuilder();
            foreach (var name in new[] { "Write-Step", "Write-Utf8File", "Read-DeltaBase", "Invoke-DeltaSection" })
            {
                var start = Array.FindIndex(lines, l => l.StartsWith("function " + name + "(", StringComparison.Ordinal) || l.StartsWith("function " + name + " ", StringComparison.Ordinal));
                Assert.True(start >= 0, "function " + name + " is not in publish.ps1");
                var stop = lines[start].TrimEnd().EndsWith('}') ? start : Array.FindIndex(lines, start, l => l == "}");
                Assert.True(stop >= start, "the end of function " + name);
                text.Append(string.Join("\n", lines[start..(stop + 1)])).Append('\n');
            }

            // The delta section of the script as it is (from its first statement to the removal of $work), run with the variables the script would have in report mode.
            var section = Array.FindIndex(lines, l => l == "if ($DeltaMode -ne 'off') {");
            Assert.True(section >= 0, "the delta section is not in publish.ps1");
            var tail = lines[section..].Where(l => l.Length > 0).ToArray();
            Assert.StartsWith("Remove-Item -LiteralPath $work", tail[^1], StringComparison.Ordinal);

            var broken = Path.Combine(dir, "broken.manifest.json");
            File.WriteAllText(broken, "this is { not json", new UTF8Encoding(false));
            var script = Path.Combine(dir, "section.ps1");
            var body = """
                Set-StrictMode -Version Latest
                $ErrorActionPreference = 'Stop'
                $dir = (Get-Item -LiteralPath $args[0]).FullName
                $DeltaMode = 'report'
                $DeltaBase = @((Join-Path $dir 'broken.manifest.json'))
                $work = Join-Path $dir 'work'
                New-Item -ItemType Directory -Force -Path $work | Out-Null
                $deltaDir = Join-Path $dir 'delta'
                $deltaStatus = Join-Path $dir 'delta-status.txt'
                [IO.File]::WriteAllText($deltaStatus, 'delta=yes' + [string][char]10)
                """.Replace("\r\n", "\n", StringComparison.Ordinal);
            var after = """
                Write-Output ('RESULT work-removed=' + (-not (Test-Path -LiteralPath $work)))
                Write-Output ('RESULT status-ok=' + (Test-Path -LiteralPath $deltaStatus))
                """.Replace("\r\n", "\n", StringComparison.Ordinal);
            File.WriteAllText(script, (text + body + "\n" + string.Join("\n", tail) + "\n" + after).Replace("\r\n", "\n", StringComparison.Ordinal), new UTF8Encoding(false));

            var info = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" \"{dir}\"");
            var result = BoundedProcess.Run(info, TimeSpan.FromSeconds(120));
            Assert.True(result.ExitCode == 0, "the section failed in report mode: " + result.Output);
            Assert.Contains("RESULT work-removed=True", result.Output, StringComparison.Ordinal);
            Assert.Contains("RESULT status-ok=True", result.Output, StringComparison.Ordinal);

            // The old status (delta=yes) was replaced, not kept: the file says the delta was not made, in which mode and why, and ends on one line feed.
            var status = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "delta-status.txt")));
            Assert.StartsWith("delta=no\nmode=report\nreason=delta failed: ", status, StringComparison.Ordinal);
            Assert.EndsWith("\n", status, StringComparison.Ordinal);
            Assert.DoesNotContain("\r", status, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(dir, "delta")));
        }
        finally
        {
            Scratch.Delete(dir);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------- gate mode: a base that cannot be read is an error

    [Fact]
    public void In_gate_mode_a_base_manifest_that_cannot_be_read_ends_the_script_with_an_error_and_leaves_no_delta_status_and_the_work_folder_behind()
    {
        var dir = Scratch.NewFolder("pub-delta-gate");
        try
        {
            var lines = File.ReadAllText(Path.Combine(Run.RepoRootPath(), "tools", "publish.ps1")).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var text = new StringBuilder();
            foreach (var name in new[] { "Write-Step", "Write-Utf8File", "Read-DeltaBase", "Invoke-DeltaSection" })
            {
                var start = Array.FindIndex(lines, l => l.StartsWith("function " + name + "(", StringComparison.Ordinal) || l.StartsWith("function " + name + " ", StringComparison.Ordinal));
                Assert.True(start >= 0, "function " + name + " is not in publish.ps1");
                var stop = lines[start].TrimEnd().EndsWith('}') ? start : Array.FindIndex(lines, start, l => l == "}");
                Assert.True(stop >= start, "the end of function " + name);
                text.Append(string.Join("\n", lines[start..(stop + 1)])).Append('\n');
            }

            var section = Array.FindIndex(lines, l => l == "if ($DeltaMode -ne 'off') {");
            Assert.True(section >= 0, "the delta section is not in publish.ps1");
            var tail = lines[section..].Where(l => l.Length > 0).ToArray();

            File.WriteAllText(Path.Combine(dir, "broken.manifest.json"), "this is { not json", new UTF8Encoding(false));
            var script = Path.Combine(dir, "section.ps1");
            var body = """
                Set-StrictMode -Version Latest
                $ErrorActionPreference = 'Stop'
                $dir = (Get-Item -LiteralPath $args[0]).FullName
                $DeltaMode = 'gate'
                $DeltaBase = @((Join-Path $dir 'broken.manifest.json'))
                $work = Join-Path $dir 'work'
                New-Item -ItemType Directory -Force -Path $work | Out-Null
                $deltaDir = Join-Path $dir 'delta'
                $deltaStatus = Join-Path $dir 'delta-status.txt'
                [IO.File]::WriteAllText($deltaStatus, 'delta=yes' + [string][char]10)
                """.Replace("\r\n", "\n", StringComparison.Ordinal);
            var after = "Write-Output 'RESULT reached-the-end'";
            File.WriteAllText(script, (text + body + "\n" + string.Join("\n", tail) + "\n" + after).Replace("\r\n", "\n", StringComparison.Ordinal), new UTF8Encoding(false));

            var info = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" \"{dir}\"");
            var result = BoundedProcess.Run(info, TimeSpan.FromSeconds(120));
            Assert.NotEqual(0, result.ExitCode);
            Assert.DoesNotContain("RESULT reached-the-end", result.Output, StringComparison.Ordinal);

            // The old status was removed at the start of the section and no new one was written: a red run never leaves "delta=yes" or a tolerated "delta=no" behind.
            Assert.False(File.Exists(Path.Combine(dir, "delta-status.txt")));
            Assert.True(Directory.Exists(Path.Combine(dir, "work"))); // left behind on purpose: the folder is what is looked at
        }
        finally
        {
            Scratch.Delete(dir);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------- a normal run, and a BundleCheck that hangs

    [Fact]
    public void In_report_mode_a_run_without_a_base_writes_its_own_status_and_nothing_of_the_status_of_an_earlier_run_is_left()
    {
        var dir = Scratch.NewFolder("pub-delta-normal");
        try
        {
            var lines = File.ReadAllText(Path.Combine(Run.RepoRootPath(), "tools", "publish.ps1")).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var text = FunctionsOf(lines, "Write-Step", "Write-Utf8File", "Read-DeltaBase", "Get-DeltaEntries", "New-DeltaAssets", "Invoke-DeltaSection");
            var section = Array.FindIndex(lines, l => l == "if ($DeltaMode -ne 'off') {");
            Assert.True(section >= 0, "the delta section is not in publish.ps1");
            var tail = lines[section..].Where(l => l.Length > 0).ToArray();
            var body = """
                Set-StrictMode -Version Latest
                $ErrorActionPreference = 'Stop'
                $dir = (Get-Item -LiteralPath $args[0]).FullName
                $DeltaMode = 'report'
                $DeltaBase = @()
                $work = Join-Path $dir 'work'
                New-Item -ItemType Directory -Force -Path $work | Out-Null
                $deltaDir = Join-Path $dir 'delta'
                New-Item -ItemType Directory -Force -Path $deltaDir | Out-Null
                $deltaStatus = Join-Path $dir 'delta-status.txt'
                [IO.File]::WriteAllText($deltaStatus, 'delta=yes' + [string][char]10 + 'stale=1' + [string][char]10)
                $zip = Join-Path $dir 'full.zip'
                [IO.File]::WriteAllBytes($zip, (New-Object byte[] 100))
                $outerManifest = Join-Path $dir 'full.manifest.json'
                $zipEntries = @()
                $name = 'PCMieru-0.5.0-win-x64'
                $InnerManifestName = 'PCMieru.bundle.json'
                $Version = '0.5.0'
                $buildId = '55555555-5555-4555-8555-555555555555'
                $manifestHash = 'b' * 64
                $zipHash = 'c' * 64
                """.Replace("\r\n", "\n", StringComparison.Ordinal);
            var script = Path.Combine(dir, "section.ps1");
            File.WriteAllText(script, text + body + "\n" + string.Join("\n", tail) + "\n", new UTF8Encoding(false));
            var info = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" \"{dir}\"");
            var result = BoundedProcess.Run(info, TimeSpan.FromSeconds(120));
            Assert.True(result.ExitCode == 0, "the section failed: " + result.Output);

            var status = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "delta-status.txt")));
            Assert.Equal("delta=no\nmode=report\nreason=delta: none (no base release)\n", status);
            Assert.False(Directory.Exists(Path.Combine(dir, "delta")));
            Assert.False(Directory.Exists(Path.Combine(dir, "work")));
        }
        finally
        {
            Scratch.Delete(dir);
        }
    }

    [Fact]
    public void A_bundlecheck_that_does_not_end_in_time_is_killed_and_the_call_throws_and_an_exit_code_comes_back_as_it_is()
    {
        var dir = Scratch.NewFolder("pub-delta-limit");
        try
        {
            var lines = File.ReadAllText(Path.Combine(Run.RepoRootPath(), "tools", "publish.ps1")).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var text = FunctionsOf(lines, "ConvertTo-ArgumentText", "Invoke-BundleCheckProcess");

            // cmd.exe stands in for BundleCheck.exe: an exit code, the quoting of an argument and a program that runs for 8 seconds against a limit of 2 seconds.
            var body = """
                Set-StrictMode -Version Latest
                $ErrorActionPreference = 'Stop'
                $bundleCheck = Join-Path $env:SystemRoot 'System32\cmd.exe'
                Write-Output ('RESULT exit=' + (Invoke-BundleCheckProcess @('/c', 'exit 3')))
                Write-Output ('RESULT quoted=' + (ConvertTo-ArgumentText 'C:\a b\c d\'))
                $watch = [Diagnostics.Stopwatch]::StartNew()
                try {
                    Invoke-BundleCheckProcess @('/c', 'ping -n 8 127.0.0.1 >nul') 2 | Out-Null
                    Write-Output 'RESULT hang=returned'
                } catch {
                    Write-Output ('RESULT hang=threw seconds-under-30=' + ($watch.Elapsed.TotalSeconds -lt 30) + ' said=' + $_.Exception.Message)
                }
                """.Replace("\r\n", "\n", StringComparison.Ordinal);
            var script = Path.Combine(dir, "limit.ps1");
            File.WriteAllText(script, text + body + "\n", new UTF8Encoding(false));
            var info = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"");
            var result = BoundedProcess.Run(info, TimeSpan.FromSeconds(120));
            Assert.True(result.ExitCode == 0, "the script failed: " + result.Output);
            Assert.Contains("RESULT exit=3", result.Output, StringComparison.Ordinal);
            Assert.Contains("RESULT quoted=\"C:\\a b\\c d\\\\\"", result.Output, StringComparison.Ordinal); // the trailing backslash is doubled before the closing quote
            // m-3: the text says what happened (the process was stopped, and the call waited for it to be gone: M-1), not the older "did not end".
            Assert.Contains("RESULT hang=threw seconds-under-30=True said=BundleCheck did not end within 2 seconds and was stopped: /c", result.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("RESULT hang=returned", result.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("could not be stopped", result.Output, StringComparison.Ordinal);
        }
        finally
        {
            Scratch.Delete(dir);
        }
    }

    // m-2: ConvertTo-ArgumentText must give back, through a real child process, exactly the values it was given (the rules of CommandLineToArgvW), not the text a regular expression of ours
    // happens to produce. powershell.exe prints each of its $args on a line of its own.
    [Fact]
    public void An_argument_made_by_ConvertTo_ArgumentText_comes_back_unchanged_from_a_child_process()
    {
        var dir = Scratch.NewFolder("pub-delta-args");
        try
        {
            var lines = File.ReadAllText(Path.Combine(Run.RepoRootPath(), "tools", "publish.ps1")).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var text = FunctionsOf(lines, "ConvertTo-ArgumentText");
            var child = Path.Combine(dir, "child.ps1");
            File.WriteAllText(child, "foreach ($a in $args) { [Console]::Out.WriteLine('ARG[' + $a + ']') }\r\n", new UTF8Encoding(false));

            var body = """
                Set-StrictMode -Version Latest
                $ErrorActionPreference = 'Stop'
                $child = Join-Path $args[0] 'child.ps1'
                $values = @(
                    'plain',
                    'C:\dir\',
                    'two words',
                    'say "hi" now',
                    'C:\a b\c d\',
                    'ends with a backslash\',
                    'two trailing\\',
                    'a quote then a backslash \" x',
                    'a"',
                    '"',
                    'back\\"slash',
                    'a "quoted part" and C:\x y\"z"')
                $info = New-Object System.Diagnostics.ProcessStartInfo
                $info.FileName = 'powershell.exe'
                $info.Arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + $child + '" ' + (($values | ForEach-Object { ConvertTo-ArgumentText $_ }) -join ' ')
                $info.UseShellExecute = $false
                $info.RedirectStandardOutput = $true
                $process = [System.Diagnostics.Process]::Start($info)
                $out = $process.StandardOutput.ReadToEnd()
                [void]$process.WaitForExit(60000)
                $got = @($out -split '\r?\n' | Where-Object { $_.StartsWith('ARG[') })
                Write-Output ('RESULT count=' + $got.Count + ' of ' + $values.Count)
                for ($i = 0; $i -lt $values.Count; $i++) {
                    $want = 'ARG[' + $values[$i] + ']'
                    $same = ($got.Count -gt $i) -and ($got[$i] -ceq $want)
                    Write-Output ('RESULT arg' + $i + '=' + $same + ' want=' + $want + ' got=' + $(if ($got.Count -gt $i) { $got[$i] } else { '(none)' }))
                }
                """.Replace("\r\n", "\n", StringComparison.Ordinal);
            var script = Path.Combine(dir, "args.ps1");
            File.WriteAllText(script, text + body + "\n", new UTF8Encoding(false));
            var info = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" \"{dir}\"");
            var result = BoundedProcess.Run(info, TimeSpan.FromSeconds(180));
            Assert.True(result.ExitCode == 0, "the script failed: " + result.Output);
            Assert.Contains("RESULT count=12 of 12", result.Output, StringComparison.Ordinal);
            for (var i = 0; i < 12; i++)
            {
                Assert.Contains($"RESULT arg{i}=True ", result.Output, StringComparison.Ordinal);
            }
        }
        finally
        {
            Scratch.Delete(dir);
        }
    }

    // M-1 (b) and m-1, run: a delta whose folder cannot be removed (a handle held on app.zip, as a BundleCheck that was killed too early leaves it) must not keep delta\SHA256.txt in the reach of
    // release.yml, must not turn the tolerated failure red, and a native exit code left behind by an earlier command must not survive the catch.
    [Fact]
    public void In_report_mode_a_delta_folder_that_cannot_be_removed_loses_its_hash_list_and_the_exit_code_is_cleared()
    {
        var dir = Scratch.NewFolder("pub-delta-locked");
        try
        {
            var lines = File.ReadAllText(Path.Combine(Run.RepoRootPath(), "tools", "publish.ps1")).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var text = FunctionsOf(lines, "Write-Step", "Write-Utf8File", "Read-DeltaBase", "Invoke-DeltaSection");
            var section = Array.FindIndex(lines, l => l == "if ($DeltaMode -ne 'off') {");
            Assert.True(section >= 0, "the delta section is not in publish.ps1");
            var tail = lines[section..].Where(l => l.Length > 0).ToArray();

            File.WriteAllText(Path.Combine(dir, "broken.manifest.json"), "this is { not json", new UTF8Encoding(false));
            var body = """
                Set-StrictMode -Version Latest
                $ErrorActionPreference = 'Stop'
                $dir = (Get-Item -LiteralPath $args[0]).FullName
                $DeltaMode = 'report'
                $DeltaBase = @((Join-Path $dir 'broken.manifest.json'))
                $work = Join-Path $dir 'work'
                New-Item -ItemType Directory -Force -Path $work | Out-Null
                $deltaDir = Join-Path $dir 'delta'
                $deltaStatus = Join-Path $dir 'delta-status.txt'
                New-Item -ItemType Directory -Force -Path $deltaDir | Out-Null
                [IO.File]::WriteAllText((Join-Path $deltaDir 'SHA256.txt'), 'x')
                [IO.File]::WriteAllText((Join-Path $deltaDir 'app.zip'), 'x')
                $hold = [IO.File]::Open((Join-Path $deltaDir 'app.zip'), 'Open', 'Read', 'None')
                & "$env:SystemRoot\System32\cmd.exe" /c exit 7
                """.Replace("\r\n", "\n", StringComparison.Ordinal);
            var after = """
                $hold.Dispose()
                Write-Output ('RESULT lastexit=' + $LASTEXITCODE)
                Write-Output ('RESULT hashlist-reachable=' + (Test-Path -LiteralPath (Join-Path $deltaDir 'SHA256.txt')))
                Write-Output ('RESULT work-removed=' + (-not (Test-Path -LiteralPath $work)))
                """.Replace("\r\n", "\n", StringComparison.Ordinal);
            var script = Path.Combine(dir, "section.ps1");
            File.WriteAllText(script, (text + body + "\n" + string.Join("\n", tail) + "\n" + after).Replace("\r\n", "\n", StringComparison.Ordinal), new UTF8Encoding(false));

            var info = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" \"{dir}\"");
            var result = BoundedProcess.Run(info, TimeSpan.FromSeconds(120));
            Assert.True(result.ExitCode == 0, "the section failed in report mode: " + result.Output);
            Assert.Contains("RESULT lastexit=0", result.Output, StringComparison.Ordinal);
            Assert.Contains("RESULT hashlist-reachable=False", result.Output, StringComparison.Ordinal);
            Assert.Contains("RESULT work-removed=True", result.Output, StringComparison.Ordinal);
            Assert.StartsWith("delta=no\nmode=report\nreason=delta failed: ", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "delta-status.txt"))), StringComparison.Ordinal);
        }
        finally
        {
            Scratch.Delete(dir);
        }
    }

    // The functions of publish.ps1 by name, as they are (a one-line function ends on its own line, the others at the next closing brace in column 0), joined with line feeds.
    private static string FunctionsOf(string[] lines, params string[] names)
    {
        var text = new StringBuilder();
        foreach (var name in names)
        {
            var start = Array.FindIndex(lines, l => l.StartsWith("function " + name + "(", StringComparison.Ordinal) || l.StartsWith("function " + name + " ", StringComparison.Ordinal));
            Assert.True(start >= 0, "function " + name + " is not in publish.ps1");
            var stop = lines[start].TrimEnd().EndsWith('}') ? start : Array.FindIndex(lines, start, l => l == "}");
            Assert.True(stop >= start, "the end of function " + name);
            text.Append(string.Join("\n", lines[start..(stop + 1)])).Append('\n');
        }

        return text.ToString();
    }

    private DeltaDescriptor ReadDescriptor(string name)
    {
        var bytes = File.ReadAllBytes(Path.Combine(_run.Dir, "delta-" + name, Root + ".app.json"));
        Assert.True(DeltaDescriptor.TryParse(bytes, Limits.Default, out var descriptor, out var verdict), verdict.Detail);
        Assert.Equal(bytes, descriptor.ToUtf8Bytes()); // the writer of the script and the writer of the library agree on this very file
        Assert.Contains(BundleFormat.InnerManifestName, descriptor.Files);
        return descriptor;
    }
}
