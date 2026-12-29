# Pathweft specification

Version 1.256 - 2026-12-29. Owner: Darkaxt.

## Standing requests of the owner

These hold for the product as a whole. Every new design is checked against all of them, not only against the request that started it. The words are his, typing errors included; the line after each says what it means here.

1. 2026-12-14: "The end goal of Pathweft is to make like PowerToys, to have a single manager instead of 20 different unoptimized tools each one with their own polling and resource requirements. So everything that falls under the Pathweft umbrella should be considered for integration."
   One program, shared services, one place per job.
2. 2026-12-29: "each new source must be integrated in parity with what is already in place". 2026-12-27: "there should be full parity between identical feature types".
   A new source, format, device or provider gets everything those in place have, in the same workflow. The same holds for the window, programs and agents.
3. 2026-12-26: "every feature that is left out should be justify as to why. And it should only do it if there is already a better feature in place". 2026-11-15: "if you are going to replicate it, you shouldn't offer less capabilities". 2026-11-16: "Please reach full parity with native behavior. Stop giving me bread crumbs".
4. 2026-12-05: "I want GlassWire but adapated to PathWeft to make it look native. I want all features and panel [...] but into the color scheme, fonts... from PathWeft."
   What is taken over from another program looks and works like the rest of Pathweft.
5. 2026-12-13: "why don't you first check which controls are in place before creating new ones that don't follow the preivous design decissions?" 2026-12-12: "I think the network design in much more intuitive and consistent." 2026-12-22, panels opened from the taskbar: "The design should be ocnsistent with the taskbar".
6. 2026-12-22: "I don't think we need 2 icons." 2026-12-24: "Since when a toggle in this toolbar open a taskbar widget instead of its own page?" and, of a long list, "It is too long of a table for the settings page itself."
   One entry point per job; a toolbar toggle opens its page; long lists get their own table with a scroll bar.
7. 2026-11-15, of a status line: "What is the balue in that string using valuable screen space?" 2026-12-07: "it looks like an actual UI and not like a blurb of text".
8. 2026-12-06: "Most of the UI holes make no harm to implement them and keep them disabled in the settings."
   New options are off at first unless he asked for them on.
9. 2026-12-24: "opening a folder shouldn't freeze the whole app".
   Nothing slow runs on the window's thread.
10. 2026-12-25, after a driver update: "it should have some autorecovery".
11. 2026-12-26: "it makes sense to keep a cache with commonly queried folder branches, but not everything, the rest could perfectly be stored in the database and queired when needed".
    Services stay small in memory and do not rewrite what has not changed.
12. 2026-12-24, of the download path: "adding extra checks that I haven't requested and at best slowdown the procedure to a crawl and at worst just crash the pipeline".
    No added request, guard or probe there.
13. 2026-12-23, of file hosts: "Can we wire them as extensions to avoid having to compile the app for each new one?"
14. 2026-12-29: "there shouldn't be any way to add the same torrent multiple times, unless a subset it selected in each time. And even with that, it makes more sense to have a single torrent and expand it like a tree for the selected ones".
15. 2026-12-04: "The golden rule is to not loose any service availability, unless you can provide a reason not to allow the currently allowed programs, everything else should remain with the same behavior as now".
16. 2026-11-19: "Try not to leave litter around".
    Installs, updates and downloads remove what they no longer need.
17. 2026-12-14: "lets, focus on the value: features and robustness".

Spec 1.256 adds the list of standing requests above and SESS-1 to SESS-8 in [DOWNLOADS-LIST.md](DOWNLOADS-LIST.md): the saved downloads list and reading it. SESS-7 and SESS-8 come first, on their own.

## Standing requests of the owner

These hold for the product as a whole. Every new design is checked against all of them, not only against the request that started it. The words are his, typing errors included; the line after each says what it means here.

1. 2026-12-14: "The end goal of Pathweft is to make like PowerToys, to have a single manager instead of 20 different unoptimized tools each one with their own polling and resource requirements. So everything that falls under the Pathweft umbrella should be considered for integration."
   One program, shared services, one place per job.
2. 2026-12-29: "each new source must be integrated in parity with what is already in place". 2026-12-27: "there should be full parity between identical feature types".
   A new source, format, device or provider gets everything those in place have, in the same workflow. The same holds for the window, programs and agents.
3. 2026-12-26: "every feature that is left out should be justify as to why. And it should only do it if there is already a better feature in place". 2026-11-15: "if you are going to replicate it, you shouldn't offer less capabilities". 2026-11-16: "Please reach full parity with native behavior. Stop giving me bread crumbs".
4. 2026-12-05: "I want GlassWire but adapated to PathWeft to make it look native. I want all features and panel [...] but into the color scheme, fonts... from PathWeft."
   What is taken over from another program looks and works like the rest of Pathweft.
5. 2026-12-13: "why don't you first check which controls are in place before creating new ones that don't follow the preivous design decissions?" 2026-12-12: "I think the network design in much more intuitive and consistent." 2026-12-22, panels opened from the taskbar: "The design should be ocnsistent with the taskbar".
6. 2026-12-22: "I don't think we need 2 icons." 2026-12-24: "Since when a toggle in this toolbar open a taskbar widget instead of its own page?" and, of a long list, "It is too long of a table for the settings page itself."
   One entry point per job; a toolbar toggle opens its page; long lists get their own table with a scroll bar.
7. 2026-11-15, of a status line: "What is the balue in that string using valuable screen space?" 2026-12-07: "it looks like an actual UI and not like a blurb of text".
8. 2026-12-06: "Most of the UI holes make no harm to implement them and keep them disabled in the settings."
   New options are off at first unless he asked for them on.
9. 2026-12-24: "opening a folder shouldn't freeze the whole app".
   Nothing slow runs on the window's thread.
10. 2026-12-25, after a driver update: "it should have some autorecovery".
11. 2026-12-26: "it makes sense to keep a cache with commonly queried folder branches, but not everything, the rest could perfectly be stored in the database and queired when needed".
    Services stay small in memory and do not rewrite what has not changed.
12. 2026-12-24, of the download path: "adding extra checks that I haven't requested and at best slowdown the procedure to a crawl and at worst just crash the pipeline".
    No added request, guard or probe there.
13. 2026-12-23, of file hosts: "Can we wire them as extensions to avoid having to compile the app for each new one?"
14. 2026-12-29: "there shouldn't be any way to add the same torrent multiple times, unless a subset it selected in each time. And even with that, it makes more sense to have a single torrent and expand it like a tree for the selected ones".
15. 2026-12-04: "The golden rule is to not loose any service availability, unless you can provide a reason not to allow the currently allowed programs, everything else should remain with the same behavior as now".
16. 2026-11-19: "Try not to leave litter around".
    Installs, updates and downloads remove what they no longer need.
17. 2026-12-14: "lets, focus on the value: features and robustness".

Spec 1.255 adds MEGA-R1 and MEGA-R4 to MEGA-R9 in [DOWNLOADS-MEGA.md](DOWNLOADS-MEGA.md): a Mega account, folders of any length as they are now, and four settings.

Spec 1.254 adds AMB-36 to AMB-64 in [AMBILIGHT-PARITY.md](AMBILIGHT-PARITY.md): everything the old light panel offers, also by command line, automation and agent.

Spec 1.253 adds PROG-13 to PROG-27 in [DOWNLOADS-PARITY.md](DOWNLOADS-PARITY.md) and PROG-28 in [DOWNLOADS-PROGRAMS.md](DOWNLOADS-PROGRAMS.md): programs can do everything the Downloads page can.

Spec 1.252 adds UPDATE-06: a failed update leaves the previous version whole.

Spec 1.251 adds HOST-17 in [DOWNLOADS-HOSTS.md](DOWNLOADS-HOSTS.md), with the list against JDownloader in [DOWNLOADS-MEGA.md](DOWNLOADS-MEGA.md).

Spec 1.250 adds DL-49 to DL-51 in [DOWNLOADS-MIRRORS.md](DOWNLOADS-MIRRORS.md), NET-101 in [NETWORK-PARITY.md](NETWORK-PARITY.md) and HOST-18 in [DOWNLOADS-HOSTS.md](DOWNLOADS-HOSTS.md).
Spec 1.246 adds DL-41 to DL-43, HOST-16 in [DOWNLOADS-HOSTS.md](DOWNLOADS-HOSTS.md) and COLS-10: a double-click on a column's edge fits it at once and the width stays.
Spec 1.244 adds DL-35 to DL-39, DL-44 to DL-47, NET-100 in [DOWNLOADS-MIRRORS.md](DOWNLOADS-MIRRORS.md): mirrors and finished downloads.
Spec 1.243 adds SAB-34, CORE-55, DL-40, IS20 and arrows at the page dots of QUICK-01.
Spec 1.241 adds PROG-12 (folder patterns, [DOWNLOADS-PROGRAMS.md](DOWNLOADS-PROGRAMS.md)) and revises AMB-02 to AMB-05 (the lights as a page) and ARCS-04 (archives follow the file index).
Spec 1.240 adds DL-34 in [DOWNLOADS.md](DOWNLOADS.md): Resume of a failed download.
Ambient lights: AMB-01 to AMB-09 (1.239) in [AMBIENT.md](AMBIENT.md), AMB-10 to AMB-35 (1.249) in [AMBILIGHT.md](AMBILIGHT.md): Pathweft's own engine.

### The rest of Lenovo Legion Toolkit (S238)

Spec 1.229 adds HOST-01 to HOST-07 in [DOWNLOADS-HOSTS.md](DOWNLOADS-HOSTS.md): file hosts as extensions of the downloads service, their updates, waits and CAPTCHAs.

### LibreOffice 26.8 behind the Office previews (S235)

The included LibreOffice 26.2, which shows the documents the preview engines cannot, reached its end of life on 2026-11-30. Owner (2026-12-22): "you don't need my permission to keep upstream sync actions".

| ID | Required behavior and acceptance |
| --- | --- |
| PREVIEW-60 | The LibreOffice inside Pathweft is a release of a branch that still gets security fixes (26.8.4; the branch ends on 2027-06-13), taken from the official MSI as data with its published hash and signature checked, never installed. vendor/Office/libreoffice-source.json is the only place that names the version and hashes; the preparation scripts, the build and the release sources follow it. What 26.2 showed still shows: the same pages, sheets and text. The worker connects as soon as LibreOffice answers, instead of after fixed waits of 1, 3 and 5 seconds. Acceptance: every retained fallback document gives the same parts, pages and text in both versions, and each picture that differs is looked at; the office, office-formats, office-extraction and office-fallback scenarios pass on the integrated build; the packaged checks and the source verification pass on the release |

### Automations (S232)

Spec 1.224 adds [AUTOMATION.md](AUTOMATION.md) with AUTO-01 to AUTO-10 (LN3: the toolkit's automations and quick actions, for any PC), and splits the rest of the Lenovo list of audit issue 264 over the stages S236, S237 and S238.

### The preview engines at their current releases (S234)

Owner (2026-12-22, through the Craft apps thread): "As part of "Craft apps update" schedule task, I think we should audit Pathweft Craft cores and mantain them".

| ID | Required behavior and acceptance |
| --- | --- |
| PREVIEW-59 | The seven Craft preview cores (Word, Grid, Deck, Photo, Vector, Fig, Pdf) are at the newest stable upstream releases, built from their pinned sources with their tests of the bridges, and what they previewed or extracted before still works. A file saved by the current VectorCraft (file version 5) opens in the preview. A PDF page is refused only when content or colours are missing; a malformed part the reader recovered from does not hide the page. Each refresh reviews the advisories of the selected crates (vendor/Office/README.md) and lands in a new core set, never in a published one. Acceptance: the office, office-formats, office-extraction, office-fallback, photo-core, vector-core, fig-core, pdf-core and content-index scenarios pass on the integrated build; the packaged checks and the source verification pass on the release |

### Link resolution, TorBox and the laptop preset fixes (S231)

Spec 1.222 adds DL-16 and DL-17 to [DOWNLOADS.md](DOWNLOADS.md) beside DL-12..DL-14, LN-13 and the completion rule for parity with Lenovo Legion Toolkit to [LENOVO.md](LENOVO.md) (audit issue 264), and fixes audit issues 258 to 263. Next: S232 (the rest of the Lenovo features) and S234 (Craft preview cores refresh).

### One icon, Quick controls in the taskbar's look, Laptop in Settings (S233)

Owner (2026-12-22) on 1.1.259, with screenshots: two Pathweft icons by the clock ("I don't think we need 2 icons", "And more when the widget and that icon do the same"); the Quick controls panel hanging over the taskbar ("Nope, not acceptable") and "The design should be consistent with the taskbar, I even gave you a reference. The least you could have done it to make it follow StartAllBack design that you already did"; the laptop's controls under Thermals ("are you sure this belongs under Thermals?", "Those are settings in the end"); the component map's board ("Remove the Board highlight effect on mouse hover"). Spec 1.221 adds the rows below, revises LN-08 ([LENOVO.md](LENOVO.md)) and adds THERM-58 ([THERMALS.md](THERMALS.md)). Next: S231, then S232.

| ID | Requirement |
| --- | --- |
| TRAY-01 | One Pathweft icon in the notification area. The window's icon (Close to the notification area) is it: a click opens or closes Quick controls while thermals runs, else Pathweft; a double click opens Pathweft; its menu, in the taskbar's colours, has Open Pathweft, Quick controls and Thermals (while thermals runs), Settings and Quit. The helper's thermals icon shows only while thermals runs with neither the readout nor the window's icon there, and goes within a second of either appearing; it returns when the window's process ends, however it ends. Notices without an icon use a short-lived one; one told only once (a drive's media errors, a stability event) leaves a warning sign until it is clicked, which opens the Thermals page. Acceptance (thermals scenario): no thermals icon beside the readout or beside the window's icon, one without both; the window's request opens the panel in the helper. |
| QUICK-02 | Quick controls look and stand as Windows' quick settings do on this taskbar (revises QUICK-01's look): the Start menu's own glass, tint, translucency and corners (SAB-07's settings, read at each opening); three tiles a row, each a button with its icon and, beside a line, the arrow to its choices, filled with the accent's light shade while on (its dark shade in light mode), the name underneath and a second line only when it says more than on or off; page dots at the right edge and the mouse wheel between pages; the cooler's slider on its own row; a footer band with the readings, Edit and Settings. The header shows only inside choices and editing. The panel opens over the place clicked, 8 pixels above the taskbar, inside the screen's work area, and keeps its bottom there while its content grows or shrinks. The Thermals panel opened from the readout has the same glass and placement, with its readings and graph on a darker inset (lighter in light mode) where the warning colours keep a contrast of at least 4.5. Acceptance (thermals scenario): opened nearly empty, its bottom stays above the taskbar as tiles and the slider arrive and as choices open; its colours are the Start menu skin's. |

### Lenovo laptop controls and the component shapes (S230)

GitHub issue 62 (its first two stages, LN1 and LN2) and the owner's schematic sheet. Owner (2026-12-21): "go ahead with the next deliverable". Spec 1.220 adds LN-01..LN-11 in [LENOVO.md](LENOVO.md), their authority (power modes, Custom presets, mode by power source, device switches, keyboard backlight, display actions, the Laptop tab, quick controls tiles, MCP, safety), and THERM-57 (component shapes) in [THERMALS.md](THERMALS.md). They ship in S230 with DL-10, DL-11, DL-15 and CORE-48. LN-12, automation, Lenovo updates and the parity list are stage S232.

