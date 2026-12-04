<#
.SYNOPSIS
  NET1 live check: run pathweft-netd in console mode (elevated: it starts its
  own ETW session "Pathweft-Network-Console"), generate the NET-02 controlled
  traffic, query the console's pipe, then let the console stop and flush.

  Changes nothing outside -WorkDir: no service is installed, no firewall or
  network setting is touched. The ETW session is stopped by the console on exit.
#>
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$WorkDir,
    [int]$Seconds = 150
)
$ErrorActionPreference = 'Stop'
$data = Join-Path $WorkDir 'data'
$out = Join-Path $WorkDir 'out'
$traffic = Join-Path $WorkDir 'traffic'
New-Item -ItemType Directory -Force -Path $data, $out, $traffic | Out-Null
$pipe = 'Pathweft.Network.Console.v1'

function Query([string]$name, [string]$json) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    $psi.Arguments = "query --pipe $pipe `"$($json.Replace('"', '\"'))`""
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    $o = $p.StandardOutput.ReadToEnd()
    $e = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    Set-Content -LiteralPath (Join-Path $out "$name.json") -Value $o -Encoding utf8
    "{0,-10} exit {1} {2} bytes {3}" -f $name, $p.ExitCode, $o.Length, $e.Trim()
}

$start = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$console = Start-Process -FilePath $Exe -ArgumentList @('console', '--data-dir', "`"$data`"", '--exit-after', "$Seconds") `
    -RedirectStandardError (Join-Path $out 'console.log') -RedirectStandardOutput (Join-Path $out 'console.out') -NoNewWindow -PassThru
$null = $console.Handle   # keeps ExitCode readable after exit
"console pid $($console.Id)"

# Ready when the pipe answers.
$ready = $false
for ($i = 0; $i -lt 60 -and -not $console.HasExited; $i++) {
    if ((Query 'ready' '{"op":"health"}') -match 'exit 0') { $ready = $true; break }
    Start-Sleep -Milliseconds 500
}
if (-not $ready) {
    "console not ready (exited: $($console.HasExited))"
    Get-Content -LiteralPath (Join-Path $out 'console.log') -ErrorAction SilentlyContinue
    if (-not $console.HasExited) { $console.WaitForExit() }
    exit 2
}
"ready after $([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() - $start) s"

& (Join-Path $PSScriptRoot 'Net02-Traffic.ps1') -OutDir $traffic | Out-String -Width 200
Start-Sleep -Seconds 6   # writer interval 2 s + settle 3 s

$now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
Query 'health' '{"op":"health"}'
Query 'apps' '{"op":"apps"}'
Query 'live' '{"op":"live","seconds":60}'
Query 'usage' ('{"op":"usage","start":' + $start + ',"end":' + ($now + 1) + '}')
Query 'rows' '{"op":"rows","cursor":0,"limit":10000}'
Query 'gaps' ('{"op":"gaps","start":' + ($start - 86400) + ',"end":' + ($now + 1) + '}')
Query 'hosts' ('{"op":"hosts","start":' + $start + ',"end":' + ($now + 1) + '}')
Query 'badop' '{"op":"nope"}'

$console.WaitForExit()
"console exit $($console.ExitCode)"
$after = logman query -ets 2>&1 | Select-String 'Pathweft-Network-Console'
"ETW session after exit: $(if ($after) { 'STILL PRESENT' } else { 'gone' })"
Get-Content -LiteralPath (Join-Path $out 'console.log') -Tail 40
