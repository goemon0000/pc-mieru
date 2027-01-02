<#
.SYNOPSIS
    Signs a release that CI built and left as a draft, packs it again and publishes it. Steps and reasons: docs/SIGNING.md.

.DESCRIPTION
    Prepare  (no key)   downloads the draft, checks its hashes, unpacks it and checks that exactly our own programs are unsigned.
    Sign     (the owner) the only step that uses the key. One signtool call for all files; Windows asks for the PIN. This script never asks for it, reads it or keeps it.
    Pack     (no key)   checks the signatures, that nothing but the signatures changed, then makes the manifests, the zip, the delta and SHA256.txt again and proves them.
    Publish  (no key)   replaces the files of the draft, downloads them again to compare, and publishes the draft. A published release is never changed.

    -AssetsFrom <folder> (with Prepare) is a rehearsal: it takes the files from a folder instead of a draft, Pack then expects unsigned programs, and Sign and
    Publish refuse to run.

    The output never names the signer: the certificate carries a person's legal name.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][ValidateSet('Prepare', 'Sign', 'Pack', 'Publish')][string]$Action,
    # Sign only: the SHA-1 thumbprint of the certificate (40 hex digits).
    [string]$Thumbprint = '',
    # Sign only: a file with the intermediate certificate, when the token does not bring it along.
    [string]$IntermediateFile = '',
    [string]$AssetsFrom = '',
    [string]$TimestampUrl = 'http://ts.ssl.com',
    [string]$Repo = 'goemon0000/pc-mieru'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'gc-heap-limit-guard.ps1')
Assert-NoInheritedGcHeapHardLimit

# Our own programs, and nothing else: every other program file of a release comes signed by its maker. A new one is added here on purpose, never by a wildcard.
$OwnPrograms = @(
    'PCMieru.Helper.exe', 'PCMieru.NetMeter.exe', 'PCMieru.Party.dll', 'PCMieru.Party.exe', 'PCMieru.SensorHost.dll', 'PCMieru.SensorHost.exe', 'PCMieru.Swap.exe',
    'PCMieru.dll', 'PCMieru.exe', 'PcMieru.Checks.dll', 'PcMieru.Core.dll', 'PcMieru.Link.dll', 'PcMieru.Party.Core.dll', 'PcMieru.Update.dll', 'PcMieru.Wire.dll',
    'pcmi.dll', 'pcmi.exe'
)

# ---- what publish.ps1 already knows: its functions are taken from the file itself, so the bundle has one implementation ----------

function Get-FunctionText([string]$ScriptPath, [string[]]$Names) {
    $tokens = $null
    $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($ScriptPath, [ref]$tokens, [ref]$errors)
    if (@($errors).Count -gt 0) { throw "$ScriptPath does not parse" }
    $found = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false))
    $parts = New-Object System.Collections.Generic.List[string]
    foreach ($wanted in $Names) {
        $match = @($found | Where-Object { $_.Name -ceq $wanted })
        if ($match.Count -ne 1) { throw "$ScriptPath has $($match.Count) functions named $wanted, expected 1" }
        $parts.Add($match[0].Extent.Text)
    }
    return ($parts -join ([string][char]10 + [string][char]10))
}

# ---- signatures --------------------------------------------------------------------------------------------------------------

# Where the signature of a PE file lives: the checksum, the entry of the certificate table in the header, and the table itself (Offset 0: not signed).
function Get-PeLayout([byte[]]$Bytes, [string]$Label) {
    if ($Bytes.Length -lt 256 -or $Bytes[0] -ne 0x4D -or $Bytes[1] -ne 0x5A) { throw "$Label is not a program file" }
    $pe = [BitConverter]::ToInt32($Bytes, 0x3C)
    if ($pe -lt 0x40 -or $pe + 184 -gt $Bytes.Length -or [BitConverter]::ToUInt32($Bytes, $pe) -ne 0x4550) { throw "$Label has no PE header" }
    $optional = $pe + 24
    $magic = [BitConverter]::ToUInt16($Bytes, $optional)
    if ($magic -eq 0x20B) { $entry = $optional + 144 } elseif ($magic -eq 0x10B) { $entry = $optional + 128 } else { throw "$Label has an unknown PE format" }
    if ($entry + 8 -gt $Bytes.Length) { throw "$Label has a cut off PE header" }
    $offset = [long][BitConverter]::ToUInt32($Bytes, $entry)
    $size = [long][BitConverter]::ToUInt32($Bytes, $entry + 4)
    if (($offset -eq 0) -ne ($size -eq 0)) { throw "$Label has half a certificate table" }
    if ($offset -ne 0 -and ($offset -lt $entry + 8 -or $offset + $size -ne $Bytes.Length)) { throw "the certificate table of $Label is not the end of the file" }
    return [pscustomobject]@{ Checksum = $optional + 64; Entry = $entry; Offset = $offset; Size = $size }
}

