<#
.SYNOPSIS
    Builds and installs RigWatch for the current user, and installs the PawnIO driver used for CPU/board sensors.

.DESCRIPTION
    - Installs or upgrades PawnIO (2.1.0+) through winget. The driver sits idle until CPU sensors are switched on in
      RigWatch settings; GPU monitoring never needs it.
    - Publishes RigWatch as one self-contained RigWatch.exe (no .NET runtime needed) to %LOCALAPPDATA%\Programs\RigWatch.
    - Adds a Start menu shortcut and, with -StartWithWindows, a per-user autostart entry (starts minimized to the tray).

.EXAMPLE
    .\setup.ps1
    .\setup.ps1 -StartWithWindows
    .\setup.ps1 -SkipPawnIO
    .\setup.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [switch]$StartWithWindows,
    [switch]$SkipPawnIO,
    [switch]$Uninstall,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\RigWatch')
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$exe = Join-Path $InstallDir 'RigWatch.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'RigWatch.lnk'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Write-Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

function Stop-RigWatch {
    $running = Get-Process RigWatch -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host 'Closing the running RigWatch instance...'
        $running | Stop-Process -Force
        Start-Sleep -Seconds 1
    }
}

if ($Uninstall) {
    Write-Step 'Uninstalling RigWatch'
    Stop-RigWatch
    Remove-ItemProperty -Path $runKey -Name 'RigWatch' -ErrorAction SilentlyContinue
    Remove-Item $shortcut -ErrorAction SilentlyContinue
    Remove-Item $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Removed the app, shortcut and autostart entry."
    Write-Host "Your history is kept in $env:LOCALAPPDATA\RigWatch (delete that folder to remove it)."
    Write-Host "PawnIO was left installed. To remove it: winget uninstall --id namazso.PawnIO -e"
    return
}

# --- PawnIO ---------------------------------------------------------------------------------------------------------
if (-not $SkipPawnIO) {
    Write-Step 'Installing PawnIO driver (needed only when CPU sensors are enabled)'
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        Write-Warning 'winget was not found. Install PawnIO 2.1.0+ manually from https://pawnio.eu, or rerun with -SkipPawnIO.'
    }
    else {
        $listed = winget list --id namazso.PawnIO -e --accept-source-agreements 2>$null | Out-String
        if ($listed -match 'namazso\.PawnIO') {
            Write-Host 'PawnIO is installed; checking for an upgrade...'
            winget upgrade --id namazso.PawnIO -e --accept-package-agreements --accept-source-agreements
        }
        else {
            Write-Host 'Windows will ask for administrator approval to install the driver.'
            winget install --id namazso.PawnIO -e --accept-package-agreements --accept-source-agreements
        }
        # winget returns non-zero for "no applicable upgrade"; judge success by the driver service instead.
        if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO') {
            Write-Host 'PawnIO driver is present.' -ForegroundColor Green
        }
        else {
            Write-Warning 'PawnIO does not appear to be installed. GPU monitoring works without it; CPU sensors will stay unavailable.'
        }
    }
}

# --- Build and install ----------------------------------------------------------------------------------------------
Write-Step 'Checking the .NET 8 SDK'
$sdks = dotnet --list-sdks 2>$null
if (-not ($sdks -match '^8\.')) {
    throw '.NET 8 SDK not found. Install it with: winget install Microsoft.DotNet.SDK.8'
}

Write-Step "Publishing RigWatch to $InstallDir"
Stop-RigWatch
dotnet publish (Join-Path $root 'src\RigWatch.App\RigWatch.App.csproj') -p:PublishProfile=SingleFile -o $InstallDir --nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

Write-Step 'Creating Start menu shortcut'
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.WorkingDirectory = $InstallDir
$link.Description = 'RigWatch hardware and LLM thermal monitor'
$link.Save()

if ($StartWithWindows) {
    Write-Step 'Enabling Start with Windows (minimized to tray)'
    Set-ItemProperty -Path $runKey -Name 'RigWatch' -Value "`"$exe`" --minimized"
}

Write-Host "`nRigWatch installed." -ForegroundColor Green
Write-Host "  App:      $exe"
Write-Host "  Data:     $env:LOCALAPPDATA\RigWatch"
Write-Host "  Start it from the Start menu, or run: & '$exe'"
Write-Host "  CPU/board temperatures are off by default; turn them on in Settings (RigWatch will ask for admin)."
