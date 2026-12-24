# Network monitor (GlassWire replacement)

Version 1.0 - 2026-12-03. Owner: Darkaxt. Status: ADOPTED in
[SPECIFICATION.md](SPECIFICATION.md) 1.99 (section "Network monitor (S106)") and
[IMPLEMENTATION-PLAN.md](IMPLEMENTATION-PLAN.md): NET1 is stage S106 and owns NET-01..13;
NET2a (Traffic Monitor, Protect, Log) is stage S116 and owns NET-14..22 (section 3a); S117-S120
own NET-23..38 (sections 3b-3e).
NET2-NET5 receive S-numbers when each is planned. This file is the authority for the
NET requirements, as docs/index-service/SPEC.md is for IDX.
NET-80 to NET-99 (alerts, recording, filters, modes; S247) are in [NETWORK-PARITY.md](NETWORK-PARITY.md).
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

## 3a. Requirements (NET2a: Traffic Monitor, Protect and Log, stage S116)

Owner, 2026-12-04, after 1.1.148: "I would prefer if you could audit Glasswire interface and take note of how it is designed. [...] The idea is not to use the perfomance toggle, but instead have a proper: * Traffic Monitor * GlassWire Protect (per app firefall toggles and metrics). * Log analytics (maybe this is obsolete for us). * Network scanner (we can plan this for the future if it is not supported now). For what I can tell most performance tabs in Pathweft use to timecharts, and even Glasswire does that, but your integration does not. So please Traffic Monitor and GlassWire Protect replicas using Pathweft theeming and design are a must. You can decide to leave them as part of the perfomance feature, but at least improve the management & analysis capabilities."

The design reference is GlassWire's own interface, from the owner's screenshots of
2026-12-04 (kept privately under .local; they show his apps, addresses and names, so
they are described here only generically): a top tab bar (Traffic Monitor, Protect, Log
Analysis, Network Scanner, Hardware Resources); a Traffic Monitor with a filter panel of
apps, a graph / columns switch, a range choice, a large download/upload area
chart (download and upload drawn over each other) with event pins, a bottom summary (down and up totals with rates, total, WAN and
LAN with proportion bars) and an overview strip with a draggable range; a columns mode
of ranked Apps, Hosts, Traffic Type and Countries with proportion bars and "+N more";
and a Protect table with a firewall switch, a mode, search and filter, and per app
icon, name, In and Out Allowed/Blocked, version, hosts, down and up rates and a traffic
bar. Since S120 (NET-36) Pathweft's version takes GlassWire's panels, layout, controls and
features and draws them in Pathweft's palette, fonts and surfaces (the owner: "I want
GlassWire but adapated to PathWeft to make it look native"); it reuses Pathweft's chart
geometry (PerformanceHistoryChart SmoothRuns, the PerformanceTimeline navigator).

This stage revises NET-01 and NET-07: the service now changes firewall state, but only
through Protect's explicit per-app actions (NET-19), and the pipe gains the Protect
operations, accepted only from the installed Pathweft. NET2's firewall outline (section 4)
is superseded for this stage by Windows Firewall rules (NET-19), the mechanism GlassWire
itself uses for its blocks; a WFP sublayer stays a later option.