# The SHA-256 of a PE file without its signature: the checksum and the table entry read as zero, the table is left out, and the rest is filled with zeros to
# a multiple of 8, as signtool does. Equal before and after signing: nothing but the signature changed.
function Get-UnsignedHash([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $layout = Get-PeLayout $bytes (Split-Path -Leaf $Path)
    [Array]::Clear($bytes, $layout.Checksum, 4)
    [Array]::Clear($bytes, $layout.Entry, 8)
    $length = if ($layout.Offset -ne 0) { [int]$layout.Offset } else { $bytes.Length }
    $padded = New-Object byte[] ([int]([Math]::Ceiling($length / 8.0) * 8))
    [Array]::Copy($bytes, $padded, $length)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($padded)) -replace '-', '').ToLowerInvariant() } finally { $sha.Dispose() }
}

function Read-SignedCms([byte[]]$Encoded) {
    $cms = New-Object System.Security.Cryptography.Pkcs.SignedCms
    $cms.Decode($Encoded)
    return $cms
}

# The signature inside a PE file and its RFC 3161 timestamp. Names stay inside: the callers print thumbprints and file names only.
function Get-PeSignature([string]$Path) {
    $label = Split-Path -Leaf $Path
    $bytes = [IO.File]::ReadAllBytes($Path)
    $layout = Get-PeLayout $bytes $label
    if ($layout.Offset -eq 0) { throw "$label is not signed" }
    $length = [BitConverter]::ToUInt32($bytes, [int]$layout.Offset)
    if ($length -le 8 -or $length -gt $layout.Size) { throw "$label has a broken certificate table" }
    $encoded = New-Object byte[] ([int]$length - 8)
    [Array]::Copy($bytes, [int]$layout.Offset + 8, $encoded, 0, $encoded.Length)
    $cms = Read-SignedCms $encoded
    if ($cms.SignerInfos.Count -ne 1) { throw "$label has $($cms.SignerInfos.Count) signers, expected 1" }
    $signer = $cms.SignerInfos[0]
    $stamps = @($signer.UnsignedAttributes | Where-Object { $_.Oid.Value -eq '1.3.6.1.4.1.311.3.3.1' })
    $stamp = $null
    if ($stamps.Count -eq 1) { $stamp = Read-SignedCms $stamps[0].Values[0].RawData }
    return [pscustomobject]@{ Thumbprint = $signer.Certificate.Thumbprint; Digest = $signer.DigestAlgorithm.Value; Signer = $signer.Certificate; Certificates = $cms.Certificates; Stamp = $stamp }
}

