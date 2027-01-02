using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using PcMieru.BundleCheck;

namespace PcMieru.Update.Tests;

/// <summary>
/// tools/sign-release.ps1 and "BundleCheck signatures" (docs/SIGNING.md). The script runs for real only when the owner is at the PC with the key, so what it relies on is
/// run here: the functions it takes from publish.ps1, the comparison "nothing but the signature changed", and the check that a file carries its own certificate chain.
/// The signed file is one that Microsoft signed (the runtime of this test); no certificate is made for the tests.
/// </summary>
public sealed class SignReleaseScriptTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pcmieru-update-tests-sign-" + Guid.NewGuid().ToString("N"));

    public SignReleaseScriptTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A scratch folder in the temp folder: a leftover is harmless.
        }
    }

    private static string SignedFile => typeof(object).Assembly.Location;

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PcMieru.slnx")) || File.Exists(Path.Combine(dir.FullName, "global.json")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("the repository root was not found");
    }

    private static string ScriptPath => Path.Combine(RepoRoot(), "tools", "sign-release.ps1");

    private static string ScriptText => File.ReadAllText(ScriptPath);

    /// <summary>The signed file without its signature, as it was before signing: another checksum, an empty table entry, no table.</summary>
    private static byte[] WithoutSignature(byte[] signed)
    {
        var bytes = (byte[])signed.Clone();
        var optional = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x3C)) + 24;
        var entry = optional + (BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(optional)) == 0x20B ? 144 : 128);
        var table = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(entry));
        Assert.True(table > 0, "the runtime of this test is not signed");
        bytes.AsSpan(optional + 64, 4).Fill(0x5A);
        bytes.AsSpan(entry, 8).Clear();
        return bytes[..table];
    }

    private string RunPowerShell(string body)
    {
        var script = Path.Combine(_dir, "run.ps1");
        var text = $$"""
            Set-StrictMode -Version Latest
            $ErrorActionPreference = 'Stop'
            Add-Type -AssemblyName System.Security
            $source = '{{ScriptPath.Replace("'", "''", StringComparison.Ordinal)}}'
            $ast = [System.Management.Automation.Language.Parser]::ParseFile($source, [ref]$null, [ref]$null)
            foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) { . ([scriptblock]::Create($f.Extent.Text)) }
            function Try-It([scriptblock]$Block) { try { & $Block | Out-Null; 'passed' } catch { 'refused: ' + $_.Exception.Message } }
            $dir = '{{_dir.Replace("'", "''", StringComparison.Ordinal)}}'
            $signed = '{{SignedFile.Replace("'", "''", StringComparison.Ordinal)}}'
            {{body}}
            """;
        File.WriteAllText(script, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var info = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.Environment.Remove("PSModulePath"); // a test started from pwsh would hand its modules to Windows PowerShell
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(120_000), "powershell.exe did not end");
        Assert.True(process.ExitCode == 0, error.Result + output);
        return output.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    [Fact]
    public void Every_function_it_takes_from_publish_exists_and_loads()
    {
        var names = Regex.Match(ScriptText, @"'publish\.ps1'\) @\((?<n>.+?)\)\)\)\)", RegexOptions.Singleline).Groups["n"].Value;
        Assert.Contains("'New-DeltaAssets'", names, StringComparison.Ordinal);
        var output = RunPowerShell($$"""
            $publish = Join-Path (Split-Path -Parent $source) 'publish.ps1'
            $names = @({{names}})
            . ([scriptblock]::Create((Get-FunctionText $publish $names)))
            foreach ($n in $names) { if (-not (Test-Path ('function:' + $n))) { throw "$n did not load" } }
            'loaded ' + $names.Count
            Try-It { Get-FunctionText $publish @('No-SuchFunction') }
            """);
        Assert.Contains("loaded 20", output, StringComparison.Ordinal);
        Assert.Contains("refused: ", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_signature_does_not_change_the_unsigned_hash_and_any_other_byte_does()
    {
        var signed = File.ReadAllBytes(SignedFile);
        var plain = WithoutSignature(signed);
        File.WriteAllBytes(Path.Combine(_dir, "plain.dll"), plain);
        plain[^1] ^= 0xFF;
        File.WriteAllBytes(Path.Combine(_dir, "changed.dll"), plain);
        File.WriteAllBytes(Path.Combine(_dir, "tail.dll"), [.. signed, 0, 0, 0, 0, 0, 0, 0, 0]);

        var output = RunPowerShell("""
            $a = Get-UnsignedHash $signed
            'plain ' + ($a -eq (Get-UnsignedHash (Join-Path $dir 'plain.dll')))
            'changed ' + ($a -eq (Get-UnsignedHash (Join-Path $dir 'changed.dll')))
            'tail ' + (Try-It { Get-UnsignedHash (Join-Path $dir 'tail.dll') })
            """);
        Assert.Contains("plain True", output, StringComparison.Ordinal);
        Assert.Contains("changed False", output, StringComparison.Ordinal);
        Assert.Contains("tail refused: the certificate table", output, StringComparison.Ordinal); // bytes behind the table are not covered by the hash, so they may not exist
    }

    [Fact]
    public void A_file_must_carry_its_intermediate_certificate_and_be_signed_with_the_asked_one()
    {
        var output = RunPowerShell("""
            $s = Get-PeSignature $signed
            'chain ' + (Try-It { Assert-CarriesItsChain $s.Signer $s.Certificates 'x.dll' })
            $alone = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2Collection
            [void]$alone.Add($s.Signer)
            'alone ' + (Try-It { Assert-CarriesItsChain $s.Signer $alone 'x.dll' })
            'own ' + (Try-It { Assert-OurSignature $signed $s.Thumbprint })
            'other ' + (Try-It { Assert-OurSignature $signed ('0' * 40) })
            'print ' + (Try-It { ConvertTo-Thumbprint 'not a thumbprint' })
            """);
        Assert.Contains("chain passed", output, StringComparison.Ordinal);
        Assert.Contains("alone refused: x.dll does not carry the intermediate certificate", output, StringComparison.Ordinal);
        Assert.Contains("own passed", output, StringComparison.Ordinal);
        Assert.Contains("other refused: ", output, StringComparison.Ordinal);
        Assert.Contains("is signed with another certificate", output, StringComparison.Ordinal);
        Assert.Contains("print refused: ", output, StringComparison.Ordinal);
    }

    [Fact]
    public void An_issuer_with_the_same_name_and_another_key_is_not_the_issuer()
    {
        var output = RunPowerShell("""
            function New-Fake([byte]$Subject, [byte]$Issuer, [string]$Oid, [byte[]]$Raw) {
                [pscustomobject]@{ SubjectName = @{ RawData = [byte[]]@($Subject) }; IssuerName = @{ RawData = [byte[]]@($Issuer) }; Extensions = @(@{ Oid = @{ Value = $Oid }; RawData = $Raw }) }
            }
            $leaf = New-Fake 1 2 '2.5.29.35' @(0x30, 4, 0x80, 2, 7, 8)
            'same ' + (Test-IsIssuer $leaf (New-Fake 2 3 '2.5.29.14' @(4, 2, 7, 8)))
            'key ' + (Test-IsIssuer $leaf (New-Fake 2 3 '2.5.29.14' @(4, 2, 7, 9)))
            'name ' + (Test-IsIssuer $leaf (New-Fake 4 3 '2.5.29.14' @(4, 2, 7, 8)))
            """);
        Assert.Equal("same True\nkey False\nname False\n", output);
    }

    /// <summary>The step Publish against a release in memory: what it may publish, and that in every other case the draft stays a draft.</summary>
    [Theory]
    [InlineData("", "done", "False")]
    [InlineData("$runs = '[{\"status\":\"in_progress\"}]'", "refused: release.yml is still running", "True")]
    [InlineData("$state.thumbprint = ''", "refused: the files were signed again after Pack", "True")]
    [InlineData("$script:draft = $false", "refused: v1.2.3 is already published", "False")]
    [InlineData("$remote['a.zip'] = 'somebody else'", "refused: a.zip of the draft is not the file this signing started from", "True")]
    [InlineData("$script:swapAfterDownload = $true", "refused: a.zip of the draft is not our file", "True")]
    [InlineData("[IO.File]::WriteAllText((Join-Path $outDir 'a.zip'), 'changed')", "refused: a.zip changed after Pack", "True")]
    public void Publish_makes_only_the_packed_files_public(string change, string expected, string draftAfter)
    {
        var output = RunPowerShell($$"""
            . ([scriptblock]::Create((Get-FunctionText (Join-Path (Split-Path -Parent $source) 'publish.ps1') @('Write-Step', 'Get-Sha256', 'Write-Utf8File'))))
            $Version = '1.2.3'; $tag = 'v1.2.3'; $Repo = 'x/y'
            $workRoot = $dir; $ciDir = Join-Path $dir 'ci'; $outDir = Join-Path $dir 'out'
            $stateFile = Join-Path $dir 'state.json'; $packFile = Join-Path $dir 'pack.json'
            New-Item -ItemType Directory $ciDir, $outDir | Out-Null
            [IO.File]::WriteAllText((Join-Path $ciDir 'a.zip'), 'unsigned'); [IO.File]::WriteAllText((Join-Path $ciDir 'old.json'), 'old')
            [IO.File]::WriteAllText((Join-Path $outDir 'a.zip'), 'signed'); [IO.File]::WriteAllText((Join-Path $outDir 'b.json'), 'b')
            function Get-TextHash([string]$Text) { $f = Join-Path $dir 'hash.tmp'; [IO.File]::WriteAllText($f, $Text); Get-Sha256 $f }
            $remote = @{ 'a.zip' = 'unsigned'; 'old.json' = 'old' }
            $script:draft = $true; $script:swapAfterDownload = $false; $runs = '[{"status":"completed"}]'
            function Invoke-Gh([string[]]$GhArgs) {
                switch ($GhArgs[0] + ' ' + $GhArgs[1]) {
                    'run list' { return $runs }
                    'release view' { return (ConvertTo-Json -Depth 5 -InputObject @{ isDraft = $script:draft; tagName = $tag; assets = @($remote.Keys | ForEach-Object { @{ name = $_; digest = 'sha256:' + (Get-TextHash $remote[$_]) } }) }) }
                    'release delete-asset' { $remote.Remove($GhArgs[3]); return '' }
                    'release upload' { foreach ($p in $GhArgs | Select-Object -Skip 6) { $remote[(Split-Path -Leaf $p)] = [IO.File]::ReadAllText($p) }; return '' }
                    'release download' { foreach ($n in $remote.Keys) { [IO.File]::WriteAllText((Join-Path $GhArgs[6] $n), $remote[$n]) }; if ($script:swapAfterDownload) { $remote['a.zip'] = 'unsigned' }; return '' }
                    'release edit' { $script:draft = $false; return '' }
                    default { throw "unexpected gh $GhArgs" }
                }
            }
            $state = [ordered]@{ version = $Version; dryRun = $false; bases = @(); thumbprint = 'AB' }
            $files = @('a.zip', 'b.json' | ForEach-Object { [ordered]@{ name = $_; sha256 = (Get-Sha256 (Join-Path $outDir $_)) } })
            Write-Json $packFile ([ordered]@{ version = $Version; signed = $true; thumbprint = 'AB'; buildId = 'x'; files = $files })
            {{change}}
            Write-Json $stateFile $state
            try { Invoke-Publish | Out-Null; 'done ' + (($remote.Keys | Sort-Object) -join ',') } catch { 'refused: ' + $_.Exception.Message }
            'draft ' + $script:draft
            """);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Contains("draft " + draftAfter, output, StringComparison.Ordinal);
        if (expected == "done")
        {
            Assert.Contains("done a.zip,b.json", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_script_never_handles_the_pin_and_never_prints_who_signed()
    {
        var code = string.Join('\n', ScriptText.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));
        foreach (var banned in new[] { "Read-Host", "Get-Credential", "SecureString", "ykman", "/kc", "/csp", "/debug", "'/v'", ".Subject)", ".Subject ", "--force" })
        {
            Assert.DoesNotContain(banned, code, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(code, c => c > 127);
        Assert.Single(Regex.Matches(code, @"@\('sign',")); // one call for all files: one PIN
    }

    [Fact]
    public void Signatures_counts_the_program_files_and_names_the_unsigned_ones()
    {
        File.Copy(SignedFile, Path.Combine(_dir, "signed.dll"));
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.Copy(typeof(Cli).Assembly.Location, Path.Combine(_dir, "sub", "ours.dll"));
        File.WriteAllText(Path.Combine(_dir, "readme.txt"), "not a program");

        var (code, output, error) = RunCli("signatures", _dir);
        Assert.Equal(0, code);
        Assert.Equal("", error);
        Assert.Equal(["unsigned sub/ours.dll", "OK: 1 valid, 1 unsigned"], output.ReplaceLineEndings("\n").TrimEnd().Split('\n'));
    }

    [Fact]
    public void Signatures_fails_for_a_file_that_was_changed_after_signing_and_for_a_folder_without_programs()
    {
        Assert.Equal(1, RunCli("signatures", _dir).Code);

        var bytes = File.ReadAllBytes(SignedFile);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(Path.Combine(_dir, "broken.dll"), bytes);
        var (code, output, error) = RunCli("signatures", _dir);
        Assert.Equal(1, code);
        Assert.Contains("FAIL Signature: the signature of 'broken.dll' is not valid", error, StringComparison.Ordinal);
        Assert.DoesNotContain("OK", output, StringComparison.Ordinal);
    }

    private static (int Code, string Output, string Error) RunCli(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = Cli.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }
}