| ID | Requirement and acceptance |
| --- | --- |
| NET-14 | Network surface. A Network button in the main toolbar, beside Performance, is a mode of its own (the owner: "not to use the perfomance toggle"); since S118 it has its own widgets (NET-26) and the Network card is no longer one of the performance cards, and since S119 the button swaps the bottom strip to those widgets and a widget opens the view (NET-30). The view has tabs Traffic Monitor, Protect and Log, in Pathweft's style, and remembers the last tab for the session. Revised by S120 (NET-35): the view has no tab strip; the three widgets Traffic Monitor, Protect and Network Scanner are its tab selectors, and Log is dropped with GlassWire's Log Analysis. |
| NET-15 | Traffic Monitor graph. A stacked smooth area chart of download and upload over the chosen range (5 minutes, 1 hour, 24 hours, 7 days, 30 days, 12 months), drawn with Pathweft's history chart geometry: download in the accent colour, upload in the second transfer colour, upload stacked above download. 5 minutes uses per-5-second buckets from the fine tier (NET-07 `series` with `step`); the other ranges use the service's tiers. Recorded gaps are drawn blank. Hover shows the bucket's time, download and upload. Event pins mark apps' first network activity in the range (count badge; tooltip lists the apps). An overview strip under the chart shows the whole range; dragging on it or on the chart narrows the shown window, and the totals, apps and columns follow the narrowed window. A pause button freezes the 5-minute view; otherwise it refreshes every 5 seconds, no more often. A y-scale choice (Auto or a fixed ceiling) as GlassWire's. Revised by S120 (NET-34, NET-36): download and upload are drawn over each other as in GlassWire's graph (not stacked); the view opens on 24 Hours; it reloads every 5 seconds in the 5-minute range and every 60 seconds otherwise, and Pause holds any range. |
| NET-16 | Apps filter panel. A left panel (shown by Filter, hidden by its close button) lists "All apps" and every app with traffic in the range, with icon, name and down and up totals, a search box and a sort (total, down, up, name). Choosing an app filters the chart, summary and columns to it. |
| NET-17 | Summary. Download total and current rate, upload total and current rate, the range total, and Internet (WAN), LAN and Tailscale totals, each with a down/up proportion bar; since S118 shown by the Network view's gauge and scope-bar widgets (NET-28, NET-29) instead of a row under the chart. Loopback and Tailscale tunnel overhead are excluded and the tooltip says so. Revised by S120 (NET-36): the gauge and the scope bars sit under the graph, as GlassWire's summary row, with the navigator below them. |
| NET-18 | Columns mode. A switch beside the range shows, instead of the graph, four ranked columns for the range and app filter: Apps, Hosts (name or address, scope), Traffic type (protocol and port named by a fixed table: HTTPS, HTTP, DNS, QUIC, SSH, IMAPS, SMTP, SMB, RDP, mDNS, NTP and others; unknown ports as "TCP 1234") and Scope (Internet, LAN, Tailscale, Local). Each item shows its total and a down/up proportion bar; each column shows the top 8 and a "+N more" that expands it. Hosts and traffic types come from the fine tier and say so when the range is older than it. Countries are not available (no GeoIP data source): tracked as GitHub issue #26. Revised by S120 (NET-36): Columns keeps the navigator; traffic types use the long protocol names ("Hypertext Transfer Protocol over SSL/TLS (HTTPS)", "Domain Name System (DNS)"), unknown ports as "Other". |
| NET-19 | Protect. A table of apps (all apps the service knows, filter All, Active in range, Blocked): icon, name, publisher and version, In and Out pills (Allowed or Blocked; a click toggles), top host and "+N" host count over the last 24 hours, current down and up rates, and a traffic bar of the range total. Search and filter as GlassWire's. A Protect switch turns all of Pathweft's block rules on or off without forgetting them; mode "Click to Block" (others tracked as an issue). A block is a Windows Firewall rule created by the service for the app's executable path, named "Pathweft Protect" with the app id and direction, verified by reading it back; unblock removes it. Refused with a stated reason: apps without a path (System, svchost groups, guests, tunnel overhead, name-only), Windows' and Pathweft's own components that keep the network working (svchost.exe, lsass.exe, services.exe, tailscaled.exe, tailscale-ipn.exe, pathweft-netd.exe, Pathweft.exe). The rules persist when the service stops; uninstall removes them; `pathweft-netd protect-reset` (administrator) removes every Pathweft Protect rule without the UI. Protect operations are accepted only from a pipe client whose executable is the installed Pathweft.exe beside the service. Pathweft sends them only from the Protect tab's own controls (a click on a pill or the switch); no MCP tool, command-line mode or automation entry sends them. The image check proves which executable connected, not who drove it: a process of the same user that starts or injects into Pathweft could still ask for blocks. That is accepted for this stage because the operations can only add or remove Pathweft's own block rules for known app paths (never the never-block list), and the Glasswire thread's review of 2026-12-04 recorded it. S117 revises this: allow rules exist only as faithful copies of GlassWire allow rules made by the owner-started migration (NET-23), and folder blocks add block rules for the programs in a folder (NET-24). Firewall changes are tested only in a disposable Windows Sandbox guest, never on the owner's firewall. Revised by S120 (NET-37): GlassWire's bar and columns; Windows Firewall's default block shown on the pills. |
| NET-20 | Log. A day-grouped list of apps' first network activity (from `apps` first_seen; newest first): time, app, publisher or "unsigned", path origin (build and scratch, or not), with the NET-11 mute and snooze. GlassWire's version-change events are not recorded (NET-03 keeps one identity across updates); the owner called this tab "maybe obsolete", so it stays this small. Superseded by S120 (NET-37): the by-day log is dropped with GlassWire's Log Analysis (the owner: "Log Analysis is a bit uselesss"); the new-app digest with mute and snooze stays as a card in Protect. |
| NET-21 | Help and release. HelpWindow and whatsnew describe the Network button, the three tabs, how blocking works (Windows Firewall rules, explicit only, removed on uninstall) and the reset command, in the same release. Verification: Rust unit tests for the new operations and the rule commands; the network scenario extended to the new view; a Sandbox guest run of block, read back, Protect off/on, unblock and reset with the installed build; the view compared with the reference screenshots. |
| NET-22 | Rules optimizer. The owner: "we need to have an optimizer in place to make sure that we don't end with conflictive system and pathweft rules." Protect reads every Windows Firewall rule read-only (Windows, GlassWire, user and Group Policy rules) and (1) shows each app's effective state: an In or Out pill says Blocked when any enabled block rule matches the app's program file and direction, names that rule in its tooltip, and says "Blocked: <networks>" when the block applies only to some network profiles; (2) never creates a duplicate: one Pathweft rule per app and direction, read back after each change; clicking a pill another rule already blocks creates Pathweft's own rule, so the owner's intent is kept if the other rule is later removed, and allowing an app another rule blocks says that rule still blocks it; (3) offers Pathweft's own rules for program files no longer on disk for removal (Remove stale rules); (4) a Rules report counts rules by owner, duplicates, rules naming missing programs, allow rules a block overrides, Group Policy rules and stale Pathweft rules, and opens Windows Defender Firewall; (5) Group Policy rules are read as locked; (6) profiles as in (1). Pathweft changes or removes only rules it created; changing or migrating other programs' rules (GlassWire's) is a separate explicit owner action with preview and undo (NET-23..NET-25, S117, GitHub issue #29). Verification: the network scenario with fixed rules (effective state, intent rule, warning, stale removal, report counts, policy parsing); a packaged check reading the host's rules read-only (counts only). |

Tracked as GitHub issues (owner: "we can plan this for the future"): Network Scanner (#25; its first
version is S120, NET-38; vendor names and device types are S125, NET-43, and the issue keeps new-device
alerts); countries and the map (#26, S125, NET-39 and NET-40); VirusTotal column (cloud lookups, opt-in
like NET5, #27); Protect modes "Block all" and "Ask to connect" and firewall profiles (#28). Migrating
GlassWire's rules with preview and undo (#29) is stage S117, section 3b.

## 3b. Requirements (GlassWire rule migration and folder blocks, stage S117)

GitHub issue #29. The owner asked for Protect to take over GlassWire's firewall rules and
answered "go ahead" to starting it. His rule for the move, relayed by the Glasswire thread
on 2026-12-04: "The golden rule is to not loose any service availability, unless you can
provide a reason not to allow the currently allowed programs, everything else should
remain with the same behavior as now". He also decided that one vendor's suite, which
GlassWire's and other rules block today, stays blocked. Earlier: "we need to have an
optimizer in place to make sure that we don't end with conflictive system and pathweft
rules." Allow rules are therefore limited to recreating GlassWire's existing allows; no
other allow rule can be created. The design inventory (counts only, no names) is in the
public comments of #29; the owner's rule lists stay private.

| ID | Requirement and acceptance |
| --- | --- |
| NET-23 | Migration engine. GlassWire's rules are the Windows Firewall rules in group "GlassWire". The owner starts the move from Protect's GlassWire rules card; Pathweft stages the plan (NET-25) with the service in chunks (`protect_migrate_stage`), starts it (`protect_migrate_start`) and follows it (`protect_migrate_status`); the service runs it in the background as SYSTEM. The service refuses to start while Protect is off (the kept blocks would be inactive) or while another move runs. The job (1) exports the whole policy (`netsh advfirewall export`) and writes a JSON backup of every rule it removes with all properties, in the service's ACL-protected data folder; (2) takes for removal only rules named in the plan whose group is "GlassWire", whose name is unique, that name a program and have any protocol, port, address and interface and no service or edge traversal, and reports every other named rule as skipped with the reason; (3) validates every create against the rules it takes: same program string, direction and action, and profiles covered by the union of those rules' profiles; a create without such a source fails the job before any change, so a forged request cannot open anything new; (4) creates the Pathweft rules ("Pathweft Protect m<stamp>-<n> <dir>", group "Pathweft Protect", any scope) and reads each back, rolling back its creates on a failure; (5) removes the taken rules and reads back that none remains. Created rules are recorded as Pathweft's own (origin `migration:<stamp>`); kept blocks count in the In and Out pills, their tooltip says they were kept from GlassWire, and clicking one removes it (`protect_rule_remove`, only for migration rules). Protect off turns kept block rules off like the others; kept allow rules stay on (golden rule). Undo (`protect_migrate_undo`) recreates every backed-up rule still missing with its original properties, removes that move's Pathweft rules and reads both back; uninstall leaves GlassWire's rules removed unless Undo ran first, and Help says so. |
| NET-24 | Folder blocks. "Block folder" (incoming, outgoing or both) blocks every program (`*.exe`, recursively, reparse points skipped) in a folder with one Pathweft rule per program and direction ("Pathweft Protect f<folder> <n> <dir>"), at most 5,000 programs. Refused: relative paths, missing folders, whole drives, the Windows folder and folders overlapping Pathweft's own; the never-block list applies. The service checks blocked folders at start and every 10 minutes, adds rules for new programs and removes rules for programs no longer there. Rules lists the folders with their rule count and a Remove button that deletes the folder's rules. Protect off/on, uninstall and `protect-reset` include folder rules. |
| NET-25 | (Revised by NET-55: rules limited to an app container or to listed users; by NET-60: which programs count as no longer on disk.) Preview, plan and check. The plan is computed in Pathweft from all enabled rules and the profiles' default actions (local policy, overridden by Group Policy): for every program, direction and network profile GlassWire's removable rules touch, the outcome (blocked, allowed, partly allowed) with and without them. Where removing them changes the outcome, a Pathweft rule with the same program, direction, action and those profiles keeps it, with the reason (the default would allow it; GlassWire's block overrides another rule that allows it; no other rule allows it and Windows blocks incoming traffic by default). Every other removable rule is dropped and counted: programs no longer on disk, disabled rules, rules the defaults or other rules already decide. Rules limited to ports, addresses, services or interfaces stay in place and are listed. The card shows the summary, every kept rule with its reason and every rule left in place before anything changes, and warns while GlassWire runs (its service may add its rules again). After the move Pathweft reads the rules again and recomputes every recorded outcome: "Check: identical" or the outcomes that changed and GlassWire rules still present. Verification: the network scenario with fixed rules covering each case (kept outgoing block, block overriding another allow, GlassWire-only incoming allows with their profiles, redundant, missing, disabled, port-limited, a block and allow split by profile), the request contents, the identical check and a changed outcome, Undo, the kept-block pill and folder blocks; Rust unit tests for staging, refusals and the result import; a packaged check computing the host's plan read-only (counts only); a Windows Sandbox guest run with the installed build: fixture rules in group GlassWire for copies of curl, the move, connections allowed and blocked as before, Undo, folder block and its re-check, and reset leaving no Pathweft rules. The owner's firewall changes only when he clicks Move to Pathweft in the released app. |

## 3c. Requirements (a Network view of its own, stage S118)

The owner on 1.1.150, with screenshots of the Network view and of GlassWire's own controls:
"What is the point in having a network button that basically proxies the click on the
perfomance button? Consider instead creating 3 widgets for the network monitor using the
current widget, [GlassWire's usage gauge] & [GlassWire's WAN and LAN bars]. Decouple network
configuration from perfomance monitoring for now. A lot of empty space at the top: [the
Network view]. Try to use buttons inspired in what GlassWire uses [GlassWire's segmented
graph, columns and map switch] no need to reinvent the wheel when I gave you exact
references." Earlier, with Windows' wired network icon: "Use this icon instead".

| ID | Requirement and acceptance |
| --- | --- |
| NET-26 | Network decoupled from Performance. The Network button selects the Network mode, separate from Performance (since S119 it shows the widgets and a widget opens the view, NET-30): Performance shows only the CPU, RAM, GPU, Drive I/O and Folder I/O cards (no Network card), and the Network view shows, in place of the performance cards, three network widgets in the performance cards' style: the Network card (current rate with download and upload and its graph), the usage gauge (NET-28) and the scope bars (NET-29). The Performance and Network buttons switch between the two; each leads back to the files when clicked again, and Back to files in the Network view returns to the files. The network service is polled only while the Network view shows. The Network button shows Windows' wired network glyph (a monitor on its stand with a network plug, the cable forming its right edge). Verification: the network scenario (the mode, the three widgets in order and style, Performance's five cards without network widgets, switching both ways, Back to files). Revised by S120 (NET-35): the three widgets are Traffic Monitor (the Network card), Protect and Network Scanner; the gauge and scope bars move under the graph (NET-36); the network service is polled while the widgets show, with or without the view (NET-33). |
| NET-27 | Compact header and GlassWire's buttons. The Network view's title, its tabs (Traffic Monitor, Protect, Log) share one header row (Back to files is the window's caption button left of Minimize, issue 112, spec 1.203) (no caption line, no separate tab row, a small top margin); the tabs and the Traffic Monitor's Graph/Columns switch are segmented pills modelled on GlassWire's switch: segments in one rounded pill on a muted track, the selected one filled, Graph and Columns icon-only with tooltips. Verification: the network scenario (one header row at most 40 px high with one pill; the graph/columns pill with two segments; the analysis card's top padding) and the captures reviewed against the owner's screenshots. |
| NET-28 | Usage gauge widget, after GlassWire's: download total with its arrow and current rate at the left, upload total and rate at the right, a half ring in the middle with the download share (accent colour) followed by the upload share (the second transfer colour) and the total inside it; the totals are those of the chosen range or narrowed window and of the chosen app, if any, as NET-17's; a caption names the app (or all apps) and the range. Clicking it shows the Traffic Monitor graph. Verification: the network scenario (texts and shares against the loaded totals). Revised by S120 (NET-35): shown under the Traffic Monitor graph instead of as a widget. |
| NET-29 | Scope bars widget, after GlassWire's: WAN, LAN and Tailscale, each with its total and a bar proportional to the largest scope, split into download and upload; the caption names the period (the last minute in the 5-minute view, as NET-17's split). Its tooltip keeps the Internet, LAN, Tailscale and Local split. Clicking it shows Columns. Verification: the network scenario (the three rows and their values). Revised by S120 (NET-35): shown under the Traffic Monitor graph instead of as a widget. |

## 3d. Requirements (the Network button works like Performance, stage S119)

The owner on 1.1.151: "Please can you care more about the integration? Why do you need to break all
rules? Since when clicking on the button directly opens any window?" On the widgets: "Also not only
these strips [the three widgets] are not consistent in scale or height between them, they are also
taller than the other pills in the rest of the app" and "You even have in the reference the color
stripe starting at the right of the network metric, yet you pushed it down in Pathweft".

| ID | Requirement and acceptance |
| --- | --- |
| NET-30 | The Network button follows Pathweft's toolbar rule: a toolbar button swaps the bottom strip and never opens a view by itself. The Network button swaps the bottom strip to the three network widgets (NET-26) and leaves the files in the main pane; clicking it again returns to the folder statistics, and from Performance it swaps the performance cards for the network widgets (closing Performance's analysis). Clicking a widget opens the Network view in the main pane (the Network card on the last tab, the gauge on the traffic graph, the bars on Columns); Back to files returns to the files and keeps the widgets, as the performance analysis keeps the performance cards. The widgets load their figures while they show, with or without the view. Verification: the network scenario (the button shows the widgets with the files, a widget opens the view, Back to files keeps the widgets, the button returns to the folder statistics, from Performance's analysis) and Help. |
| NET-31 | The three network widgets match the performance cards: each widget is exactly the height of a performance card at the same width, the gauge's download and upload figures use the cards' value size (20, 16 compact, 11 tight), and the WAN, LAN and Tailscale widget shows one line per scope, the label and figure first and the bar starting to their right on the same line (the owner's reference), with the labels and figures aligned across the lines. Verification: the network scenario (widget heights equal the CPU card's height; each bar starts right of its figure within its line) and captures. Revised by S120 (NET-35): applies to the Traffic Monitor, Protect and Network Scanner widgets. |

## 3e. Requirements (GlassWire's features in Pathweft's look, stage S120)

The owner on 1.1.152 (2026-12-05): "Why most of the perfomance widgets work constanlty [...] But the
network one appears empty each time?", "Why last 5 minutes, why did I gave you the screenshots?",
"Why are you providing integrations that don't validate against them?", "I mean, I want GlassWire but
adapated to PathWeft to make it look native. I want all features and panel, the ones that don't
represent discarded integrations, from GlassWire but into the color scheme, fonts... from PathWeft.
With the widgets support and so on..." and "For example, ideally,  the widgets should be 1 for Traffic
Monitor, 1 for Glasswire Protect and 1 for Network scanner. And those would be our tab selectors. Log
Analysis is a bit uselesss and we already have Hardware Resources". On the toolbar (TOOLBAR-03 in
SPECIFICATION.md): "Clicking on the buttons while still in the folder explorer shouldn't disable any
toolbar button, only when the actual panels load, not during the widgets only phase."

The design reference is the owner's GlassWire screenshots (section 3a), compared feature by feature
with captures of the built view before release. Colours stay Pathweft's: download in the accent
colour, upload in the second transfer colour.

| ID | Requirement and acceptance |
| --- | --- |
| NET-32 | Found by the product thread (cause of the empty view): a request to the network service cancelled while its answer was on the way left that answer in the pipe, and the next request read it, so the view showed nothing or the wrong data. The client discards the connection on cancel, so every request reads its own answer. Verification: the network scenario (a cancelled request, then a request that gets its own answer). |
| NET-33 | The Traffic Monitor widget's graph is continuous like the performance cards': when the widgets appear, the last hour is seeded from the service's fine tier, polling continues while the widgets show, and the line has no gaps between polls. Verification: the network scenario (the seeded history is one continuous line). |
| NET-34 | Ranges as GlassWire's: 5 Minutes, 1 Hour, 24 Hours, 7 Days, 30 Days and 12 Months, opening on 24 Hours. The view reloads every 5 seconds in the 5-minute range and every 60 seconds otherwise; Pause holds the graph in any range and resuming reloads it. Verification: the network scenario (opens on 24 Hours; no reloads while paused; resume reloads). |
| NET-35 | Widgets as tab selectors: the network widgets are Traffic Monitor (the current rate and its graph), Protect (firewall switch state, blocked apps, new apps this week) and Network Scanner (online and known devices, last scan). Each opens the Network view on its tab and marks it selected; while the view is open, another widget switches the tab. The view's header is one row with the title and no tab strip; Back to files is the window's caption button (issue 112, spec 1.203). Log is dropped (GlassWire's Log Analysis, the owner: "a bit uselesss"), and Hardware Resources is covered by Performance. Verification: the network scenario (each widget's figures, opening and switching tabs, the header) and captures. |
| NET-36 | Traffic Monitor as GlassWire's: download and upload areas drawn over each other with the scale and Pause on the plot and first-activity pins on the curve; under the graph the gauge and the WAN, LAN and Tailscale bars, then the navigator; the apps filter panel; Columns with the long protocol names, keeping the navigator while the graph and gauge row step aside. Verification: the network scenario (Columns keeps the navigator) and captures against the references. |
| NET-37 | Protect as GlassWire's: one captioned bar with the Firewall switch (a sliding switch), Firewall Mode (Click to Block), Search and Show, with Rules on the right; columns Apps, In Connections, Out Connections, Version, Hosts, download, upload and Traffic, sorted by hosts; pills with GlassWire's shape and a chevron. An app Windows Firewall blocks by default (no allow rule on the current network while incoming connections are blocked by default) shows Blocked with the default as the reason; Allow on that pill adds Pathweft's own allow rule (NET-76, spec 1.178; before it, the pill sent nothing). The new-app digest is a card in Protect (superseded by NET-42 in S125: no card; First Seen and Last Seen columns). Verification: the network scenario (default blocks, an allow rule lifting it, the default-only pill, sort order) and captures. |
| NET-38 | Network Scanner v1: Scan sends an ARP request to every address of the selected adapter's IPv4 subnet (prefix 30 or shorter, at most a /24; single-address adapters such as Tailscale's are not offered) and lists each device with name, IP, MAC, Last Seen and First Seen, online ones marked; devices are kept by MAC in the profile (network-devices.json) and offline ones stay listed, dimmed. Search filters by name, IP or MAC. Auto-scan, off by default, scans every 10 minutes while Pathweft runs. Nothing is scanned until Scan is clicked or Auto-scan is on; tests use fake adapters and answers and never scan a real network. Vendor names and device types are S125 (NET-43); new-device alerts stay GitHub issue #25. Verification: the network scenario with fakes (nothing scanned until Scan, the listed devices, kept by MAC, offline dimmed, the stored file, Auto-scan off). |

## 3f. Requirements (map, countries, per-app filter, Protect seen columns, device names, stage S125)

The owner on 1.1.153 (2026-12-05), with GlassWire screenshots: "much better, still missing the world
map."; on Protect's new-apps card: "the log on top is not a good idea, and there is no way to dismiss
it? I would probably just add a first/last/total seen column into the table"; on the Network Scanner
listing every device as "Generic", beside GlassWire's scanner: "not everything can just be generic,
[...] It seems to be missing a translation table."; then a screenshot of GlassWire's map ("world map")
and one of its Columns view with an app selected ("per app filter").

The references: GlassWire's map is a third view beside the graph and the columns: country shapes in
grey shades, arcs from the home country to the countries with traffic, numbered markers, a Live
Connections switch, zoom buttons, the Filter and the range as in the graph; the gauge row and the
navigator stay under it. Its Columns view has the apps list at the left ("All apps" first, then each
app with download and upload), with a WAN & LAN choice, sort, search and close in its header;
selecting an app shows that app's Hosts (each with a country flag), Traffic Type and Countries (flag,
name, size), each with a proportion bar, and an export button beside the range. Its scanner lists a
type icon, Name, Description (maker, and model when known), System, IP, MAC address, Last Seen and First
Seen, offline devices dimmed.