# Whether a certificate is the issuer of another: the name, and the key as well when the certificate says which key signed it (two certificates may share a name).
function Test-IsIssuer($Certificate, $Candidate) {
    if ([BitConverter]::ToString($Candidate.SubjectName.RawData) -ne [BitConverter]::ToString($Certificate.IssuerName.RawData)) { return $false }
    $authority = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.35' })
    $subject = @($Candidate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.14' })
    if ($authority.Count -ne 1 -or $subject.Count -ne 1) { return $true }
    # The subject key identifier is an OCTET STRING (04 length key); the authority key identifier holds the same key as its field [0] (80 length key).
    $key = [BitConverter]::ToString($subject[0].RawData).Substring(3)
    return [BitConverter]::ToString($authority[0].RawData).Contains('80-' + $key)
}

# Follows the issuers from a certificate to its root, using only the certificates that came with the file; the root itself is looked up on this PC. A PC that
# has never seen our intermediate certificate refuses the file (the updater's check does not fetch one), and this PC would not notice: it may have it in its store.
function Assert-CarriesItsChain($Certificate, $Carried, [string]$Label) {
    $current = $Certificate
    for ($step = 0; $step -lt 8; $step++) {
        if ([BitConverter]::ToString($current.SubjectName.RawData) -eq [BitConverter]::ToString($current.IssuerName.RawData)) { return }
        $next = @($Carried | Where-Object { Test-IsIssuer $current $_ }) | Select-Object -First 1
        if ($null -eq $next) {
            $roots = @(Get-ChildItem -LiteralPath 'Cert:\LocalMachine\Root' | Where-Object { (Test-IsIssuer $current $_) -and [BitConverter]::ToString($_.SubjectName.RawData) -eq [BitConverter]::ToString($_.IssuerName.RawData) })
            if ($roots.Count -gt 0) { return }
            throw "$Label does not carry the intermediate certificate (sign again with -IntermediateFile)"
        }
        $current = $next
    }
    throw "$Label has a certificate chain without an end"
}

function Assert-OurSignature([string]$Path, [string]$ExpectedThumbprint) {
    $label = Split-Path -Leaf $Path
    $signature = Get-PeSignature $Path
    if ($signature.Thumbprint -ne $ExpectedThumbprint) { throw "$label is signed with another certificate than the one that was asked for" }
    if ($signature.Digest -ne '2.16.840.1.101.3.4.2.1') { throw "the file digest of $label is not SHA-256" }
    if ($null -eq $signature.Stamp) { throw "$label has no timestamp: its signature would end with the certificate" }
    Assert-CarriesItsChain $signature.Signer $signature.Certificates $label
    Assert-CarriesItsChain $signature.Stamp.SignerInfos[0].Certificate $signature.Stamp.Certificates "the timestamp of $label"
}

# ---- small tools --------------------------------------------------------------------------------------------------------------

function ConvertTo-Thumbprint([string]$Text) {
    if ($Text -notmatch '\A[0-9A-Fa-f]{40}\z') { throw '-Thumbprint must be the 40 hex digits of the certificate, without spaces' }
    return $Text.ToUpperInvariant()
}

# Runs signtool with its output kept back: on a failure only its error lines are shown, and never one that describes the certificate.
function Invoke-SignTool([string[]]$ToolArgs, [switch]$AllowFailure) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $signTool
    $info.Arguments = (@($ToolArgs | ForEach-Object { ConvertTo-ArgumentText $_ }) -join ' ')
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = [System.Diagnostics.Process]::Start($info)
    try {
        $out = $process.StandardOutput.ReadToEndAsync()
        $err = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $code = $process.ExitCode
        if ($code -ne 0) {
            foreach ($line in (($out.Result + [string][char]10 + $err.Result) -split '\r?\n')) {
                if ($line -match '^\s*(SignTool Error:|Error information:|Number of errors:)' -and $line -notmatch 'Issued (to|by)') { Write-Host ('  ' + $line.Trim()) }
            }
            if (-not $AllowFailure) { throw "signtool $($ToolArgs[0]) failed with exit code $code" }
        }
        return $code
    } finally {
        $process.Dispose()
    }
}

function Find-SignTool {
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $found = @(Get-ChildItem -Path (Join-Path $kits '10.*\x64\signtool.exe') -ErrorAction SilentlyContinue | Sort-Object { [version]$_.Directory.Parent.Name } -Descending)
    if ($found.Count -eq 0) { throw "signtool.exe was not found under $kits (Windows SDK)" }
    return $found[0].FullName
}

function Invoke-Gh([string[]]$GhArgs) {
    $text = & gh @GhArgs
    if ($LASTEXITCODE -ne 0) { throw "gh $($GhArgs[0]) $($GhArgs[1]) failed with exit code $LASTEXITCODE" }
    return (@($text) -join ([string][char]10))
}

function Get-Draft {
    $view = ConvertFrom-Json -InputObject (Invoke-Gh @('release', 'view', $tag, '--repo', $Repo, '--json', 'isDraft,tagName,assets'))
    if ($view.isDraft -ne $true) { throw "$tag is already published: its files are never replaced. Make a new version." }
    return $view
}

# A run of release.yml for this tag could delete or replace files of the draft while they are checked and published. A run that starts later needs minutes to get
# there, and then finds a published release and stops.
function Assert-NoReleaseRun {
    $runs = @(ConvertFrom-Json -InputObject (Invoke-Gh @('run', 'list', '--repo', $Repo, '--workflow', 'release.yml', '--branch', $tag, '--limit', '20', '--json', 'status')) | ForEach-Object { $_ })
    if (@($runs | Where-Object { $_.status -ne 'completed' }).Count -gt 0) { throw "release.yml is still running for $tag : wait for it, then run -Action Prepare again" }
}

# The draft holds exactly these files (name -> SHA-256), by what GitHub says now.
function Assert-DraftHolds($Files) {
    $assets = @((Get-Draft).assets)
    Assert-SameNames @($Files.Keys) @($assets | ForEach-Object { [string]$_.name }) 'the draft does not hold exactly our files'
    foreach ($asset in $assets) { if ([string]$asset.digest -cne 'sha256:' + $Files[[string]$asset.name]) { throw "$($asset.name) of the draft is not our file" } }
}

