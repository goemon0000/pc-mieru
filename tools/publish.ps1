<#
.SYNOPSIS
  Builds the PC Mieru release folder, zip, outer manifest and SHA256.txt (the pcm-bundle/1 release).

.DESCRIPTION
  1. Publishes Gui, Cli, SensorHost and Party (PCMieru.Party.exe, WPF) one by one (self-contained, ReadyToRun) into separate work folders.
  2. Merges them into one folder. A file that exists in more than one work folder must be byte-identical
     (SHA256); if it is not, the script stops. Nothing is overwritten silently.
  3. Publishes the Helper, the network meter (PCMieru.NetMeter.exe) and the swapper (PCMieru.Swap.exe) with NativeAOT and checks each exe itself:
     DependentLoadFlags must contain LOAD_LIBRARY_SEARCH_SYSTEM32 (0x800) and the static imports must be system DLLs only.
     The swapper is held to more (Test-SwapExe): a narrower import list (no ws2_32, crypt32, rpcrt4, ...), no network type or DLL name anywhere in
     its bytes (the scan is first proved on PcMieru.Update.dll, which does contain them, so a scan that cannot see them stops the publish), no network code
     among the methods the compiler kept (its ILC map, which is trusted only when it names the swap code), and a manifest that says asInvoker and not requireAdministrator.
     Then writes the start gate file PCMieru.gate.txt (a byte for byte copy of assets\PCMieru.gate.txt; every exe refuses to start without it, and
     the validator checks its exact SHA-256, which is fixed in src/PcMieru.Wire/Gate/GateFile.cs).
  4. Writes the inner manifest PCMieru.bundle.json into the folder: format, version, rid, a new buildId (a GUID, per publish),
     gateProtocol and every file of the folder (path with '/', bytes, sha256) except itself.
  5. With -Verify, runs the merged folder: pcmi version / ps / hw, the MCP handshake, PCMieru.exe --smoke, PCMieru.Party.exe --smoke, and the
     network meter started with no arguments (it must start and refuse with exit code 2; it opens nothing).
     The REAL bundle validator (tools/BundleCheck, the code the client will use) judges the folder before and after that run,
     so running the folder must not leave a stray file in it.
     With -SmokeFakes -SmokeFakesShots, the fake GUI captures and JSON report go beside the bundle, in a separate folder.
  6. Zips the folder entry by entry (names with '/', ordinal order; never CreateFromDirectory, which names the entries with
     backslashes under Windows PowerShell 5.1), writes the outer manifest PCMieru-X.Y.Z-win-x64.manifest.json (every file
     including the inner manifest) and SHA256.txt (two lines: the zip and the outer manifest) next to it.
  7. With -Verify, the validator judges the zip against the outer manifest and SHA256.txt. With -SkipZip there is no zip:
     the folder is judged against its own inner manifest. (CI no longer uses -SkipZip: it makes the zip in pwsh and in 5.1.)

  Every file of the required floor is built now (the gate file and PcMieru.Update.dll since step 3, PCMieru.Swap.exe since step 4), so the validator is always asked for the FULL floor
  (--floor full), by CI and by a release alike. There is no partial-floor switch any more: BundleFloor.NotYetBuilt is empty.
  PcMieru.Link.dll (the GUI's link to a PC booted from USB) is checked here like PcMieru.Party.Core.dll, and is not part of the floor:
  a bundle without it is one this script refuses to make, not one a client must refuse.

  A published folder may hold no Hidden or System file (the zip would carry it and the validator would refuse the name or the
  attributes on the client); the script lists with -Force and stops on one.

  Works in Windows PowerShell 5.1 and pwsh. ASCII only on purpose (5.1 reads BOM-less files as ANSI).

.EXAMPLE
  powershell -File tools\publish.ps1 -Version 0.5.0 -Verify
#>
[CmdletBinding()]
param(
    [string]$Version = '0.5.0',
    [string]$Output = '',
    [string]$Runtime = 'win-x64',
    [switch]$Verify,
    [switch]$SkipZip,
    [switch]$SmokeFakes,
    [int]$HelperMaxKB = 8192,
    [int]$NetMeterMaxKB = 8192,
    [int]$SwapMaxKB = 8192,
    [switch]$SmokeFakesShots,
    # WP5 5d (pcm-delta/1): the outer manifests of the 1 or 2 previous releases (newest first), and what to do with the delta built against them.
    # off: nothing (today's script, byte for byte). report | attach: the delta is built and checked, and any failure of it is written to delta-status.txt and ends in
    # the same release as today's. gate: a failure is an error. Anything but off needs -Verify (the delta is checked by BundleCheck) and the zip.
    [ValidateCount(0, 2)][string[]]$DeltaBase = @(),
    [ValidateSet('off', 'report', 'attach', 'gate')][string]$DeltaMode = 'off'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# The two Task Manager batches (assets\PCMieru-Replace-TaskManager.cmd and PCMieru-Restore-TaskManager.cmd) are in the release zip from 0.9.2. An updater of 0.7.3 or older
# rejects any .cmd in the zip (ManifestInvalid), so such an install has to be replaced by hand once (docs/RELEASE-NOTES.md says so); 0.7.4 and newer have the .cmd allow-rule.
$IncludeTaskManagerBatches = $true

# Check before publishing or running any child that inherits this environment.
. (Join-Path $PSScriptRoot 'gc-heap-limit-guard.ps1')
Assert-NoInheritedGcHeapHardLimit

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrEmpty($Output)) { $Output = Join-Path $root 'dist' }
$Output = [IO.Path]::GetFullPath($Output)

# pcm-bundle/1 versions are plain X.Y.Z (no suffix, no leading zero) and the only runtime is win-x64: the manifests say so, and a
# bundle the client would refuse is not worth building.
if ($Version -notmatch '^(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\z') { throw "Version must look like 1.2.3 (each part 0 to 999999), with no suffix and no leading zero (got '$Version')" }
if ($Runtime -ne 'win-x64') { throw "pcm-bundle/1 is win-x64 only (got '$Runtime')" }
if ($SmokeFakesShots -and (-not $Verify -or -not $SmokeFakes)) { throw '-SmokeFakesShots requires -Verify and -SmokeFakes' }
if ($DeltaMode -ne 'off' -and -not $Verify) { throw '-DeltaMode requires -Verify' }
if ($DeltaMode -ne 'off' -and $SkipZip) { throw '-DeltaMode cannot be used with -SkipZip (the delta is made from the zip entries)' }

# The floor the validator is asked for, always spelled out (BundleCheck has no default): the full one, for CI and for a release.
$floorName = 'full'

$InnerManifestName = 'PCMieru.bundle.json'
$taskManagerScripts = @('PCMieru-Replace-TaskManager.cmd', 'PCMieru-Restore-TaskManager.cmd')
foreach ($script in $taskManagerScripts) {
    # Checked even while they stay out of the zip, so the files in assets\ do not rot.
    $bytes = [IO.File]::ReadAllBytes((Join-Path $root "assets\$script"))
    $text = [Text.Encoding]::ASCII.GetString($bytes)
    if (($bytes | Where-Object { $_ -gt 127 }) -or -not $text.EndsWith("`r`n") -or $text -match '(?<!\r)\n|\r(?!\n)') {
        throw "$script must be ASCII without a BOM, with CRLF line endings"
    }
}

# Imports a NativeAOT helper exe (the Helper, the network meter) may have. Everything in here is resolved from System32 once
# DependentLoadFlags has 0x800. Extend it when one of them really needs another system DLL, and say why in the commit.
# (tdh.dll is not here on purpose: the network meter loads it lazily, which the csproj check vouches for; it is no static import.)
$AllowedHelperImports = @(
    'kernel32.dll', 'kernelbase.dll', 'ntdll.dll', 'advapi32.dll', 'user32.dll', 'shell32.dll', 'ole32.dll',
    'oleaut32.dll', 'ws2_32.dll', 'bcrypt.dll', 'crypt32.dll', 'ucrtbase.dll', 'rpcrt4.dll', 'sechost.dll',
    'version.dll', 'wtsapi32.dll', 'setupapi.dll', 'cfgmgr32.dll'
)
$AllowedHelperImportPatterns = @('^api-ms-win-[a-z0-9-]+-l\d+-\d+-\d+\.dll$', '^ext-ms-win-[a-z0-9-]+-l\d+-\d+-\d+\.dll$')

# The swapper (PCMieru.Swap.exe) replaces files and talks to nobody: a narrower list than the Helper's. ws2_32 (sockets) is not in it, and neither are the DLLs
# that only a network or RPC or COM user needs (crypt32, rpcrt4, oleaut32, sechost, wtsapi32, setupapi, cfgmgr32, version, shell32, user32). ole32.dll IS in it: the first AOT publish showed that the NativeAOT runtime itself
# imports it (the CoTaskMem allocator of the marshalling stubs), as the Helper and the network meter show too; it is not a network or RPC library and the swap uses none of its COM. Extend it only for a
# System32 DLL the swapper truly needs, and say why in the commit.
$AllowedSwapImports = @('kernel32.dll', 'kernelbase.dll', 'ntdll.dll', 'advapi32.dll', 'bcrypt.dll', 'ucrtbase.dll', 'ole32.dll')

# Names that mean network code. NativeAOT keeps the names of the types it reaches and of the DLLs it imports, so one of these in the bytes of the swapper means it can
# reach a network type (or has a socket or HTTP DLL imported). Test-SwapExe proves on PcMieru.Update.dll that the scan can see them.
$NetworkMarkers = @('System.Net.Http', 'System.Net.Sockets', 'System.Net.Security', 'System.Net.NameResolution', 'HttpClient', 'HttpMessageHandler', 'SocketsHttpHandler', 'UpdateHttp', 'WebRequest', 'WebClient', 'winhttp', 'wininet', 'ws2_32', 'WSAStartup', 'mswsock', 'dnsapi')

# Text that every NativeAOT exe carries and that contains a marker without being network code: the list of the runtime's feature switches (the first AOT publish showed it in the Helper and in the network
# meter too, which have no network code). It is cut out of the bytes before they are scanned. A real reference to SocketsHttpHandler would show elsewhere, and in the ILC map (Test-SwapMap).
$KnownRuntimeSwitchNames = @('System.Net.SocketsHttpHandler.Http3Support')

# Parts of method names in the ILC map that mean network code, in the map's spelling (dots are underscores). Case-sensitive on purpose.
$NetworkMapFragments = @('System_Net', 'Http', 'Socket', 'WinInet', 'Dns', 'NetworkInformation', 'Feed_Update', 'Feed_Release')
# Exact method names that hold a fragment and are known to read only a local file: the runner's --apply reads the update mode from gui.ini (UpdateModes in Update.Feed). Any other method of that type is still a hit.
$NetworkMapAllowed = @('PcMieru_Update_PcMieru_Update_Feed_UpdateModes__FromIni', 'PcMieru_Update_PcMieru_Update_Feed_UpdateModes__ReadFromFile')

# The test-only entry of the runner (a scripted verdict, a stop at a named step) lives in the test-only build of the swapper and in no shipped program. Its option name and its environment variable
# must not be in the published exe, as ASCII or as UTF-16 text (Test-NoTestEntry), and none of the names in $TestEntryMapFragments may be a compiled method in the ILC map (Test-SwapMap).
$TestEntryNames = @('--test-swap', 'PCMIERU_SWAP_TEST')
$TestEntryMapFragments = @('TestEntry', 'StopHere', 'WriteTestMarker')

function Write-Step([string]$Text) { Write-Host ('== ' + $Text) -ForegroundColor Cyan }

function Invoke-Dotnet([string[]]$DotnetArgs) {
    Write-Host ('dotnet ' + ($DotnetArgs -join ' '))
    & dotnet @DotnetArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($DotnetArgs[0]) failed with exit code $LASTEXITCODE" }
}

# NativeAOT links with the MSVC toolchain, and the ILCompiler package finds it through vswhere.exe.
function Add-VswhereToPath {
    if (Get-Command vswhere.exe -ErrorAction SilentlyContinue) { return }
    $pf86 = ${env:ProgramFiles(x86)}
    if (-not $pf86) { return }
    $installer = Join-Path $pf86 'Microsoft Visual Studio\Installer'
    if (Test-Path -LiteralPath (Join-Path $installer 'vswhere.exe')) {
        $env:PATH = $installer + ';' + $env:PATH
        Write-Host ('vswhere added to PATH: ' + $installer)
    }
}

if (-not ('PcMieru.Build.PeInfo' -as [type])) {
    # C# 5 only: Windows PowerShell 5.1 compiles this with the old csc.
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PcMieru.Build
{
    public sealed class PeInfo
    {
        public bool HasLoadConfig;
        public int DependentLoadFlags;
        public bool IsManaged;
        public List<string> Imports = new List<string>();
        public List<string> DelayImports = new List<string>();

        private byte[] b;
        private int sectionTable;
        private int sectionCount;

        public static PeInfo Read(string path)
        {
            PeInfo info = new PeInfo();
            info.Parse(File.ReadAllBytes(path));
            return info;
        }

        private void Parse(byte[] data)
        {
            b = data;
            if (b.Length < 0x40 || b[0] != (byte)'M' || b[1] != (byte)'Z') throw new InvalidDataException("not a PE file (MZ)");
            int pe = BitConverter.ToInt32(b, 0x3C);
            if (pe < 0 || pe + 24 > b.Length || BitConverter.ToUInt32(b, pe) != 0x00004550u) throw new InvalidDataException("not a PE file (PE signature)");
            sectionCount = BitConverter.ToUInt16(b, pe + 6);
            int optionalSize = BitConverter.ToUInt16(b, pe + 20);
            int opt = pe + 24;
            if (BitConverter.ToUInt16(b, opt) != 0x20B) throw new InvalidDataException("expected a PE32+ (64-bit) image");
            sectionTable = opt + optionalSize;
            int dirCount = BitConverter.ToInt32(b, opt + 108);
            int dirs = opt + 112;

            uint importRva = Dir(dirs, dirCount, 1);
            if (importRva != 0)
            {
                int off = Offset(importRva);
                while (off + 20 <= b.Length)
                {
                    uint nameRva = BitConverter.ToUInt32(b, off + 12);
                    uint thunk = BitConverter.ToUInt32(b, off + 16);
                    if (nameRva == 0 && thunk == 0) break;
                    Imports.Add(Ascii(Offset(nameRva)));
                    off += 20;
                }
            }

            uint delayRva = Dir(dirs, dirCount, 13);
            if (delayRva != 0)
            {
                int off = Offset(delayRva);
                while (off + 32 <= b.Length)
                {
                    uint nameRva = BitConverter.ToUInt32(b, off + 4);
                    if (nameRva == 0) break;
                    DelayImports.Add(Ascii(Offset(nameRva)));
                    off += 32;
                }
            }

            IsManaged = Dir(dirs, dirCount, 14) != 0;

            uint cfgRva = Dir(dirs, dirCount, 10);
            if (cfgRva != 0)
            {
                int off = Offset(cfgRva);
                uint size = BitConverter.ToUInt32(b, off);
                // IMAGE_LOAD_CONFIG_DIRECTORY64: DependentLoadFlags is the WORD at offset 78.
                if (size >= 80)
                {
                    HasLoadConfig = true;
                    DependentLoadFlags = BitConverter.ToUInt16(b, off + 78);
                }
            }
        }

        private uint Dir(int dirs, int count, int index)
        {
            if (index >= count) return 0;
            return BitConverter.ToUInt32(b, dirs + 8 * index);
        }

        private int Offset(uint rva)
        {
            for (int i = 0; i < sectionCount; i++)
            {
                int s = sectionTable + 40 * i;
                uint virtualSize = BitConverter.ToUInt32(b, s + 8);
                uint virtualAddress = BitConverter.ToUInt32(b, s + 12);
                uint rawSize = BitConverter.ToUInt32(b, s + 16);
                uint rawPointer = BitConverter.ToUInt32(b, s + 20);
                uint span = Math.Max(virtualSize, rawSize);
                if (rva >= virtualAddress && rva < virtualAddress + span) return (int)(rva - virtualAddress + rawPointer);
            }
            throw new InvalidDataException("RVA 0x" + rva.ToString("X") + " is outside every section");
        }

        private string Ascii(int offset)
        {
            int end = offset;
            while (end < b.Length && b[end] != 0) end++;
            return Encoding.ASCII.GetString(b, offset, end - offset);
        }
    }
}
'@
}

function Test-AotExe([string]$Path, [string]$Label, [string[]]$AllowedImports = $AllowedHelperImports) {
    $pe = [PcMieru.Build.PeInfo]::Read($Path)
    $problems = New-Object System.Collections.Generic.List[string]
    if ($pe.IsManaged) { $problems.Add('the exe has a CLR header: it is not a NativeAOT image') }
    if (-not $pe.HasLoadConfig) {
        $problems.Add('no load configuration directory: /DEPENDENTLOADFLAG was not applied')
    } elseif (($pe.DependentLoadFlags -band 0x800) -ne 0x800) {
        $problems.Add(('DependentLoadFlags is 0x{0:X}, LOAD_LIBRARY_SEARCH_SYSTEM32 (0x800) is missing' -f $pe.DependentLoadFlags))
    }
    $all = @($pe.Imports) + @($pe.DelayImports)
    foreach ($name in $all) {
        $lower = $name.ToLowerInvariant()
        $ok = $AllowedImports -contains $lower
        if (-not $ok) { foreach ($p in $AllowedHelperImportPatterns) { if ($lower -match $p) { $ok = $true; break } } }
        if (-not $ok) { $problems.Add("unexpected import: $name (the list for the $Label is short on purpose; extend it only if it is a System32 DLL the $Label truly needs)") }
    }
    Write-Host ($Label + ' imports : ' + ((@($pe.Imports) | Sort-Object) -join ', '))
    if (@($pe.DelayImports).Count -gt 0) { Write-Host ($Label + ' delay   : ' + ((@($pe.DelayImports) | Sort-Object) -join ', ')) }
    Write-Host ($Label + ' load flags: 0x{0:X}' -f $pe.DependentLoadFlags)
    if ($problems.Count -gt 0) { throw ($Label + " check failed:`n  " + ($problems -join "`n  ")) }
}

# Which of $NetworkMarkers are in the file (as ASCII or as UTF-16 text, whatever the case). One char per byte (Latin-1) so that every byte pattern is found as it is.
function Find-NetworkMarkers([string]$Path) {
    $text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($Path))
    foreach ($known in $KnownRuntimeSwitchNames) { $text = $text.Replace($known, '') }
    $found = New-Object System.Collections.Generic.List[string]
    foreach ($marker in $NetworkMarkers) {
        $wide = (($marker.ToCharArray() | ForEach-Object { [string]$_ }) -join [string][char]0)
        if ($text.IndexOf($marker, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $text.IndexOf($wide, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found.Add($marker) }
    }
    return ,$found
}

# Which of $Names are in $Bytes, as ASCII text or as UTF-16 text, whatever the case (one char per byte, Latin-1, so that every byte pattern is found as it is).
function Find-NamesInBytes([byte[]]$Bytes, [string[]]$Names) {
    $text = [Text.Encoding]::GetEncoding(28591).GetString($Bytes)
    $found = New-Object System.Collections.Generic.List[string]
    foreach ($name in $Names) {
        $wide = (($name.ToCharArray() | ForEach-Object { [string]$_ }) -join [string][char]0)
        if ($text.IndexOf($name, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $text.IndexOf($wide, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found.Add($name) }
    }
    return ,$found
}

# The swapper in the release folder has no test entry: neither the option nor the variable, in either encoding. A scan that finds nothing proves nothing, so it is proved first on samples that
# are made here: each name as ASCII and as UTF-16 text between other bytes must be found, and the same bytes without a name must find nothing.
function Test-NoTestEntry([string]$Path) {
    $pad = [byte[]](1, 2, 3, 0, 4, 5)
    $clean = Find-NamesInBytes $pad $TestEntryNames
    if ($clean.Count -ne 0) { throw ('the test-entry scan reports ' + (@($clean) -join ', ') + ' in bytes that have no name; it cannot vouch for the swapper') }
    foreach ($name in $TestEntryNames) {
        foreach ($form in @('ASCII', 'UTF-16')) {
            if ($form -eq 'ASCII') { $sample = [byte[]]($pad + [Text.Encoding]::ASCII.GetBytes($name) + $pad) } else { $sample = [byte[]]($pad + [Text.Encoding]::Unicode.GetBytes($name) + $pad) }
            $seen = Find-NamesInBytes $sample $TestEntryNames
            if ($seen -notcontains $name) { throw ("the test-entry scan cannot see '" + $name + "' as " + $form + ' text in a sample that has it; it cannot vouch for the swapper') }
        }
    }
    Write-Host ('Swap test entry scan control: ' + $TestEntryNames.Count + ' names, each found as ASCII and as UTF-16 in a made sample, none in a clean one')
    $found = Find-NamesInBytes ([IO.File]::ReadAllBytes($Path)) $TestEntryNames
    if ($found.Count -gt 0) { throw ('PCMieru.Swap.exe has the test entry in it: ' + (@($found) -join ', ') + ' (the shipped swapper must not have it; it belongs to the test-only build)') }
    Write-Host ('Swap test entry : none of ' + $TestEntryNames.Count + ' names in the exe (ASCII or UTF-16)')
}

# The strong evidence that no network code is in the swapper: the ILC map (IlcGenerateMapFile in PcMieru.Swap.csproj) lists every method the compiler kept, by its full name. The bytes of the exe only
# hold the names of the types that reflection can see, so a method that is compiled in can have no name there; the map has them all. The map is trusted only when it names the swap's own code (a control),
# and the names are then searched for the fragments of $NetworkMapFragments. Update.Feed has three harmless users in the swapper (AppVersion, Sha256List, and UpdateModes by the exact names in
# $NetworkMapAllowed) and nothing else from the update client.
#
# Which map: the one of THIS publish, by its exact path (the target framework of PcMieru.Swap.csproj and the runtime of this script), never "the newest map under obj" (a Debug build, another runtime or an
# earlier publish could have left another). The compiler writes the map and then the linker writes the exe (a fraction of a second later), so the map belongs to the exe in the release folder when the exe
# is byte for byte the linker's output next to the map ($linked), is not older than the map and is not more than ten minutes younger. (The map cannot be newer than the exe: it is written first.)
function Test-SwapMap([string]$ExePath) {
    $mapPath = Join-Path $root ('src\PcMieru.Swap\obj\Release\net10.0-windows\' + $Runtime + '\native\PCMieru.Swap.map.xml')
    $linked = Join-Path $root ('src\PcMieru.Swap\bin\Release\net10.0-windows\' + $Runtime + '\native\PCMieru.Swap.exe')
    foreach ($needed in @($mapPath, $linked)) {
        if (-not (Test-Path -LiteralPath $needed -PathType Leaf)) { throw ('the file of the swapper build was not found: ' + $needed + '; the network check of the swapper cannot run') }
    }
    $map = Get-Item -LiteralPath $mapPath -Force
    $linkedItem = Get-Item -LiteralPath $linked -Force
    if ((Get-Sha256 $linked) -ne (Get-Sha256 $ExePath)) { throw 'the exe in the release folder is not the exe the linker made next to the ILC map; the map cannot vouch for it' }
    if ($map.LastWriteTimeUtc -gt $linkedItem.LastWriteTimeUtc) { throw 'the ILC map is newer than the exe that was linked: it is not the map of this build' }
    $age = $linkedItem.LastWriteTimeUtc - $map.LastWriteTimeUtc
    if ($age.TotalMinutes -gt 10) { throw ('the ILC map is ' + [int]$age.TotalMinutes + ' minutes older than the exe that was linked: it is a leftover, not the map of this build') }
    Write-Host ('Swap map       : ' + $mapPath.Substring($root.Length + 1) + ' (' + [int]$age.TotalMilliseconds + ' ms before the exe was linked, the exe is the linker output)')
    $text = [IO.File]::ReadAllText($map.FullName)
    $names = @([regex]::Matches($text, '<MethodCode Name="([^"]*)"') | ForEach-Object { $_.Groups[1].Value })
    if ($names.Count -lt 1000) { throw ('the ILC map lists only ' + $names.Count + ' methods; it cannot vouch for the swapper') }
    $control = @($names | Where-Object { $_.StartsWith('PcMieru_Update_PcMieru_Update_Transaction_', [StringComparison]::Ordinal) })
    if ($control.Count -lt 50) { throw ('the ILC map names only ' + $control.Count + ' methods of the swap code (PcMieru.Update.Transaction); it cannot vouch for the swapper') }
    $hits = New-Object System.Collections.Generic.List[string]
    foreach ($name in $names) {
        if ($NetworkMapAllowed -ccontains $name) { continue }
        foreach ($fragment in $NetworkMapFragments) {
            if ($name.IndexOf($fragment, [StringComparison]::Ordinal) -ge 0) { $hits.Add($name); break }
        }
    }
    if ($hits.Count -gt 0) { throw ('PCMieru.Swap.exe has network code compiled in (ILC map): ' + ((@($hits) | Select-Object -First 5) -join ', ')) }
    Write-Host ('Swap network code: none of ' + $NetworkMapFragments.Count + ' name fragments in ' + $names.Count + ' compiled methods (' + $control.Count + ' of them the swap code)')
    $entryHits = New-Object System.Collections.Generic.List[string]
    foreach ($name in $names) {
        foreach ($fragment in $TestEntryMapFragments) {
            if ($name.IndexOf($fragment, [StringComparison]::Ordinal) -ge 0) { $entryHits.Add($name); break }
        }
    }
    if ($entryHits.Count -gt 0) { throw ('PCMieru.Swap.exe has the test entry compiled in (ILC map): ' + ((@($entryHits) | Select-Object -First 5) -join ', ')) }
    Write-Host ('Swap test entry : none of ' + $TestEntryMapFragments.Count + ' name fragments in the ' + $names.Count + ' compiled methods')
}

# What only the swapper is held to (the import list is Test-AotExe's, with $AllowedSwapImports): no network names in its bytes and in its ILC map, no test entry (Test-NoTestEntry, and the map), and the manifest of an asInvoker program.
# The scan is proved first: PcMieru.Update.dll (in $folder from the Gui publish) holds the update client, so it must show System.Net.Http and UpdateHttp. A scan that finds
# nothing there cannot be trusted to find nothing in the swapper.
function Test-SwapExe([string]$Path) {
    $control = Find-NetworkMarkers (Join-Path $folder 'PcMieru.Update.dll')
    foreach ($needed in @('System.Net.Http', 'UpdateHttp')) {
        if ($control -notcontains $needed) { throw "the network name scan cannot see '$needed' in PcMieru.Update.dll, where it is; it cannot vouch for the swapper" }
    }
    Write-Host ('Swap scan control: PcMieru.Update.dll shows ' + ((@($control) | Sort-Object) -join ', '))
    $found = Find-NetworkMarkers $Path
    if ($found.Count -gt 0) { throw ('PCMieru.Swap.exe has network names in it: ' + (@($found) -join ', ') + ' (it must not be able to reach network code)') }
    Write-Host ('Swap network names: none of ' + $NetworkMarkers.Count + ' in the exe')
    Test-NoTestEntry $Path
    Test-SwapMap $Path
    $text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($Path))
    if ($text.IndexOf('asInvoker', [StringComparison]::Ordinal) -lt 0) { throw 'PCMieru.Swap.exe has no asInvoker manifest' }
    if ($text.IndexOf('requireAdministrator', [StringComparison]::OrdinalIgnoreCase) -ge 0) { throw 'PCMieru.Swap.exe asks for administrator rights; it must run as the invoker' }
    Write-Host 'Swap manifest   : asInvoker'
}

# Publishes one NativeAOT exe into $work, holds it to its size limit and the exe checks, and copies it into the release folder.
# $AllowedImports is the list of static imports it may have; $AlsoCheck (a script block taking the exe path) is run on it after the generic checks.
function Publish-AotExe([string]$Label, [string]$Project, [string]$ExeName, [int]$MaxKB, [string[]]$AllowedImports = $AllowedHelperImports, [scriptblock]$AlsoCheck = $null) {
    Write-Step ("Publish $Label (NativeAOT)")
    Add-VswhereToPath
    $out = Join-Path $work $Label
    Invoke-Dotnet (@('publish', (Join-Path $root $Project)) + $common + @('-o', $out))
    $exe = Join-Path $out $ExeName
    if (-not (Test-Path -LiteralPath $exe)) { throw "$ExeName was not produced" }
    $kb = [int]((Get-Item -LiteralPath $exe).Length / 1KB)
    Write-Host ("{0} size    : {1} KB" -f $Label, $kb)
    if ($kb -gt $MaxKB) { throw "$Label is $kb KB, over the $MaxKB KB limit: something large got linked in" }
    Test-AotExe $exe $Label $AllowedImports
    if ($null -ne $AlsoCheck) { & $AlsoCheck $exe }
    Copy-Item -LiteralPath $exe -Destination (Join-Path $folder $ExeName)
}

function Get-Sha256([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

# ---- the bundle (pcm-bundle/1): manifests, zip, validator -------------------------------------------------------------------

# UTF-8 without a byte order mark, whatever the PowerShell (5.1's Set-Content and Out-File would write ANSI or a BOM).
function Write-Utf8File([string]$Path, [string]$Text) {
    [IO.File]::WriteAllBytes($Path, (New-Object System.Text.UTF8Encoding($false)).GetBytes($Text))
}

# The files below $Folder: relative path with '/', length and SHA-256 (lower-case hex). A list, in no particular order.
function Get-FolderEntries([string]$Folder) {
    $base = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\')
    $list = New-Object System.Collections.Generic.List[object]
    foreach ($file in Get-ChildItem -LiteralPath $base -Recurse -File -Force) {
        $relative = $file.FullName.Substring($base.Length + 1).Replace('\', '/')
        $list.Add([pscustomobject]@{ Path = $relative; Bytes = [long]$file.Length; Sha256 = (Get-Sha256 $file.FullName); Full = $file.FullName })
    }
    return ,$list
}

# A hidden or system file in the release folder stops the script before the folder is hashed and zipped: nothing that ships is hidden, such a file is easy
# to miss in Explorer, and Get-ChildItem does not list it at all without -Force. Directories are looked at too.
function Assert-NoHiddenOrSystem([string]$Folder) {
    $mask = [int]([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System)
    $found = New-Object System.Collections.Generic.List[string]
    foreach ($item in Get-ChildItem -LiteralPath $Folder -Recurse -Force) {
        if (([int]$item.Attributes -band $mask) -ne 0) { $found.Add($item.FullName) }
    }
    if ($found.Count -gt 0) { throw ("the release folder has hidden or system files, which a bundle does not carry:`n  " + ($found -join "`n  ")) }
}

# One JSON string. The names of a bundle are plain ASCII (the validator refuses the rest), but this is correct for any text.
function ConvertTo-JsonText([string]$Text) {
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append([char]34)
    foreach ($c in $Text.ToCharArray()) {
        $code = [int]$c
        if ($code -eq 34) { [void]$sb.Append('\"') }
        elseif ($code -eq 92) { [void]$sb.Append('\\') }
        elseif ($code -lt 32) { [void]$sb.Append('\u' + $code.ToString('x4')) }
        else { [void]$sb.Append($c) }
    }
    [void]$sb.Append([char]34)
    return $sb.ToString()
}

# The entries sorted by ordinal comparison of the path (the order of the C# writer, PcMieru.Update BundleManifest.ToUtf8Bytes).
function Get-SortedEntries($Entries) {
    $byPath = New-Object 'System.Collections.Generic.Dictionary[string,object]' ([StringComparer]::Ordinal)
    foreach ($e in $Entries) { $byPath.Add($e.Path, $e) }
    [string[]]$paths = @($byPath.Keys)
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    $sorted = New-Object System.Collections.Generic.List[object]
    foreach ($p in $paths) { $sorted.Add($byPath[$p]) }
    return ,$sorted
}

# The text of a pcm-bundle/1 manifest, byte for byte what BundleManifest.ToUtf8Bytes makes (tests/PcMieru.Update.Tests compares them):
# fixed key order, LF line ends, one line per file, files in ordinal order of the path, a final LF.
function New-BundleManifestText([string]$ManifestVersion, [string]$ManifestBuildId, $Entries) {
    $nl = [string][char]10
    $invariant = [Globalization.CultureInfo]::InvariantCulture
    $sorted = Get-SortedEntries $Entries
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('{' + $nl)
    [void]$sb.Append('  "format": "pcm-bundle/1",' + $nl)
    [void]$sb.Append('  "version": ' + (ConvertTo-JsonText $ManifestVersion) + ',' + $nl)
    [void]$sb.Append('  "rid": "win-x64",' + $nl)
    [void]$sb.Append('  "buildId": ' + (ConvertTo-JsonText $ManifestBuildId) + ',' + $nl)
    [void]$sb.Append('  "gateProtocol": 1,' + $nl)
    if ($sorted.Count -eq 0) {
        [void]$sb.Append('  "files": []' + $nl)
    } else {
        [void]$sb.Append('  "files": [' + $nl)
        for ($i = 0; $i -lt $sorted.Count; $i++) {
            $e = $sorted[$i]
            $comma = ''
            if ($i + 1 -lt $sorted.Count) { $comma = ',' }
            [void]$sb.Append('    { "path": ' + (ConvertTo-JsonText $e.Path) + ', "bytes": ' + $e.Bytes.ToString($invariant) + ', "sha256": ' + (ConvertTo-JsonText $e.Sha256) + ' }' + $comma + $nl)
        }
        [void]$sb.Append('  ]' + $nl)
    }
    [void]$sb.Append('}' + $nl)
    return $sb.ToString()
}

# Zips the files one entry at a time: ZipArchive.CreateEntry keeps the name as given, so the names are "PCMieru-X.Y.Z-win-x64/dir/name"
# with '/'. ZipFile.CreateFromDirectory is NOT used: under Windows PowerShell 5.1 (.NET Framework) it names the entries with backslashes,
# which is how the v0.2.0 zip came out and why the client refuses a name with a backslash. Entries go in ordinal order; no directory
# entries. Each file is hashed while it is written and must be what was listed: a file that changed after the manifest was made stops the build.
# Returns nothing; throws (and removes the half-written zip) on any difference.
function New-BundleZip([string]$ZipPath, [string]$RootName, $Entries) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $sorted = Get-SortedEntries $Entries
    $fileStream = $null
    $archive = $null
    $failed = $true
    try {
        $fileStream = New-Object System.IO.FileStream($ZipPath, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
        $archive = New-Object System.IO.Compression.ZipArchive($fileStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        $buffer = New-Object byte[] 81920
        foreach ($e in $sorted) {
            $entry = $archive.CreateEntry($RootName + '/' + $e.Path, [System.IO.Compression.CompressionLevel]::Optimal)
            $sha = [System.Security.Cryptography.SHA256]::Create()
            $in = [System.IO.File]::OpenRead($e.Full)
            $out = $entry.Open()
            try {
                $total = [long]0
                while (($n = $in.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    [void]$sha.TransformBlock($buffer, 0, $n, $null, 0)
                    $out.Write($buffer, 0, $n)
                    $total += $n
                }
                [void]$sha.TransformFinalBlock($buffer, 0, 0)
                $hex = ([BitConverter]::ToString($sha.Hash)).Replace('-', '').ToLowerInvariant()
            } finally {
                $out.Dispose()
                $in.Dispose()
                $sha.Dispose()
            }
            if ($total -ne $e.Bytes -or $hex -ne $e.Sha256) { throw "$($e.Path) changed after it was listed in the manifest ($total bytes read, $($e.Bytes) listed)" }
        }
        $archive.Dispose()
        $archive = $null
        $fileStream.Dispose()
        $fileStream = $null
        $failed = $false
    } finally {
        if ($null -ne $archive) { $archive.Dispose() }
        if ($null -ne $fileStream) { $fileStream.Dispose() }
        if ($failed -and (Test-Path -LiteralPath $ZipPath)) { Remove-Item -LiteralPath $ZipPath -Force }
    }
}

# Runs tools/BundleCheck (built into $bundleCheck by the -Verify step) and stops the script when it refuses. Its own line
# ("OK: N files, M bytes" or "FAIL <Fault>: <detail>") is printed by the tool.
# -Limited (the delta section only) runs it under Invoke-BundleCheckProcess: it ends in a throw after 10 minutes instead of hanging.
function Invoke-BundleCheck([string[]]$CheckArgs, [switch]$Limited) {
    $withFloor = @($CheckArgs) + @('--floor', $floorName)
    Write-Host ('BundleCheck ' + ($withFloor -join ' '))
    if ($Limited) {
        $code = Invoke-BundleCheckProcess $withFloor
    } else {
        & $bundleCheck @withFloor
        $code = $LASTEXITCODE
    }
    if ($code -ne 0) { throw "BundleCheck refused the bundle (exit code $code): $($CheckArgs[0])" }
}

# One argument as it must stand on a command line (the rules of CommandLineToArgvW): Windows PowerShell 5.1 runs on .NET Framework, whose ProcessStartInfo has no ArgumentList.
function ConvertTo-ArgumentText([string]$Text) {
    if ($Text.Length -gt 0 -and $Text -notmatch '[\s"]') { return $Text }
    $escaped = $Text -replace '(\\*)"', '$1$1\"'
    $escaped = $escaped -replace '(\\+)$', '$1$1'
    return '"' + $escaped + '"'
}

# Runs BundleCheck with a limit and returns its exit code; its output goes to the console as it does when it is called with & (nothing is redirected). A BundleCheck that is
# still running after the limit is killed and the call throws: a hang in the delta must end here, where report and attach tolerate it, and not at the limit of the job (111
# minutes in release.yml), which no continue-on-error can absorb.
function Invoke-BundleCheckProcess([string[]]$CheckArgs, [int]$TimeoutSeconds = 600) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $bundleCheck
    $info.Arguments = (@($CheckArgs | ForEach-Object { ConvertTo-ArgumentText $_ }) -join ' ')
    $info.UseShellExecute = $false
    $process = [System.Diagnostics.Process]::Start($info)
    try {
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            # pwsh (.NET 5+) does nothing for a Kill of a process that has just ended, so the check comes first: an exit at the very moment of the limit is a result like any other.
            if ($process.HasExited) { return $process.ExitCode }
            $killed = $false
            try { $process.Kill(); $killed = $true } catch { if (-not $process.HasExited) { Write-Warning "BundleCheck could not be stopped: $($_.Exception.Message)" } }
            # Kill only asks for the end: until the process is really gone it still holds its handles (the app.zip of delta\, which the cleanup after the throw must be able to remove).
            $ended = $process.WaitForExit(30000)
            # It ended by itself at the very moment of the limit (the Kill had nothing to stop): that is a result like any other.
            if ($ended -and -not $killed) { return $process.ExitCode }
            if ($ended) { throw "BundleCheck did not end within $TimeoutSeconds seconds and was stopped: $($CheckArgs[0])" }
            throw "BundleCheck did not end within $TimeoutSeconds seconds and could not be stopped: $($CheckArgs[0])"
        }
        return $process.ExitCode
    } finally {
        $process.Dispose()
    }
}

# The delta's own subcommands (delta, compose, base) take no floor: BundleCheck has none for them, and Invoke-BundleCheck above is the only place that names one.
# Always under the limit of Invoke-BundleCheckProcess (a hang must not run into the limit of the job).
function Invoke-BundleCheckTool([string[]]$CheckArgs) {
    Write-Host ('BundleCheck ' + ($CheckArgs -join ' '))
    $code = Invoke-BundleCheckProcess $CheckArgs
    if ($code -ne 0) { throw "BundleCheck refused the delta (exit code $code): $($CheckArgs[0])" }
}

# ---- the delta (pcm-delta/1, WP5 design 2.2): an extra asset that carries only the files that changed ---------------------------

# A previous release's outer manifest as the delta needs it: its version, its build id and a path -> sha256 map (ordinal: a name that differs in case is another file).
function Read-DeltaBase([string]$ManifestPath) {
    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) { throw "the delta base manifest '$ManifestPath' does not exist" }
    $text = [IO.File]::ReadAllText($ManifestPath, (New-Object System.Text.UTF8Encoding($false)))
    $doc = ConvertFrom-Json -InputObject $text
    $map = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::Ordinal)
    foreach ($f in @($doc.files)) { $map[[string]$f.path] = [string]$f.sha256 }
    if ($map.Count -eq 0) { throw "the delta base manifest '$ManifestPath' lists no files" }
    return [pscustomobject]@{ Version = [string]$doc.version; BuildId = [string]$doc.buildId; Files = $map }
}

# The entries of the new release that are NOT, with the same ordinal path and hash, in EVERY base (the union of the changes against any base), and the inner manifest
# whatever it says (its build id is new at every publish).
function Get-DeltaEntries($Entries, $DeltaBases, [string]$InnerName) {
    $set = New-Object System.Collections.Generic.List[object]
    foreach ($e in $Entries) {
        $inEvery = $true
        foreach ($b in @($DeltaBases)) {
            if (-not $b.Files.ContainsKey($e.Path) -or $b.Files[$e.Path] -cne $e.Sha256) { $inEvery = $false; break }
        }
        if (-not $inEvery -or $e.Path -ceq $InnerName) { $set.Add($e) }
    }
    return ,$set
}

# The text of a pcm-delta/1 descriptor, byte for byte what DeltaDescriptor.ToUtf8Bytes makes (a test compares them): fixed key order, LF line ends, one line per base and
# per file, the bases as given, the files in ordinal order, a final LF.
function New-DeltaDescriptorText([string]$DescVersion, [string]$DescBuildId, [string]$ManifestSha, $DescBases, [string[]]$FileNames) {
    $nl = [string][char]10
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('{' + $nl)
    [void]$sb.Append('  "format": "pcm-delta/1",' + $nl)
    [void]$sb.Append('  "version": ' + (ConvertTo-JsonText $DescVersion) + ',' + $nl)
    [void]$sb.Append('  "buildId": ' + (ConvertTo-JsonText $DescBuildId) + ',' + $nl)
    [void]$sb.Append('  "manifestSha256": ' + (ConvertTo-JsonText $ManifestSha) + ',' + $nl)
    $baseList = @($DescBases)
    if ($baseList.Count -eq 0) {
        [void]$sb.Append('  "bases": [],' + $nl)
    } else {
        [void]$sb.Append('  "bases": [' + $nl)
        for ($i = 0; $i -lt $baseList.Count; $i++) {
            $comma = ''
            if ($i + 1 -lt $baseList.Count) { $comma = ',' }
            [void]$sb.Append('    { "version": ' + (ConvertTo-JsonText $baseList[$i].Version) + ', "buildId": ' + (ConvertTo-JsonText $baseList[$i].BuildId) + ' }' + $comma + $nl)
        }
        [void]$sb.Append('  ],' + $nl)
    }
    [string[]]$names = @($FileNames)
    [Array]::Sort($names, [StringComparer]::Ordinal)
    if ($names.Count -eq 0) {
        [void]$sb.Append('  "files": []' + $nl)
    } else {
        [void]$sb.Append('  "files": [' + $nl)
        for ($i = 0; $i -lt $names.Count; $i++) {
            $comma = ''
            if ($i + 1 -lt $names.Count) { $comma = ',' }
            [void]$sb.Append('    ' + (ConvertTo-JsonText $names[$i]) + $comma + $nl)
        }
        [void]$sb.Append('  ]' + $nl)
    }
    [void]$sb.Append('}' + $nl)
    return $sb.ToString()
}

# SHA256.txt: one line per pair, "<hash>  <name>", LF (the same bytes under 5.1 and pwsh, and sha256sum -c reads it as it is).
function New-HashListText($Pairs) {
    $nl = [string][char]10
    $sb = New-Object System.Text.StringBuilder
    foreach ($p in @($Pairs)) { [void]$sb.Append(('{0}  {1}' -f $p.Hash, $p.Name) + $nl) }
    return $sb.ToString()
}

# Builds the delta assets into $DeltaDir (app.zip, app.json and the four-line SHA256.txt) against the bases, newest first, and judges the size:
#   - the union of the changes against all the bases is tried first; if its app.zip is larger than 50 % of the full zip, the delta is made again against the FIRST base
#     (N-1) only and the descriptor then lists that one base (WP5 design 2.2, C3: a runtime that moved once would otherwise cost two releases in a row);
#   - if that is still above 50 %, or the set is every file, or there is no base, there is no delta: $DeltaDir is removed and the answer says why. That is never an error.
# Returns Built, the bases used, the file names, the app.zip size, whether the fallback was used, a one-line text for the log and delta-status.txt, and the three paths.
function New-DeltaAssets($Entries, $DeltaBases, [string]$DeltaDir, [string]$RootName, [string]$InnerName, [string]$DescVersion, [string]$DescBuildId, [string]$ManifestHash, [string]$ZipHash, [string]$ZipLeaf, [string]$ManifestLeaf, [long]$FullZipBytes) {
    $all = @($DeltaBases)
    $appZip = Join-Path $DeltaDir ($RootName + '.app.zip')
    $appJson = Join-Path $DeltaDir ($RootName + '.app.json')
    $hashFile = Join-Path $DeltaDir 'SHA256.txt'
    $result = [pscustomobject]@{ Built = $false; Bases = @(); Names = @(); Bytes = [long]0; Fallback = $false; Line = ''; AppZip = $appZip; AppJson = $appJson; HashList = $hashFile }
    if (Test-Path -LiteralPath $DeltaDir) { Remove-Item -LiteralPath $DeltaDir -Recurse -Force }
    if ($all.Count -eq 0) {
        $result.Line = 'delta: none (no base release)'
        return $result
    }

    $attempts = New-Object System.Collections.Generic.List[object]
    $attempts.Add([pscustomobject]@{ Bases = $all })
    if ($all.Count -gt 1) { $attempts.Add([pscustomobject]@{ Bases = @($all[0]) }) }

    $unionBytes = [long]0
    $unionTried = $false
    $why = 'every file differs from the base'
    # Not @($Entries).Count: Windows PowerShell 5.1 (build 26100) throws 'Argument types do not match' for @() of a List[object] (Get-FolderEntries returns one).
    $fullCount = 0
    foreach ($each in $Entries) { $fullCount++ }
    for ($a = 0; $a -lt $attempts.Count; $a++) {
        $use = @($attempts[$a].Bases)
        $set = Get-DeltaEntries $Entries $use $InnerName
        if ($set.Count -ge $fullCount) { continue }
        New-Item -ItemType Directory -Force -Path $DeltaDir | Out-Null
        New-BundleZip $appZip $RootName $set
        $len = [long](Get-Item -LiteralPath $appZip).Length
        if ($a -eq 0) { $unionBytes = $len; $unionTried = $true }
        if ($len * 100 -gt $FullZipBytes * 50) {
            $why = ('{0} > 50 % of full' -f $len)
            Remove-Item -LiteralPath $appZip -Force
            continue
        }

        [string[]]$names = @($set | ForEach-Object { $_.Path })
        Write-Utf8File $appJson (New-DeltaDescriptorText $DescVersion $DescBuildId $ManifestHash $use $names)
        $pairs = @(
            [pscustomobject]@{ Hash = $ZipHash; Name = $ZipLeaf },
            [pscustomobject]@{ Hash = $ManifestHash; Name = $ManifestLeaf },
            [pscustomobject]@{ Hash = (Get-Sha256 $appZip); Name = (Split-Path -Leaf $appZip) },
            [pscustomobject]@{ Hash = (Get-Sha256 $appJson); Name = (Split-Path -Leaf $appJson) }
        )
        Write-Utf8File $hashFile (New-HashListText $pairs)
        $result.Built = $true
        $result.Bases = $use
        $result.Names = $names
        $result.Bytes = $len
        $result.Fallback = ($a -eq 1)
        if ($result.Fallback -and $unionTried) {
            $result.Line = ('delta: bases N-1 only (union {0} > 50 % of full)' -f $unionBytes)
        } elseif ($result.Fallback) {
            # The union was every file (a base that shares nothing with the release): it was not tried as a delta at all, so it has no size to name.
            $result.Line = 'delta: bases N-1 only (the union with the older bases is every file)'
        } else {
            $result.Line = ('delta: yes ({0} files, {1} bytes, {2} base(s))' -f $names.Count, $len, $use.Count)
        }
        return $result
    }

    if (Test-Path -LiteralPath $DeltaDir) { Remove-Item -LiteralPath $DeltaDir -Recurse -Force }
    $result.Line = ('delta: none ({0})' -f $why)
    return $result
}

# The whole delta section of the script (called once, after the zip and the two-line SHA256.txt have been made and validated). It reads the script's own variables.
function Invoke-DeltaSection {
    Write-Step "Delta ($DeltaMode)"
    $baseInfos = New-Object System.Collections.Generic.List[object]
    foreach ($path in @($DeltaBase)) { $baseInfos.Add((Read-DeltaBase $path)) }
    $built = New-DeltaAssets $zipEntries $baseInfos.ToArray() $deltaDir $name $InnerManifestName $Version $buildId $manifestHash $zipHash (Split-Path -Leaf $zip) (Split-Path -Leaf $outerManifest) ([long](Get-Item -LiteralPath $zip).Length)
    Write-Host $built.Line
    if ($built.Built) {
        # The delta is judged by the code the client will use (the descriptor parser, the subset validator), and its hash list by the relaxed --sha256 rule.
        Write-Step 'Validate the delta'
        Invoke-BundleCheckTool @('delta', $built.AppZip, $built.AppJson, $outerManifest, $Version)
        Invoke-BundleCheck @('zip', $zip, $outerManifest, $Version, '--sha256', $built.HashList, '--delta-zip', $built.AppZip, '--delta-json', $built.AppJson) -Limited
        $versions = @($built.Bases | ForEach-Object { $_.Version }) -join ','
        $lines = @('delta=yes', "mode=$DeltaMode", "bases=$versions", ('files=' + @($built.Names).Count), ('bytes=' + $built.Bytes), ('fallback=' + $(if ($built.Fallback) { 'yes' } else { 'no' })), ('note=' + $built.Line))
    } else {
        $lines = @('delta=no', "mode=$DeltaMode", ('reason=' + $built.Line))
    }
    Write-Utf8File $deltaStatus ((($lines -join ([string][char]10))) + [string][char]10)
}

function Merge-Folders([string[]]$Sources, [string]$Destination, [string[]]$FirstWins, [string[]]$LastWins = @()) {
    $seen = @{}
    $conflicts = New-Object System.Collections.Generic.List[string]
    $first = @($FirstWins | ForEach-Object { $_.ToLowerInvariant() })
    $last = @($LastWins | ForEach-Object { $_.ToLowerInvariant() })
    foreach ($source in $Sources) {
        $base = (Resolve-Path -LiteralPath $source).Path.TrimEnd('\')
        foreach ($file in Get-ChildItem -LiteralPath $base -Recurse -File -Force) {
            $relative = $file.FullName.Substring($base.Length + 1)
            if ($relative -like '*.pdb') { continue }
            $hash = Get-Sha256 $file.FullName
            $key = $relative.ToLowerInvariant()
            if ($seen.ContainsKey($key)) {
                if ($seen[$key].Hash -ne $hash) {
                    if ($first -contains $key) {
                        Write-Host ("kept {0} from {1} (differs from the {2} copy, allowed)" -f $relative, $seen[$key].From, (Split-Path -Leaf $base))
                    } elseif ($last -contains $key) {
                        Write-Host ("took {0} from {1} over the {2} copy (allowed)" -f $relative, (Split-Path -Leaf $base), $seen[$key].From)
                        $seen[$key] = @{ Hash = $hash; From = (Split-Path -Leaf $base) }
                        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $Destination $relative) -Force
                    } else {
                        $conflicts.Add("$relative differs: $($seen[$key].From) vs $(Split-Path -Leaf $base)")
                    }
                }
                continue
            }
            $seen[$key] = @{ Hash = $hash; From = (Split-Path -Leaf $base) }
            $target = Join-Path $Destination $relative
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target
        }
    }
    if ($conflicts.Count -gt 0) {
        throw ("Same-named files with different content; refusing to merge:`n  " + ($conflicts -join "`n  "))
    }
    return $seen.Count
}

function Invoke-VerifyRun([string]$Folder) {
    $pcmi = Join-Path $Folder 'pcmi.exe'
    $gui = Join-Path $Folder 'PCMieru.exe'

    $text = & $pcmi version
    if ($LASTEXITCODE -ne 0 -or -not $text) { throw 'pcmi version failed' }
    Write-Host ('pcmi version   : ' + (@($text) -join ' '))

    foreach ($sub in @('ps', 'hw')) {
        $json = (& $pcmi $sub --json) -join "`n"
        if ($LASTEXITCODE -ne 0) { throw "pcmi $sub --json exited with $LASTEXITCODE" }
        $parsed = $json | ConvertFrom-Json
        if ($null -eq $parsed) { throw "pcmi $sub --json printed nothing parseable" }
        Write-Host ("pcmi $sub --json : {0} bytes, valid JSON" -f $json.Length)
    }

    $requests = @(
        '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"publish-verify","version":"0"}}}',
        '{"jsonrpc":"2.0","method":"notifications/initialized"}',
        '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
    )
    $lines = @($requests | & $pcmi mcp)
    if ($LASTEXITCODE -ne 0) { throw "pcmi mcp exited with $LASTEXITCODE" }
    $responses = @($lines | Where-Object { $_ -and $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json })
    if ($responses.Count -ne 2) { throw "pcmi mcp answered $($responses.Count) messages, expected 2" }
    $tools = @($responses[1].result.tools)
    if ($tools.Count -lt 1) { throw 'pcmi mcp listed no tools' }
    Write-Host ('pcmi mcp       : initialize ok, {0} tools' -f $tools.Count)

    # The network meter is elevated and long-lived, so it is not run for real here. Started with no arguments it must come up
    # (the NativeAOT image loads, System32-only search takes effect) and refuse with exit code 2 (invalid arguments) before it
    # touches ETW or a pipe.
    $meter = Join-Path $Folder 'PCMieru.NetMeter.exe'
    $meterRun = Start-Process -FilePath $meter -PassThru -Wait
    if ($meterRun.ExitCode -ne 2) { throw "PCMieru.NetMeter.exe with no arguments exited with $($meterRun.ExitCode), expected 2 (invalid arguments)" }
    Write-Host 'NetMeter       : starts, refuses no arguments (exit 2)'

    # The swapper: --help prints its usage and exit codes (exit 0), a command line it does not understand is refused before anything is looked at (exit 2). Neither touches the folder;
    # a run with no argument would place recover.exe in it, so that one is not made here (the unit tests and the trial do it on a copy).
    $swap = Join-Path $Folder 'PCMieru.Swap.exe'
    $swapHelp = (& $swap --help) -join "$([char]10)"
    if ($LASTEXITCODE -ne 0 -or $swapHelp -notmatch 'exit codes') { throw "PCMieru.Swap.exe --help exited with $LASTEXITCODE or printed no usage" }
    $swapBad = Start-Process -FilePath $swap -ArgumentList @('--no-such-option') -PassThru -Wait
    if ($swapBad.ExitCode -ne 2) { throw "PCMieru.Swap.exe with an unknown option exited with $($swapBad.ExitCode), expected 2 (bad command line)" }
    Write-Host 'Swap           : starts, --help exit 0, an unknown option exit 2'

    $smoke = Join-Path $Folder 'smoke-verify.json'
    # -SmokeFakes walks every page on sample data: a headless CI runner has no interactive desktop (no windowed app,
    # no program icons, no real GPU), so the real-data smoke's desktop checks only hold on a real workstation. The
    # published exe still has to start, initialize WinForms and render every page/language/theme, which this proves.
    if ($SmokeFakesShots) {
        $shots = Join-Path $Output "$name-smoke-fakes-$buildId"
        $smoke = Join-Path $shots 'smoke-verify.json'
        New-Item -ItemType Directory -Force -Path $shots | Out-Null
    }
    $smokeArgs = @('--smoke', ('"' + $smoke + '"'))
    if ($SmokeFakes) { $smokeArgs += '--fakes' }
    if ($SmokeFakesShots) { $smokeArgs += @('--shots', ('"' + $shots + '"')) }
    $process = Start-Process -FilePath $gui -ArgumentList $smokeArgs -PassThru -Wait
    # On a CI runner the report file is gone with the runner, so the failing checks are printed before throwing.
    $report = $null
    if (Test-Path -LiteralPath $smoke) {
        $report = Get-Content -LiteralPath $smoke -Raw | ConvertFrom-Json
        foreach ($check in @($report.checks)) {
            if (-not $check.ok) { Write-Host ('smoke FAILED   : {0} - {1}' -f $check.name, $check.detail) }
        }
    }
    if ($process.ExitCode -ne 0) { throw "PCMieru.exe --smoke exited with $($process.ExitCode); see $smoke" }
    if ($null -eq $report) { throw "PCMieru.exe --smoke wrote no report at $smoke" }
    if (-not $report.ok) { throw "PCMieru.exe --smoke reported failures; see $smoke" }
    Write-Host ('PCMieru smoke  : ok, {0} checks, {1} dpi' -f @($report.checks).Count, $report.dpi)
    if (-not $SmokeFakesShots) { Remove-Item -LiteralPath $smoke -Force }

    # Parts Life: --smoke passes the start gate of this folder, takes the per-user resident mutex, shows the empty window for a moment, closes it, writes "party smoke ok" on stdout and ends with 0.
    # It is a GUI-subsystem exe, so its output is read from files. A Parts Life that is running on this PC right now holds the mutex and makes this run end with 2: close it and run again.
    $partyOut = Join-Path $work 'party-smoke.out'
    $partyErr = Join-Path $work 'party-smoke.err'
    $partyRun = Start-Process -FilePath (Join-Path $Folder 'PCMieru.Party.exe') -ArgumentList @('--smoke') -PassThru -Wait -RedirectStandardOutput $partyOut -RedirectStandardError $partyErr
    # Get-Content -Raw of an empty file gives nothing, and in PowerShell 5.1 [string] of that nothing is still $null, so -join makes the string.
    $partyText = (@(Get-Content -LiteralPath $partyOut -Raw) -join '').Trim()
    $partyError = (@(Get-Content -LiteralPath $partyErr -Raw) -join '').Trim()
    if ($partyRun.ExitCode -ne 0) { throw "PCMieru.Party.exe --smoke exited with $($partyRun.ExitCode): $partyError" }
    if ($partyText -ne 'party smoke ok') { throw "PCMieru.Party.exe --smoke printed '$partyText' instead of 'party smoke ok'" }
    Write-Host 'Party smoke    : ok (gate, resident mutex, window shown and closed)'
}

# ---------------------------------------------------------------------------------------------------------------------

$name = "PCMieru-$Version-$Runtime"
$work = Join-Path $Output 'work'
$folder = Join-Path $Output $name
$zip = Join-Path $Output ($name + '.zip')
$outerManifest = Join-Path $Output ($name + '.manifest.json')
$hashList = Join-Path $Output 'SHA256.txt'
$deltaDir = Join-Path $Output 'delta'
$deltaStatus = Join-Path $Output 'delta-status.txt'

# Evaluate the update project's Release constants before publishing the apps that reference it. A referenced build can compile outside _IsPublishing.
$updateProject = Join-Path $root 'src\PcMieru.Update\PcMieru.Update.csproj'
$updateConstants = & dotnet msbuild $updateProject -nologo -getProperty:DefineConstants -p:Configuration=Release "-p:RuntimeIdentifier=$Runtime" "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw "Could not evaluate the update project's compile constants" }
if (($updateConstants -join ';') -split '[;,\s]+' -contains 'PCM_FORCE_ELEVATED') {
    throw 'PCM_FORCE_ELEVATED is defined in the product build. Forced elevation is only for tests.'
}

Write-Step "Clean $Output"
foreach ($path in @($work, $folder, $zip, $outerManifest, $hashList, $deltaDir, $deltaStatus)) {
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
}
New-Item -ItemType Directory -Force -Path $work, $folder | Out-Null

# GateNextToExe=false: the dev copy of the gate file next to a build (build/GateNextToExe.targets) is not wanted here; this script writes the gate itself, below.
$common = @('-c', 'Release', '-r', $Runtime, "-p:Version=$Version", '-p:DebugType=none', '-p:DebugSymbols=false', '-p:GateNextToExe=false', '--nologo')

$apps = @(
    @{ Name = 'Gui'; Project = 'src\PcMieru.Gui\PcMieru.Gui.csproj' },
    @{ Name = 'Cli'; Project = 'src\PcMieru.Cli\PcMieru.Cli.csproj' },
    @{ Name = 'SensorHost'; Project = 'src\PcMieru.SensorHost\PcMieru.SensorHost.csproj' },
    # Parts Life: a WPF program of its own (DESIGN-C 7). Last, so that for the few names that the Gui's copy may win ($guiCopyWins) the Gui is still first.
    @{ Name = 'Party'; Project = 'src\PcMieru.Party\PcMieru.Party.csproj' }
)
foreach ($app in $apps) {
    Write-Step ("Publish " + $app.Name)
    Invoke-Dotnet (@('publish', (Join-Path $root $app.Project)) + $common + @('-p:SelfContained=true', '-p:PublishReadyToRun=true', '-p:NetMeterNextToApp=false', '-o', (Join-Path $work $app.Name)))
}

Write-Step 'Merge (same-named files must be identical)'
# Only the Gui references the Windows Desktop runtime, so its System.Drawing.dll and Microsoft.VisualBasic.dll are the
# Desktop pack's type-forward facades; the base pack's copies (what Cli and SensorHost publish) forward fewer types.
# Checked on the string tables: the Gui copy adds forwards to System.Windows.Forms and the VB forms types and drops only
# the obsolete PrintingPermission forwards, which nothing here uses. The Gui is merged first, so for these names
# its copy wins. Every other same-named file must still be byte-identical.
# System.CodeDom.dll is the third. The Gui's copy is the one the Desktop pack ships (file version 10.0.926.27113); the Cli's comes from
# the System.CodeDom package that System.Management pulls in (10.0.25.52411) and is compiled ReadyToRun by this publish. Same assembly
# identity (10.0.0.0) and the same public surface (1047 public types and members, compared with System.Reflection.Metadata: none missing
# either way); only the bytes differ. The Gui is merged first, so its copy wins.
$guiCopyWins = @('System.Drawing.dll', 'Microsoft.VisualBasic.dll', 'System.CodeDom.dll')
# WindowsBase.dll goes the other way. The Gui (WinForms only) publishes the Desktop pack's 16 KB type-forward facade (assembly version 4.0.0.0);
# Party (WPF) publishes the real WPF assembly (10.0.0.0, about 2 MB), same file version 10.0.926.27113 and the same public key token.
# The real one is what the shared Windows Desktop runtime gives every WinForms app, and a reference to 4.0.0.0 binds to 10.0.0.0, so
# Party's copy wins (Party is merged last). -Verify runs PCMieru.exe --smoke and pcmi on the merged folder, which is what shows the WinForms side still starts.
$partyCopyWins = @('WindowsBase.dll')
$count = Merge-Folders -Sources @($apps | ForEach-Object { Join-Path $work $_.Name }) -Destination $folder -FirstWins $guiCopyWins -LastWins $partyCopyWins
Write-Host ("merged $count files from $($apps.Count) publishes")

# What the WPF program costs the release: the files of its publish that no other publish has (the ones they share were merged above and cost nothing twice).
$partyBase = (Resolve-Path -LiteralPath (Join-Path $work 'Party')).Path.TrimEnd('\')
$othersHave = @{}
foreach ($other in @($apps | Where-Object { $_.Name -ne 'Party' })) {
    $otherBase = (Resolve-Path -LiteralPath (Join-Path $work $other.Name)).Path.TrimEnd('\')
    foreach ($f in Get-ChildItem -LiteralPath $otherBase -Recurse -File -Force) { $othersHave[$f.FullName.Substring($otherBase.Length + 1).ToLowerInvariant()] = $true }
}
$partyOnly = @(Get-ChildItem -LiteralPath $partyBase -Recurse -File -Force | Where-Object { $_.Name -notlike '*.pdb' -and -not $othersHave.ContainsKey($_.FullName.Substring($partyBase.Length + 1).ToLowerInvariant()) })
Write-Host ('Party adds    : {0} files, {1:N1} MB (not in the Gui, Cli or SensorHost publish)' -f $partyOnly.Count, (($partyOnly | Measure-Object -Property Length -Sum).Sum / 1MB))

Publish-AotExe 'Helper' 'src\PcMieru.Helper\PcMieru.Helper.csproj' 'PCMieru.Helper.exe' $HelperMaxKB
Publish-AotExe 'NetMeter' 'src\PcMieru.NetMeter\PcMieru.NetMeter.csproj' 'PCMieru.NetMeter.exe' $NetMeterMaxKB
# The swapper: after the merge, so that PcMieru.Update.dll (the scan control of Test-SwapExe) is in the folder.
Publish-AotExe 'Swap' 'src\PcMieru.Swap\PcMieru.Swap.csproj' 'PCMieru.Swap.exe' $SwapMaxKB $AllowedSwapImports { param($exe) Test-SwapExe $exe }

foreach ($extra in @('LICENSE', 'NOTICE.txt')) {
    $source = Join-Path $root $extra
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $folder $extra) }
}

# The CC BY 4.0 notice for the Party character art (assets\party\LICENSE-ART). It ships as LICENSE-ART.txt: the bundle name rules reject a bare LICENSE-ART.
Copy-Item -LiteralPath (Join-Path $root 'assets\party\LICENSE-ART') -Destination (Join-Path $folder 'LICENSE-ART.txt')

# The start gate file: the bytes of assets\PCMieru.gate.txt, copied as they are (no text conversion). The validator checks the exact SHA-256 (BundleFault.GateFileChanged),
# so an asset that was changed by mistake stops the -Verify run; without -Verify the unit test of the asset (tests/PcMieru.Gate.Tests) is what stops it.
Copy-Item -LiteralPath (Join-Path $root 'assets\PCMieru.gate.txt') -Destination (Join-Path $folder 'PCMieru.gate.txt')
foreach ($script in $taskManagerScripts) {
    if (-not $IncludeTaskManagerBatches) { break }
    Copy-Item -LiteralPath (Join-Path $root "assets\$script") -Destination (Join-Path $folder $script)
}

# System.Management.dll and System.CodeDom.dll are the Checks' dependencies (WMI for the hardware checks). A publish that drops
# them would start fine and fail on the first check, so a release folder without them is not a release.
$runtimeConfigs = @('PCMieru.runtimeconfig.json', 'pcmi.runtimeconfig.json', 'PCMieru.SensorHost.runtimeconfig.json', 'PCMieru.Party.runtimeconfig.json')
foreach ($config in $runtimeConfigs) {
    $contents = Get-Content -LiteralPath (Join-Path $folder $config) -Raw
    if ($contents -match '"\s*System\.GC\.HeapHardLimit[^"]*"\s*:') {
        throw "A GC heap hard limit is set in $config"
    }
}
$expected = @('PCMieru.exe', 'pcmi.exe', 'PCMieru.SensorHost.exe', 'PCMieru.Party.exe', 'PCMieru.Party.runtimeconfig.json', 'PCMieru.Party.deps.json', 'PcMieru.Party.Core.dll', 'PCMieru.Helper.exe', 'PCMieru.NetMeter.exe', 'PCMieru.Swap.exe', 'PCMieru.Core.dll', 'PCMieru.gate.txt', 'PcMieru.Update.dll', 'PcMieru.Link.dll', 'System.Management.dll', 'System.CodeDom.dll')
if ($IncludeTaskManagerBatches) { $expected += $taskManagerScripts }
foreach ($file in $expected) {
    if (-not (Test-Path -LiteralPath (Join-Path $folder $file))) { throw "missing from the release folder: $file" }
}
if (Test-Path -LiteralPath (Join-Path $folder 'PCMieru.Helper.dll')) { throw 'the Helper must not ship as a managed dll' }
foreach ($stray in @('PCMieru.Swap.dll', 'PCMieru.Swap.runtimeconfig.json', 'PCMieru.Swap.deps.json')) {
    if (Test-Path -LiteralPath (Join-Path $folder $stray)) { throw "the swapper ships as one NativeAOT exe, but $stray is in the release folder (a managed build leaked in)" }
}
foreach ($stray in @('PCMieru.NetMeter.dll', 'PCMieru.NetMeter.runtimeconfig.json', 'PCMieru.NetMeter.deps.json')) {
    if (Test-Path -LiteralPath (Join-Path $folder $stray)) { throw "the network meter ships as one NativeAOT exe, but $stray is in the release folder (a managed build leaked in)" }
}

# The inner manifest: every file of the folder but itself. buildId is new at every publish and lives in the manifests only.
Write-Step 'Inner manifest'
$buildId = [guid]::NewGuid().ToString('D')
Assert-NoHiddenOrSystem $folder
$innerEntries = Get-FolderEntries $folder
$innerPath = Join-Path $folder $InnerManifestName
Write-Utf8File $innerPath (New-BundleManifestText $Version $buildId $innerEntries)
Write-Host ('{0}: {1} files listed, buildId {2}' -f $InnerManifestName, $innerEntries.Count, $buildId)

if ($Verify) {
    # The validator is the code of src/PcMieru.Update (name rules, floor, hashes, limits): publish asks the code the client will use.
    Write-Step 'Build the bundle validator (tools/BundleCheck)'
    $checkDir = Join-Path $work 'BundleCheck'
    Invoke-Dotnet @('build', (Join-Path $root 'tools\BundleCheck\BundleCheck.csproj'), '-c', 'Release', '-o', $checkDir, '--nologo')
    $bundleCheck = Join-Path $checkDir 'BundleCheck.exe'
    if (-not (Test-Path -LiteralPath $bundleCheck)) { throw 'BundleCheck.exe was not produced' }

    Write-Step 'Validate the folder'
    Invoke-BundleCheck @('folder', $folder, $Version)

    Write-Step 'Run the published folder'
    Invoke-VerifyRun $folder

    # Running the folder (smoke, the MCP handshake) must not leave anything behind in it: a stray file would be zipped.
    Write-Step 'Validate the folder again (it must be as it was)'
    Invoke-BundleCheck @('folder', $folder, $Version)
}

$files = @(Get-ChildItem -LiteralPath $folder -Recurse -File -Force)
$bytes = ($files | Measure-Object -Property Length -Sum).Sum
Write-Step 'Result'
Write-Host ('folder : {0}' -f $folder)
Write-Host ('files  : {0}' -f $files.Count)
Write-Host ('size   : {0:N1} MB' -f ($bytes / 1MB))

if (-not $SkipZip) {
    Write-Step 'Zip, outer manifest and SHA256.txt'
    # What goes into the zip: the listed files and the inner manifest itself. Nothing else may be in the folder.
    $innerSelf = [pscustomobject]@{ Path = $InnerManifestName; Bytes = [long](Get-Item -LiteralPath $innerPath).Length; Sha256 = (Get-Sha256 $innerPath); Full = $innerPath }
    $zipEntries = New-Object System.Collections.Generic.List[object]
    foreach ($e in $innerEntries) { $zipEntries.Add($e) }
    $zipEntries.Add($innerSelf)
    if (@(Get-ChildItem -LiteralPath $folder -Recurse -File -Force).Count -ne $zipEntries.Count) { throw 'the release folder has files that the inner manifest does not list' }

    New-BundleZip $zip $name $zipEntries
    Write-Utf8File $outerManifest (New-BundleManifestText $Version $buildId $zipEntries)

    # SHA256.txt: two lines (the zip, then the outer manifest), "<hash>  <name>", LF, ASCII. The same bytes under 5.1 and pwsh,
    # and `sha256sum -c` reads it as it is.
    $nl = [string][char]10
    $zipHash = Get-Sha256 $zip
    $manifestHash = Get-Sha256 $outerManifest
    Write-Utf8File $hashList (('{0}  {1}' -f $zipHash, (Split-Path -Leaf $zip)) + $nl + ('{0}  {1}' -f $manifestHash, (Split-Path -Leaf $outerManifest)) + $nl)
    Write-Host ('zip    : {0} ({1:N1} MB, {2} entries)' -f $zip, ((Get-Item -LiteralPath $zip).Length / 1MB), $zipEntries.Count)
    Write-Host ('sha256 : {0}' -f $zipHash)
    Write-Host ('manifest: {0}' -f $outerManifest)
    Write-Host ('sha256 : {0}' -f $manifestHash)

    if ($Verify) {
        Write-Step 'Validate the folder against the outer manifest, then the zip'
        Invoke-BundleCheck @('folder', $folder, $Version, '--outer', $outerManifest)
        Invoke-BundleCheck @('zip', $zip, $outerManifest, $Version, '--sha256', $hashList)
    }
}

# ---- the delta (WP5 5d) --------------------------------------------------------------------------------------------------------------
# After the whole two-line path above has been built and validated. There is NO exit in this section, on purpose: the line below, which removes $work (and the
# BundleCheck built into it), must run after it whenever the section returns. In report and attach a failure of the delta removes delta\, writes delta-status.txt and
# falls through to it; the release is then what it was without a delta. In gate a failure is an error (a threshold "none" is not a failure) that ends the script
# where it is: $work is left behind then, by design (the run is red, and the folder is what is looked at). In off the section is skipped.
if ($DeltaMode -ne 'off') {
    if (Test-Path -LiteralPath $deltaStatus) { Remove-Item -LiteralPath $deltaStatus -Force }
    if ($DeltaMode -eq 'gate') {
        Invoke-DeltaSection
    } else {
        try {
            Invoke-DeltaSection
        } catch {
            $deltaReason = ($_.Exception.Message -replace '\s+', ' ')
            Write-Utf8File $deltaStatus ('delta=no' + [string][char]10 + "mode=$DeltaMode" + [string][char]10 + "reason=delta failed: $deltaReason" + [string][char]10)
            Write-Warning "delta failed ($DeltaMode), the release is made without it: $deltaReason"
            # A folder that cannot be removed (a scanner holds a file) must not turn a tolerated failure into a red publish step: the status above already says delta=no.
            try {
                if (Test-Path -LiteralPath $deltaDir) { Remove-Item -LiteralPath $deltaDir -Recurse -Force }
            } catch {
                Write-Warning "the delta folder could not be removed: $($_.Exception.Message)"
                # What is left of delta\ must not reach the release: release.yml proves and attaches by dist\delta\SHA256.txt (and reads delta-status.txt, which says delta=no). Take that file away;
                # if it cannot go either, move the whole folder aside under a name no step looks at.
                $deltaHashList = Join-Path $deltaDir 'SHA256.txt'
                try {
                    if (Test-Path -LiteralPath $deltaHashList) { Remove-Item -LiteralPath $deltaHashList -Force }
                } catch {
                    Write-Warning "the delta hash list could not be removed: $($_.Exception.Message)"
                }
                if (Test-Path -LiteralPath $deltaHashList) {
                    try {
                        Rename-Item -LiteralPath $deltaDir -NewName ('delta.failed-' + [guid]::NewGuid().ToString('N')) -ErrorAction Stop
                    } catch {
                        Write-Warning "the delta folder could not be moved aside: $($_.Exception.Message)"
                    }
                }
            }
            # A tolerated failure must not leave a non-zero native exit code behind: pwsh ends a step with the last $LASTEXITCODE, and the run would turn red for a failure the mode accepts.
            $global:LASTEXITCODE = 0
        }
    }
}

Remove-Item -LiteralPath $work -Recurse -Force
