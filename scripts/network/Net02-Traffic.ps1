<#
.SYNOPSIS
  NET-02 measurement: generate controlled traffic of known size while the
  Pathweft-NET02 trace runs, and record windows, PIDs and expected bytes in
  tests.json. Runs as the normal user. Reads from -SmbSource (read-only), writes only
  into -OutDir (the SMB copy is deleted after hashing its size).
#>
param(
    [Parameter(Mandatory)][string]$OutDir,
    [string]$SmbSource,
    [string]$CurlExe = (Join-Path $env:WINDIR 'System32\curl.exe')
)
$ErrorActionPreference = 'Stop'
$tests = [System.Collections.Generic.List[object]]::new()
function Now { [DateTime]::UtcNow }
function Quiet { Start-Sleep -Seconds 3 }   # separates test windows in the trace

function Snapshot {
    [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | ForEach-Object {
        $s = $_.GetIPStatistics()
        [pscustomobject]@{
            Id = $_.Id; Name = $_.Name; Description = $_.Description; Type = "$($_.NetworkInterfaceType)"
            Status = "$($_.OperationalStatus)"
            Addresses = @($_.GetIPProperties().UnicastAddresses | ForEach-Object { $_.Address.ToString() })
            BytesReceived = $s.BytesReceived; BytesSent = $s.BytesSent
        }
    }
}

function Add-Test($name, $start, $end, $procId, $expected, $extra) {
    $tests.Add([pscustomobject]@{
            Name = $name; Start = $start.ToString('o'); End = $end.ToString('o'); Pid = $procId
            Expected = $expected; Extra = $extra
        })
}

$adaptersBefore = Snapshot
$self = $PID

# T1: TCP over loopback, exactly 5,000,000 payload bytes client -> server, same process.
$n = 5000000
$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$t0 = Now
$acceptTask = $listener.AcceptTcpClientAsync()
$client = [System.Net.Sockets.TcpClient]::new()
$client.Connect([System.Net.IPAddress]::Loopback, $port)
$server = $acceptTask.GetAwaiter().GetResult()
$buf = [byte[]]::new(65536)
$sent = 0; $recv = 0
$cs = $client.GetStream(); $ss = $server.GetStream()
while ($sent -lt $n) {
    $k = [Math]::Min($buf.Length, $n - $sent)
    $cs.Write($buf, 0, $k); $sent += $k
    while ($recv -lt $sent) { $recv += $ss.Read($buf, 0, $buf.Length) }
}
$client.Close(); $server.Close(); $listener.Stop()
Add-Test 'tcp-loopback' $t0 (Now) $self @{ payload_c2s = $n; received = $recv } @{ port = $port }
Quiet

# T2: UDP over loopback, 1000 datagrams x 1000 payload bytes.
$rx = [System.Net.Sockets.UdpClient]::new([System.Net.IPEndPoint]::new([System.Net.IPAddress]::Loopback, 0))
$rport = $rx.Client.LocalEndPoint.Port
$tx = [System.Net.Sockets.UdpClient]::new()
$dg = [byte[]]::new(1000)
$t0 = Now
$got = 0
for ($i = 0; $i -lt 1000; $i++) {
    [void]$tx.Send($dg, $dg.Length, [System.Net.IPEndPoint]::new([System.Net.IPAddress]::Loopback, $rport))
    $ep = $null
    $got += $rx.Receive([ref]$ep).Length
}
$tx.Close(); $rx.Close()
Add-Test 'udp-loopback' $t0 (Now) $self @{ datagrams = 1000; payload_each = 1000; received = $got } @{ port = $rport }
Quiet

# T3: DNS through the DNS Client service from this process.
$t0 = Now
$dnsName = 'example.com'
$ans = Resolve-DnsName -Name $dnsName -Type A -DnsOnly -NoHostsFile -ErrorAction SilentlyContinue
Add-Test 'dns-resolve' $t0 (Now) $self @{ name = $dnsName } @{ answers = @($ans | Where-Object IPAddress | ForEach-Object IPAddress) }
Quiet

function Run-Curl($name, [string[]]$curlArgs, $expected) {
    $out = Join-Path $OutDir "$name.out.txt"
    $body = Join-Path $OutDir "$name.body"
    $curlArgs = @('-s', '-o', $body) + $curlArgs
    $t0 = Now
    $p = Start-Process -FilePath $CurlExe -ArgumentList $curlArgs -NoNewWindow -PassThru -RedirectStandardOutput $out
    $p.WaitForExit()
    $t1 = Now
    Add-Test $name $t0 $t1 $p.Id $expected @{ exit = $p.ExitCode; curl = "$(Get-Content -LiteralPath $out -Raw)" }
    Remove-Item -LiteralPath $body, $out -ErrorAction SilentlyContinue
    Quiet
}

# T4: HTTPS download, 20,000,000 body bytes (curl reports body and header sizes).
Run-Curl 'https-download' @('-w', '%{size_download}/%{size_header}/%{remote_ip}/%{http_version}',
    'https://speed.cloudflare.com/__down?bytes=20000000') @{ body_in = 20000000 }

# T5: HTTPS upload, 5,000,000 body bytes.
$up = Join-Path $OutDir 'upload.bin'
[System.IO.File]::WriteAllBytes($up, [byte[]]::new(5000000))
Run-Curl 'https-upload' @('-w', '%{size_upload}/%{size_header}/%{remote_ip}/%{http_version}',
    '-X', 'POST', '--data-binary', "@$up", 'https://speed.cloudflare.com/__up') @{ body_out = 5000000 }
Remove-Item -LiteralPath $up

# T6: SMB read over Tailscale (kernel SMB client; attribution expected on PID 4 or elsewhere).
if ($SmbSource) {
    $dst = Join-Path $OutDir 'smb-copy.bin'
    $len = (Get-Item -LiteralPath $SmbSource).Length
    $t0 = Now
    [System.IO.File]::Copy($SmbSource, $dst, $false)
    $t1 = Now
    $copied = (Get-Item -LiteralPath $dst).Length
    Remove-Item -LiteralPath $dst
    Add-Test 'smb-read-tailscale' $t0 $t1 4 @{ file_bytes = $len; copied = $copied } @{ source = $SmbSource }
    Quiet
}

$adaptersAfter = Snapshot
$procs = Get-Process | ForEach-Object { [pscustomobject]@{ Id = $_.Id; Name = $_.ProcessName; Path = $_.Path } }
$svcs = Get-CimInstance Win32_Service | Where-Object ProcessId | ForEach-Object { [pscustomobject]@{ Pid = $_.ProcessId; Name = $_.Name } }

[pscustomobject]@{
    Tests = $tests; AdaptersBefore = $adaptersBefore; AdaptersAfter = $adaptersAfter
    Processes = $procs; Services = $svcs; Generated = (Now).ToString('o')
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutDir 'tests.json') -Encoding utf8
$tests | Format-Table Name, Pid, Start, End -AutoSize | Out-String -Width 200