function Write-Json([string]$Path, $Value) { Write-Utf8File $Path ((ConvertTo-Json -InputObject $Value -Depth 6) + [string][char]10) }

function Read-Json([string]$Path, [string]$Hint) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "$Path is missing: run -Action $Hint first" }
    return (ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($Path)))
}

function New-EmptyFolder([string]$Path) {
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force }
    if (Test-Path -LiteralPath $Path) { throw "$Path could not be removed" }
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
}

# Every line of a SHA256.txt must match the file of that name next to it. Returns the names.
function Assert-HashList([string]$Folder) {
    $names = New-Object System.Collections.Generic.List[string]
    foreach ($line in [IO.File]::ReadAllLines((Join-Path $Folder 'SHA256.txt'))) {
        if ($line -notmatch '\A([0-9a-f]{64})  ([0-9A-Za-z._-]+)\z') { throw "SHA256.txt has a line that is not a hash and a name" }
        $hash = $Matches[1]
        $file = $Matches[2]
        if ((Get-Sha256 (Join-Path $Folder $file)) -ne $hash) { throw "$file does not match SHA256.txt" }
        $names.Add($file)
    }
    if ($names.Count -lt 2) { throw 'SHA256.txt lists fewer than two files' }
    return ,$names.ToArray()
}

function Expand-Bundle([string]$ZipPath, [string]$Destination, [string]$RootName) {
    New-EmptyFolder $Destination
    [System.IO.Compression.ZipFile]::ExtractToDirectory($ZipPath, $Destination)
    $top = @(Get-ChildItem -LiteralPath $Destination -Force)
    if ($top.Count -ne 1 -or $top[0].Name -cne $RootName) { throw "the zip does not hold exactly the folder $RootName" }
}

function Get-HashMap([string]$Folder) {
    $map = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::Ordinal)
    foreach ($entry in (Get-FolderEntries $Folder)) { $map[$entry.Path] = $entry.Sha256 }
    return ,$map
}

# The paths whose content is not the same in both folders; a path that only one of them has is an error.
function Get-ChangedPaths($Expected, $Actual, [string]$What) {
    $changed = New-Object System.Collections.Generic.List[string]
    foreach ($path in $Actual.Keys) { if (-not $Expected.ContainsKey($path)) { throw "$What : $path is extra" } }
    foreach ($path in $Expected.Keys) {
        if (-not $Actual.ContainsKey($path)) { throw "$What : $path is missing" }
        if ($Expected[$path] -cne $Actual[$path]) { $changed.Add($path) }
    }
    return ,$changed.ToArray()
}

# The unsigned program files of a folder, as the updater of the app sees them. A signature it would refuse stops the script.
function Get-UnsignedPrograms([string]$Folder) {
    $lines = @(& $bundleCheck signatures $Folder)
    if ($LASTEXITCODE -ne 0) { throw 'the updater would refuse a signature in this folder' }
    Write-Host $lines[-1]
    return ,@($lines | Where-Object { $_.StartsWith('unsigned ', [StringComparison]::Ordinal) } | ForEach-Object { $_.Substring(9) })
}

function Assert-SameNames([string[]]$Expected, [string[]]$Actual, [string]$What) {
    $missing = @($Expected | Where-Object { $Actual -cnotcontains $_ })
    $extra = @($Actual | Where-Object { $Expected -cnotcontains $_ })
    if ($missing.Count -gt 0 -or $extra.Count -gt 0) { throw "$What. Missing: $($missing -join ', '). Not expected: $($extra -join ', ')." }
}

# The unpacked files of CI are what gets signed and what the result is compared with: they must still be the files of the downloaded release.
function Assert-ReferenceIsCi {
    [void](Assert-HashList $ciDir)
    Invoke-BundleCheck @('folder', (Join-Path $refDir $name), $Version, '--outer', (Join-Path $ciDir "$name.manifest.json"))
}

# ---- the steps --------------------------------------------------------------------------------------------------------------

