# S106 NET-02: live ETW measurement

2026-12-03, the owner's PC (Windows 11), branch `net1-network-monitor`. Requirement:
NET-02 in [NETWORK-MONITOR.md](../NETWORK-MONITOR.md). Scripts: `scripts/network/Net02-Trace.ps1`
(administrator broker, two owner approvals: start and stop), `Net02-Traffic.ps1` and
`Net02-Analyze.ps1` (Coordinator Pipeline gate).

Trace: session `Pathweft-NET02`, providers Microsoft-Windows-Kernel-Network (keywords 0x30),
Kernel-Process (0x10), DNS-Client (all), level 5; 92 s; 276,809 events; 56.6 MB ETL;
buffers lost 0. The comparison network monitor, the VPN client (Tailscale, with its DNS
server 100.100.100.100 active) and the owner's normal applications were running.

## Controlled tests and results

| Test | Known bytes | Observed (Kernel-Network, test window) |
| --- | --- | --- |
| TCP loopback, one process both ends | 5,000,000 | id 10 send 5,000,000 (77 events); id 11 receive 5,000,000 (78); id 18 5,000,000 (153) |
| UDP loopback, 1000 x 1000 | 1,000,000 | id 42 send 1,000,000 (1000); id 43 receive 1,000,000 (1000) |
| HTTPS download (curl, IPv6, HTTP/1.1) | body 20,000,000 + headers 1,594 | id 27 receive 20,033,528 (12,708); id 34 20,033,528 (14,446); id 26 send 698 |
| HTTPS upload (curl, IPv6) | body 5,000,000 + headers 1,148 | id 26 send 5,007,510 (310); id 27 receive 4,549 |
| SMB read from a network share over Tailscale | file 37,087,033 | PID 4 id 11 receive 37,098,965 (94), id 18 37,098,965 (27,478), id 10 send 8,134; the VPN client's service id 43 UDP receive 39,263,242, id 42 send 2,183,457 |
| DNS lookup example.com (Resolve-DnsName) | - | see DNS below |

## Findings (facts)

1. **`size` is transport payload.** Loopback TCP and UDP match the sent bytes exactly.
   The HTTPS download exceeds body + headers by 31,934 bytes (0.16%), the TLS record
   overhead order; IP/TCP headers are not included.
2. **Events 18 (IPv4) and 34 (IPv6) repeat receive bytes.** In every test their byte sum
   equals id 11/27 for the same PID. They are 118,162 + 31,059 of the 276,809 events.
   Accounting uses 10/11/26/27 (TCP) and 42/43/58/59 (UDP) only; 18/34 are dropped by
   an event-ID filter on the session.
3. **Loopback is reported on both ends:** the sender's send event and the receiver's
   receive event, each with the full size. Loopback is its own interface class and is
   not added to network totals. Loopback traffic between two processes of the comparison
   tool was visible throughout.
4. **Address fields.** TCP events (10/11/26/27) and UDP send (42/58): `saddr` is the local
   address, `daddr` the remote one, for both directions. UDP receive 43: `daddr` is local
   (33,968 events) and `saddr` remote. UDP receive 59 (IPv6): 42 saddr-local, 14
   daddr-local, 27 with neither address in the adapter snapshot. The collector decides
   local/remote by matching the host's own addresses, not by field name.
5. **PID 4 carries SMB client traffic.** The SMB read was attributed to System (PID 4) on
   the Tailscale class with the share's address as remote. No other PID 4 traffic
   except 1,588 bytes of loopback over the whole trace.
6. **Tailscale double counting is real.** The same SMB read appears as PID 4 inner bytes
   (37.10 MB, Tailscale class) and as the VPN client's outer UDP (39.26 MB, internet
   class), 5.8% more. The Tailscale Tunnel adapter counted 38,438,153 received bytes over
   the traffic run. NET-04's separate "tunnel overhead" bucket for the VPN client's outer
   UDP stands.
7. **DNS.** All 38 events 3020 came from the DNS Client service (Dnscache) with
   a `ClientPID` field naming the requesting process (example.com: ClientPID = the test
   process). Event 3020 is emitted only when a query goes to the network: curl's
   lookups of speed.cloudflare.com were answered without 3020, but with 3018 (ClientPID
   and results) and with **3008, logged in the requesting process itself** (header PID =
   curl) carrying `QueryResults`. 3008 was present for every lookup in the test windows,
   network or not. DNS queries reach the Tailscale DNS server (100.100.100.100 /
   fd7a:115c:a1e0::53) on the Tailscale adapter; the service's own UDP to them is
   attributed to Dnscache.
8. **Reverse lookups by another monitor** were visible: the comparison tool's service
   issued PTR queries for the remote addresses of the test traffic.
9. **Short-lived processes.** Both curl processes had exited before the end-of-run process
   snapshot, so a process snapshot cannot name them. For the upload curl the trace
   has a start event 1 with the full image path, parent PID and process sequence number.
   For the download curl the trace has no start event; its stop event 2 is
   present with `ImageName=curl.exe` (file name only), CreateTime and ExitTime. Why the
   start event is missing is not known (buffers lost: 0). NET-03 therefore takes identity
   from start events, falls back to the stop event's image name, and marks the path as
   unknown rather than guessing.
10. **Retransmits:** no retransmit events (14/30) occurred in this trace; their effect on
    counted bytes is not measured.
11. **Adapter counters over the traffic run** (GetIPStatistics): physical Ethernet received
    64,063,499 and sent 9,508,414; Tailscale Tunnel received 38,438,153 and sent
    1,211,830; Hyper-V vEthernet adapters 0 received, 517 sent. The trace window and the
    counter window differ by the run's start-up seconds, so no reconciliation tolerance
    is derived from this run.

## Decisions for NET-04/NET-05 (from the findings above)

- Count bytes from 10/11/26/27/42/43/58/59; filter 18/34 out at the session.
- Remote address = the address that is not one of the host's own; loopback class kept apart.
- PID 4 traffic is its own "System (SMB, kernel)" bucket with remote address and interface class.
- tailscaled's UDP to non-Tailscale addresses goes to the tunnel-overhead bucket.
- DNS association uses event 3008 (requesting process, query name, results) as the
  primary source and 3020/3018 `ClientPID` as confirmation; not 3020 alone.
- Process identity comes from Kernel-Process start events plus a start-time rundown.

## Not measured in this run

- Retransmit counting (none occurred).
- WSL mirrored networking: WSL on this PC uses the default NAT mode; mirrored mode is
  not in use here.
- QUIC/HTTP/3 traffic as a controlled test (Windows curl has no HTTP/3); ambient UDP was
  captured but not separated by protocol.
- A reconciliation tolerance against adapter counters (needs aligned windows; NET1
  implementation measures it from the service's own counters).
- Long-run event rate and CPU cost of the session.

The raw trace and per-test tables were kept only until this record was written.
