# S106 NET1: live console runs and ETW process-event probes

2026-12-03, the owner's PC (Windows 11, 32 logical CPUs), branch `net1-network-monitor`.
Requirements: NET-03..NET-07 in [NETWORK-MONITOR.md](../NETWORK-MONITOR.md). Each run used
the administrator broker with the owner's approval. Builds went through the Coordinator Rust
gate (tickets `c6952a66...`, renewed as `9e563ee0...`). Status: **in progress** (see "Open").

## Console run 1: commit e5f30e8 exe, 10:48-10:50 UTC

Command: `scripts/network/Net1-ConsoleCheck.ps1 -Seconds 150`. This starts the console
(own ETW session `Pathweft-Network-Console`, own pipe and data folder under `D:\Temp`),
runs the NET-02 traffic tests, queries the pipe, then waits for the console to exit.

| Check | Expected | Observed |
| --- | --- | --- |
| TCP + UDP loopback (PowerShell, one process both ends) | 6,000,000 each way | app "Windows PowerShell 5.1", loopback in 6,000,000 / out 6,000,000 |
| HTTPS download + upload (curl, two processes) | bodies 20,000,000 in, 5,000,000 out | app "The curl executable": in 20,037,945, out 5,008,208, all rows `speed.cloudflare.com` (`same-pid-answer`) |
| Fine tier excludes loopback | no loopback rows | 266 rows, none loopback |
| App keys | signed / service / path / bucket | `signed:` for signed apps, `service:dnscache`, `service:ssdpsrv`, `bucket:system`, `bucket:tunnel-overhead`, `path:` for unsigned apps |
| VPN client service | tunnel overhead bucket | "Tailscale tunnel overhead": physical in 69,088 / out 21,520 |
| Console exit | exit 0, ETW session removed | exit 0; session gone; final flush 74 rows |
| Unknown op | error | `badop` exit 2 |

Failures:
- ETW `EventsLost` was 67 at +2 s, 463 at +26 s, 1,666 at +63 s and 2,795 at +123 s.
  Real-time and log buffers lost: 0 throughout.
- A short-lived process with a long executable name was identified only by its
  truncated kernel name ("path unknown"). It moved 10.5 MB on loopback.

Not defects:
- "Microsoft® Windows® Operating System" was displayed as "MicrosoftAr..." by the console
  code page. The stored string is correct.
- "Microsoft Windows Publisher" is the signer on a Windows component binary.

## Console run 2: commit 02198ec exe (buffer pool 2xCPU..4xCPU+64), 10:58-11:01 UTC

- `EventsLost` was 488 at +40 s and 1,791 at +124 s. ETW reported 64 buffers, of which
  41-63 were free, with a maximum of 192. Buffer exhaustion is therefore ruled out.
- `process_stops` was 0 and `process_starts` 13 in the first 40 s.
- The curl upload (5,010,011 bytes out) went to "Unknown process". Its DNS name still
  matched by PID.
- The loopback tests again showed exactly 6,000,000 each way, and the curl download
  20,033,365 bytes in.
- Callback time was 16 ms in total and at most 3.3 ms per event, so the consumer is not
  slow. The largest delivery lag observed was 3 s, in the probes below.

## Probes (`pathweft-netd probe --seconds 40 --spawn 100`): parallel sessions, 100 `cmd.exe /c exit`

| Probe | Session | Events lost | Spawned starts / stops seen |
| --- | --- | --- | --- |
| 1 (11:04) | Kernel-Network only | 0 | - |
| 1 | DNS-Client only | 0 | - |
| 1 | Kernel-Process (with and without event-ID filter) | 376 each | not measured |
| 2 (11:07) | Kernel-Process: 64 KB, 8 KB, flush 0, no per-CPU buffering | 1,807 in every variant | 3 / 3 |
| 3 (11:10) | Kernel-Process (all variants) | 1,348 | 12 / 14 |
| 3 | Classic kernel process events (system logger, EVENT_TRACE_FLAG_PROCESS) | **0** | **100 / 100** |

In probe 3, Kernel-Process saw 63 starts system-wide in 40 s. The classic events saw 778.

Decision (commit 1c29f13):
- The service session carries Kernel-Network, DNS-Client and the kernel flags PROCESS and
  IMAGE_LOAD in system logger mode.
- A process is first known by its 15-character kernel name.
- Its full path comes from the executable's image load event, or from a lookup while it
  still runs.
- Microsoft-Windows-Kernel-Process is no longer used.