function Invoke-Prepare {
    New-EmptyFolder $workRoot
    New-EmptyFolder $ciDir
    $dryRun = $AssetsFrom -ne ''
    if ($dryRun) {
        Write-Step 'Rehearsal: take the files from a folder'
        foreach ($file in Get-ChildItem -LiteralPath $AssetsFrom -File) { Copy-Item -LiteralPath $file.FullName -Destination $ciDir }
    } else {
        Write-Step "Download the draft $tag"
        $draft = Get-Draft
        [void](Invoke-Gh @('release', 'download', $tag, '--repo', $Repo, '--dir', $ciDir))
        foreach ($asset in @($draft.assets)) {
            if ('sha256:' + (Get-Sha256 (Join-Path $ciDir $asset.name)) -ne [string]$asset.digest) { throw "$($asset.name) is not what GitHub says it is" }
        }
        # The checks below are built from this checkout: it must hold the code that is in the release.
        & git -C $root diff --quiet "refs/tags/$tag" -- src tests/PcMieru.Gui.Tests tools/BundleCheck tools/publish.ps1
        if ($LASTEXITCODE -ne 0) { throw "this checkout is not the code of $tag (fetch the tags and check out $tag)" }
    }

    $listed = Assert-HashList $ciDir
    Assert-SameNames (@($listed) + 'SHA256.txt') @(Get-ChildItem -LiteralPath $ciDir -File | ForEach-Object { $_.Name }) 'the files and SHA256.txt do not agree'
    $hasDelta = $listed -ccontains "$name.app.json"

    Write-Step 'Build the bundle validator'
    Invoke-Dotnet @('build', (Join-Path $root 'tools\BundleCheck\BundleCheck.csproj'), '-c', 'Release', '-o', (Split-Path -Parent $bundleCheck), '--nologo')
    $arguments = @('zip', (Join-Path $ciDir "$name.zip"), (Join-Path $ciDir "$name.manifest.json"), $Version, '--sha256', (Join-Path $ciDir 'SHA256.txt'))
    if ($hasDelta) { $arguments += @('--delta-zip', (Join-Path $ciDir "$name.app.zip"), '--delta-json', (Join-Path $ciDir "$name.app.json")) }
    Invoke-BundleCheck $arguments

    Write-Step 'Unpack, and look for unsigned programs'
    Expand-Bundle (Join-Path $ciDir "$name.zip") $refDir $name
    Expand-Bundle (Join-Path $ciDir "$name.zip") $appDir $name
    Assert-SameNames $OwnPrograms (Get-UnsignedPrograms (Join-Path $refDir $name)) 'the unsigned programs are not exactly our own'

    $bases = @()
    if ($hasDelta) {
        $bases = @((Read-Json (Join-Path $ciDir "$name.app.json") 'Prepare').bases | ForEach-Object { [string]$_.version })
        foreach ($base in $bases) {
            if ($base -notmatch $versionPattern) { throw 'the delta names a base that is not a version' }
            Write-Step "Download the delta base $base"
            $dir = Join-Path $basesDir $base
            New-EmptyFolder $dir
            $baseName = "PCMieru-$base-win-x64"
            [void](Invoke-Gh @('release', 'download', "v$base", '--repo', $Repo, '--dir', $dir, '--pattern', "$baseName.zip", '--pattern', "$baseName.manifest.json", '--pattern', 'SHA256.txt'))
            Invoke-BundleCheckTool @('base', (Join-Path $dir "$baseName.zip"), (Join-Path $dir "$baseName.manifest.json"), $base, '--sha256', (Join-Path $dir 'SHA256.txt'))
            Expand-Bundle (Join-Path $dir "$baseName.zip") (Join-Path $dir 'tree') $baseName
        }
    }

    Write-Json $stateFile ([ordered]@{ version = $Version; dryRun = $dryRun; bases = $bases; thumbprint = '' })
    Write-Step 'Prepared'
    if ($dryRun) { Write-Host 'This is a rehearsal. Next: -Action Pack' } else {
        Write-Host "$($OwnPrograms.Count) files are ready to be signed. Next, with the owner at the PC:"
        Write-Host "  powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Version $Version -Action Sign -Thumbprint <thumbprint>"
    }
}

