<#
.SYNOPSIS
    Measures how much memory VRAMbo takes: in the tray, with its window open, and closed to the tray after every page
    was opened. Takes about two minutes, half of it to build.

.DESCRIPTION
    Builds a demo version, which is the released app plus the code that can open every page by itself, into a temporary
    folder. Runs separate copies with their own temporary data folders, next to any VRAMbo that is already running. One
    window appears, because Windows doesn't draw a window that is off the screen and it would seem to need less. "In use"
    is what Task Manager shows as Memory: RAM only this program uses. "Reserved" also counts what Windows has moved out of
    RAM.

.PARAMETER History
    A vrambo.db to copy, to measure with a real amount of history. Without it the history starts empty.

.PARAMETER SendDiscordUpdates
    Also measures with an update every 10 seconds, sent for real to the webhook saved in VRAMbo.

.EXAMPLE
    .\tools\measure-memory.ps1 -History "$env:LOCALAPPDATA\VRAMbo\vrambo.db"
#>
[CmdletBinding()]
param([string]$History, [switch]$SendDiscordUpdates, [int]$Seconds = 68)

$ErrorActionPreference = 'Stop'
$temp = Join-Path ([IO.Path]::GetTempPath()) "vrambo-memory-$([Guid]::NewGuid().ToString('N'))"
$pages = 'dashboard,history-24h,history-1y,models,sessions,insights-speed,insights-calendar,insights-vram,insights-heat,events,settings'
$cases = [ordered]@{
    'Tray only'                    = @('--minimized')
    'Window open'                  = @()
    'Closed after using all pages' = @('--capture', '{0}', '--real-pc', '--pages', $pages, '--hide', '--hold', '120')
}
if ($SendDiscordUpdates) { $cases['Tray, Discord every 10 s'] = @('--minimized') }

$running = [ordered]@{}
$before = $env:VRAMBO_DATA_DIR
try {
    dotnet publish (Join-Path (Split-Path $PSScriptRoot) 'src\VRAMbo.App\VRAMbo.App.csproj') -p:PublishProfile=SingleFile -p:Demo=true -o (Join-Path $temp 'app') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
    $exe = Join-Path $temp 'app\VRAMbo.exe'
    foreach ($name in $cases.Keys) {
        $dir = Join-Path $temp ($name -replace '\W', '')
        New-Item -ItemType Directory -Force $dir | Out-Null
        if ($History) { Copy-Item $History (Join-Path $dir 'vrambo.db') }
        if ($name -like '*Discord*') {
            $saved = Get-Content (Join-Path $env:LOCALAPPDATA 'VRAMbo\settings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
            $url = @($saved.RemoteAlerts.Discord.WebhookUrl, $saved.RemoteAlerts.DiscordWebhookUrl) | Where-Object { $_ } | Select-Object -First 1
            if (-not $url) { throw 'VRAMbo has no Discord webhook saved.' }
            # One message that keeps being rewritten, so the channel doesn't fill up.
            $discord = @{ Enabled = $true; WebhookUrl = $url; Updates = @{ Enabled = $true; EverySeconds = 10; ReplaceLast = $true } }
            @{ RemoteAlerts = @{ Discord = $discord } } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir 'settings.json') -Encoding UTF8
        }
        $env:VRAMBO_DATA_DIR = $dir
        $arguments = $cases[$name] | ForEach-Object { '"' + ($_ -f $dir) + '"' }
        $running[$name] = if ($arguments) { Start-Process $exe -ArgumentList $arguments -PassThru } else { Start-Process $exe -PassThru }
    }
    $env:VRAMBO_DATA_DIR = $before
    Start-Sleep -Seconds $Seconds
    $counters = Get-CimInstance Win32_PerfFormattedData_PerfProc_Process
    foreach ($name in $running.Keys) {
        $p = $running[$name]
        $p.Refresh()
        if ($p.HasExited) { Write-Warning "$name stopped early."; continue }
        [pscustomobject]@{
            Situation     = $name
            'In use MB'   = [math]::Round(($counters | Where-Object IDProcess -eq $p.Id).WorkingSetPrivate / 1MB)
            'Reserved MB' = [math]::Round($p.PrivateMemorySize64 / 1MB)
            'CPU s'       = [math]::Round($p.TotalProcessorTime.TotalSeconds, 1)
        }
    }
}
finally {
    $env:VRAMBO_DATA_DIR = $before
    # Only the copies started above, and only the folder made above.
    $running.Values | Where-Object { -not $_.HasExited } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(5000) | Out-Null }
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}
