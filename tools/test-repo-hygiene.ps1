<#
.SYNOPSIS
  Mutation test of tools/check-repo-hygiene.ps1: the check must turn RED when the repository is broken in the ways it guards against,
  and GREEN again when the damage is reverted. A check that is always green proves nothing, so this is the test that it can fail.

  It works in a temporary clone of the COMMITTED HEAD of this repository (the real checkout is never touched), and runs the committed
  copy of the check in that clone, in the same PowerShell host that runs this script (so run it once under Windows PowerShell 5.1 and
  once under PowerShell 7 to test both). Exit code 0 only if every case behaved as expected.

  Cases: stray root file named like an argument (--fakes); an absolute user-profile path in a tracked text file (backslash, slash and
  doubled-backslash spellings); a placeholder path (must stay green); a binary file (skipped by design, must stay green); a stale
  allow-list entry; an empty repository (the check must fail because it looks at nothing).
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
Set-StrictMode -Version 2
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $here
$hostExe = (Get-Process -Id $PID).Path
Write-Host ("host: PowerShell {0} ({1})" -f $PSVersionTable.PSVersion, (Split-Path -Leaf $hostExe))

# Pieces of the forbidden text are joined here so that this file itself does not contain it.
$bs = [string][char]92
$drive = 'C:'
$bad1 = $drive + $bs + 'Users' + $bs + 'mutation-probe'          # backslash form
$bad2 = $drive + '/Users/mutation-probe'                         # slash form
$bad3 = $drive + $bs + $bs + 'Users' + $bs + $bs + 'mutation-probe'   # doubled backslash, as inside a C# or JSON string
$okPlaceholder = $drive + $bs + 'Users' + $bs + '<USER>' + $bs + 'x'

function Invoke-G([string]$dir, [string[]]$GitArgs) {
    $o = & git -C $dir -c core.quotepath=off @GitArgs 2>&1
    if ($LASTEXITCODE -ne 0) { throw ("git {0} failed: {1}" -f ($GitArgs -join ' '), ($o -join ' ')) }
    return $o
}

function Run-Check([string]$dir) {
    $script = Join-Path $dir 'tools/check-repo-hygiene.ps1'
    $out = & $hostExe -NoProfile -ExecutionPolicy Bypass -File $script -Root $dir 2>&1
    return [pscustomobject]@{ Code = $LASTEXITCODE; Lines = @($out | ForEach-Object { "$_" }) }
}

$script:failed = 0
$script:n = 0
function Expect([string]$name, [string]$dir, [string]$want, [string]$mustSay, [string]$mustNotSay) {
    $script:n++
    $r = Run-Check $dir
    $got = if ($r.Code -eq 0) { 'GREEN' } else { 'RED' }
    $ok = ($got -eq $want)
    if ($ok -and $mustSay) { $ok = (@($r.Lines | Where-Object { $_ -like "*$mustSay*" }).Count -gt 0) }
    if ($ok -and $mustNotSay) { $ok = (@($r.Lines | Where-Object { $_ -like "*$mustNotSay*" }).Count -eq 0) }
    $mark = if ($ok) { 'ok  ' } else { 'FAIL' }
    Write-Host ("[{0}] case {1}: {2} -> expected {3}, got {4} (exit {5})" -f $mark, $script:n, $name, $want, $got, $r.Code)
    foreach ($l in $r.Lines) { Write-Host ("        | {0}" -f $l) }
    if (-not $ok) { $script:failed++ }
}

