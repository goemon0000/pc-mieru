<#
.SYNOPSIS
  Repository hygiene check. Fails (exit 1) on two things in the tracked files (git ls-files):
    (a) an absolute user-profile path (drive C, the Users folder, either slash, any case) in a text file that is not in tools/hygiene-userpath-allow.txt;
    (b) a file tracked directly in the repository root that is not in tools/hygiene-root-allow.txt.
  It also fails when it looks at nothing (no tracked files, or no text files), and when an allow-list names a file that no longer needs it.

  Why: a GUI smoke run once left its output (a 60 KB JSON with this PC's paths) in the root under the name of the next argument, and it was committed.

  Output never shows the matched text: only the file name and line number.
  Runs on Windows PowerShell 5.1 and PowerShell 7. ASCII only on purpose (no BOM needed).

.PARAMETER Root
  The repository to check. Default: the repository this script is in.
#>
[CmdletBinding()]
param([string]$Root)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

# git prints UTF-8; PowerShell 5.1 would decode it with the console code page (file names with non-ASCII letters would stop matching the allow-lists).
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Root) { $Root = Split-Path -Parent $toolsDir }
$Root = (Resolve-Path -LiteralPath $Root).Path

$script:problems = New-Object System.Collections.Generic.List[string]
function Add-Problem([string]$text) { $script:problems.Add($text) }

function Invoke-Git([string[]]$GitArgs) {
    # Returns the lines of stdout. A git failure is a failure of the check (never a silent "nothing found").
    $ErrorActionPreference = 'Continue'   # Windows PowerShell 5.1 turns any stderr line of a native command into an error under 'Stop'
    $out = & git -C $Root -c core.quotepath=off @GitArgs 2>&1
    $code = $LASTEXITCODE
    $lines = @($out | ForEach-Object { "$_" })
    return [pscustomobject]@{ Code = $code; Lines = $lines }
}

function Read-AllowList([string]$file, [string]$what) {
    # name | reason. Returns a hashtable name -> reason. A missing file, a missing reason or a duplicate is a problem.
    $map = @{}
    $path = Join-Path $toolsDir $file
    if (-not (Test-Path -LiteralPath $path)) { Add-Problem "$what allow-list is missing: tools/$file"; return $map }
    $n = 0
    foreach ($raw in [System.IO.File]::ReadAllLines($path)) {
        $n++
        $line = $raw.Trim()
        if ($line -eq '' -or $line.StartsWith('#')) { continue }
        $bar = $line.IndexOf('|')
        if ($bar -lt 1) { Add-Problem "tools/${file}:$n has no 'name | reason' form"; continue }
        $name = $line.Substring(0, $bar).Trim()
        $reason = $line.Substring($bar + 1).Trim()
        if ($reason -eq '') { Add-Problem "tools/${file}:$n lists '$name' without a reason"; continue }
        if ($map.ContainsKey($name)) { Add-Problem "tools/${file}:$n lists '$name' twice"; continue }
        $map[$name] = $reason
    }
    return $map
}

# ---- what is tracked
$ls = Invoke-Git @('ls-files', '-z')
if ($ls.Code -ne 0) { Write-Host ("git ls-files failed (exit {0}): {1}" -f $ls.Code, ($ls.Lines -join ' ')); exit 1 }
$tracked = @(($ls.Lines -join "`n").Split([char]0) | Where-Object { $_ -ne '' })
$trackedCount = $tracked.Count

# ---- (b) root files
$rootAllow = Read-AllowList 'hygiene-root-allow.txt' 'root-file'
$rootFiles = @($tracked | Where-Object { $_.IndexOf('/') -lt 0 })
foreach ($f in $rootFiles) {
    if (-not $rootAllow.ContainsKey($f)) {
        Add-Problem "root file not allowed: $f   (move it under a folder, delete it, or add it to tools/hygiene-root-allow.txt with a reason)"
    }
}
foreach ($name in @($rootAllow.Keys)) {
    if ($trackedCount -gt 0 -and $rootFiles -notcontains $name) { Add-Problem "tools/hygiene-root-allow.txt lists '$name' but it is not a tracked root file (stale entry)" }
}

