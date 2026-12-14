<#
.SYNOPSIS
  Shows which readings of PC Mieru's command line (pcmi) change between a normal window and an administrator window. For the person who runs it: docs/ADMIN.md.

.DESCRIPTION
  Two steps, run by hand. The script never elevates itself and never asks for elevation (no runas, no UAC prompt): you open the two windows.

    1. In a NORMAL PowerShell:          .\tools\admin-diff.ps1 -Pcmi <path to pcmi.exe>
    2. In an ADMINISTRATOR PowerShell:  .\tools\admin-diff.ps1 -Pcmi <path to pcmi.exe>
       (the script looks at its own token: the first writes capture-normal.json, the second capture-admin.json)
    3. In either window:                .\tools\admin-diff.ps1 -Compare

  What a capture runs (read-only commands only; each one's JSON is kept as it came):
    hw all, health, perf, ps (one sample), services list, startup list, and proc <pid> for a few protected system processes.
  Not run: "check storage" (it saves a new check into the history folder) and "report -o" (it writes a file). Nothing that changes the machine is run:
  no kill, no priority change, no service or startup switch, no --elevate.

  What -Compare writes: a table of every reading whose status differs between the two captures (path, status normal, status admin), counts of each kind of change,
  and the readings that are the same but not ok in BOTH (those are the ones a driver or a missing sensor explains, not rights). Readings are the JSON objects
  that have both "status" and "source" (the shape of Value in the docs). Array elements are matched by key (a process: "pid:creation time", as pcmi ps and perf print it), else pid, id, name, slot, model or letter when they have one, else by position.

  Writes nothing except into the scratch folder (-OutDir, default: %TEMP%\pcmi-admin-diff). Writes no registry, no settings, no folder of PC Mieru.
  Windows PowerShell 5.1 and pwsh. The file is UTF-8 with BOM and CRLF.
#>
[CmdletBinding()]
param(
    [string]$Pcmi,
    [string]$OutDir = (Join-Path $env:TEMP 'pcmi-admin-diff'),
    [switch]$Compare,
    [string[]]$ProcessNames = @('System', 'csrss', 'lsass', 'services', 'wininit', 'MsMpEng', 'SecurityHealthService', 'explorer')
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

function Test-Elevated {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Invoke-Pcmi([string]$exe, [string[]]$arguments, [string]$file) {
    # The output goes to a file, then is read back as UTF-8: the console code page of a Windows PowerShell 5.1 would spoil non-ASCII text.
    $err = $file + '.err'
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -RedirectStandardOutput $file -RedirectStandardError $err -Wait -NoNewWindow -PassThru
    $text = ''
    if (Test-Path -LiteralPath $file) { $text = [IO.File]::ReadAllText($file, [Text.Encoding]::UTF8) }
    Remove-Item -LiteralPath $err -ErrorAction SilentlyContinue
    return [pscustomobject]@{ args = ($arguments -join ' '); exit = $p.ExitCode; text = $text }
}

function Get-Readings($node, [string]$path, [hashtable]$into) {
    # Walk the JSON; every object with "status" and "source" is one reading: path -> status.
    if ($null -eq $node) { return }
    if ($node -is [System.Collections.IList] -and $node -isnot [string]) {
        for ($i = 0; $i -lt $node.Count; $i++) {
            $item = $node[$i]
            $key = "$i"
            if ($item -is [pscustomobject]) {
                foreach ($name in 'key', 'pid', 'id', 'name', 'slot', 'model', 'letter') {
                    $prop = $item.PSObject.Properties[$name]
                    if ($null -ne $prop -and ($prop.Value -is [ValueType] -or $prop.Value -is [string])) { $key = "$($prop.Value)"; break }
                }
            }
            Get-Readings $item "$path[$key]" $into
        }
        return
    }
    if ($node -is [pscustomobject]) {
        $names = @($node.PSObject.Properties.Name)
        if (($names -contains 'status') -and ($names -contains 'source')) {
            $into[$path] = [string]$node.status
            return
        }
        foreach ($n in $names) {
            Get-Readings $node.$n "$path.$n" $into
        }
    }
}

function Read-Capture([string]$file) {
    $doc = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
    $map = @{}
    foreach ($c in $doc.commands) {
        if ([string]::IsNullOrWhiteSpace($c.text)) { continue }
        try { $json = $c.text | ConvertFrom-Json } catch { continue }
        Get-Readings $json ('[' + $c.args + ']') $map
    }
    return [pscustomobject]@{ meta = $doc; map = $map }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

if ($Compare) {
    $normalFile = Join-Path $OutDir 'capture-normal.json'
    $adminFile = Join-Path $OutDir 'capture-admin.json'
    foreach ($f in $normalFile, $adminFile) {
        if (-not (Test-Path -LiteralPath $f)) { throw "Missing $f. Run the script once in a normal window and once in an administrator window first." }
    }
    $n = Read-Capture $normalFile
    $a = Read-Capture $adminFile
    $paths = @($n.map.Keys + $a.map.Keys | Sort-Object -Unique)
    $rows = New-Object System.Collections.Generic.List[object]
    $same = New-Object System.Collections.Generic.List[object]
    foreach ($p in $paths) {
        $sn = if ($n.map.ContainsKey($p)) { $n.map[$p] } else { '(absent)' }
        $sa = if ($a.map.ContainsKey($p)) { $a.map[$p] } else { '(absent)' }
        if ($sn -ne $sa) {
            $rows.Add([pscustomobject]@{ path = $p; normal = $sn; admin = $sa; change = "$sn -> $sa" })
        }
        elseif ($sn -ne 'ok' -and $sn -ne '(absent)') {
            $same.Add([pscustomobject]@{ path = $p; status = $sn })
        }
    }
    Write-Output "normal capture: elevated=$($n.meta.elevated) at $($n.meta.capturedAt)"
    Write-Output "admin capture:  elevated=$($a.meta.elevated) at $($a.meta.capturedAt)"
    if ($n.meta.elevated -eq $true -or $a.meta.elevated -ne $true) {
        Write-Warning 'The captures are not one normal and one elevated: check which window made which file.'
    }
    Write-Output ''
    Write-Output "Readings whose status differs: $($rows.Count) of $($paths.Count)"
    $rows | Group-Object change | Sort-Object Count -Descending | ForEach-Object { Write-Output ('  {0,4}  {1}' -f $_.Count, $_.Name) }
    Write-Output ''
    $rows | Sort-Object path | Format-Table -AutoSize -Wrap | Out-String -Width 200 | Write-Output
    Write-Output "Not ok in BOTH captures (rights do not explain these): $($same.Count)"
    $same | Group-Object status | Sort-Object Count -Descending | ForEach-Object { Write-Output ('  {0,4}  {1}' -f $_.Count, $_.Name) }
    $csv = Join-Path $OutDir 'diff.csv'
    $rows | Sort-Object path | Export-Csv -LiteralPath $csv -NoTypeInformation -Encoding UTF8
    $csv2 = Join-Path $OutDir 'not-ok-in-both.csv'
    $same | Sort-Object path | Export-Csv -LiteralPath $csv2 -NoTypeInformation -Encoding UTF8
    Write-Output ''
    Write-Output "Written: $csv"
    Write-Output "Written: $csv2"
    return
}

if (-not $Pcmi) {
    $cmd = Get-Command pcmi -ErrorAction SilentlyContinue
    if ($cmd) { $Pcmi = $cmd.Source }
}
if (-not $Pcmi -or -not (Test-Path -LiteralPath $Pcmi)) { throw 'Give the path of pcmi.exe with -Pcmi.' }

$elevated = Test-Elevated
$label = if ($elevated) { 'admin' } else { 'normal' }
$work = Join-Path $OutDir ('work-' + $label)
New-Item -ItemType Directory -Force -Path $work | Out-Null

$plan = New-Object System.Collections.Generic.List[object]
$plan.Add(@('hw', 'all', '--json'))
$plan.Add(@('health', '--json'))
$plan.Add(@('perf', '--json'))
$plan.Add(@('ps', '--json', '--top', '400'))
$plan.Add(@('services', 'list', '--json'))
$plan.Add(@('startup', 'list', '--json'))
foreach ($name in $ProcessNames) {
    $found = Get-Process -Name $name -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { $plan.Add(@('proc', "$($found.Id)", '--json')) }
}

$results = New-Object System.Collections.Generic.List[object]
$i = 0
foreach ($arguments in $plan) {
    $i++
    $results.Add((Invoke-Pcmi $Pcmi ([string[]]$arguments) (Join-Path $work ("out-$i.json"))))
}

$capture = [pscustomobject]@{
    elevated = $elevated
    capturedAt = (Get-Date).ToString('s')
    pcmi = $Pcmi
    commands = $results
}
$target = Join-Path $OutDir ("capture-$label.json")
[IO.File]::WriteAllText($target, ($capture | ConvertTo-Json -Depth 8), (New-Object Text.UTF8Encoding($false)))
Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
Write-Output "Window: $label (elevated=$elevated). Commands run: $($results.Count). Written: $target"
Write-Output 'Now run this script once in the other kind of window, then with -Compare.'
