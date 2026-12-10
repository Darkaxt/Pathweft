<#
.SYNOPSIS
  ACTIVITY-08 (issue #12) check, for a disposable Windows Sandbox guest only (run
  as System there). It starts Pathweft's activity recorder with a guest-local
  scratch profile, launches -Runs short PowerShell processes one after another
  (each about half a second, each tagged in its command line), lets the
  recorder write twice more, stops it and copies its store into the Work
  mapping, where the host counts the stored runs without a command line.
  Never run it on the owner's PC: it starts a recorder with kernel sessions.
  The last output line is one JSON object with the observations.
#>
param(
    [Parameter(Mandatory)][string]$App,
    [Parameter(Mandatory)][string]$Tag,
    [int]$Runs = 300,
    [string]$Dotnet = 'C:\Inputs\dotnet'
)
$ErrorActionPreference = 'Stop'
$work = 'C:\Coordinator\Work'
$profileDir = "C:\pw12-$Tag"
New-Item -ItemType Directory -Force -Path $profileDir | Out-Null
$env:DOTNET_ROOT = $Dotnet
$env:PATHWEFT_PROFILE = $profileDir
$r = [ordered]@{ tag = $Tag; runs = $Runs }
$recorder = Start-Process -FilePath (Join-Path $App 'Pathweft.exe') -ArgumentList '--activity-recorder' -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 8
$r.recorder_running = -not $recorder.HasExited
$r.first_run = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
for ($i = 1; $i -le $Runs; $i++) {
    Start-Process -FilePath "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList '-NoProfile', '-Command', "exit 0 # pw12-$Tag-$i" -Wait -WindowStyle Hidden
}
$r.last_run = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
# Two more 30-second writes, so every run has been written.
Start-Sleep -Seconds 70
$r.recorder_running_at_end = -not $recorder.HasExited
if (-not $recorder.HasExited) { Stop-Process -Id $recorder.Id -Force }
$recorder.WaitForExit(10000) | Out-Null
$out = Join-Path $work "activity-$Tag"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$store = Get-ChildItem -LiteralPath $profileDir -Recurse -Filter 'activity.sqlite*' -ErrorAction SilentlyContinue
foreach ($f in $store) { Copy-Item -LiteralPath $f.FullName -Destination $out -Force }
$r.store = @($store | ForEach-Object { $_.FullName })
$json = $r | ConvertTo-Json -Compress -Depth 4
$json | Set-Content -LiteralPath (Join-Path $work "activity-$Tag.json") -Encoding UTF8
$json
