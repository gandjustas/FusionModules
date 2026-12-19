#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Runs every `dotnet run` command the samples' READMEs show, as written, and requests what each says it serves.

.DESCRIPTION
    A sample's README is the first thing a newcomer copies, and nothing else runs it: the build and
    the tests start the hosts their own way. When the host began to multi-target, `dotnet run
    --launch-profile WeatherOnly` stopped working for everybody, and every check here stayed green.

    For each fenced bash block of samples/*/README.md: a `cd <dir>` sets where the next commands
    run, and each `dotnet run … --launch-profile <name>` is started verbatim from there. The address
    is the profile's applicationUrl in that project's launchSettings.json. Once the host answers,
    every path its comment names — `# / and /weather` — is requested with GET and has to be served:
    neither 404 nor a server error. A path with a route parameter, or one marked POST, is skipped.
    The host is stopped before the next command, since the profiles of a sample share their port.

.PARAMETER Path
    Repository root. Defaults to the parent of this script.

.PARAMETER StartupTimeoutSeconds
    How long a host has to answer its first request, build included.
#>
[CmdletBinding()]
param(
    [string] $Path = (Join-Path $PSScriptRoot '..'),
    [int] $StartupTimeoutSeconds = 180
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path $Path).Path
$failures = [System.Collections.Generic.List[string]]::new()
$client = [System.Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds(10)

function Get-Status([string] $url) {
    try {
        $response = $client.GetAsync($url).GetAwaiter().GetResult()
        return [int]$response.StatusCode
    }
    catch {
        return $null
    }
}

function Stop-Tree([System.Diagnostics.Process] $process) {
    if (-not $process.HasExited) {
        $process.Kill($true)
        $process.WaitForExit()
    }
}

foreach ($readme in Get-ChildItem -Path (Join-Path $root 'samples') -Filter README.md -Recurse -Depth 1 -File) {
    $sample = $readme.Directory.FullName
    $lines = Get-Content -LiteralPath $readme.FullName
    $inBash = $false
    $directory = $sample
    foreach ($line in $lines) {
        if ($line -match '^```bash\s*$') { $inBash = $true; $directory = $sample; continue }
        if ($line -match '^```') { $inBash = $false; continue }
        if (-not $inBash) { continue }

        if ($line -match '^\s*cd\s+(\S+)') {
            $directory = Join-Path $directory $Matches[1]
            continue
        }

        if ($line -notmatch '^\s*(?<command>dotnet run\b[^#]*?--launch-profile\s+(?<profile>\S+)[^#]*?)\s*(#\s*(?<comment>.*))?$') { continue }
        $command = $Matches['command'].Trim()
        $profile = $Matches['profile']
        $comment = if ($Matches.ContainsKey('comment')) { $Matches['comment'] } else { '' }
        $where = "$([IO.Path]::GetRelativePath($root, $readme.FullName)): $command"

        $settings = Join-Path $directory 'Properties/launchSettings.json'
        if (-not (Test-Path $settings)) { $failures.Add("$where — no launchSettings.json in $directory"); continue }
        $profiles = (Get-Content -Raw $settings | ConvertFrom-Json).profiles
        if (-not ($profiles.PSObject.Properties.Name -contains $profile)) { $failures.Add("$where — no profile '$profile' in $settings"); continue }
        $url = ($profiles.$profile.applicationUrl -split ';' | Where-Object { $_ -like 'http://*' } | Select-Object -First 1)
        if (-not $url) { $url = ($profiles.$profile.applicationUrl -split ';')[0] }
        $url = $url.TrimEnd('/')

        Write-Host "> $where"
        $info = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
        foreach ($argument in ($command -split '\s+' | Select-Object -Skip 1)) { $info.ArgumentList.Add($argument) }
        $info.WorkingDirectory = $directory
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        $output = [System.Collections.Concurrent.ConcurrentQueue[string]]::new()
        $process = [System.Diagnostics.Process]::new()
        $process.StartInfo = $info
        $handler = { if ($null -ne $EventArgs.Data) { $Event.MessageData.Enqueue($EventArgs.Data) } }
        $outEvent = Register-ObjectEvent -InputObject $process -EventName OutputDataReceived -Action $handler -MessageData $output
        $errEvent = Register-ObjectEvent -InputObject $process -EventName ErrorDataReceived -Action $handler -MessageData $output
        [void]$process.Start()
        $process.BeginOutputReadLine()
        $process.BeginErrorReadLine()
        try {
            $deadline = [DateTime]::UtcNow.AddSeconds($StartupTimeoutSeconds)
            $answered = $false
            while ([DateTime]::UtcNow -lt $deadline -and -not $process.HasExited) {
                if ($null -ne (Get-Status "$url/")) { $answered = $true; break }
                Start-Sleep -Milliseconds 500
            }

            if (-not $answered) {
                $why = if ($process.HasExited) { "exited with $($process.ExitCode)" } else { "did not answer at $url in $StartupTimeoutSeconds s" }
                $failures.Add("$where — $why`n    " + (($output.ToArray() | Select-Object -Last 15) -join "`n    "))
                continue
            }

            $paths = [regex]::Matches($comment, '(?<method>\b(?:GET|POST|PUT|DELETE)\s+)?(?<path>/[^\s,()]*)') |
                Where-Object { -not $_.Groups['method'].Success -or $_.Groups['method'].Value.Trim() -eq 'GET' } |
                ForEach-Object { $_.Groups['path'].Value } |
                Where-Object { $_ -notmatch '[{}]' }
            foreach ($path in $paths) {
                $status = Get-Status "$url$path"
                if ($null -eq $status -or $status -eq 404 -or $status -ge 500) {
                    $failures.Add("$where — GET $path answered $(if ($null -eq $status) { 'nothing' } else { $status })")
                }
                else {
                    Write-Host "    GET $path $status"
                }
            }
        }
        finally {
            Stop-Tree $process
            Unregister-Event -SourceIdentifier $outEvent.Name
            Unregister-Event -SourceIdentifier $errEvent.Name
        }
    }
}

if ($failures.Count -gt 0) {
    Write-Host "`n$($failures.Count) README command(s) failed:"
    $failures | ForEach-Object { Write-Host "  $_" }
    exit 1
}

Write-Host "`nEvery sample README command runs and serves what it says."