Unit tests: 33 passed (Rust gate workflow `042e7f6c...`). The release build exited 0
(workflow `e6d015c6...`). The gate marked that build FAILED on "Native tree settlement
failed: Access is denied" after verified tree exit. That is a gate lifecycle failure;
the build itself succeeded.

## Probe 4 (commit 1c29f13 exe), 11:48 UTC

Service session (Kernel-Network, DNS-Client, kernel flags PROCESS + IMAGE_LOAD, system
logger mode) beside a network-only session, 40 s, 100 `cmd.exe /c exit`:

| Session | Events lost | Spawned starts / stops / exe paths | Process starts / stops system-wide |
| --- | --- | --- | --- |
| Service | 0 | 100 / 100 / 100 | 548 / 554 |
| Network only | 0 | - | - |

Delivery lag max 2,442 ms (service) and 2,750 ms (network only).

## Console run 3: commit 1c29f13 exe, 11:49-11:51 UTC

| Check | Expected | Observed |
| --- | --- | --- |
| TCP + UDP loopback | 6,000,000 each way | "Windows PowerShell 5.1" loopback in 6,000,000 / out 6,000,000 |
| HTTPS download + upload (two curl processes) | 20,000,000 in, 5,000,000 out + TLS | "The curl executable": in 20,037,999, out 5,008,208 (upload no longer "Unknown process") |
| Losses | 0 | events 0, real-time buffers 0, log buffers 0; gaps list empty |
| Process identity | no unknown processes | `unknown_process_events` 0; no "path unknown" app in 27 new apps |
| Console exit | exit 0 | exit 0; session stopped; final flush 55 rows |

Other counters at +28 s: 49,472 callbacks, callback time 357 ms in total, longest single
callback 179,508 us; 55 process starts, 53 stops; private bytes 9.7 MB.

## Installed service: commit c129f67 release exe, about 12:45 UTC

`scripts/network/Net1-ServiceCheck.ps1 -Action Check`, one administrator approval
(broker), copy in `C:\Program Files\Pathweft-NET1-check` (SHA-256 5B25B040EFCF...).

| Step | Observed |
| --- | --- |
| install | exit 0; PathweftNetwork, LocalSystem, automatic; pipe ACL has the installing user's SID; running, health answered |
| crash (process killed) | the service control manager restarted it after 7.9 s; health answered |
| update (install again, same exe) | exit 0; stopped and started again; health answered |
| data | `C:\ProgramData\Pathweft\services\network`: config.json, network.db (+ -wal, -shm), service.log; not listable by the user |

User-level reads through the pipe after that (non-elevated):

| Check | Observed |
| --- | --- |
| health | exit 0; losses 0; 39,382 callbacks; delivery lag max 2,521 ms; `unknown_process_events` 0 |
| slowest callback | `callback_max_event` "image opcode 10" (image load), 193,948 us |
| `gaps`, last 24 h | `[]` although the process was killed and the service restarted twice: **defect** |
| 20,000,000-byte HTTPS download (curl) | 3 rows for "The curl executable" (Microsoft, signed): in 20,033,403, out 698; DNS `speed.cloudflare.com` (`same-pid-answer`); `hosts`: one host, scope internet, port 443 |
| `usage`, last hour | tier minute; 42 apps; curl among the top three; loopback and tunnel overhead excluded from `network_total` |
| Debug Pathweft `--performance-mcp`, real pipe | get_network_usage and get_network_connections answered (no error), paging and `app_name` present; exit 0, empty stderr |

Gap defect: a previous run left a `service_stopped` gap only when it had stopped more
than 10 s before the next start. Both outages were shorter (crash 7.9 s plus up to 2 s
since the last write). Fixed after this run: threshold 2 s, and after a crash the gap
starts 3 s (the settle window, rows never written) before the last write, using a
`stopped_clean` flag written at a normal stop. Rust gate: unit tests 33/33, release
build (SHA-256 E13D520BE7C9...).

## Installed service: commit c261e68 exe, 13:10-13:11 UTC

Same script, one approval. The first attempt failed at the copy (the running service
holds its exe open; nothing changed); the script now stops an existing installation
with `pathweft-netd stop` (waits for the process to exit) before replacing the file.

| Step | Observed |
| --- | --- |
| update to a changed module | previous 5B25B040..., stop exit 0 (Stopped), copy E13D520B..., install exit 0, running, health answered, losses 0 |
| crash (process killed) | restarted after 32.0 s: second failure within the 24 h reset period, so the service's second restart action (30 s) applied; health answered, losses 0 |
| update, unchanged module | exit 0, running, health answered, losses 0 |
| `gaps` | `13:10:00-13:10:04 service_stopped` (changed-module update), `13:10:21-13:10:55 service_stopped` (crash, including the 3 s settle window); the unchanged update restarted within 2 s and left none |

