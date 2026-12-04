# Network monitor (GlassWire replacement)

Version 1.0 - 2026-12-03. Owner: Darkaxt. Status: ADOPTED in
[SPECIFICATION.md](SPECIFICATION.md) 1.99 (section "Network monitor (S106)") and
[IMPLEMENTATION-PLAN.md](IMPLEMENTATION-PLAN.md): NET1 is stage S106 and owns NET-01..13.
NET2-NET5 receive S-numbers when each is planned. This file is the authority for the
NET requirements, as docs/index-service/SPEC.md is for IDX.
Research and evidence: [research/NETWORK-MONITOR-RESEARCH.md](research/NETWORK-MONITOR-RESEARCH.md).

## 1. Intent

Replace GlassWire (subscription network monitor and firewall front end) with a
Pathweft feature, and give TailD a stable, documented source for per-connection
traffic instead of its current read of GlassWire's private database.

Owner decisions recorded in the 2026-12-01/02 conversation:

- Everything is decided locally; no subscription, account or cloud dependency.
- **No third-party kernel driver.** (Portmaster was abandoned over its driver.)
- Collection runs in its own Pathweft service module, shipped and updated like the
  index service (CORE-42 update modules), so it survives Pathweft crashes and updates.
- **Outbound traffic is never blocked by default.** Agents and builds create new
  binaries constantly; new outbound apps are recorded and reported, never held or
  refused. Outbound blocking exists only as an explicit owner action. Inbound stays
  default-deny as Windows Firewall already enforces.
- Connection-level detail is required: TailD correlates each connection with
  Control D DNS decisions.
- Longer term, TailD's Windows UI moves into Pathweft as native panels (NET3) and the
  Tailscale core becomes a Pathweft service module (NET4). Android TailD stays separate.

Superseded requirement: MONITOR-04 (S18) ruled out "an independently installed
collector service". This scope change superseded that clause; specification 1.99
revised MONITOR-04 to exempt the network service module. Performance sampling stays in
the app; moving it into a service is not part of NET1.

## 1a. What GlassWire showed that shapes this design

Facts from the 2026-12-01/03 inspection (research doc sections 1 and 4):

- **Host names.** GlassWire names remote hosts by its own reverse-DNS lookups (up to
  5 resolvers, 600 s cache), kept in a table of about 825k names. Pathweft does not
  issue lookups: names come from DNS-Client event 3008, the lookups the app itself
  made (NET-05). TailD's Control D correlation matches on those forward answers.
- **History size.** GlassWire keeps 1 s rows 2 days, 30 s rows 62 days and 600 s rows
  with no expiry; about 3.9 GB on this PC; 31,249 alerts never pruned. NET-06 sets
  per-tier expiry and a hard cap instead.
- **Monitoring lifetime.** Its WFP sublayers (weights 65535-65530) and filters are
  non-persistent: monitoring exists only while its service runs. Its blocks are
  Windows Firewall rules (about 947, expanding to about 11.4k of 19.2k host firewall
  filters), one in/out pair per exact path. NET-03 keys apps by publisher and product
  so NET2 rules do not multiply per build.
- **Tailscale.** On this PC Tailscale has no WFP provider or sublayer, only two Windows
  Firewall rules. NET2's never-block entry for Tailscale is therefore Pathweft's own
  permit filter for the tailscaled executable and the Tailscale interface; there is no
  Tailscale sublayer to defer to.
- **Configuration.** glasswire.conf holds secrets in plain text (administrator-readable
  only). Pathweft's network settings hold no secrets.

Not known: GlassWire's service code (alert logic, how its stream/datagram callouts are
used), its threat-data source and its driver IOCTL codes. Unpacking the Themida-packed
service produced no dump (section 6).

## 2. Architecture

```
  Windows ETW (Kernel-Network, kernel process/image, DNS-Client)   GetIfTable2 / TCP-UDP tables
                         |                                              |
                 services\network\pathweft-netd.exe  (LocalSystem service, Rust)
                   - collector: one named real-time ETW session, own name
                   - attribution: process identity, svchost service, interface class
                   - DNS association: per-process query name + answers
                   - store: SQLite, tiered roll-ups, hard size cap
                   - API: named pipe \\.\pipe\Pathweft.Network.v1 (ACL)
                         |                         |                    |
              Pathweft.exe (WPF views)     TailD reader service     Pathweft MCP (read-only)
```

