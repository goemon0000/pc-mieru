<#
.SYNOPSIS
  Runs the RTX 5070 GPU trial of DESIGN-D section 6 (and 9) on this machine. For the host only: it loads the real GPU.

.DESCRIPTION
  1. Checks game-running.sh: the owner must NOT be gaming (it must exit 1), before the lease and again before each part.
  2. Takes the lease  pc-share.sh lease pcmi-gpu-trial 30 gpu  (never forced), and gives it back in finally.
  3. Waits SettleSeconds (default 60) so the background computations have let go of the card.
  4. Runs the three filters of tests/PcMieru.GpuTrial.Tests, one after the other, each with -c Release:
       GpuRefusalTrial   (5 cases, judged 78 / 79, no reading, read timeout, start check after the device)
       GpuLiveTrial      (a full run, b cancel, c missing reading, d injected 82 then 83)
       GpuNaturalHeatTrial (30 s, 2 min, 5 min with the real temperature only)
  5. Prints the output folder. Everything of one invocation (per test: seconds.csv, events.jsonl, summary.json, pcm-check.json) is under
     <OutRoot>\<test name>\ ; the .trx of each part is in <OutRoot>\trx\.

  The test project is NOT in PcMieru.slnx: build and test it only through this script (or the same dotnet test line by hand).
  The only way to move the output is the test-only variable PCMIERU_GPU_TRIAL_OUT, which this script sets from -OutRoot.

.PARAMETER Part
  Which parts to run, in this order. Default: all three.

.PARAMETER SettleSeconds
  Seconds to wait after the lease is taken. Default 60.

.PARAMETER OutRoot
  Output folder. Default: %TEMP%\pcmieru-gpu-trial\<utc-stamp>.

.PARAMETER NoBuild
  Skip the build (use the Release build that is already there).
#>
[CmdletBinding()]
param(
    [ValidateSet('Refusal', 'Live', 'Natural')]
    [string[]] $Part = @('Refusal', 'Live', 'Natural'),

    [int] $SettleSeconds = 60,

    [string] $OutRoot,

    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'tests\PcMieru.GpuTrial.Tests\PcMieru.GpuTrial.Tests.csproj'
# The helper scripts live in this user's profile; Git Bash writes drive C as /c and uses forward slashes.
$profileDir = [Environment]::GetFolderPath('UserProfile')
$scripts = '/' + $profileDir.Substring(0, 1).ToLowerInvariant() + ($profileDir.Substring(2) -replace '\\', '/') + '/scripts'
$leaseName = 'pcmi-gpu-trial'

if (-not $OutRoot) {
    $stamp = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'")
    $OutRoot = Join-Path ([IO.Path]::GetTempPath()) (Join-Path 'pcmieru-gpu-trial' $stamp)
}
New-Item -ItemType Directory -Force -Path $OutRoot | Out-Null

$filters = [ordered]@{
    Refusal = 'FullyQualifiedName~GpuRefusalTrial'
    Live    = 'FullyQualifiedName~GpuLiveTrial'
    Natural = 'FullyQualifiedName~GpuNaturalHeatTrial'
}

function Assert-NotGaming {
    # Exit code 1 means nobody is gaming. 0 means the owner is playing: stop, never override.
    & bash "$scripts/game-running.sh"
    if ($LASTEXITCODE -ne 1) {
        throw "game-running.sh returned $LASTEXITCODE (0 = the owner is gaming). Nothing was run."
    }
}

$leased = $false
$failed = @()
try {
    Assert-NotGaming

    & bash "$scripts/pc-share.sh" lease $leaseName 30 gpu
    if ($LASTEXITCODE -ne 0) {
        throw "pc-share.sh lease $leaseName was refused ($LASTEXITCODE). It is never forced: wait and run again."
    }
    $leased = $true

    if (-not $NoBuild) {
        & dotnet build $project -c Release
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
    }

    Write-Host "Settling for $SettleSeconds s so the background computations let go of the GPU..."
    Start-Sleep -Seconds $SettleSeconds

    $env:PCMIERU_GPU_TRIAL_OUT = $OutRoot   # test-only: read by the test project, never by the product
    foreach ($name in $filters.Keys) {
        if ($Part -notcontains $name) { continue }
        Assert-NotGaming
        Write-Host "=== $name : $($filters[$name]) ==="
        & dotnet test $project -c Release --no-build --filter "$($filters[$name])&Category=RealMachine" `
            --logger "trx;LogFileName=$name.trx" --results-directory (Join-Path $OutRoot 'trx')
        if ($LASTEXITCODE -ne 0) {
            $failed += $name
            Write-Warning "$name finished with exit code $LASTEXITCODE (the logs are kept; the host judges)."
        }
    }
}
finally {
    Remove-Item Env:\PCMIERU_GPU_TRIAL_OUT -ErrorAction SilentlyContinue
    if ($leased) {
        & bash "$scripts/pc-share.sh" release $leaseName
    }
    Write-Host ""
    Write-Host "Output folder: $OutRoot"
    if ($failed.Count -gt 0) {
        Write-Host "Parts with failures: $($failed -join ', ')"
    }
}

if ($failed.Count -gt 0) { exit 1 }