# ---- (a) absolute user-profile paths in text files
# git grep -I skips binary files. -l '^' lists every text file that has at least one line: that is what the check looks at.
$textList = Invoke-Git @('grep', '--no-color', '-I', '-l', '-e', '^')
if ($textList.Code -gt 1) { Write-Host ("git grep failed (exit {0}): {1}" -f $textList.Code, ($textList.Lines -join ' ')); exit 1 }
$textFiles = @($textList.Lines | Where-Object { $_ -ne '' })
$textCount = $textFiles.Count

# Spellings of "a user's profile folder" that are looked for (any case, any drive letter):
#   drive, backslash or slash, Users, name (a doubled backslash, as inside a C# or JSON string, counts); the MSYS form with a one-letter first folder;
#   and the dashed form Claude Code makes of a project folder (c, two dashes, Users, a dash, name).
# git grep finds the LINES (pattern below); the name after "Users" is then read in PowerShell, so a line with a placeholder and a real path side by side is still caught.
$pattern = '([A-Za-z]:[\\/]+|(^|[^A-Za-z0-9_])/[A-Za-z]/|c--)Users([\\/-]|$)'
$hits = Invoke-Git @('grep', '--no-color', '-I', '-i', '-n', '-E', '-e', $pattern)
if ($hits.Code -gt 1) { Write-Host ("git grep failed (exit {0}): {1}" -f $hits.Code, ($hits.Lines -join ' ')); exit 1 }

# The names that may follow "Users": made-up names used by the tests, and the Windows defaults. NEVER put a real person's name here.
# Anything else after "Users" is a failure, even in a file that is on the allow-list. A <placeholder>, an &lt;placeholder&gt;, %VAR% and $VAR are not names.
$genericNames = @('alice', 'alice2', 'bob', 'x', 'someone', 'user', 'synthetic-usr', 'zz_owner', 'zzuser', 'smoketestuser', 'slot', 'pc', 'private', 'me',
    'foobaro', 'an-extremely-long-folder-name-that-never-fits', 'administrator', 'admini~1', 'default', 'public', 'all',
    (-join ([char[]](0x30E6, 0x30FC, 0x30B6, 0x30FC))))   # the Japanese word for "user"
$nameRegex = [regex]'(?i)(?:[a-z]:[\\/]+|(?<![A-Za-z0-9_])/[a-z]/|(?<dash>c--))users(?:[\\/-]+)(?<tok>[^\\/<>&"'',;:)\]*?|` \t]*)'

$pathAllow = Read-AllowList 'hygiene-userpath-allow.txt' 'user-path'
$hitFiles = @{}
$reportedFiles = @{}
$nameProblems = 0
foreach ($h in $hits.Lines) {
    if ($h -eq '') { continue }
    $m = [regex]::Match($h, '^(?<file>.+?):(?<line>\d+):(?<text>.*)$')
    if (-not $m.Success) { Add-Problem 'could not read a git grep line (format changed?)'; continue }
    $file = $m.Groups['file'].Value
    $lineNo = $m.Groups['line'].Value
    $text = $m.Groups['text'].Value
    # Look at every "Users" spelling on the line: a placeholder or a variable is not a path, anything else is.
    $realPath = $false
    $badName = $false
    $found = $nameRegex.Matches($text)
    if ($found.Count -eq 0) { $realPath = $true; $badName = $true }   # git grep matched but no name could be read: treat as a path with an unknown name
    foreach ($nm in $found) {
        $rest = $text.Substring($nm.Index + $nm.Length)
        $tok = $nm.Groups['tok'].Value.TrimEnd('.').ToLowerInvariant()
        if ($tok -eq '' -and ($rest.StartsWith('<') -or $rest.StartsWith('&'))) { continue }   # a placeholder
        if ($tok.StartsWith('%') -or $tok.StartsWith('$') -or $tok.StartsWith('{')) { continue }   # a variable reference, not a name
        $realPath = $true
        $isGeneric = $false
        foreach ($g in $genericNames) {
            if ($tok -eq $g -or ($nm.Groups['dash'].Success -and $tok.StartsWith($g + '-'))) { $isGeneric = $true; break }
        }
        if (-not $isGeneric) { $badName = $true }
    }
    if (-not $realPath) { continue }
    $hitFiles[$file] = $true
    if (-not $pathAllow.ContainsKey($file)) {
        Add-Problem ("absolute user-profile path: {0}:{1}   (write <USER> instead, or add the file to tools/hygiene-userpath-allow.txt with a reason)" -f $file, $lineNo)
        $reportedFiles[$file] = $true
    }
    if ($badName) {
        Add-Problem ("user name after Users is not on the generic-name list: {0}:{1}   (write <USER>, or use a made-up name from the list in tools/check-repo-hygiene.ps1; the name is not shown)" -f $file, $lineNo)
        $nameProblems++
    }
}
foreach ($name in @($pathAllow.Keys)) {
    if ($textCount -gt 0 -and -not $hitFiles.ContainsKey($name)) { Add-Problem "tools/hygiene-userpath-allow.txt lists '$name' but it has no such path now (stale entry: delete the line)" }
}

