# What counts as private on this PC, and how to look for it. Used by build-release.ps1 and check-push.ps1.
# Nothing private is written here: the values are read from this PC when the check runs.

$latin = [Text.Encoding]::GetEncoding(28591)

function Get-PrivateValues([string]$root) {
    $private = [ordered]@{ 'user folder' = $env:USERPROFILE; 'PC name' = $env:COMPUTERNAME; 'git email' = (git -C $root config user.email) }
    # GitHub's own no-reply address is public on every commit.
    if ($private['git email'] -like '*@users.noreply.github.com') { $private.Remove('git email') }
    # The app was called RigWatch up to 2.7, and its folder may still be there.
    $settingsFiles = @('VRAMbo', 'RigWatch' | ForEach-Object { Join-Path $env:LOCALAPPDATA "$_\settings.json" } | Where-Object { Test-Path $_ })
    if (-not $settingsFiles) { Write-Warning 'No VRAMbo settings on this PC, so there is no webhook or ntfy topic of yours to search for.' }
    foreach ($settings in $settingsFiles) {
        $remote = (Get-Content $settings -Raw -Encoding UTF8 | ConvertFrom-Json).RemoteAlerts
        # Both the current layout and the one from before 2.2.
        foreach ($url in $remote.Discord.WebhookUrl, $remote.DiscordWebhookUrl) { if ($url) { $private["your Discord webhook ($(Split-Path (Split-Path $settings) -Leaf))"] = ($url -split '\?')[0].TrimEnd('/').Split('/')[-1] } }
        foreach ($topic in $remote.Phone.Topic, $remote.Ntfy) { if ($topic) { $private["your ntfy topic ($(Split-Path (Split-Path $settings) -Leaf))"] = $topic } }
    }
    $private
}

# Returns the kinds of private data in these bytes, never the values.
function Find-PrivateData([byte[]]$content, $private) {
    # One character per byte, so text can be searched for in any file.
    $text = $latin.GetString($content)
    foreach ($kind in $private.Keys) {
        $value = $private[$kind]
        if (-not $value) { continue }
        foreach ($bytes in [Text.Encoding]::UTF8.GetBytes($value), [Text.Encoding]::Unicode.GetBytes($value)) {
            if ($text.IndexOf($latin.GetString($bytes), [StringComparison]::OrdinalIgnoreCase) -ge 0) { $kind; break }
        }
    }
    # Your name as a word of its own, also inside an example such as app-name-123. The account and its folder can have
    # different names. In pictures and programs only as UTF-16, the way .NET stores text, because a few bytes in a row
    # turn up there by chance.
    $binary = $text.IndexOf([char]0) -ge 0
    foreach ($name in @($env:USERNAME, (Split-Path $env:USERPROFILE -Leaf)) | Where-Object { $_.Length -ge 3 } | Select-Object -Unique) {
        $plain = [regex]::Escape($latin.GetString([Text.Encoding]::UTF8.GetBytes($name)))
        $wide = [regex]::Escape($latin.GetString([Text.Encoding]::Unicode.GetBytes($name)))
        if ((-not $binary -and $text -match "(?<![a-z0-9])$plain(?![a-z0-9])") -or $text -match "(?<![a-z0-9]\x00)$wide(?![a-z0-9]\x00)") { 'your Windows user name'; break }
    }
    if ($text -match 'webhooks/\d{17,}/[\w-]{40,}' -or $text.Replace("`0", '') -match 'webhooks/\d{17,}/[\w-]{40,}') { 'a Discord webhook' }
}