All lookups run in Pathweft from data shipped with it: nothing is sent to an online service, and the
network monitor service is unchanged, so DELIVERY-07 keeps it running across this update. The owner's
network data (hosts, apps, addresses, devices) stays out of public text; tests use fixed public or
documentation addresses and fake devices, and never scan or probe a real network.

| ID | Requirement and acceptance |
| --- | --- |
| NET-39 | World map. A third segment (a globe) in the graph/columns pill shows a world map of the range's internet hosts for the selected app (or all apps): every country's outline in Pathweft's surface shades, countries with traffic in a lighter shade by their share, an arc in the accent colour from the home country (Windows' location setting) to each country with traffic, and at each country a marker with its host count; hovering a country or marker shows the country's name, host count, download, upload and its top hosts. Live Connections shows only hosts of the last 2 minutes and refreshes with the graph's reload; zoom buttons, the mouse wheel and dragging zoom and pan, double-click resets. Filter and the range work as in the graph; the gauge row and navigator stay under the map. Hosts come from the service's `hosts` operation (up to 1000 per load, the largest first; the map's accessible name says when the list was cut; NET-49 removes the visible caption). LAN, Tailscale and loopback hosts are not on the map. Verification: the network scenario with fixed public addresses (countries, markers and counts, arcs from the home country, Live Connections asks for the last 2 minutes, zoom changes the view, the per-app request) and captures. |
| NET-40 | Country data offline. An IP-to-country table (DB-IP IP to Country Lite, CC BY 4.0, credited "IP Geolocation by DB-IP" in Help and the licences), country outlines (Natural Earth, public domain) and flag icons ship inside Pathweft, with their sources, dates, licences and the generator in the repository (vendor/NetworkData, scripts/build-network-data.py). Lookups need no network and give no country for private, documentation, LAN or Tailscale addresses. Verification: the network scenario (fixed public addresses resolve to their countries, private and documentation addresses resolve to none, flags load) and the package-members check. |
| NET-41 | Per-app filter as GlassWire's. The apps panel's header has a WAN & LAN choice (WAN & LAN, WAN, LAN; it filters the hosts, the countries and the map; LAN includes Tailscale), sort, search and close. In Columns the apps panel is the left column (collapsible, NET-45), and the columns are Hosts (each with its country's flag), Traffic Type and Countries (flag, name, size), each with its proportion bar, for the selected app or All apps; the app totals are the range's, not split by WAN and LAN, because the service keeps per-app totals by interface. Export beside the range saves the shown columns (hosts with country, traffic types, countries) and the app totals as a CSV file chosen by the owner. Verification: the network scenario (selecting an app asks hosts and ports for that app, the Countries column and flags, WAN and LAN filtering, the export file's rows) and captures. |
| NET-42 | Protect without the card. The new-apps card above the table is removed (NET-37 revised). Protect gains First Seen and Last Seen columns after Version (the earliest and latest activity of the program's identities, from the service's `apps` operation), with the existing Traffic column as the total; the owner's "first/last/total seen" is read as these three. Show gains "New apps" (programs first seen in the last 7 days), and a new program to review is marked in First Seen with the reason in its tooltip. Each row's context menu has "Snooze notices for 7 days" and "Mute notices" (or "Unmute notices"); notices and the Protect widget's "new this week" stay as NET-11 and NET-35. Verification: the network scenario (no card, the columns' dates, the New apps filter, the review mark, mute and snooze from the row menu stored in the profile) and captures. |
| NET-43 | Device names, makers and types. After the ARP scan, the scanner asks the devices that answered for their names and descriptions, on the selected adapter only: NetBIOS name, mDNS (host name and advertised services), SSDP/UPnP (friendly name, manufacturer, model; the description is read only from the device's own LAN address) and reverse DNS. The maker comes from the IEEE MAC address registry shipped with Pathweft (vendor/NetworkData) through a reviewable brand table that turns registry names into everyday ones (for example Seiko Epson to Epson, ASUSTek Computer to Asus, ZTE Corporation to ZTE, HP Inc. and Hewlett Packard to HP); a randomised (private) MAC address says so. The device type (computer, phone, tablet, TV, cast device, printer, router, e-reader, speaker, storage, smart home, game console) and System (Windows, Android, iOS or macOS, Tizen, webOS, Linux) come from fixed rules on these answers, the gateway address and the maker. Columns: type icon, Name, Description ("maker, model" or the maker), System, IP, MAC, Last Seen, First Seen; the name falls back to the type and then the maker, never "Generic" when anything is known. What a device once told is kept with it in network-devices.json. Verification: the network scenario with fake scan and probe answers (names, descriptions, systems, types and icons by the rules, the brand table, a private MAC, the gateway as router, nothing probed until Scan) and unit checks of the registry and brand table; probes are never sent to a real network in tests. |
| NET-44 | Help and release. HelpWindow and whatsnew describe the map, the country data and its credit, the per-app filter and export, Protect's columns and the device names, in release 1.1.155, with the network monitor service unchanged (DELIVERY-07). Verification: the Help text checks and the packaged checks. |

### Collapsible apps panel, map arrows and a country's hosts (stage S126)

Owner on 1.1.155, 2026-12-05: "the app filter should be collapsible. Glasswire has a floating filter button"; "The global map you created is missing row animations and the switch is a bit pixelated [his screenshot of the graph/columns/map switch]. Clicking on a country should show [his GlassWire screenshot: a country's list]"; "The global map should show animated arrows and they should pulsate when a live connection update refreshes a country". The GlassWire screenshot's list: the flag and "Country (N hosts)", columns Apps, download and upload, an All row, then each host with its flag, an app icon with "+N" and its download and upload. "Row animations" is read as the arrows of the second message.

| ID | Requirement and acceptance |
| --- | --- |
| NET-45 | Collapsible apps panel in Columns. The apps panel keeps its close button in Columns as on the graph and the map; closing it gives Hosts, Traffic Type and Countries the full width and shows the Filter button (filter glyph and "Filter") at the left of the toolbar, and Filter opens the panel again with the chosen app kept. Opening Columns shows the panel (unless it was closed: NET-51). NET-41 revised (the panel no longer stays open). Help and whatsnew describe NET-45..NET-50; release 1.1.156. Verification: the network scenario closes the panel in Columns (Filter shows, the columns keep the chosen app) and opens it again with Filter; a capture; the Help check. |
| NET-46 | Map arrows and pulses. Arrows run along every arc continuously while the map is shown (revised by NET-52: arrows only while an arc draws in; live activity is the pulsing line): towards the home country in the download colour (Accent) where the country's download is at least its upload, outwards in the upload colour (TransferWarn) otherwise. With Live Connections, a refresh of the same view (same app, WAN & LAN choice) that changes a country's download or upload, or brings a new country, pulses that country for about 1.4 s: its arc and arrows grow and a ring spreads from its marker. Turning Live Connections on, choosing another app or WAN & LAN pulses nothing. Only the arcs, arrows and markers are drawn again per frame, at most about 30 a second, and none while the window is minimized. Verification: the shown map animates and draws its arrows; turning Live on pulses nothing; a live refresh that changes one country pulses only it; a capture mid-pulse. |
| NET-47 | The graph/columns/map switch drawn crisp. The pill and its segments lay out on whole pixels, and clicking a segment leaves no ring around it; keyboard focus shows its own ring. Verification: the pill's layout rounding and the segments' keyboard focus style; the captures inspected. |
| NET-48 | A country's hosts, as GlassWire lists them. Clicking a country with traffic on the map (a click, not a drag) opens a list beside the click: the country's flag and "Country (N hosts)", the columns Apps, download and upload, an All row with the country's totals, then each of its hosts by traffic with its flag, the icon of the app that used it most, "+N" for its other apps (their names in the tooltip) and its download and upload; it follows WAN & LAN and Live Connections, scrolls, and closes with Esc, a click elsewhere or a change of view. The network monitor service's hosts answer lists the apps that used each host in the range ("apps", the app IDs); with an older service the Apps column stays empty. The service changes, so DELIVERY-07 builds pathweft-netd.exe again, retains that build as 1.1.156's and setup replaces the service once. Verification: the service's own test (each host's apps); the network scenario clicks two countries of the fake service and checks the title, the All row, the hosts and their apps with "+N"; a capture of the list. |
| NET-49 | The map laid out as GlassWire's (owner on 1.1.155, 2026-12-05: "this string doesn't belong there" [his screenshot: "53 countries · 945 hosts · the 1000 largest hosts" under the switch], then "how many times do I need to tell you to look the reference images!" [his GlassWire map screenshot]). No caption on the map (its count text stays the map's accessible name); the map fills the view from the top, under the toolbar, so Filter, the switch and the range float on it; country names as on GlassWire's map: every country with traffic under its marker, the others where the name fits inside the country without overlapping another name, in the muted colour; Live Connections shows its name and a small sliding switch (on in the accent colour); zoom is one pill with + then -. NET-39's caption is revised away. Verification: the network scenario (no caption in the view, the map spans the toolbar row, the switch, the zoom order, at least the two traffic countries named) and the map capture compared with his GlassWire screenshot. |
| NET-50 | Protect as GlassWire's. Owner on 1.1.155, 2026-12-05: "Run another comparation round. I am looking at the firewall menus [his GlassWire Protect screenshot] vs [Pathweft's Protect] and in Pathweft they are so \"all over the place\" that many doens't even exit in GlassWire"; "In the firewall more shouldn't be just text but a button [his screenshot of GlassWire's hosts list]"; "The traffic is also a timechart [his screenshot] not a total". The bar: captioned groups with GlassWire's larger captions and thin dividers: Firewall (a switch with ON or OFF inside its track; its tooltip carries the summary that was the status sentence), Firewall Mode, Search and a Filter button whose menu picks All, Active, Blocked or New apps (the Show list is gone); Pathweft's own rule tools (the report, Block a folder, GlassWire rules, stale rules, Windows Defender Firewall) are one Rules menu at the right (NET-22..NET-24 kept). The line under the bar shows only a click's result and warnings. Hosts: the busiest host's flag and name and a "+N more" button opening GlassWire's list of the app's hosts (flag, host:port, the app's icon, download, upload; scrolls, Esc closes). Traffic: a time chart of the last 24 hours per half hour, download (Accent) stacked under upload (TransferWarn); the total in its tooltip. Rates as GlassWire writes them (38 B/s, 2 KB/s). The list is grouped under a foldable "Active Apps" header (with All, "Inactive Apps" after it). Apps Pathweft cannot block keep their Allowed or Blocked colour with a shield instead of the chevron. The network service adds `app_series` (each app's download and upload per step from the fine tier, loopback out) and `top_ip` in `app_hosts`; DELIVERY-07 builds it again. Not copied: GlassWire's row checkboxes and expand arrows (their actions are not known), VirusTotal (#27) and Firewall Profiles (#28). Verification: the service's tests (app_series buckets, top_ip); the network scenario checks the switch, Filter, the Rules menu, the empty status line with the summary in the tooltip, the flag and +N more, the hosts list, the chart's half hours, the group and the shield; captures 4-protect and 4e-protect-hosts compared with the owner's GlassWire screenshots. |

### Traffic Monitor fixes (stage S129)

Owner on 1.1.158, 2026-12-06: "Small bugs, the filter in [screenshot] seems to reopen itself when I switch to the global view a few time"; "It live connections are disabled, were are the "animations" comming from [screenshot], they should reflect live activity, not history".

| ID | Requirement and acceptance |
| --- | --- |
| NET-51 | A closed apps panel stays closed. Once its close button collapses the apps panel, showing the map, the graph and Columns again keeps it closed (the Filter button stays) until Filter opens it; NET-45 revised (opening Columns showed the panel every time). Verification: the network scenario closes the panel in Columns, switches to the map and back twice, and finds the panel closed and Filter shown. |
| NET-52 | The map moves only for its lines appearing and for live activity. Owner, then: "The arrows in the animation are a bit too much, the should be used only during the starting line, intead of flashing  the arrows al already in place. And the ongoing activity should be just the pulsating line". An arc draws itself in when it appears (the map shown, another app or WAN & LAN, a new country in a refresh) in about 0.9 s, growing from where the traffic starts (from the country for downloads, from home for uploads) with an arrow head on its tip in the download (Accent) or upload (TransferWarn) colour; once drawn it is a plain line without arrows. With Live Connections, a country whose traffic a refresh changed pulses its line (thicker, brighter); no rings, no moving arrows. With nothing drawing in or pulsing the map runs no animation. NET-46 revised. Verification: the network scenario finds no arrows and no animation once the arcs are drawn, the arcs drawing in again when the map is shown again, and a live pulse without arrows. Help and whatsnew describe NET-51 and NET-52; release 1.1.159. |

### Graph events and GlassWire move fixes (stage S130)

Owner on 1.1.158, 2026-12-06: "interaction is missing in the traffic graph and hours looks very squared compared to the softer curves in glasswire" [screenshots: GlassWire's pin event cards, one with a strip of grouped pins]. NET-55 and NET-56: found by the "Network Index service" thread's review of the move on 2026-12-06 (counts from the live rules stay out of this document).

| ID | Requirement and acceptance |
| --- | --- |
| NET-53 | Pin cards, as GlassWire's event cards. A click on a graph pin opens a card above it (when the button is released over the pin, so the card stays open after the click; owner, 2026-12-15: "clicling on these elements is broken, they show the popup but unless I drag the mouse while it is pressed they will autoclose when releasing it"; S206, 1.1.235): the time, the event ("New app on the network"), a line on it (first network activity, the publisher or "Unsigned") and the app with its icon, a close button; Escape closes it. A group of pins shows a strip of up to 7 markers with previous and next arrows (and the Left and Right keys); the shown event's marker is underlined and the card says "N of M". A pin alone shows "i", a group its count; the pointer is a hand over a pin. NET-15 revised (the pin tooltip). Other GlassWire events (app info changed and the alerts) are issue #33. Verification: the network scenario opens the card of the hour's pin and pages a group of three. |
| NET-54 | Soft curves. The graph and the navigator draw download and upload as a monotone cubic through the bucket centres, flat for half a bucket at the ends of a run: peaks are round, never above a bucket's value or below zero, and gaps still break the curve. Verification: the network scenario draws a lone peak that reaches its value and is flat for under 6 px of a 20 px bucket. |
| NET-55 | Rule conditions in the move. Rules read their app-container and user conditions (LocalAppPackageId, LocalUserOwner and LocalUserAuthorizedList; AppPkgId, LUOwn and LUAuth in Group Policy). A program-less rule limited to a package or its owner applies to that app container only, not to every program; a rule limited to listed users is not any-scope (its block is not a full block, its allow is partial). The plan, its check after the move and the default-block state use this. NET-25 revised. Verification: a fixture with a Store app's incoming allow on Domain and Private beside a GlassWire-only incoming allow (kept on all profiles), and a listed users' outgoing block beside a GlassWire outgoing block (kept); Group Policy conditions parsed. |
| NET-56 | Kept rules outside the switch. The Firewall switch turns only Pathweft's own block rules (apps and folders) off and on; the rules the move kept (origin migration) stay as they are, so the move keeps GlassWire's behaviour. Help and the move's preview give the order: close GlassWire and stop its service, move, then uninstall GlassWire (its service re-adds the rules while it runs, and the move needs them); the card warns while the service runs and that resetting Protect removes the kept rules too. The network service is rebuilt (DELIVERY-07). Verification: a service unit test (the switch's rule list leaves out migration rules); Help, whatsnew and release 1.1.160. |

### Snappy widgets, scanner palette and review mark (stage S131)

Owner on 1.1.160, 2026-12-06: "Can you audit why the network button is not that snappy? The first time I click on it, I have to wait several seconds until the widgets populate and I cannot click on them (use them as tab) until after they are fully functional"; "[screenshot] [screenshot] the network scanner palette doesn't look right"; "[screenshot] I am not sure the unsigned notification belongs to the first seen field. You could probably add it as the process row header".

Audit by the product thread: the service answered the first load's requests in about 2.4 s in all, 1.5 s of it Protect's 24-hour hosts query, and every request took turns on one connection, so the Traffic Monitor waited behind Protect. On the UI thread, the first load read every app's shell icon one by one (Traffic Monitor and Protect), the country lookups waited for the country table to be unpacked, and Protect built its rows there, checking every enabled firewall rule for every program. A widget click then cancelled the loads already running and started them again. The scanner kept its online devices only in memory, so after a restart every device showed as offline: the whole list at half opacity with grey dots, and the widget said 0 devices.

| ID | Requirement and acceptance |
| --- | --- |
| NET-57 | Widgets usable at once. Entering Network mode does no blocking work on the UI thread: shell icons are read on a background STA thread, host rows (country lookups) and Protect's rows, stale rules and firewall report are built off the UI thread. Protect's loads read on a connection of their own, so they do not hold up the Traffic Monitor's requests (the service serves each connection on its own thread). The Traffic Monitor's poll asks for the live rate before seeding the hour, so its widget shows a value first. A widget click opens its tab at once, also while the widgets' loads run; a load still running is kept and finishes into the tab instead of being cancelled and restarted. Acceptance: with the fake service answering each request after 150 ms, the Protect widget clicked right after entering Network mode opens the Protect tab at once while the load runs, and that same load (not a new one) fills the rows. |
| NET-58 | Scanner palette as GlassWire's. A device is online when it answered the last scan (its LastSeen is the scan's time), so the state survives a restart. The list has GlassWire's status column first: a filled green dot (NetworkAllowed) when online, a ring in the muted colour when offline; then the type icon. Online rows use the list's bright text with the name in semibold; offline rows use the muted text (no half-opacity rows). Last Seen shows the date for every device. NET-38 and NET-43 revised. Acceptance: after a scan the offline device has a ring and muted text and an online one a filled dot, a semibold name and bright text; read again from the profile without a scan, the devices of the last scan are still online and the widget still counts them. |
| NET-59 | Review mark in the row header. The mark of a new program to review (NET-42) moves from First Seen to the end of the program's Apps cell, after its name, with the reason in its tooltip; First Seen shows only the date. NET-42 revised. Acceptance: a program to review shows the mark in its Apps cell and not in First Seen; a program not to review shows none. |
| NET-60 | A program the user cannot read stays in the move. Found by the Network Index service thread after the owner's move on 1.1.162: the plan's "program still on disk" test ran as the signed-in user, so a program under another account's profile (access denied) counted as no longer on disk and GlassWire's incoming block for it was dropped; the check after the move had the same blind spot and said identical. A program file counts as gone only when Windows says the file or its folder does not exist while the path's root (drive, share or volume) is available; access denied, sharing and other read errors, and a root that is not connected (an unplugged drive, an unreachable share) count as present. The plan, its check after the move and the Rules report use this test. NET-25 revised. Acceptance: a fixture plan keeps GlassWire's blocks for a program under an unreadable profile, a program on a drive that is not connected and a program on a share that fails to read, and drops only the program whose folder is missing on an available drive. |
| NET-61 | Repair of the last move. Pathweft reads the last move's backup from the service (`protect_migrate_backup`: the rules it removed and every rule it created, from its result and the store) and recomputes the plan with NET-60's test over the rules before the move; a rule the fixed plan keeps that is not among the created ones is missing. The card shows "N rule(s) missing from the last move" with the program, direction and action and an Add button; Add sends them to the service (`protect_migrate_repair`), which validates each against the backup exactly as the move does (same program, direction and action, profiles covered by the removed rules), creates them with the move's name prefix so Undo the move removes them too, reads them back, rolls back on a failure and records them with the move. A rule the owner removed after the move is not offered again. Acceptance: after a fixture move that dropped one block, the card offers that rule, Add sends exactly it, the card then says it was added and offers nothing, and the check stays identical; Rust unit tests for the backup, the repair job and the script's backup validation. |
| NET-62 | The move card as a dialog. Owner on 1.1.162 (relayed by the Network Index service thread): "I found the button, but it doesn't really render as a button and the dialogue box doesn't look right". The GlassWire rules card shows a title with a close button, a short introduction and the GlassWire warning, the figures as labelled rows, the kept blocks, kept allows and rules left in place as a table grouped by section (program, direction, networks, reason) and, at the bottom, Undo the move on the left and an accent "Move to Pathweft" button beside Cancel on the right, in Pathweft's dialog button styles. Acceptance: the card's buttons use the accent and secondary dialog styles, the table lists the plan's rows in their groups, and a capture of the card is compared with Pathweft's dialogs. |
| NET-63 | The apps panel starts closed. Owner on 1.1.165 ([screenshot] of Columns): "the filter should be disabled by default". The Traffic Monitor's apps panel (Filter) is closed by default in every view, Columns included, and its open or closed state is one remembered setting: Filter opens it, its X closes it, both are kept across views and restarts. This revises NET-41 and NET-45 (Columns no longer opens it by itself); NET-51 still holds. Acceptance: with a new profile the panel is closed with Filter shown, Columns opens without it, Filter and X change the remembered setting. |
| NET-64 | Live Connections remembered. Owner on 1.1.165 ([screenshot] of the map): "It doesn't remember the Live Connections togle, by default it should be enabled." The map's Live Connections switch is on by default and its state is remembered. Acceptance: with a new profile the switch is on; turning it off and on changes the remembered setting. |
| NET-65 | Faster Columns. Owner on 1.1.165: "the 3 columns take a while to load". Found by the product thread with a read-only timing probe against the installed service (24 hours of real data): the hosts answer took about 2.8 s at any limit because the service read the fine table twice (once for the scope totals, once for the list), the traffic types about 1.2 s, and the app asked for them one after the other on one connection and drew the columns only at the end. The service now answers hosts in one pass (the scope totals summed from the same rows; identical answers), the app asks for the traffic types on a connection of its own at the same time as the hosts, and the columns show as soon as each answer is in. Acceptance: a service unit test gives identical hosts, scope totals and first row with a limit and without; the scenario sees hosts and ports on different connections; the hosts time on the owner's PC is measured again after he installs. |
| NET-66 | The expanded app row in Protect. Owner on 1.1.165: "GlassWire is no longer installed, so for the epxanded app row you can use your guts on what could be useful." A click on an app's row (not its In or Out pills) expands details under it, and a second click folds them: Program (the path, publisher, version, first and last seen, Open file location, Show in Traffic Monitor filtered to the app), Firewall (incoming and outgoing state with the reason) and Hosts, last 24 hours (up to six hosts with flag, download and upload, and All N hosts opening the hosts list). The row stays expanded across refreshes; right-click no longer selects a row. Acceptance: the scenario expands a row and finds the three sections with at least one host, the row stays expanded after a refresh and folds when deselected; a capture of the expanded row is inspected. |
| NET-78 | The live rate is the traffic of now. Versions 1.1.217 to 1.1.230 stamped the seconds still in memory at a service stop near the largest 64-bit time; as "the newest second" those rows pinned the Traffic Monitor card, the live rates and the 5-minute app list to one old value, and the size cap would have cut the whole fine tier in one step. The service removes rows later than the year 9999 when it opens its store (an absolute bound, never the clock, so a PC with a wrong date keeps its history) and logs the count; `live` takes the newest second up to now (plus a minute) and sums only up to it; the size cap's step ignores times ahead of the clock; the final flush keeps each second's time. Verification: unit tests with such rows in every tier, a row ahead of the clock, and the final flush. |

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
kernel driver); GlassWire's cloud features (account, app popularity uploads); GlassWire's Log
Analysis (the owner on 1.1.152: "Log Analysis is a bit uselesss"; the new-app digest stays in
Protect, NET-37); Hardware Resources (the owner: "we already have Hardware Resources", Performance).

