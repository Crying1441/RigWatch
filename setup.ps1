<#
.SYNOPSIS
    Builds and installs RigWatch for the current user. Never installs a driver.

.DESCRIPTION
    - Publishes RigWatch as one self-contained RigWatch.exe (no .NET runtime needed) to %LOCALAPPDATA%\Programs\RigWatch.
    - Adds a Start menu shortcut and, with -StartWithWindows, a per-user autostart entry (starts minimized to the tray).

.EXAMPLE
    .\setup.ps1
    .\setup.ps1 -StartWithWindows
    .\setup.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [switch]$StartWithWindows,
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
    if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO') {
        Write-Host "The PawnIO driver is still on this PC. If nothing else needs it: winget uninstall --id namazso.PawnIO -e"
    }
    return
}

# --- Build and install ----------------------------------------------------------------------------------------------
Write-Step 'Checking the .NET 10 SDK'
$sdks = dotnet --list-sdks 2>$null
if (-not ($sdks -match '^10\.')) {
    throw '.NET 10 SDK not found. Install it with: winget install Microsoft.DotNet.SDK.10'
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
Write-Host "  CPU and board temperatures are off and need a driver that RigWatch does not install. Settings explains the choice."
