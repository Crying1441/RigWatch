<#
.SYNOPSIS
    Builds and installs VRAMbo for the current user. Never installs a driver.

.DESCRIPTION
    - Publishes VRAMbo as one self-contained VRAMbo.exe (no .NET runtime needed) to %LOCALAPPDATA%\Programs\VRAMbo.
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
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\VRAMbo')
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$exe = Join-Path $InstallDir 'VRAMbo.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'VRAMbo.lnk'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
# What the app was called up to 2.7. VRAMbo takes over its history the first time it starts.
$oldName = 'RigWatch'

function Write-Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

function Stop-VRAMbo {
    $running = Get-Process VRAMbo, $oldName -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host "Closing $($running.Name -join ', ')..."
        $running | Stop-Process -Force
        Start-Sleep -Seconds 1
    }
}

function Remove-OldInstall {
    Remove-ItemProperty -Path $runKey -Name $oldName -ErrorAction SilentlyContinue
    Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) "$oldName.lnk") -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $env:LOCALAPPDATA "Programs\$oldName\$oldName.exe") -Force -ErrorAction SilentlyContinue
}

if ($Uninstall) {
    Write-Step 'Uninstalling VRAMbo'
    Stop-VRAMbo
    Remove-ItemProperty -Path $runKey -Name 'VRAMbo' -ErrorAction SilentlyContinue
    Remove-Item $shortcut -ErrorAction SilentlyContinue
    Remove-Item $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-OldInstall
    Write-Host "Removed the app, shortcut and autostart entry."
    Write-Host "Your history is kept in $env:LOCALAPPDATA\VRAMbo (delete that folder to remove it)."
    if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\VRAMboSensorHelper') {
        Write-Host 'The sensor helper is still installed. The README, under "CPU, motherboard and drive temperatures", has the commands to remove it.'
    }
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

Write-Step "Publishing VRAMbo to $InstallDir"
Stop-VRAMbo
$helperDir = Join-Path ([IO.Path]::GetTempPath()) "vrambo-helper-$([Guid]::NewGuid().ToString('N'))"
try {
    $helper = & (Join-Path $root 'tools\build-helper.ps1') -OutDir $helperDir
    if (-not $helper) { Write-Warning 'Without the C++ tools of Visual Studio 2022, this copy cannot read CPU, motherboard and drive temperatures. Everything else works.' }
    dotnet publish (Join-Path $root 'src\VRAMbo.App\VRAMbo.App.csproj') -p:PublishProfile=SingleFile "-p:SensorHelperExe=$helper" -o $InstallDir --nologo
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
}
finally { Remove-Item -LiteralPath $helperDir -Recurse -Force -ErrorAction SilentlyContinue }

Write-Step 'Creating Start menu shortcut'
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.WorkingDirectory = $InstallDir
$link.Description = 'VRAMbo hardware and LLM thermal monitor'
$link.Save()

if (Get-ItemProperty -Path $runKey -Name $oldName -ErrorAction SilentlyContinue) { $StartWithWindows = $true }
Remove-OldInstall

if ($StartWithWindows) {
    Write-Step 'Enabling Start with Windows (minimized to tray)'
    Set-ItemProperty -Path $runKey -Name 'VRAMbo' -Value "`"$exe`" --minimized"
}

Write-Host "`nVRAMbo installed." -ForegroundColor Green
Write-Host "  App:      $exe"
Write-Host "  Data:     $env:LOCALAPPDATA\VRAMbo"
Write-Host "  Start it from the Start menu, or run: & '$exe'"
Write-Host "  CPU and board temperatures are off and need a driver that VRAMbo does not install. Settings explains the choice."
