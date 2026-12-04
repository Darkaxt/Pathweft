<#
.SYNOPSIS
  NET-02 measurement: read net02.etl and tests.json from -OutDir and report what
  Windows ETW counts (docs/NETWORK-MONITOR.md, NET-02). Read-only on its inputs;
  writes analysis.json and analysis.md into -OutDir. Streams the trace; keeps only
  aggregates and the events inside test windows.
#>
param([Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference = 'Stop'
$etl = Join-Path $OutDir 'net02.etl'
$meta = Get-Content -LiteralPath (Join-Path $OutDir 'tests.json') -Raw | ConvertFrom-Json

$local = @{}
foreach ($a in @($meta.AdaptersBefore)) { foreach ($ip in @($a.Addresses)) { $local[($ip -replace '%.*$', '')] = $a.Description } }
$pidName = @{}; foreach ($p in @($meta.Processes)) { $pidName[[int]$p.Id] = $p.Name }
$svcByPid = @{}; foreach ($s in @($meta.Services)) { $svcByPid[[int]$s.Pid] += @($s.Name) }
$dnscachePid = (@($meta.Services) | Where-Object Name -eq 'Dnscache' | Select-Object -First 1).Pid
$tsPids = @(@($meta.Processes) | Where-Object Name -eq 'tailscaled' | ForEach-Object { [int]$_.Id })

function Get-AddrClass([string]$ip) {
    if (-not $ip) { return 'none' }
    if ($ip -like '127.*' -or $ip -eq '::1') { return 'loopback' }
    $a = $null
    if (-not [System.Net.IPAddress]::TryParse($ip, [ref]$a)) { return 'unparsed' }
    $b = $a.GetAddressBytes()
    if ($b.Length -eq 4) {
        if ($b[0] -eq 100 -and $b[1] -ge 64 -and $b[1] -le 127) { return 'tailscale' }
        if ($b[0] -eq 10 -or ($b[0] -eq 172 -and $b[1] -ge 16 -and $b[1] -le 31) -or ($b[0] -eq 192 -and $b[1] -eq 168) -or ($b[0] -eq 169 -and $b[1] -eq 254)) { return 'private' }
        return 'internet'
    }
    if ($ip -like 'fd7a:115c:a1e0:*') { return 'tailscale' }
    if ($ip -like 'fe80:*' -or $ip -like 'fd*' -or $ip -like 'fc*') { return 'private' }
    return 'internet'
}

$windows = foreach ($t in @($meta.Tests)) {
    [pscustomobject]@{ Name = $t.Name; S = [DateTime]::Parse($t.Start).ToUniversalTime(); E = [DateTime]::Parse($t.End).ToUniversalTime().AddSeconds(1); Pid = [int]$t.Pid; Test = $t }
}
$first = ($windows | Sort-Object S | Select-Object -First 1).S
$last = ($windows | Sort-Object E | Select-Object -Last 1).E

$idCount = @{}                 # provider/id -> count
$netAgg = @{}                  # id|pid|remoteClass -> [count, bytes]
$recvDir = @{}                 # id -> @{daddrLocal; saddrLocal; neither}
$perTest = @{}                 # test -> id|pid|class -> [count, bytes]
$dnsInWindows = [System.Collections.Generic.List[object]]::new()
$dns3020 = @{ total = 0; headerIsDnscache = 0; headerOther = 0; clientPidField = 0; clientPidEqualsHeader = 0 }
$total = 0; $span = @($null, $null)

function Find-Test($t) {
    if ($t -lt $first -or $t -gt $last) { return $null }
    foreach ($w in $windows) { if ($t -ge $w.S -and $t -le $w.E) { return $w } }
    return $null
}
function To-Ip($v) {
    if ($v -is [byte[]]) { return ([System.Net.IPAddress]::new($v)).ToString() }
    return ([System.Net.IPAddress]::new([long]$v)).ToString()
}
function Count($key) { $script:idCount[$key] = 1 + [int]$script:idCount[$key]; $script:total++ }
function Span($t) { if (-not $script:span[0] -or $t -lt $script:span[0]) { $script:span[0] = $t }; if (-not $script:span[1] -or $t -gt $script:span[1]) { $script:span[1] = $t } }

# Kernel-Network: fields read by position (PID, size, daddr, saddr, dport, sport); IPv4
# addresses are UInt32, IPv6 byte[16].
Get-WinEvent -Path $etl -Oldest -FilterXPath "*[System[Provider[@Name='Microsoft-Windows-Kernel-Network']]]" | ForEach-Object {
    $e = $_; $id = "$($e.Id)"
    Count "Microsoft-Windows-Kernel-Network/$id"
    $t = $e.TimeCreated.ToUniversalTime(); Span $t
    $pr = $e.Properties
    $procId = [int]$pr[0].Value; $size = [long]$pr[1].Value
    $da = To-Ip $pr[2].Value; $sa = To-Ip $pr[3].Value
    $dLocal = $local.ContainsKey($da) -or (Get-AddrClass $da) -eq 'loopback'
    $sLocal = $local.ContainsKey($sa) -or (Get-AddrClass $sa) -eq 'loopback'
    $remote = if ($dLocal -and -not $sLocal) { $sa } else { $da }
    $rc = Get-AddrClass $remote
    $k = "$id|$procId|$rc"
    if (-not $netAgg[$k]) { $netAgg[$k] = [long[]]@(0, 0) }
    $netAgg[$k][0]++; $netAgg[$k][1] += $size
    if (-not $recvDir[$id]) { $recvDir[$id] = @{ daddrLocal = 0; saddrLocal = 0; both = 0; neither = 0 } }
    if ($dLocal -and $sLocal) { $recvDir[$id].both++ } elseif ($dLocal) { $recvDir[$id].daddrLocal++ } elseif ($sLocal) { $recvDir[$id].saddrLocal++ } else { $recvDir[$id].neither++ }
    $test = Find-Test $t
    if ($test) {
        if (-not $perTest[$test.Name]) { $perTest[$test.Name] = @{} }
        $pt = $perTest[$test.Name]
        if (-not $pt[$k]) { $pt[$k] = [long[]]@(0, 0) }
        $pt[$k][0]++; $pt[$k][1] += $size
    }
}

Get-WinEvent -Path $etl -Oldest -FilterXPath "*[System[Provider[@Name='Microsoft-Windows-Kernel-Process']]]" | ForEach-Object {
    Count "Microsoft-Windows-Kernel-Process/$($_.Id)"; Span $_.TimeCreated.ToUniversalTime()
}

Get-WinEvent -Path $etl -Oldest -FilterXPath "*[System[Provider[@Name='Microsoft-Windows-DNS-Client']]]" | ForEach-Object {
    $e = $_; Count "Microsoft-Windows-DNS-Client/$($e.Id)"
    $t = $e.TimeCreated.ToUniversalTime(); Span $t
    $test = Find-Test $t
    if ($e.Id -ne 3020 -and -not $test) { return }
    $x = [xml]$e.ToXml(); $d = [ordered]@{}
    foreach ($n in $x.Event.EventData.Data) { $d[$n.Name] = $n.'#text' }
    if ($e.Id -eq 3020) {
        $dns3020.total++
        if ($e.ProcessId -eq $dnscachePid) { $dns3020.headerIsDnscache++ } else { $dns3020.headerOther++ }
        if ($d.Contains('ClientPID')) { $dns3020.clientPidField++; if ([int]$d['ClientPID'] -eq $e.ProcessId) { $dns3020.clientPidEqualsHeader++ } }
    }
    if ($test -and $dnsInWindows.Count -lt 400) {
        $dnsInWindows.Add([pscustomobject]@{ Test = $test.Name; Id = $e.Id; HeaderPid = $e.ProcessId; Data = $d })
    }
}

function Rows($agg) {
    $agg.GetEnumerator() | ForEach-Object {
        $p = $_.Key.Split('|')
        [pscustomobject]@{ Id = [int]$p[0]; Pid = [int]$p[1]; Name = $pidName[[int]$p[1]]; Services = ($svcByPid[[int]$p[1]] -join ','); Remote = $p[2]; Count = $_.Value[0]; Bytes = $_.Value[1] }
    } | Sort-Object Bytes -Descending
}

$adapterDelta = foreach ($b in @($meta.AdaptersBefore)) {
    $a = @($meta.AdaptersAfter) | Where-Object Id -eq $b.Id | Select-Object -First 1
    if ($a) { [pscustomobject]@{ Description = $b.Description; Type = $b.Type; Recv = $a.BytesReceived - $b.BytesReceived; Sent = $a.BytesSent - $b.BytesSent } }
}

$result = [pscustomobject]@{
    TraceEvents = $total; TraceStart = $span[0]; TraceEnd = $span[1]
    EventCounts = $idCount; DnscachePid = $dnscachePid; TailscaledPids = $tsPids
    Dns3020 = $dns3020; ReceiveAddressDirection = $recvDir
    Tests = foreach ($w in $windows) { [pscustomobject]@{ Name = $w.Name; Pid = $w.Pid; Expected = $w.Test.Expected; Extra = $w.Test.Extra; Observed = @(if ($perTest[$w.Name]) { Rows $perTest[$w.Name] }) } }
    WholeTraceTop = @(Rows $netAgg | Select-Object -First 60)
    Pid4 = @(Rows $netAgg | Where-Object Pid -eq 4)
    AdapterDelta = $adapterDelta
    DnsEventsInTestWindows = $dnsInWindows
}
$result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutDir 'analysis.json') -Encoding utf8

$md = [System.Text.StringBuilder]::new()
[void]$md.AppendLine("Trace events: $total ($($span[0].ToString('o')) .. $($span[1].ToString('o')))")
[void]$md.AppendLine("`nEvent counts:"); $idCount.GetEnumerator() | Sort-Object Name | ForEach-Object { [void]$md.AppendLine("  $($_.Name): $($_.Value)") }
[void]$md.AppendLine("`nDNS 3020: $($dns3020 | ConvertTo-Json -Compress) (Dnscache PID $dnscachePid)")
[void]$md.AppendLine("Address direction per Kernel-Network id: $($recvDir | ConvertTo-Json -Compress -Depth 3)")
foreach ($t in $result.Tests) {
    [void]$md.AppendLine("`n== $($t.Name) (pid $($t.Pid)) expected $($t.Expected | ConvertTo-Json -Compress) curl $($t.Extra.curl) answers $($t.Extra.answers -join ',')")
    $t.Observed | Select-Object -First 25 | ForEach-Object { [void]$md.AppendLine(("  id {0,-3} pid {1,-6} {2,-22} {3,-10} n={4,-7} bytes={5}" -f $_.Id, $_.Pid, "$($_.Name) $($_.Services)", $_.Remote, $_.Count, $_.Bytes)) }
}
[void]$md.AppendLine("`nPID 4 over the whole trace:"); $result.Pid4 | ForEach-Object { [void]$md.AppendLine("  id $($_.Id) $($_.Remote) n=$($_.Count) bytes=$($_.Bytes)") }
[void]$md.AppendLine("`nAdapter deltas (GetIPStatistics):"); $adapterDelta | Where-Object { $_.Recv -or $_.Sent } | ForEach-Object { [void]$md.AppendLine("  $($_.Description) [$($_.Type)] recv=$($_.Recv) sent=$($_.Sent)") }
$md.ToString() | Set-Content -LiteralPath (Join-Path $OutDir 'analysis.md') -Encoding utf8
$md.ToString()