function Invoke-Sign {
    $state = Read-Json $stateFile 'Prepare'
    if ($state.dryRun) { throw 'this is a rehearsal: there is nothing to sign' }
    $wanted = ConvertTo-Thumbprint $Thumbprint
    # What an earlier Pack made is not the result of this signing: it must not be published when this try fails.
    Remove-Item -LiteralPath $packFile -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $packFile) { throw "$packFile could not be removed" }
    Assert-ReferenceIsCi
    # An earlier try may have left some files signed: start from the files of CI again.
    $files = @($OwnPrograms | ForEach-Object { Join-Path (Join-Path $appDir $name) $_ })
    foreach ($program in $OwnPrograms) { Copy-Item -LiteralPath (Join-Path (Join-Path $refDir $name) $program) -Destination (Join-Path (Join-Path $appDir $name) $program) -Force }
    $state.thumbprint = ''
    Write-Json $stateFile $state

    Write-Step "Sign $($files.Count) files (Windows asks for the PIN)"
    $arguments = @('sign', '/sha1', $wanted, '/fd', 'sha256')
    if ($IntermediateFile -ne '') { $arguments += @('/ac', (Resolve-Path -LiteralPath $IntermediateFile).Path) }
    [void](Invoke-SignTool ($arguments + $files))

    # A step of its own: when the timestamp server does not answer, it is asked again without the key and without the PIN.
    Write-Step 'Timestamp'
    for ($try = 1; ; $try++) {
        if ((Invoke-SignTool (@('timestamp', '/tr', $TimestampUrl, '/td', 'sha256') + $files) -AllowFailure) -eq 0) { break }
        if ($try -ge 5) { throw 'the timestamp server did not answer five times; run -Action Sign again later' }
        Start-Sleep -Seconds (10 * $try)
    }

    foreach ($file in $files) { Assert-OurSignature $file $wanted }
    $state.thumbprint = $wanted
    Write-Json $stateFile $state
    Write-Step 'Signed. The key is not needed any more. Next: -Action Pack'
}