- **Collector.** Microsoft-Windows-Kernel-Network in a named real-time session
  (TCP events 10/11/26/27, UDP 42/43/58/59, keywords 0x10 IPv4 / 0x20 IPv6; fields
  include PID, size, addresses, ports). Process start/exit from the kernel's classic
  process events (EVENT_TRACE_FLAG_PROCESS, system logger mode, same session; key =
  UniqueProcessKey) and the executable's full path from its image load event
  (EVENT_TRACE_FLAG_IMAGE_LOAD); a still-running process seen by name only is opened
  for its path. Microsoft-Windows-Kernel-Process is not used: on this PC it delivered
  start/stop events for 12 of 100 spawned processes and lost 1,348 events in 40 s in
  every buffer variant, while the classic events delivered 100 of 100 with none lost
  (probe, 2026-12-03). DNS-Client event 3008 (logged in the requesting process,
  network and cache answers) for the query name and answers, 3020/3018 `ClientPID` as confirmation
  per ClientPID. The session flushes every 1 s and the writer stores every 2 s; the
  buffer pool is sized from the CPU count (minimum two per CPU, maximum four per CPU
  plus 64) so bursts have room. The lost-event counters are read every 60 s and every loss
  becomes a recorded gap. NET-02 (2026-12-03) fixed the semantics: `size` is transport
  payload; events 18/34 repeat receive bytes and are filtered out at the session;
  loopback is reported on both ends; the remote address is whichever field is not one of
  the host's own addresses (UDP receive puts the local address in `daddr`); SMB client
  traffic is on PID 4. A process whose path is never seen keeps its kernel name
  (15 characters) as a name-only identity.
