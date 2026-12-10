<#
.SYNOPSIS
  NET-70 (issue #30) check, for a disposable Windows Sandbox guest only (run as
  System there). Never run it on the owner's PC: it installs, stops and starts
  the network service.

  1. copies -Exe into -InstallDir and runs "pathweft-netd install";
  2. waits for the service, lets it record, then stops it with the service
     control manager, waits -PauseSeconds and starts it again;
  3. reads the gaps through the service's pipe and reports the service_stopped
     gap beside the times seen here: the stop request, the service reported
     Stopped, the start request and the service reported Running.
  Expected: one service_stopped gap that starts within a second of the stop
  request (the session stopping, not the end of the final flush) and ends no
  earlier than the start request.
  4. "uninstall --purge" and removes -InstallDir.
  The last output line is one JSON object with the observations.
#>
param(
    [Parameter(Mandatory)][string]$Exe,
    [int]$PauseSeconds = 4,
    [string]$InstallDir = 'C:\Program Files\Pathweft-NET70-check'
)
$ErrorActionPreference = 'Stop'
$name = 'PathweftNetwork'
$target = Join-Path $InstallDir 'pathweft-netd.exe'
function Unix { [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() / 1000.0 }
function State { (Get-Service -Name $name -ErrorAction SilentlyContinue).Status }
function WaitFor([string]$state, [int]$seconds) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    while ([DateTime]::UtcNow -lt $deadline) { if ("$(State)" -eq $state) { return $true }; Start-Sleep -Milliseconds 100 }
    $false
}
function Query([string]$json) {
    # Windows PowerShell 5.1 drops the quotes inside a native argument, so the JSON is escaped by hand.
    for ($i = 0; $i -lt 40; $i++) {
        $psi = New-Object System.Diagnostics.ProcessStartInfo $target
        $psi.Arguments = "query `"$($json.Replace('"', '\"'))`""
        $psi.UseShellExecute = $false; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        $o = $p.StandardOutput.ReadToEnd() + $p.StandardError.ReadToEnd(); $p.WaitForExit()
        if ($p.ExitCode -eq 0) { return ($o.Trim() | ConvertFrom-Json) }
        Start-Sleep -Milliseconds 500
    }
    [ordered]@{ ok = $false; error = $o.Trim() }
}

$r = [ordered]@{}
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -LiteralPath $Exe -Destination $target -Force
$r.sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
$r.install = (& $target install 2>&1 | Out-String).Trim()
$r.running = WaitFor 'Running' 30
$r.health = Query '{"v":1,"op":"health"}'
Start-Sleep -Seconds 10
$r.stop_requested = Unix
Stop-Service -Name $name
$r.stopped = WaitFor 'Stopped' 60
$r.stopped_at = Unix
Start-Sleep -Seconds $PauseSeconds
$r.start_requested = Unix
Start-Service -Name $name
$r.restarted = WaitFor 'Running' 60
$r.running_at = Unix
$null = Query '{"v":1,"op":"health"}'
$from = [int][Math]::Floor($r.stop_requested) - 60
$to = [int][Math]::Ceiling($r.running_at) + 60
$g = Query ('{"v":1,"op":"gaps","start":' + $from + ',"end":' + $to + '}')
$r.gaps = $g.gaps
$stopped = @($g.gaps | Where-Object { $_[2] -eq 'service_stopped' })
$r.service_stopped = $stopped.Count
if ($stopped.Count -eq 1) {
    $gs = [DateTimeOffset]::Parse($stopped[0][0]).ToUnixTimeSeconds()
    $ge = [DateTimeOffset]::Parse($stopped[0][1]).ToUnixTimeSeconds()
    $r.gap_start = $gs; $r.gap_end = $ge
    # Whole seconds: the gap starts when the session stopped, within a second of the stop request (before the
    # final flush), and ends no earlier than the start request.
    $r.covers = ($gs -le [Math]::Floor($r.stop_requested) + 1) -and ($ge -ge [Math]::Floor($r.start_requested))
}
$r.uninstall = (& $target uninstall --purge 2>&1 | Out-String).Trim()
Remove-Item -LiteralPath $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
$r | ConvertTo-Json -Compress -Depth 6