function Invoke-Pack {
    $state = Read-Json $stateFile 'Prepare'
    $app = Join-Path $appDir $name
    $ref = Join-Path $refDir $name
    if (-not $state.dryRun -and [string]$state.thumbprint -eq '') { throw 'the files are not signed yet: run -Action Sign first' }
    if (@(Get-Process -Name 'PCMieru.Party' -ErrorAction SilentlyContinue).Count -gt 0) { throw 'Parts Life is running on this PC: close it first, its start check needs it closed' }
    Remove-Item -LiteralPath $packFile -Force -ErrorAction SilentlyContinue
    New-EmptyFolder $outDir
    New-EmptyFolder $work
    Assert-ReferenceIsCi

    Write-Step 'Only the signatures may have changed'
    # A Pack that stopped half way has already written the inner manifest: put the one of CI back, so that the comparison sees only what signing did.
    Copy-Item -LiteralPath (Join-Path $ref $InnerManifestName) -Destination (Join-Path $app $InnerManifestName) -Force
    Remove-Item -LiteralPath (Join-Path $app 'smoke-verify.json') -Force -ErrorAction SilentlyContinue
    $changed = Get-ChangedPaths (Get-HashMap $ref) (Get-HashMap $app) 'the signed folder'
    $unsigned = Get-UnsignedPrograms $app
    if ($state.dryRun) {
        Assert-SameNames @() $changed 'a rehearsal changes nothing'
        Assert-SameNames $OwnPrograms $unsigned 'the unsigned programs are not exactly our own'
    } else {
        Assert-SameNames $OwnPrograms $changed 'the changed files are not exactly our own programs'
        Assert-SameNames @() $unsigned 'a program is not signed'
        foreach ($program in $OwnPrograms) {
            if ((Get-UnsignedHash (Join-Path $ref $program)) -ne (Get-UnsignedHash (Join-Path $app $program))) { throw "$program changed in more than its signature" }
            Assert-OurSignature (Join-Path $app $program) ([string]$state.thumbprint)
        }
    }

    Write-Step 'Inner manifest'
    $buildId = [guid]::NewGuid().ToString('D')
    $innerPath = Join-Path $app $InnerManifestName
    Remove-Item -LiteralPath $innerPath -Force
    Assert-NoHiddenOrSystem $app
    $innerEntries = Get-FolderEntries $app
    Write-Utf8File $innerPath (New-BundleManifestText $Version $buildId $innerEntries)
    Invoke-BundleCheck @('folder', $app, $Version)

    Write-Step 'Run the folder'
    Invoke-VerifyRun $app
    Invoke-BundleCheck @('folder', $app, $Version)

    Write-Step 'Zip, outer manifest and SHA256.txt'
    $zipEntries = New-Object System.Collections.Generic.List[object]
    foreach ($entry in $innerEntries) { $zipEntries.Add($entry) }
    $zipEntries.Add([pscustomobject]@{ Path = $InnerManifestName; Bytes = [long](Get-Item -LiteralPath $innerPath).Length; Sha256 = (Get-Sha256 $innerPath); Full = $innerPath })
    $zip = Join-Path $outDir "$name.zip"
    $outer = Join-Path $outDir "$name.manifest.json"
    $list = Join-Path $outDir 'SHA256.txt'
    New-BundleZip $zip $name $zipEntries
    Write-Utf8File $outer (New-BundleManifestText $Version $buildId $zipEntries)
    $zipHash = Get-Sha256 $zip
    $outerHash = Get-Sha256 $outer
    Write-Utf8File $list ("$zipHash  $name.zip" + [string][char]10 + "$outerHash  $name.manifest.json" + [string][char]10)
    Invoke-BundleCheck @('folder', $app, $Version, '--outer', $outer)
    Invoke-BundleCheck @('zip', $zip, $outer, $Version, '--sha256', $list)
    $fullTree = Join-Path $work 'full'
    Expand-Bundle $zip $fullTree $name
    $expected = Get-HashMap (Join-Path $fullTree $name)

    $startFolder = Join-Path $fullTree $name
    $bases = @($state.bases)
    if ($bases.Count -gt 0) {
        Write-Step 'Delta'
        $baseInfos = New-Object System.Collections.Generic.List[object]
        foreach ($base in $bases) { $baseInfos.Add((Read-DeltaBase (Join-Path $basesDir "$base\PCMieru-$base-win-x64.manifest.json"))) }
        $deltaDir = Join-Path $work 'delta'
        $built = New-DeltaAssets $zipEntries $baseInfos.ToArray() $deltaDir $name $InnerManifestName $Version $buildId $outerHash $zipHash "$name.zip" "$name.manifest.json" ([long](Get-Item -LiteralPath $zip).Length)
        Write-Host $built.Line
        if (-not $built.Built) { throw 'the draft has a delta, but none could be made from the signed files' }
        Invoke-BundleCheckTool @('delta', $built.AppZip, $built.AppJson, $outer, $Version)
        Invoke-BundleCheck @('zip', $zip, $outer, $Version, '--sha256', $built.HashList, '--delta-zip', $built.AppZip, '--delta-json', $built.AppJson) -Limited
        foreach ($base in @($built.Bases | ForEach-Object { $_.Version })) {
            $composed = Join-Path $work "composed-$base"
            Invoke-BundleCheckTool @('compose', '--base', (Join-Path $basesDir "$base\tree\PCMieru-$base-win-x64"), '--delta', $built.AppZip, '--descriptor', $built.AppJson, '--manifest', $outer, '--sha256', $built.HashList, '--out', $composed)
            Assert-SameNames @() (Get-ChangedPaths $expected (Get-HashMap $composed) "composed from $base") "the folder composed from $base differs from the full zip"
            Write-Host "composed from $base : $($expected.Count) files, the same as the full zip"
            $startFolder = $composed
        }
        foreach ($file in @($built.AppZip, $built.AppJson, $built.HashList)) { Copy-Item -LiteralPath $file -Destination $outDir -Force }
    }

    Write-Step 'Start the result as an update does'
    $results = Join-Path $work 'start-results'
    $env:PCM_VERIFY_FOLDER = $startFolder
    try {
        Invoke-Dotnet @('test', (Join-Path $root 'tests\PcMieru.Gui.Tests'), '-c', 'Release', '--nologo', '--filter', 'FullyQualifiedName~VerifyUpdateEntryTests', '--logger', 'trx;LogFileName=start.trx', '--results-directory', $results)
    } finally {
        $env:PCM_VERIFY_FOLDER = $null
    }
    [xml]$report = [IO.File]::ReadAllText((Join-Path $results 'start.trx'))
    $counters = $report.TestRun.ResultSummary.Counters
    if ([int]$counters.executed -lt 3 -or [int]$counters.failed -ne 0) { throw "starting the folder ran $($counters.executed) tests (at least 3 are expected) with $($counters.failed) failed" }

    $files = New-Object System.Collections.Generic.List[object]
    foreach ($file in (Assert-HashList $outDir) + 'SHA256.txt') { $files.Add([ordered]@{ name = $file; sha256 = (Get-Sha256 (Join-Path $outDir $file)) }) }
    Write-Json $packFile ([ordered]@{ version = $Version; signed = (-not $state.dryRun); thumbprint = [string]$state.thumbprint; buildId = $buildId; files = $files.ToArray() })
    foreach ($file in $files) { Write-Host ('{0}  {1}' -f $file.sha256, $file.name) }
    Write-Step $(if ($state.dryRun) { 'Rehearsal passed. Its files are unsigned and cannot be published' } else { 'Packed. Next: -Action Publish' })
}

