<#
.SYNOPSIS
    Builds VRAMbo.exe for other people, and stops if anything private to this PC ended up in it.

.DESCRIPTION
    Builds into a temporary folder, searches that exe and every file in the repository, and only then copies the exe to
    OutDir. This only works while the exe is not compressed. It looks for this PC's saved Discord webhook
    and ntfy topic, any other Discord webhook, the user folder, the PC name and the git email address, and for drivers and
    the demo code (-p:Demo=true). It says what kind of thing it found and where, never the value. Packages with a known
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
$latin = [Text.Encoding]::GetEncoding(28591)

$private = [ordered]@{ 'user folder' = $env:USERPROFILE; 'PC name' = $env:COMPUTERNAME; 'git email' = (git -C $root config user.email) }
# The app was called RigWatch up to 2.7, and its folder may still be there.
$settingsFiles = @('VRAMbo', 'RigWatch' | ForEach-Object { Join-Path $env:LOCALAPPDATA "$_\settings.json" } | Where-Object { Test-Path $_ })
if (-not $settingsFiles) { Write-Warning 'No VRAMbo settings on this PC, so there is no webhook or ntfy topic of yours to search for.' }
foreach ($settings in $settingsFiles) {
    $remote = (Get-Content $settings -Raw -Encoding UTF8 | ConvertFrom-Json).RemoteAlerts
    # Both the current layout and the one from before 2.2.
    foreach ($url in $remote.Discord.WebhookUrl, $remote.DiscordWebhookUrl) { if ($url) { $private['your Discord webhook'] = ($url -split '\?')[0].TrimEnd('/').Split('/')[-1] } }
    foreach ($topic in $remote.Phone.Topic, $remote.Ntfy) { if ($topic) { $private['your ntfy topic'] = $topic } }
}

function Find-Private([string]$file) {
    # One character per byte, so text can be searched for in any file.
    $text = $latin.GetString([IO.File]::ReadAllBytes($file))
    foreach ($kind in $private.Keys) {
        $value = $private[$kind]
        if (-not $value) { continue }
        foreach ($bytes in [Text.Encoding]::UTF8.GetBytes($value), [Text.Encoding]::Unicode.GetBytes($value)) {
            if ($text.IndexOf($latin.GetString($bytes), [StringComparison]::OrdinalIgnoreCase) -ge 0) { "$kind in $file"; break }
        }
    }
    if ($text -match 'webhooks/\d{17,}/[\w-]{40,}' -or $text.Replace("`0", '') -match 'webhooks/\d{17,}/[\w-]{40,}') { "a Discord webhook in $file" }
}

try {
    $audit = dotnet list $project package --vulnerable --include-transitive --format json | Out-String
    if ($LASTEXITCODE -ne 0) { throw 'Could not check the packages for known security problems.' }
    if ($audit -match '"severity"') { throw "A package has a known security problem. See: dotnet list package --vulnerable --include-transitive" }
    Write-Host 'Building...'
    $helper = & (Join-Path $PSScriptRoot 'build-helper.ps1') -OutDir "$check-helper"
    if (-not $helper) { throw 'The sensor helper needs the C++ tools of Visual Studio 2022 or its Build Tools.' }
    dotnet publish $project -p:PublishProfile=SingleFile "-p:SensorHelperExe=$helper" -o $check --nologo -v q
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
    Write-Host "Clean: searched for $($private.Keys -join ', '), other webhooks, drivers, demo code and packages with known security problems." -ForegroundColor Green
}
finally {
    Remove-Item -LiteralPath $check, "$check-helper" -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host "Built $(Join-Path $OutDir 'VRAMbo.exe')"