# ---- (c) optional private word list, kept OUTSIDE the repository (never committed, never printed)
# One fixed string per line in <home>/.claude/local-name-check.txt. When the file exists, any tracked text file containing one of them (any case) fails the check.
# Only the file name and line number are shown. When the file is absent this step does nothing, so CI and other machines are unaffected.
$localList = $null
foreach ($base in @($env:USERPROFILE, $env:HOME)) {
    if ($base -and -not $localList) {
        $cand = Join-Path (Join-Path $base '.claude') 'local-name-check.txt'
        if (Test-Path -LiteralPath $cand) { $localList = $cand }
    }
}
$localCount = 0
if ($localList) {
    $words = @([System.IO.File]::ReadAllLines($localList) | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' -and -not $_.StartsWith('#') })
    $localCount = $words.Count
    if ($localCount -gt 0) {
        $gargs = @('grep', '-I', '-i', '-n', '-F')
        foreach ($w in $words) { $gargs += @('-e', $w) }
        $lh = Invoke-Git $gargs
        if ($lh.Code -gt 1) { Write-Host ("git grep failed (exit {0})" -f $lh.Code); exit 1 }
        foreach ($h in $lh.Lines) {
            if ($h -eq '') { continue }
            $m = [regex]::Match($h, '^(?<file>.+?):(?<line>\d+):')
            if ($m.Success) { Add-Problem ("private word list hit: {0}:{1}   (the word is not shown)" -f $m.Groups['file'].Value, $m.Groups['line'].Value) }
            else { Add-Problem 'private word list hit (unreadable git grep line)' }
        }
    }
}
Write-Host ("hygiene: private word list: {0}" -f $(if ($localList) { "$localCount word(s) checked" } else { 'not present (skipped)' }))

# ---- the check must see its targets
Write-Host ("hygiene: tracked files {0}, text files scanned {1}, root files {2}, files with a user-profile path {3} (allowed {4})" -f `
    $trackedCount, $textCount, $rootFiles.Count, $hitFiles.Count, ($hitFiles.Count - $reportedFiles.Count))
if ($trackedCount -eq 0) { Add-Problem 'no tracked files: the check looked at nothing' }
if ($textCount -eq 0) { Add-Problem 'no text files scanned: the check looked at nothing' }
if ($rootFiles.Count -eq 0 -and $trackedCount -gt 0) { Add-Problem 'no root files seen although files are tracked: the root check looked at nothing' }

if ($script:problems.Count -gt 0) {
    foreach ($p in $script:problems) { Write-Host "FAIL: $p" }
    Write-Host ("hygiene: FAILED ({0} problem(s))" -f $script:problems.Count)
    exit 1
}
Write-Host 'hygiene: OK'
exit 0
