<#
.SYNOPSIS
  Read-only observer for the real-machine trial of the elevated update route (docs/ADMIN.md, "Real-machine trial of the update from an administrator window"). NOT RUN by the author.

.DESCRIPTION
  It never elevates, never starts PC Mieru, never writes anything. Run it by hand in a NORMAL PowerShell, before and after each step of the trial, and keep the output.
  It prints, for the moment it runs:
    - every PCMieru.exe / recover.exe process: id, parent id, path, and whether its token is elevated (a process that cannot be opened is shown as "unknown");
    - update.mode and admin.always of %LOCALAPPDATA%\PCMieru\gui.ini (and nothing else of that file);
    - for every %LOCALAPPDATA%\PCMieru\update\<id>\state.json: the staged version and the remembered refusal sentence (reason, version, time) if any.
  What to look for is in docs/ADMIN.md. The pass condition of the trial: no elevated process ever shows I\PCMieru.exe as its child (the helper's parent is explorer.exe, and it is not elevated).

  Windows PowerShell 5.1 and pwsh. ASCII only; the file is UTF-8 with BOM.
#>
[CmdletBinding()]
param(
    [string]$Local = (Join-Path $env:LOCALAPPDATA 'PCMieru')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TrialToken
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int length, out int returned);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    public static string Elevated(int pid)
    {
        IntPtr process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero) return "unknown";
        try
        {
            IntPtr token;
            if (!OpenProcessToken(process, 0x0008, out token)) return "unknown"; // TOKEN_QUERY
            try
            {
                int elevated, returned;
                return GetTokenInformation(token, 20, out elevated, 4, out returned) ? (elevated != 0 ? "elevated" : "normal") : "unknown"; // TokenElevation
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }
}
'@

Write-Output ("observed at {0:o}" -f (Get-Date))
Write-Output ''
Write-Output '== processes'
$names = @('PCMieru.exe', 'recover.exe', 'Swap.exe')
$all = Get-CimInstance Win32_Process | Where-Object { $names -contains $_.Name }
if (-not $all) { Write-Output '(none)' }
foreach ($p in $all) {
    $parent = Get-CimInstance Win32_Process -Filter ("ProcessId = {0}" -f $p.ParentProcessId) -ErrorAction SilentlyContinue
    $parentName = if ($parent) { $parent.Name } else { '(gone)' }
    Write-Output ("{0,-12} pid={1,-6} parent={2} ({3}) token={4}" -f $p.Name, $p.ProcessId, $p.ParentProcessId, $parentName, [TrialToken]::Elevated([int]$p.ProcessId))
    Write-Output ("    {0}" -f $p.ExecutablePath)
    Write-Output ("    {0}" -f $p.CommandLine)
}

Write-Output ''
Write-Output '== gui.ini (two keys only)'
$ini = Join-Path $Local 'gui.ini'
if (Test-Path -LiteralPath $ini) {
    Get-Content -LiteralPath $ini | Where-Object { $_ -match '^\s*(update\.mode|admin\.always)\s*=' }
}
else { Write-Output "(no $ini)" }

Write-Output ''
Write-Output '== update state (staged version, remembered refusal)'
$states = Join-Path $Local 'update'
if (Test-Path -LiteralPath $states) {
    foreach ($file in Get-ChildItem -LiteralPath $states -Recurse -Filter state.json -ErrorAction SilentlyContinue) {
        Write-Output $file.FullName
        try {
            $json = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
            $staged = if ($json.PSObject.Properties['Staged'] -and $json.Staged) { $json.Staged.Version } else { '(none)' }
            Write-Output ("    staged: {0}" -f $staged)
            $said = if ($json.PSObject.Properties['LastUserUpdateRefusal']) { $json.LastUserUpdateRefusal } else { $null }
            if ($said) { Write-Output ("    remembered refusal: reason={0} version={1} utc={2}" -f $said.Reason, $said.Version, $said.Utc) }
            else { Write-Output '    remembered refusal: (none)' }
        }
        catch { Write-Output ("    unreadable: {0}" -f $_.Exception.Message) }
    }
}
else { Write-Output "(no $states)" }
