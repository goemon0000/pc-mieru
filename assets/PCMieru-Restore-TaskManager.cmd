@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "PCMI_TASKMGR_SCRIPT=%~f0"
set "PCMI_TASKMGR_FORCE="
:args
if "%~1"=="" goto run
if /i "%~1"=="/force" goto force
if /i "%~1"=="nopause" goto nopause
echo Unknown option. Use /force or nopause.
set "PCMI_TASKMGR_EXIT=1"
goto finish
:force
set "PCMI_TASKMGR_FORCE=1"
shift
goto args
:nopause
set "PCMI_TASKMGR_NOPAUSE=1"
shift
goto args
:run
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "try { & ([scriptblock]::Create(((Get-Content -LiteralPath $env:PCMI_TASKMGR_SCRIPT -Raw) -split '(?m)^# PowerShell body\r?$', 2)[1])) } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }"
set "PCMI_TASKMGR_EXIT=%ERRORLEVEL%"
:finish
if not defined PCMI_TASKMGR_NOPAUSE pause
exit /b %PCMI_TASKMGR_EXIT%

# PowerShell body
$ErrorActionPreference = 'Stop'
$self = $env:PCMI_TASKMGR_SCRIPT
$force = $env:PCMI_TASKMGR_FORCE -eq '1'
Write-Host 'Moving this folder leaves Debugger pointing to the old location. Run Replace again from the new location.'
if ($self.IndexOfAny([char[]]'%"') -ge 0) {
    throw 'Run this batch from a path without percent signs or double quotes.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    # cmd /s removes the outer quotes. The inner pair protects the path, and /v:off protects exclamation marks.
    $forward = if ($force) { ' /force' } else { '' }
    $noPause = if ($env:PCMI_TASKMGR_NOPAUSE) { ' nopause' } else { '' }
    $arguments = '/d /s /v:off /c ""' + $self + '"' + $forward + $noPause + '"'
    try {
        $child = Start-Process -FilePath (Join-Path ([Environment]::SystemDirectory) 'cmd.exe') -ArgumentList $arguments -Verb RunAs -Wait -PassThru
        $code = $child.ExitCode
        if ($null -eq $code) { $code = 1 }
        exit $code
    } catch {
        throw ('Administrator elevation was declined or failed: ' + $_.Exception.Message)
    }
}

$subkey = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe'
$base = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
function Read-Debugger {
    $key = $base.OpenSubKey($subkey)
    if ($null -eq $key) { return }
    try {
        if ($key.GetValueNames() -contains 'Debugger') {
            [pscustomobject]@{
                Kind = $key.GetValueKind('Debugger')
                Value = $key.GetValue('Debugger', $null, 'DoNotExpandEnvironmentNames')
            }
        }
    } finally {
        $key.Dispose()
    }
}
function Test-PCMieruDebugger($entry) {
    if ($entry.Kind -ne 'String') { return $false }
    # Match a whole executable path. Arguments and ambiguous unquoted paths with spaces count as foreign.
    $value = $entry.Value.Trim()
    return $value -match '^(?:"(?:[a-z]:[\\/]|\\\\)[^"%]*[\\/]PCMieru\.exe"|(?:[a-z]:[\\/]|\\\\)[^\s"%]*[\\/]PCMieru\.exe|"[a-z]:[\\/]PCMieru\.exe"|[a-z]:[\\/]PCMieru\.exe)$'
}

try {
    $current = Read-Debugger
    if ($null -eq $current) {
        Write-Host 'Task Manager is already original.'
        exit 0
    }
    if ($null -ne $current -and -not (Test-PCMieruDebugger $current)) {
        Write-Host ('Existing Debugger (' + $current.Kind + '): ' + ($current.Value -join ', '))
        if (-not $force) { throw 'Another Debugger is set. Use /force to remove it.' }
    }

    $reg = Join-Path ([Environment]::SystemDirectory) 'reg.exe'
    & $reg delete ('HKLM\' + $subkey) /v Debugger /f /reg:64
    if ($LASTEXITCODE -ne 0) { throw 'reg delete failed.' }
    if ($null -ne (Read-Debugger)) { throw 'Debugger is still present after deletion.' }
    Write-Host 'Restored. Press Ctrl+Shift+Esc to open Windows Task Manager.'
} finally {
    $base.Dispose()
}
exit 0
