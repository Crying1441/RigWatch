<#
.SYNOPSIS
    Builds VRAMbo.SensorHelper.exe, the small program that reads CPU, motherboard and drive sensors with admin rights.

.DESCRIPTION
    It is native code, so building it needs the "Desktop development with C++" tools of Visual Studio 2022 or its Build
    Tools. Returns the path of the exe, or nothing when those tools are missing.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutDir)

$ErrorActionPreference = 'Stop'
$installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
$vswhere = Join-Path $installer 'vswhere.exe'
if (-not (Test-Path $vswhere) -or -not (& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath)) { return }

$path = $env:PATH
try {
    # .NET's native compiler calls vswhere by name.
    $env:PATH = "$path;$installer"
    $project = Join-Path (Split-Path $PSScriptRoot) 'src\VRAMbo.SensorHelper\VRAMbo.SensorHelper.csproj'
    dotnet publish $project -c Release -p:PublishAot=true -o $OutDir --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Building the sensor helper failed.' }
}
finally { $env:PATH = $path }
Join-Path (Resolve-Path $OutDir) 'VRAMbo.SensorHelper.exe'
