<#
.SYNOPSIS
    Builds RigWatch.exe for other people, and stops if anything private to this PC ended up in it.

.DESCRIPTION
    The finished exe is compressed, so searching it would find nothing. This first builds an uncompressed copy, searches
    that and every file in the repository, and only then builds the real one. It looks for this PC's saved Discord webhook
    and ntfy topic, any other Discord webhook, the user folder, the PC name and the git email address, and for drivers.
    It says what kind of thing it found and where, never the value.

.EXAMPLE
    .\tools\build-release.ps1 -OutDir dist\2.2
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutDir)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src\RigWatch.App\RigWatch.App.csproj'
$check = Join-Path ([IO.Path]::GetTempPath()) "rigwatch-check-$([Guid]::NewGuid().ToString('N'))"
$latin = [Text.Encoding]::GetEncoding(28591)

$private = [ordered]@{ 'user folder' = $env:USERPROFILE; 'PC name' = $env:COMPUTERNAME; 'git email' = (git -C $root config user.email) }
$settings = Join-Path $env:LOCALAPPDATA 'RigWatch\settings.json'
if (Test-Path $settings) {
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
    Write-Host 'Building a copy to check...'
    dotnet publish $project -p:PublishProfile=SingleFile -p:EnableCompressionInSingleFile=false -o $check --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

    $found = @(Get-ChildItem $check -Recurse -File | ForEach-Object { Find-Private $_.FullName })
    $found += @(git -C $root ls-files | ForEach-Object { Join-Path $root $_ } | Where-Object { Test-Path $_ } | ForEach-Object { Find-Private $_ })
    $found += @(Get-ChildItem $check -Recurse -File | Where-Object { $_.Name -ne 'RigWatch.exe' } | ForEach-Object { "an unexpected extra file: $($_.Name)" })
    if ($latin.GetString([IO.File]::ReadAllBytes((Join-Path $check 'RigWatch.exe'))) -match '(?i)PawnIO(_setup)?\.(sys|exe|msi)|WinRing0\w*\.sys') { $found += 'a driver file in RigWatch.exe' }
    if ($found) { throw "Not releasing. Found:`n  $($found -join "`n  ")" }
    Write-Host "Clean: searched for $($private.Keys -join ', '), other webhooks and drivers." -ForegroundColor Green
}
finally {
    Remove-Item -LiteralPath $check -Recurse -Force -ErrorAction SilentlyContinue
}

dotnet publish $project -p:PublishProfile=SingleFile -o $OutDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
Write-Host "Built $(Join-Path $OutDir 'RigWatch.exe')"
