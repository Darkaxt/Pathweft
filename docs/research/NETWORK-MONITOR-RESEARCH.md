# Network monitor research summary

2026-12-02. Input to [NETWORK-MONITOR.md](../NETWORK-MONITOR.md) (draft). Five research
passes ran on 2026-12-01: two static REA studies of the installed GlassWire 3.10.1138
and three reviews of open-source projects. The detailed reports, REA Evidence bundles
and binary hashes stay local and untracked in `.local/research/network-monitor/`
(they contain decompilation detail of a commercial product and machine-specific
observations); this file records the conclusions and their limits.

| Local report | Scope |
| --- | --- |
| glasswire-capture.md | gwdrv.sys driver (decompiled), service interface, blocking |
| glasswire-data-ui.md | history file layout, IPC, cloud/local split, UI inventory |
| oss-driver-based.md | Portmaster, Fort Firewall, WinDivert (issue history) |
| oss-driver-free.md | simplewall, TinyWall, Minimal Firewall, Windows Firewall Notifier |
| oss-monitoring-history.md | Sniffnet, bandwhich, TrafficMonitor, vnStat, OpenSnitch, ETW accounting |

## 1. GlassWire, as far as it could be observed

- **Driver.** `gwdrv` (2.1.856) is a KMDF WFP callout driver (not NDIS) with 6 callouts:
  connection-start callouts for IPv4/IPv6 plus stream and datagram byte counting, and a
  mode that copies data out to the service. What the copied data is used for is not
  known (the service code is unread). It makes no block decisions and adds no filters
  itself; its device is accessible to SYSTEM and Administrators only.
- **Host names** come from the service's own reverse-DNS lookups (section 4), not from
  the driver.
  ChatGPT's earlier claim that GlassWire is driver-free was wrong.
- **Blocking** is ordinary Windows Firewall rules created by the service: one in/out
  pair per exact executable path (1,942 rules for 971 "apps"; 268 for VLC builds alone),
  redundant inbound blocks, and an unscoped `svchost.exe` rule. Blocks persist when the
  service is down.
- **History** is split into a catalog database and per-tier statistics files (1 s kept
  2 days, 30 s kept 62 days, 600 s never expired), keyed by app x remote host x port with
  address blobs repeated per row: about 3.9 GB in total on this PC.
- **IPC:** TLS on 127.0.0.1:20000 between the UI and the service.
- **Cloud dependency** is limited to licensing/account, opt-in usage uploads, updates,
  crash reports and VirusTotal; monitoring, history, alerts and firewall are local.
- **UI worth copying:** separate alert monitors (first activity, app changed, DNS/proxy/hosts
  change, ARP spoofing, internet lost, data plan), snooze and per-app mute, "while you were
  away", firewall change preview, Local/LAN/WAN split, CSV export.
- **TailD dependency:** TailD reads GlassWire's private SQLite and protobuf fields directly
  (1-second tier only, so about 2 days of reach) and joins rows to Control D DNS answers.

## 2. Lessons from open-source projects

- Driver-based tools (Portmaster, Fort, WinDivert) have long BSOD and network-breakage
  histories; Fort requires HVCI off. Portmaster's pend-until-decided design caused 5-10 s
  connection delays and offline boots.
- Portmaster's worst VPN/Tailscale/WSL breakage came from DNS takeover, not the driver.
- Only two features truly need a driver: a held-open "Ask to connect" and per-app speed limits.
- simplewall: maximum-weight sublayer with hard blocks overrides other WFP users
  (Tailscale included) and its uninstaller leaves filters behind. TinyWall programs WFP
  from a service at moderate weight with transactional rewrites - the model to follow.
- Security-log 5157 alerting is GPO-dependent and misfires; WFP net events identify app,
  service and package without audit policy.
- None of the driver-free firewalls keep traffic history; bandwhich/Sniffnet/nethogs poll
  socket tables and lose short connections. ETW Kernel-Network gives per-PID bytes for
  TCP and UDP (QUIC included) without a driver.
- vnStat's independent per-tier tables with retention caps are the model for bounded history.

## 3. Verified ETW facts (this PC, build 26200)

Kernel-Network keywords 0x10/0x20, TCP 10/11/26/27, UDP 42/43/58/59 with PID, size,
addresses and ports; Kernel-Process 1/2 with ProcessSequenceNumber; DNS-Client 3020 with
ClientPID. Still to be measured live (NET-02): header vs payload bytes, loopback, PID 4
attribution, receive direction, DNS PID semantics under TailDNS, retransmits, WSL mirrored mode.

## 4. Coverage limits and deferred GlassWire inspection

The GlassWire study was deliberately left incomplete. Two obstacles, both left in place
on purpose in this pass:

1. **No administrator rights were used.** `C:\ProgramData\GlassWire\service-full`
   (catalog database, statistics files, configuration, cloud database) and the live WFP
   filter set are readable only by administrators/LocalSystem. No rows, indexes, alert
   tables, expiry settings or WFP filters were read.
2. **Themida.** GWCtlSrv.exe, GWIdlMon.exe, GWEventLog.dll and the Qt client are
   Themida-packed: code is encrypted and imports are virtualized, so static REA analysis
   returns nothing usable. Only the unpacked driver was decompiled. Service behaviour
   (alert logic, "Ask to connect", hostname source, ETW use) is inferred from the driver
   interface, strings, logs, registry and firewall rules, not observed.

**Follow-up 2026-12-03.**

- Elevated read-only inspection (one administrator-broker approval; report
  `glasswire-elevated.md`): GlassWire resolves host names itself by reverse DNS
  (up to 5 resolvers, 600 s cache) into a `hostnames` table of about 825k rows; tier
  expiry is 2 days (1 s), 62 days (30 s) and none (600 s); 31,249 alerts never pruned;
  its WFP sublayers (weights 65535-65530) and filters are non-persistent, so monitoring
  exists only while the service runs; blocking is about 947 Windows Firewall rules that
  expand to about 11.4k of 19.2k host firewall filters; its configuration file is plain
  `Key = Value` text holding secrets unencrypted (administrator-readable only). On this
  PC Tailscale has no WFP provider or sublayer, only two Windows Firewall rules.
- Unpacking GWCtlSrv.exe in an offline Sandbox (report `glasswire-unpacked.md`): no dump
  was produced, so the service code is still unread. Magicmida, run with its own bundled
  injector, stopped with "No IAT reference found via reference search". The pe-sieve
  fallback needs a running process; the service exited (code 0) 4-6 s after start in
  the guest, and why is not known. Plugins and the UI were not attempted.

**Status.** Obstacle 1 is resolved (option (a) done). Obstacle 2 remains: the service
code (alert logic, use of the stream/datagram callouts and the copied data) is unread.
Resolution condition: read before NET2 (firewall control) is planned, by a new unpack
attempt or an owner decision that NET2 proceeds from the WFP state already read. NET1
does not depend on it.

Not known: per-table sizes of the catalog database; the source of GlassWire's threat
data; the driver's IOCTL codes; how the stream and datagram callouts are triggered when
no filter references them.
