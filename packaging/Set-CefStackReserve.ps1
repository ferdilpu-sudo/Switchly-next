param(
    [Parameter(Mandatory = $true)]
    [string]$ExePath
)

$ErrorActionPreference = "Stop"
$resolved = (Resolve-Path -Path $ExePath).Path
$targetReserve = [uint64]8388608 # 0x800000 (8 MB, matching CEF/CefSharp.BrowserSubprocess.exe)

function Get-StackReserve([string]$path) {
    $bytes = [System.IO.File]::ReadAllBytes($path)
    $peOff = [BitConverter]::ToInt32($bytes, 0x3C)
    $magic = [BitConverter]::ToUInt16($bytes, $peOff + 24)
    if ($magic -ne 0x20B) {
        throw "Expected PE32+ (x64) executable at '$path' (magic=0x$($magic.ToString('X')))."
    }
    return [BitConverter]::ToUInt64($bytes, $peOff + 24 + 72)
}

$currentReserve = Get-StackReserve $resolved
if ($currentReserve -eq $targetReserve) {
    Write-Host "[Switchly] StackReserve already 8 MB (0x800000): $resolved"
    exit 0
}

$editbinCandidates = @()
$cmd = Get-Command "editbin.exe" -ErrorAction SilentlyContinue
if ($cmd) { $editbinCandidates += $cmd.Source }

foreach ($vsRoot in @("${env:ProgramFiles}\Microsoft Visual Studio", "${env:ProgramFiles(x86)}\Microsoft Visual Studio")) {
    if (Test-Path $vsRoot) {
        $found = Get-ChildItem -Path $vsRoot -Recurse -Filter "editbin.exe" -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\Hostx64\\x64\\editbin\.exe$' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($found) { $editbinCandidates += $found.FullName }
    }
}

$editbin = $editbinCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if ($editbin) {
    Write-Host "[Switchly] Setting /STACK:$targetReserve via editbin.exe on $resolved"
    & $editbin /nologo "/STACK:$targetReserve" $resolved
    if ($LASTEXITCODE -ne 0) {
        throw "editbin.exe failed with exit code $LASTEXITCODE."
    }
}
else {
    Write-Host "[Switchly] editbin.exe not found; patching PE32+ SizeOfStackReserve=0x800000 + PE CheckSum directly on $resolved"
    $bytes = [System.IO.File]::ReadAllBytes($resolved)
    $peOff = [BitConverter]::ToInt32($bytes, 0x3C)
    $reserveBytes = [BitConverter]::GetBytes($targetReserve)
    [Array]::Copy($reserveBytes, 0, $bytes, $peOff + 24 + 72, 8)
    [System.IO.File]::WriteAllBytes($resolved, $bytes)

    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class PeCheckSumHelper {
    [DllImport("imagehlp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint MapFileAndCheckSumW(string Filename, out uint HeaderSum, out uint CheckSum);
}
"@
    [uint32]$hdrSum = 0
    [uint32]$calcSum = 0
    $rc = [PeCheckSumHelper]::MapFileAndCheckSumW($resolved, [ref]$hdrSum, [ref]$calcSum)
    if ($rc -eq 0) {
        $bytes = [System.IO.File]::ReadAllBytes($resolved)
        $peOff = [BitConverter]::ToInt32($bytes, 0x3C)
        [Array]::Copy([BitConverter]::GetBytes($calcSum), 0, $bytes, $peOff + 24 + 64, 4)
        [System.IO.File]::WriteAllBytes($resolved, $bytes)
    }
}

$afterReserve = Get-StackReserve $resolved
if ($afterReserve -ne $targetReserve) {
    throw "Verification failed: '$resolved' StackReserve=0x$($afterReserve.ToString('X')) != 0x800000 (8 MB)."
}
Write-Host "[Switchly] Verified StackReserve=0x$($afterReserve.ToString('X')) (8 MB): $resolved"
