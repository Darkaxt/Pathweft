<#
.SYNOPSIS
  NET-09 footprint: samples CPU and memory of the Pathweft network service
  (pathweft-netd) and of the network monitor it is compared with (process names
  given in -Compare) over the same window through Windows performance counters
  (readable as the normal user). Appends one JSON line to -Log and prints it.

  Criterion (owner, 2026-12-03): the service must use the same or less RAM and CPU
  than the compared monitor; more is a failure. Compared: average and peak CPU %
  (of one core) over the window, and the largest private bytes and working set
  seen. "compare" sums all -Compare processes; "compare_service" is the one named
  by -CompareService alone.
#>
param(
    [int]$Seconds = 600,
    [int]$Interval = 10,
    [Parameter(Mandatory)][string[]]$Compare,
    [Parameter(Mandatory)][string]$CompareService,
    [Parameter(Mandatory)][string]$Log
)
$ErrorActionPreference = 'Stop'
# pwsh -File passes "a,b,c" as one string: split it.
$Compare = @($Compare | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
$CompareService = $CompareService.ToLowerInvariant()
$groups = [ordered]@{ service = @('pathweft-netd'); compare = $Compare; compare_service = @($CompareService) }
$names = @('pathweft-netd') + $Compare | Select-Object -Unique
$counters = foreach ($n in $names) { foreach ($c in '% Processor Time', 'Private Bytes', 'Working Set') { "\Process($n)\$c" } }
$samples = Get-Counter -Counter $counters -SampleInterval $Interval -MaxSamples ([Math]::Max(2, [int]($Seconds / $Interval))) -ErrorAction SilentlyContinue

# Per sample: per process name, cpu % / private / working set (instances #1.. summed).
$rows = foreach ($s in $samples) {
    $p = @{}
    foreach ($v in $s.CounterSamples) {
        if ($v.Path -notmatch '\\process\(([^)#]+)(#\d+)?\)\\(.+)$') { continue }
        $n = $Matches[1].ToLowerInvariant(); $k = $Matches[3]
        if (-not $p[$n]) { $p[$n] = @{ cpu = 0.0; priv = 0.0; ws = 0.0 } }
        switch ($k) { '% processor time' { $p[$n].cpu += $v.CookedValue } 'private bytes' { $p[$n].priv += $v.CookedValue } 'working set' { $p[$n].ws += $v.CookedValue } }
    }
    $p
}
$rows = @($rows | Select-Object -Skip 1)   # the first sample has no CPU interval
$result = [ordered]@{ t = [DateTime]::UtcNow.ToString('o'); seconds = $Seconds; samples = $rows.Count }
foreach ($g in $groups.Keys) {
    $cpu = foreach ($r in $rows) { ($groups[$g] | ForEach-Object { if ($r[$_]) { $r[$_].cpu } else { 0 } } | Measure-Object -Sum).Sum }
    $priv = foreach ($r in $rows) { ($groups[$g] | ForEach-Object { if ($r[$_]) { $r[$_].priv } else { 0 } } | Measure-Object -Sum).Sum }
    $ws = foreach ($r in $rows) { ($groups[$g] | ForEach-Object { if ($r[$_]) { $r[$_].ws } else { 0 } } | Measure-Object -Sum).Sum }
    $present = @($rows | Where-Object { $r = $_; $groups[$g] | Where-Object { $r[$_] } }).Count
    $result[$g] = [ordered]@{
        present_samples = $present
        cpu_avg = [Math]::Round((($cpu | Measure-Object -Average).Average), 3)
        cpu_max = [Math]::Round((($cpu | Measure-Object -Maximum).Maximum), 3)
        private_mb_max = [Math]::Round((($priv | Measure-Object -Maximum).Maximum) / 1MB, 1)
        working_set_mb_max = [Math]::Round((($ws | Measure-Object -Maximum).Maximum) / 1MB, 1)
    }
}
$s = $result.service; $cmp = $result.compare
$result.compare_running = $cmp.present_samples -gt 0
$result.service_running = $s.present_samples -eq $rows.Count
$result.failed = @(
    if (-not $result.service_running) { 'service not running for the whole window' }
    if ($result.compare_running) {
        if ($s.cpu_avg -gt $cmp.cpu_avg) { "cpu_avg $($s.cpu_avg) > compared $($cmp.cpu_avg)" }
        if ($s.private_mb_max -gt $cmp.private_mb_max) { "private $($s.private_mb_max) MB > compared $($cmp.private_mb_max) MB" }
        if ($s.working_set_mb_max -gt $cmp.working_set_mb_max) { "working set $($s.working_set_mb_max) MB > compared $($cmp.working_set_mb_max) MB" }
    }
)
$line = $result | ConvertTo-Json -Compress -Depth 4
Add-Content -LiteralPath $Log -Value $line -Encoding utf8
$line