- **No packet capture, no driver, no DNS redirection.** DNS is observed, never proxied
  (Portmaster's DNS takeover was its main source of Tailscale/WSL/VPN breakage).
- **Interface classes:** physical, Tailscale, vEthernet (Hyper-V/WSL), loopback, other.
  Assigned from the local address and the adapter table, matched by interface ID, not name.
- **Store:** SQLite owned by the service under Pathweft's existing storage location
  rules ([STORAGE-LIFECYCLE.md](STORAGE-LIFECYCLE.md)). Apps, hosts and names are interned
  once and referenced by id.

## 3. Requirements (NET1, first stage)

| ID | Requirement and acceptance |
| --- | --- |
| NET-01 | Service module. `services\network\pathweft-netd.exe` installs as a LocalSystem service through the existing administrator session, ships as a CORE-42 update module (replaced only when its files change; an unchanged module keeps running), and is removed on uninstall. It runs with Pathweft closed. It never loads a driver, installs WFP callouts, redirects DNS or changes firewall state in NET1. Install, update, uninstall and crash/restart are verified on the Program Files installation. |
| NET-02 | Measurement gate before accounting code is accepted. One recorded live ETW capture on this PC answers: payload vs header bytes in `size`; loopback reported once or twice; what lands on PID 4 (SMB, HTTP.sys, WinNAT, vSwitch); receive-event address direction; DNS 3020 PID semantics (app vs DNS Client service) with TailDNS active; retransmit counting; WSL mirrored networking. Results are written to a verification record and decide the accounting rules in NET-04. No claim from documentation alone. |
| NET-03 | App identity. Key = executable path plus signer/publisher, file version and hash; a stable app id survives updates of a signed app (same publisher, same product) so history and future rules do not fragment (GlassWire keeps a separate rule for every build of an updated app). svchost traffic is split by hosted service: the services hosted by the PID (a shared svchost is one bucket named by all its services; per-service-tag split is not available from Kernel-Network events). Explicit buckets for System (PID 4), unknown/exited, vEthernet guests and tunnel overhead; none is silently merged into another app. Short-lived processes are attributed through the kernel's process start/exit and image events keyed by process, not by a lookup after exit; PID reuse starts a new identity. |
| NET-04 | Accounting. Per-second connection-level rows: time bucket, app id, remote IP, remote port, protocol, interface class, inbound bytes, outbound bytes, DNS name when associated. Tailscale: app traffic is counted per app on the Tailscale interface; all tailscaled traffic to non-tailnet addresses (WireGuard UDP and DERP TCP) is a separate "tunnel overhead" bucket excluded from Internet totals (no double counting). vEthernet traffic is shown per adapter and not added to the physical adapter total. Totals reconcile against GetIfTable2 64-bit adapter counters within a stated tolerance measured in NET-02. Collection gaps (lost events, service stopped, sleep, clock change) are recorded as gaps, never zero. Loopback traffic is kept in the roll-ups as its own interface class and not stored in the fine tier. Minute and hour tiers are keyed by UTC; day and month tiers by local date. WSL and Hyper-V guests behind a vEthernet adapter in NAT mode have no host socket (verified 2026-12-03: a 10,000,000-byte download in WSL produced no event), so their traffic is the bucket "vEthernet guests (WSL, Hyper-V)": once a minute, the vEthernet adapters' byte counters minus the bytes host sockets sent and received on vEthernet, written to the minute to month tiers with no connection rows and no hosts, and counted in the network total. It includes frame headers and is absent from `live`. |
| NET-05 | DNS association. Each connection row carries the name the same process resolved to that remote IP (DNS-Client 3008 answer in that process, confirmed by 3020/3018 ClientPID; most recent preceding, within a bounded age), with the match method recorded. Unmatched rows stay unmatched; no guessing from other processes' lookups. |
| NET-06 | Bounded history. Tiers: per-second connection rows (fine tier, default 14 days, configurable); per-minute app x direction x interface (48 h); hourly app x direction x interface (90 d); daily (2 y); monthly (unbounded); a daily top-hosts-per-app table (top 20 + other, 90 d). Each tier expires independently and a hard total size cap (default 1 GB, configurable) trims the oldest fine data first. Roll-ups survive clock jumps (no history reset on time changes; GlassWire logged 8,574 cache resets). Size per day is measured in NET1 and reported in the verification record. |
| NET-07 | Local API for TailD and Pathweft. Named pipe `\\.\pipe\Pathweft.Network.v1`, ACL limited to SYSTEM, Administrators and the users listed in the service configuration (the installing user is added at install; the TailD reader runs as that user), network logons denied; read-only; versioned JSON messages. Operations: `rows(cursor, limit)` - fine-tier rows after a monotonic cursor, each with a stable id; `rows_range(start, end, limit)`; `gaps(start, end)`; `apps(ids)` - path, publisher, version, hash, service; `health` - collector state, lost events, tier coverage and retention; `usage`, `series`, `hosts`, `live` - roll-up reads for the Network view and MCP (section 5). Responses state truncation and coverage; tiers are never silently mixed. Documented in this file (section 5). |
| NET-08 | TailD switch-over. TailD gains a `pathweft` traffic source replacing `glasswire.py` (`source: pathweft-network-v1`) with the same row fields it uses today (timestamp, application path, destination IP and port, protocol, in/out bytes, provenance) plus DNS name; `join.py` and ingestion accept it; incremental ingestion uses the cursor so TailD downtime shorter than the fine-tier retention loses nothing. The GlassWire source stays available during the parallel run. This is TailD repository work, released by TailD's own process. |
| NET-09 | Parallel run with GlassWire. At least 3 days with both running: per-app daily totals and per-connection samples are compared, differences explained (payload vs header bytes, attribution rules). The service must use the same or less RAM and CPU than GlassWire (owner, 2026-12-03); more is a failure. It is measured 30 minutes after installation and then daily (`scripts/network/Net1-Footprint.ps1`: average CPU and largest private bytes and working set over the same 10-minute window); a failure or misbehaviour leads to the uninstall. Cancelling GlassWire and uninstalling it are the owner's decisions after this comparison. |
| NET-10 | Pathweft views. A Network view in Pathweft's existing performance area: live per-app up/down rates; per-app history graph with drill-down to hosts (name, IP, port, country where available) and time ranges matching the tiers; Local/LAN/Internet/Tailscale split; gaps drawn as gaps. Uses Pathweft's palette, density and HistoryChart conventions; no web-rendered UI. |
| NET-11 | New-app reporting without blocking. First network activity of a new app identity is recorded. Build and scratch origins (project build trees such as `target\`, `bin\`, `obj\`, `build\`, `dist\`, temp folders) are grouped into one quiet "build and scratch programs" digest; signed apps group by publisher. Notifications only for notable cases: unsigned binary outside those origins, or a known app whose publisher/signature changed. Per-app mute and snooze, applied to the program path (a new identity appears once; its path recurs). The digest covers identities first seen in the last 7 days; Pathweft checks every 5 minutes, and its first check records a baseline without notifying. A notification is a tray balloon when the notification area icon is on, and always a status-line message. Nothing is blocked or delayed. |
| NET-12 | MCP. The existing read-only Pathweft MCP server (MCP-01) gains `get_network_usage` (per-app totals over a range) and `get_network_connections` (bounded fine-tier rows with filters), read through NET-07; same validation, bounds and no-write rules as MCP-01. Documented in PERFORMANCE-MCP.md. |
| NET-13 | Help and release. HelpWindow describes the Network view, what is measured, the no-blocking default and where data is kept, in the same release. Verification uses the real built and installed service, real traffic (browser, QUIC, Tailscale, WSL), service stop/crash, sleep and an update that leaves the module unchanged. |

## 4. Later stages (outline; requirements written when each stage is planned)

- **NET2 - Firewall control and network-change alerts.** Opt-in outbound blocking per
  app or publisher, never by default (see section 1). Implemented as Pathweft's own WFP
  sublayer from user mode at moderate weight (TinyWall-style; not simplewall's maximum
  weight or hard blocks), rewritten transactionally and verified by readback after each
  change. Never-block allowlist: DHCP, DNS, NCSI, Tailscale, Hyper-V/WSL. Uninstall removes
  every Pathweft filter; an emergency "remove all Pathweft filters" command works without
  the UI. Blocks persist when the service stops. Change preview before applying. Alerts
  for DNS server, proxy and hosts-file changes, ARP spoofing, internet lost, data-plan
  thresholds; Important vs Logs, "while you were away". Measure CPU cost of WFP
  allowed-connection events and Tailscale exit-node interaction before acceptance.
- **NET3 - TailD Windows UI into Pathweft.** TailD's WebView2 screens (profiles, policy,
  analytics, history) rebuilt as native Pathweft panels talking to the TailD core over its
  local API. Scope confirmed from TailD source when planned.
- **NET4 - Tailscale core as a Pathweft service module** (`services\tailnet`), following
  upstream on its own cadence; an update counts as installed only after tunnel and DNS
  health checks pass, otherwise it rolls back automatically (the owner has already been
  hit by a bad TailD update).
- **NET5 - Host reputation and DNS-filter context (OSINT).** Owner, 2026-12-03: "Maybe we
  could consider integrating at a later stage some OSINT from AbuseIPDB, alongside
  ControlD, and similar". Remote hosts in the Network view and in TailD rows are enriched
  with reputation from AbuseIPDB and similar sources, next to Control D's decision for the
  name (blocked, allowed, redirected, filter). Lookups go to external services, so they are
  opt-in, use the owner's own API keys, send only the remote IP or name (never local
  addresses, app identity or traffic), are cached with a TTL and bounded by each provider's
  quota, and skip private, LAN and tailnet addresses. Reputation is informational only:
  it does not block anything unless a NET2 rule says so. Sources, quotas and field
  mapping are confirmed when the stage is planned.

Dropped by decision: held-open "Ask to connect" and per-app speed limits (both need a
kernel driver); GlassWire's cloud features (account, app popularity uploads).

## 5. API contract (NET-07) - draft

Transport: named pipe, one JSON request per line, one JSON response per line.

```json
{"v":1,"op":"rows","cursor":0,"limit":5000}
{"v":1,"ok":true,"rows":[{"id":1,"t":"2026-12-02T10:00:01Z","app":17,"ip":"203.0.113.9","port":443,
  "proto":"tcp","iface":"physical","in":5120,"out":880,"dns":"example.com","dns_match":"same-pid-answer"}],
  "next_cursor":1,"truncated":false,"retention_from":"2026-11-18T00:00:00Z"}
```

- `id` is monotonic and never reused; `cursor` resumes exactly after the last id read.
- A cursor older than retention returns `"cursor_expired": true` and the first available id,
  so the consumer records a gap instead of silently skipping data.
- `gaps` returns `[start, end, reason]` (lost_events, service_stopped, sleep, clock_change).
  service_stopped covers any stop longer than 2 s; after a crash it starts at the
  last write minus the 3 s settle window, whose rows were never written.
- `apps` returns `{id, path, publisher, product, version, sha256, service, first_seen}`.
- `health` returns collector state, session name, lost events since start, ETW buffer
  pool, callback time and the event kind of the longest callback, tier coverage, sizes and
  the configured retention and cap.
- `usage(start, end, tier?, app?, ip?, port?, iface?)` - per-app totals with a per-interface
  split, the network total (excluding loopback and tunnel overhead), coverage and gaps.
- `series(start, end, tier?, filters)` - totals per time bucket of the chosen tier.
- `hosts(start, end, tier?, filters)` - per remote address: DNS name, scope
  (internet, lan, tailscale, local), ports and bytes, plus `scopes`: in/out per scope over
  every host in the range (not only the listed ones).
- `live(seconds)` - per-app bytes and rates over the last 1-300 s of fine-tier rows (loopback
  is not in the fine tier).
- Every request carries `v`; an unknown `op` or version returns `ok:false` with an error.

## 6. Tracked items

| Item | Status | Resolution condition |
| --- | --- | --- |
| NET-02 measurement gate | Done 2026-12-03 ([record](verification/2026-12-03-s106-net02-etw-measurement.md)); retransmits and the adapter tolerance not measured | Retransmits and the reconciliation tolerance measured by the NET1 service on its own counters |
| Deep GlassWire inspection | Partly done; service code deferred to NET2 planning | Done 2026-12-03: elevated read-only read of the stores, configuration and WFP state (research doc section 4). Failed 2026-12-03: unpacking its service executable in an offline Sandbox (Magicmida stopped with "No IAT reference found via reference search"; the pe-sieve fallback could not run because the service exited 4-6 s after start in the guest). Remaining: GlassWire's alert logic and callout use. Resolution condition: read before NET2 is planned, by a new unpack attempt or a decision that NET2 proceeds from the WFP state already read. NET1 does not depend on it. |
| MONITOR-04 revision | Done (specification 1.99) | - |
| Adoption into SPECIFICATION/plan | Done (specification 1.99; S106) | - |
