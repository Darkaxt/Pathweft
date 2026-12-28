<#
.SYNOPSIS
  NET1 installed-service check (run elevated through the administrator broker,
  one approval per action).

  -Action Check     in one run (an existing installation is stopped first, so
                    step 2 is then an update to a changed module):
                    1. copies -Exe into -InstallDir (under Program Files, where the
                       service insists on running from) and verifies its SHA-256;
                    2. "pathweft-netd install": LocalSystem service PathweftNetwork,
                       automatic start, restart on failure; data in
                       %ProgramData%\Pathweft\services\network; the pipe ACL gets
                       the installing user's SID;
                    3. crash restart: ends the service process and waits for the
                       service control manager's restart (5 s delay);
                    4. update with an unchanged module: "install" again from the
                       same copy; the service stops, keeps data and configuration,
                       and starts again.
                    After each step the service's health is read through its pipe.
                    The service stays installed and running.
  -Action Uninstall "uninstall --purge" (service and its data removed), then
                    deletes -InstallDir. NEVER on a PC with Pathweft installed:
                    the service has the same name there, so this would remove the
                    released service and its recorded history.

  No firewall, DNS or network setting is changed by any action.
  The last output line is one JSON object with the observations.
#>
param(
    [Parameter(Mandatory)][ValidateSet('Check','Uninstall')][string]$Action,
    [string]$Exe,
    [string]$InstallDir = 'C:\Program Files\Pathweft-NET1-check'
)
$ErrorActionPreference = 'Stop'
$name = 'PathweftNetwork'
$target = Join-Path $InstallDir 'pathweft-netd.exe'
if (-not $InstallDir.StartsWith($env:ProgramFiles + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "InstallDir must be under $env:ProgramFiles" }

function ServiceState {
    $s = Get-CimInstance Win32_Service -Filter "Name='$name'"
    if (-not $s) { return [ordered]@{ installed = $false } }
    [ordered]@{ installed = $true; state = $s.State; pid = [int]$s.ProcessId; start = $s.StartMode; account = $s.StartName; path = $s.PathName }
}
function WaitRunning([int]$seconds, [int]$notPid = 0) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $s = ServiceState
        if ($s.installed -and $s.state -eq 'Running' -and $s.pid -ne 0 -and $s.pid -ne $notPid) { return $s }
        Start-Sleep -Milliseconds 500
    }
    ServiceState
}
function Netd([string[]]$arguments) {
    $o = & $target @arguments 2>&1 | Out-String
    [ordered]@{ exit = $LASTEXITCODE; output = $o.Trim() }
}
# The pipe may need a moment after the service reports Running.
function Health {
    for ($i = 0; $i -lt 20; $i++) {
        $o = & $target query '{"v":1,"op":"health"}' 2>&1 | Out-String
        if ($LASTEXITCODE -eq 0) { return ($o.Trim() | ConvertFrom-Json) }
        Start-Sleep -Milliseconds 500
    }
    [ordered]@{ ok = $false; error = $o.Trim() }
}

$result = [ordered]@{ action = $Action; before = (ServiceState) }
switch ($Action) {
    'Check' {
        if (-not $Exe) { throw '-Exe is required' }
        $source = (Get-FileHash -LiteralPath $Exe -Algorithm SHA256).Hash
        New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
        # Already installed: this is an update to a changed module. The running
        # service holds its exe open, so stop it before replacing the file.
        if ($result.before.installed -and (Test-Path -LiteralPath $target)) {
            $result.previous_sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
            $result.pre_stop = Netd @('stop')
            $result.pre_stop_state = ServiceState
        }
        Copy-Item -LiteralPath $Exe -Destination $target -Force
        $copied = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
        if ($copied -ne $source) { throw "copy hash $copied differs from source $source" }
        $result.sha256 = $copied

        $result.install = Netd @('install')
        $result.installed = WaitRunning 30
        $result.installed_health = Health

        Start-Sleep -Seconds 20   # some traffic recorded before the crash
        $crashPid = $result.installed.pid
        $t0 = [DateTime]::UtcNow
        Stop-Process -Id $crashPid -Force
        $result.crash_restarted = WaitRunning 60 $crashPid
        $result.crash_restart_s = [Math]::Round(([DateTime]::UtcNow - $t0).TotalSeconds, 1)
        $result.crash_health = Health

        $updatePid = $result.crash_restarted.pid
        $result.update_sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
        $result.update = Netd @('install')
        $result.updated = WaitRunning 30 $updatePid
        $result.update_health = Health
        $result.data_dir = (Get-ChildItem -LiteralPath (Join-Path $env:ProgramData 'Pathweft\services\network') | Select-Object Name, Length)
    }
    'Uninstall' {
        $result.uninstall = Netd @('uninstall', '--purge')
        $result.after = ServiceState
        Remove-Item -LiteralPath $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
        $result.install_dir_removed = -not (Test-Path -LiteralPath $InstallDir)
        $result.data_dir_removed = -not (Test-Path -LiteralPath (Join-Path $env:ProgramData 'Pathweft\services\network'))
    }
}
$result | ConvertTo-Json -Compress -Depth 6