# ---- the temporary clone of the committed HEAD
$sha = ((Invoke-G $root @('rev-parse', 'HEAD')) | Select-Object -First 1).Trim()
$common = ((Invoke-G $root @('rev-parse', '--git-common-dir')) | Select-Object -First 1).Trim()
if (-not [System.IO.Path]::IsPathRooted($common)) { $common = Join-Path $root $common }
$dirty = @(& git -C $root status --porcelain -- tools 2>&1)
if ($dirty.Count -gt 0) { Write-Host 'note: tools/ has uncommitted changes; this test runs the COMMITTED version of the check (commit first to test your edits).' }

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('hygiene-test-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$empty = $tmp + '-empty'
try {
    & git clone -q --no-checkout --no-hardlinks $common $tmp 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'clone failed' }
    Invoke-G $tmp @('checkout', '-q', '--detach', $sha) | Out-Null
    Write-Host ("clone of {0} at {1}" -f $sha.Substring(0, 10), 'a temporary folder')

    # 0. the committed state is green (otherwise nothing below means anything)
    Expect 'baseline (committed HEAD)' $tmp 'GREEN' 'hygiene: OK' ''


    # 1. a stray file in the root, named like a command-line argument. --smoke is not in .gitignore, so a plain add tracks it;
    #    --fakes is ignored (so a plain add is refused), but a forced add must still be caught by the check.
    foreach ($stray in @(@('--smoke', @('add', '--', './--smoke')), @('--fakes', @('add', '-f', '--', './--fakes')))) {
        $name = $stray[0]
        $file = Join-Path $tmp $name
        [System.IO.File]::WriteAllText($file, '{}')
        Invoke-G $tmp $stray[1] | Out-Null
        Expect ("stray root file named {0} is tracked" -f $name) $tmp 'RED' ("root file not allowed: {0}" -f $name) ''
        Invoke-G $tmp @('rm', '-q', '-f', '--', ('./' + $name)) | Out-Null
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
        Expect ("stray root file {0} removed again" -f $name) $tmp 'GREEN' 'hygiene: OK' ''
    }

    # 2. an absolute user-profile path in a tracked text file, three spellings; the value must never be printed
    $target = Join-Path $tmp 'docs/SPEC.md'
    $original = [System.IO.File]::ReadAllBytes($target)
    foreach ($case in @(@('backslash', $bad1), @('slash', $bad2), @('doubled backslash', $bad3))) {
        [System.IO.File]::WriteAllBytes($target, $original)
        [System.IO.File]::AppendAllText($target, ("`n" + $case[1] + "`n"))
        Expect ("user-profile path, {0} spelling, in docs/SPEC.md" -f $case[0]) $tmp 'RED' 'absolute user-profile path: docs/SPEC.md:' 'mutation-probe'
    }
    [System.IO.File]::WriteAllBytes($target, $original)
    Invoke-G $tmp @('checkout', '--', 'docs/SPEC.md') | Out-Null
    Expect 'path reverted' $tmp 'GREEN' 'hygiene: OK' ''

    # 3. a placeholder after Users is not a path
    [System.IO.File]::AppendAllText($target, ("`n" + $okPlaceholder + "`n"))
    Expect 'placeholder path stays green' $tmp 'GREEN' 'hygiene: OK' ''
    Invoke-G $tmp @('checkout', '--', 'docs/SPEC.md') | Out-Null

    # 4. a binary file is skipped on purpose (git grep -I)
    $bin = Join-Path $tmp 'assets/mutation-probe.bin'
    $bytes = [System.Text.Encoding]::ASCII.GetBytes($bad1)
    [System.IO.File]::WriteAllBytes($bin, ([byte[]](0, 1, 2, 0) + $bytes + [byte[]](0, 0)))
    Invoke-G $tmp @('add', '--', 'assets/mutation-probe.bin') | Out-Null
    Expect 'binary file with a path inside is skipped' $tmp 'GREEN' 'hygiene: OK' ''
    Invoke-G $tmp @('rm', '-q', '-f', '--', 'assets/mutation-probe.bin') | Out-Null

    # 5. a stale allow-list entry (the file has no such path) must fail
    $allow = Join-Path $tmp 'tools/hygiene-userpath-allow.txt'
    $allowOriginal = [System.IO.File]::ReadAllBytes($allow)
    [System.IO.File]::AppendAllText($allow, "docs/SPEC.md | mutation: a file that has no such path`n")
    Expect 'stale allow-list entry' $tmp 'RED' 'stale entry' ''
    [System.IO.File]::WriteAllBytes($allow, $allowOriginal)
    Expect 'allow-list restored' $tmp 'GREEN' 'hygiene: OK' ''

    # 6. an allow-list entry without a reason must fail
    [System.IO.File]::AppendAllText($allow, "docs/SPEC.md |`n")
    Expect 'allow-list entry without a reason' $tmp 'RED' 'without a reason' ''
    [System.IO.File]::WriteAllBytes($allow, $allowOriginal)

    # 7. a repository with nothing in it: the check must fail because it looks at nothing (and the numbers are printed)
    New-Item -ItemType Directory -Path (Join-Path $empty 'tools') -Force | Out-Null
    Invoke-G $empty @('init', '-q') | Out-Null
    Copy-Item -LiteralPath (Join-Path $tmp 'tools/check-repo-hygiene.ps1') -Destination (Join-Path $empty 'tools/') -Force
    Copy-Item -LiteralPath (Join-Path $tmp 'tools/hygiene-root-allow.txt') -Destination (Join-Path $empty 'tools/') -Force
    Copy-Item -LiteralPath (Join-Path $tmp 'tools/hygiene-userpath-allow.txt') -Destination (Join-Path $empty 'tools/') -Force
    Expect 'empty repository (0 tracked files)' $empty 'RED' 'no tracked files' ''
}
finally {
    foreach ($d in @($tmp, $empty)) {
        if (Test-Path -LiteralPath $d) {
            Get-ChildItem -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Attributes = 'Normal' } catch { } }
            Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue
            if (Test-Path -LiteralPath $d) { Write-Host 'note: a temporary folder could not be removed (it is under the temp folder)' }
        }
    }
}

Write-Host ("cases run: {0}, failed: {1}" -f $script:n, $script:failed)
if ($script:failed -gt 0 -or $script:n -eq 0) { Write-Host 'repo-hygiene mutation test: FAILED'; exit 1 }
Write-Host 'repo-hygiene mutation test: PASSED'
exit 0