function Invoke-Publish {
    $pack = Read-Json $packFile 'Pack'
    if ($pack.signed -ne $true -or $pack.version -cne $Version) { throw 'these files are not a signed release of this version' }
    $state = Read-Json $stateFile 'Prepare'
    if ([string]$state.thumbprint -eq '' -or $state.thumbprint -cne $pack.thumbprint) { throw 'the files were signed again after Pack: run -Action Pack again' }
    $ours = @{}
    foreach ($file in @($pack.files)) {
        if ((Get-Sha256 (Join-Path $outDir $file.name)) -ne $file.sha256) { throw "$($file.name) changed after Pack" }
        $ours[[string]$file.name] = [string]$file.sha256
    }

    Write-Step "Replace the files of the draft $tag"
    Assert-NoReleaseRun
    $draft = Get-Draft
    foreach ($asset in @($draft.assets)) {
        # What is there must be what Prepare took, or what an earlier try of this step put there.
        $assetName = [string]$asset.name
        $taken = Join-Path $ciDir $assetName
        $known = @()
        if (Test-Path -LiteralPath $taken) { $known += 'sha256:' + (Get-Sha256 $taken) }
        if ($ours.ContainsKey($assetName)) { $known += 'sha256:' + $ours[$assetName] }
        if ($known -cnotcontains [string]$asset.digest) { throw "$assetName of the draft is not the file this signing started from: run -Action Prepare again" }
        if (-not $ours.ContainsKey($assetName)) { [void](Invoke-Gh @('release', 'delete-asset', $tag, $assetName, '--repo', $Repo, '--yes')) }
    }
    [void](Invoke-Gh (@('release', 'upload', $tag, '--repo', $Repo, '--clobber') + @($ours.Keys | ForEach-Object { Join-Path $outDir $_ })))

    Write-Step 'Download them again and compare'
    $back = Join-Path $workRoot 'uploaded'
    New-EmptyFolder $back
    [void](Invoke-Gh @('release', 'download', $tag, '--repo', $Repo, '--dir', $back))
    Assert-SameNames @($ours.Keys) @(Get-ChildItem -LiteralPath $back -File | ForEach-Object { $_.Name }) 'the draft does not hold exactly our files'
    foreach ($file in $ours.Keys) { if ((Get-Sha256 (Join-Path $back $file)) -ne $ours[$file]) { throw "$file is not the same on GitHub" } }

    Assert-NoReleaseRun
    Assert-DraftHolds $ours
    [void](Invoke-Gh @('release', 'edit', $tag, '--repo', $Repo, '--draft=false', '--latest'))
    Write-Step "$tag is published: https://github.com/$Repo/releases/tag/$tag"
}

# ---------------------------------------------------------------------------------------------------------------------

$versionPattern = '\A(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\z'
if ($Version -notmatch $versionPattern) { throw '-Version must look like 1.2.3' }

try { Add-Type -AssemblyName System.Security.Cryptography.Pkcs } catch { Add-Type -AssemblyName System.Security }
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
. ([scriptblock]::Create((Get-FunctionText (Join-Path $PSScriptRoot 'publish.ps1') @(
    'Write-Step', 'Invoke-Dotnet', 'Get-Sha256', 'Write-Utf8File', 'Get-FolderEntries', 'Assert-NoHiddenOrSystem', 'ConvertTo-JsonText', 'Get-SortedEntries',
    'New-BundleManifestText', 'New-BundleZip', 'Invoke-BundleCheck', 'ConvertTo-ArgumentText', 'Invoke-BundleCheckProcess', 'Invoke-BundleCheckTool', 'Read-DeltaBase',
    'Get-DeltaEntries', 'New-DeltaDescriptorText', 'New-HashListText', 'New-DeltaAssets', 'Invoke-VerifyRun'))))

$tag = "v$Version"
$name = "PCMieru-$Version-win-x64"
$workRoot = Join-Path $root "dist\signing\$Version"
$ciDir = Join-Path $workRoot 'ci'
$refDir = Join-Path $workRoot 'ref'
$appDir = Join-Path $workRoot 'app'
$basesDir = Join-Path $workRoot 'bases'
$outDir = Join-Path $workRoot 'out'
$stateFile = Join-Path $workRoot 'state.json'
$packFile = Join-Path $workRoot 'pack.json'

# What the functions of publish.ps1 read from their script.
$work = Join-Path $workRoot 'work'
$bundleCheck = Join-Path $workRoot 'BundleCheck\BundleCheck.exe'
$InnerManifestName = 'PCMieru.bundle.json'
$floorName = 'full'
$Output = $workRoot
$SmokeFakes = $true
$SmokeFakesShots = $false
$signTool = ''

switch ($Action) {
    'Prepare' { Invoke-Prepare }
    'Sign' { $signTool = Find-SignTool; Invoke-Sign }
    'Pack' { Invoke-Pack }
    'Publish' { Invoke-Publish }
}