GlassWire's remaining monitors, alerts and options (issues #33 alerts, #34 recording settings, #35 graph options, #36
Protect and scanner options; found by the Network Index service thread's UI review): the owner, 2026-12-06, "Most of the
UI holes make no harm to implement them and keep them disabled in the settings." Each one ships as a setting that is off
by default, in stages after S130. Remote monitoring of another PC (#37) waits for the owner's decision.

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
- `series(start, end, step, app?)` with `step` (5-3600 s) and a range of at most 6 hours
  reads the fine tier into step-second buckets (tier `"fine"`); without `step` the tiers
  apply as before (S116).
- `ports(start, end, app?, limit?)` - traffic per protocol and remote port from the fine
  tier, with its coverage (S116).
- `app_hosts(start, end)` - per app: distinct remote hosts and the top host (name or
  address) by bytes, from the fine tier (S116).
- `protect_list` - Pathweft's block rules (app, path, direction, rule name, present in
  the firewall by readback) and whether Protect is on. `protect_set(app, dir, block)`
  and `protect_enable(on)` change them; both are refused unless the pipe client is the
  installed Pathweft.exe (S116, NET-19). From S117 `protect_list` also returns `extra`
  (rules kept from GlassWire and folder-block rules: rule, path, direction, action,
  profiles, origin) and `folders` (id, path, direction, rule count).
