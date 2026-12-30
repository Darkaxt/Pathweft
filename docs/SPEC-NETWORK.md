# Network Monitor Requirements

Part of [`SPECIFICATION.md`](SPECIFICATION.md). Network monitor, Protect, DNS, scanner and traffic analysis (S106).

### Network monitor (S106)

Owner request 2026-12-01/03: replace GlassWire (a subscription network monitor and
firewall front end) with a Pathweft feature, since everything it does is decided
locally, and give the removed companion a stable per-connection traffic source instead of GlassWire's
private database. The requirements NET-01..13 (stage NET1), the architecture, the API
contract and the later stages NET2 (opt-in firewall control), NET3 (the removed companion's Windows UI
as native panels) and NET4 (the Tailscale core as a service module) are in
[NETWORK-MONITOR.md](NETWORK-MONITOR.md), which is their authority; research and its
coverage limits are in [research/NETWORK-MONITOR-RESEARCH.md](research/NETWORK-MONITOR-RESEARCH.md).
Owner decisions carried by every NET stage: no third-party kernel driver; collection
in its own LocalSystem service module updated like the index service (CORE-42);
outbound traffic is never blocked by default; DNS is observed, never redirected;
connection-level rows for the removed companion's Control D correlation. NET-02 (a recorded live ETW
measurement) precedes accounting code. This revises MONITOR-04's no-service clause.
Specification 1.107 (owner request 2026-12-04, after 1.1.148): NET-14..22 (stage S116,
NETWORK-MONITOR.md section 3a) add a Network toolbar button and a Traffic Monitor,
Protect and Log modelled on GlassWire's own screens; Protect blocks apps only by the
owner's explicit action, through Windows Firewall rules the service creates; its rules
| MONITOR-30 | Owner, 2026-12-06, on 1.1.157, with screenshots of the CPU card ("23.4 min observed", then "23.6 min observed"): "I belive the performance widgets behave too weirdly, instead of rolling out showing the new perfomance records, they try to  fit the whole recorded window... so instead of progressing for the right they just mutate [screenshots]. They basically show the same measurement  all the time but with drawing variations? and this is not a music equializer". Each bottom card (CPU, RAM, GPU, Drive I/O, Folder I/O, Network) draws a rolling 60-second window at a fixed time scale: the newest sample at the right edge, older samples moving left by one second's width per second and leaving at the left; a shorter history fills only the right part. Every sample in the window is drawn (no per-pixel sample picking) and an automatic scale uses the window's samples only. The subtitle says "Ns observed" until a minute is observed, then "Last 60 seconds". System analysis keeps the longer history (MONITOR-06 still applies there). Found by the product thread: the cards stretched the whole recorded hour across the width and drew the first sample of each pixel column, so every new sample rescaled the line and changed which samples were drawn. Acceptance: the network scenario renders a card graph and checks that 30 seconds fill the right half, that a sample moves left by one second's width, and that after a minute only the last 60 seconds show. |
| COLS-08 | Owner, 2026-12-05, on 1.1.156, with a screenshot of a folder row showing 0 folders and 0 files while its preview listed its files: "more delayed update issues". A folder row's Content counts follow its size: when a shown folder's contents change, the counts are read again with the size (the index service answers both in one folder_sizes reply), and a folder outside the index that is measured again on disk is counted again. Found by the product thread: the index service held the right counts; Pathweft filled the cell once and never asked again. Acceptance: in the indexed-sizes scenario an indexed folder and a folder outside the index whose contents change show their new counts. |
| COLS-09 | Owner, 2026-12-07, on 1.1.166: "consider allowing me to drag the columns in the file explorer". In Details a column header can be dragged to a new place; the order is the view kind's from then on (COLS-03) and Name stays first. Found by the product thread: reordering was allowed, but the sort arrow made each header's content a panel of its own, which took the press, so WPF never started the drag; the header is now plain data shown through a template, and the sorted column keeps its arrow. Acceptance: in the existing scenario only the sorted header shows the arrow, and a press on a header's caption starts WPF's column drag for that header. A real mouse drag is checked by the owner after install. |
optimizer (NET-22) shows each app's effective state from all rules and changes only Pathweft's own.
Specification 1.108 (owner "go ahead" on GitHub issue #29, 2026-12-04): NET-23..25 (stage
S117, NETWORK-MONITOR.md section 3b) move GlassWire's firewall rules to Pathweft under the
owner's golden rule (no lost availability, everything else behaves as now), with preview,
a before/after check of every affected outcome and undo; allow rules exist only as copies
of GlassWire's allows; Protect gains folder blocks.
Specification 1.109 (owner request 2026-12-04 on 1.1.150): NET-26..29 (stage S118,
NETWORK-MONITOR.md section 3c) make the Network view a mode of its own, decoupled from
Performance, with three widgets (the Network card, a usage gauge and scope bars after
GlassWire's), a one-row header and GlassWire-style segmented pills; NET-14 revised.
Specification 1.110 (owner on 1.1.151, 2026-12-05): NET-30 (stage S119, NETWORK-MONITOR.md
section 3d): the Network button follows the toolbar rule and swaps the bottom strip to the
network widgets; a widget opens the Network view; TOOLBAR-02: Performance, Network and
Maintenance are one special-mode template and every other toolbar command is disabled while one is on
(TOOLBAR-01 superseded for the modes); NET-31: the widgets have the performance
cards' height and value size, and the scope bars start right of their figures; NET-14 and NET-26 revised.
Specification 1.111 (owner on 1.1.152, 2026-12-05): NET-32..38 (stage S120, NETWORK-MONITOR.md
section 3e): GlassWire's features in Pathweft's look; the widgets Traffic Monitor, Protect and
Network Scanner select the view's tabs; Log dropped; 24 Hours by default with Pause; Protect's
layout and default blocks; a first Network Scanner; the empty view's pipe defect and a continuous
widget graph. TOOLBAR-03: the toolbar stays enabled while only cards or widgets show (TOOLBAR-02
superseded for that phase); NET-14, 15, 17-20, 26, 28, 29 and 31 revised. CORE-44 (the shown folder moved,
deleted or renamed outside Pathweft) and CORE-45 (type-to-find keeps typed letters as one prefix). PREVIEW-43 (a double-clicked picture opens in the
preview's window) and PREVIEW-44 (closing that window could end Pathweft).
Specification 1.113 (owner on 1.1.153, 2026-12-05): NET-39..44 (stage S125, NETWORK-MONITOR.md
section 3f): GlassWire's world map as a third view, countries, flags and makers from data shipped
with Pathweft (DB-IP, Natural Earth, famfamfam, IEEE), the per-app Columns view with WAN & LAN and
CSV export, Protect's First Seen and Last Seen columns with New apps and a row menu instead of the
new-apps card (NET-37 revised), and the Network Scanner's device names, makers, types and systems
(NET-38 revised).
Specification 1.114 (owner on 1.1.155, 2026-12-05): NET-45..NET-50 (stage S126, NETWORK-MONITOR.md
section 3f): the apps panel in Columns is collapsible, with the Filter button to open it again
(NET-41 revised); arrows along the map's arcs that pulse on a live refresh; the switch drawn crisp;
a clicked country's hosts with their apps (the network service lists each host's apps, so it is
built again under DELIVERY-07); NET-49: the map laid out as GlassWire's (no caption, under the toolbar,
country names, the Live Connections switch, one + and - pill); NET-50: Protect laid out as GlassWire's (switch, Filter, one Rules menu, the hosts
button and list, a 24-hour Traffic chart, the Active Apps group, the shield on fixed apps). SAB-29: the right column keeps the hot
icon between items (issue #17).
Specification 1.115 (owner on 1.1.156, 2026-12-05): COLS-08 (stage S127): a folder's Content counts
follow its size when its contents change.
Specification 1.116 (owner on 1.1.157, 2026-12-06): MONITOR-30 (stage S128): the bottom cards draw a
rolling 60-second window, newest at the right, instead of the whole recorded hour.
Specification 1.117 (owner on 1.1.158, 2026-12-06): NET-51 and NET-52 (docs/NETWORK-MONITOR.md, stage S129): a closed
apps panel stays closed; the map's arrows show only while an arc draws in, live activity pulses the line.
Specification 1.118 (owner on 1.1.158, 2026-12-06, and the move review): NET-53..NET-56 (docs/NETWORK-MONITOR.md, stage
S130): pin cards, soft graph curves, rule conditions in the GlassWire move, kept rules outside the Firewall switch.
Specification 1.119 (owner on 1.1.160, 2026-12-06): NET-57..NET-59 (docs/NETWORK-MONITOR.md, stage S131): the network
widgets are usable at once, the scanner's palette and online state as GlassWire's, the review mark in the Apps cell.
Specification 1.120 (owner on 1.1.161, 2026-12-06): SAB-30 (stage S132): the Start menu search lists the programs opened
most first.
Specification 1.121 (owner on 1.1.162, 2026-12-07): NET-60..NET-62 (docs/NETWORK-MONITOR.md, stage S133): a program the
user cannot read or on a drive that is not connected stays in the GlassWire move, a repair adds the rules the last move
missed, the move card as a dialog with styled buttons and a grouped table.
Specification 1.123 (owner on 1.1.164, 2026-12-07): SERVICES-02 (stage S135): the network monitor's figures on the Services page as chips, tiles, a size bar and tables.
Specification 1.124 (owner on 1.1.165, 2026-12-07): NET-63..NET-66 (docs/NETWORK-MONITOR.md, stage S136): the Traffic Monitor's apps panel closed by default and remembered (revising NET-41 and NET-45), Live Connections on by default and remembered, faster Columns (one-pass hosts in the service, traffic types on their own connection, progressive columns) and the expanded app row in Protect.
Specification 1.125 (owner on 1.1.165 and 1.1.166, 2026-12-07): PREVIEW-46, COLS-09 and MAINT-80 (stage S137): .blend preview through a bundled converter from blend-viewer's Rust crates, column headers that can be dragged, and Maintenance cards that load together and can be clicked once loaded.
Specification 1.126 (2026-12-07): MAINT-50..MAINT-63 (stage S138): Windows apps becomes a multi-source package manager (Discover / Updates / Installed) covering WinGet CLI, Scoop, Chocolatey, npm, pip, Cargo (crates.io source builds), .NET Tool, PowerShell 5 and PowerShell 7; collapsible filter pane with Sources tree and search options; per-package options dialog; serialized operation queue with live output, Windows Installer wait and retry variants; typed `package-operation` elevation through Pathweft's administrator session; minimal editable My forks list and ignore/skip/pause hard gate enforced at list building, queue submission and operation start including the elevated worker; Help, whatsnew, notices and DEBUG fixture-driven verification (`MaintenancePackagesVerification.cs`).
Specification 1.127 (owner on 1.1.168, 2026-12-07): MAINT-64..MAINT-68 (stage S139): Windows apps filter pane closed by default, whole select-all toggle, manager lists alongside the Windows scan, automatic fork detection (another publisher installed inside the app folder, or an installer program replaced by an unstamped build) added once to My forks. P1b moves to a later stage.
Specification 1.128 (owner on 1.1.168, 2026-12-07): PREVIEW-47..PREVIEW-49 (stage S140): picture in picture resizable from its free corner and edges with a saved size, and the preview's arrows browse files while nothing is marked.
Specification 1.157 (2026-12-10, owner on 1.1.197): COLS-10 and MAINT-95 (stage S168): UTF-16 text no longer reads as MP3 audio and saved MP3 kinds are read again; the Leftovers table fits without a horizontal scrollbar.
Specification 1.158 (2026-12-10, "Continue fixing the bugs"): CORE-46 and MENU-13 (stage S169): the folder-size cache failure no longer ends Pathweft (#40); cold right-click submenus are kept and filled when opened (#11). MENU-13 acceptance revised in 30ad89e: the cold build time is a 5-second hang guard.
Specification 1.159 (2026-12-10, "Continue fixing the bugs"): NET-70 (stage S170): a short network service stop is recorded as a gap from the session stop to the next session start (#30).
Specification 1.160 (2026-12-10, "Continue fixing the bugs"): ACTIVITY-08 (stage S171): short recorded runs keep their command line (#12).
Specification 1.161 (2026-12-10, "Continue fixing the bugs"): TOOLS-12 (stage S172): the Paste as file checks run only in a Windows Sandbox guest, never on the owner's clipboard (#32).
Specification 1.162 (2026-12-10, "Continue fixing the bugs"): PREVIEW-55 (stage S173): preview steps run on threads of their own, not the shared worker pool (#49). The ID PREVIEW-54 was first given here by mistake; it already names the S155 parser requirement, so this one is PREVIEW-55.
Specification 1.164 (2026-12-11, owner on the Startup list and the Windows Update page, issue #50 items 1 to 5): MAINT-96 to MAINT-99 and WU-11 to WU-15 (stage S175): Clean all and Restore cleaned, a Location column with Open location and Target missing for dead entries in Startup; Install on a schedule, update facilitators, blocking the Windows Update servers and the mode pill; chips instead of text on the Windows Update page; Cleanup rows for update downloads and the Delivery Optimization cache.
Specification 1.163 (2026-12-10, "Continue fixing the bugs"): PREVIEW-56 (stage S174): Markdown, ebook parts and their pictures prepared off the UI thread, archive preview extraction cancellable and its copy deleted off the UI thread, one buffer per 3D frame (#43 P2, P10, P13, P14).

Specification 1.156 (2026-12-10, #46 items 12 to 14): NET-69, MAINT-94, OPUS-12 and BROWSE-17 (stage S167): the GlassWire rules move with a progress strip, a result pill, count tiles and the changed outcomes and missing rules in expanders; the uninstall and package confirmations as rows with chips, the Uninstall results window and the Leftovers pills and skipped-items expander; the Edit metadata review as a table with the files left alone in an expander; the tags in use as chips in Tags and notes.
Specification 1.155 (2026-12-10, #48): WU-07..WU-09 (stage S166): the Policies tab with a card per policy, the offline scan source and manual download with install from folder; the Windows tweak "Drivers in Windows Update" moves to the Policies tab with its journal.
Specification 1.154 (owner, 2026-12-10, #48): WU-01..WU-10 (stages S165 and S166): Maintenance → Windows Update rebuilt from the owner's WuMgr fork: search, install and download, hide and unhide, installed updates and uninstall, history, then policies, offline scan and manual download.
Specification 1.153 (owner, 2026-12-10, #46 item 11): OPUS-11 (stage S164): the Operation history window with state pills and a detail card (time, From, To, Items, Undo, a first-problem callout and the affected items).
Specification 1.152 (owner, 2026-12-10, #46 item 10): MONITOR-32 (stage S163): the System analysis detail bar with a range pill and state chips, and the investigation table's Signal, Started, Handles and Parent columns, KB/MB/GB working sets and slow-boot chips.
Specification 1.151 (owner, 2026-12-09, #46 item 9): MAINT-93 (stage S162): the Maintenance status bar with a step bar during batches and coloured pills for summaries; the Analyze all step count stays.
Specification 1.150 (owner, 2026-12-09, #46 item 8): MAINT-92 (stage S161): semantic dots in the Maintenance State, Result and Status cells and proportional bars behind Size.
Specification 1.149 (owner, 2026-12-09, #46 items 15 and 7): NET-68 (stage S160): bars on the Protect and Network Scanner widgets, the new-apps badge, and the unshown New apps panel removed.
Specification 1.148 (owner, 2026-12-09, #46 item 6): MONITOR-31 (stage S159): the RAM summary as a bar with a legend and a handle badge, and Handle types as a panel of bars.
Specification 1.147 (owner, 2026-12-09, #46 item 5): NET-67 (stage S158): the Rules report as tiles, an owner bar with a legend and a checklist with count badges.
Specification 1.146 (owner, 2026-12-09, #46 item 4): DRIVE-03 (stage S157): the physical drive's health in Performance > Drive I/O as a strip with a health pill, life and temperature bars and tiles.
Specification 1.145 (owner, 2026-12-09, #46 item 3): SERVICES-03 (stage S156): the Pathweft index and Indexed contents on the Services page as chips, tiles, panels and progress bars.
Specification 1.144 (owner on 1.1.184, 2026-12-09): PREVIEW-54 (stage S155): AngleSharp 1.11.1, AngleSharp.Css 1.6.0 and HtmlSanitizer 11.0.88 for the AngleSharp advisory GHSA-h5fx-ppwm-hhh5.
Specification 1.143 (owner on 1.1.183, 2026-12-09): MAINT-90 and MAINT-91 (stage S154): Security check rows with one registry value can be applied and restored, one or several at a time, and the table has a Why column.
Specification 1.142 (owner on 1.1.182, 2026-12-09): PREVIEW-53 (stage S153): a preview still loading after 3 s says which step it waits on, offers Try again, and slow loads are logged with their steps and the worker threads.
Specification 1.141 (owner on 1.1.181, 2026-12-09): BROWSE-16 (stage S152): a folder without its own sort takes the nearest sorted folder's above it.
Specification 1.140 (owner on 1.1.180, 2026-12-09): SAB-31 (stage S151): pinned Start menu programs sorted by dragging, and programs dropped on the pinned list pinned there.
Specification 1.139 (owner's audit request, 2026-12-09): MAINT-88 and MAINT-89 (stage S150): every Maintenance category's details as labelled fields with chips, and the other five cards' breakdowns as bars and legends.
Specification 1.138 (owner on 1.1.178, 2026-12-08): MAINT-86 and MAINT-87 (stage S149): a reason and Windows' description for every Security check row, shown as fields, and the Windows apps card's managers as a bar and a legend that fits.
Specification 1.137 (owner on 1.1.177, 2026-12-08): PREVIEW-52 (stage S148): the folder preview's rows get Windows' menu, opening, copying and dragging.
Specification 1.136 (owner on 1.1.176, 2026-12-08): MAINT-83, MAINT-84 and MAINT-85 (stage S147): Installed toggles and highlights survive a rebuild, one row for a program with an unknown version, and the Windows apps card counts apps per package manager.
Specification 1.135 (owner on 1.1.174, 2026-12-08): MAINT-81, MAINT-82 and PREVIEW-51 (stage S146): one queue card per operation, unknown-version WinGet updates left out by default, Discover details say Version, and the media seek crash.
Specification 1.134 (owner on 1.1.174, 2026-12-08): MAINT-79 (stage S145): Installed actions follow the toggled rows and package-manager-only apps uninstall through their manager.
Specification 1.133 (owner on 1.1.173, 2026-12-08): MAINT-78 (stage S144): Discover marks installed results, searches retry without separators, the Windows apps status line counts the queue's changes and cards do not repeat their state.
Specification 1.132 (owner on 1.1.172, 2026-12-07): MAINT-74..MAINT-77 (stage S143): a failed update that left the app removed offers Install; a running app is closed, updated and reopened, or updated when it closes; an update that needs a folder uses the app's folder; an app WinGet cannot find by ID is updated by its name.
Specification 1.131 (owner on 1.1.171, 2026-12-07): MAINT-73 and PREVIEW-50 (stage S142): Windows apps says it is checking while the package managers list, instead of "Everything is up to date"; a picture window hidden while maximized no longer ends Pathweft when shown again.
Specification 1.130 (owner on 1.1.169 and 1.1.170, 2026-12-07): MAINT-69..MAINT-72, AUDIT-01, AUDIT-02 (stage S141): the operation queue as a panel with progress bars and state colours, WinGet through the administrator session by default, resolvers for known WinGet failures, the audit's confirmed performance and style fixes (the rest in issues #41-#45).
Specification 1.129 (owner, 2026-12-07): the host's Windows Search service is disabled at the owner's request, superseding the retain-for-Outlook target; EVERYWHERE-04 and the Outlook part of EVERYWHERE-05 no longer apply.

Specification 1.122 (owner on 1.1.162, 2026-12-07): SERVICES-01 (stage S134): a Services page in Settings with the index and
network monitor services' state, figures and settings; SEARCH-07 moved there.