Footprint at 13:12 UTC (`scripts/network/Net1-Footprint.ps1`, 30 s, performance
counters): pathweft-netd CPU average 0.125 % (max 0.62 %), private 9.9 MB, working
set 23.0 MB; the comparison monitor (all its processes) CPU average 13.2 % (max
28.0 %), private 2,949 MB, working set 381 MB. Measured again 30 minutes after
installation and daily (NET-09).

## Real traffic classes (c261e68 service), 13:50-14:00 UTC

| Class | Observed (rows of the last 3 hours) |
| --- | --- |
| QUIC (UDP 443, physical) | a browser 410 rows, in 3.3 MB; a desktop app 23 rows, in 8.9 MB; further apps |
| Tailscale | System (SMB) in 3.5 MB; three further apps, in 13.3 MB and out 2.9 MB among them |
| WSL (NAT mode), 10,000,000-byte HTTPS download in Ubuntu through the WSL gate, 13:53 UTC | **no row**: Windows forwards guest traffic without a host socket. The WSL vEthernet adapter counter showed tx 16.7 MB |
| 30-minute footprint (10 min, 13:42-13:52) | service CPU avg 0.138 % (max 0.47 %), private 12.2 MB, working set 25.4 MB; comparison monitor CPU avg 18.3 % (max 48.9 %), private 2,949 MB, working set 334 MB; losses 0, writer errors 0 |

## vEthernet guests bucket: commit d51fcf8 service, 14:20-14:25 UTC

Rust gate: unit tests 34/34; release build cargo exit 0 (SHA-256 56EA2E90DEA2...), the
gate's own tree settlement failed with "Access is denied" and recorded the attempt as
FAILED after recovery (no cargo or rustc left running). .NET Debug build 0 errors;
network scenario 36/36. Installed with one approval: changed-module update from
E13D520B... exit 0, losses 0; crash restart not back within the script's 60 s (third
failure within 24 h: 120 s restart action); the following reinstall ran, losses 0.

| Check | Observed |
| --- | --- |
| 10,000,000-byte HTTPS download in WSL, 14:22:32 UTC | `usage`: "vEthernet guests (WSL, Hyper-V)", kind guests, in 10,563,688, out 336,374 (vEthernet, frame headers and ACKs included); no connection rows |

## Daily footprint and adapter reconciliation, 2026-12-04

Daily footprint (10 min to 13:52:58 UTC, CPU % of one core): service CPU avg 0.164 %
(max 0.47 %), private 14.2 MB, working set 23.7 MB; comparison monitor, all processes,
22.8 % (max 67.9 %), 2,983 MB, 420 MB; its service process alone 21.6 %, 1,458 MB,
285 MB. Pass.

Service self-report at uptime 90,492 s: 19,254,773 events, 51,271,646 callbacks,
callback time 32,177 ms in total (0.036 % of one core), losses 0, writer errors 0;
physical bytes counted in 11.97 GB / out 35.12 GB; store 54.5 MB on disk
(estimate 48.9 MB per day).

Adapter counters (.NET `GetIPStatistics`, the physical Ethernet and Wi-Fi adapters) against the
collector's cumulative physical counters, 180 s windows, as the normal user:

| Window | Adapter rx / service in | Adapter tx / service out | Gap per packet (in / out) |
| --- | --- | --- | --- |
| 15:40 UTC | 10,237,283 / 7,255,387 (70.9 %) | 44,669,529 / 42,750,332 (95.7 %) | not measured |
| 15:44 UTC | 61,034,056 / 53,586,837 (87.8 %) | 80,625,836 / 73,002,928 (90.6 %) | 97.5 / 87.8 bytes (76,350 rx, 86,818 tx packets) |

The service counts socket payload; the adapter counts frames. Ethernet + IP + TCP
headers are 54-86 bytes per packet. The remaining 10-40 bytes per packet are not
attributed (non-socket frames: 174 non-unicast packets, guests 27,954 bytes in the
second window).

## Open

- Uninstall run (after NET-09).
- Sleep: not tested (needs the PC to sleep).
- Image-load callback (opcode 10) is the slowest; which part of its handling is slow is
  not measured.
- Not measured yet: retransmits, long-run CPU beyond the daily footprints.