| ID | Requirement |
| --- | --- |
| CORE-48 | The list stays in the order its header says (owner, 2026-12-22, with a folder sorted by Size whose folders were in name order: "The sorting is not consistent, it says that it is sorting by Size but you can tell it is not"). Folder sizes, their latest change, Content counts, versions, hashes and properties arrive after the rows are listed, and files change while they are listed; when the column sorted by is one of those, the list is put in order again, at most once a second, keeping the selection, the keyboard and the scroll position, and never while a mouse button is pressed or a name is being typed. Rows of equal value are in name order. Folders stay before files. Acceptance (sizes scenario): four folders whose size order is not their name order show in size order once read; a folder that grows moves to its place and stays selected; with 70 rows of mostly equal sizes the others keep their places; Name order is untouched. |
| CORE-49 | A window that does not answer is recorded (owner, 2026-12-23, with Windows' message "Pathweft is not responding"; Windows keeps no detail of such a hang). When the window's thread gives no sign for 2 s, hangs.log in the settings folder gets the time, the last steps in Pathweft's own words, what the thread was running and the memory, and once it answers again how long it took. No path, file name or address; the last 60 lines; time asleep does not count. Acceptance (scenario): a blocked window thread leaves both lines, an idle one none. |
| CORE-50 | A drive that answers slowly does not hold the window (owner, 2026-12-23: "while exploring Google Drive"). Questions about a browsed path run on a worker; the window waits 150 ms at most for each and takes a later answer when it comes. Opening a file says "Opening…". The same holds for renaming, Rename all, new files and folders, Group, Compress, Undo, the editor (opening, saving, its watch and its session), aliases, workspaces and the operation history. On Google Drive other programs' menu commands load on their own thread. Acceptance: other-pcs scenario with delayed answers. |
| CORE-51 | Google Drive marks no file as online-only: everything on it counts as online and is read only when asked for (hash columns, text search, duplicates by content, folder comparison). |
| CORE-54 | Opening a folder never holds the whole window, however many archives it has and however slowly its drive answers (owner, 2026-12-24: "opening a folder shouldn't freeze the whole app"). A list asks nothing about its rows on the window's thread; columns that need the disk fill in later. Where the window itself must ask about many paths, one slow answer is waited for and the drive is not asked again for a second. On cloud drives and shares no archive is opened for its read-only mark. |

### Folder downloads, the agent folder, link resolution and TorBox (S230, S231)

Owner (2026-12-21): a Download entry in any folder's context menu instead of one fixed download folder; agent adds that skip the review window into one chosen folder; and "a new stage to review JDownloader and extend aria2c support with JDownloader main capabilities (mainly related to resolution ...) ... Torbox integration which we could leverage". Spec 1.219 adds DL-10..DL-15 in [DOWNLOADS.md](DOWNLOADS.md), their authority: New → Download… and Download here (DL-10), the agent folder (DL-11), download progress bars in the file explorer (DL-15), the JDownloader review (DL-12), the link grabber (DL-13) and TorBox (DL-14). All ship off.

### Downloads service on aria2's Rust source (S229)

GitHub issue 172. Owner (2026-12-18): "yeah aria2c, but lets see if we can add the rusted source code instead of the binary itself (so we can add more modules, integrate byparr support and son on)". Spec 1.218 adds DL-01..DL-09 in [DOWNLOADS.md](DOWNLOADS.md), which is their authority: the engine built from the vendored aria2-rust crates, a per-user service process with loopback JSON-RPC, its lifecycle and installer handling, Settings, the Downloads view in the Network window, finished downloads in the file explorer, the module interface with Byparr as the first module, MCP tools, and privacy. The option ships off.

### The BS1 cooler, firmware updates, the cooling-benefit test, quick controls and refactoring (S228)

GitHub issues 66 (its last parts: the BS1 cooler, firmware updates, the cooling-benefit test and the noise profile), 181 (quick controls), and the refactoring issues 118, 150, 151, 164-166 and 202. Owner (2026-12-21): "Implement the next deliverable when possible"; on release size: "you are really pushing very small improvements lately"; then "go ahead". Spec 1.217 adds THERM-53 (the BS1 cooler), THERM-54 (firmware updates), THERM-55 (the cooling-benefit test) and THERM-56 (the fan noise profile) in docs/THERMALS-COOLER.md, and QUICK-01 and MAINT-111 below. New options ship off. With this stage issue 66 is complete.

| ID | Required behavior and acceptance |
| --- | --- |
| QUICK-01 | The quick controls panel (GitHub issue 181; owner, 2026-12-20: "Add to the feature plan to create a layout like [Windows quick settings] with the extended toggles that we are collecting from THRM and Lenovo Legion Toolkit (and any other that may make sense)"). A compact panel laid out like Windows 11 quick settings, in Pathweft's look (theme, accent, Mica): a grid of tiles three per row (icon, label underneath; a tile toggles, a tile with a chevron opens its choices in place, like the Wi-Fi tile), further pages with page dots and an arrow towards each page that follows when the tiles do not fit, an edit mode to choose, hide and order tiles (kept in Settings), sliders below the tiles, and a footer with live readings (cooler RPM, CPU and GPU temperature, battery when present) and a settings button that opens Settings, Thermals. It opens from Pathweft's icon by the clock (TRAY-01) and the taskbar readout (the current flyout gets a button for it) and from an optional global hotkey (off by default, set in Settings). Tiles, shown only when their hardware or feature is present: cooler automatic control, cooler mode (chevron: Fan curve, Gear, Fixed speed; and the profile or gear), Smart start/stop, lights (chevron: the light modes), RTSS overlay, laptop fans follow the cooler; Pathweft's taskbar readout, thermal alerts, Control D protection and firewall Protect. Sliders: the cooler's fixed speed or gear level. The Lenovo tiles (power mode, GPU mode, overdrive, battery modes, locks, keyboard backlight) come with the Lenovo controls of issue 62. Every tile uses the existing paths (cooler_set through the hardware service, the existing Settings keys and Control D and firewall actions with their existing confirmations); a tile whose feature another tool owns (THRM running) shows as unavailable; nothing changes state by opening the panel. Acceptance (thermals scenario, fake cooler, test profile): tiles shown or hidden by capability, a toggle sends exactly one request and shows the read-back state, the chevron lists the choices, edit mode order persists, the footer updates, a THRM-owned cooler shows unavailable, and the hotkey is not registered while off. |
| MAINT-111 | The refactoring batch (GitHub issues 118, 150, 151, 164, 165, 166 and 202, and the check asked for in issue 201's comment). No user-visible change. 118: the packaged Back checks press the shared caption Back action, not a private path. 150: pane navigation and view handling move out of PaneView into their own partial files. 151: launch routing and appearance move out of MainWindow. 164: completed stages move from docs/IMPLEMENTATION-PLAN.md to an archive file, the active ledger keeps the open stages and the last releases. 165: the specification's revision history moves to its own file; docs/SPECIFICATION.md keeps the current requirements. 166: docs/releases notes split by version range while the embedded What's new keeps its history. 202: the stale-timestamp sensor recovery branch, which the shipped service never takes, is removed with its fixture marker and check (Ruling: the issue's smallest fix; an in-process reader stamps every read, so failed and stalled reads are the recovery triggers). 201: after Clear initialization latch, setting the gear light to its current value sends 0x48. Acceptance: the packaged checks, the thermals and maintenance-packages scenarios pass unchanged in count or larger; each issue is closed by its commit. |

### Cooler maintenance, sensor recovery and the debug console (S227)

GitHub issue 66 (its maintenance and diagnostics parts). Owner (2026-12-15): "THRM is open source, there is no reason our replica should not be mimicking all the logic". Owner (2026-12-21): "Implement the next deliverable when possible". Spec 1.216 adds THERM-50 (the controller's maintenance commands: initialize, clear the initialization latch, factory re-initialize, with Pathweft's settings replayed), THERM-51 (testing and recovering the temperature source) and THERM-52 (debug mode: verbose logging, the decoded frame history and the debug console), in docs/THERMALS-COOLER.md. The rest of issue 66 (the BS1 cooler, firmware updates, the cooling-benefit test) follows in later stages.

### Earlier revisions (stages before S227)

The revision sections of stages before S227 moved verbatim to [spec-history/SPECIFICATION-HISTORY.md](spec-history/SPECIFICATION-HISTORY.md)
(audit issue 165). Their requirement rows stay binding there unless a later section here revises them. Index:

| Section | Requirements defined there |
| --- | --- |
| The Cooling tab without the clutter (S214) | - |
| Fan speed history and the cooler event timeline as THRM has them (S213) | - |
| Cooler schedules, share codes, Flydigi Space Station and laptop fan readers as THRM has them (S212) | - |
| Cooler profiles, learning inputs and sensors as THRM has them (S211) | - |
| Cooler lights and device information as THRM has them (S210) | - |
| Cooler control logic as THRM does it, first part (S209) | - |
| Cooler safety as THRM does it (S208) | - |
| Laptop fans follow the cooler, Lenovo laptop controls plan (S203) | - |
| DNS lookups per app, Control D decision details and laptop fans on their parts (S202) | NET-77, CTRLD-12, CTRLD-13, CTRLD-14 |
| Thermals: the hardware service and the taskbar-thermals replacement (S194) | - |
| One set of time windows, 3 hours by default (S193) | MONITOR-46, CTRLD-11 |
| The Control D policy, explorer and map (S186) | - |
| The Control D graph in the Traffic Monitor's style (S192) | - |
| All devices in the Control D tab (S191) | CTRLD-10 |
| Protect's allow rule, Control D pills, widget order (S190) | NET-76, CTRLD-09 |
| Control D and firewall tools on the MCP, network service memory (S189) | MCP-10, MCP-11, NET-75 |
| Control D in the Network view (S185-S187) | CTRLD-01, CTRLD-02, CTRLD-03, CTRLD-04, CTRLD-05, CTRLD-06, CTRLD-07, CTRLD-08 |
| Terminal as administrator from the Start menu, and the Protect pill menu (S184) | SAB-32, NET-74 |
| Fork build tags (S183) | MAINT-105, MAINT-106 |
| Wrong archive passwords (S182) | ARCHIVE-15 |
| Graph gaps and the single-adapter picker (S181) | MONITOR-44, MONITOR-45 |
| System analysis in real units, the second clutter round (S180) | MONITOR-39, MONITOR-40, MONITOR-41, MONITOR-42, MONITOR-43 |
| Analysis pages that follow now, the network layout and boot times in Maintenance (S179) | MONITOR-36, MONITOR-37, MONITOR-38, MAINT-104 |
| What caused a spike, in-between ranges and top apps in the traffic graph (S178) | MONITOR-33, MONITOR-34, MONITOR-35, NET-73 |
| Folder preview on huge folders (S177) | PREVIEW-58 |
| Chips instead of sentences: queue, Traffic Monitor, Protect, and Startup fixes (S176) | MAINT-100, MAINT-101, MAINT-102, MAINT-103, NET-71, NET-72, PREVIEW-57, SERVICES-04 |
| Startup clean-up and dead entries, Windows Update modes and update downloads (S175) | MAINT-96, MAINT-97, MAINT-98, MAINT-99, WU-11, WU-12, WU-13, WU-14, WU-15 |
| Preview work off the UI thread (S174) | PREVIEW-56 |
| Previews independent of other background work (S173) | PREVIEW-55 |
| Paste as file checks in a Sandbox guest (S172) | TOOLS-12 |
| Command lines of short recorded runs (S171) | ACTIVITY-08 |
| Network service stop gaps (S170) | NET-70 |
| Folder-size cache failure, cold right-click submenus (S169) | CORE-46, CORE-47, MENU-13 |
| Content of UTF-16 text, Leftovers table width (S168) | COLS-10, MAINT-95 |
| Firewall rules move, uninstall and package dialogs, metadata review and tag chips (S167) | NET-69, MAINT-94, OPUS-12, BROWSE-17 |
| Windows Update manager (S165, S166) | WU-01, WU-02, WU-03, WU-04, WU-05, WU-06, WU-07, WU-08, WU-09, WU-10 |
| Operation history window (S164) | OPUS-11 |
| Performance detail bar and investigation table (S163) | MONITOR-32 |
| Maintenance status bar (S162) | MAINT-93 |
| Coloured state and size cells in Maintenance (S161) | MAINT-92 |
| Network widgets with bars (S160) | NET-68 |
| Memory bar and handle types panel (S159) | MONITOR-31 |
| Firewall rules report as a card (S158) | NET-67 |
| Drive health strip (S157) | DRIVE-03 |
| Services index as proper UI (S156) | SERVICES-03 |
| HTML parser security advisory (S155) | PREVIEW-54 |
| Security check settings applied from the list (S154) | MAINT-90, MAINT-91 |
| Preview loads that take long say what they wait on (S153) | PREVIEW-53 |
| Folder sort carried down to subfolders (S152) | BROWSE-16 |
| Start menu: pinned programs sorted by dragging (S151) | SAB-31 |
| Maintenance details and cards as proper UI (S150) | MAINT-88, MAINT-89 |
| Security check reasons and the Windows apps card's managers (S149) | MAINT-86, MAINT-87 |
| Folder preview: Windows' menu, opening, copying and dragging files (S148) | PREVIEW-52 |
| Windows apps: toggles that survive a refresh, one row per program, and counts per package manager (S147) | MAINT-83, MAINT-84, MAINT-85 |
| One queue card per operation, unknown-version updates, and the media seek crash (S146) | MAINT-81, MAINT-82, PREVIEW-51 |
| Uninstalling toggled and package-manager-only apps (S145) | MAINT-79 |
| Discover after an install, separator searches and the status line (S144) | MAINT-78 |
| Updates that leave the app removed, running apps and WinGet's other update failures (S143) | MAINT-74, MAINT-75, MAINT-76, MAINT-77 |
| Windows apps says it is checking while the managers list, and the maximized picture window (S142) | MAINT-73, PREVIEW-50 |
| Operation queue, administrator session, update resolvers and the audit fixes (S141) | MAINT-69, MAINT-70, MAINT-71, AUDIT-01, AUDIT-02, MAINT-72 |
| Resizable picture in picture and browsing arrows (S140) | PREVIEW-47, PREVIEW-48, PREVIEW-49 |
| Windows apps fixes and automatic fork detection (S139) | MAINT-64, MAINT-65, MAINT-66, MAINT-67, MAINT-68 |
| Windows apps package manager (S138) | MAINT-50, MAINT-51, MAINT-52, MAINT-53, MAINT-54, MAINT-55, MAINT-56, MAINT-57, MAINT-58, MAINT-59, MAINT-60, MAINT-61, MAINT-62, MAINT-63 |
| Read-only MCP expansion (S48) | MCP-01, MCP-02, MCP-03, MCP-04, MCP-05, MCP-06, MCP-07, MCP-08, MCP-09, MONITOR-24, MONITOR-25, MONITOR-26, MONITOR-27, MONITOR-28, MONITOR-29, CORE-28, CORE-29, CORE-30, CORE-31, CORE-32, CORE-33, CORE-34, CORE-35, CORE-36, CORE-37, CORE-38, CORE-39, CORE-40, CORE-41, CORE-42, CORE-43, CORE-44, CORE-45, MENU-11, MENU-12, PREVIEW-39, PREVIEW-40, PREVIEW-41, PREVIEW-42, PREVIEW-43, PREVIEW-44, PREVIEW-45, PREVIEW-46, ACCESS-10, EBOOK-01 |
| Maintenance tweaks by goal with risk colours (S47a) | MAINT-25, MAINT-26, MAINT-27, MAINT-28, MAINT-29, MAINT-30, MAINT-31 |
| Windows apps with Bulk Crap Uninstaller capabilities (S47b) | MAINT-32, MAINT-33, MAINT-34, MAINT-35, MAINT-36, MAINT-37, MAINT-38, MAINT-39 |
| Security check and opt-in hardening (S47c) | MAINT-40, MAINT-41, MAINT-42, MAINT-43, MAINT-44, MAINT-45, MAINT-46, MAINT-47, MAINT-48, MAINT-49, MAINT-80 |
| Startup administrator access and process activity recording (S46) | ACCESS-04, ACCESS-06, ACCESS-07, ACCESS-08, ACCESS-09, TOOLBAR-01, TOOLBAR-02, TOOLBAR-03, LAUNCH-01, ACTIVITY-01, ACTIVITY-02, ACTIVITY-03, ACTIVITY-04, ACTIVITY-05, ACTIVITY-06, ACTIVITY-07 |
| Protected installation and packaged folder callers (S45) | SHELL-04, DELIVERY-04 |
| Npm cache cleanup correction (S44) | MAINT-24 |
| Automatic Maintenance freshness and concise Cleanup details (S44) | MAINT-20, MAINT-21, MAINT-22, MAINT-23 |
| UniGetUI package-manager Cleanup (S43) | MAINT-19 |
| Maintenance tab navigation (S42) | MAINT-18 |
| Direct Maintenance actions (S40) | MAINT-12, MAINT-13 |
| Package-manager cleanup (S41) | - |
| Maintenance recommendations and categorized settings (S39) | MAINT-08, MAINT-09, MAINT-10, MAINT-11 |
| Updater scratch lifetime and live analysis disclosure (S38) | STORAGE-01, SPACE-08 |
| Drive-scoped performance detail (S37) | DRIVE-01, DRIVE-02 |
| Protected-folder presentation and analysis access (S36) | ACCESS-04, ACCESS-05 |
| Toolbar action accents (S35) | CORE-25 |
| Automatic Maintenance review and sortable tables (S34) | MAINT-06, MAINT-07 |
| Maintenance coverage and table-state corrections (S33) | MAINT-01, MAINT-02, MAINT-03, MAINT-04, MAINT-05, ADOPT-01, ADOPT-02, ADOPT-03, ADOPT-04, ADOPT-05, ADOPT-06 |
| Performance continuity and process inspection (S31) | MONITOR-17, MONITOR-18, MONITOR-19, MONITOR-20 |
| Reusable administrator access session (S30) | ACCESS-01, ACCESS-02, ACCESS-03 |
| Interactive performance investigation (S29) | MONITOR-14, MONITOR-15, MONITOR-16, MONITOR-22, MONITOR-23 |
| Integrated system analysis (S28) | MONITOR-09, MONITOR-10, MONITOR-11, MONITOR-12, MONITOR-13 |

## 1. Intent and current scope

Current correction: S8 COMPLETE for CORE-16/17, delivered as normal1.1.11 at
76694a9. Source, local/retrieved package workflows, actual installed identity,
desktop-context restart, complete profile relocation and exact cleanup pass.
No current S8 blocker or tracked deferral. The diagnostic history follows.

The correction began with CORE-16 after the user's live reproduction
under the prepared, temporary read-only launch trace. MP4 dispatch reaches
ShellExecuteExW and fails with HRESULT0x800401F5; TS/PDF/XLSX return success,
with unexpected association-choice dialogs reported for TS/XLSX. The temporary
trace is detached. Synthetic double-click,
custom context Open and actual Windows association receivers pass without a
production behavior change; they do not establish the cause of the live failure.
The user reports ordinary MP4
double-click and custom context Open doing nothing, while Explorer and native
Open with work. Trace the shared action to its root before changing behavior.
Correct and verify the general open contract across ordinary associations,
double-click/Enter/context Open, editor enabled/disabled, directories and archive
working copies. Preserve explicit edit/preview semantics. No MP4-only routing,
host media playback, desktop takeover or unrelated shell registration changes.
Use synthetic receivers for actual association-boundary checks. Source acceptance
and one final normal release/retrieval/installed verification are required;
previous 1.1.10 evidence below remains historical.
The live trace proved the inherited mitigation root cause and is detached;
the desktop launch correction and general action/message checks pass in source.
Storage correction, integrated verification and final1.1.11 delivery are verified,
including the real desktop-profile worker and ready integration helper. The
installed app retains desktop audit mode; the installer retains its protection.

Current correction: S8 COMPLETE through1.1.10 for PREVIEW-13/14. The installed1.1.9
orbit behavior passed scripted correctness but regressed rendering performance. PREVIEW-14
requires processing every ordered camera sample without drawing for each sample,
retaining one explicit frame capture per render batch and completed-frame
presentation. Port the selected pinned F3D controller math if its input API
couples camera updates to immediate rendering; this implementation choice
preserves the user's native orbit behavior rather than requiring that API.
Compare camera state with the pinned native controller for circular/reverse/pole
and pan paths; measure whole batch input work, capture and transfer for realistic
bursts on the real model. Require zero implicit input renders and no sample/path
loss, quality reduction, arbitrary timer, throttle or input-delay workaround.
For native numeric comparison, position/focal and ordinary up components use
1e-7 absolute tolerance. At the native1e-10-degree pole clamp only, up components
allow1e-4 (<.006 degrees): the projected basis is ill-conditioned there, while
position/focal stay strict. Pole limits/upright behavior remain separately tested.
Deliver and independently verify one final1.1.10 release and installed update.

Reconciliation: camera/native parity, ordered burst/zero implicit draws, full
gesture/preview/frame-pressure acceptance pass. Normalv1.1.10 sourceaf82ca29eb46261ea62e2cf193f664333923d844
and all six assets match; local/retrieved real native/app workflows pass. All792
installed files and reopened mainPID52824 match; the user reports performance
fixed. Current external view has no helper owner/startup/stored wine opt-in, so
no fresh Win+E readiness is claimed and no setting is changed. Exact task cleanup
passes. No ACTIVE stage or S8 blocker/deferral. S9/S11 remain NOT STARTED and
S6/S7 postponed. See the1.1.10 verification record.

PREVIEW-13 was authorized by the user's circular
mouse-gesture regression report. Use the pinned F3D default input controller's
fixed model-up orbit/pole behavior instead of camera-local trackball math.
Circular drags must expose sides/underside without accumulating unwanted roll.
Preserve current right/middle/Shift pan mapping, wheel zoom, camera buttons,
frame presentation, DPI/resize, animation and native worker/cancellation ownership.
Verify an ordered circular/reverse circular gesture, vertical pole limits,
camera-up/focal/distance, pan/zoom/reset, actual large-model previews and teardown
through hidden app actions; compare with pinned native controller source/API.
The1.1.9 normal release, independent retrieval and installed updater hashes/main/
helper readiness passed; the subsequent performance regression reopened S8 and
is resolved in1.1.10. No unrelated S9/S11/S6/S7 work.

Historical extension: S8 is COMPLETE through1.1.8 for the previous refinement round.
PREVIEW-12: correct continuous mouse rotation/frame presentation, remove PNG
encode/decode from interactive rendering, size native frames for the viewport
and DPI, preserve camera/animation/cancellation/resource ownership, and provide
F3D-quality anti-aliasing/lighting/grid presentation consistent with the theme.
Inspect the pinned native API/source; verify sustained mouse gestures produce
intermediate presented frames (not only a final jump), camera motion and native
pixel orientation/alpha, actual large/animated models, resize/DPI and teardown.
Measure relevant render/presentation stages; do not invent a frame-rate guarantee.
CORE-14: replace the Settings paper roll with themed vertical category tabs on
the left, widening the default window to preserve the existing content area.
Display only the selected category; retain every setting, handler/reset/persistence
and keyboard/accessibility behavior. Verify navigation/settings and unclipped
dark/light100/150% layouts, including scrolling within a tall category.
CORE-15: Help's left category becomes bold automatically for the section being
read, including scrolling, category clicks, search filtering and resize. Use
actual layout/scroll events; no polling or feedback loops that move the reader.
JUMP-03: investigate the native pinned/recent folder expansion shown in the
user's StartAllBack screenshot and its taskbar Jump List equivalent. Document
how Pathweft can expose real folder destinations, pin/recent/removal/privacy,
application identity and cold/warm launch under S11/JUMP-01..02. This request
authorizes bounded investigation and a concrete implementation plan, not a
StartAllBack patch, desktop takeover or premature S11 implementation. Deliver
PREVIEW-12/CORE-14/15 together in one verified normal release, retaining current
opt-ins/user settings and the installed updater workflow. No S6/S7/S9 work.

Current1.1.8 reconciliation: PREVIEW-12, CORE-14/15 and JUMP-03 research pass.
Normal release/tagv1.1.8 source64118e927b71d528fdc6626ae3315e4faeafcd12
has six verified assets. Actual local and independently retrieved native/app
checks pass, as do792 installed hashes and reopened main/helper readiness after
the user's updater. Exact task scratch cleanup passes. No ACTIVE stage or S8
blocker/tracked deferral remains. S11 runtime implementation remains NOT STARTED;
S6/S7 are postponed and S9 is NOT STARTED. See the1.1.8 verification record.

Historical1.1.7 reconciliation: CORE-12/13 source,
hidden real-account/navigation/layout acceptance, final package, normal six-asset
publication, independent retrieved native/app verification and the user's actual
installed update pass. Release source is
eeb5d40a0b7ef2a3799445ad352ec21a5bad2c3b, tag v1.1.7. All 792 installed members
match the released manifest; reopened main PID12928/helper PID40692 use the
installed executable, helper ownership/start identity matches and its ready
event is signalled. Recovery remains version2. Exact scratch cleanup passes.
No required S8 blocker or tracked deferral remains; no ACTIVE implementation
stage. S6/S7 remain postponed and S9/S11 are NOT STARTED. No desktop control,
forced close, reinstall or live handler rewrite was performed.
The user updated to1.1.6 through the built-in updater;
the new main application and Win+E helper are running. The user confirms Explorer
navigation stays in Explorer and Win+E works. User testing of external folder
links is expressly left until a real use case; retain the hidden native evidence
and distinguish that from a physical user check. Installed identity reconciliation
is now verified; keep the external-tool registry-view discrepancy separate from
that evidence and do not replace live handlers from that diagnostic view.

CORE-12 (2026-10-31): automatically collapse the bottom statistics strip whenever
it contains no meaningful figures, particularly This PC's fake folder total and
empty latest-change card. Collapse each unavailable card and its columns/gaps,
and reclaim the whole strip's height/margin when none remain. Preserve full,
compact and disabled preferences; navigating to useful folder/archive/search
content or changing active panes restores applicable cards automatically. A real
empty folder's available drive-capacity card can remain, while empty placeholder
folder/latest-change cards stay hidden. This PC's footer should count locations
without inventing folder/file/byte totals. Use the existing Native/Original design,
without new controls or animation. Verify actual hidden single/split navigation,
selection, empty content, global search, native/virtual archive data and settings
changes, plus dark/light100/150% layout bounds and reclaimed height. Deliver one
normal verified update after integrated acceptance; preserve live user work.

CORE-13 (2026-10-31): for Google Drive's streaming mounts, show the actual
per-account cloud capacity, used/free space and percentage consistently in This
PC, the sidebar and applicable capacity cards. The filesystem's cache-volume
capacity is not the account's cloud quota. Associate accounts through provider
mount metadata, never fixed drive letters or screenshot numbers. Prefer a
read-only provider-exposed local source; do not copy the desktop client's auth
tokens or change its streaming/cache settings. Keep local-cache figures distinctly
labelled where relevant. An unavailable quota must be explicit, and must not hide
an otherwise ready cloud mount or present local disk figures as cloud capacity.
Verify both real mounted accounts, numeric interpretation, mount changes and
unknown/unlimited/unavailable states, plus existing local/network drive behavior.
Finish this authorized refinement in the same active S8 integration/delivery.

Previous reconciliation: S8 was BLOCKED on installed verification of the SHELL-01
Explorer-navigation correction. Normal 1.1.6 is published at source
a7648b9d51c63d5aadac9e96b48ecbd8a428581c. Independently retrieved hashes, real
32/64-bit native Shell/COM/browser workflows and packaged app checks pass.
Scratch cleanup is verified. The existing 1.1.5 main application is still running;
the installer requires its normal user-controlled exit. Installation and its
actual installed routing/identity/profile-preservation checks remain required.
Resume them after that exit; do not force-close user work. Overall S8 is not
complete. S9 remains NOT STARTED.
The correction uses a native DelegateExecute handler: a Shell browser site routes
through that browser's BrowseObject, while an external filesystem request launches
Pathweft. Keep 32/64-bit COM registration reversible, migrate only wholly owned
old opt-ins, and retain disabled/third-party owners. An update never needs to
terminate an Explorer caller holding the previous DLL (SHELL-06: one fixed file name,
a held copy is moved aside; the earlier per-version file names are superseded).
Refresh folder integration's Settings state when its window activates; its old
constructor-time label is not evidence of current handler ownership.
Earlier S8 is COMPLETE through the user-requested1.1.5 refinements
below, normally published at source3fa4b465775ce411a89ba2628b1907420facac50.
Independent retrieval, actual packaged workflows, installed hashes/app-host
self-test, preserved settings/routing and exact scratch cleanup pass. There is
no blocker or required deferral in that prior closure. The earlier authorized S8 scope through CORE-09/10 and
PREVIEW-06/07 is COMPLETE in normally published and independently retrieved/
installed1.1.4 (source8552fbdc4a0c38acf7cbb76d98d1ef3d227b6063), with exact
scratch cleanup verified. This does
not complete the separately postponed S6/S7 or unstarted S9/S11 requirements.

Additional user-directed S8 refinements (2026-10-31), CORE-11 and PREVIEW-08:
show rounded free-space percentages beside the measured free-space number in
This PC, computed from each volume's real available/total values. Share usage
warning colors between This PC and sidebar: blue below 80% used,
amber from 80% and red from 90%. These are explicit Pathweft thresholds, not a
claim that Explorer implements an amber tier. The user's subsequent clarification
requires unavailable/no-media drives hidden in This PC as in the sidebar;
refresh must restore them when media is available. This supersedes CORE-09's
earlier placeholder-row presentation, without hiding ready cloud/network volumes.
Identify supported virtual cloud volumes using Windows mount/provider metadata,
never drive letters or account names; show cloud/provider identity instead of
misleading physical FAT32/exFAT labels, retaining raw format in tooltips.
Replace F3D and PDF preview text actions with conventional icon buttons and
tooltips/accessibility names. Theme the animation selector, including its popup,
focus and selection states. Composite model rendering into the preview pane so
there is no contrasting black rectangular cutoff. Keep camera, animation and
PDF navigation behavior. Verify real cloud mounts, warning boundaries and actual
large-model/animated/PDF controls in hidden dark/light layouts at 100/150% text
scale; then deliver one normal 1.1.5 release, independently retrieve and verify
its package, and install with existing settings/routing preserved.
PREVIEW-09, added by the user's executable-properties screenshots: show a themed,
selectable details view for .exe metadata including available description/company,
file/product versions, copyright, original filename, language, architecture,
file size, dates and location. Read resources/PE headers only; never execute the
selected application. Missing version fields stay omitted, malformed headers
must not crash the preview. Verify actual signed/unsigned and no-version files,
source preservation, selection changes and module disable behavior.
PREVIEW-10, subsequent user clarification: extend the themed expandable folder/
file tree to every ordinary native folder and virtual folder inside supported
compressed containers. Read native branches asynchronously only when expanded;
preserve names, type icons, file sizes, natural folder-first sorting and hidden
visibility. Show clear empty/inaccessible-folder states, without extracting or
executing files. Cancel obsolete branch loads on selection change/closure.
PREVIEW-11: when the active pane has no selected item (including the parent row),
collapse the side preview and its splitter/column completely. Restore the saved
preview width on a new selection when preview remains enabled; do not change the
user's enabled preference. Caption buttons must remain correctly reserved in
single/split layouts. Verify actual selection clearing/restoration, disabled
preview, pending folder/model cleanup and themed rendering without desktop input.
These additions supersede the still-unpublished initial1.1.5 package atbb946b7;
no intermediate release is authorized.

Additional S8 user requirement (2026-10-31), CORE-09: This PC must show drive
capacity/free space and usage bars using the same measured volume data as the
sidebar, with useful network share/provider details and capacity bars when
available. Show external-drive connection speed from Windows' actual USB link
information, including the reported E:/G: 10-Gbps expectation; distinguish the
negotiated connection from device capability and measured transfer throughput.
Unknown/unavailable media or unsupported speed reporting must remain honest.
Read device/volume information asynchronously without administrator prompts,
write benchmarks, USB resets or desktop takeover. Verify real local/external/
network drives, navigation/refresh, missing-media states and themed layout.
Integrate this before the pending final release; earlier unpublished packages
are superseded qualification output, not separate deliveries.
CORE-10 adds dynamic detail columns: retain Name; omit columns with no meaningful
data in the current folder/search/drive view, restore them when asynchronous
metadata or incoming results supply values, and preserve widths/applicable sort/
navigation. A drive-only sort resets to Name when entering file search.
Use drive-specific capacity/free/filesystem/connection columns in This PC and
normal file metadata elsewhere. Verify empty/mixed folders, async version/size,
search streaming, drive-to-folder transitions and resize without empty columns.
CORE-10 CRC32 column (user request, 1.1.56): the Details header context menu
offers a CRC32 column (8 uppercase hex digits, sortable, blank for folders and
entries without a value). Inside archives it shows the container's stored CRC32
without extraction and is visible by default; folders hide it by default. When
turned on for folders, files are hashed lazily on a background low-I/O-priority
thread, visible rows first, cancelled on navigation, hiding or close, never
blocking the UI. Values are cached in memory by path, size and last write; cloud
or offline placeholders stay blank and are never hydrated. TAR/GZip, RAR5 entries
hashed with BLAKE2 and other formats without stored CRC32 stay blank. Each
choice persists separately for archives and folders.

Post-v1.1.3 user additions (2026-10-31), owned by S8: replace the About
Diagnostics expander/telemetry with an Open settings folder button (CORE-03).
PREVIEW-06 replaces flat archive text with an expandable, themed folder/file tree
matching the sidebar Folders selector, concise names, keyboard expansion,
scrolling and sizes; enumerate metadata without extracting entries, preserve
empty/implicit directories, and release obsolete preview work.
PREVIEW-07 promotes the F3D module beyond the GLB prototype: remove its file-size
and embedded-resource restrictions, select the formats supported by the bundled
readers, and provide mouse orbit, pan, wheel zoom, fit/reset and keyboard access,
plus native animation clip selection, playback and timeline when present.
Keep module opt-in, native rendering inside Pathweft, asynchronous rendering and
actual worker teardown. Verify a real user model above 64 MiB, camera/frame
changes, supported external-resource models, disabled/malformed cases and
unchanged source assets. Engine reader/rendering limitations remain explicit;
3D editing and formats unavailable in the bundled engine are not promised.
Complete integrated hidden/rendered checks, normal final release, independent
package retrieval and installation verification. No Sandbox or desktop takeover.
The preceding v1.1.3 correction below is delivered and verified.

Post-v1.1.2 correction: clicking outside the search popup must dismiss it even
if WPF still reports keyboard focus in the query field during deactivation.
Moving focus into its owned preview keeps that interaction open; moving outside
the popup/preview dismisses both. Escape remains available, and reopening must
not be closed by a previous deactivation callback. S8 owns this WIDGET-01/02
correction, focused hidden regression checks and final v1.1.3 delivery.
The same correction includes the reported archive-to-folder drag freeze and
delayed drop: internal archive drags must start without extracting on the UI
thread, submit the existing archive transfer queue on drop, preserve source
contents and interoperation, and never drop into a later pointer location after
preparation. Restore the redirected Windows Downloads known folder in Favorites.
Existing Explorer windows must retain their own subfolder navigation while
opt-in external folder launches route to Pathweft; SHELL-01 owns this boundary.

Create a responsive Windows folder browser with connected Everything search,
taskbar search, internal previews and improved transfers in one maintained
product. Keep normal views uncluttered and expose advanced controls in settings.

The setup request established the environment, public fork and specification.
On 2026-10-28 the user authorized **implementation of S1 using Specification-Gated
Implementation**. This includes independent identity, real pane search and its
required verification. After S1 completion, the user authorized **S2, the connected
taskbar workflow**, by requesting the next stage. On 2026-10-29 the user requested
the next stage again, authorizing **S3, internal selectable previews**. The same
day the user added an F3D GLB prototype to S3 and requested a separate **S4 archive
browsing/editing stage**, including rename/copy/cut/paste. REA-driven transfers
remain S5. The user subsequently requested plan review and a final integration task:
Everything inside the existing StartAllBack search, explicitly anticipating a
hook/hack because native support appears absent. This is **S6 StartAllBack search
integration**. The user then explicitly expanded the long-term outcome to
**Everything in every search location and the Windows Search service disabled**.
The user subsequently revised that target: **retain WSearch for Outlook, reduce
its filesystem indexing scope and use Everything for filesystem search**. This
explicitly supersedes service retirement; unavoidable Windows-managed indexing
exceptions must be identified. That scoped migration is **S7**, after S6;
final delivery moves to **S8**. This request authorizes specification/plan review,
not immediate service shutdown, hook activation or modification of installed
applications. The user then authorized the next implementation stage, S4, after
this plan update. S1-S4 are complete. On 2026-10-29, after reviewing unarr and
bitplane/rars, the user authorized trying rars and delegated the integration
choice. S4R extends native archives with a pinned embedded Rust RAR writer;
it precedes S5 and does not authorize a wider Rust port. No
intermediate product release is authorized. User default-handler and Windows
Search changes are not part of the S1-S3 trials.

Source integration is selective: port useful modules and add-on source rather
than requiring the complete donor applications. The 2026-10-28 clarification
makes REA analysis of TeraCopy a required basis for transfer development.
The 2026-10-29 clarification prefers native integration: use source/native SDK
libraries inside the application wherever practical, with Pathweft owning the
interface, settings and resource lifecycle. Do not make standalone viewer or
archive utility windows the default integration. Record an unavoidable external
process boundary explicitly rather than presenting it as an embedded module.

On 2026-10-30 the user clarified S6's presentation: retain StartAllBack's grouped
layout, show a reduced Everything-backed subset within each file category, and
use See more results for the complete EverythingToolbar-derived view. A handoff
that leaves Windows Search producing the compact file results is not the target.
Preserve Programs and Settings functionality if technically achievable and qualify
their actual backend dependencies. The user also requested StartAllBack folder
launches to prefer Pathweft, and investigation of Directory Opus's Explorer
replacement as the reference for replacing the inherited FileLabs window watcher.
StartAllBack-specific routing belongs to S6; broader default-handler replacement
and its final delivered recovery belong to the existing S8 SHELL-01 scope. The
conditional discussion of WSearch being disabled does not authorize disabling the
host service or remove the retained Outlook requirement.

Owner decision, 2026-12-07 (specification 1.129): "Looking at the task manager I think we forgot to disable the windows
indexer". The product thread disabled and stopped the host's Windows Search service the same day, through the
administrator broker (previous start type Automatic, Delayed Start; reverting means setting that start type again
and starting the service). This supersedes the retain-WSearch-for-Outlook target: Outlook Classic is now only a
fallback mail client, and its search runs without the index. EVERYWHERE-04 (reduce WSearch's scope) and the Outlook
part of EVERYWHERE-05 no longer apply. Pathweft itself never depends on Windows Search.

The user's subsequent update clarification makes current-version qualification
the S6 test direction. Do not downgrade Windows or StartAllBack merely to retain
an earlier test baseline. Keep earlier-build findings as comparison evidence and
qualify changed private interfaces on current builds. Exact artifact identities
remain required for each capture and supported combination; they do not impose a
product requirement to freeze updates or promise unverified update compatibility.

The user subsequently explicitly directed execution to **jump to S8** and deliver
the file explorer before continuing the broader Windows search work. S8 now
depends on completed S1-S5/S4R/S4U, not S6/S7. S6 is parked by this user-directed
priority boundary and S7 remains unstarted; their requirements remain required
later work, outside this core file-explorer release. They are not satisfied by
S8 or removed from the program. Overall program completion remains distinct from
this S8 core release. The Sandbox was shut down at the user's request.

S8 must keep shell integration opt-in in its proper Windows integration settings
section, review and selectively adopt useful upstream changes before compilation,
and provide an alternate restrained Windows-style theme with accent support.
Use the user's File Labs and Explorer screenshots plus Huashu design guidance as
references; retain the existing appearance as a selectable option. This explicit
core-first delivery instruction supersedes earlier all-stages-before-release
ordering for this release only. It does not authorize resuming S6/S7 or changing
live Windows Search/Outlook configuration.

The user requires subsequent verification without taking over active host
windows. Prefer the existing app-owned hidden diagnostics and direct native
Shell callers. Do not activate their windows or synthesize desktop input.
Keep any remaining actual menu-caller criterion explicit until user-controlled
or genuinely isolated evidence qualifies it; hidden rendering alone does not
prove StartAllBack's menu action. This execution constraint does not waive
SHELL-01 or authorize restarting the parked Sandbox/S6 work.

The user then explicitly confirmed that the StartAllBack-specific folder-link
check belongs to postponed S6. Normal filesystem folder/shortcut routing has
already been qualified independently; do not make further Start-menu actions
an S8 core-release gate. SAB-06 owns the actual StartAllBack entry points,
including their Shell/known-folder/library distinctions and direct routing.
This preserves that requirement in S6 rather than waiving its eventual acceptance.

On 2026-10-31 the user explicitly stopped all Sandbox work and directed S8
delivery and installation on the host. Use the completed actual per-user host
install/update/uninstall and preservation trials, then verify the final published
and installed package. A separate Sandbox/guest acceptance run is no longer an
S8 gate. Keep integration opt-in and preserve existing settings during installation.

## 2. Source baseline and provenance

| Source | Pinned baseline | Role |
| --- | --- | --- |
| [File Labs](https://github.com/limburatorul/file-labs/tree/a8d5a5ca81ab4b70d26e293e69b9cc402baa77b6) | `a8d5a5ca81ab4b70d26e293e69b9cc402baa77b6` | Fork source, development version 1.0.62; latest published release observed v1.0.61 |
| [EverythingToolbar](https://github.com/srwi/EverythingToolbar/tree/a4379f181ea8e9b4d3ff8b0e5178d8d39491830c) | `a4379f181ea8e9b4d3ff8b0e5178d8d39491830c` | Selected search clients, controls and taskbar integration |
| [QuickLook](https://github.com/QL-Win/QuickLook/tree/2ec219aa18416c6e3b89d6aad3d82d10610f917f) | `2ec219aa18416c6e3b89d6aad3d82d10610f917f` | Viewer host/contract, selected viewers and add-ons; .NET Framework 4.6.2 donor |
| Everything engine | 1.4.1.1032 (until 1.1.79) | Retired by SEARCH-09: no longer used or packaged; the Pathweft index service (native/pathweft-index) replaces it. |
| F3D | 4.0.0, b72c7b5c9244e4a0c12975ce6546645c1a8b2680 | Source-derived C API/offscreen rendering for the S3 GLB prototype |
| 7-Zip | Pin source/SDK/runtime in S4 | Native archive browsing and supported edit operations |
| rars | `f7098c7b9a1e844555daad1d376fd1f043adba2c`, crate 0.13.0 (was e2415a2 / 0.12.3 until 1.1.103) | S4R embedded RAR encoder/rewrite API; Apache-2.0; independently qualify before enabling edits |
| TeraCopy | 4.0.5.0 x64, signed main SHA-256 `1f0cca0be4e6a22e856c3b0de6655a1af8059a06cc66133398307de335098c6f` | Required REA reference, not a product runtime dependency. Evidence and bounded behavior adoption: [S5 transfer contract](S5-TRANSFER-ADOPTION.md). |
| StartAllBack | Host 3.9.25; current isolated qualification 3.9.28 on 2026-10-30; identify exact artifact/hash and Windows dependencies for each capture | Proprietary host for a version-bound native search adapter; current-build qualification replaces routine downgrades; no donor binary redistribution or provider-hook feasibility claimed |

File Labs currently targets .NET 8/WPF. It uses recursive filesystem search
capped at 10,000 results, implements its own previews plus an external QuickLook
bridge, and retains upstream product/update identities. This newer baseline
already includes optional concurrent small-file copying. The older v1.0.53
serial-copy assessment must not be represented as current behavior. Neither
source inspection nor upstream timing claims prove comparative performance.

Pin every imported source/dependency. Reassess relevant drift before adopting
another revision. Preserve upstream history; do not import unrelated product code.

## 3. Setup acceptance

| ID | Requirement | Acceptance evidence |
| --- | --- | --- |
| ENV-01 | Named public fork preserving upstream lineage | GitHub reports `Darkaxt/Pathweft`, public, fork=true, parent `limburatorul/file-labs` |
| ENV-02 | Maintained checkout and correct remote ownership | Origin is Pathweft, upstream is File Labs, default GitHub target is the fork, clean committed worktree and matching remote head |
| ENV-03 | Reviewable development environment | Installed compatible SDK selected; Release compile succeeds; generated scratch reviewed/cleaned; retained dependencies have an ongoing project consumer |
| ENV-04 | Published project documentation | Specification, complete stage map, development notes and truthful setup evidence committed/pushed and read back independently |

## 4. Product requirements

Each row specifies required behavior and its acceptance boundary. Cross-cutting
criteria apply within the implementing stage and again at the packaged boundary.

### Identity, browsing and interface

| ID | Requirement and acceptance |
| --- | --- |
| CORE-01 | Give Pathweft independent executable/product, settings, IPC/single-instance, agent/startup, shell, installer and updater identities. Verify side-by-side isolation from File Labs: no forwarding into, migrating, overwriting or uninstalling it. Establish isolation before ordinary-user-state runtime trials. |
| CORE-02 | Preserve usable folder navigation, tabs, one/two panes, selection, keyboard actions, clipboard and drag/drop. Verify representative real folders and cross-pane operations, including a large listing. Inherited source is not proof of runtime correctness. |
| CORE-03 | One settings interface owns integrations and module controls; normal views remain uncluttered. Settings starts with actionable preferences, not a search implementation/qualification report. Keep search instructions, version/paging/coverage details and verification terminology in Help or developer documentation; preserve concise actionable availability/unsupported-operation messages. Before accepting UI changes, establish concrete layout/display-scale expectations and inspect current rendered screenshots at representative sizes. |
| CORE-04 | S8 provides an alternate Native appearance with neutral surfaces, restrained selection/focus and Windows accent support. Appearance settings select the existing or Native theme and system/custom accent; persist the choice and apply it consistently to panes, settings, taskbar search and product dialogs. Follow Windows light/dark and high-contrast preferences where supported; retain readable text and keyboard focus. Inspect actual rendered single/split layouts and settings at 100%/150% scale and representative window widths, including live theme/accent changes and restart persistence. Keep the existing theme available. |
| CORE-05 | Before S8 compilation, review upstream source/dependency drift against the imported revisions, record concrete adoption/non-adoption decisions and integrate applicable fixes. Preserve fork identity, implemented Everything/native archive/preview/transfer behavior, source provenance and notices. Adopted behavior receives focused regression checks and the final integrated release verification; do not blindly replace fork implementations or upgrade dependencies without a relevant benefit. |
| CORE-06 | Automatic file opening (double-click/Enter) with the internal editor enabled must use the Windows association when the editor cannot read the file, without an editor error or empty window. Check actual readability before creating the editor, reuse decoded content once accepted, and preserve an already-open document's unsaved content. Apply the same decision to archive working copies while preserving their ownership. Disabling the editor uses Windows associations; explicit F4/Edit continues to request editing. Verify unsupported extensions and rejected HTML content/size through the actual double-click route, supported text/HTML, disabled-editor behavior, archive routing and absence of host focus. |
| CORE-07 | Replace the app-wide pink tile/dark-folder icon with a transparent Windows-yellow/gold folder, retaining the two-pane list motif with three left lines, two right lines and the central divider. Use contrasting brown marks, remove the bottom-right line, and fill the icon canvas enough to match Explorer's apparent folder size (about 92% width). Include native Windows icon sizes from 16 through 256 pixels. Apply through the shared WPF resource, executable/window/tray/shortcut identity and installer/uninstaller; verify alpha/color, small-size legibility and final packaged resources. |
| CORE-08 | Replace the sidebar's hard top/bottom scrolling cutoffs with a soft opacity fade over the final18 logical pixels of the content viewport, only on edges with content beyond them. Fade the viewport content, keeping the scrollbar, app title and footer controls sharp and interactive. Respect resize, scroll, section/extent and 100%/150% text-scale changes; show no fade when all content fits or in Windows high contrast. Use transparency over the existing background rather than a hardcoded color. Inspect actual top/middle/bottom WPF renders and verify scrollbar/input ownership without host desktop input. |
| CORE-09 | S8 This PC drive capacity/free/usage and network details plus truthful external connection speeds, as specified in current scope. Verify actual inventory, live refresh/navigation, unknown media/speed, native USB evidence and dark/light responsive layout. |
| CORE-10 | S8 dynamic detail columns described in current scope; verify data-driven visibility, asynchronous metadata/results, width/sort preservation and contextual navigation. |
| CORE-11 | S8 measured free-space percentages, shared capacity warning colors and provider-based cloud drive identity, as specified in current scope. Verify actual mounts and unavailable capacity. |
| CORE-22 | S17 approved yellow-folder/dark-compass application icon. Transparent multiresolution assets must remain legible at small sizes, retain polished larger detail, appear in embedded WPF/native/package surfaces, and preserve the existing Windows application/shortcut/Jump List identity. |
| CORE-24 | Next-release taskbar icon sizing: enlarge visible folder/compass artwork approximately10-15% relative to1.1.25 while preserving design, transparency, canvas bounds and Windows identity. Verify actual packaged taskbar appearance and small-size legibility at representative display scales. |
| CORE-25 | Next-release changelog artwork: use ImageGen to create twelve distinct, visually consistent Pathweft banners for January through December. Preserve the 960:170 banner presentation and release-month selection, bundle the complete annual set, avoid year rollover gaps, inspect each asset and verify all twelve month selections in the actual packaged changelog. S18 owns this next-release companion; no standalone artwork-only release is requested. |
| CORE-26 | Remove the duplicated address-bar drive-capacity strip; retain sidebar/lower-card capacity and real errors/loading. Read-only archives use the user-selected ImageGen diagonal corner ribbon with centered READ-ONLY text, faint fill/lines/text and the user's accepted0.55 overall opacity. Reach the outer pane's right/bottom borders through unused footer space; keep footer/actions readable and clickable. Editable archives stay unlabelled. Verify theme/scale/navigation and real edge alignment. S18 owns this same-release refinement. |
| CORE-27 | Actual foreground folder/address resolution/search work owns a subtle loading background inside the address field. Preserve its current surface as the active region, black remaining track in dark mode and suitable light/high-contrast appearance; use an indeterminate band when there is no meaningful total. Never fake percentages, reset drafts/caret/focus or flash this state for background sizing/metadata refreshes. Complete/error/cancel/superseding operations retire their own indication and animation. Qualify pending real work, actual completion/input preservation, theme/scaling/reduced-motion and delivered behavior in S18. |
| CRAFT-01 | Refresh the three delivered Office libraries to the reviewed WordCraft0.15.2, GridCraft0.16.1 and DeckCraft0.15.1 source pins. Preserve current declared-format support, actual pagination/sheet/slide navigation, import notes, original/MOTW preservation, single-attempt LibreOffice crash/error recovery and owned cancellation/exit. Compare old/new real rendering and qualify the complete workflow before adoption. |
| CRAFT-02 | Add source-built PhotoCraft0.20.2 read-only rendering for native .pcraft and PSD/PSB, retaining composition/layers where its importer supports them. Qualify actual inputs, not only extension registration; retain existing image preview behavior. No editor/CLI/service dependency. |
| CRAFT-03 | Add source-built VectorCraft0.21.1 read-only document/artboard rendering for its native format and qualified SVG/PDF-compatible AI inputs. Qualify real importers and report unsupported legacy AI/EPS explicitly rather than inferring support. Preserve existing working image/PDF paths. |
| CRAFT-04 | Add source-built FigCraft0.15.1 read-only native document/frame rendering. Qualify actual .figcraft input and assess .fig independently; preserve the current embedded-thumbnail route when native Figma parsing is unavailable. |
| CRAFT-05 | Qualify PdfCraft0.18.2's selected parser/text/render libraries against the existing Windows PDF viewer. Retain the existing rendering path unless an actual fidelity/resource comparison supports replacement; provide independently qualified native PDF text extraction through the owned core boundary. Scanned pages are image-only without OCR. |
| CRAFT-06 | Expose reusable read-only text extraction through the selected source-built cores and app-owned workers without breaking existing rendering calls. Return bounded batches of strings with stable native source locations (paragraph/table path, sheet/cell, slide/text object, PDF page and applicable native text layers/objects), continuation/completion and explicit unsupported/image-only/import-warning states. Do not equate successful rendering with text completeness. Qualify Unicode/order/locations, empty/protected/malformed input, cancellation, bounded replies and actual native exit; no index database, scheduler, full-text retention or OCR in this stage. |
| CRAFT-07 | Pin selected donor/font/dependency sources and actual build graphs/notices, inspect used-path advisories and Windows/runtime compatibility, and package only required libraries/runtime assets. Preserve source/preview leases, current storage settings and Windows identity; qualify sidebar/PiP/Windowed/archive and repeated selection/resource reclamation. Deliver one final normal release with complete corresponding sources, independent downloaded-package and applicable installed acceptance. |

On 2026-10-31, the user also requested EverythingToolbar's four inline search
toggles: Match case, Match whole word, Match path and Regex. They belong at the
right end of the single address/search field, with accessible names, tooltips,
visible selected states and actual Everything behavior. Match whole word is
disabled while Regex is enabled, matching the pinned donor. Options stay local
to each pane/search session and cross widget-to-pane handoff with its query;
they must not leak across the shared native client or bypass folder scope.

After verified v1.1.1 installation, the user reported the Settings action
"Restore previous folder handlers" clipped by the shared tab style's width cap.
CORE-03 requires its complete action label to fit or wrap at the minimum440-DIP
Settings width and at 100%/150% text scales. Preserve the width cap for actual
tabs and the existing restore action; do not invoke live recovery during visual
verification. This bounded correction remains S8 and receives a normal v1.1.2
patch through the existing release/install channel; v1.1.1 stays immutable.

On 2026-10-31, after v1.1.0 delivery, the user reported the Original theme's
active header/glow, excessive Settings prose, and the Native window's missing
green outer activation border. This reopens S8 for the bounded CORE-03/04
correction. Native window frames must use the actual Windows accent for the
active outer border when Windows enables colored title bars/borders, revert on
deactivation, refresh on system changes, and retain neutral caption surfaces.
Keep the existing Original theme selectable. Verify native DWM call results and frames
without taking host focus and inspect Settings at 100%/150%; no Sandbox/S6 work.
The user's later color clarification uses the sidebar's near-black background
for the Native dark outer window area behind the panes and summary cards; retain
the gray file-pane surfaces, Light mode and Windows high-contrast behavior.
The user subsequently reported a brown intermediate square on close and requested
black or immediate disappearance. After the header correction, qualify the
closing path and remove any Native client-only fade that exposes a colored DWM
surface. Preserve ordinary Windows closing behavior, settings and active work.

### File visibility and read-only cues (S4U)

On 2026-10-29 the user approved grayscale icons with a small lock and requested
Ctrl+H plus Linux-style dot names. This authorizes S4U before S5.

| ID | Requirement and acceptance |
| --- | --- |
| FILEUI-01 | Preserve icon shapes, filename brightness, selection and cloud/cut cues. Desaturate only icons/thumbnails and add a contrasting lower-right lock for confirmed read-only files or archive contents, in Details/List/icon views and physical unsupported containers/virtual entries. Give specific tooltip and accessible state. Directory ReadOnly customization bits do not prove access denial; do not infer ACL/admin rights or write user files to probe permission. Verify writable/read-only files, capability refusals, member states and refresh. |
| FILEUI-02 | Ctrl+H and the Hidden button share one persisted setting across both panes and widget. Handle file-list/filter/path contexts while preserving text, location/query and usable selection. Preserve inline rename and separate editor shortcuts; ignore auto-repeat/additional modifiers. Verify routed input/actions, both directions and separate-process persistence in an isolated profile. |
| FILEUI-03 | Hidden means Windows Hidden attribute or a basename starting '.', excluding navigation '.'/'..'. Apply the global setting to browsing/caches, breadcrumbs/path suggestions, recursive filesystem/Everything search and archives. Hide descendants of hidden directories from recursive search; direct navigation into a known hidden folder remains usable. Never alter filesystem attributes to implement visibility. Verify dot and Windows-hidden files/directories/descendants, ordinary dotted names, cache revisits, live attributes, paging/counts and real index behavior. |
| FILEUI-04 | While hidden files are concealed, a folder or archive listing's footer adds "· N hidden" for the entries FILEUI-03 left out of that listing (Windows Hidden, including protected system files, or dot-prefixed), counted by the same read with no extra enumeration and kept with the cached listing. Omit it when nothing is concealed or hidden files are shown; selection, filter, search and This PC footers are unchanged. The Hidden button stays a global setting and is never disabled by folder content. Verify the count against the folder on disk, a cached revisit and its absence when shown. |
| FILEUI-05 | The user's 2026-11-12 report: Copy path (menu and Ctrl+Shift+C, in panes and the search widget) puts each selected path in double quotes, one per line, as Explorer's Copy as path does, so a path with spaces pastes into a terminal as one argument. Pasting that text into the address field resolves it per SEARCH-01: surrounding whitespace and quotes are ignored, a folder opens and a file opens its folder with the file selected. Verify the quoted text and its round trip through the real address Enter route. |

Design contract: retain File Labs tokens and row metrics. Small 16-DIP icons
use an 8-DIP lock; tiles a 24-DIP lock. Keep icon opacity apart from existing
cut/inactive styling. Inspect actual hidden WPF Details/List/icon output at
100%/150% text scale. Approved generated concept supplies direction; production
uses existing native icons. Final packaged delivery remains S8; no stage release.
The expanded sidebar and new duplicate-finder scans use this same visibility
rule, retaining the tools' other exclusion rules. Indexed results are filtered
one requested page at a time; native match counts include filtered candidates,
and the footer distinguishes visible rows from candidates checked. Inaccessible
Windows attributes remain explicitly unknown; no writable/permission claim is
made from them. Dot names remain detectable even on an unavailable indexed path.

### File-name index search

| ID | Requirement and acceptance |
| --- | --- |
| SEARCH-01 | Use the actual Everything index inside panes, reusing selected EverythingToolbar client source. The user's 2026-10-31 clarification replaces the mode picker and separate search row with one browser-style address/search field in the existing path row. On Enter, first resolve the text as an existing path (including quoted, environment-variable and relative paths); navigate to a folder or reveal a file. If it does not resolve, search Everything within the current folder. This PC supplies global scope. Remove the second row, scope selector, funnel and search icons. Ctrl+L and Ctrl+F focus this same field. Preserve navigation/history, archive browsing, Unicode/spaces, wildcards/regex, paging and cancellation; compare against the real index. |
| SEARCH-02 | Page/lazily retrieve results and indexed metadata/sorts; do not eagerly decode every icon or enumerate all hits. Superseded queries cannot replace newer results. Verify rapid query changes, paging/sorting, empty results and changing/deleted paths. |
| SEARCH-03 | Share one deliberately selected engine instance/index between panes and widget, reusing an existing compatible instance where appropriate. Pin the binary/API version and own readiness/reconnect/instance lifecycle explicitly; never silently create a duplicate index. Keep the GUI unprivileged and necessary service privileges at the indexing boundary. |
| SEARCH-04 | Display concise true coverage and actionable engine availability. Under the user's 2026-10-31 Everything-only clarification, remove the filesystem-scan mode from the product UI; a failed path lookup falls back to Everything, never to a filesystem crawl. Unindexed/offline/network/non-NTFS coverage depends on the actual existing Everything index and must not be presented as complete. Path resolution must remain responsive and a superseded resolution/query cannot navigate or replace newer state. |
| SEARCH-05 | Owner request 2026-11-14 (issue #6; the Everything instance stopped answering and every search waited): Everything queries are bounded (45 seconds). On a timeout Pathweft reads Everything's status with a bounded window message: while it is loading or busy updating its index, search says so and nothing is restarted, because a restart would start that work over; folder sizing measures the folders itself instead of waiting. If Everything no longer answers status messages, or is idle yet has left queries unanswered for 3 minutes, Pathweft restarts that exact client instance (asks it to exit, stops only that process identity if it remains, relaunches it with its original command line), never the Everything service, and says so in the status. Owner request 2026-11-18 ("a monitor to keep Everything responsive"; 1.1.74 left a hung Everything alone for hours because typing cancelled the queries that counted towards the threshold, and the SDK's unbounded status call held the IPC thread behind the hung window): the app window checks Everything's window every 30 seconds whether or not anyone is searching, and restarts it once it has stayed hung for 2 minutes; a query that times out on a hung window restarts it at once; a caller's cancellations never delay either; the IPC thread reads index state with the bounded status message, never the SDK's unbounded call; restarts are at most one per 30 minutes (not once per session); verification profiles and the read-only MCP server never restart Everything. Verify timeout, loading/busy, immediate hung restart, idle threshold, cooldown, monitor run/reset/restart and caller-cancellation paths with a held native send, a substituted status/restart and a substituted clock. |
| SEARCH-06 | Owner request 2026-11-18 (Everything 1.4 repeatedly hangs and freezes search; the replacement is the Pathweft index service, docs/index-service/SPEC.md IDX-01..14, merged into this repository): every indexed query and indexed folder size goes to the Pathweft index service (`\\.\pipe\PathweftIndex`, framed JSON, PROTOCOL.md) when its pipe connects within 250 ms; otherwise to the existing Everything client (SEARCH-01..05 unchanged), and folder sizes otherwise measure the folders as before. An absent service is remembered for 10 seconds so a missing pipe does not slow every query. A named Everything instance (diagnostics) always goes to Everything. A service refusal (unsupported syntax) is shown as is, never retried on another engine; a lost connection or a service that does not answer within 30 seconds ends that request with a message and the next request reconnects. Pane searches ask for `visible_only` (Explorer shows only what the user can open); the MCP search returns every match with its `visible` flag; folder sizes are the service's administrator view. The search status names the engine that answered ("Pathweft index" or "Everything index"), and while any store is loading or scanning the result count says "index updating" without retrying or blocking. Size sources name the engine that supplied them. Verify engine selection, fallback, refusal, timeout/reconnect, visibility handling, updating hint and folder sizes against a substituted service and against the installed service. |
| SEARCH-07 | (Moved by SERVICES-01 to Settings > Services.) Settings > Windows integration gets a "Pathweft index" section: service state (running, not installed, not answering), version, memory and per-store rows (drive or folder, state, items, last error), the folder roots with Add folder... / Remove / Rescan, and Install / Update / Remove buttons. Folder-root changes go over the pipe as the user; installing, updating and removing the service go through the existing administrator session and only from the Program Files installation (the elevated action may only start a protected executable); other copies show the status only. Update appears when the shipped service binary differs from the installed one. Verify status rendering, folder-root add/remove/rescan against a substituted service, and the elevated commands' argument construction. |
| SERVICES-01 | Owner request on 1.1.162, 2026-12-07: "Could we add a service view in Pathweft to show relevant details and metrics about the indexing and network service status. And to be able to handle things like indexes folder contents and similar from a single place? Probably a settnig page for Services would be the best place for it". Settings gets a Services page after Windows integration, which keeps only a link to it. Pathweft index: the SEARCH-07 section (state, version, uptime, entries, memory, every drive and folder root with Rescan and Remove, Add folder, Install, Update, Remove) and the CONTENT-03 indexed contents, which also adds a folder with Add folder. Network monitor: the Windows service state and its process memory; from the service's health answer the capture (recording, events, slowest event, delivery lag, lost events), the writer (last write, rows, rows waiting, errors and the last error), the database (used and on-disk size, growth per day, size limit), how far back each level of detail goes and how long it is kept, programs, hosts and host names seen; from Protect: on or off, blocked programs, rules kept from GlassWire, blocked folders and the last GlassWire move with its Undo state; Refresh and Open the Network view. Protect's switch, rules and the GlassWire move stay in the Network view; the page changes no service. Acceptance: the network scenario opens Settings on Services against the fake service and finds the index section and the network figures from its health and Protect answers; Help describes the page; a capture of the page is reviewed. |
| SERVICES-02 | Owner on 1.1.164, 2026-12-07, about the Network monitor section of Settings > Services: "I like it, but [screenshot] could probably be redesigned so it looks like an actual UI and not like a blurb of text". The section shows the same figures as SERVICES-01 as interface instead of label and text lines: state chips (running, recording, memory) with a coloured dot; tiles three to a row with a large figure, a short label and a detail line for Capture (events recorded, events lost, longest delivery lag with the slowest event), Writing (rows written, rows waiting, write errors with the last error; the last write in the heading), Seen (programs, hosts, host names) and Protect (programs blocked, rules kept from GlassWire, blocked folders; an On or Off chip beside the heading); the database as its size with a bar against the size limit and its share in percent, the size on disk and the growth per day; History as a table of detail level, recorded since and kept for; the last GlassWire move as a row with its date, rules removed and created and an Undo chip. Lost events and write errors show in the risk colour. When the service does not answer, a chip gives its state and one line says why. Acceptance: the network scenario finds the chips, three tiles in each group laid out three to a row, the bar at the fake database's share and five history rows, and the page text; captures of the page and its network section are reviewed. |
| SEARCH-08 | Delivery: the setup and portable packages ship `index\pathweft-indexd.exe` and `index\pwindex.exe`, built from `native/pathweft-index` through the Rust gate; uninstalling Pathweft removes the service it installed. Installing or updating Pathweft does not install or restart the service by itself. Verify package contents and the uninstall entry. |
| SEARCH-09 | Owner request 2026-11-19 ("replacing Everything integration as soon as the Index service thread allows for it since I think the service is working as desired"): the Pathweft index service is Pathweft's only file-name index. Pathweft no longer talks to Everything: the Everything client and SDK DLL, the bundled Everything engine, the Everything monitor and restart (SEARCH-05, retired) and the named-instance selection are removed. Every indexed search (panes, the search widget, the MCP `search_files`, Maintenance and Scoop cleanup sizes) and every indexed folder size (pane rows, space analysis, MCP `get_folder_size`) goes to the service. When the service is absent or not answering, search says so and points to Settings > Windows integration > Pathweft index; it never falls back to a filesystem crawl (SEARCH-04), and folder sizes measure the folders on disk as before. Wherever an earlier requirement names Everything as the file-name index (SEARCH-01..04/06, CORE-20, MCP-02/03, WIDGET-01/02, SAB-02/03, EVERYWHERE-02..05) the engine is the Pathweft index service. The query language is the service's (docs/index-service/PROTOCOL.md), including the date functions `dm:`/`dc:` and `parent:` that MCP-03 relies on; other Everything functions are refused with the service's message, never answered differently. Setup installs or updates the service silently (SEARCH-08 revised) and uninstalling Pathweft removes it; the service keeps its folder roots for a later install. Settings keeps Install/Update/Remove as repair. Pathweft never stops, uninstalls or reconfigures the owner's Everything; it only stops using it. UI text, help, tooltips, MCP descriptions and size labels name the Pathweft index, not Everything. Debug verification profiles query the installed index service read-only (no folder roots added or removed, no rescans), as they previously queried the owner's Everything; scenarios that need an absent, refusing or slow service substitute one. Verify: no Everything binary or reference in the packages; searches, folder sizes, widget and MCP against the installed service; the absent-service message and on-disk folder sizes; the setup install/update and uninstall of the service in the update progress checks; the converted verification scenarios. |
| SEARCH-10 | Pending issue from the 1.1.81 release (verification/2026-11-19-release-1.1.81.md): space analysis, which has no folder watcher of its own, takes an indexed folder size only when the folder has not been written in the last two seconds (the index reads the NTFS change journal every 250 ms); a folder written more recently is measured, so the analysis counts a file written just before it ran. Pane folder-size rows keep their watcher-driven freshness: a folder their watcher reports changed is measured. Verify by the Sizing119 package check, which writes a nested file immediately before the analysis. Revised 2026-11-24 by CORE-32 (spec 1.59): a folder written in the last 600 ms is asked for from the index once 600 ms have passed since that write, instead of being measured on disk; the indexed-sizes scenario verifies that the file written just before is counted. |
| SEARCH-11 | Owner report 2026-11-29 on 1.1.119: a *.pdf search over his ebook share listed a file in a folder the share no longer shows (its preview: "Could not find file"), then: "I believe Pathweft itself could ping each result to validate that it at least exist on each search", "or that could be added to othe index API". Found by the S87 investigation: the share holds two folders whose names differ only in case; Windows opens one of them for both names, and the index service's connection opened the other, so the service saw (and would confirm) a file the owner cannot open; a folder store is also listed again only on its schedule (at most every 6 hours), so a file removed on the server stays indexed until then. Required: every indexed hit Pathweft shows is checked on disk in the signed-in user's session, several at once. Pane search does not list a hit found gone (not found while its drive or share answers) and its status says how many indexed matches are no longer on disk; a hit whose drive or share does not answer is kept as before; two hits whose paths differ only in case are both listed (as Windows lists both folders) and are not taken for an index change during paging. The Start menu's file results leave out gone hits. The MCP search_files rows gain exists (true; false when gone; null when unanswered). The check is made by Pathweft rather than by the index service because only the user's own session sees what the user can open. Help and What's new describe it. Acceptance (index-service scenario against a substituted service): of four hits (a file, the same file with its name in other case, a gone file, a file on a drive that does not answer) the pane lists the first, second and fourth, the status counts one gone match and reports no paging change, and the probes tell present, gone file, gone folder and unanswered apart. |
| SEARCH-12 | Owner report 2026-12-02 on 1.1.130, a screenshot of the Start menu search for "Hobbit" showing "Files and folders were not searched: The connection to the Pathweft index was lost. Search again to reconnect." The service was running and answered the same query; found by the product thread from the source: the service admits 16 connections in all and closes any more at once, while the Start menu asks the index six queries per typed letter, each on its own connection, and connections were kept for reuse without a limit, so typing a word could pass 16 and the closed connection was reported as lost. Each Pathweft process uses at most 3 index connections at a time, reused; further requests wait for one, so the service's limit is not reached by Pathweft's own windows, helper and MCP. Acceptance: debug build; source inspection; existing scenario passes; owner check after install. |
| SEARCH-13 | Owner 2026-12-02 on 1.1.130, after SEARCH-12: "Can you not white half a second at least before sending the first connection?" and "I mean to wait for me to stop writting". The Start menu search shows programs and settings at once and asks the Pathweft index for files and folders only once typing has paused for half a second; every letter typed restarts the wait, so a word typed at speed sends one search. Acceptance: debug build; source inspection; existing scenario passes; owner check after install. |

Integrating Everything does not itself authorize disabling Windows Search,
changing Outlook indexing or modifying the existing engine configuration.

### Taskbar workflow and shared actions

| ID | Requirement and acceptance |
| --- | --- |
| WIDGET-01 | Retired by SAB-09 (S6f, 1.1.127): the quick search popup and the taskbar search are removed; Ctrl+Alt+Space opens the Start menu's search. Historical text: Integrate selected EverythingToolbar controls/taskbar code with the product's settings/update owner. The user's post-v1.1.1 design correction requires a compact global search field with the four existing match toggles and a clean name/location/size/date results list in Pathweft's theme. Search as text changes, cancel superseded work, preserve paging and hidden-file rules, and show no drive listing for an empty query. Remove the duplicate title/settings row, browser navigation, destination field, view/sort footer and action bars. Enter/double-click opens results; folder/archive results open in the main manager. Escape/deactivation dismisses, Down focuses results, and Ctrl+Enter hands the query/options into a main pane. Verify actual query/result/open/handoff, errors/cancellation/paging and current rendered minimum/normal layouts at100%/150%. |
| WIDGET-02 | Retired by SAB-09 (S6f, 1.1.127): the quick search popup and the taskbar search are removed; Ctrl+Alt+Space opens the Start menu's search. Historical text: Keep query, focus and selection independent per surface and reuse the existing Everything/result-open/preview owners. The user's compact-widget correction removes widget-specific copy/move/destination controls and their dedicated transfer workflow; transfers remain in the main manager and its existing shared queue. No standalone utility dispatch or second indexing/transfer owner. Preserve ordinary result opening and optional Space preview without adding visible feature bars. Original S2 transfer-widget evidence is historical, not acceptance of the new compact UI. |
| WIDGET-03 | Retired by SAB-09 (S6f, 1.1.127): the quick search popup and the taskbar search are removed; Ctrl+Alt+Space opens the Start menu's search. Historical text: Make taskbar integration explicit and optional. Verify the selected search-box mode on the supported Windows build across Explorer restart, focus, keyboard and monitor/DPI changes. Where the box cannot be hosted, provide an explicitly reported supported pinned-icon/hotkey mode. Do not replace the desktop shell. |

### Internal preview modules

| ID | Requirement and acceptance |
| --- | --- |
| PREVIEW-01 | Port the necessary QuickLook host/contract and selected viewer/add-on source into built-in modules for the supported modern .NET runtime. Do not depend on standalone QuickLook, its tray/global hook/updater/installer. Verify previews with standalone QuickLook absent. |
| PREVIEW-02 | Initial source-integration scope: text/code, Markdown, images, PDF and archive listing. Preserve media/audio and font previews as internal selectable modules, reusing current code where suitable. Record the exact shipped module/source/dependency/format inventory before S3 acceptance. Importing every plugin was not required for S3; S13 separately adds the fourteen specialist categories under PREVIEW-21..36. |
| PREVIEW-03 | Persist per-module enable/disable settings. Disabled modules are not selected or initialized; disabling the current module releases its preview resources. Resolve overlaps by deterministic priority or explicit preference. Show an eligible alternative or honest unsupported/disabled state. Verify toggles, active-disable and restart persistence. |
| PREVIEW-04 | Space, side-pane and widget previews share selection/lifecycle rules. Rapid navigation cannot show obsolete content. Close/change releases documents, playback and native resources. Previewing must not execute a selected executable or run document macros/scripts. Verify representative formats, malformed/large/unsupported inputs and file release by rename/delete after closing. |
| PREVIEW-05 | User-authorized S3 prototype addition (2026-10-29): add an opt-in F3D-backed GLB preview module and verify the user-specified Castlevania GLB inside Pathweft. Inspect/adapt F3D source and its supported library API. Keep module settings and resource lifetime under the internal preview host; verify a real model render, camera controls, disable/close cleanup and unchanged original asset. The private asset path/hash belongs in ignored trial input, not public source. This adds a bounded 3D prototype, not arbitrary 3D format parity or editing. |
| PREVIEW-06 | S8 archive preview tree described in current scope; verify the reported real ZIP and nested/empty/implicit folder fixtures, theme/layout, keyboard expansion, metadata-only browsing and lifecycle. |
| PREVIEW-07 | S8 full embedded F3D viewer described in current scope, superseding PREVIEW-05's prototype restrictions; verify actual bundled-reader formats and large-model interaction/rendering, opt-in and resource release across preview surfaces. |
| PREVIEW-08 | S8 themed icon actions in PDF/F3D, animation selector and transparent model composition; preserve interaction and lifecycle, with dark/light responsive evidence. |
| PREVIEW-09 | S8 executable details preview described in current scope; verify actual resource metadata, source preservation, no execution, missing resources and module settings. |
| PREVIEW-10 | S8 common tree presentation for native and virtual compressed folders, lazy asynchronous native branch reads, hidden visibility and resource lifecycle, as specified above. |
| PREVIEW-11 | S8 selection-driven preview collapse/restoration without altering the enabled preference, with correct saved width/caption layout and resource cleanup. |

Compiled-in modules with on-demand initialization are sufficient. Assembly
unloading, a dynamic plugin marketplace and a general extension framework are not
requirements. The explicitly requested F3D GLB prototype is included in S3;
All fourteen missing specialist categories, including Office, are scoped to S13.

### Remaining specialist preview modules (S13)

The comparison baseline is the [QuickLook viewer directory](https://github.com/QL-Win/QuickLook/tree/master/QuickLook.Plugin)
reviewed on2026-11-02:24 viewer categories plus PluginInstaller. Pathweft has ten
corresponding categories, with narrower format/features in several. S13 implements
the fourteen missing categories below; it does not claim exhaustive format parity,
silently expand the existing ten modules, import the separate add-on catalogue or
add QuickLook's plugin installer/marketplace. Existing gaps remain documented.

| ID | Required category | Required behavior and acceptance |
| --- | --- | --- |
| PREVIEW-21 | Shared integration and exact inventory | Pin the selected source/dependencies and record an explicit supported-format/feature matrix for all fourteen categories before implementation. Reuse the existing PreviewSession/IViewer, module settings, priority, side pane, Space and widget paths; initialize only enabled selected modules. Use source/native integration without requiring standalone QuickLook or launching associated applications. Preserve PREVIEW-03/04 and LIFE-01. A generic text view, file icon, external application or metadata-only substitute does not satisfy a specialist rendering requirement. Missing required capabilities are acceptance blockers, not permission to drop a category. |
| PREVIEW-22 | OfficeViewer | Embedded readable document, spreadsheet, presentation and applicable diagram/OpenDocument previews through a qualified renderer or native preview-handler boundary. Verify actual page/sheet/slide content and navigation, required handler/runtime availability and explicit unavailable/error states. Never execute macros, remove Zone.Identifier/protected-view state automatically, or change the document. State actual format and installed-handler dependencies; opening Office externally is not acceptance. |
| PREVIEW-23 | CsvViewer | Render delimited files as navigable tables with headers/columns, quoted delimiters, embedded newlines, encoding handling and explicit large-file limits. Verify CSV/TSV and the adopted delimiter set; raw source text is not table rendering. |
| PREVIEW-24 | DbViewer | Read-only database type/schema/table inspection and bounded row browsing for the adopted SQLite and LiteDB formats. Verify correct rows/types, locked/encrypted/malformed and large-database states; do not migrate schemas, execute document-supplied queries, modify source/sidecars or acquire avoidable write locks. |
| PREVIEW-25 | MailViewer | Render EML/MSG headers, body and attachment inventory without opening Outlook or executing active content. Preserve HTML isolation; remote images, scripts and automatic attachment opening remain inactive. Verify plain/HTML/multipart and malformed messages with source preservation. |
| PREVIEW-26 | CertViewer | Inspect certificate, certificate-store, signature and provisioning metadata for the adopted donor formats, including public identity, validity, issuer and applicable chain/signature details. Verify protected/malformed inputs and explicit password/unavailable states without persisting secrets. Do not install certificates, export private keys, modify trust stores or imply unperformed online validation. |
| PREVIEW-27 | AppViewer | Structured application-package inspection: identity, version, publisher, package contents and available icon/permissions for the adopted Android, Windows and other donor package families. Verify real representative packages for each declared family; archive listing alone is insufficient. Never install, execute, mount through an unsolicited system action or unpack entire packages merely to preview. |
| PREVIEW-28 | ThumbnailViewer | Render real embedded previews/thumbnails for adopted design formats such as Krita, Paint.NET, Sketch and the other source-qualified donor formats. Record per-format support and missing-thumbnail behavior; a Shell file icon or generic metadata view is not a design thumbnail. Verify malformed packages and bounded extraction with no editor launch or source changes. |
| PREVIEW-29 | MediaInfoViewer | A selectable structured technical report with container, codec, duration, video/audio/subtitle tracks and available color/HDR metadata. Verify displayed values against actual files independently of playback; preserve libmpv playback and Dolby Vision behavior. Playback controls alone do not satisfy this report. |
| PREVIEW-30 | BinaryViewer | Read-only hex/ASCII inspection with correct byte offsets, bounded large-file loading and navigation. Verify empty, malformed/unknown and large files; preserve source bytes and ensure binary inspection does not incorrectly win over a more specific viewer. |
| PREVIEW-31 | ELFViewer | Structured ELF and adopted Mach-O/UImage metadata: format, architecture, headers/sections and available dependencies. Verify real representative inputs for each declared family, truncation and invalid headers; do not load or execute inspected code. |
| PREVIEW-32 | DumpViewer | Structured crash/minidump inspection showing available process, exception, module and thread information with explicit unavailable fields. Verify supported dump variants and truncated/large inputs. Do not imply a stack trace or symbol resolution that was not performed, or initiate automatic symbol/network downloads. |
| PREVIEW-33 | PrefetchViewer | Parse supported Windows Prefetch records into executable, run-count/time and referenced-path information where present. Verify source-qualified compressed/version variants, invalid/truncated inputs and truthful unavailable fields; never execute the referenced application or alter system Prefetch data. |
| PREVIEW-34 | ChmViewer | Read-only embedded CHM topic/content navigation with bounded resource access. Block scripts, external navigation, downloads and active content; verify internal topic links, images, malformed archives and source preservation. Opening the system Help application is not acceptance. |
| PREVIEW-35 | CLSIDViewer | Inspect supported Shell namespace inputs of the form ::{GUID} and show resolved identity/registration metadata. This is a virtual-input viewer, not an invented file extension. Wire actual selection/input into the preview host and verify known, unknown and malformed identifiers without COM activation, registry writes or executing a registered command. |
| PREVIEW-36 | Integrated qualification and delivery | Demonstrate every category through actual complete selection -> rendering/inspection -> navigation -> close workflows, including eligible native/archive and side/Space/widget surfaces; document genuine input/surface exclusions. Verify per-module toggles and restart persistence, deterministic overlaps, active-disable, rapid selection, malformed/large/encrypted/locked/missing-runtime states, cancellation and post-close rename/delete with source hashes unchanged. Inspect themed accessible controls at narrow/normal sizes and100%/150% scaling. Revalidate affected existing previews and HTML/media/3D lifecycle boundaries. S13 closes only after all fourteen specialist outcomes pass, source/license/runtime inventory is complete, one normal release is independently retrieved/qualified and its actual installed update is verified. No per-module intermediate product releases. |
| PREVIEW-37 | Windowed and in-app PiP preview | Add themed accessible mode icons beside sidebar close. Show the actual renderer's app icon on the left of the filename instead of labels such as WordCraft. The icon must switch to LibreOffice when fallback takes over, including after primary failure; expose the engine/recovery reason in its tooltip. Keep sidebar, PiP and Windowed identification consistent. Windowed uses a resizable external floating window and restores the same preview to the side column upon window closure. PiP uses a compact corner overlay inside Pathweft, releases the sidebar column and offers return to sidebar. Retain renderer/navigation/playback/camera state during mode changes. The former pin-while-browsing behavior is explicitly superseded by PREVIEW-38. Keep explicit close-preview distinct from window-close restoration. Verify actual Office/media/3D/HTML/ordinary transfers, restoration, compact/narrow sizing, active-disable, cancellation and app-exit cleanup without duplicate renderers or lost source/archive leases. |
| PREVIEW-38 | Selection-following and explicitly pinned preview hosts | S17: default PiP/Windowed follows selection with updated content/title/icon, preserved host mode/bounds, correct previous renderer/lease teardown and stale-async protection. Explicit pin beside the three header buttons retains the displayed item across browsing/empty selection/host changes; unpin follows current selection immediately. Clear pin on explicit close and expose visible/accessibility state. Unpinned empty selection clears stale content. Preserve mode-switch state/restoration semantics; small glyphs with usable accessible targets. Verify actual replacement/pin/unpin, rapid changes, lease/player cleanup, themes and scaling. |
| PREVIEW-39 | Shortcut details | Previewing a .lnk or .url file shows what it points to instead of its bytes, read from the shortcut itself: target (or the Windows item's name when it has no file path), arguments, start folder, run state, shortcut key, run as administrator, icon and comment; an Internet shortcut shows its address. The target state reads File found, Folder found, Not found at this location, Network location (not checked while previewing) or Web address. Nothing is resolved, launched or repaired by previewing. Open (Open target folder for a folder, which opens it in Pathweft) acts as opening the shortcut; Show target in its folder selects the target in a pane. Neither is offered for a missing target, and a web address has no folder. Empty fields are left out. Owner request 2026-11-14: "Currently .lnk shows as an hexdump"; a Target column was not requested. |

At S13 activation, qualify dependencies and exact formats against the pinned
upstream implementation and available runtime rather than accepting marketing
claims. Reuse the current ten module backends; no second preview host, generic
plugin framework, duplicate playback engine or arbitrary timeout/retry machinery.
Keep optional renderer/handler dependencies explicit. A missing implementation
keeps S13 ACTIVE; an externally unavailable required dependency may justify
parking with the exact unsatisfied criterion, not declaring parity or completion.

### Native archive browsing and editing

| ID | Requirement and acceptance |
| --- | --- |
| ARCHIVE-01 | Integrate a pinned 7-Zip-backed library/SDK into the file manager. Record exact read/write format capabilities, selected source/native dependencies and terms. Verify real ZIP/7z and representative additional supported formats without requiring a standalone archive utility window. |
| ARCHIVE-02 | Browse archive paths/folders through normal panes, tabs, breadcrumbs, selection and sorting, as virtual folders. Open an archive directly and navigate its tree without extracting the whole archive first. Preserve ordinary ZIP browsing and existing file-manager behavior. Verify representative nested paths and honest unsupported/corrupt/encrypted/multipart states. |
| ARCHIVE-03 | Provide rename/copy/cut/paste for writable formats, including filesystem-to-archive, archive-to-filesystem and archive-to-archive workflows. Keep one application action/transfer owner and explicit conflict decisions. Read-only formats expose their actual capabilities; do not imply write support where the backend lacks it. Verify real operations and destination contents through the integrated UI. |
| ARCHIVE-04 | Stage and verify archive edits before publishing a replacement. Failed/canceled writes preserve the original archive; a cut removes its source only after the destination operation is verified. Detect concurrent source changes before replacement. Verify conflicts, interrupted writes, invalid/traversal entry paths and data preservation; never silently extract an entry outside its selected destination. |
| ARCHIVE-05 | Open selected archive entries and integrate eligible internal previews through controlled, entry-bound extraction where needed. Own temporary content until its actual consumer is finished; do not delete files merely because a launcher exited or a delay elapsed. Passwords remain ephemeral/private. Verify opening/previewing actual entries, resource release and reviewed cleanup without executing content during preview. |

### Embedded writable RAR extension (S4R)

User authorization: "Give it a try, you can ... choose how to better integrate
it" (2026-10-29). Use the selected Rust library internally without deciding a
whole-application Rust migration. Full compatibility with every historical RAR
variant is not established by the upstream feature list; unsupported preservation
must be detected and reported rather than silently converting or losing data.

| ID | Requirement and acceptance |
| --- | --- |
| RAR-01 | Pin rars source and dependency lock, record licenses/provenance, and build a native library loaded in process by Pathweft. No WinRAR/rars executable dispatch for application operations. Missing/incompatible native support leaves RAR reading available and editing honestly unavailable. Verify actual loaded DLL identity and reproducible build inputs. |
| RAR-02 | Integrate RAR creation and eligible existing-archive rename/delete/copy/cut/paste through existing panes, shared actions and Ferry queue. Include filesystem-to-RAR, RAR-to-filesystem and archive-to-archive transfers, nested/Unicode/empty directories, conflicts and delete-all. Existing ZIP/7z/TAR behavior must remain verified. New archives use an explicitly recorded modern RAR format. |
| RAR-03 | Preflight source preservation through the pinned library before offering/publishing edits. Qualify supported solid and encrypted single-file archives; preserve their supported names, content, timestamps/attributes, comments and encryption settings. Refuse unsupported metadata, links, ambiguous names, codecs and multipart rewrites with a concrete reason. Do not claim every RAR variant writable; maintain an explicit capability table backed by fixtures. Passwords remain session-only and absent from logs. |
| RAR-04 | Reuse staged verification and atomic replacement: independently decode the staged output with 7-Zip and compare all expected names/content before publication; exercise UnRAR interoperability independently on representative writer outputs. Source/input changes, native failure, cancellation and failed verification preserve originals and retain cut sources. Own native buffers, callbacks and scratch through actual completion; verify no orphan process or locked input/output. |
| RAR-05 | Verify the complete integration through hidden real WPF pane/action/queue workflows, including preview and encrypted password handling, plus focused data-preservation and interoperability contracts. Retain actionable evidence, clean expendable scratch, reconcile RAR-01..05 and commit/push/read back. Final package/source/license/install and downloadable delivery remain S8; no intermediate product release. |
| RAR-06 | Upstream review of 2026-11-23 (rars 0.13.0: reader end-of-member and end-of-archive handling, split-volume boundaries, RAR 2.9-4 writing and RAR 5 decoding fixes, plus a breaking Rust API change): adopt rars 0.13.0 (`f7098c7b9a1e844555daad1d376fd1f043adba2c`) only after qualifying archive read, write, recovery and the packaged DLL; the runtime becomes 0.13.0-pathweft.1, native ABI 2 unchanged, with Pathweft's behavior unchanged (the bridge keeps its operations, JSON and timestamps; RAR 1.5-4 timestamps are copied through rars' own time copy). Acceptance: the DLL is built from the locked sources through the Rust gate and its provenance manifest regenerated; the RAR contracts pass (creation, rename/add/delete, 7-Zip decode, failed publication, delete-all, solid and encrypted rar4/rar5/rar7 rewrites, unsupported refusals, native cancellation, transfers, DLL identity) and new contracts refuse truncated and header-damaged archives without changing their bytes; ARCHIVE-12's RAR writer settings are created and read back in the RAR contracts (Maximum, solid, 3% recovery record found by the native reader, password with encrypted names, 1 MB volumes within their size, decoded with the password; the S4 UI trial is not run because it uses the owner's clipboard); official UnRAR extracts the edited fixtures and that volume set; a missing or incompatible DLL leaves browsing available and editing honestly unavailable; the package ships the qualified DLL and corresponding Rust sources vendored from the new lock (the build refuses vendored sources that differ from the lock). If a criterion fails, the 0.12.3 pin stays. |

### REA-driven transfer improvements

After S4U closure, the user requested the next stage on 2026-10-29, authorizing
S5 investigation, evidence-backed adoption and integrated transfer implementation.
No later stage is activated and final product packaging/publication remains S8.

The user clarified S5 on 2026-10-29: reconstruct the observed TeraCopy workflow
inside Pathweft, without the additional staged overwrites or source locks held
across copying/verification. Copies write directly to their selected destination
using normal native sharing. Cancellation removes the current incomplete or
unverified copied output and retains the source; completed outputs remain, and
the previous contents of an overwritten destination are not restored. Extra
protections may be considered only if a later demonstrated need warrants them;
they are not required tracked deferrals. Source preservation, correct conflict
decisions, verification before copied-move source removal, truthful outcomes and
the metadata/filesystem criteria below still apply.

The user then requested continued comparison and implementation: **"keep
comparing our pipeline against TeraCopy, and implementing the findings, until
there are no more lessons to be learned."** This reopens S5 after its initial
verified closure. Maintain the complete comparison/findings inventory, implement
useful supported findings, and continue investigation when evidence exposes
another actionable difference. Do not treat one faster sample or completion of
the first two optimizations as exhaustion of the objective. Preserve the existing
behavioral contract and record unsupported inferences and rejected experiments.

| ID | Requirement and acceptance |
| --- | --- |
| TRANSFER-01 | Use the installed `reverse-engineer-anything` (REA) skill on an exactly identified TeraCopy artifact before selecting transfer changes. Record version, origin, signature/hash and relevant configuration. Trace scheduling, copy/verification, conflicts, pause/cancel, failure/recovery and progress with retained Evidence IDs. Separate static findings, runtime observations, inferences and unknowns. Neither marketing nor upstream changelogs satisfies this criterion. |
| TRANSFER-02 | Derive a bounded adoption table: TeraCopy behavior, evidence, current gap, implementation decision and acceptance check. Reconstruct useful behavior in Pathweft-owned code without a TeraCopy runtime dependency. Resolve design-critical unknowns before dependent implementation; decompiled pseudocode is not original buildable source. Full TeraCopy feature parity is not implied. |
| TRANSFER-03 | Integrate one queue with coherent conflict decisions, truthful progress/outcomes, pause/resume and cancellation. Failed/skipped/unverified/incomplete members must not be presented as wholly successful. Verify copy, same-volume move, cross-volume move, merge and overwrite through real callers. |
| TRANSFER-04 | Preserve source data on failed/cancelled operations and failed verification; remove moved sources only after required copy/verification succeeds. Use direct destination writes with normal source sharing. Cancellation cleans up the current incomplete/unverified copied output; completed outputs remain and overwritten old destination contents are not restored (unless "Keep the old file until the new one is complete" is on: TRANSFER-20, TRANSFERS.md). Define and verify links/reparse points, timestamps, attributes, alternate streams and filesystem limitations. Report unsupported preservation. Use disposable fixtures for denied access, destination-full/disappearing and changing-source cases. |
| TRANSFER-05 | Compare many-small-file and large-file workloads across the identified TeraCopy version, inherited baseline and changed implementation under equivalent conditions. Record files/bytes, storage/filesystems, caching/verification, wall time, CPU and memory. Choose concurrency/buffering/scheduling from evidence; no invented speedup promise or unmeasured aggregation mechanism. Adopted performance changes need measured benefit without correctness regression. |
| TRANSFER-06 | State and verify the recovery guarantee precisely. Live pause/resume, device interruption and process-restart recovery differ. Select the required behavior from REA findings in the adoption table; never call an in-memory queue durably resumable. Since S248 the queue is written down and offered after a restart: TRANSFER-21 to 24 in TRANSFERS.md. Keep user data outside fixtures untouched. |
| TRANSFER-07 | Continue comparing the complete transfer pipeline with the qualified TeraCopy reference and implement evidence-backed lessons. Maintain findings for enumeration/metadata/streams, copy/hash/verification, scheduling/buffers, conflicts/progress/control and failure/recovery. Cover representative small, large and mixed workloads and applicable volume paths. Separate I/O profiles from timing; compare relevant before/after and donor samples under matched conditions, repeat measurements to assess variability, and reverify affected integrated behavior. Every discovered candidate must be implemented and verified, experimentally rejected with evidence, or remain explicitly unresolved; do not declare exhaustion while actionable findings or uninvestigated pipeline differences remain. No new donor runtime dependency, optional protective workflow or later-stage implementation is implied. |

TeraCopy evidence drives transfer design. Read inherited source only for actual
integration points/gaps and preservation of valid behavior; repeated upstream
review is not a substitute for REA.

Implementation decision under the user's existing instruction to match TeraCopy
without optional protective workflows: qualified NTFS fixtures show that the
donor copies compressed and sparse contents into ordinary destination files.
Compression policy and sparse allocation are filesystem limitations to report
under TRANSFER-04, not reasons to reject an otherwise correct copy. Keep source
data, verification, cancellation and basic attributes/timestamps unchanged;
report compression-state differences and lack of a sparse-allocation guarantee.
Encrypted files still require encryption preservation or explicit failure;
encrypted directory policy remains unsupported. This decision replaces the
derived adoption document's earlier blanket storage-attribute failure rule.

Before REA use, read the installed skill, gate/reconstruction references and
`E:/Tools/REA/STORAGE.md`. Use the installed Coordinator workflow and version-pinned
launcher, retaining original sessions through completion. Preserve existing
legacy bindings and unrelated projects. For new storage, retain findings and
validation evidence on D:, use E: for disposable generation except native/build
I/O on D:, and G: for long-term archives. Existing E: bindings are migration
constraints, not permission to reconfigure the runtime. Authenticate exported
Evidence, close owned analysis and verify worker exit before cleaning scratch.

### Pathweft Start menu beside StartAllBack (S6, revised 2026-11-27)

Owner decision 2026-11-27, after the S6 sandbox probe (docs/verification/2026-11-26-s6-startmenu-probe.md): "You have my approval to change S6 according to your recomendation, but then you should add other sub stages to replicate all the settings that can affect the start menu including other visual styles."
The recommendation approved: Pathweft owns the Start menu itself, a native Win7-style menu that replaces only StartAllBack's menu; StartAllBack keeps the taskbar, orb, tray and styling, and its own menu returns whenever Pathweft is not running or the feature is off. This replaces the earlier direction of Everything-backed results inside StartAllBack's own result UI (approach A: its results view refused insertion with E_NOINTERFACE and its private offsets move with every update), and Everything itself, which SEARCH-09 replaced with the Pathweft index. S6 is split into the sub-stages S6a-S6e (plan).

| ID | Requirement and acceptance |
| --- | --- |
| SAB-01 | Evidence before each sub-stage, revised for the owned menu. The 2026-11-26 probe established the opening technique on StartAllBack 3.9.28 (hash-recorded): an unelevated Pathweft process takes a lone Win, Ctrl+Esc and an orb press with low-level keyboard and mouse hooks and the unassigned-key foreground tap, with no Explorer injection, hook or patch, and StartAllBack's menu returns when the process exits. Before S6c/S6d, inventory every StartAllBack setting that affects its Start menu from the installed configuration (Start Menu tab, Welcome presets) and its per-user settings (HKCU\Software\StartIsBack), recording each value's meaning from observed behaviour in an isolated guest; licensing and activation state is never read into a guest or copied. |
| SAB-02 | The owned menu. With the feature on, a lone Win press, Ctrl+Esc and a press on StartAllBack's orb open Pathweft's Start menu at the orb, in the foreground, instead of StartAllBack's; Win key combinations (Win+R, Win+E and the rest) keep working; Escape, the Win key again, a click outside or opening an item closes it. The menu is native WPF in Pathweft's process (no web UI) and has StartAllBack's Win7 layout: pinned programs, recent programs, All Programs (cascading flyout or in-place list, Windows apps folder, sorting, new-app highlight, as configured), the search box, the right column (user picture and name, the configured known folders, This PC, Control Panel, PC settings, Run, Terminal, and the others SAB-07 lists), jump lists on programs that have them, and power and sign-out buttons. Acceptance: in the guest and then in the owner's coordinated trial, each opening path opens Pathweft's menu with physical input, each item opens what Windows' menu would, and Win combinations are unaffected. |
| SAB-03 | Search. Typing in the menu searches programs, Settings and control panel items, and files and folders through the Pathweft index service with its read-only queries (SEARCH-09; no other index), as grouped compact results (Programs, Settings, Documents, Folders, and the other groups StartAllBack shows) with keyboard and mouse selection; See more results opens Pathweft's search with the query. Rapid typing cancels earlier queries; Unicode, spaces, empty results, deleted or offline paths and an unavailable index service are handled and never shown as complete when they are not. |
| SAB-04 | Opt-in and recovery. The menu is a Pathweft setting (Settings card), off by default, with its state visible. It runs only in Pathweft's user process: no Explorer injection, no StartAllBack patch, no changed StartAllBack binaries, licensing or settings. When Pathweft exits, crashes or the setting is turned off, the hooks are gone and StartAllBack's menu opens as before; StartAllBack's "Use enhanced classic start menu" option stays the documented fallback. Explorer restarts and StartAllBack updates keep working because nothing depends on StartAllBack's private code; an orb that cannot be found leaves Win and Ctrl+Esc working and reports it. |
| SAB-05 | Validation and delivery. Each sub-stage is checked first in an isolated Windows Sandbox guest with the same StartAllBack build and the owner's Start-menu settings (no licensing copied), then in a coordinated trial on the owner's machine with physical keyboard and mouse, multiple monitors and DPI as he has them, an Explorer restart, Pathweft exit and the setting off. S6e owns the final release; the completed S8 core release does not satisfy this gate. |
| SAB-06 | Folder routing. Folders and known folders opened from the menu (Documents, Pictures, Music, Videos, Downloads, This PC, recent items, search results, jump-list folders) open in Pathweft with the requested folder and the selected file where applicable; programs, Settings and commands launch as they would from Windows' menu; virtual Shell locations Pathweft cannot render are inventoried and open in their own host. Covered routes open no Explorer window, cold or warm. |
| SAB-07 | Settings parity: everything that affects StartAllBack's Start menu is replicated, read from StartAllBack's own settings (HKCU\Software\StartIsBack, read only) and followed live when they change, so the owned menu looks and behaves as StartAllBack's would with the same settings. Layout and contents (S6c): Start_MinMFU (recent programs count), Start_LargeMFUIcons, Start_LargeAllAppsIcons, Start_LargeSearchIcons, Start_LargeFlyoutIcons, AllProgramsFlyout, Start_AutoCascade, StartMetroAppsFolder, Start_SortOverride, Start_NotifyNewApps, Start_ShowRecentDocs, Start_RightPaneIcons, Start_ShowUser, HideUserFrame, BottomDetails, StartMenuFavorites, the right-column items (Start_ShowMyDocs, Start_ShowMyPics, Start_ShowMyMusic, Start_ShowVideos, Start_ShowDownloads, Start_ShowSkyDrive, Start_ShowNetPlaces, Start_ShowNetConn, Start_ShowMyComputer, Start_ShowControlPanel, Start_ShowPCSettings, Start_AdminToolsRoot, Start_ShowPrinters, Start_ShowSetProgramAccessAndDefaults, Start_ShowTerminal, Start_ShowCommandPrompt, Start_ShowRun, each with its shown, menu or link mode), DriveGrouping, Start_AskCortana, WinkeyFunction, CustomFolders, and the Explorer\Advanced and policy values below. S6c inventory (2026-11-27; StartAllBack 3.9.28 configuration's Start Menu tab, the owner's screenshots of it and his HKCU values, read only): Icon size S, L, M (the combo's order) is Start_LargeMFUIcons 0, 1, 2 (owner M = 2; 16, 32 and 24 pixels, the 24 inferred); Icon count is Start_MinMFU (owner 5); the three "Use large icons" boxes (All Programs, Search, flyouts) are Start_LargeAllAppsIcons, Start_LargeSearchIcons and Start_LargeFlyoutIcons; "Override sort order" with Items first, Folders first and No preference is Start_SortOverride (owner Folders first = 1; the other values' order is inferred and verified in the guest); "Display user account picture" off is HideUserFrame 1; "Display glyph icons" is Start_RightPaneIcons 2; "Use search flyout for more results" is Start_AskCortana; Custom folders... is the CustomFolders subkey. Windows' own Start-menu settings that StartAllBack follows, in HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced: "Power button default action" is Start_PowerButtonAction (Windows 7's encoding: 1 sign out, 2 shut down, 4 restart, 0x10 sleep, 0x40 hibernate, 0x100 switch user, 0x200 lock; the owner's 0x40 shows Hibernate on his StartAllBack, and in a guest without hibernation StartAllBack shows Sign out), overridden by the policy "Change Start Menu power button" (PowerButtonAction under Policies\Explorer, machine then user), the Windows tweak the owner pointed to on 2026-11-27 ("There is a windows tweak that allows changing the default operation in the start menu shut down button"); Start_SearchPrograms (search programs and settings) and Start_SearchFiles (0 no files, 1 without the public folders, 2 with them); Start_TrackProgs and Start_TrackDocs (0: no recent programs, no recent items and jump-list recent items); Start_JumpListItems (else JumpListItems_Maximum) for recent items. Visual styles (S6d): every Start-menu visual style StartAllBack offers (its Remastered 7, Kinda 10 and Proper 11 presets and the installed menu styles, Windows 7 and Plain8), FrameStyle, AlterStyle, RestyleControls, the orb image (OrbBitmap, including the bundled orbs), StartMenuAlpha and StartMenuBlur translucency, CustomColors, the Recolor table and the Hilight, MenuHilight and HotTrackingColor colours, light and dark, at each DPI. S6d inventory (2026-11-28; StartAllBack in the guest at 3440x1440 and 100 %, each value set and the menu captured, the owner's values read one at a time, licensing never read): the presets are combinations of these values (Remastered 7 the Windows 7 style, Kinda 10 Plain8, Proper 11 Default), so matching the values matches them. Default (AlterStyle empty, the owner's) is drawn by StartAllBack in code: one 441 by 528 panel with Windows' rounded corners and edge, 8 pixels in from the screen's edge, over the desktop's glass; the tint is #F3F3F3 light and #252525 dark, blended straight at StartMenuAlpha over the blurred desktop (measured 0.50-0.52 at 128), StartMenuBlur 1 acrylic (with its noise), 0 a smooth blur; a bottom band a shade darker (#EDEDED, #1F1F1F at full opacity; measured over black, grey and white wallpapers in S115, issue #24: in dark the band is the bare glass and the panel above it is lifted by white at about 0x07, 6 levels over black and 3 over white, while in light the band is the panel darkened by black at 0x06), separators of grey #6E6E6E at about a fifth (full width above the band, the left column's above All Programs); the search box (corners rounded, the lens at its left) white with an #AAAAAA edge, #191919 with #515151 only when apps are dark too; Sign out with a key glyph (the power symbol for the other actions) and the options arrow beside it; the highlighted row a rounded box of white over the glass, its edge fainter than its inside (light 24 % and 39 %, dark #373737 and #3F3F3F over #252525), 32 pixels tall every 35 in the right column and 24 in the search results, the first result highlighted while the box has the keyboard and the hot one's name underlined; the user picture a 64-pixel circle with a light ring rising 28 pixels above the panel, replaced by the hot right-column item's large icon. Searching, the results take the whole panel (the right column hides) under "Programs" and "Settings" headings in larger type, All Programs' row becomes "See more results" and the search glyph becomes a clear button. The panel follows SystemUsesLightTheme (dark when the shell is), not AppsUseLightTheme. A theme style (AlterStyle naming a .msstyles in StartAllBack's Styles folder) draws the same glass and puts its StartPanelPriv parts over it, the Composited class in light mode and the Dark class in dark mode when the theme has one (Plain8 has, Windows 7 has not): part 6 the programs list, 9 the right column, 8 the separator, 2 the All Programs band and 16 its button with arrow glyph 5, 18 and 14 the bottom band (54 pixels, 8 under the taskbar), SearchBox 1 and 3 the search box and glyph, 37 Sign out, 23 the arrow beside it, 36 the hot right-column item, 25 the submenu arrows (Windows 7 has none and StartAllBack draws a small solid triangle), with their text colours (Windows 7: programs #282828, right column and Sign out white, All Programs black); the user picture is a glass frame of about 56 pixels rising 25 above the panel, the hot item's icon alone in its place (the frame hidden, as Default's circle is); the theme's own search glyph (SearchBox part 2) at the box's right. Searching, a theme style swaps its panel parts: part 20 behind the results across the whole panel, 22 the All Programs band, 19 and 15 the bottom band, and 29 the hot result. Pathweft marks new programs in All Programs, and All Programs and its folders with how many they hold (SAB-08, S115), in Windows' accent colour, with no row fill. FrameStyle 0, 1 and 2 and RestyleControls 0 and 1 draw Default's menu identically, and red, green and magenta Hilight, MenuHilight and HotTrackingColor leave it unchanged, so neither applies to the menu. Recolor (HKCU\Software\StartIsBack\Recolor, 28 bitmaps of small rounded control images in grey and the accent colour) is StartAllBack's cache of accent-recoloured control images for RestyleControls, inferred from its contents, not a menu setting. The orb (OrbBitmap) is drawn on StartAllBack's taskbar, not in the menu, so the owned menu has nothing to match. CustomColors is empty on the owner's setup (and Default dark is his style), so his menu needs no custom colours. The theme file's pixels are never shipped: Pathweft reads the installed file at run time. Only 100 % is verified in the guest; DPI at the owner's scaling is checked in the S6e owner trial. A value SAB-01 does not find in the installed build is recorded as absent, not guessed. Acceptance: for each setting and each style, the guest shows StartAllBack's menu and Pathweft's side by side with the same values and they match in layout, items, sizes and colours; changing a value in StartAllBack's configuration changes Pathweft's menu without a restart. |
| SAB-08 | Correct behaviour over a flawed replica. Owner decisions 2026-11-27, after the S6c side-by-side check (issue #15): on StartAllBack's recent programs, "I haven't opened VS 2022 in ages, so maybe it only ranks them when launched from inside" and "That feature from StartAllBack is worse"; and generally, "I don't need flawed implementations in post of being a real replica". Where StartAllBack's menu behaves wrongly, Pathweft's menu keeps the correct behaviour instead of copying it, and SAB-07's side-by-side match does not apply there: recent programs are ranked by actual use (Windows' UserAssist launches, weighted by how recent the last one was); All Programs and its folders show the new programs they hold (revised in S115, below). Revised in S114 (issue #23, found by the product thread in the S112 guest comparison: in a fresh guest Pathweft marked every program new and StartAllBack none): a program is new by StartAllBack's rule, read by the product thread from StartAllBackX64.dll with REA's decompiler: Start_NotifyNewApps and Start_TrackProgs on; its item (the shortcut, or for a packaged app its folder under %LOCALAPPDATA%\Packages) made more than two hours after HKCU\...\Explorer\StartPage StartMenu_Start_Time (the current time on a roaming profile or when absent; StartAllBack writes it when it is installed or upgraded, and Pathweft writes it once where it is absent), made and last changed in the last 7 days, and never launched (UserAssist). StartAllBack also asks Windows' Start menu app cache about each item; that call is not identified and not reproduced. Found by the product thread in the S114 guest check (a never-opened shortcut made past the stamp + 2 h): StartAllBack lists a new program in the left column's programs list (its list builder adds new items with no launches and their creation time, after the opened programs, newest first, within Start_MinMFU) and draws it with the style's row part in its fourth image (Windows 7's orange) or, under Default, a faint warm fill (250,250,246 on the light panel's 249), in regular type; it marks neither All Programs nor its folders nor the program's row there. Pathweft's menu lists and draws new programs in the left column the same way and marks All Programs and its folders (below). Revised in S115 (owner 2026-12-04 on 1.1.146: "Not sure why all programs is always highlighted when I didn't even mouse over, and the accent color there is a bit suboptimal", then "shouldn't you use instead a colored dot in the bottom-right of the text?" and "or even a counter if you prefer it over a dot"; his screenshot shows All Programs filled grey with no new program, which the product thread traced to the row's fill being cleared to WPF's default button grey): no row in All Programs, its folders, their cascading menus or search results is filled for a new program. A new program has a dot in Windows' accent colour (6 pixels) at the bottom right of its name; a folder holding new programs, and the All Programs row while it holds any, has a rounded counter in the accent colour after its name with how many it holds, its digits black or white for contrast; nothing when none. The left column keeps StartAllBack's drawing (above). Found by the S6c side-by-side check: Pathweft showed a jump-list arrow for a program whose jump-list file exists but holds nothing (StartAllBack correctly showed none), and none for two programs whose shortcuts give their AppUserModelID as a BSTR (Inno Setup's, as Pathweft's own installer writes it, and Directory Opus's): Pathweft read only the LPWSTR form, so it looked for their jump lists under the wrong ID; both forms are read; the arrow is shown only when the program's jump list has an item to show (pinned, recent within Windows' settings, a custom category or a task). Acceptance: the debug render on the owner's laptop lists arrows only for programs whose jump list has items. |
| SAB-09 | Quick search folded into the Start menu. Owner 2026-11-28: "Consider adapting the layout/design from the quick search popup to match the new start menu. Although that feature may not even be needed anymore if it is part of the start menu itself"; asked whether to fold the popup into the Start menu, keep it restyled, or decide after the trial, he chose "Fold into Start menu (Recommended)". The quick search popup (SearchWidgetWindow, WIDGET-01..03) is removed; its hotkey (Ctrl+Alt+Space) opens Pathweft's Start menu with the search box focused; the menu's search gains what the popup had that it lacks: the four match toggles, size and date on file and folder results, more results by paging, and Space to preview the selected result; See more results still opens Pathweft's search tab. Settings, Help and What's new follow, and the popup's setting and code go. Acceptance: in the guest and in the owner's S6e trial, Ctrl+Alt+Space opens the menu's search and each of these works; no popup remains. |
| SAB-10 | Found by the owner 2026-11-29 on 1.1.116: "the start menu has size issues with scrollbars apearing were the original don't have", in the left program list. The menu was sized from the rows of its previous opening and read its pinned and recent programs only after showing, so a changed list (recent programs ranked by actual use since 1.1.115, a new pin, another style) left it too short and the list scrolled where StartAllBack's menu grows to fit. Once the rows are read, the open menu is sized and placed again when they need another size, so the pinned and recent programs never scroll. Acceptance: in a disposable Windows Sandbox guest, after the pinned or recent programs change, the next opening's left list has no scrollbar (UI Automation reports it not vertically scrollable); existing scenario passes. | S84 |
| SAB-11 | Found by the owner 2026-11-29 on 1.1.117: "the menu is glitching a bit, instead of waiting for me to click on the arrow to access the quick actions, they get actioned automatically. On the first load, the icons loaded, unloaded and loaded again", and "the accent color/style is also not followed" (his screenshots side by side with StartAllBack's). A program's jump list opens when its arrow is clicked (and closes on a second click), not on hovering the program or its arrow; Right still opens it from the keyboard. Icons already read are shown at once when the rows are made again at an opening. With Windows' "Show accent color on Start and taskbar" on in dark mode (Personalize ColorPrevalence), the glass is tinted with Windows' Start shade of the accent (Explorer\Accent StartColorMenu) instead of the neutral dark tint, followed live; Sleep and Hibernate show a moon on the power button as StartAllBack's does. Acceptance: debug build; with ColorPrevalence and the owner's accent set in a disposable Windows Sandbox guest the menu's tint is that shade; hovering a program with a jump list opens nothing, clicking its arrow opens it; existing scenario passes. | S85 |
| SAB-12 | Found by the owner 2026-11-29 on 1.1.118: "The loading still needs tuning, it loads without cached icons and similar, that should happen in background as soon as the start menu becomes available. Aside from that, look at all these differences between reference and ours", and "Have you also identified the change in widht of the menu?" (his screenshots of StartAllBack's menu and Pathweft's side by side). As soon as the Start menu is available (the helper starts with it on) and again after each opening reads the lists, the menu reads in the background what its first opening would: All Programs, the pinned and recent programs' jump lists and every icon the menu, its jump lists and All Programs show, so an opening shows them at once. All Programs cascades as StartAllBack's does: Windows' classic menus in the Start menu's own glass and colours, its rows 22 pixels apart, filling one column after another as tall as the screen and never scrolling; a folder opens its own menu beside it after the menu show delay; a right-column item shown as a menu cascades the same way. The packaged apps' folder is named "Apps", as StartAllBack names it. While a jump list is open the menu is 49 pixels wider, the right column taking the width (StartAllBack's jump-list width), and the user picture centred over it; the jump list's rows are 22 pixels apart and its headings not bold. Without Start_JumpListItems a jump list shows 13 items, StartAllBack's default (its code passes 13; Windows' taskbar setting JumpListItems_Maximum is not read). While the pointer is on a program in the left column, or its jump list is open, the user picture shows that program's icon, as StartAllBack does. Acceptance: debug build; in a disposable Windows Sandbox guest with StartAllBack: the first opening after the helper starts shows the programs' icons at once; All Programs opens as columns without a scrollbar and a folder opens beside it; existing scenario passes. | S86 |
| SAB-13 | Owner 2026-11-30 on 1.1.120: "More differences, `All programs` have a list population delay when loading. Also, it doesn't know when to autodismiss it, clicking outside still leaves it focused." All Programs opens at once from the list already read: when the list is old (read more than 5 minutes ago) or a Start menu folder changed, it is read again in the background and replaces the one shown once complete, with its icons read before it is shown; only a setting that changes what All Programs lists (its display as a menu or in place, the Apps folder, sort order, new-program highlight) makes the next opening wait for the new list. A press anywhere outside the Start menu, its cascading menus, picture, context menus and tooltips closes them all, as a press outside Windows' menu does, whether or not the menu still has the foreground; a press inside the Start menu but outside the row All Programs (or a folder) opened from closes the open cascading menus and leaves the Start menu open. Acceptance: debug build; in a disposable Windows Sandbox guest with StartAllBack: a press in the Start menu away from All Programs closes its menu and keeps the Start menu, a press on the desktop closes both; after a new shortcut in the Start menu folder, All Programs opens at once and the shortcut is listed at the following opening; existing scenario passes. | S88 |
| SAB-14 | Owner 2026-11-30 on 1.1.121, with a screenshot of a jump list in the Start menu: "Another "issue" with [screenshot] the panels in StartAllBack transition between narrow and wide views, Pathweft just changes the value without any transtion animation." As StartAllBack's (static analysis, .local/research/startallback/s90-rea-jump-widen.md): a change of view in the Start menu (a jump list opening or closing, search starting or ending, the in-place All Programs list opening or closing) fades the old view out over the new one for 202 ms, linearly, frame by frame at the display's refresh; when a jump list opens or closes the menu widens or narrows over the same 202 ms, linearly, from the edge anchored at the taskbar, and the user picture moves with the right column. Only with Windows' taskbar animations and client-area animation on and high contrast off; otherwise the view changes at once. A change while a transition runs continues from where it stands. Acceptance: debug build; source inspection of the step against StartAllBack's (a = (t·250/202 + 5)/255; width = narrow + (wide − narrow)·a; old view·(1 − a) over the new); existing scenario passes; owner check after install. | S90 |
| SAB-15 | Found by the S90 analysis of StartAllBack (.local/research/startallback/s90-rea-jump-widen.md), as part of the owner's SAB-14 report: StartAllBack fades its whole menu in over 135 ms when it opens and out over 105 ms when it closes, linearly, under the same conditions as SAB-14 (taskbar animations and client-area animation on, high contrast off); the user picture fades with it. The Start menu does the same. Acceptance: debug build; source inspection of the timings and conditions against StartAllBack's; existing scenario passes; owner check after install. | S91 |
| SAB-16 | Owner 2026-12-01 on 1.1.128, after turning the Start menu on and off: "I enabled/disabled it and the next time the rendering was broken for a few seconds [screenshot] this capture shows how it looked before loading the icons, but for a second everything loaded empty", and, with a screenshot of File Explorer's jump list open while Helium is hot: "When I click in the explorer jump list, everything gets glitched". The screenshots show the programs without icons for seconds; and, while the jump list was open, the menu taller than its programs, All Programs drawn as a tall block (the fade's picture of the taller view over the shorter one), drive and folder entries without icons and the picture showing another program than the list. The first opening after the helper starts waits for the pinned and recent programs, the right column and their icons, rather than showing the menu empty or without icons; every opening reads the rows' icons before the rows are made, ahead of All Programs. As Windows 7's, a jump list takes the right column's height and never makes the menu taller: what does not fit is left out from the end, Frequent and Recent before the pinned items and Tasks. The list shown is always the program's whose arrow was clicked: another program's is not left showing while it is read. An entry the Shell makes no icon for (a folder on a share that is off, a drive without a disc, a file gone) shows the stock icon Explorer's jump list shows (the drive type's, a folder's, or its file type's). Acceptance: debug build; source inspection; existing scenario passes; owner check after install. | S95 |
| SAB-18 | Owner 2026-12-02 on 1.1.129, with screenshots of the menu before and after opening Firefox's jump list (608 and 573 pixels tall, the left column moved up): "you need to try to avoid all these resizing". He added: "The height is static and, as far as I know, the max defined by the number of shortcuts/buttons on the right column, and the minimum by the number of total shortcuts on the left column". The menu's height is static: the home view's, as tall as the taller of the left column (all its pinned and recent programs) and the right column (all its buttons), never less than Windows 7's; a jump list, search results or the in-place All Programs take that height and never make the menu shorter or taller. Asked whether the jump list's 49-pixel widening should go too, the owner chose to keep StartAllBack's widening (SAB-12, SAB-14). Acceptance: debug build; source inspection; existing scenario passes; owner check after install. | S96 |
| SAB-19 | Owner, 2026-12-02, on 1.1.133: "For whatever reason the all programs button increases in size by close to 20% after loading". The All Programs row keeps its height (StartAllBack's 28 pixels with its 25-pixel button) after the menu's programs load. Cause (reproduced by the product thread with the installed build and the owner's settings on a private desktop): measuring the menu's natural height with an unbounded height after the programs were read left that measurement in place, and the next arrangement gave the spare height to the All Programs row (28 to 43.5 pixels, its button 25 to 40.5). The menu now measures its natural height and then invalidates that measurement, so its rows are arranged for the menu's real height. The highlight of All Programs while it holds a new program (SAB-08) stays. | Source: StartMenuWindow.NaturalHeight, Fit and Refit. Verified by build and the packaged checks. |
| SAB-20 | Owner, 2026-12-02, on 1.1.133, with screenshots of StartAllBack's and Pathweft's power menus: "Missing icons and the update pending notification". The arrow beside the power button opens the menu StartAllBack's opens: to the right of the arrow with its bottom level with the button's; Switch user and Sign out, a separator, Lock and Restart, a separator, Sleep, Hibernate and Shut down, each with its icon (none beside Hibernate, as in StartAllBack's). While Windows Update waits for a restart (HKLM ...\WindowsUpdate\Auto Update\RebootRequired present), the menu adds "Update and shut down" before Shut down and "Update and restart" after it, each with a shield and Windows' own downtime estimate ("(estimate: 4 min)", from WindowsUpdate\UX\RebootDowntime), and the power button's symbol carries an orange dot. Those two items shut down or restart installing the updates (SHUTDOWN_INSTALL_UPDATES). Both registry values are only read. | Source: StartMenuPower.Menu, UpdatePending, Estimate; StartMenuWindow.PowerMenu, power button badge. Verified by build and the packaged checks. |
| SAB-21 | Owner, 2026-12-02, on 1.1.134, with a screenshot of four "LGHUB" folders in the Start menu's results: "Any way we can highlight the fullpath in the start search?", then "Not just tooltips, that requires me hovering the mouse one entry at a time." Every folder and file result shows the folder it is in on a second line under its name, all at once; a path too long for the row keeps its drive or share and its last folders with "…" between them; the tooltip has it whole. |
| SAB-22 | Owner, 2026-12-02, on 1.1.136, with screenshots of StartAllBack's and Pathweft's menus: "For whatever reason the start menu is not that centered." With the taskbar's icons centred (the Start button well in from the taskbar's start), StartAllBack centres its menu on the monitor (measured on the owner's PC: a 438-pixel menu centred on a 3440-pixel monitor); Pathweft's menu is centred there too, the jump list's widening growing it to the right. With the taskbar's icons at its start the menu stays at the Start button. |
| SAB-23 | Owner, 2026-12-02, on 1.1.136: "Each time I click on All programs, I have to wait 2-3 seconds, why is the rendering not cached and refreshed only if/when the entries change?" The All Programs menu is made once, ahead in the background warm-up, hidden rather than closed and shown again as it is; it is made again only when its entries (name, target, icon, highlight, folder or not), their icon size or the menu's style change, not when the list is merely read again. |
| SAB-24 | Owner, 2026-12-02, on 1.1.136, with a screenshot of the power menu: "Hibernate shouldn't appear when expanded, because it doesn't appear in startallback and in our case is even missing the icon." As Windows 7's and StartAllBack's, the menu beside the power button leaves out the button's own action; Hibernate, when listed, has the moon the button shows for it. |
| SAB-25 | Owner, 2026-12-02: "do we have any settings page to customize like it can be done in StartAllBack?" Pathweft's Start menu is customized in StartAllBack's own settings, which it follows live (SAB-07); Settings → Windows integration has "Customize the Start menu…" opening StartAllBack's settings, with a hint saying so. |
| SAB-26 | Owner, 2026-12-03, on 1.1.137: "But that is the startallback dialogue box, how is that wired into our start menu? Do we support the exact same features?", "The thing is that if we are going to support StartAllBack settings, we may as well need to support the other styles. I think that it is cleaner to initialize our settings based on StartAllBack and then use our custom wired overrides", "Which, ultimatelly, will allow replacing and expanding the module". Pathweft owns its Start menu settings. Settings has a Start menu page with every setting SAB-07 lists for the menu, grouped as StartAllBack's Start Menu tab: the recent programs' icon size and count, the three large-icon boxes, All Programs as a flyout, opening submenus on hover, the Apps folder, sort order, highlighting new programs, glyph icons, the user picture, each right-column item as hidden, a link or a menu, custom folders, the power button's action, searching programs and files, keeping recent programs and items, recent items in jump lists, the visual style, translucency and blur. The four values of issue #20 are added once their effect on StartAllBack's menu is established. Pathweft keeps these values in its own settings. The first time they are needed, each one is initialized from StartAllBack's value (HKCU\Software\StartIsBack, read only) or from Windows' own Start value (Explorer\Advanced) where one is set, else from StartAllBack's default. From then on Pathweft's values govern the menu, and changes made in StartAllBack's settings do not affect it. "Copy from StartAllBack" initializes them again. Windows' dark mode, the accent colour and the Start-menu power button policy stay live, and the policy still wins. Settings → Windows integration → "Customize the Start menu…" opens this page. Acceptance: on the owner's PC the page first shows his StartAllBack values; each change updates the menu without a restart; a change in StartAllBack's settings leaves Pathweft's menu as it is; Copy from StartAllBack takes them again. Revises SAB-07 (values read live from StartAllBack) and SAB-25 (the button opened StartAllBack's settings). |
| SAB-27 | Owner, 2026-12-03: "Own styles in code, but the first versions should be a 1 to 1 copy/inspired on the SAB files.". Pathweft draws its own Start menu styles in code. Besides Default, it reproduces the Windows 7 and Plain8 looks of StartAllBack's style files one to one: layout, glass, bands, colours in light and dark, highlight, arrows and user picture frame, from the installed files' parts as SAB-07 records them. The menu keeps its look without StartAllBack installed. StartAllBack's presets (Remastered 7, Kinda 10, Proper 11) are also choices on the Start menu page. The reproduction is drawn by Pathweft: StartAllBack's theme files and their bitmaps are not copied into Pathweft's public repository or packages, because the artwork belongs to StartAllBack and Microsoft, unless the owner decides otherwise. Acceptance: side by side with StartAllBack's menu in the guest, at each style, light and dark, the two match in layout and colours, and Pathweft's styles work with StartAllBack's files absent. Implementation (S108, 1.1.143): scripts/Measure-StartMenuStyles.py measures each image part of StartAllBack's installed Windows 7 and Plain8 style files into per-column gradient stops (each redrawn within 3 levels of the file's pixels), generated into StartMenu/StartMenuStyleData.cs; StartMenuStyles draws them, under the style files' names so StartAllBack's AlterStyle values carry over, and other style files StartAllBack has are still drawn from the file. The presets, as the product thread read them from the guest's registry after each Welcome click: Remastered 7 sets AlterStyle "Windows 7.msstyles", Kinda 10 sets AlterStyle "Plain8.msstyles" and Start_AskCortana 1, Proper 11 sets AlterStyle "" (Remastered 7 and Proper 11 leave Start_AskCortana as it was); their FrameStyle, TaskbarStyle, SysTrayStyle, OrbBitmap and BottomDetails are taskbar and Explorer values, not Start menu settings, and are left out. Issue #20 in the guest: WinkeyFunction 1 makes Win, Ctrl+Esc and the orb's left button open Windows' own Start (0, StartAllBack's menu), and Pathweft does the same, keeping Ctrl+Alt+Space for its menu; Start_AskCortana 0 makes See more results run search:query= with the text, which Pathweft's search tab replaces (SAB-09). What value 1 does was not observed (typing did not reach StartAllBack's search box in three guest runs); Pathweft's value 1 opens Windows' search flyout with the text, a design choice from the setting's name. BottomDetails ("Details pane on bottom") and DriveGrouping ("Classic drive grouping") are on StartAllBack's Explorer tab and do not apply to the menu. S108's side by side (docs/verification/2026-12-03-s108-release.md): the parts match, and the styles are unchanged with StartAllBack's Styles folder absent; the glass under the themed styles differs (Pathweft uses Default's measured tint for every style), and the right column's items and separators differ, so the colour acceptance stays open in S112 (issue #21). S112 (1.1.145, issue #21): StartAllBackX64.dll's glass routine, read by the product thread with REA's decompiler, sets the menu's window composition as follows, and Pathweft sets the same. Acrylic (AccentState 4) when StartMenuBlur is not 0 and StartMenuAlpha is not 255, else plain transparency (2); flags 0x11 for StartMenuBlur 1, else 0x13, both with 0x1E0; StartMenuBlur unset counts as 2. The gradient colour is StartMenuAlpha over the tint: Windows' accent shade when it shows on Start, else #F3F3F3 light and #202020 dark, which under a visual style moves 25/255 toward #B0B0B0 in light (236) and toward white in dark (53). The guest measurements fit this: Plain8's opaque glass 190 light and 43 dark under its 0.805 overlay, Windows 7 light 240 and dark 55 under its part. Pathweft had used blur-behind (3) for blur off, which the guest draws black, and flags 2. The right column lists Terminal only when Windows Terminal (or its Preview) is installed, and in a remote session adds Windows Security (the Ctrl+Alt+Del screen) after Run... unless the NoNTSecurity policy is set, as StartAllBack does. Its separators are StartAllBack's (measured in the guest): under a style, the two-pixel part 30 pixels in from each side; Default's line 6 pixels in; each 3 or 4 pixels between the rows instead of 11. An account without a picture shows StartAllBack's stand-in from its code: Segoe Fluent Icons' contact glyph at 36/64 of the picture, #8F8F8F on #E6E6E6 in light and white on #666666 in dark, instead of Windows' user.png. Found by the product thread in the guest comparison of 2026-12-03 (the 1.1.145 debug build beside StartAllBack at Windows 7, Plain8 and Default, light and dark): under a style the right column's separator is StartAllBack's own line, not the theme part: 22 pixels in from each side, a row of black at 14.5 % and under it, when the column's text is light (Windows 7, Plain8 dark), a row of white at 10.5 %. The style files' images are stored premultiplied (no colour component above its alpha in either file), so Pathweft no longer premultiplies them a second time, which had darkened translucent light pixels such as Plain8's Sign out edge and the submenu arrows. A style's search box shows the lens at its right while empty and the clear glyph only with text; a style without a SearchBox part (Plain8) has StartAllBack's square one-pixel box, focused a #2683D8 edge on white in light and a white edge on #191919 in dark. A style's 54-pixel bottom band shows whole above the taskbar, and Default floats 8 pixels above a bottom taskbar as it does from the screen's edge (Pathweft's menus sat 8 pixels low). Plain8 shows Default's 64-pixel circle picture, Windows 7 its glass frame. The account's row is in regular type, not semibold. Acceptance: in a guest side by side with StartAllBack at these styles, the menus' top and bottom edges, separators, search box, Sign out edge, arrows and picture match. The second guest comparison (2026-12-03, the corrected build) confirmed the separators, the Sign out edge and arrow shades, the bottom edges and the Plain8 picture and box, and found by the product thread: Windows 7's empty box shows its own blue lens (SearchBox part 3, now in Pathweft's Windows 7 data) and the box sat half a pixel low; StartAllBack's caret is 6 pixels into a style's box and its hint 4 beyond; Sign out is 24 pixels tall from 11 into the band; the right column starts 41 pixels down under a style (50 under Default) and leaves 8 under its last row; the picture is centred 350 pixels from the menu's left edge in every style and Windows 7's frame rises 24. S114 (issue #22, found by the product thread in the S112 guest comparison): Windows 7's search box is StartAllBack's 223 x 24 at (20, 11) in the band, with its SearchBox frame composited twice (StartAllBack's edge rows 63 and 173 and column 70 over white match the premultiplied frame drawn over itself; Pathweft's single 222 x 22 frame gave 97-99 and 196-200); its caret and hint keep their places. Plain8 and Default are unchanged. |
| SAB-28 | Owner, 2026-12-03, on 1.1.144 (his screenshot of Recent Items' menu): "the media files are using a blank icon, and mousing over them doesn't change the top right icon". A file in a right-column menu (Recent Items and the other items shown as menus) shows its file type's icon even when the file is gone or its type is opened by an application rather than a registered icon (the Shell's own icon for the type, from the system image list, as Explorer shows it), not the blank document. Pointing at an item in such a menu shows its large icon in the user picture's place, as pointing at an item in the menu itself does (SAB-12). Cause, found by the product thread: Recent Items whose files no longer exist fall to a stand-in that asked the Shell for the type's icon file, and types opened by ImageGlass, mpv or the Photos app have none, so the blank document was used; the menus' rows did not tell the picture about the pointer. Acceptance: debug build; a missing .jpg, .png and .mp4 in Recent Items show their type's icon; pointing at a menu row changes the picture and leaving it restores the picture; existing scenario passes. Owner, 2026-12-03, on 1.1.144 (his screenshot, pointer moving from Videos to Downloads): "small glitch as well, when moving from videos to downloads or any other adyacent button, the account banner is restored during 1/3 of a second. There is no reason to go to the account banner instead of loading directly the next icon". Moving from one item straight onto another (in the right column, a menu beside it or the programs) shows the next item's icon in place of the previous one, without the account picture between them; the picture is restored only when the pointer leaves the items, and a command (Run...) shows the resting picture. Cause, found by the product thread: leaving an item restored the picture at once, before the next item's entry was handled. Acceptance: the code defers the restore until the mouse move's input is handled and the next item's entry cancels it. |
| SAB-29 | Owner, 2026-12-05, on issue #17: "In my case the issue is not the square, the issue is that hovering between buttons inthe right column shows the avatar icon for half a second or less like a glitch. That is what I reported previously and what you may considering the square to be". Moving the pointer between right-column items (across the gaps and separators between them) keeps the last item's icon in the picture's place until the next item's icon replaces it; the picture (or the open jump list's program) comes back only when the pointer leaves the right column. SAB-28's deferral covered moves straight from one item onto the next, not the gaps. Verification: source inspection of the row and column handlers (the hover needs a real pointer); the owner after installing. Issue #17's grey square seen only in Windows Sandbox stays recorded there. | S126 |
| SAB-30 | Owner, 2026-12-06, on 1.1.161, with a screenshot of the menu's results for "pass": "[screenshot] can we sort the results by how often I open them? At least for the program, I haven't openeed [program] in years, and [program] is the result I was looking for". The Start menu search lists matching programs by how much they are used: launches weighed as the recent programs list weighs them (UserAssist's count for the program divided by one plus the weeks since its last launch), counted under the program's shortcut, the program the shortcut starts, its app id and a packaged app's id; programs never opened, or all of them while "Store and display recently opened programs" is off, keep the earlier order (names starting with the whole text first, then shorter names). The counts are read again as the menu opens, so a program just opened moves up. Settings keep their order. Cause, found by the product thread: the program results were ordered by name only, so a never-opened program starting with the text came before an opened one with the text later in its name. Acceptance: light-update scenario (with no counts the name order; a counted program first though its name does not start with the text, never-opened ones after it in name order; each word must still start a word of the name); the owner after installing. | S132 |
| SAB-34 | The menu's blur returns after a graphics driver update (owner, 2026-12-25): the glass is taken off and put on anew at each opening, also of the panels in its look. |
| SAB-17 | Owner 2026-12-01 on 1.1.128, with screenshots of Pathweft's jump list in the Start menu showing only Frequent and of Pathweft's Quick access: "Also, the quick access items are not showing". In Pathweft's Start menu, Pathweft's own jump list shows the Quick access list the sidebar shows as its Pinned items, first, as File Explorer's jump list shows its Quick access; a folder pinned in the taskbar's jump list too is listed once; they open in Pathweft (SAB-06). Pathweft has a jump-list arrow while its Quick access has a folder. The taskbar's native jump list stays the Shell's (JUMP-01). Acceptance: debug build; source inspection; existing scenario passes; owner check after install. | S95 |

The user calls this "inject Everything"; the required outcome is native in-menu
grouped file/folder subsets plus a full-results view, not preserving Windows
Search filesystem results and redirecting only See more results. A version-bound runtime interception is an allowed design
candidate for S6, not an established hook or a promise of universal compatibility.
No documented replacement-provider API has been established during planning.
If evidence shows that in-menu integration cannot be implemented safely in the
available supported environment, retain the unmet criteria and record the exact
blocker. Do not silently substitute another UI or redefine the task as a hotkey.
S6 leaves Windows Search services and other consumers unchanged while proving the
in-menu adapter. S7 owns the broader filesystem replacement and the user's revised
Outlook-preserving indexing-scope reduction. Do not modify licensing/activation code.

### Everything filesystem search and Outlook-preserving Windows indexing

| ID | Requirement and acceptance |
| --- | --- |
| EVERYWHERE-01 | Establish a finite, evidence-backed inventory of search surfaces/consumers before changing indexing scope: Pathweft, StartAllBack, Explorer, search-capable common Open/Save dialogs, applicable native Start/taskbar surfaces, and classic Outlook/Office. Record actual host/version, entry point, backend, query/result semantics and acceptance workflow. Inventory current file/protocol crawl-scope rules, Classic/Enhanced mode, Outlook inclusion and relevant account/cache/store search behavior. Identify unavoidable Windows-managed indexing locations and their purpose; do not silently classify ordinary filesystem indexing as an Outlook exception. Unanswered applicability/semantics questions remain gaps. |
| EVERYWHERE-02 | Route inventoried filesystem-search surfaces to the selected Everything engine while retaining native entry points/results/actions wherever feasible. Use bounded source/native adapters and REA for unavailable contracts. Verify typed query -> actual Everything result -> correct selection/open/reveal with the selected filesystem locations excluded from Windows indexing. A separate popup does not replace an existing search location. Record exact supported versions and capability limits; prove the file result backend rather than inferring it from WSearch still running. |
| EVERYWHERE-03 | Reconcile filename/path search separately from file contents/properties, app/settings/commands and mail-store search. Everything owns filename/path search; the user-authorized opt-in content index belongs to S19/CONTENT-01..06 and does not replace that filename engine. Outlook retains its native local Windows Search and applicable server-assisted behavior. Do not promise Everything mailbox search or change Outlook account/search providers. Qualify actual Everything APIs and the distinct S19 content coverage/query semantics at each inventoried surface. Missing required behavior remains a feasibility blocker; no silent substitute engine or new non-mail WSearch dependency. Report Windows-managed exceptions explicitly. |
| EVERYWHERE-04 | After replacement workflows pass, apply a reversible, recorded reduction of WSearch filesystem indexing scope while keeping WSearch available and Microsoft Outlook included. Exclude development/document and other selected filesystem roots, minimize duplicated file indexing and preserve required Outlook protocol/store indexing plus identified Windows-managed exceptions. Preserve actual prior crawl-scope/mode/service configuration and a verified recovery procedure. Use supported configuration APIs/UI and the administrator broker where required. Do not disable the service, delete its catalog, rebuild it by default, change unrelated policies or alter mailbox/user data. This revised plan does not itself authorize an immediate live change during S6. |
| EVERYWHERE-05 | Verify native Everything filesystem workflows and Outlook mail search under the reduced indexing scope: scope readback, actual backend ownership, file index freshness, Unicode, unavailable Everything, host/app restart, reboot/sign-in, updates, rollback and uninstall. Qualify local/offline Outlook search for applicable accounts rather than relying only on server results. Report actual residual filesystem indexing and resource effects without promising zero background work. Restore and verify the prior scope/configuration through the recovery path. Close every inventoried consumer gap; S7 owns final delivered-package and migration/recovery verification after S6, rather than reopening completed S8. |

The user's revised direction supersedes the former S7 requirement to stop/disable
WSearch. Microsoft documents both configurable indexed locations and Outlook's
included-location/service requirements. Keep the distinction between local and
server-assisted mail search; do not attribute every Outlook failure to indexing.
This is a specification change, not live configuration authorization during S6.
Native file-surface feasibility and account-specific Outlook compatibility remain
separate questions. The plan cannot turn either into completed integration.

Primary sources: [Windows indexing scope](https://support.microsoft.com/en-us/windows/experience/performance-optimization/search-indexing-in-windows),
[Outlook indexing/service checks](https://support.microsoft.com/en-gb/outlook/troubleshooting-outlook-search-issues?nochrome=true),
[local versus service search](https://support.microsoft.com/en-us/support/known-issues/outlook-search-might-not-display-recent-emails-on-windows-11).

### Window consistency and update feedback (S14, planned)

| ID | Requirement and acceptance |
| --- | --- |
| WINDOW-01 | Inventory Pathweft-owned auxiliary windows, including Settings, Help, What's new, updater/check/deployment, transfers, search/preview and action/error dialogs. Establish one concrete design contract using Native/Original palettes: consistent typography/hierarchy, margins, content/title alignment, navigation/selected states, cards, buttons/icons, scrollbars and resize/minimum-size behavior. Preserve each window's purpose and existing functionality; do not redesign native OS dialogs or third-party interfaces. Reuse existing resources where appropriate without speculative framework work. |
| WINDOW-02 | Apply that contract to all inventoried windows and verify actual screenshots/behavior in Native light/dark and Original at narrow/normal sizes and100%/150% text/DPI scales. Preserve Help's reading-section highlight, settings tabs, keyboard/focus/accessibility, window ownership/reuse/close and preview state. Resolve every in-scope inconsistency or record its exact blocker; palette changes alone are insufficient. |
| UPDATE-02 | Clicking manual Check for updates in the sidebar or Settings immediately shows nearby visible/accessibility feedback, followed by a clear result: Checking, up to date with installed version, update available with version/action, or check failed with explanation/explicit retry. Use a discoverable themed update surface/in-control status; the main bottom-right status line alone is insufficient. Observe the real task, prevent duplicate concurrent checks and avoid artificial completion delays. Automatic checks stay quiet when unchanged; preserve download/hash/cancel/deployment progress, transfer/editor protection and user-controlled restart. Verify no-update/available/network-failure and progress/result behavior through actual application workflows. |
| UPDATE-03 | Owner direction 2026-11-17: an automatic check that finds a newer release opens no window and takes no focus. It shows a colored (accent) dot on the sidebar's update button, whose tooltip and accessible name name the version. Clicking the button then opens that release's notes and Update now at once, without another check; with no release found it is the normal UPDATE-02 manual check. A successful check that finds no newer release clears the dot. Manual checks keep UPDATE-02. "Later" only closes the window (the dot stays). Verify the dot, tooltip, accessible name, click and clearing through the real check workflow. Delivered with 1.1.73 (S49F). Revised by UPDATE-05 (owner, 2026-12-01): a quiet check follows the click. |
| UPDATE-04 | Owner, 2026-11-24, after an update from 1.1.95 to 1.1.96 left 1.1.95 in place: "So it did crash on the other update". Setup ran without a log, and its failure ended with setup's own window and Pathweft closed. Required: the updater starts setup with a log in the updates folder (the last attempt's is kept) and records the version it was started for. An update that could not finish reopens Pathweft once the window that started it has exited (setup's window is shown only when Pathweft cannot reopen). On its next start Pathweft compares its version with the record: an update that was not installed, or installed with a problem, opens the update window with the version, setup's reason (the failure setup logged, with the error behind it, such as a file in use), the end of the log, Open log, Try again (when not installed) and Close. The record is reported once; a light update handing over to the full installer is not a failure. Help describes it. Verified by the light-update scenario (setup's log argument, the reason read from a sample log with a suppressed file-in-use message box, the record read back once, and the update window). |
| UPDATE-06 | Owner, 2026-12-27, after an update to 1.1.290 failed: "pathweft failed to update once, and now it seems to not launch back the app". The downloads service had been started again between its stop and its replacement; the copy failed, and setup's rollback deleted the shell libraries whose old copies had already gone (issue 627). Required: setup sets every file it replaces, and every file a light update removes, aside under another name before the new one is written, so a program, library or service file in use does not stop an update; the copies are deleted when the update succeeds (one still loaded, at the next restart). When it fails, every previous file gets its name back, the index, network and hardware services that setup stopped run again, and Pathweft opens again (UPDATE-04). The downloads service's program is set aside before the service is stopped, so nothing can start it again until the new one is in place; asked for meanwhile, Pathweft says that it is being updated. Pathweft opens with the integration module's copy of the shell library when its own is missing, and without either setup shows its failure window. Verified with the actual installer by `scripts/Invoke-UpdateProgressChecks.ps1` (a library in use, a copy that fails half way in the full and the light update, the downloads service started again and again) and by the light-update scenario. |
| UPDATE-05 | Owner, 2026-12-01, with the update window offering 1.1.126 after 1.1.127 was published: "Why does pathweft only detects 126 [screenshot] ? I cannot recheck ?" Found: the window offering a release blocked every later check (the hourly one and Check for updates only brought it back), and the button with the dot reopened the release it had found without asking again. Required: while the update window offers a release, the hourly check and Check for updates (sidebar or Settings) still ask GitHub; a newer release replaces the offer in the open window and the dot, the same release leaves it as it is. Clicking the button with the dot still opens its release at once (UPDATE-03), and a quiet check behind it replaces the offer if a newer release has been published. A window choosing, downloading or installing its package is left alone. Help describes it. Verified by the windows scenario's update checks through the real HTTP check. |
| TRANSFER-14 | On actual successful transfer completion, automatically dismiss that job through the existing Transfers UI owner and hide the window when no cards remain. Retain active/queued/paused/conflicting and failed/partial/error outcomes; explicit clean cancellation follows TRANSFER-15. Preserve completion notifications, Undo, arrival selection, source/destination refresh and reusable close-to-hide behavior. Use completion events, with no simulated click, delay or polling deadline. Verify real copy/move, multiple jobs and unsuccessful outcomes; successful completion must not hide outstanding work or erase its errors. |
| TRANSFER-15 | The S15 transfer popup amendment in current scope governs compact content-ready sizing, a real virtualized conflict table, clean explicit-cancel dismissal after worker completion, unchanged native clipboard data and repeat Paste, nonduplicated speed, and visible file-specific errors with secondary informational details. Qualify real job actions, isolated native clipboard, multiple jobs, resizing, keyboard, dark/light and100/150% rendering. |
| TRANSFER-16 | S17: differences-first metadata review, newer destination files first in orange with noncolor cue, only differing size/date values rendered at distinguishing precision, explicit matching-file reveal/counts/action scope and unchanged full-set transfer decisions. No extra content reads or identity claim from equal metadata. Verify real conflicts/resolution, compact themes/scaling and final independent/installed release. |
| TRANSFER-17 | S24: one overall progress bar with completed/total file counts at opposite ends; processed bytes beside aggregate speed; separately centered icon/label actions; no empty secondary track or routine verified/unchecked counters. Preserve real transfer verification, active-file context, errors/partial outcomes, conflict decisions, clipboard and completion lifecycle. Actual state/theme/scale/minimum-width and delivered-package checks are required under the current design contract. |
| TRANSFER-18 | Owner report 2026-11-14 (a downloaded PDF failed to copy to Tresorit Drive, while Explorer copied it): when the destination cannot store alternate data streams (FAT, exFAT, Tresorit Drive), a file whose only alternate streams are its download marks (Zone.Identifier, SmartScreen) is copied without them, like Explorer, and the job notes "Downloaded-file marks were not kept: the destination can't store them." The source keeps its marks. Any other alternate stream still refuses that file with a message naming the streams, so data is never dropped silently. Verify both cases on a destination reported as stream-less. |
| WINDOW-03 | Reconcile WINDOW-01/02 and UPDATE-02 against the complete inventory, revalidate affected updater/window lifecycle, then deliver one normal S14 release through the established channel. Independently retrieve the actual package, verify matching source/runtime/notices and packaged workflows, and verify the installed update. No per-window intermediate release or unsolicited system/theme/settings changes. |

### Current-pane disk analysis (S15)

The source assessment in [DISKWEFT-INTEGRATION.md](DISKWEFT-INTEGRATION.md) is now
authorized for implementation within the focused mode below. Import selected
scanner source, not Diskweft's application UI, installation, settings or MCP.

| ID | Required outcome and acceptance |
| --- | --- |
| SPACE-01 | A compact Analyze space toggle beside Terminal uses Pathweft's existing proportions, theme, tooltip, accessible name and keyboard/focus conventions; use a disk/blocks motif reflecting the supplied defrag reference. Analyze only the active pane's current filesystem path. Replace the old external Scan with SpaceScan menu/Help routes with this same action; owner decision 2026-11-19 (spec 1.42): the button is the only route, and the file, folder and background menus have no Analyze space item (it only repeated the button, and on a selection it analyzed the current folder, not the one right-clicked). State unsupported virtual/search/This PC eligibility honestly; do not silently extract archives or scan all drives. |
| SPACE-02 | Morph that pane into a virtualized expandable directory/file tree with Space used totals and root-relative usage bars/percentages, descending size ordering among siblings and stable selection/viewport while totals grow. Publish useful progressive recursive totals before completion. Distinguish pending, measured empty, incomplete/denied, cancelled and failed results. The current donor measures logical file lengths: do not present them as allocated disk clusters or cloud account quota. |
| SPACE-03 | The same toggle restores the prior standard view mode, exact columns/order/widths, sort/direction, path, selection and scroll. Own each pane's root/session, reject old generations, and await actual cancellation/worker completion on exit/navigation/close. Preserve ordinary navigation, selection, preview and real file actions; do not create a second mutation owner or let updates from an old scan overwrite the restored view. |
| SPACE-04 | Borrow and pin selected Diskweft traversal/accounting/progressive source with MIT provenance/notices and upstream-review inventory. Scope mutable state/cancellation/statistics to the scan; do not import shared static donor application state, a new endpoint app, background service or Coordinator/MCP requirement. Do not follow reparse points or read cloud file contents merely for sizing. Avoid duplicate measurement of the same scope through existing SizeCache; promote only complete valid totals under its invalidation contract. Ordinary subtree traversal is required; no automatic raw-volume elevation or unrelated donor search/duplicate/history/reporting features. |
| SPACE-05 | Verify the real nested-folder toggle workflow, exact terminal totals, progressive/largest-first/selection/expansion behavior, cancelled/denied/reparse/Unicode/long paths, actual nested mutation invalidation, two-pane ownership and shutdown; compare actual scan/display overhead and retained memory against the selected donor on the same fixture without promising unmeasured performance. Verify Native light/dark/Original, narrow/normal,100/150% and keyboard/accessibility. Reconcile S11/S14/S15 and deliver one normal release with corresponding sources/notices, independently retrieved actual packaged workflows and installed verification. Preserve the running app and user data until its normal updater/restart. |
| SPACE-09 | Owner request 2026-11-14: expanding a folder in the space analyzer showed nothing until that folder's results arrived. While an expanded folder's members are read, a small progress ring sits between its expander and name (static under reduced motion, named "Loading folder" for accessibility) and the status reads "Loading folder…". Its children appear as soon as they are listed; sizes of unindexed subfolders fill in afterwards. Verify with a held listing: ring and status while held, then cleared with the children present. |
| CORE-19 | For ordinary folder-size refreshes, preserve the last measured displayed value while invalidation/recalculation runs. Atomically replace it when a new valid measurement arrives; use the unknown placeholder only before any measurement exists. Cover repeated background writes, row refresh/reconciliation and summary/selection totals, without accepting invalid/incomplete measurements as completed cache values. The user's continuously changing folder reproduction belongs to S15's sizing integration and final release, not a separate intermediate release. |
| CORE-20 | Prefer Everything's available indexed folder sizes for visible ordinary rows and expanded analysis branches through the existing serialized SDK owner. Detect disabled folder-size indexing and unknown/uncovered paths; use metadata traversal when unavailable without altering Everything settings, requiring an engine upgrade or loading its whole index into Pathweft. Identify indexed coverage in the UI; an indexed total may omit excluded files and is not a verified complete physical-disk scan. Sizes remain logical lengths, not allocated bytes or cloud account quota. Archive sizing remains with its archive owner. |
| CORE-21 | Replace eager in-memory folder-size persistence with a bounded hot cache and indexed on-disk fallback measurements under the existing bulk cache root. Migrate existing text records transactionally without loading them all into RAM, preserve correctness across interrupted migration, and use targeted ancestor/subtree invalidation under the existing measurement publication contract. Avoid full-map snapshots/rewrites and per-record invalidation allocations. Verify actual legacy migration, persistence, concurrency, invalidation, bounded retained memory and unchanged storage relocation; compare the installed-code baseline and corrected data path on the same fixture. |

### Context menu reorganization (S9)

The user's 2026-10-31 request adds S9 to the plan, without starting it during the
S8 appearance correction. It covers the Pathweft context menu; it does not
authorize redesigning Windows' native third-party menu or starting S6/S7.

| ID | Requirement and acceptance |
| --- | --- |
| MENU-01 | Inventory current commands and their eligibility for files, folders, mixed/multiple selections, empty space and archive entries. Reorganize related commands into clear groups/submenus, prioritize common file operations and remove duplicate presentation while preserving supported actions, keyboard access and existing shortcuts. Define the final grouping when S9 becomes ACTIVE using the existing Native/Original design contract. |
| MENU-02 | Preserve the selectable native Windows context-menu path, Shell extension behavior and capability-aware unsupported/read-only states. Verify real open/copy/cut/paste/rename/delete and archive operations through the reorganized menu, keyboard navigation, narrow/small-display placement and both themes at 100%/150%. Publish and verify the completed S9 change through the existing release channel. |
| MENU-03 | Replace bottom command text with familiar Explorer-style icons, keeping names and shortcuts in hover tooltips and accessible names. Recover exact toolbar and View-menu SVG artwork where available; use verified Fluent glyphs for structural controls. Preserve supported actions, state/eligibility, shortcuts and Native/Original styling. Verify recognizable active/disabled states, keyboard/focus access, narrow layouts and 100%/150% rendering in both themes. Native icon recovery is research until S9 becomes ACTIVE; source provenance and distribution/runtime-use decisions must be explicit. Shared final delivery belongs to S11. |
| MENU-04 | PowerShell scripts: a single .ps1 file's menu offers Run with PowerShell at the root and Run as administrator under Tools. Both run `pwsh -NoProfile -File <script>` (PowerShell 7 from its install folder or PATH; otherwise Windows PowerShell with `-ExecutionPolicy RemoteSigned` for that process) in its own console, starting in the script's folder; Run as administrator asks for UAC. Opening the script still edits it, as in Windows. Owner request 2026-11-14: .ps1 files could not be launched from Pathweft, and this PC has no Run with PowerShell verb registered. |

### One organized Pathweft menu (S49)

Owner direction 2026-11-16: Pathweft's right-click menu is the one organized menu. Upstream File Labs promotions
leave the program, the useful entries other programs add to the Windows menu join Pathweft's own groups, and
the full standard Windows menu is one Ctrl+right-click away. Windows' and Explorer's own menu is not changed.
This supersedes MENU-02's "Windows menu…" item; MENU-01/03/04 still apply. Planned first, before S20.

| ID | Requirement and acceptance |
| --- | --- |
| MENU-05 | Remove the upstream sister-app tie-ins: Add to Shelf, Add to Reel, Back up with Backup Labs, Pin/Unpin to Lume, opening Stash/Backup Labs backups (Backups.cs), the Reel header in video previews, reading and writing the ProtagonistLabs ecosystem cards and data files (Sisters.cs, lume.txt, the items list), the "Works with other apps" help section and the paid-app discount line. No protagonistlabs.app link or UTM address remains in the program. Files Pathweft itself wrote for that ecosystem are removed once; other programs' files there are left alone. |
| MENU-06 | Pathweft's file, folder, empty-space and drive menus take in the entries other programs and Windows register for that selection (shell verbs and context-menu handlers: e.g. VS Code, Git GUI/Bash, VLC, Tailscale, Notepad++, Google Drive, Defender scan, WSL), shown with their own text and icon inside Pathweft's groups and invoked through the shell as Windows would. Left out: entries that duplicate a Pathweft command (Open, Open in Pathweft, explore, Copy as path, Pin to Quick access/Home, Open terminal here's cmd/PowerShell, Pathweft's own rename/space analysis once S20 delivers them) and Windows features that are not set up on this PC (Work Folders, Offline Files/Sync Center). The exact duplicate and placement lists come from the inventory taken when S49 becomes ACTIVE (the 2026-11-16 audit lists about 100 entries) and are recorded with the stage. Tresorit and Google Drive keep their existing provider placement. |
| MENU-07 | The "Windows menu…" items are removed. Ctrl+right-click (and Ctrl+Shift+F10 or Ctrl+Menu key from the keyboard) opens the complete standard Windows menu for the same selection, folder background or This PC drive, at the pointer or the focused item, with Rename routed to Pathweft's rename as today. Inside an archive, where Windows has no menu, Ctrl+right-click shows Pathweft's archive menu. The existing native-menu setting keeps working. |
| MENU-08 | Nothing is written to the Windows menu registrations: Explorer's own menu is unchanged. A third-party entry that fails or hangs only fails that command, as in Explorer; building the menu stays fast with all registered handlers present (measured on this PC). |
| MENU-09 | Verify the menus-ui inventory for files, folders, mixed and multiple selections, empty space, drives and archive entries: no sister-app item or link, no duplicate, the taken-in entries present and working (at least VS Code, Git Bash here, VLC and a handler-based entry), Ctrl+right-click and its keyboard equivalents, both themes at 100%/150%. Publish and verify through the normal release channel. |
| MENU-10 | Owner direction 2026-11-17 (after 1.1.72): every taken-in command that opens, plays or edits the selection in a program (Open with Code, Open Git GUI/Bash here, Play with VLC, Open in …) is in one "Open with" submenu with an icon, after Windows' own Open with list (or Pathweft's Open with… dialog), on files, folders and a folder's background; a lone entry is not wrapped. All menu icons (glyphs, Pathweft's icons and other programs' bitmaps) share one 16-DIP slot and centre. A leftover registration of an uninstalled program (ZCode) was removed from the owner's registry at his request; Pathweft itself still writes no menu registrations (MENU-08). |

### Native Jump Lists (S11)

The user's 2026-10-31 screenshots add S11 as planned work: Pathweft's expandable
application entry should expose native pinned and recent/frequent folder
destinations, comparable to Explorer, plus useful tasks as demonstrated by
Directory Opus. This is native Shell Jump List integration, separate from S6's
StartAllBack search-provider work; no host Start menu interaction is authorized
as part of recording this plan.

| ID | Requirement and acceptance |
| --- | --- |
| JUMP-01 | Qualify supported native Shell/WPF Jump List APIs and stable Pathweft application identity. Match Explorer's native Pinned and Frequent category structure in the expandable app entry and taskbar Jump List. Windows owns pinning and frequent ordering; do not imitate these with custom categories or substitute Quick access/Recent folders or Home/Downloads tasks. Preserve Windows-controlled pin/unpin/removal and recent-items privacy preferences; do not overwrite or copy Explorer/Opus lists. Respect removed/rejected items and retain pinned state across updates. Qualify actual native Frequent readback for Pathweft's argument-bearing folder links; a property assignment or renamed custom category alone does not pass. A Tasks-only menu does not satisfy folder-destination acceptance. |
| JUMP-02 | Folder destinations launch Pathweft directly with the correct Unicode/quoted path in cold and running-instance states, independently of the optional default-folder setting. Qualify virtual/offline destinations explicitly and preserve existing open/reveal semantics. Add applicable tasks through existing application actions, not a second manager. Verify actual native Jump List contents and user pin/unpin/open/remove behavior, restart/update/uninstall ownership and final release delivery. StartAllBack is a caller-compatibility check for this native feature, not permission to resume S6 or restart Sandbox. |

Native reference: [Microsoft WPF JumpList](https://learn.microsoft.com/en-us/dotnet/api/system.windows.shell.jumplist).

### Contextual performance monitoring (S18)

Planned after S16/S24 and before S25/S12; NOT STARTED. Reuse the bottom summary area and
Pathweft's current design. Resource Monitor is a behavioral reference for
process/file attribution, not a requirement to reproduce its entire interface.

| ID | Requirement and acceptance |
| --- | --- |
| MONITOR-01 | Provide a directly accessible Statistics/Performance toggle using the Task Manager Performance graph-in-a-square icon at compact Pathweft proportions, with truthful active state, tooltip and accessible name. Preserve the ordinary file view and existing statistics. Performance presents four compact cards in order: CPU utilization/history; GPU utilization/name/memory with adapter selection where multiple GPUs exist; current-drive read/write throughput/activity; current-folder read/write throughput including descendants while its widget is focused. Retain readable theme, scaling and responsive layout. |
| MONITOR-02 | Clicking a card directly reveals its relevant details in Pathweft-styled tables without an intermediary single-action overflow menu. Drive/folder details attribute activity to Process, PID, File, Read/s, Write/s and Total/s; folder scope follows the current path and descendants. CPU/GPU details explain the displayed utilization through the qualified data source. Preserve current browsing and support returning to the compact cards. |
| MONITOR-03 | Establish actual Windows counter/event sources and required privileges before selecting implementation. Distinguish file-level logical I/O, including cached requests, from physical device activity; do not infer throughput from folder-size changes. Define current volume/device mapping and qualify mapped, virtual/cloud and unavailable sources explicitly. Missing access, unsupported measurements or incomplete/lost observations must be visibly distinguished from zero activity. Verify path attribution, process identity/reuse and navigation scope; assess overhead with actual workloads. |
| MONITOR-04 | Keep lightweight aggregate CPU/GPU and drive/unit I/O sampling active while Pathweft runs, including hidden/tray mode, with one shared bounded in-memory rolling hour and no per-pane duplicate collectors or unbounded disk logs. A newly started session has only observed history; sleep, unavailable sources and collection gaps must not become fabricated zero samples. Background I/O history is drive/unit-level only. Folder I/O, including descendants, is collected only while its widget is focused; focus loss, hiding, scope replacement or exit must release that tracing and mark unsampled periods honestly. Other detailed process/file attribution is demand-driven while its relevant detail view is visible. Reuse existing app/helper ownership; preserve transfers, previews, settings and other consumers. Do not add an independently installed collector service for this performance sampling. Revised 1.99: the network monitor's service module (NET-01, S106) is the owner-directed exception to that clause and is governed by docs/NETWORK-MONITOR.md. Establish supported privilege handling and numerical sampling/resource budgets before implementation acceptance. This planning update starts no trace and changes no live configuration. |
| MONITOR-05 | Qualify the complete tray sampling -> reopen with rolling-hour history -> toggle -> focused folder widget -> attributed details -> focus loss/scope change -> return/cleanup workflow against real known CPU/GPU and file read/write activity. Prove the hour retention bound and shared collector ownership, background drive-only I/O, absence of folder tracing when unfocused, and honest session/sleep/missing-sample gaps. Cover cached I/O semantics, other-process activity, multiple GPU/device selection where available, unsupported/access-denied states, independent panes, cancellation/exit and dark/light/scaled layouts. Measure incremental visible/tray CPU and memory costs and establish concrete budgets before implementation acceptance; do not claim resource neutrality from appearance. S18 owns normal release, independent retrieval and applicable installed verification after implementation is separately authorized. |
| MONITOR-06 | Display actual observed history across the available graph width (the bottom cards: superseded by MONITOR-30, a rolling 60-second window), retaining up to one hour without fabricating missing pre-start samples or bridging unavailable/sleep gaps. Label actual observed time. Keep all five performance cards in one row at the same height as the ordinary statistics cards at supported widths/scales; real chart strokes occupy their graph region, not only its trailing fraction. |
| MONITOR-07 | Add physical RAM usage percentage, used/total bytes and rolling history as a separate card between CPU and GPU. Use Windows physical memory availability, not process working-set sums or dedicated VRAM. Expose demand-driven process working-set details, with unavailable values distinct from zero and no extra background process enumeration. |
| MONITOR-08 | Superseding MONITOR-01/04/05 focus restrictions: automatically collect descendant folder I/O for the currently loaded supported folder while performance is visible, independent of card/window focus, after Windows permission. Request permission once, retain a retry after denial, follow acknowledged navigation scopes and clear old rows/history. Pause folder traces on hide/minimize/tray/statistics; resume the permitted worker on return and terminate it on exit. Preserve bounded logical-I/O attribution, gap/loss reporting and no background folder logging. Qualify actual native writes with the file pane focused and across visibility/navigation transitions. |

Before implementation activation, resolve collector feasibility, privilege handling,
measurement definitions and numerical resource budgets within this existing scope.
No extra monitoring categories or system-management actions are implied.

### UI quality review, refinement and motion (S25)

The user's 2026-11-11 instruction widens S25 from summary-card motion into a
full UI QA review with a performance and design focus, an improvement round and
an animation enrichment round. The direction is elegant, not saturated: soft
transitions between views where they help orientation, never decoration for its
own sake. S25 is COMPLETE in release 1.1.53 (docs/verification/2026-11-11-s25-ui-review.md). Existing behavior, layouts, keyboard paths and the
Settings → Animations / Windows animation-effects switches stay authoritative.

| ID | Requirement and acceptance |
| --- | --- |
| UIQA-01 | Review the actual rendered UI (main window, panes, sidebar, command bar, summary cards, Performance, Maintenance, Settings, dialogs, Quick View, widget) in dark/light themes, 100/150% scale and narrow/two-pane layouts. Record concrete findings with evidence: inconsistent spacing, alignment, typography, color/contrast, iconography, empty/loading/error states, focus visuals and leftover compromises. Each finding is fixed, or explicitly rejected with a reason. |
| UIQA-02 | Review UI-thread performance on ordinary browsing paths: first window frame, folder open and large listings, tab/pane switching, view changes, search, summary/Performance/Maintenance switching and resize. Measure before/after frame and layout/CPU costs on the same machine. Fix measured stalls and avoidable layout/render work; no regressions on any measured path. |
| UIQA-03 | Apply the accepted design improvements through the existing shared theme, palette, icon and layout owners, not per-control overrides. Preserve accessible names, keyboard navigation, high contrast, hit targets and existing user settings. |
| MOTION-01 | Animate summary cards appearing upward as the upper file pane smoothly shrinks to make room, with the reverse transition when cards collapse. Preserve pane scroll, selection, path drafts, keyboard focus, minimum usable dimensions and existing auto-collapse rules. Do not animate routine metric samples or restart layout transitions for every background refresh. |
| MOTION-02 | Rotate the existing summary-card region between Statistics and Performance, preserving each view's state and the same occupied space. Keep focus-only folder collection tied to actual active widget focus, not a temporarily visible transition surface. Handle rapid reversal, resize, pane switching and interruption using actual animation completion/cancellation; no input-blocking delay, duplicate collectors or overlapping interactive faces. |
| MOTION-04 | Add soft transitions between views where they aid orientation: view/tab/page switches (for example Maintenance and Performance tabs, Settings categories, preview content changes and panel show/hide). Use short eased fades or small slides (about 120-220 ms) through the shared Motion owner; no bounce, no continuous or attention-seeking animation, no animation of routine data refresh. Folder navigation must never wait on an animation. |
| MOTION-03 | Honor Windows disabled/reduced animation settings and Settings → Animations with an immediate, fully functional state change. Qualify actual expansion/collapse/rotation, view transitions and interrupted transitions at representative refresh rates, dark/light themes, display scales and narrow/two-pane layouts. Measure frame pacing and layout/CPU costs, retain before/after visual evidence and verify ordinary browsing remains responsive. S25 owns one normal final release with independent retrieval and applicable installed acceptance. |

### Tresorit capability investigation (S12)

The user's 2026-11-02 request adds S12 as planned work. COMPLETE 2026-11-15 as an investigation: the capability
matrix, evidence and decision are in research/S12-TRESORIT.md. Decision: no service or internal integration; the
proposed follow-up TRES-05..08 (provider shell commands in Pathweft's menu, Owner/permanence-aware main-folder
delete, Tresorit deleted-files wording, account-storage label) is issue #8, activated 2026-11-15 as S12b below.
Recording this stage does not activate a client integration, change Tresorit
configuration or authorize deleting cloud content. The reported main-folder
deletion restriction is a provider capability boundary, not an NTFS ACL fix.

| ID | Requirement and acceptance |
| --- | --- |
| TRES-01 | Inventory concrete gaps in the mounted-drive integration: main-folder versus child operations, deletion/recovery semantics, ownership/roles, actionable errors, trustworthy metadata/quota and cloud state. Distinguish verified client behavior, provider restrictions and possible improvements; do not promise unsupported capabilities. |
| TRES-02 | Assess supported public APIs/SDKs and documented client commands first. Verify actual content-operation coverage versus administration/audit-only surfaces, account/tier availability, authentication/scopes, limits and terms. Produce a capability matrix with evidence; availability of a suitable API is an open question. |
| TRES-03 | Where documented surfaces are insufficient, use the installed REA workflow and its storage/Coordinator guidance to inspect the exact signed installed client/version. Examine command/URI/Shell/IPC contracts before internal hooks. Qualify any candidate with bounded runtime evidence; record version coupling, maintenance and unsupported operations. Static analysis alone does not establish feasibility. No automatic Sandbox setup or credential extraction. |
| TRES-04 | Deliver an evidence-backed integration decision and a narrow end-to-end implementation proposal with acceptance, lifecycle, recovery and release criteria. Preserve provider ownership, consent and permanent-delete semantics; never bypass permissions or silently substitute permanent deletion. Use disposable fixtures for later mutation tests and preserve existing cloud data. Any implementation remains separate from this plan-only request. |

### Tresorit Drive integration (S12b)

Activated 2026-11-15 by the owner ("lets go with the plan as you suggested") with the folder-router fix, for
release 1.1.70. It integrates only through the mounted drive and the client's own shell extension (TRES-04):
no S3 gateway, `tresorit-core-interface.exe`, client logs or credentials, and no cloud mutation outside
disposable fixtures the owner creates. A tresor is a folder directly on Tresorit Drive (a main folder).

| ID | Requirement and acceptance |
| --- | --- |
| TRES-05 | On Tresorit Drive, Pathweft's own item menu shows the Tresorit shell extension's commands (Sharing and members, Copy Tresorit Path), as Explorer does, through its registered `TresoritExt` handler, initialized and invoked the way the other adopted extensions are. Only that extension is loaded there; other network drives keep today's exclusion. Verify the verbs are listed (never invoked) for a main folder and a child on the real drive. |
| TRES-06 | Deleting a tresor asks first with Tresorit's terms: only its Owner can delete it, it is then deleted for every member and can't be restored, and a non-Owner can leave it in the Tresorit app. The tresor is deleted as one item by the drive or not at all: Pathweft never walks it to delete its contents first (that would delete them for every member even when the tresor itself is then refused) and never clears its ReadOnly attribute. A refused delete or rename reads "Tresorit only lets the tresor's Owner delete or rename it"; a drive that won't delete a non-empty tresor as a whole says nothing in it was deleted. Verify the refusal and wording on a disposable tresor created by the owner, never on existing content. |
| TRES-07 | Deleting items inside a tresor asks with Tresorit's terms instead of Windows' "permanently delete": they go to Tresorit's deleted files and can be restored in the Tresorit app (Show deleted). Verify with disposable files in a disposable tresor; the owner confirms the restore in the client. |
| TRES-08 | The drive's space is labelled as the Tresorit account's storage (shared tresors count toward it), not a disk. |
| SHELL-05 | When the folder router hands a request back to Windows (Setup is running, a virtual location such as This PC, or several folders without a browser site), it forwards what the Shell gave it (the verb's association element and initialization) to Windows' own folder command, so the calling app never crashes. Verify with the router probe's hand-off check against the built DLLs and a real ShellExecuteEx of This PC through a test-only class registration. |
| SHELL-06 | Owner direction 2026-11-18 (repeated complaint about `PathweftShell-1.1.75-x64.dll`): the native shell handlers have one fixed name, `PathweftShell-x64.dll` and `PathweftShell-x86.dll`, with no version in it. Setup deletes the previous copy; when a Shell caller (Explorer, a browser) still has it loaded, Setup renames it aside (Windows allows renaming a loaded DLL, not replacing it) and schedules it for deletion at the next restart, so no app is closed or restarted. Setup also removes the earlier per-version copies the same way, and uninstall removes every handler file it can. The machine class and Pathweft's per-user registration name the fixed files; a per-user registration written by an earlier version is recognised and rewritten. Verify with the actual installer: a held old handler is moved aside and stays loaded, the new one is installed under the fixed name, per-version copies are gone, and uninstall leaves no handler file; the registration upgrade from a per-version path in an isolated registry; and, after the owner installs the update, the Program Files folder and the class registration. |

### Archive parity (S4P)

Owner direction 2026-11-16 on issue #9 ("Please reach full parity with native behavior"), with the earlier
1.1.71 corrections. Items inside an archive behave like items on disk; ARCHIVE-01..05 still apply.

| ID | Requirement and acceptance |
| --- | --- |
| ARCHIVE-06 | The item and background menus inside an archive offer the disk menus' commands, grouped the same way: Open, Open in new tab/other pane, Open with, Run with PowerShell/as administrator, Edit (several), Compare, Notepad++ (on owned working copies), Quick View, Cut/Copy/Paste/Paste into folder, Rename, Rename all (one staged edit, so names can swap), Delete, Copy/Move to other pane, Copy to, Move to, Group into new folder, Add to Drop bin, Copy path/name, Compress to ZIP/RAR (beside the outermost real archive), Checksum SHA-256 from the entry, New folder/New file, View/Sort/Select/Refresh, Archive tools, Show the archive and Properties. Commands Explorer doesn't offer inside archives (shortcut, Windows menu, Pin, Undo, Delete permanently) are absent. A read-only archive disables write commands with the reason as tooltip. Verify the menu inventory and representative actions. |
| ARCHIVE-07 | Extraction, Ctrl+C into other apps (delay-rendered CF_HDROP) and drag-out run as Transfers jobs: one extraction pass per archive, temporary file beside the target, size check and read-back verification when verification is on, stored CRC-32 checks for edits, Keep both keeps the existing file as "name.old.ext", conflicts name source and target. No separate Extract commands where native integration exists. Verify copy-out, clipboard and drag-out contents. |
| ARCHIVE-08 | An archive inside an archive browses like a folder through an owned working copy; edits to it are written back into the outer archive in the same job, and working copies are released at exit. |
| ARCHIVE-09 | Passwords are asked on demand: before opening, copying or editing encrypted entries, and on opening an archive whose names are encrypted (or whose encrypted entry holds the archive being opened). Cancelling leaves the archive closed. Verify on the encrypted-names fixture. |
| ARCHIVE-10 | Properties (Alt+Enter) inside an archive show name, type, location, size, method, CRC-32, encryption, modified/created, attributes and comment; folders and several items show counts and totals; every selection shows the archive's format, packed and unpacked size, ratio and whether it is solid. |
| ARCHIVE-11 | Owner direction 2026-11-17: the Archive group offers Compress to 7z beside ZIP and RAR, on disk and inside archives, through the same native backend, verified staging and Transfers job as ZIP. Verify a real 7z creation and its content. |
| ARCHIVE-12 | Owner direction 2026-11-17 (after 1.1.73): Archive -> Compress..., on disk and inside archives, opens a native settings dialog before anything is written, as 7-Zip's Add to archive does: the archive's path (Browse...), format (ZIP, 7z, RAR, TAR), compression level (Store..Ultra), method per format (7z LZMA2/LZMA/PPMd/BZip2; ZIP Deflate/Deflate64/BZip2/LZMA/PPMd), dictionary and word size, solid block size (7z; solid or not for RAR), CPU threads, split to volumes (presets or a custom K/M/G size), a password entered twice or shown (AES-256; ZIP may choose ZipCrypto and, as in 7-Zip, takes only printable ASCII passwords, refused in the dialog; 7z and RAR may encrypt file names), a RAR recovery record, and Delete files after compression. Options that don't apply to the chosen format are disabled. The archive goes through the same verified staging and Transfers job as Compress to ZIP: it is read back with the password, every file's decrypted content must match its input, encrypted entries and hidden names are checked, and only then is it published, all volumes or none (7z/ZIP/TAR volumes are name.ext.001..., byte pieces of the verified archive; RAR volumes are name.partN.rar; no volume exceeds the size asked for, recovery record and headers included). RAR dictionary and threads are chosen by the native RAR writer (runtime rars 0.12.3-pathweft.2, ABI 2). Delete after sends the inputs to the Recycle Bin, undoable with Ctrl+Z, only after verified publication, and is unavailable inside archives. The last settings are remembered, never the password or Delete after. Verify through the real menu: each format with its settings read back (7z method, dictionary and solid block; ZIP AES; RAR volumes with recovery), encrypted names unreadable without the password, 1 MB volumes joining into the verified archive, Delete after with Undo, a password mismatch refused, remembered settings without the password, creation from inside an archive, and the dialog at both scales in every theme. |
| TRANSFER-19 | Attributes never fail a copy: when the destination can't keep Read-only, Hidden, System or Archive (Google Drive dropped Archive), the file is copied and the job ends with an orange note naming what wasn't kept. |
| BIN-01 | Recycle Bin: Restore and Delete permanently are enabled only with a selection; Empty Recycle Bin takes everything. |
| SPACE-10 | The space analyzer waits at most 5 seconds for Everything's folder sizes, then measures on disk, so a slow index never leaves it pending. |
| SPACE-11 | Owner report 2026-11-17: clicking the analysis tab's own tab reset it to the folder listing, other tabs could not be visited without losing the analysis, and Delete (key or menu) on a tree row seemed to do nothing. As in Explorer, clicking the tab on screen changes nothing. Switching to another tab (or opening, closing or moving other tabs) keeps the analysis with its tab: its measurement continues in the background, folder sizing waits for it, and returning shows the same rows, expansion, selection and scroll without measuring again. Closing the tab ends it. Changes made while the tab is in the background are picked up by F5. Deleting a row through Pathweft (Delete, Shift+Delete, the menu) removes it and its size, files and folders from every folder above it at once, selects the row that moved into its place, then re-measures that branch quietly. Verify with the real tab buttons and context-menu Delete on an owned fixture. |
| ARCHIVE-13 | Owner direction 2026-11-18 (with S20): "the new Compress... has no icon" and "remove Nanazip from the extended context menu since all its features should already be supported by Compress...". Every command in the Archive group, on disk and inside archives, carries an icon in Pathweft's own command style. Before NanaZip leaves Pathweft's menu, the Archive group covers what NanaZip's menu offers for a selection: on an archive file on disk, Open archive (browses into it), Extract files... (choose the destination folder), Extract here, Extract to "<name>\" and Test archive; on any selection, Compress and email (ZIP or 7z, then the default MAPI mail client's new message with the archive attached, as NanaZip does) and a Checksum submenu with CRC-32, CRC-64, MD5, SHA-1, SHA-256, SHA-384, SHA-512, SHA3-256, XXH64 and XXH3-64, plus all of them at once (a value copied to the clipboard is still compared). Extraction runs as a Transfers job with the archive's password, conflict choices, verification and cancellation of copying archive entries out; Test archive reads every entry and reports what fails its stored check. Pathweft's own menus (More actions) then leave out NanaZip's packaged command; Windows' own menu (Ctrl+right-click) and Explorer are unchanged. NanaZip's long tail of hashers (GOST, Whirlpool, EDON-R and others) is not part of Pathweft. Verify through the real menu on owned fixtures: each extract choice with a password-protected archive, Test archive on a good and a corrupted archive, every checksum against NanaZipC on the same file, Compress and email up to the MAPI call (no message is sent), and NanaZip absent from Pathweft's menu while installed. |
| ARCHIVE-14 | Owner direction 2026-11-18: Compress... "is too long". The dialog uses two columns as 7-Zip's Add to archive does: the archive path across the top, the format, level, method, dictionary, word, solid block, threads and volumes on the left, encryption and options on the right, and Cancel/Compress at the bottom, with no scrolling at 100% and 150% in every theme. Behaviour, remembered settings and refusals are those of ARCHIVE-12. |
| ARCHIVE-16 | Ctrl+C in an archive unpacks nothing (owner, 2026-12-23): files are unpacked at the paste, never for a program that only watches the clipboard. |

### Selected-folder content indexing (S19)

Planned after S21 and before S22 (owner order 2026-11-16: S49 -> S20 -> S21 -> S19); NOT STARTED. Because S21 now comes first, S19 also adds content queries to S21's saved searches (BROWSE-03's content-query part). Everything remains the
filename/path engine. Content indexing is opt-in for selected folders and is a
separate capability. This planning request does not authorize extracting user
documents, hydrating cloud files, starting indexers or installing components.

| ID | Requirement and acceptance |
| --- | --- |
| CONTENT-01 | Add a directly accessible toolbar control to enable/disable content indexing for the current folder and descendants, with discoverable scope/progress and explicit supported-format coverage. A small magnifier badge at the file icon corner means extraction/index publication succeeded and the file is current under the qualified change-detection contract. Pending, changed, unsupported, failed and unavailable observations must not falsely show successful current indexing; explain state through accessible text/tooltips. Disabling removes that scope's indexed data without modifying source files; preserve files still included by another selected scope. |
| CONTENT-02 | Use existing bundled source-built Craft cores through owned extraction boundaries where actual text extraction is qualified, and direct streaming readers for plain text, Markdown, JSON/JSONL and other individually supported text types. Derive advertised support from verified extractors, not file extensions or successful preview rendering alone. Preserve native page/sheet/slide/paragraph locations where physical line numbers do not apply; retain line numbers and suitable offsets for text. Distinguish searchable strings/tokenization from any proposed Strings executable; no external Strings dependency or particular extractor is assumed qualified. Preserve originals and existing macro/script/network isolation. |
| CONTENT-03 | Retain a compact searchable strings/terms index with file identity/path, source metadata and arrays of matching source locations; do not retain full extracted document text or require offline snippets. Offline searches may return indexed file/location matches; obtain surrounding text from the original only when requested/available. Qualify SQLite FTS5 contentless storage as the leading candidate, including actual runtime support, terms/literal/phrase/Unicode behavior and location mapping; use measured corpus evidence before selecting another engine. Keep the rebuildable index in Pathweft's configured data/cache location under the existing storage policy, with bounded memory and no corpus-wide in-memory text copy. |
| CONTENT-04 | Once implementation is authorized, initial indexing reads the selected supported files and may fetch their content through the existing cloud provider. Indexed originals need not remain locally available: do not pin them offline, delete cloud/source files or force cache eviction. Periodically reconcile selected folders and incrementally re-extract only new/changed files; combine timestamp and size with stable provider revision/identity where available, qualifying providers with unreliable metadata. Handle renames/deletions, disconnected roots, in-flight writes, missed notifications and restart catch-up without classifying unavailable files as deleted. Metadata equality is a change-detection heuristic, not proof of byte identity. Keep prior failed-refresh results explicitly stale and publish only complete valid replacements. |
| CONTENT-05 | Expose content search through Pathweft's existing browsing/search workflow with clear selected-root coverage, freshness and filename-versus-content semantics. Return original file identity and matching line/page/sheet/cell/slide/paragraph locations; navigate via the appropriate original-file viewer/open boundary where supported. A cached index can answer while its source is offline, but never claim the original is accessible or the result is freshly verified. Do not silently hydrate files merely to draw result rows. |
| CONTENT-06 | Qualify a real folder-toggle -> extraction -> persisted strings/location index -> query -> original-location workflow, including current badges, changed/deleted/renamed files, mixed supported/unsupported formats, large/actively appended JSONL, extraction failure, offline/cloud-cache independence and restart recovery. Measure index size, query/update latency and peak/idle CPU/memory on representative corpora; establish concrete resource budgets and bounded background ownership before acceptance. Verify settings scope, overlapping roots, disable/purge, cancellation/app-exit cleanup, themes/scaling and source preservation. S19 owns normal release, independent retrieval and applicable installed verification after implementation is separately authorized. |

Owner decisions 2026-11-19 (spec 1.44; supersedes the 1.43 split and store bullets, which read the owner's
storage answer as choosing who owns the store, a reading he corrected: "I selected were the information would be
stored but not how", and "I understand that this index is also Pathweft"). Owner's words, relayed by the index
service thread: "S19 should move the installer and its dependencies inside ... "C:\Program Files\Pathweft\services\file_index\"
in case I add more features in the future ... Once that is corrected, the database with the file paths and the file
contents should be stored together. For speed C: makes more sense if we can keep, as per our design, the contents
index under control."
- **Install location (S19a).** The index service ships and is registered in place from `{app}\services\file_index\`
  (the `services` folder is for future Pathweft services). When its files change (CORE-42), Setup stops the service
  before replacing them and `install` starts it again; an earlier registration in `%ProgramFiles%\PathweftIndex` is moved there and that copy
  removed; `{app}\index` is deleted on update. The service name and pipe (`PathweftIndex`) are unchanged.
- **Store (S19b).** The terms/locations index (CONTENT-03) is stored with the file-path index, owned and queried by
  the index service on C: (its ProgramData folder, SYSTEM/Administrators only), and kept under control: only the
  selected scopes, terms and location arrays, no extracted text, its size reported in status and Settings. `content:`
  is evaluated in the same service query as name, path and date filters, for every client; content hits are
  filtered by the caller's read access. This replaces CONTENT-03's "Pathweft's configured data/cache location".
- **Split by where it runs.** Service: change tracking, per-scope queue and staleness, the store and content
  queries. Pathweft (as the user): the extraction worker, which reads (and hydrates) files and pushes terms with
  locations to the service; the scope toggle, badges, Settings and results UI.
- **Cloud folders.** Google Drive (H:, J:) and Tresorit (T:) folders can be content-indexed when the owner enables them; the first read fetches each file through the provider (CONTENT-04). The service still never reads contents.
- **Extraction.** An on-demand worker mode of Pathweft.exe (like the Office preview worker), below-normal priority, in a job with a memory cap, per-file timeout; it exits when its queue is empty. Text readers for plain text, Markdown, JSON/JSONL, CSV/TSV, logs and source code; the Craft cores' qualified text extraction (the Office worker's `extract` action) for Word, Excel, PowerPoint and PDF formats.
- **Query.** A `content:` term in the address search (words, prefixes with `*`, "phrases"). Other terms keep their filename/path meaning, in the same service query. Results show the matching locations (line, page, sheet, slide, paragraph).
- **Protocol (S19b, index-service IDX-15..19, PROTOCOL.md "Version 2").** The service reports `protocol` 2 in `status`; Pathweft shows the content feature (toolbar button, Settings section) only then, so a version-1 service hides it. Ops: `content_scope_add`/`content_scope_remove`/`content_scopes`; `content_next` (leases of 10 minutes), `content_put` (chunks of at most 64 KiB, at most 64 MiB of text per file; current only when the read stamp, the stamp after reading and the file's present size and modified time all agree), `content_fail` (failed or unsupported); `content_state` for a folder's children; `content_status` (per-scope counts, store size, files waiting); `query` with `locations: N`. Text locations are `{"line","column","offset"}` (from 1, byte offset); Craft locations keep their page/sheet/cell/slide/paragraph fields with `"engine":1` (counted from 0). Moves are matched by the service (extension, size and modified time, a unique match); there is no file-reference column.
- **Toggle and results (Pathweft, S19b).** Index contents on the command bar indexes the folder shown and its subfolders; on an indexed folder it stops (no confirmation: only index data is removed, never files); inside an indexed folder it is disabled and names the covering folder. Search results for a `content:` query show up to 5 match locations; a text file's context menu offers Open at line for each matching line (the built-in editor), other formats open normally.
- Post-S19 options from the draft, not S19 requirements: SHA-256 dedup of extracted documents, the shared hash cache, `dupe:`.

No implementation criterion is satisfied yet. Extractor APIs, search granularity,
provider metadata reliability and resource budgets remain to qualify in this scope.
There are no tracked deferrals. No system-wide index or search-service change is
authorized by registration of this stage.

### Integrated PowerToys file tools (S20)

Released in 1.1.76 (COMPLETE). Scope is the seven capabilities
accepted in the brainstorming discussion, with New+ last in implementation
priority. This registration does not activate implementation or any live action.
Use the [PowerToys source](https://github.com/microsoft/PowerToys/tree/main/src/modules)
as a donor, not a separately installed product or a promise of drop-in libraries.

| ID | Requirement and acceptance |
| --- | --- |
| TOOLS-01 | Upgrade the existing batch-rename workflow using selected PowerRename source for regex/literal replacement, case conversion, configurable numbering and date substitutions. Keep current pattern workflows compatible, preview old/new names and invalid/colliding results before applying, and integrate actual rename execution, failure handling and Undo with Pathweft's existing owner. Qualify cancellation, name cycles/case-only changes and representative Unicode/path cases without silently substituting the donor's independent undo/settings ownership. |
| TOOLS-02 | Integrate File Locksmith's process/file-use discovery into selected-file/folder context actions and relevant failed transfer/delete details. Show accessible process identity and affected paths, explicit access/privilege limitations, refresh/cancellation and actionable diagnostics. Qualification must identify a real controlled file holder and its release. Process termination, forced handle closure and automatic elevation are not included in the accepted discovery scope. |
| TOOLS-03 | Integrate Image Resizer as a selected-image batch action with size presets/custom dimensions, proportional fit/fill/stretch choices, quality and explicit output destination/naming. Preserve originals by default; replacement must be an explicit choice using existing conflict/operation handling. Qualify actual dimensions/output decoding, orientation, metadata options, errors/cancellation and source preservation on advertised formats. |
| TOOLS-04 | Integrate Text Extractor/OCR into image previews, including selection of a preview region and explicit text-copy action. Qualify supported input conversion, region coordinates/scaling and actual language availability; clearly report missing Windows OCR capabilities/language packs instead of installing them silently or claiming bundled language coverage. OCR output is recognized text, not guaranteed exact transcription. Keep broader automatic OCR indexing outside S19's already defined extractor coverage unless separately requested. |
| TOOLS-05 | Integrate Registry Preview parsing/presentation for selected .reg files as a structured key/value tree in the existing preview hosts, with source-text access and useful invalid-content errors. Preserve file contents and preview isolation; registry import/write and changing the default .reg association are outside this preview scope. Qualify actual supported syntax, large/malformed input, selection replacement and PiP/Windowed lifecycle. |
| TOOLS-06 | Integrate the deterministic Advanced Paste subset as explicit Paste as file actions for clipboard text, HTML and images, producing .txt/.html/.png files in the current writable folder. Qualify actual native clipboard formats, destination naming/conflicts, repeat invocation, clipboard preservation and Undo; preserve existing file Copy/Cut/Paste behavior. AI providers, model installation, media transcoding, global clipboard hooks/history and automatic clipboard transformation are outside this scope. |
| TOOLS-07 | Add lower-priority New+ file/folder templates to existing New File/New Folder workflows, including a configurable template directory, folder structures and supported filename variables. Qualify template discovery, actual creation/rename selection, conflicts, failure/cancellation and Undo without launching template content or changing Explorer's New menu. Reuse Pathweft storage policy and do not require PowerToys settings or template locations. Lower priority is execution order, not a deferral or omission from S20 acceptance. |
| TOOLS-08 | Pin exact donor source/dependency revisions and retain required notices/distribution materials. Inspect each module's actual build/runtime coupling before extraction: existing PowerRename static-library separation does not establish a standalone supported ABI. Use focused bundled native DLLs or managed assemblies as appropriate and existing owned workers where needed; keep one Pathweft settings, selection, command and operation owner. No standalone PowerToys installation, runner, shell-extension registration, telemetry infrastructure, global hooks or endpoint/MCP dependency. Do not introduce a generalized plugin framework. Preserve current theme/proportions, contextual eligibility, accessible names and source/clipboard data. |
| TOOLS-10 | Owner direction 2026-11-18: "make stylized consistent design for all the new features". Every S20 command, dialog, preview and result uses Pathweft's existing look: its command icons and glyph style in menus, the auxiliary window chrome, fields, actions and margins of the existing dialogs (Compress..., Rename all...), the preview hosts' themes, and the same dark, light and original themes at 100% and 150%. No PowerToys or WinUI styling is carried over. Verify each new surface's rendering in every theme at both scales alongside its workflow checks. |
| TOOLS-11 | Owner report 2026-11-19 ("it doesn't feel native... the folder has that under More actions > PowerRename"; "the menus are wired at the file level but not at the folder level"): a folder's background menu offers the integrated tools for the folder itself, in Tools: Rename all… (everything the folder shows, through the TOOLS-01 dialog, Undo and failure handling), Resize images… (the pictures it holds) and What's using this? (the folder). PowerToys' own PowerRename, File Locksmith and Image Resizer entries are left out of every Pathweft menu, as NanaZip's are, so each tool is offered once under Pathweft's name. Verify the background menu's entries and icons, the absence of the PowerToys entries on the file, folder and background menus with PowerToys installed, and Explorer parity otherwise unchanged. |
| TOOLS-09 | Verify all seven complete integrated workflows against actual borrowed implementations, including applicable file/clipboard/Windows boundaries, errors, cancellation, Undo, preview replacement/host transitions and app-exit cleanup. Record exact supported scope and measure added package size, invocation latency and idle/peak resources before making footprint/performance claims. No capability is accepted solely from an upstream feature list or isolated library test. S20 owns normal final release, corresponding sources/notices, independent retrieval and applicable installed verification once implementation is separately authorized. No per-tool intermediate release. |

Initial source review: [PowerRename](https://github.com/microsoft/PowerToys/tree/main/src/modules/powerrename),
[File Locksmith](https://github.com/microsoft/PowerToys/tree/main/src/modules/FileLocksmith),
[Image Resizer](https://github.com/microsoft/PowerToys/tree/main/src/modules/imageresizer),
[OCR](https://github.com/microsoft/PowerToys/tree/main/src/modules/PowerOCR),
[Registry Preview](https://github.com/microsoft/PowerToys/tree/main/src/modules/registrypreview),
[Advanced Paste](https://github.com/microsoft/PowerToys/tree/main/src/modules/AdvancedPaste),
[New+](https://github.com/microsoft/PowerToys/tree/main/src/modules/NewPlus),
and [license](https://github.com/microsoft/PowerToys/blob/main/LICENSE).
These main-branch links are research pointers, not adopted pins. No implementation
criterion has passed; module extraction, runtime compatibility and resource costs
remain unqualified. No tracked deferral or ACTIVE stage is introduced.

### Details columns, file hashes and Copy details (S50)

Owner requests 2026-11-18, authorized for the release after 1.1.76 and ahead of S21:
"I would like to be able add more columns to the disk view like the modified date";
"When I right click in the column header I just get usual folder context menu instead
of a table customization menu"; "I also requested to be able to render the file hashes,
at least the CRC32 for sure"; HashTab-like hashes as columns; "a hash resolution cache
per file"; hash and attribute entries under Copy details shown as `Copy <name>`, and a
`Copy...` popup to choose among all available properties and the output format. Agreed
design: the column is the hashing switch, column sets are kept per view kind, only
on-screen tabs hash, and one cache and queue serve the whole app.

| ID | Requirement and acceptance |
| --- | --- |
| COLS-01 | Right-clicking a column header in Details (folders, search results, archives and the space analyzer) opens Pathweft's column menu, never the folder's context menu: Size column to fit, Size all columns to fit, then checkable columns with Name fixed, then More... . Keyboard and accessible names as other Pathweft menus. |
| COLS-02 | Common columns: Date modified, Type, Size, Date created, Date accessed, Attributes, Version, Owner and the hash columns. More... opens a two-column Pathweft dialog listing every Windows property column (property system descriptions, grouped, searchable) to add or remove, as Explorer's Choose Details. Values come from the shell property store without opening file content beyond what the property handler reads. |
| COLS-03 | Chosen columns, order and widths are remembered per view kind (folders, archives, search, space analyzer, This PC), as Explorer keeps one layout per folder type, and apply at once to every open tab of that kind. A column that no row can fill stays shown when the owner chose it. |
| COLS-04 | The space analyzer offers the same column menu, with Date modified, Date created, Type, Version, file and folder counts and hashes beside Space used; its rows keep SPACE-02 ordering and progressive totals. |
| HASH-01 | Hash columns use the Checksum algorithms (CRC-32, CRC-64, MD5, SHA-1, SHA-256, SHA-384, SHA-512, SHA3-256 where Windows has it, XXH64, XXH3-64), chosen from a Hashes submenu of the column menu, with an upper/lower case option. Inside archives CRC-32 comes from the stored values without reading data. |
| HASH-02 | Each file is read once for all chosen hashes. Only tabs on screen hash: the active tab first, its visible rows first, then the rest of its folder; background tabs read nothing and show cached values. One low-priority app-wide queue reads one file at a time per physical disk. Leaving a folder or removing the column stops its work. |
| HASH-03 | Automatic hashing skips files above a configurable size (default 256 MB, the cell offers Hash), cloud placeholders (never hydrated; shown as online-only) and network locations; the user can still hash them explicitly. |
| HASH-04 | A persistent cache in Pathweft's data folder keyed by volume serial, file ID, size and last write time holds every computed hash of a file; a changed size or time recomputes, a rename or move on the volume keeps it. It is capped (default 100 MB, least recently used pruned first), never writes into files or alternate streams, shows its size in Settings with Clear, and is shared with the Checksum command. |
| COPY-01 | Copy details lists Copy path, Copy name, then `Copy <column>` for each column shown in that view (for example Copy size, Copy date modified, Copy CRC-32, Copy SHA-1), then Copy... . One file copies the value; several copy one line per file (hashes as `hash *name`). A hash not yet computed is computed through the transfer popup, then copied. Same in archives and the space analyzer. |
| COPY-02 | Copy... opens a two-column Pathweft dialog: left, every available property grouped (basic, hashes, version, media, document and the Windows property list) with search and check boxes, starting from the visible columns; right, the output format (Name: value blocks, values per line, tab-separated, CSV, JSON, Markdown table, checksum file), header row, relative or full paths, hash case, and a live preview of the first files. Copy writes the clipboard; choices are remembered. |
| COLS-05 | TOOLS-10 design applies: Pathweft glyphs, dialog chrome and themes (dark, light, original at 100% and 150%). Verify the header menu routing, column persistence across tabs, More... and Copy... renders, hashing order and per-disk queue, cache hits without reads (file-read counts), size and placeholder limits, archive CRC, Copy details entries and every Copy... format on owned fixtures, then one normal release. |
| COLS-06 | Owner, 2026-12-03, on 1.1.138, with two screenshots: a folder listed at "14:12" whose files inside were changed at 15:48 ("14:12 childs ... 15:48"). A folder's date is the latest change inside it. Its Date modified, its age badge, its date group, sorting by Date modified, its tooltip and the "Latest change" card show the newest of the folder's own date and the modified dates of everything below it, at any depth, wherever the index service covers the folder; elsewhere the folder's own date as before. The index service keeps that newest change for every folder as it keeps the folder's total size: maintained as changes arrive, never by walking the folder, and answered with the folder sizes Pathweft already asks for (folder_sizes gains "newest"). A date more than a day in the future does not count. The folder's own date stays what caches and Windows use. Acceptance: in a folder whose subfolder's own date is older than a file changed inside it, the subfolder's row, age badge and the Latest change card show the file's time; index unit tests for the newest change on add, change, move and load. |
| COLS-07 | Owner, 2026-12-03: "I was considering if we could add a "content" column that shows something like "# {folder icon} | # {file icon}" in the folder row and use the magic headers detection to show the content type in the files. For example, this would help detect nested empty folder trees, of exe files with html in its content"; "I am thinking that the indexing service can handle the header analysis"; "for the folder content, we need a way to indicate that some of the files may be admin protected. I want to avoid reporting an empty branch just because the base user cannot see them." A Content column, offered for folders and search results. A folder row shows the number of folders and of files below it at any depth, with the folder and file glyphs. The index service keeps both counts for every folder as it keeps the folder's size: maintained as changes arrive, never by walking the folder, and answered with the folder sizes (folder_sizes gains files, dirs, hidden_files and hidden_dirs). Counts include everything; the hidden counts are what lies under folders the asking user cannot list, and a folder with any shows a shield with "N folders and M files need administrator access". A folder tree with no files at any depth is marked empty only when its total, including what the user cannot see, has no files. Outside the index the counts are measured on disk as the sizes are. A file row shows its content kind from the file's first 512 bytes (magic signatures: programs, archives, documents, images, audio, video, fonts, databases, shortcuts; then text kinds such as HTML, XML, JSON, script and plain text; empty files), and marks in a warning colour a known extension whose content is of another kind (for example a .exe holding HTML), with the detected and expected kinds in its tooltip. The index service reads the headers of indexed NTFS files in the background, at low priority and throttled, keeps the kind with the file until its size or date changes, and answers file_kinds for paths the caller may list; files it has not read are read on demand in the caller's identity, briefly, and the rest follow. Cloud placeholders and offline files are never recalled. The index query language gains magic:<kind> and mismatch:. Acceptance: index unit tests for the counts on add, remove, move and load, hidden counts under a folder the caller cannot list, header detection of each kind and the extension mismatch, and the query filters; in Pathweft a folder row shows its counts, an empty tree is marked, and an .exe holding HTML is flagged. |
| TABS-08 | Owner request 2026-11-18 ("can we add to the tabs the duplicate context menu, and change the plus behavior to open pointing to `This PC`"): a tab's right-click menu starts with Duplicate, which opens a second, unpinned tab at the same location beside it and makes it active; the + button and Ctrl+T open a new tab at This PC instead of a copy of the current folder (Explorer's new tab also starts at a fixed place). Callers that open a tab for a known folder (Open in new tab, middle click, reopen closed tab, Show in folder) still go straight there. Verify Duplicate's location, position, pin state and activation, and + / Ctrl+T at This PC. |
| TABS-09 | Owner request 2026-11-27 ("Can we move the open new tab to always be at the right of the last tab instead of floting in the header?"): the new-tab + sits right after the last tab, on the last tab's row, whether the tabs fit in one row or wrap into several; the room it needs is still kept, so it never covers a tab or the window buttons. Acceptance: the preview check opens enough tabs to wrap and the + is at the last tab's right edge on its row, with one row and with several. |

### Browsing productivity and smart destinations (S21)

ACTIVE since 2026-11-19 (owner: "You may start with S21"); after S20, before S19. The user registered the Linux
comparison's suggested features and the agreed browser-style address dropdown
as one future stage. This extends existing browsing rather than replacing its
working commands or importing a whole donor application. Scope registration
does not activate implementation or authorize changes to source/user/remote data.

| ID | Requirement and acceptance |
| --- | --- |
| BROWSE-01 | Extend the existing address field and suggestion popup with recent folders, pinned folders, already-open tabs, saved searches and filesystem path completions. Match folder names and full paths without requiring an absolute prefix, highlight matches and identify each result type with its icon/action and location. Rank strong matches first and then recency, deduplicate equivalent destinations without losing a distinct switch-to-tab action, and show recent destinations when the focused field is empty. Reuse existing history/pins/tab state; cached suggestions must not trigger recursive disk scans or cloud hydration on every keystroke. Preserve explicit filesystem completion as a supplement when a path is being entered; qualify matching/ranking against representative Unicode/UNC/archive inputs. |
| BROWSE-02 | Preserve keyboard/mouse behavior for the unified dropdown: Up/Down selects, Tab completes an applicable path, Enter activates the selected destination/tab/query and Escape dismisses suggestions without discarding the draft. A history-row remove control removes only that history entry, never source files, pins or open tabs; integrate clear-history/privacy behavior consistently. Background listing/sizing/search completions and popup interaction must not overwrite typed text, caret, selection or focus; obsolete work cannot replace current suggestions. Qualify actual editing, selection, navigation/tab activation, history removal, restart persistence, keyboard accessibility and light/dark/scaled layouts. |
| BROWSE-03 | Add named saved searches/smart destinations with persisted query, scope and relevant match options, reachable from the existing sidebar/address suggestions. Opening reruns the query against its qualified engine instead of storing a frozen result list. Support editing/renaming/removing the saved query without deleting files. Preserve Everything filename/path semantics and separately identify S19 content searches, selected-root coverage and unavailable/offline sources; content-query support depends on S19's verified capability. Qualify actual save -> restart -> reopen -> changed results and option/scope round trips. |
| BROWSE-04 | Add a user-configurable context-action editor backed by a documented configuration file, reusing Pathweft's configuration approach where appropriate. Actions specify name, icon, optional submenu, executable/arguments and applicability by file type and selection count, with explicit selected-path/current-folder placeholders. Qualify correct argument boundaries for spaces/Unicode/metacharacters, multiple selections, working directory, command errors and owned process lifecycle. Actions run only on explicit invocation; configuration is not automatic execution or a second folder-route registry owner. Integrate actions into the existing command/menu eligibility and presentation without a general-purpose plugin framework. |
| BROWSE-05 | Extend current folder-specific sorting/date grouping into complete per-folder view profiles: view mode, displayed columns/order/widths, grouping, folder-first/hidden visibility and preview preferences. Provide explicit current-folder, descendant and default application semantics, preserving unconfigured folders and user-selected global defaults. Resolve inheritance/reset behavior before implementation; do not let a saved profile silently change unrelated folders or unexpectedly persist temporary disk-analysis mode. Qualify navigation/restart, two-pane/tab independence, defaults/descendants, dynamic empty columns and exact restoration of existing modes. |
| BROWSE-06 | Extend the immediate-entry metadata comparison into recursive folder comparison with optional content comparison and a reviewed synchronization plan. Show proposed copy/replacement/deletion directions and conflicts before mutation, let users exclude/change operations, and distinguish metadata matches from verified content equality. Reuse existing transfer/conflict/Undo ownership and preserve newer destinations and source data under explicit choices; synchronization is manual and reviewed, not an unrequested background mirroring service. Qualify nested differences, equal-size changed content, conflicts, cancellation/partial failure, existing link traversal policy and actual applied outcomes on controlled fixtures. |
| BROWSE-07 | Add file/folder tags, ratings and comments with readable editing/display and filtering/search integration where qualified. Select and document metadata storage/identity behavior before implementation, including moves/renames, disconnected/cloud roots, unsupported filesystems and cross-machine portability. Do not claim universal provider synchronization or silently write alternate streams/sidecars into user content. Qualify actual persistence, mutation/restart, search and unavailable/stale cases under the selected explicit storage contract. |
| BROWSE-08 | Add an optional embedded terminal panel synchronized with the active local folder, including terminal directory changes navigating the browser when supported. Preserve the existing external-terminal shortcut and keep terminal sessions/processes owned across pane/tab switches, hide/close and application exit. Qualify actual terminal hosting, shell directory-change signals, quoting and feedback-loop prevention; display unsupported remote/archive contexts honestly. Do not substitute command injection or inferred prompt text for a qualified directory synchronization contract. |
| BROWSE-09 | Add direct saved SSH/SFTP and WebDAV connections within normal browsing, complementing existing UNC/mapped drives. Qualify protocol/library coverage, authentication/credential storage, SSH host identity/TLS validation, remote path/metadata semantics, listing/preview/transfers and cancellation/disconnection/recovery before advertising support. Preserve existing transfer/source-conflict handling and provider permission boundaries; do not pretend remote items have local paths or local Undo guarantees. Use controlled endpoints for mutation acceptance, never user servers as disposable fixtures. No FTP/NFS expansion is implied by the comparison examples. |
| BROWSE-10 | Add an explicitly invoked temporary live filter of entries in the current listing, distinct from recursive Everything search. Keep the unified address/search design; no permanently added second search bar. Make scope/state clear, retain hidden-file policy, and restore the unfiltered listing/selection appropriately when dismissed. Qualify typing/keyboard/cancellation, navigation, active background refresh and interaction with search/archive/analysis modes without silently changing recursive search semantics. |
| BROWSE-11 | Add contextual symbolic-link, hard-link and directory-junction creation with target inspection and honest type/eligibility, separate from existing .lnk shortcuts. Qualify actual Windows/filesystem/privilege/volume support, relative versus absolute targets, conflicts and broken links. Preserve existing non-following traversal/deletion policies; removing a link must not remove its target. Reuse current operation/Undo ownership where applicable and clearly report unsupported combinations instead of substituting copied contents or .lnk files. |
| BROWSE-12 | Verify every complete registered workflow through its real UI/state/filesystem/terminal/protocol boundaries, including coexistence with S19/S20, errors/cancellation, restart/privacy, source preservation and app-exit cleanup. Inspect any donor's actual code, dependency/license/runtime fit and retain exact adopted pins/notices; Linux feature parity does not imply importing KDE/GNOME runtime infrastructure. Establish measured resource budgets for suggestions, metadata, remote and terminal work; no unbounded corpus/connection polling or performance claims from feature lists. S21 owns one normal final release, corresponding source/notices, independent retrieval and applicable installed verification after implementation is separately authorized. No per-feature intermediate release. |

#### S21 design decisions (2026-11-19, owner start "You may start with S21")

- **BROWSE-01/02 sources.** One suggestion list fed by the open tabs of both panes
  (switch-to-tab action), every Quick access list (pinned), `RecentFolders`,
  saved searches and the existing filesystem completion. Matching is
  case-insensitive on the folder name and the full path, no absolute prefix
  needed; rank: name prefix, name substring, path substring, then kind order
  (tab, pinned, saved search, recent, completion) and recency. Equal paths
  collapse into one row, except that an open tab keeps its own switch row. An
  empty focused field lists recent destinations. Only completion touches the
  disk (one directory listing per typed parent, as today); every other source
  is in memory. A recent row has a remove button that removes only that history
  entry; Settings > Privacy gets Clear history. Results of an older keystroke
  never replace newer ones and never touch the draft, caret or focus.
- **BROWSE-03 storage.** `saved-searches.json` in Pathweft's data folder: name,
  query, scope folder (or This PC), match options. A Saved searches sidebar
  section and the address suggestions open one by rerunning it through the
  normal pane search. Rename, edit and remove change only that entry. Content
  queries arrive with S19; until then a saved search is a filename/path query.
- **BROWSE-04 actions.** `actions.json` in the data folder, documented in
  docs/CUSTOM-ACTIONS.md, edited in Settings > Actions. Fields: name, Fluent
  glyph, submenu, executable, arguments, working folder, file patterns,
  applies to files/folders, selection count (one, several, any). Placeholders:
  `%f` first selected path, `%F` every selected path, `%n`/`%N` names, `%d`
  current folder; each expands to one argument quoted by the Windows
  command-line rules. Actions appear in Pathweft's menu under Actions; they run
  only when clicked; a start failure is shown, the process is not owned past
  its start (as Open with).
- **BROWSE-05 profiles.** A folder profile holds view mode, shown columns with
  order and widths, sort, date grouping, folders first and hidden files. View >
  Folder view: Save for this folder, Save for this folder and its subfolders,
  Reset. The nearest saved ancestor that applies to subfolders, or the folder's
  own profile, wins; otherwise the user's current defaults apply. Existing
  per-folder sorts and date groups become profiles. Space analysis and search
  results are never saved into a profile; each pane and tab applies profiles on
  its own.
- **BROWSE-06 sync.** Compare with other pane gains Compare subfolders and
  Compare contents (xxHash3 through the hash cache). The result window lists
  each difference with a direction (copy left->right, right->left, delete,
  skip); conflicts (both changed or newer destination) default to skip. Apply
  runs through the normal transfer engine, deletions to the Recycle Bin, with
  Undo; nothing runs in the background.
- **BROWSE-07 storage.** A SQLite database in the data folder keyed by volume
  serial and NTFS/ReFS file ID (survives rename and move on the volume), with
  the path stored for display and for filesystems without stable IDs (FAT,
  network, cloud), where a rename loses the record. Nothing is written into
  files, alternate streams or sidecars. Tags, Rating and Comment are columns;
  the live filter (BROWSE-10) accepts `tag:`, `rating:` and `comment:`.
  Records whose file is gone are shown as stale in Settings and can be pruned.
- **BROWSE-08 terminal.** Windows Terminal's WPF control with ConPTY (donor
  inspected and pinned with notices before adoption), hosting the user's
  PowerShell 7 (falling back to Windows PowerShell) with shell integration:
  the prompt reports its folder with OSC 9;9 and prompt/command marks with OSC
  133. The browser follows a reported folder; the terminal follows the browser
  only while it sits at an empty prompt (Set-Location -LiteralPath). One
  session per pane, kept across tab switches and hide, ended on close or exit.
  Archive, search and remote folders show "not a local folder".
- **BROWSE-09 remote.** SFTP through SSH.NET (MIT); WebDAV through Pathweft's
  own PROPFIND/GET/PUT/MOVE/DELETE client on HttpClient. Saved connections in
  `connections.json`; passwords and key passphrases in Windows Credential
  Manager. SSH host keys: first connection shows the fingerprint and asks;
  a changed key is refused. TLS uses Windows validation with no bypass.
  Remote folders browse in a pane under `sftp://` and `webdav(s)://` addresses;
  preview and open download to a task temp copy; copy and move in both
  directions go through the transfer window with cancellation. No Undo and no
  local-path claims for remote items. Mutation tests use local rclone
  endpoints serving a disposable folder, never user servers.
- **BROWSE-10 filter.** Ctrl+Shift+F (and View > Filter) shows a filter chip in
  the address field: typing narrows the current listing by name (and the
  BROWSE-07 fields); Escape or leaving the folder restores the full listing
  and keeps the selection that is still visible. Hidden-file policy and
  background refresh keep applying; recursive search is unchanged.
- **BROWSE-11 links.** New > Link... creates a symbolic link (file or folder),
  hard link (file, same volume) or junction (folder, local volume) with an
  absolute or relative target; unavailable kinds are disabled with the reason
  (Developer Mode or administrator for symbolic links). Properties shows a
  link's kind and target, broken links are marked, and deleting a link never
  touches its target.
- **BROWSE-13 variable suggestions** (spec 1.60, S70; owner 2026-11-24: "what I
  miss is any autocomplete suggestions" after typing `%Lo`). Address text that
  starts with `%` and has no closing `%` or backslash lists, as Explorer does,
  the environment variables whose name starts with the typed text and whose
  value is an existing local folder, as `%NAME%` rows showing the folder. Enter
  or a click opens the folder; Tab writes `%NAME%\` so folder completion
  continues below it. Network values are not probed.
- **BROWSE-14 back and forward history** (spec 1.84, S92; owner 2026-11-30: "Can we add right click context menu to the back and forward explorer buttons to show the history of previous and next file paths?"). Right-clicking Back lists the tab's earlier folders, nearest first; right-clicking Forward lists its later folders, nearest first, as Explorer's Back and Forward do. Each row shows the folder's icon and name, with the folder it is in muted at the right and the full path as its tooltip. A click goes to that folder in one step: the folders passed over move to the other button's list, exactly as that many single clicks would. A middle click opens it in a new tab behind the current one. With no earlier (or later) folder nothing opens. Acceptance: debug build; source inspection of the step arithmetic against single Back and Forward; existing scenario passes; owner check after install.
- **BROWSE-15 Back and Forward enabled only with somewhere to go** (spec 1.89, S95; owner 2026-12-01: "I can confirm that the context menu works over the back button, but the forward button shouldn't be enabled when there is nothing to forward to"). Back is enabled only while the tab has an earlier folder and Forward only while it has a later one, as in Explorer; disabled, they are dimmed and neither a click, a right-click nor a middle click does anything. Acceptance: debug build; source inspection; existing scenario passes; owner check after install.
- **BROWSE-18 text field menus** (S237; owner 2026-12-23: "as soon as I right click to replace the text, the input text box gets invalidated"): every text field's right-click menu is Pathweft's own (Cut, Copy, Paste, Select all). Opening it keeps the address box and a rename open, with their text and selection.

Reference behaviors: [Dolphin filtering/saved searches](https://docs.kde.org/stable_kf6/en/dolphin/dolphin/quick-tips.html),
[Dolphin metadata/terminal panels](https://docs.kde.org/stable_kf6/en/dolphin/dolphin/panels.html),
[Dolphin folder profiles](https://docs.kde.org/stable_kf6/en/dolphin/dolphin/view-properties.html),
[Thunar custom actions/link examples](https://docs.xfce.org/xfce/thunar/custom-actions),
[GNOME remote browsing](https://help.gnome.org/gnome-help/nautilus-connect.html),
and [Krusader recursive synchronization](https://docs.kde.org/trunk_kf6/en/krusader/krusader/synchronizer.html).
The user's browser screenshot supplies the address-suggestion behavior reference,
not permission to import its browser profile/history or recreate its full UI.

No acceptance criterion is implemented or verified for S21. Metadata storage,
terminal hosting/synchronization, protocol libraries and donor suitability remain
ordinary design/qualification work, not asserted external blockers. No tracked
deferral or ACTIVE stage is introduced; S19 and S20 retain their own scope.

### Focused file workflow enhancements (S22)

Planned after S19 and before S6; NOT STARTED. The
user registered the Directory Opus assessment's useful additions, including its
lower-priority candidates. Favor direct implementation using existing tabs,
panes, operations, preview and settings owners. This is not whole-product parity,
a new scripting/plugin framework or a dependency on an installed Opus client.
This plan-only request does not activate implementation or uninstall Opus.

| ID | Requirement and acceptance |
| --- | --- |
| OPUS-01 | Add named project workspaces containing left/right tab sets and active folders/pane. Provide explicit add-to-current versus replace-current restoration, preserving current session/pinned-tab behavior and relevant S21 view-profile rules. Reuse existing settings/session owners rather than creating a separate window-management framework. Verify save, rename, remove, restart and restore with unavailable destinations and unsaved editor state handled through existing preservation contracts; removing a workspace never deletes its files. |
| OPUS-02 | Add explicit paired-folder roots and opt-in linked relative navigation between two panes or a designated tab pair. Navigating below one root resolves the counterpart below the other; missing counterparts are visibly explained without automatic folder creation, copy or synchronization. Define rebase/unlink and tab-close/navigation behavior, preserving independent use when unlinked. Qualify actual source/deployment-style navigation and missing/renamed destinations; S21 continues to own recursive comparison and reviewed file synchronization. |
| OPUS-03 | Extend ordinary browsing with inline expandable folders and reversible flat descendant views, with a Location column where needed. Reuse qualified disk-analysis tree/browsing components while keeping analysis mode distinct. Preserve actual source paths, existing hidden/link traversal policy, selection/focus, view restoration and bounded/cancellable enumeration. Nested selections must not duplicate transfer work; flat/tree copy choices must clearly distinguish preserving relative hierarchy from flattening and use existing conflict/operation ownership. Qualify navigation, refresh, nested actions and actual resulting files, not tree rendering alone. |
| OPUS-04 | Add named persistent file collections referencing items across directories without moving originals. Extend existing Drop bin concepts while preserving its temporary transfer workflow; collections are distinct from S21's live saved searches. Support adding/removing references, rename/remove of a collection, containing-folder navigation and existing explicit file actions. Clearly distinguish Remove from collection from Delete original. Define moved/missing/offline member behavior and verify restart persistence, multi-root actions and original-file preservation. |
| OPUS-05 | Add bounded persistent operation history showing actual result, time, source/destination and containing-folder actions, plus a usable list of currently eligible Undo actions. Reuse transfer/file-operation completion and Undo owners, retaining truthful partial/error/cancelled outcomes after cards close. A persisted log must not serialize executable delegates, replay operations automatically or imply safe undo after restart; preserve existing eligibility and qualify stale/conflicting destinations before any undo action. Verify completed/failed/cancelled jobs, restart history, retention/privacy and actual eligible Undo outcomes. |
| OPUS-06 | Add copying selected table rows/columns and exporting the current visible listing to CSV/TSV, with explicit column/header and current-view scope. Preserve displayed order/filtering and resolve actual nested/virtual paths consistently. Qualify escaping of delimiters, quotes, line breaks and Unicode and round-trip the exported values; preserve clipboard ownership and do not read file contents, hydrate sources or start recursive scans merely to export displayed metadata. A general printing subsystem is outside this requirement. |
| OPUS-07 | Add lower-priority user-defined path aliases as stable named destinations integrated into S21 address suggestions. Define unambiguous syntax, validation and precedence with real paths, history, pins and saved searches; support rename/remove and restart persistence. Missing/offline targets must not redirect to another destination silently. Qualify expansion, completion, Unicode/UNC targets and preservation of address drafts/focus. Aliases change navigation references only, not source paths. |
| OPUS-08 | Add lower-priority image picking/marking in the preview with a collection-backed set and navigation through marked images. Keep marks separate from current file selection, S21 ratings and the preview pin/follow state. Qualify marking/unmarking, persistence, missing members, next/previous navigation and sidebar/PiP/Windowed host transitions without unexpected file moves/deletions or retained renderer resources. |
| OPUS-09 | Add lower-priority batch embedded-metadata editing and timestamp adjustment for explicitly qualified writable formats/properties. Integrate mixed-value presentation and reviewed apply/cancel with existing Properties/operation ownership and S21 metadata contracts. Establish a concrete supported format/property matrix before implementation; preserve unedited metadata, file content and existing filesystem/provider capabilities. Do not assume NTFS alternate streams are portable or write unsupported cloud metadata silently. Qualify actual write/reopen, unrelated-field preservation, unsupported/read-only sources, partial failure and cancellation; document available Undo/recovery honestly. |
| OPUS-10 | Verify all nine complete integrated workflows with actual UI/state/filesystem/clipboard/preview boundaries, errors/cancellation, restart/privacy and source preservation. Measure added package/idle/peak costs and bound collection/history/enumeration work. Public documentation establishes behavior references, not compatibility or binary reuse. Any unresolved question requiring REA must have a bounded objective, identified qualified artifact, retained evidence and matching runtime verification before adopting behavior/hooks. No Opus DLL reuse or installed-app dependency is qualified by this assessment. S22 owns one normal final release, corresponding source/notices, independent retrieval and applicable installed verification when implementation is separately authorized; no per-feature releases. |
| OPUS-09a | The OPUS-09 supported matrix (S58). Writing goes through the file's registered Windows property handler (SHGetPropertyStoreFromParsingName read-write, SetValue, Commit), never a format parser of Pathweft's own and never an alternate stream. Photos (.jpg .jpeg .jfif .tif .tiff): Title, Subject, Rating, Tags, Comments, Authors, Copyright, and Date taken among the dates. Music (.mp3 .flac .m4a .wma): Title, Contributing artists, Album, Album artist, Year, Track number, Genre, Rating, Comments. Video (.mp4 .m4v .wmv): Title, Contributing artists, Year, Genre, Rating, Tags, Comments. Documents (.docx .xlsx .pptx): Title, Subject, Tags, Authors, Comments. Each file is offered only those of its family that its handler reports writable (IPropertyStoreCapabilities). Dates: keep, set to a local time, or shift by a signed duration, for Modified, Created and photos' Date taken; Windows updates a written file's Modified as Explorer does unless the user keeps it. Folders, read-only files, online-only cloud placeholders (never opened, so never hydrated), remote, archive and virtual items, and other formats are listed as left alone. Mixed values show as "(multiple values)" and only edited fields are written; an emptied field removes the property. Review precedes any write; Apply runs file by file, Stop takes effect between files, a failed file is reported with its reason without affecting the others, and a file is written whole or not at all (no Commit after a failed property). Undo is one entry holding each changed file's earlier values and dates, kept in undo.json across restarts; a file changed again since is left alone, as for other Undo steps. At most 2,000 files per edit. Verified on copies of real files of every format in scratch: write and reopen, unrelated details, pixels, durations and Office parts preserved, read-only/unsupported/folder, a file held by another process, Stop, Undo from the saved history, and elapsed/peak cost. |

Priority follows the assessment: workspaces, paired navigation, expandable/flat
browsing, collections, operation history and listing export first; aliases,
image marking and batch metadata afterward. Lower priority does not remove any
registered requirement from S22 acceptance. Existing S20/S21 features remain
with their current owners and are not duplicate implementations in S22.

Owner decision 2026-11-20 (spec 1.46): S22 implements OPUS-01..08: workspaces,
paired navigation, expandable/flat browsing, collections, operation history and
listing export as its body, with aliases and image marking in the same stage.
OPUS-09 (batch embedded-metadata editing and timestamps) moves to its own stage,
S58, after S22 and before S6; S58 establishes its format/property matrix first.
OPUS-10's verification and single final release apply to OPUS-01..08 in S22 and,
separately, to OPUS-09 in S58. No requirement is removed.

Behavior references: [tab groups](https://docs.dopus.com/doku.php?id=preferences:preferences_categories:folder_tabs:groups),
[navigation lock](https://docs.dopus.com/doku.php?id=basic_concepts:the_lister:dual_display:navigation_lock),
[expandable folders](https://docs.dopus.com/doku.php?id=basic_concepts:expandable_folders),
[flat view](https://docs.dopus.com/doku.php?id=basic_concepts:flat_view),
[collections](https://docs.dopus.com/doku.php?id=basic_concepts:virtual_file_system:file_collections),
[operation history](https://docs.dopus.com/doku.php?id=file_operations:tracking_and_undoing_file_operations),
[listing export](https://docs.dopus.com/doku.php?id=additional_functionality:print_folder),
[aliases](https://docs.dopus.com/doku.php?id=basic_concepts:the_lister:navigation:aliases),
[image marking](https://docs.dopus.com/doku.php?id=additional_functionality:viewing_images:image_marking)
and [metadata editing](https://docs.dopus.com/doku.php?id=file_operations:editing_metadata).
These are reference documentation, not adopted source pins or runtime acceptance.

S22 (OPUS-01..08) is complete: implemented, verified and released in 1.1.86
(docs/verification/2026-11-20-release-1.1.86.md), with no blockers and no tracked
deferrals. Next is S59 (light updates, LIGHT-01..04), then S58 (OPUS-09 batch
metadata), S6 and S7.

### Light updates (S59)

Owner decision 2026-11-20 (spec 1.47): updates must not download the whole
installer again when only a few files changed. A typical release changes only
Pathweft's own files (about 30 MB of the 1.35 GB installation), while LibreOffice,
the Craft cores, F3D and mpv stay the same for many releases. S59 adds a light
update package and runs after S22, before S58. Bundling does not change: the full
installer still contains everything and stays the only package for new
installations. Portable copies keep their current update path.

| ID | Requirement and acceptance |
| --- | --- |
| LIGHT-01 | Each release also publishes `Pathweft-<version>-update.exe` when a previous published release exists. It is built from the difference between the earlier releases' release-manifest.json files and the new one (LIGHT-05: the previous release and the ones before it, about the last twenty): it contains every file that differs from the new release in any of them or is new, the list of files any of them shipped that the new release does not, and the new release-manifest.json, and it records each base version with the SHA-256 of its manifest, newest first (and the newest as its base, for earlier updaters). It is listed in SHA256SUMS.txt. Its name must not end in `setup.exe`, so earlier updaters, which pick the asset ending in setup.exe, keep downloading the full installer. |
| LIGHT-02 | The updater decides before downloading. It chooses the light package only when the installed version is one of the package's base versions (LIGHT-05), the installed release-manifest.json is that version's recorded manifest, and every file that manifest lists is present with its SHA-256. Anything else (a release older than the listed ones, a missing or changed file, no light package) means the full installer. The update dialog shows which package was chosen and its size; the file check shows progress and can be cancelled. |
| LIGHT-03 | The light package keeps the full update's behaviour: the same dialog, administrator consent, progress, closing and restarting Pathweft, stopping and restarting the index service when its files change, shell DLLs in use, the uninstall entry's version and a working uninstaller. Before changing anything it checks that every file it leaves alone already is the new release's file (LIGHT-05: whichever listed release installed it); on any difference it changes nothing and the updater downloads and runs the full installer in the same dialog. After applying, the installed files must match the new manifest exactly, otherwise the updater runs the full installer. |
| LIGHT-06 | Owner, 2026-12-23: "The last 2 updates have not used the light installer". They had, at 223 and 342 MB: every listed base adds what changed since it, so one release with new preview engines or a new LibreOffice made all later packages carry them. The normal package lists the newest releases only while its files take at most a quarter, or 64 MB, more than the previous release alone needs; the releases before them, twenty in all, get `Pathweft-<version>-update-older.exe` with its own description, which the updater reads when the normal one does not name the installed version. Verification: the light-update scenario; the choice for the released versions computed from their manifests (`-Plan`). |
| LIGHT-05 | Owner, 2026-12-03, on 1.1.137: "137 directly download 407 MB... I find the update logic a bit all over the place... even if the jump is  2 subversions, the modified files are likely still the same". The light update is not tied to the previous release only: it is built against the earlier releases (LIGHT-01) and an installation of any of them gets it (LIGHT-02), checked by content (LIGHT-03), so a skipped release still downloads only the changed files. Releases before the first updater with LIGHT-05 take the light path only from the newest base, as before. Verification: the installer harness builds a light update against two fixture releases and installs it over each, refuses it over a changed file it leaves alone, and the app's light-update scenario covers an installation of an older listed release and one of an unlisted release. (Revises LIGHT-01..04's single base; the harness's case of another release's file list is replaced by the changed-file case, because the installer now checks content, not the file list.) |
| LIGHT-04 | Verification: the release build checks that installing the base release and then the light package gives exactly the files of the new manifest. Update scenarios with the actual installer in the isolated per-user installer harness (`scripts/Invoke-UpdateProgressChecks.ps1`, its own test AppId) cover the light path from the base release, the refusal after a changed installed file and for another base, and the app's light-update scenario covers the choice, its reasons, a skipped release and a cancelled check. (Spec 1.48, 2026-11-21: wording revised from Windows Sandbox to that harness, which runs the same installer without a guest; no acceptance is removed.) The first release that contains the new updater is still fetched whole by earlier updaters; the owner's installed update to the release after it confirms the light path on his PC. |

### Tab-scoped Undo and Help coverage (owner requests 2026-11-21, carried in 1.1.87)

Owner requests 2026-11-21: "Can we make the undos adapt to the tab they are requested in?" (a tab on one
folder offered the Undo of a rename made in another), and "Are you updating the Help section to explain all
of the new features, what they are for, where to find them and how to use them?" (features since 1.1.82 had
no Help entries). Both ship in 1.1.87 with S59.

| ID | Requirement and acceptance |
| --- | --- |
| UNDO-01 | Ctrl+Z and a folder's right-click Undo item take back the latest Undo history entry that touched the active tab's folder: a step's item lies directly in that folder, or a moved item goes back into it (a rename, a new item, an arrival, a move out, a delete). Other folders' entries are not offered there: no Undo item appears and Ctrl+Z says nothing is to be undone in this folder, pointing to History → Operation history…, which still undoes any entry. A transfer card's Undo button is unchanged. The release self-test checks the folder matching (a rename's folder only; both folders of a move and not their parents; a delete's folder, a drive root included). |
| HELP-01 | Help (F1) has an entry for every user-facing feature released since 1.1.82 and for every one a stage adds from now on, in the same release: what it is for, where it is found and how it is used. In 1.1.87: Index contents and content: search (1.1.84); workspaces, linked panes, collections, path aliases, expandable folders, flat view, Copy as table and Export listing, operation history and image marks (1.1.86); light updates and tab-scoped Undo (1.1.87). |

### Network monitor (S106)

Owner request 2026-12-01/03: replace GlassWire (a subscription network monitor and
firewall front end) with a Pathweft feature, since everything it does is decided
locally, and give TailD a stable per-connection traffic source instead of GlassWire's
private database. The requirements NET-01..13 (stage NET1), the architecture, the API
contract and the later stages NET2 (opt-in firewall control), NET3 (TailD's Windows UI
as native panels) and NET4 (the Tailscale core as a service module) are in
[NETWORK-MONITOR.md](NETWORK-MONITOR.md), which is their authority; research and its
coverage limits are in [research/NETWORK-MONITOR-RESEARCH.md](research/NETWORK-MONITOR-RESEARCH.md).
Owner decisions carried by every NET stage: no third-party kernel driver; collection
in its own LocalSystem service module updated like the index service (CORE-42);
outbound traffic is never blocked by default; DNS is observed, never redirected;
connection-level rows for TailD's Control D correlation. NET-02 (a recorded live ETW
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

### Lifecycle, shell integration and final delivery

| ID | Requirement and acceptance |
| --- | --- |
| CORE-23 | Missing local folder tabs recover to the nearest confirmed existing ancestor on activation and restoration, retaining order/pins/selection identity and persisting the repaired path. Correct the tab/header/list state together; no old folder rows under a new tab identity. Preserve normal paths, existing archive tabs and access-denied/offline destinations without mistaking failed availability probes for deletion. Verify actual click, keyboard/external activation, multiple vanished levels, restored tabs and normal navigation, plus normal final release and independently retrieved package behavior. |
| CORE-55 | A rename that has to wait says so (owner, 2026-12-25: "it is ignoring me"; the drive held the renames for up to 84 s). Until it is done the row shows the new name dimmed and is not renamed again, and the status line names what waits for which drive; for a new folder or file the status line alone. A failure restores the old name and says why; Undo has one entry. Acceptance: a slow-drive check of each. |
| LIFE-01 | Own initialization, readiness, cancellation and cleanup through actual state/events. Do not copy fixed sleeps/retries or arbitrary timeout-driven synchronization from donors. Isolate unavoidable external timeouts at their boundary. Verify owned helper exit before scratch cleanup. |
| SHELL-01 | Folder/default-handler and Win+E integration is opt-in, reversible and verified. Investigate Directory Opus's native Explorer replacement behavior and replace the inherited timed hide/poll/close Explorer-window takeover for covered entry points with launch-boundary routing. Qualify normal folder/default and explore verbs, shortcuts, Win+E, and SHOpenFolderAndSelectItems-style folder-plus-selection requests, including applicable caller architectures and cold/warm application states. The user's explicit scope correction assigns StartAllBack-specific links and Shell/known-folder/library routing to postponed S6/SAB-06; they do not gate S8 core delivery. Keep unsupported virtual locations, explicit explorer.exe launches and common Open/Save dialog behavior explicit; do not claim universal interception. Preserve actual prior registrations/owners, respect another default manager, and verify disable/uninstall/restoration, no loops or duplicate/transient Explorer windows for covered routes. Native code stays limited to routing; do not host the managed file manager inside caller processes or substitute global process-creation interception. Folder-browser scope does not imply desktop-shell or common-dialog replacement. |
| DELIVERY-01 | One installation, settings owner and update channel. Pin/package Everything and native preview dependencies; preserve external instances/data and prevent upstream updates replacing Pathweft. Under the user's 2026-10-31 instruction stopping Sandbox work, use the completed isolated-directory per-user host install/update/uninstall and preservation trials, then verify the final published and actual host-installed package. Do not reopen a guest environment as a delivery gate. |
| DELIVERY-02 | After S8 core-release criteria pass under the user's core-first scope, publish one normal versioned Pathweft release here: usable Windows x64 installer and portable package, source/tag, checksums, accurate notes and required source/notices. State signing identity/status honestly. Independently retrieve both assets and verify hashes/version/commit and packaged search/preview/transfer behavior. Identify S6/S7 as undelivered later integration work. Future implementation outcomes, including S13, own equivalent normal release, independent retrieval/qualification and applicable installed verification within their stage after the whole authorized outcome passes; do not publish partial modules or reopen completed S8 as their delivery owner. Plan/investigation-only work does not trigger software publication. No setup/intermediate commit is an application release. |
| DELIVERY-03 | Preserve original notices, exact donor/dependency revisions and terms; provide applicable GPL source/distribution materials when QuickLook code is imported. Keep private traces, credentials, personal sample paths and machine records out of public source/assets. |
| DELIVERY-05 | Owner decision 2026-11-19 (spec 1.45), on seeing about 330 files in the installation root: "is better practice to trigger the .Net dependency installation over bundling the libraries in each insalled program". Pathweft is published framework-dependent on the Microsoft .NET 10 Desktop Runtime (x64), not self-contained. Setup detects the runtime and, when it is missing, downloads Microsoft's runtime installer, refuses it unless it carries a valid Microsoft Corporation signature, installs it quietly and checks it again before any Pathweft file is replaced; the portable package requires it to be installed. An update removes the runtime copy and satellite folders earlier self-contained releases left in the installation (an app-local hostfxr.dll would keep Pathweft on that copy). English only: no runtime satellite folders and no reference API-doc XML files; the MCP notes ship as docs\Performance-MCP.md. Verify the published package has no bundled runtime, Pathweft starts on the installed shared runtime, and the installed update from 1.1.82 leaves no runtime member behind. |
| DELIVERY-06 | Found by the product thread in the S6f Windows Sandbox check (issue #19): the index service and pwindex imported VCRUNTIME140.dll, which setup does not put beside them, so on a PC without the Visual C++ 2015-2022 runtime `pathweft-indexd install` ended with STATUS_DLL_NOT_FOUND and searches, the Start menu's file results and folder sizes had no index. The index service and pwindex link the C runtime statically (native/pathweft-index/.cargo/config.toml, `+crt-static`; the index is built from that folder) and import only DLLs Windows carries. Verify: the packaged executables import no VCRUNTIME or MSVCP DLL, and in a clean Windows Sandbox guest without the runtime the index service installs, starts and answers a query. |
| DELIVERY-07 | Owner, through the Network Index service thread (2026-12-05, GitHub issue #31): the network monitor service should be "as independent of Pathweft updates as the index service is". Every release rebuilt pathweft-netd.exe, the build is not byte-reproducible, so its SHA-256 changed each release and setup stopped, replaced and reinstalled the service on every update although native/pathweft-network had not changed since 1.1.150. A release takes pathweft-netd.exe from the retained build of the last release that changed it (as the index service is taken from its retained build) while native/pathweft-network, its Cargo.lock and the Rust toolchain are unchanged; it is built again only when one of them changes, and that build is retained for the next releases. Setup then finds the service unchanged and leaves it running. Verification: the release's pathweft-netd.exe has the previous release's SHA-256 (1.1.153: 1939E364...), the light update does not carry it, and the network service source tree is the one the retained build was made from. | S124 |

## 5. Acceptance, stages and completion

The [plan](IMPLEMENTATION-PLAN.md) maps every requirement to an owner. Complete
features/real workflows are acceptance units. Compilation, mocks, test counts or
worker reports do not prove runtime integration or delivery. Use focused checks
appropriate to the actual risks; repeat only invalidated checks.

At most one implementation stage is ACTIVE. Missing current-stage work is an
advancement blocker, even if straightforward. Record its exact requirement,
reason, internal/external cause, resolution condition and dependent work. Park
as BLOCKED only when it cannot presently be resolved. A tracked deferral must
name a later stage and verification, preserve current acceptance and close before
overall completion. Do not silently narrow requirements to close a stage.

No performance/memory-saving claim without measured attributable evidence. No
installed/runtime claim from the setup build. Overall product completion requires
every criterion, integration, blocker, deferral and final release verification
resolved. Initial setup delivered the environment/repository/documents; the
current implementation authorization and reconciliation are recorded in the plan.

## 6. Decisions and limits

- Name: **Pathweft**, connecting file workflows in one product.
- Initial development SDK: .NET 8 for baseline comparability. Select a supported
  runtime and verify donors before release; baseline preservation does not justify
  shipping an unsupported runtime.
- No Everything indexer rewrite, standalone donor-product requirement,
  desktop-shell replacement or unrelated expansion. S6 targets StartAllBack;
  S7 explicitly owns filesystem search replacement and Outlook-preserving indexing
  scope reduction, subject to actual consumer/semantic coverage and verified recovery.
- Existing application identity stays unchanged during setup; S1 must isolate it
  before runtime trials. No claim that the inherited installer is ready.
- No releases for intermediate edits or component work. The user-authorized core
  release belongs to S8 after its revised prerequisites/criteria pass; S6/S7
  remain later integration work and do not gate this core release.
