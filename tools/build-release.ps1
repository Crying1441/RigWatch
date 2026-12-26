<#
.SYNOPSIS
    Builds VRAMbo.exe for other people, and stops if anything private to this PC ended up in it.

.DESCRIPTION
    Builds into a temporary folder, searches that exe and every file in the repository, and only then copies the exe to
    OutDir. This only works while the exe is not compressed. It looks for this PC's saved Discord webhook
    and ntfy topic, any other Discord webhook, the Windows user name and folder, the PC name and the git email address, and
    for drivers and the demo code (-p:Demo=true). It says what kind of thing it found and where, never the value. Packages with a known
    security problem stop it too.

.EXAMPLE
    .\tools\build-release.ps1 -OutDir dist\2.2
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutDir)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src\VRAMbo.App\VRAMbo.App.csproj'
$check = Join-Path ([IO.Path]::GetTempPath()) "vrambo-check-$([Guid]::NewGuid().ToString('N'))"
. (Join-Path $PSScriptRoot 'private-data.ps1')
$private = Get-PrivateValues $root

function Find-Private([string]$file) {
    foreach ($kind in Find-PrivateData ([IO.File]::ReadAllBytes($file)) $private) { "$kind in $file" }
}

try {
    $audit = dotnet list $project package --vulnerable --include-transitive --format json | Out-String
    if ($LASTEXITCODE -ne 0) { throw 'Could not check the packages for known security problems.' }
    if ($audit -match '"severity"') { throw "A package has a known security problem. See: dotnet list package --vulnerable --include-transitive" }
    Write-Host 'Building...'
    dotnet publish $project -p:PublishProfile=SingleFile -o $check --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

    $found = @(Get-ChildItem $check -Recurse -File | ForEach-Object { Find-Private $_.FullName })
    $found += @(git -C $root ls-files | ForEach-Object { Join-Path $root $_ } | Where-Object { Test-Path $_ } | ForEach-Object { Find-Private $_ })
    $found += @(Get-ChildItem $check -Recurse -File | Where-Object { $_.Name -ne 'VRAMbo.exe' } | ForEach-Object { "an unexpected extra file: $($_.Name)" })
    if ($latin.GetString([IO.File]::ReadAllBytes((Join-Path $check 'VRAMbo.exe'))) -match '(?i)PawnIO(_setup)?\.(sys|exe|msi)|WinRing0\w*\.sys') { $found += 'a driver file in VRAMbo.exe' }
    if ($latin.GetString([IO.File]::ReadAllBytes((Join-Path $check 'VRAMbo.exe'))).Contains($latin.GetString([Text.Encoding]::Unicode.GetBytes('--capture')))) { $found += 'the demo code in VRAMbo.exe' }
    # Proof that the search can see inside: this text is in the app, so not finding it means the exe can't be checked.
    if (-not $latin.GetString([IO.File]::ReadAllBytes((Join-Path $check 'VRAMbo.exe'))).Contains($latin.GetString([Text.Encoding]::Unicode.GetBytes('VRAMbo could not start')))) {
        $found += "text that can't be searched, because VRAMbo.exe is compressed"
    }
    if ($found) { throw "Not releasing. Found:`n  $($found -join "`n  ")" }
    New-Item -ItemType Directory -Force $OutDir | Out-Null
    Copy-Item -LiteralPath (Join-Path $check 'VRAMbo.exe') -Destination $OutDir -Force
    Write-Host "Clean: searched for your Windows user name, $($private.Keys -join ', '), other webhooks, drivers, demo code and packages with known security problems." -ForegroundColor Green
}
finally {
    Remove-Item -LiteralPath $check -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host "Built $(Join-Path $OutDir 'VRAMbo.exe')"
