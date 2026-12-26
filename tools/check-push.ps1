<#
.SYNOPSIS
    Stops a git push that contains something private to this PC.

.DESCRIPTION
    Looks through everything a push would make public: every new version of every file, not only the latest, plus file
    names, commit messages and commit email addresses. It looks for your Windows user name and folder, the PC name, your
    saved Discord webhook and ntfy topic, and any other Discord webhook. It says what kind of thing it found and where,
    never the value. It can't read what a picture or video shows, so look at those yourself.

    -Install copies the check into this clone's own .git folder, so checking out someone else's branch can't change it.
    Run it again after changing this file or private-data.ps1.

.EXAMPLE
    .\tools\check-push.ps1 -Install
#>
[CmdletBinding()]
param([switch]$Install, [string]$Remote = 'origin')

$ErrorActionPreference = 'Stop'

if ($Install) {
    $common = git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir
    if ($LASTEXITCODE -ne 0) { throw 'This is not a git repository.' }
    $hooks = Join-Path $common 'hooks'
    $hook = Join-Path $hooks 'pre-push'
    if ((Test-Path $hook) -and -not (Select-String -LiteralPath $hook -Pattern 'check-push.ps1' -SimpleMatch -Quiet)) { throw "There is already another pre-push hook: $hook" }
    New-Item -ItemType Directory -Force $hooks | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'check-push.ps1'), (Join-Path $PSScriptRoot 'private-data.ps1') $hooks -Force
    [IO.File]::WriteAllText($hook, "#!/bin/sh`nexec powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"`$(dirname `"`$0`")/check-push.ps1`" -Remote `"`$1`"`n")
    Write-Host 'Installed. Every push from this clone is now checked first.' -ForegroundColor Green
    return
}

try {
    . (Join-Path $PSScriptRoot 'private-data.ps1')
    $private = Get-PrivateValues (Get-Location).Path
    $found = New-Object Collections.Generic.List[string]
    $objects = [ordered]@{}
    # git gives one line per branch or tag: local name, local commit, remote name, remote commit.
    while ($line = [Console]::In.ReadLine()) {
        $localRef, $commit, $remoteRef, $null = $line -split ' '
        if ($commit -match '^0+$') { continue }
        foreach ($kind in Find-PrivateData $latin.GetBytes($remoteRef) $private) { $found.Add("$kind in the name of a branch or tag") }
        $new = git -c core.quotePath=false rev-list --objects $commit --not "--remotes=$Remote"
        if ($LASTEXITCODE -ne 0) { throw 'Could not list what would be pushed.' }
        foreach ($entry in $new) { $id, $path = $entry -split ' ', 2; if (-not $objects.Contains($id)) { $objects[$id] = $path } }
        # rev-list leaves out a tag that points at a commit already on GitHub.
        if (-not $objects.Contains($commit)) { $objects[$commit] = $localRef }
    }

    if ($objects.Count) {
        $start = New-Object Diagnostics.ProcessStartInfo 'git', 'cat-file --batch'
        $start.UseShellExecute = $false
        $start.RedirectStandardInput = $start.RedirectStandardOutput = $true
        $start.WorkingDirectory = (Get-Location).Path
        $git = [Diagnostics.Process]::Start($start)
        $out = $git.StandardOutput.BaseStream
        foreach ($id in $objects.Keys) {
            $ask = [Text.Encoding]::ASCII.GetBytes("$id`n")
            $git.StandardInput.BaseStream.Write($ask, 0, $ask.Length)
            $git.StandardInput.BaseStream.Flush()
            $header = ''
            while (($b = $out.ReadByte()) -ne 10) { if ($b -lt 0) { throw 'git stopped answering.' }; $header += [char]$b }
            $null, $type, $size = $header -split ' '
            if ($type -notin 'blob', 'commit', 'tag', 'tree') { throw "Could not read $id." }
            $content = New-Object byte[] ([int]$size + 1)
            for ($at = 0; $at -lt $content.Length; $at += $read) {
                $read = $out.Read($content, $at, $content.Length - $at)
                if ($read -le 0) { throw 'git stopped answering.' }
            }
            $where = if ($type -eq 'blob') { $objects[$id] } else { "$type $($id.Substring(0, 8))" }
            if ($type -ne 'tree') {
                [Array]::Resize([ref]$content, [int]$size)
                foreach ($kind in Find-PrivateData $content $private) { $found.Add("$kind in $where") }
            }
            if ($objects[$id] -and $type -in 'blob', 'tree') {
                foreach ($kind in Find-PrivateData ([Text.Encoding]::UTF8.GetBytes($objects[$id])) $private) { $found.Add("$kind in the name of a file ($($id.Substring(0, 8)))") }
            }
            if ($type -in 'commit', 'tag' -and ($latin.GetString($content) -split "`n`n", 2)[0] -match '(?m)^(author|committer|tagger) .*<(?![^>]*@users\.noreply\.github\.com>|noreply@github\.com>)') {
                $found.Add("an email address that isn't GitHub's no-reply one in $where")
            }
        }
        $git.StandardInput.Close()
        $git.WaitForExit()
    }
    if ($found.Count) {
        [Console]::Error.WriteLine("Not pushing. Found:`n  $(($found | Select-Object -Unique) -join "`n  ")`nRemove it from the commits too, not only from the latest version.")
        exit 1
    }
    Write-Host "Private data check: clean ($($objects.Count) new objects)."
}
catch {
    [Console]::Error.WriteLine("Not pushing, because the private data check failed: $_")
    exit 1
}
