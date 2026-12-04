<#
.SYNOPSIS
  NET-02 measurement: start or stop the ETW trace session used to measure Windows
  network accounting (docs/NETWORK-MONITOR.md, NET-02). Requires administrator rights
  (run through the LLM Coordinator administrator broker). Writes only into -OutDir.
  Changes no firewall, WFP, DNS or adapter state.
#>
param(
    [Parameter(Mandatory)][ValidateSet('Start', 'Stop')][string]$Action,
    [Parameter(Mandatory)][string]$OutDir
)
$ErrorActionPreference = 'Stop'
$session = 'Pathweft-NET02'
$logman = Join-Path $env:WINDIR 'System32\logman.exe'
$etl = Join-Path $OutDir 'net02.etl'

if ($Action -eq 'Start') {
    if (-not (Test-Path -LiteralPath $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }
    if (Test-Path -LiteralPath $etl) { throw "Refusing to overwrite $etl" }
    & $logman query $session -ets *> $null
    if ($LASTEXITCODE -eq 0) { throw "Session $session already exists" }
    # Provider, keywords, level. Kernel-Network 0x30 = IPv4 + IPv6; Kernel-Process 0x10 = process;
    # DNS-Client all keywords, verbose.
    $pf = Join-Path $OutDir 'providers.txt'
    @(
        '"Microsoft-Windows-Kernel-Network" 0x30 0x5'
        '"Microsoft-Windows-Kernel-Process" 0x10 0x5'
        '"Microsoft-Windows-DNS-Client" 0xFFFFFFFFFFFFFFFF 0x5'
    ) | Set-Content -LiteralPath $pf -Encoding ascii
    & $logman start $session -ets -o $etl -pf $pf -bs 1024 -nb 64 512 -mode sequential
    if ($LASTEXITCODE -ne 0) { throw "logman start failed: $LASTEXITCODE" }
    & $logman query $session -ets
    "started $([DateTime]::UtcNow.ToString('o'))"
}
else {
    $q = & $logman query $session -ets 2>&1
    $q | Set-Content -LiteralPath (Join-Path $OutDir 'session-before-stop.txt') -Encoding utf8
    $q
    & $logman stop $session -ets
    if ($LASTEXITCODE -ne 0) { throw "logman stop failed: $LASTEXITCODE" }
    "stopped $([DateTime]::UtcNow.ToString('o'))"
    Get-Item -LiteralPath $etl | Select-Object FullName, Length
}