- `protect_migrate_stage(reset?, creates[{path, dir, action, profiles}], removes[names])`
  adds to the staged plan (reset clears it first); `protect_migrate_start` starts the
  staged move and returns its `stamp`; `protect_migrate_undo(stamp)` starts its undo;
  `protect_migrate_status` returns the current job (mode, stamp, state running, done or
  failed, result), the staged counts and every recorded move (stamp, removed, created,
  undone, undo available). `protect_folder(path, dir, block)` adds, changes or removes a
  folder block; `protect_rule_remove(rule)` removes one rule kept by a move. All are
  refused unless the pipe client is the installed Pathweft.exe (S117, NET-23, NET-24).
- `protect_migrate_backup(stamp)` returns the last move's removed rules (name, program,
  direction, action, profiles, enabled) and the rules it created (path, direction, action,
  profiles); `protect_migrate_repair(stamp, creates[{path, dir, action, profiles}])` adds
  rules the move should have kept, validated against its backup, with the move's name
  prefix (S133, NET-61). Both are refused unless the pipe client is the installed Pathweft.exe.
- Every request carries `v`; an unknown `op` or version returns `ok:false` with an error.

## 6. Tracked items

| Item | Status | Resolution condition |
| --- | --- | --- |
| NET-02 measurement gate | Done 2026-12-03 ([record](verification/2026-12-03-s106-net02-etw-measurement.md)); retransmits and the adapter tolerance not measured | Retransmits and the reconciliation tolerance measured by the NET1 service on its own counters |
| Deep GlassWire inspection | Partly done; service code deferred to NET2 planning | Done 2026-12-03: elevated read-only read of the stores, configuration and WFP state (research doc section 4). Failed 2026-12-03: unpacking its service executable in an offline Sandbox (Magicmida stopped with "No IAT reference found via reference search"; the pe-sieve fallback could not run because the service exited 4-6 s after start in the guest). Remaining: GlassWire's alert logic and callout use. Resolution condition: read before NET2 is planned, by a new unpack attempt or a decision that NET2 proceeds from the WFP state already read. NET1 does not depend on it. |
| MONITOR-04 revision | Done (specification 1.99) | - |
| Adoption into SPECIFICATION/plan | Done (specification 1.99; S106) | - |
