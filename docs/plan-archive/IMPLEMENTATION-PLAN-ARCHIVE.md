# Implementation plan archive

Moved verbatim from [IMPLEMENTATION-PLAN.md](../IMPLEMENTATION-PLAN.md) for audit issue 164: completed stage rows
before S215, the earlier Current lines, the acceptance and historical ledgers and the stage execution contracts.

Stage rows moved on 2026-12-26, when the state of the stages went into GitHub issues, and the last Current line. S122 and S123 were completed in S125 and S247 (issues 25, 27 and 28); S6 lives on in S6e:

| Stage | Status | Requirements / complete outcome | Prerequisites | Acceptance evidence |
| --- | --- | --- | --- | --- |
| S278 - Public links of mega.nz | RELEASED 1.1.295 (v1.1.295 = 9aeea36; docs/verification/2026-12-29-s278-release.md; issue 439) | Owner 2026-12-26 on leaving Mega out: "this is not an excuse not to fix it". Requirements, the choice (the service speaks the public link protocol itself) and what was not chosen (MEGAcmd, the SDK) in issue 439; they become HOST-17 | S276 | Service tests with made-up files against a local server, downloads scenario, audit, release |
| S279 - The pictures game files hold | RELEASED 1.1.294 (v1.1.294 = 6051eed; docs/verification/2026-12-28-s279-release.md; issue 440) | Owner 2026-12-26: "review that most ROMs that support it gets their banner extracted?" GAME-09 to GAME-13 in [GAMES.md](GAMES.md) | S278 | Games scenario with made-up files and keys, settings scenario, audit, release |
| S281 - Full parity with Office Ambilight | RELEASED 1.1.293 (v1.1.293 = 78da5fa; docs/verification/2026-12-28-s281-release.md; issue 505) | Owner 2026-12-26: "I want full feature parity before moving". AMB-36 to AMB-64 in [AMBILIGHT-PARITY.md](AMBILIGHT-PARITY.md), Help (AMB-29) | S276 as released | Engine tests with fakes; lights, thermals and settings scenarios with both fake programs; rendered pictures; comparison with the old sources; audit; release |
| S283 - Programs can do everything the Downloads page can | RELEASED 1.1.292 (v1.1.292 = 55541e2; docs/verification/2026-12-28-s283-release.md; issue 605) | Owner 2026-12-27: "there should be full parity between identical feature types". PROG-13 to PROG-28, with the list of the page's functions, in [DOWNLOADS-PARITY.md](DOWNLOADS-PARITY.md) and [DOWNLOADS-PROGRAMS.md](DOWNLOADS-PROGRAMS.md) | S278 | Service and engine tests, downloads and settings scenarios, audit, release |
| S280 - Downloads and Control D pages, copying cells, honest speeds | RELEASED 1.1.289 (v1.1.289 = 478c523; docs/verification/2026-12-26-s280-release.md; issue 504) | DL-49 to DL-51, NET-101 and HOST-18, the owner's requests of 2026-12-26 | S276 | Service and engine tests, host tests, downloads, network and settings scenarios, audit, release |
| S276 - Ambient lights by Pathweft itself (S270 to S276) | RELEASED 1.1.288 (v1.1.288 = e6d5155; docs/verification/2026-12-26-s276-release.md; issue 344) | Owner 2026-12-25: "do you think you could create a branch in that project and work on fully migrating Ambilight as it is now but matching the design/layout logic of Pathweft?" AMB-10 to AMB-35, rulings, review focus and ledger in [AMBILIGHT.md](AMBILIGHT.md); replaces S254 and S255; issue 344 | S263 | Engine checks, lights, thermals, settings, full and other-pcs scenarios, audit, release; the change-over on the owner's PC afterwards |
| S233 - One icon, Quick controls in the taskbar's look, Laptop in Settings | RELEASED 1.1.260 (v1.1.260 = 61414ea; spec 1.221: TRAY-01, QUICK-02, LN-08 revised, THERM-58; docs/verification/2026-12-22-s233-release.md) | Owner's corrections of 1.1.259 on 2026-12-22. TrayLink.cs, Thermals/FlyoutChrome.cs, QuickControlsWindow, ThermalsFlyout, ThermalsHost, Chrome.cs, SettingsLaptop.cs and LaptopView as a Settings page, ComponentsView. Before S231 | S230 | Audit of the source first; then gated Debug build, thermals scenario, release publish, packaged checks |
| S235 - LibreOffice successor for Office previews | RELEASED 1.1.264 (v1.1.264 = f1333ad; spec 1.225: PREVIEW-60; docs/verification/2026-12-23-s236-release.md) | The bundled LibreOffice 26.2 branch reached its end of life on 2026-11-30: 26.8.4 in its place, one pin file for all its scripts, and a worker that connects without fixed waits | S234 | Old and new rendering of the retained documents compared; office, office-formats, office-extraction and office-fallback scenarios; sources and notices, release publish, packaged checks |
| S234 - Craft preview cores refresh | RELEASED 1.1.262 (v1.1.262 = 08abaff; spec 1.223: PREVIEW-59; docs/verification/2026-12-22-s234-release.md) | Owner 2026-12-22 (through the Craft apps thread): audit and maintain the Craft preview cores. The seven cores at newer pins, ported and qualified on branch craft-cores by that thread; merged, audited and shipped here | S231 | Its qualification results; audit of the merge; Office and Craft preview scenarios; release publish, packaged checks |
| S239 - Settings in groups, the full downloader | RELEASED 1.1.265 (v1.1.265 = 1a9eda6; docs/verification/2026-12-23-s239-release.md; spec 1.226: SETTINGS-01 to SETTINGS-04 in SETTINGS.md; DL-18 to DL-29 in DOWNLOADS.md) | Owner 2026-12-23: "Reorganize the Settings page [...] I see no logic in the order of the different modules" and "Is the downloader tab fully featured?" Three parts with fixed interfaces: the Settings window (pages, search, reset), the downloads service (options catalogue, proxy, sign-ins, schedule, folders by type, file choice), the Downloads page, Add box and details | S236 | Audit of the source first; downloads service build and tests; Debug build; settings, downloads, thermals, network and appearance scenarios; release publish, packaged checks |
| S241 - Pathweft on other PCs | RELEASED 1.1.266 (v1.1.266 = 9788a17; docs/verification/2026-12-23-s241-release.md; spec 1.227: PC-01 to PC-29 in OTHER-PCS.md; CORE-49 to CORE-51, ARCHIVE-16, LN-18) | Owner 2026-12-23: "could you use the Astra auditor to check that all the modules in the app adapt to their detection, or not, in other potential PCs". Its 31 issues: 287 to 297, 299 to 314 and 323 to 325 (298 was fixed in S239). Three parts by file: Files, Devices, System | S239 | Audit; scenario other-pcs with fakes; network, thermals, automations, maintenance-packages scenarios; service tests; release |
| S243 - Ambient lights, with a light bulb in the toolbar | RELEASED 1.1.278 (v1.1.278 = 26e173c; docs/verification/2026-12-24-s243-release.md; spec 1.239; audit deferred to 2026-12-26) | Owner 2026-12-23: "integrate Ambilight project as well and use a light bulb as a toolbar icon to manage it". A bulb and panel over OpenRGB-Ambient's local pipe and its settings in Settings, Lights; one writer per light; issue 344. Then S254 and S255 | S242 | Audit, lights scenario with a fake pipe and fake devices, release |
| S256 - Resume of a failed download | RELEASED 1.1.279 (v1.1.279 = edb6910; docs/verification/2026-12-25-s256-release.md; spec 1.240; audit deferred to 2026-12-26) | Owner 2026-12-24, on 1.1.277: Resume on failed downloads answered "GID not found". Resume, Resume all and Try again are one method of the service, `pathweft.resume` | S243 | Service tests, downloads scenario, audit, release |
| S257 - Folder patterns, the lights as a page, archives without switches | RELEASED 1.1.280 (v1.1.280 = 80e7ac4; docs/verification/2026-12-25-s257-release.md; spec 1.241; audit deferred to 2026-12-26) | Owner 2026-12-24: "Can we also enable folder patterns?", "Since when a toggle in this toolbar open a taskbar widget instead of its own page?" and "I don't think archive search per folder makes sense"; 2026-12-25, on failed 1Fichier and DataNodes downloads: no extra checks he did not ask for (HOST-13). With IS18 and IS19 of the index service. Review focus: a pattern over a link or `..`; the light program ending while its page is open; Performance cards open when the bulb is pressed; an index with no local drive | S256 | Index service tests, downloads, lights, content-index, settings and full scenarios, audit, release |
| S258 - CAPTCHAs only when they need the user | RELEASED 1.1.281 (v1.1.281 = 409201b; docs/verification/2026-12-25-s258-release.md; spec 1.242; audit deferred to 2026-12-26) | Owner 2026-12-25, on 1.1.280: "show it only when it needs interaction from my side or show the window resized to the captcha size" (HOST-14) and "If I am not in front of it, it won't process?" (HOST-15); the small graph window's button "just looks sloppy" (NET-96 revised); with it the downloads service's log without packets | S257 | Downloads service tests, downloads, network, settings and full scenarios, Cloudflare's test keys by hand, audit, release |
| S259 - Five faults | RELEASED 1.1.282 (v1.1.282 = e4cd270; docs/verification/2026-12-25-s259-release.md; spec 1.243; audit deferred to 2026-12-26) | Owner 2026-12-25: the Start menu without its blur after a driver update (SAB-34), a rename on Google Drive that seemed ignored (CORE-55), no arrows at the page dots of Quick controls (QUICK-01); a download over 4 GB that failed with 416 after a restart (DL-40); IS20: one stale archive held up the lists of all others | S258 | Index and downloads service tests, downloads, other-pcs, thermals, settings and full scenarios, audit, release |
| S260 - Mirrors and finished downloads | RELEASED 1.1.283 (v1.1.283 = 97fa3cd; docs/verification/2026-12-25-s260-release.md; spec 1.244; audit deferred to 2026-12-26) | DL-35 to DL-39 and NET-100 ([DOWNLOADS-MIRRORS.md](DOWNLOADS-MIRRORS.md)) | S259 | Downloads service tests, downloads and network scenarios, audit, release |
| S261 - A file is no page | RELEASED 1.1.284 (v1.1.284 = 4ac8922; docs/verification/2026-12-25-s261-release.md; spec 1.245; audit deferred to 2026-12-26) | 2026-12-25: two FileKeeper rows failed with "out of memory" (HOST-16); `mirrors` in the capabilities of the program route; owner 2026-12-25: "doble clicking the column corner takes a while to resize the column" (COLS-10); a change that was given up on blocked all later ones in the downloads engine (DL-41) | S260 | Downloads service and site script tests, downloads and sizes scenarios, audit, release |
| S262 - Downloads on a busy drive | RELEASED 1.1.285 (v1.1.285 = 0700788; docs/verification/2026-12-25-s262-release.md; spec 1.246; audit deferred to 2026-12-26) | 2026-12-25: the owner's Downloads page said "List incomplete" with a time-out; a drive that made writes wait stopped the downloads service (DL-42), and a list that came in part removed rows and could unpack downloads again (DL-43) | S261 | Downloads service tests, downloads scenario, audit, release |
| S277 - Ambient lights in Quick controls | RELEASED 1.1.286 (v1.1.286 = 8271fc6; docs/verification/2026-12-25-s277-release.md; spec 1.247; audit deferred to 2026-12-26) | Three tiles for the ambient lights, the warm screen and keep awake (AMB-30 in AMBIENT.md), made on branch ambilight-migration | S262 | Lights, thermals, settings and full scenarios, audit, release |
| S263 - The Laptop page on a real laptop | RELEASED 1.1.287 (v1.1.287 = 1ab3220; docs/verification/2026-12-25-s263-release.md; spec 1.248; audit deferred to 2026-12-26) | Owner 2026-12-25, on Settings, Laptop: "this huge blank block looks weird" (MODE-03) and "The second dropdown is always Nothing" (KEY-01); with it, the special keys wait while Lenovo Legion Toolkit runs. Review focus: many refresh rates in the narrowest window; both programs running | S277 | Thermals, settings and full scenarios, audit, release |
| S242 - Game files in the preview | RELEASED 1.1.271 (v1.1.271 = 9ec8bad; docs/verification/2026-12-24-s242-release.md; spec 1.232) | Owner 2026-12-23: "add metadata parsing for my ROMs". Title, icon, console, region, serial and version of game files, also inside a 7z or ZIP, reading only the parts needed; formats and rules in issue 342 | S241 | Audit, preview scenario with made-up headers, release |
| S246 - Downloads: the other hosts of JDownloader | RELEASED 1.1.272 (v1.1.272 = dd70754; docs/verification/2026-12-24-s246-release.md; spec 1.233) | Owner 2026-12-23: "Why can you not wire in support for all JDownlader domains?" The sites of the shared scripts as host files: XFileSharing on lib/xfs.js, YetiShare on a library of its own; then KrakenFiles, Sendspace, Vikingfile and Ufile. HOST-06's real downloads belong to it | S244 | Host file tests, live names and sizes, a real download where the owner names a file, audit, release |
| S250 - A folder of archives on a slow drive no longer freezes the window | RELEASED 1.1.273 (v1.1.273 = b98517f; docs/verification/2026-12-24-s250-release.md; spec 1.234) | CORE-54; with it the revision and languages of game files (GAMES.md), the file hosts as a table, the engine options that were not drawn (DL-19) and a faster Update hosts (HOST-03). Review focus: a folder named like an archive on a slow drive; columns in an archive's own view; a drive that never answers | S246 | other-pcs, games, downloads, settings, browse-120 and full scenarios; service tests; audit, release |
| S253 - Search inside archives | RELEASED 1.1.275 (v1.1.275 = b2032f6; docs/verification/2026-12-24-s253-release.md; spec 1.236; audit deferred to 2026-12-26) | ARCS-01 to ARCS-08 (ARCHIVE-SEARCH.md) with IS16 of the index service (IDX-22 to IDX-25). Owner 2026-12-24: "analyzing the file metadata we could extract that information and feed it into the database, we can use the crc32 hash [...] and the internal timestamps" | S251 | content-index scenario with a made-up service and archives made by the check; index-service, settings and full scenarios; audit; packaged checks; release |
| S251 - Downloads for allowed programs | RELEASED 1.1.274 (v1.1.274 = 320a888; docs/verification/2026-12-24-s251-release.md; spec 1.235) | PROG-01 to PROG-11 (DOWNLOADS-PROGRAMS.md) for DL-30 and DL-31 (DOWNLOADS.md), with DL-33 (TorBox's sites) and the index service's IS15: a command for other programs and the owner's list of programs that work without the review. Owner 2026-12-24: "include a whitelist so I can authorized [a program] to work without my supervision" | S250 | Downloads scenario with a made-up program: allowed, not allowed, removed, a repeated key, another program's download, a restart; service tests; audit, release |
| S247 - Network: the missing monitor features | RELEASED 1.1.276 (v1.1.276 = 662a2c4; docs/verification/2026-12-24-s247-release.md; spec 1.237; audit deferred to 2026-12-26) | Owner: "I want all features and panel" of GlassWire; every new option off at first (issues 28, 27, 33, 34, 35, 36, 25): Block all, Ask to connect and profiles; VirusTotal for start-up programs; alerts, also for new devices; recording settings; graph filters and data plan; snooze. With it the Downloads fixes of 2026-12-24 (PROG-05, PROG-08). Takes over S122 and S123 | S246 | Network scenario; Sandbox guest for firewall changes; audit, release |
| S248 - Transfers: safe overwrite and a queue that survives a restart | RELEASED 1.1.277 (v1.1.277 = 214bba8; docs/verification/2026-12-24-s248-release.md; spec 1.238; audit deferred to 2026-12-26) | TRANSFER-20 to TRANSFER-24 (TRANSFERS.md, issue 58): a cancelled overwrite leaves the old file intact; an interrupted queue is offered again after a restart. With it DL-32 (DOWNLOADS.md): downloads blocked by Control D | S247 | Transfer scenarios; audit, release |
| S240 - Performance: graphics overclocking, processor tuning, power plans | RELEASED 1.1.270 (v1.1.270 = d260ca7; docs/verification/2026-12-23-s240-release.md; spec 1.230) | Rows P06, P19 and P20 of audit issue 264. Owner 2026-12-23: "the other 3 elements are related and fit in the Perfomance module" | S238 | Audit, scenarios with fakes, release |
| S244 - Downloads: file hosts as extensions, with CAPTCHAs | RELEASED 1.1.269 (v1.1.269 = 2954ff1; docs/verification/2026-12-23-s244-release.md; spec 1.229; HOST-06 open: no whole real download yet) | docs/DOWNLOADS-HOSTS.md, HOST-01 to HOST-07: host files (JavaScript) that the downloads service loads while it runs, their updates, waits, CAPTCHAs in a panel over the Downloads view, and 1Fichier, DataNodes, FileKeeper and MultiUp after JDownloader's plugins | S231 | Service unit tests, host file tests, downloads and settings scenarios with a made-up host and CAPTCHA, live files, audit, release |
| S238 - Lenovo: macros, on-screen display, graphics card, migration, parity | RELEASED 1.1.268 (v1.1.268 = 75e81a9; docs/verification/2026-12-23-s238-release.md; LN5; KEY, OSD, GPU, MODE and MOVE in TOOLKIT.md) | The rows of audit issue 264 listed for it in AUTOMATION.md; every remaining row gets its state | S237 | Audit, scenarios with fakes, release |
| S237 - Lenovo updates and information | RELEASED 1.1.267 (v1.1.267 = 50dec18; docs/verification/2026-12-23-s237-release.md; LN4; LN-19 to LN-25 in LENOVO.md) | Lenovo driver and BIOS updates in Maintenance, battery details, warranty; rows in AUTOMATION.md | S236 | Audit, maintenance-packages and thermals scenarios with fakes, release |
| S236 - Lenovo lighting: per-key effects, screen colours, four-zone presets, Dynamic Lighting devices | RELEASED 1.1.264 (v1.1.264 = f1333ad; docs/verification/2026-12-23-s236-release.md; spec 1.225: LN-12, LN-14 to LN-17, LENOVO.md; rows L03, L05, L06, L07, E07 and the rest of E06 of audit issue 264) | Service: SpectrumEffects, zone presets, lamp arrays. App: the Keyboard lights window, the Lights page, the helper's screen reader, automation steps | S232, S235 | Audit of the source first; thermals and automations scenarios with fakes; release publish, packaged checks |
| S232 - Automations | RELEASED 1.1.263 (v1.1.263 = 650e373; spec 1.224: AUTO-01 to AUTO-10, LN3; docs/verification/2026-12-22-s232-release.md) | Issues 62 and 264, bound by LENOVO.md's Completion rule: actions by hand or by event for any PC, with the laptop's own events and steps; game detection; import from the toolkit. Interface: Automations/ (model, events, steps, runner) runs in the helper; Settings, Quick controls and MCP read automations.json and ask the helper to run one | S231 | Audit of the source first; Debug build; automation scenario with fake events and steps, thermals scenario; index service build and tests; release publish, packaged checks |
| S231 - JDownloader review, link grabber and TorBox | RELEASED 1.1.261 (v1.1.261 = 202f04c; spec 1.219: DL-12, DL-13, DL-14; spec 1.222: DL-16, DL-17, LN-13; docs/verification/2026-12-22-s231-release.md) | Owner 2026-12-21: review JDownloader and port its link resolution; TorBox. docs/DOWNLOADS-JDOWNLOADER.md first (DL-12), then resolvers in native/pathweft-downloads, the Add box resolved list, find_download_links, TorBox module with Credential Manager key | S230 | Audit of the source first; then gated downloads build, Debug build, downloads scenario with loopback fixture pages, DLC fixture and fake TorBox, release publish, packaged checks |
| S230 - Lenovo laptop controls, component shapes, download into any folder | RELEASED 1.1.259 (v1.1.259 = 3b67fc1; spec 1.220: LN-01..LN-11, THERM-57, DL-10, DL-11, DL-15, CORE-48; docs/verification/2026-12-22-s230-release.md) | Issue 62 (LN1, LN2) and the owner's requests of 2026-12-21. Hardware service Laptop folder (host, features, presets, keyboard, fake), Thermals LaptopClient, LaptopView, DisplayActions, quick controls tiles, McpLaptop; Thermals/ComponentShapes.cs and the drive bus; New → Download…, Download here, Agent downloads, explorer progress bars; the Settings fixes of 7c47c8d; refactoring of issues 150, 151, 165, 216 where these changes touch them | S229 | Audit of the source first; then gated hardware service publish, Debug build, thermals and downloads scenarios (fake firmware, fake cooler, loopback downloads), release publish, packaged checks |
| S123 - VirusTotal column, Block all and firewall profiles (GitHub issues #27, #28) | PLANNED | Requirements written when planned (NETWORK-MONITOR.md section 3a tracked items) | S120 | Owner: "I want all features and panel, the ones that don't represent discarded integrations, from GlassWire" | NetworkProtect.cs; network service | Network scenario; Sandbox guest for firewall changes; release |
| S122 - Network Scanner discovery details (GitHub issue #25) | PLANNED (vendor names and device types done in S125, NET-43; new-device alerts remain) | Requirements written when planned (new-device alerts) | S120 | Same owner request | NetworkScanner.cs | Network scenario with fakes; release |
| S229 - Downloads service on aria2-rust (engine from source, per-user service, Network Downloads view, Byparr module, MCP) | RELEASED 1.1.258 (v1.1.258 = ed9d43f; spec 1.218: DL-01..DL-09; docs/verification/2026-12-21-s229-release.md) | Issue 172 | native/pathweft-downloads (vendored aria2-rust 2fc9ecef50, service main, rpc.json, modules + Byparr), DownloadsClient and NetworkDownloads view, Settings Network Downloads rows, McpDownloads, installer services/downloads stop step, Help, DownloadsVerification with loopback fixture server and fake Byparr | Audit of the source first; then gated downloads build, Debug build, downloads scenario, release publish, packaged checks |
| S228 - BS1 cooler, firmware updates, cooling benefit, noise profile, quick controls, refactoring | RELEASED 1.1.257 (v1.1.257 = f1e08a8; spec 1.217: THERM-53, THERM-54, THERM-55, THERM-56, QUICK-01, MAINT-111; docs/verification/2026-12-21-s228-release.md) | Issues 66 (last parts), 181, 118, 150, 151, 164-166, 202 | native/pathweft-hardware Cooler (BS1 USB and BLE links and codec, firmware catalogue and ISP flasher, cooler_benefit test lease), Thermals (CoolerClient, Cooling benefit and Noise profile panels with WASAPI capture, Firmware update group, quick controls panel), PaneView and MainWindow splits, docs splits, Help, ThermalsVerification checks with fake BS1, fake ISP, fake HTTP and scripted sensors | Audit of the source first; then gated hardware publish, Debug build, thermals and maintenance-packages scenarios, release publish, packaged checks |
| S227 - Cooler maintenance, sensor recovery and the debug console | RELEASED 1.1.256 (v1.1.256 = ae48f5b; spec 1.216: THERM-50, THERM-51, THERM-52; docs/verification/2026-12-21-s227-release.md) | Issue 66 (maintenance and diagnostics parts) | native/pathweft-hardware Cooler (cooler_maintenance, frame capture, debug console), Sampler/SensorReader (sensor_test, sensor_recover, stale detection), Thermals/CoolerClient, Device information panel, Cooling tab warning, Settings Thermals Debug mode, Help, ThermalsVerification checks with the fake cooler | Gated hardware publish, Debug build, thermals scenario, release publish, packaged checks; audit before the build |
| S226 - RTSS fan overlay and accent colour swatches | RELEASED 1.1.255 (v1.1.255 = 97e6025; spec 1.215: THERM-48, THERM-49; fixes: Control D filter names, file drops on tabs, archive working copies released automatically; audited AUTHORIZE at 663acd6) | Issue 67 (RTSS overlay) and issue 171 | Thermals/RtssPublisher.cs, ThermalsHost, Settings Thermals; ColourPickerDialog, CoolingView.Lights, CoolerAccent.cs, service accent token, budget and counter; NetworkControlD.cs, PaneView.xaml.cs, Archives/ArchiveContent.cs | Thermals scenario (synthetic RTSS mapping, fake cooler), maintenance-packages, packaged checks, audit |
| S225 - Light editor, power hints, connection guide, Keep settings | RELEASED 1.1.254 (v1.1.254 = dc38b8d; spec 1.214: THERM-45, THERM-46, THERM-47; size splits of audit issues 122, 143-147; audited AUTHORIZE at dc38b8d) | Issue 67 (light editor with colour picker, presets, strip preview, editable bands and hysteresis; MCP bands, band_hysteresis and gear_rpm; power-limit hints; connection guide with Reconnect, Test temperature and Export diagnostics; Keep settings after reconnect). Service: band_hysteresis, max_code, cooler_test_temperature, cooler_diagnostics, reconnect replay policy, fake unplug. App: CoolingView.Lights.cs, CoolingView.Recovery.cs, LightStripPreview.cs, ColourPickerDialog.cs, CoolerClient, McpCooler. Verification: debug build, hardware service publish, thermals and maintenance-packages scenarios, release publish and packaged checks. RTSS overlay, maintenance, diagnostics panel, firmware, BS1 and the cooling-benefit test follow in later stages (issues 66, 67). |
| S224 - Curves and gears, Maintenance order, network service memory | RELEASED 1.1.253 (v1.1.253 = 7c1f2ba; spec 1.213: MAINT-110, NET-75, THERM-44; audited AUTHORIZE at 7c1f2ba) | Issue 67 (curve management, learned numbers, gear speeds, fixed-speed warning) and the owner's Maintenance order request; NET-75 from the Network Index service thread (merge of net75-store-cache-bounds). App: Thermals/CoolingView.cs (New curve name, Rename, Reset curve, Delete and switch confirmations, learned chips, Gear speeds editor, Fixed speed confirmation, dialog verification hooks), CoolerClient defaults, MaintenancePanel card order; network service lru.rs, store.rs page cache, health sqlite_memory. Verification: debug build, thermals and maintenance-packages scenarios, network service tests and release build, release publish (retained hardware service 1.1.252), packaged checks. |
| S223 - THRM parity: learning inertia, tray, Fn+Q, hotkeys | RELEASED 1.1.252 (v1.1.252 = d480e81; spec 1.212: THERM-40, THERM-41, THERM-42, THERM-43) | Issues 88, 67 (tray) and 66 (Fn+Q, hotkeys). Hardware service: Cooler/CoolerLearning.cs (ThermalResponse, continuous SteadyObserver, learning floor, quiet fade, offset remap), CoolerControl.cs (wiring, learning state, Fn+Q takeover), Cooler/LenovoFnQ.cs, CoolerConfig FnQ. App: ThermalsHost tray items, Thermals/CoolerHotkeys.cs in the helper (Agent), Settings → Thermals hotkey rows, CoolingView learning state and Fn+Q rows; ThermalsLearningVerification and thermals scenario checks. Verification: debug build, thermals scenario, hardware service publish, release publish, packaged checks. |
| S222 - Programs update by themselves, and the drive order | RELEASED 1.1.251 (v1.1.251 = e38c86c; spec 1.211: MAINT-109, THERM-39) | Issue 125 and the owner's drive order request. Packages/PackageAutoUpdate.cs (background check, filters, holds, results file), PackageQueue.Shared (one queue for the app; unattended items never prompt, Deferred state, one elevated retry), WindowsAppsController (shared queue, filter pane switch and line, banner), MaintenanceWorker prompt flag, App start/stop, ComponentsView drive order; MaintenanceAutoUpdateVerification in the maintenance-packages scenario. Verification: debug build, maintenance-packages and thermals scenarios, release publish (retained hardware service 1.1.250), packaged checks. |
| S221 - The USB drive temperature on one more bridge | RELEASED 1.1.250 (v1.1.250 = 0a6cabb; spec 1.210: THERM-38) | Owner 2026-12-17 after installing 1.1.249: "still not resolving after the update?". DriveData.cs lists bridge 0781:55AF (smartctl -d sntasmedia reads it; drivedb.h lacks it); ThermalsDrivesVerification checks it. Verification: hardware service publish, debug build, thermals scenario, release publish, packaged checks. |
| S220 - USB drive temperatures, drive media errors, fork protection and the Control D look | RELEASED 1.1.249 (v1.1.249 = b9011f1; spec 1.209: THERM-36, THERM-37, MAINT-107, MAINT-108, SERVICES-06) | Owner 2026-12-17: one batch release for the open requests. Hardware service: DriveData.cs (ASMedia command, health and Identify parsing, the media error baseline) and DriveWatch.cs (its own thread; fake drives for the console); the drives operation; USB readings in the Components parts. App: HardwareDrives.cs, Performance drive strip (count, rise, history), drive alerts in the thermals helper, Settings → Thermals → Alerts row. Packages: fork list fails closed, elevated manager path checks, Discover failures in the banner. Control D settings styled. Checks: thermals scenario (THERM-36/37), maintenance-packages (MAINT-107/108), Control D (SERVICES-06). Review focus: a reused disk number after a replug; the service's baseline file damaged; the helper started after a rise happened; a per-user manager run as administrator. |
| S219 - The Start menu's menus with pictures and in its colours | RELEASED 1.1.248 (v1.1.248 = 877a4da; spec 1.208: SAB-33) | Owner 2026-12-17 with screenshots: the Start menu item menu left icon space empty and did not follow the Start menu's theme as StartAllBack's does. StartItem gives each command its picture (the UAC shield read once); ThemeMenu sets the menu's brushes from the skin; the power menu too. Commands, conditions and handlers unchanged; no shell extensions | S218 | Owner, 2026-12-17 | StartMenu/StartMenuWindow.cs, StartMenu/StartMenuShell.cs, StartMenuPinsVerification.cs, SpecialistVerification.cs, HelpWindow.xaml.cs, whatsnew.txt, docs/releases/1.1.248.md, FileExplorer.csproj | debug build; light-update scenario; packaged checks; release 1.1.248 |
| S218 - Services one at a time | RELEASED 1.1.247, v1.1.247 = cc4f911 (spec 1.207: SERVICES-05; docs/verification/2026-12-17-s218-release.md; audit pending, deferred to 2026-12-20, quota) | Owner 2026-12-17: "The Services setting likely need to be rewired again, it already reads like a papyrus dumping everything inside. Likely a subtab system at the top of Services would help". A NetworkPill of Index, Network, Hardware and Control D with Refresh beside it; one pane shown; ShowServices(section) | S217 | Owner, 2026-12-17 | SettingsWindow.xaml, SettingsServices.cs, SettingsWindow.xaml.cs, NetworkVerification.cs, ControlDVerification.cs, HelpWindow.xaml.cs, whatsnew.txt, docs/releases/1.1.247.md, FileExplorer.csproj | debug build; network, index-service and content-index scenarios; packaged checks; light update; release 1.1.247 |
| S217 - Smart start/stop as a labelled choice; the sleep steps in the log | RELEASED 1.1.246, v1.1.246 = 972d972 (spec 1.206: THERM-35; docs/verification/2026-12-17-s217-release.md; audit pending, deferred to 2026-12-20, quota) | Owner 2026-12-17 with a screenshot: the dropdown read "Smart start/stop off"; and the cooler kept running through a hibernate. Windows recorded the hibernate (target and reached state 5, requested by Pathweft) from 04:50 to 10:28; the service log shows the suspend handled (the laptop's fan table back) but CoolerControl.Suspend logged only failures, so nothing shows whether the fan's 0 RPM reached the cooler. The owner's Smart start/stop is off (his choice; not changed). Changes: CoolingView startStop as a labelled Grid row with Off, At once, Delayed; CoolerControl.Suspend logs each step done, the option off, or no cooler; Try returns whether the step succeeded; HelpWindow Cooler settings text; ThermalsVerification sleep with the option on and off; PathweftHardware.csproj and FileExplorer.csproj 1.1.246. Ruling: no change to what the service sends before sleep (THRM sends the same 0 RPM, lights off, gear light off) until the log shows what happens - cost if wrong: another hibernate with the cooler running. Review Focus: sleep with no cooler; a failed step (logged failed, the others still run); the option off. Verification: hardware service publish; debug build; thermals scenario; release publish; packaged checks. |
| S216 - Windows apps opens once during the Maintenance overview | RELEASED 1.1.245 (v1.1.245 = 628874f; spec 1.205: MAINT-106; issue 124; audit deferred to 20261220T080500Z: quota) | Owner's report, triaged by the auditor into issue 124: Windows apps unresponsive and the pointer stuttering on first open, the footer reading Windows state again after the lists showed. Cause found in MaintenancePanel: a click while the overview was busy set refreshPending, the overview's last step (Show: Overview then Load) already loaded the category, and the queue then ran RefreshVisible, a second Windows apps scan and a second pass of every package manager. Also the overview kept only the rows of the category shown when its reads finished (overviewSelection), so a click after that, during Cleanup sizing, gave Windows apps those rows (hidden by the managers' rows, masked by the second load). Changes: MaintenancePanel appsPending (the click asks for the managers only if the running work did not load them), overviewFresh (each category's overview rows, used once by the next Load), AppReadsForVerification, LoadedRowsForVerification, SettledForVerification; WindowsAppsController ManagerPassesForVerification, UnloadForVerification, ShowInstalledForVerification; MaintenancePackagesVerification issue 124 checks. Ruling: no Help change - Help describes what Windows apps shows, which is unchanged - cost if wrong: one Help line. Ruling: the dispatcher cost of merging and drawing a large list is measured (3,000 synthetic packages) and reported before any change to it - cost if wrong: one more release for a measured stall. Review Focus: a click before the overview read the apps (card disabled, nothing queued); a click while the managers' load was cancelled (one more load); returning to a category while busy (refresh kept); Hide during the overview (pending flags cleared). Verification: debug build; maintenance-packages scenario; release publish; packaged checks. |
| S215 - Memory modules and drives show their reading, never their thresholds | RELEASED 1.1.244 (v1.1.244 = bbb5e7a; spec 1.204: THERM-23 revised) | Owner's report, relayed by another of his threads: a red 85 °C memory stick and a USB drive at 90 °C whose enclosure was below 40 °C. The live sensor list (the hardware service's sensors request) showed each memory module listing Resolution, Low, High, Critical Low and Critical High Limit beside its reading, and drives listing Warning and Critical Temperature; the USB drive's Composite Temperature is empty, so its warning threshold was taken. PartSensors (native/pathweft-hardware) picks a module's one reading and a drive's reading (Composite or Temperature first), never a name with Limit, Resolution, Warning or Critical; SensorReader.Parts adds one memory part per module, filters the generic memory and board sensors the same way, and adds a drive that lists temperatures but reports none with a null temp; HardwareClient keeps such a drive and ComponentsView draws --°C with "No temperature from the drive" on hover. The hardware service changes (1.1.244). ThermalsVerification: a fixture drive without a reading, and PartSensors on a module with its limits, a bridged drive with only thresholds, an NVMe drive with Warning and Critical, a USB drive's own Temperature and a warning listed first (PartSensors.cs is compiled into the Debug app for this). Ruling: the module's High Limit is not used as its warning colour - the owner's modules report a High Limit below their normal reading, so every bar would be warm all the time - cost if wrong: one colour range. Ruling: a drive with temperature sensors but no reading is shown with --°C rather than hidden, so the drive stays in the list - cost if wrong: one row. Review Focus: a module that reports only limits (no part); a drive asleep with every value empty (--°C until it answers); a generic memory node (its own sensor names kept). Audit S215-round1 (BLOCK at b0095e2) fixes: issue 119, every drive gets a row, narrowing past four to stay above the Fans section (a drive without a reading could push a measured one out of Take(4)); issue 120, Set re-hit-tests the pointer instead of matching the first part of the same kind and name; issue 121, one stick per reporting module (two load sticks when none reports), narrowing past four. ThermalsVerification lays out five drives with the empty one first and last, and one, five and no modules. Audit S215-round2 (BLOCK at dbc9b4e): issue 119 to 121 resolved; issue 123, Hit on an empty map (a lost snapshot under the pointer) scaled Rect.Empty and threw, now returns none, checked with a sized map losing and regaining its snapshot. |
| S6 - Pathweft Start menu beside StartAllBack | ACTIVE (revised 2026-11-27; owner 2026-11-27: "You may  start S6") | SAB-01..07, SAB-09; affected SEARCH/CORE/LIFE/DELIVERY criteria | Owner decision 2026-11-27: "You have my approval to change S6 according to your recomendation, but then you should add other sub stages to replicate all the settings that can affect the start menu including other visual styles." After S79 | Parent of S6a-S6f; COMPLETE only when all six are. The sandbox probe (docs/verification/2026-11-26-s6-startmenu-probe.md) is SAB-01's opening evidence. |

Current 2026-12-26/spec1.249: S243 RELEASED 1.1.278 (ambient lights: the bulb, its panel and the settings). S256 RELEASED 1.1.279 (Resume of a failed download). S257 RELEASED 1.1.280 (folder patterns for allowed programs, the lights as a page, archives without switches, 1Fichier and DataNodes downloads). S258 RELEASED 1.1.281 (CAPTCHAs only when they need the user). S259 RELEASED 1.1.282 (large downloads that failed with 416, Start menu blur, a rename that waits says so, panel arrows, IS20 of the index service). S260 RELEASED 1.1.283 (mirrors, finished downloads on the graph). S261 RELEASED 1.1.284 (FileKeeper downloads, columns that fit). S262 RELEASED 1.1.285 (downloads on a busy drive). S277 RELEASED 1.1.286 (ambient lights in Quick controls). S263 RELEASED 1.1.287 (the Laptop page). ACTIVE: S276, 1.1.288 (ambient lights by Pathweft itself, S270 to S276; it replaces S254 and S255). NEXT: S278, 1.1.289 (public links of mega.nz), then S279, 1.1.290 (the pictures game files hold). IS17 of the index service is built (archives on Google Drive, off until switched on in Settings); its first real pass is measured once the owner turns it on. ACTIVE beside the others: S249 (many more download sites). PARKED: S245 (AMD processor tuning): none of the owner's PCs has such a processor (owner, 2026-12-24). Earlier Current lines: plan-archive/IMPLEMENTATION-PLAN-ARCHIVE.md.

Earlier Current lines (newest first):

Earlier 2026-12-21/spec1.216: S227 RELEASED as 1.1.256 (v1.1.256 = ae48f5b; docs/verification/2026-12-21-s227-release.md; THERM-50 controller maintenance, THERM-51 sensor test and recovery, THERM-52 debug mode and console; issue 66; audited AUTHORIZE at 8b60766). Next: the BS1 cooler, firmware updates and the cooling-benefit test (rest of issue 66), then refactoring issues 118, 150, 151, 164-166 and 202, then the quick controls panel (issue 181) and the aria2 downloads service (issue 172). Earlier 2026-12-21/spec1.216: S227 ACTIVE for 1.1.256. Earlier 2026-12-21/spec1.215: S226 RELEASED as 1.1.255 (v1.1.255 = 97e6025; docs/verification/2026-12-21-s226-release.md; THERM-48 RTSS fan overlay, THERM-49 accent colour swatches, Control D filter names, file drops on tabs, automatic release of archive working copies; audited AUTHORIZE at 663acd6 after five rounds). Next: maintenance and diagnostics, BS1 and firmware, the cooling-benefit test (issue 66), then refactoring issues 118, 150, 151, 164-166, then the quick controls panel (issue 181) and the aria2 downloads service (issue 172). Earlier 2026-12-20/spec1.215: S226 ACTIVE for 1.1.255. Earlier 2026-12-18/spec1.214: S225 RELEASED as 1.1.254 (v1.1.254 = dc38b8d; docs/verification/2026-12-18-s225-release.md; light editor, power hints, connection guide, Keep settings, Smart start/stop switch, size splits; audited AUTHORIZE at dc38b8d). Next: paused by the owner until 2026-12-20; then the RTSS overlay (issue 67), maintenance and diagnostics, BS1 and firmware, the cooling-benefit test (issue 66), then refactoring issues 118, 150, 151, 164-166. Earlier 2026-12-18/spec1.213: S224 RELEASED as 1.1.253 (v1.1.253 = 7c1f2ba; docs/verification/2026-12-18-s224-release.md; curves and gear speeds, Maintenance order, network service memory, audit fixes; audited AUTHORIZE at 7c1f2ba, size splits deferred to the next consolidation release). Earlier 2026-12-17/spec1.212: S223 RELEASED as 1.1.252 (v1.1.252 = d480e81; docs/verification/2026-12-17-s223-release.md; learning inertia, tray, Fn+Q, hotkeys; audit pending, deferred to 20261220T080500Z). Earlier 2026-12-17/spec1.211: S222 RELEASED as 1.1.251 (v1.1.251 = e38c86c; docs/verification/2026-12-17-s222-release.md; programs update by themselves, internal drives first; audit pending, deferred to 20261220T080500Z: quota). Earlier 2026-12-17/spec1.210: S221 RELEASED as 1.1.250 (v1.1.250 = 0a6cabb; docs/verification/2026-12-17-s221-release.md; the USB drive temperature on bridge 0781:55AF; audit pending, deferred to 20261220T080500Z: quota). Earlier 2026-12-17/spec1.209: S220 RELEASED as 1.1.249 (v1.1.249 = b9011f1; docs/verification/2026-12-17-s220-release.md; USB drive temperatures, drive media errors, fork protection, elevated package paths and the Control D look; audit pending, deferred to 20261220T080500Z: quota). Earlier 2026-12-17/spec1.208: S219 RELEASED as 1.1.248 (v1.1.248 = 877a4da; docs/verification/2026-12-17-s219-release.md; SAB-33: the Start menu's menus with pictures and in its colours; audit pending, deferred to 20261220T080500Z: quota). Earlier 2026-12-17/spec1.207: S218 RELEASED as 1.1.247 (v1.1.247 = cc4f911; docs/verification/2026-12-17-s218-release.md; SERVICES-05: Settings → Services as sub-tabs; audit pending, deferred to 2026-12-20, quota). Earlier 2026-12-17/spec1.206: S217 RELEASED as 1.1.246 (v1.1.246 = 972d972; docs/verification/2026-12-17-s217-release.md; THERM-35: Smart start/stop row, sleep steps logged; audit pending, deferred to 2026-12-20, quota). Earlier 2026-12-17/spec1.205: S216 RELEASED as 1.1.245 (v1.1.245 = 628874f; docs/verification/2026-12-17-s216-release.md; MAINT-106, issue 124: one Windows apps click during the Maintenance overview loads it once; audit deferred to 2026-12-20, quota). Earlier 2026-12-17/spec1.204: S215 RELEASED as 1.1.244 (v1.1.244 = bbb5e7a; docs/verification/2026-12-17-s215-release.md; THERM-23 revised: one reading per memory module and per drive, never their thresholds; audited AUTHORIZE at bbb5e7a, issues 119 to 121 and 123 fixed). Earlier 2026-12-17/spec1.203: S214 RELEASED as 1.1.243 (v1.1.243 = 3089107; docs/verification/2026-12-17-s214-release.md; THERM-34: the Cooling tab without the clutter, its options in Settings, Thermals, Cooler; issue 112, the caption's Back to files). Earlier 2026-12-16/spec1.202: S213 RELEASED as 1.1.242 (v1.1.242 = 1511f63; docs/verification/2026-12-16-s213-release.md; THERM-33: THRM's fan speed history and cooler event timeline, issue 66 second part). Earlier 2026-12-16/spec1.201: S212 RELEASED 1.1.241 (v1.1.241 = 6635dfe) (THERM-32: THRM's schedules, curve share codes, Flydigi Space Station and laptop fan readers, issue 66 first part; next issue 66's RPM history and event timeline). Earlier 2026-12-16/spec1.200: S211 RELEASED 1.1.240 (v1.1.240 = adf9dfb) (THERM-31: THRM's per-curve targets and biases, learning inputs and sensors, issue 65 last part, with the light strip fix, issue 82; next issue 66's features). Earlier 2026-12-16/spec1.199: S210 RELEASED 1.1.239 (v1.1.239 = eb122ac) (THERM-30: THRM's light programs and device information, issue 65 second part, with the laptop fan table's length field, issue 69; next issue 65's profiles, learning inputs and sensors). Earlier 2026-12-16/spec1.198: S209 RELEASED 1.1.238 (v1.1.238 = ea9e2e4; THERM-29: THRM's control logic, first part, issue 65; next its light programs and device information, issue 65 second part, with the fan-table frame of issue 69). Earlier 2026-12-16/spec1.197: S208 RELEASED 1.1.237 (v1.1.237 = 24aa71d; THERM-28: THRM's cooler safety logic, issue 64; next the control logic, issue 65). Earlier 2026-12-15/spec1.196: S207 RELEASED 1.1.236 (v1.1.236 = 7ca670e; THERM-24: the laptop fans' share is of the cooler's reported ceiling, 2,760/3,300/4,000 RPM by its power, and on the curve each laptop fan follows its own chip; CTRLD-09: rows show the rule read back after a change). THRM parity stages follow from the 2026-12-15 audit (GitHub issues). Earlier 2026-12-15/spec1.195: S206 RELEASED 1.1.235 (v1.1.235 = 9c8aac8; MONITOR-34 and NET-53: marker and pin cards open on release and stay open). Earlier 2026-12-15/spec1.194: S205 RELEASED 1.1.234 (v1.1.234 = 4fa47b8; THERM-24 the laptop fans take the nearest level, not the next one up; hardware service version). Earlier 2026-12-15/spec1.193: S204 RELEASED 1.1.233 (v1.1.233 = 09b158d; THERM-25 laptop fans on cooler loss, THERM-26 learning, THERM-27 widget CPU and GPU, THERM-23 fan placement and drive names). Earlier 2026-12-15/spec1.192: S203 RELEASED 1.1.232 (v1.1.232 = 561cfdf; THERM-24 laptop fans follow the cooler; docs/LENOVO.md plan, issue 62). Earlier 2026-12-15/spec1.191: S202 RELEASED 1.1.231 (NET-77 DNS lookups per app, CTRLD-12..14 Control D lookups, details and applies-to, THERM-23 fans on their parts). Earlier 2026-12-15/spec1.190: S201 RELEASED 1.1.230 (v1.1.230 = 325a70b) (THERM-23: Lenovo laptop fans, fan speed percent, centred fans, legend inside the board). Earlier 2026-12-15/spec1.189: S200 RELEASED 1.1.229 (v1.1.229 = 86e7beb) (THERM-23: drive rows say the temperature is the drive's internal sensor, mark USB drives, name unnamed drives from Windows). Earlier 2026-12-15/spec1.188: S199 RELEASED 1.1.228 (v1.1.228 = 3e82fce) (THERM-19: Thermals under the System analysis heading as the CPU page, tabs on their own row; RPM labels on the curve chart; brightness percent). Earlier 2026-12-15/spec1.187: S198 RELEASED 1.1.227 (v1.1.227 = d702a39) (THERM-14: the service opens a cooler that THRM's Flydigi compatibility DACL refuses to LocalSystem as the console user; THERM-19: Thermals header clears the caption buttons, Import THRM settings at the right; light update bases fixed in 50d5912). Earlier 2026-12-15/spec1.186: S197 RELEASED 1.1.226 (v1.1.226 = 93d585a; issue 60 stage TH2a: THRM's cooler control in the hardware service, the Cooling and Components tabs, Settings switch and THRM import, MCP get_cooler/set_cooler/set_cooler_curve; docs/THERMALS.md THERM-14..23; the laptop-specific Components drawing is issue 61). Next: TH2b (learning, schedules, hotkeys), then issues 54, 58, 52, 53. Earlier 2026-12-15/spec1.185: S196 RELEASED 1.1.225 (v1.1.225 = b2e62b9; THERM-05 revised: the taskbar readout steps left of other programs' taskbar strips such as the LLM Coordinator status). Earlier 2026-12-14/spec1.184: S195 RELEASED 1.1.224 (v1.1.224 = 3cdb5b7; CORE-47: a directory junction shows the size and contents of the folder it points to, not counted in the folder total). Earlier 2026-12-14/spec1.183: S194 RELEASED 1.1.223 (v1.1.223 = 52ff480; docs/verification/2026-12-14-s194-release.md; issue 60 stage TH1: the hardware service, the taskbar readout, alerts, stability watcher, Performance → Thermals, Settings, get_thermals; CTRLD-06 profile picker). Next: TH2 (THRM cooling in the hardware service), then issues 54, 58, 52, 53. Earlier 2026-12-14/spec1.182: S193 RELEASED 1.1.222 (v1.1.222 = 63f3a6a; docs/verification/2026-12-14-s193-release.md) (issue 59: one set of time windows across the Traffic Monitor, Control D and the Performance pages, 3 hours by default; the capped Control D graph counts from the store). Next: issue 60 (thermals: taskbar-thermals replaced, THRM integrated). Earlier 2026-12-14/spec1.181: S186 RELEASED 1.1.221 (v1.1.221 = 6f6790b; docs/verification/2026-12-14-s186-release.md) (the Control D Log/Explorer/Map/Policy views, CTRLD-06 revised; ships pathweft-indexd IS13). Next: issue 59 (time windows, 3 hours default), then issue 60 (thermals: taskbar-thermals replaced, THRM integrated). Earlier 2026-12-14/spec1.180: S192 RELEASED 1.1.220 (v1.1.220 = f2d7049; docs/verification/2026-12-14-s192-release.md) (the Control D graph in the Traffic Monitor's style: overlaid soft areas, hover readout with the busiest domains, drag to a window; the shorter search hint; CTRLD-04 revised), then S186. Earlier 2026-12-14/spec1.179: S191 RELEASED 1.1.219 (v1.1.219 = 7a340cb; docs/verification/2026-12-14-s191-release.md) (Control D All devices view with a Device column, every endpoint collected over the kept days, CTRLD-10; CTRLD-02..05 revised), then S186. Earlier 2026-12-14/spec1.178: S190 RELEASED 1.1.218 (v1.1.218 = 79db37e; docs/verification/2026-12-14-s190-release.md) (Protect's Allow adds Pathweft's allow rule, NET-76; Control D tab pills with direct Allow/Block/Remove, CTRLD-09; the Control D widget left of Network Scanner, CTRLD-02 revised), then S186. Earlier 2026-12-14/spec1.177: S189 RELEASED 1.1.217 (Control D read tools and review-gated write tools for Control D rules and firewall blocks on the MCP, the network service's memory caps), then S186. S188 RELEASED as 1.1.215 (v1.1.215 = 25f4f93; docs/verification/2026-12-13-s188-release.md) (Control D polish from the owner's 1.1.214 feedback: one Read or Write token, collection at once on Save, grouped repeats, Folder rule, the widget's catching-up line, the tab laid out like the Traffic Monitor; plus the index service's memory and QA fixes, IS11 c9fe323). Next S187 (the owner asked for the Write token), then S186. S187 RELEASED 1.1.216 (spec 1.176: rule changes from the log's rows; the Policy view's switches move to S186 with the Policy view). Earlier: S185 RELEASED as 1.1.214 (v1.1.214 = 9363603; docs/verification/2026-12-13-s185-release.md) (Control D in the Network view: Settings with a Read token in Credential Manager, a fourth widget, background collection of the activity log into controld.db, the Control D tab with the apps that used each name; CTRLD-01..05, CTRLD-08). S186 and S187 PLANNED. Before: S184 RELEASED as 1.1.213 (v1.1.213 = 821e722; docs/verification/2026-12-13-s184-release.md) (Terminal and other packaged apps get Run as administrator in the Start menu when Windows offers it; Protect's In and Out pills open an Allow / Block menu; SAB-32, NET-74). Before: S183 RELEASED as 1.1.212 (v1.1.212 = fbab323; docs/verification/2026-12-13-s183-release.md) (fork build tags: an installed version such as 1.15.1-ba.42 marks a fork; MAINT-105). Before: S182 RELEASED as 1.1.211 (v1.1.211 = ee99355; docs/verification/2026-12-12-s182-release.md) (wrong archive passwords rejected and asked again, nested archives ask for the right archive, Password needed instead of an empty folder; ARCHIVE-15). Before: S181 RELEASED as 1.1.210 (v1.1.210 = 18a0b2e; docs/verification/2026-12-12-s181-release.md) (graph gaps on one rule for live and saved samples, GPU rows without the adapter ID, no picker with one adapter; MONITOR-44, MONITOR-45). Before: S180 RELEASED as 1.1.209 (v1.1.209 = 8a587d7; docs/verification/2026-12-12-s180-release.md) (table units, columns the rows fill, note and graph how-to as tooltips, Spikes over threshold, Right now bar; MONITOR-39..43). Before: S179 RELEASED as 1.1.208 (v1.1.208 = 780242d; docs/verification/2026-12-12-s179-release.md) (analysis pages follow now, network-style top bar, window process table, Events/App views, Boot times in Maintenance; MONITOR-36..38, MAINT-104). Before: S178 RELEASED as 1.1.207 (v1.1.207 = df3ada3; docs/verification/2026-12-12-s178-release.md). Before: S177 RELEASED as 1.1.206 (v1.1.206 = c3fcc2c; docs/verification/2026-12-11-s177-release.md). Before: S176 RELEASED as 1.1.205 (v1.1.205 = d82abef; docs/verification/2026-12-11-s176-release.md) (MAINT-100 to MAINT-103, NET-71, NET-72, PREVIEW-57, SERVICES-04: queue chips, waiting-app chips, partial-result chips, Traffic Monitor legend, Protect status pills, slow-preview chip, database tiles; Startup desktop.ini and Store-app shortcut targets; issue #50 items 6 to 9). Before: S175 RELEASED as 1.1.204 (v1.1.204 = b37bb65; docs/verification/2026-12-11-s175-release.md; MAINT-96 to MAINT-99, WU-11 to WU-15: Startup Clean all, Location, Open location and Target missing; Windows Update schedule, facilitators, server block, mode pill and chips; update download cleanup). Before: S174 RELEASED as 1.1.203 (v1.1.203 = 846b8e2; docs/verification/2026-12-10-s174-release.md; PREVIEW-56: Markdown, ebook parts and archive preview copies handled off the UI thread, cancellable preview extraction, one buffer per 3D frame; issue #43 P2, P10, P13, P14). Before: S173 RELEASED as 1.1.202 (v1.1.202 = 09cf1ae; PREVIEW-55: preview steps and viewer reading and decoding run on threads of their own, not the shared worker pool, issue #49; docs/verification/2026-12-10-s173-release.md). Before: S172 COMPLETE (TOOLS-12: the Paste as file checks run only in a Windows Sandbox guest, issue #32; test-only, no release; docs/verification/2026-12-10-s172-check.md). Before: S171 RELEASED as 1.1.201 (v1.1.201 = b88f4df; docs/verification/2026-12-10-s171-release.md; ACTIVITY-08: short recorded runs keep their command line, issue #12). Before: S170 RELEASED as 1.1.200 (NET-70: a short network service stop is recorded as a gap from the session stop to the next session start, issue #30). Before: S169 RELEASED as 1.1.199 (v1.1.199 = 30ad89e; docs/verification/2026-12-10-s169-release.md; CORE-46, MENU-13: the folder-size cache failure no longer ends Pathweft, issue #40; cold right-click submenus such as Send to are kept and filled when opened, issue #11). Before: S168 RELEASED as 1.1.198 (v1.1.198 = ba3a11d; docs/verification/2026-12-10-s168-release.md; COLS-10, MAINT-95: UTF-16 text no longer reads as MP3 audio, saved MP3 kinds read again; the Leftovers table fits without a horizontal scrollbar). Before: S167 RELEASED as 1.1.197 (v1.1.197 = 9d87f5b; docs/verification/2026-12-10-s167-release.md; NET-69, MAINT-94, OPUS-12, BROWSE-17, #46 items 12 to 14: the GlassWire rules move with progress, pills and tiles; uninstall, package and leftovers dialogs as rows with chips and an Uninstall results window; the Edit metadata review table; tag chips in Tags and notes). Earlier 2026-12-10/spec1.155: S166 RELEASED as 1.1.196 (v1.1.196 = ce77ec9; docs/verification/2026-12-10-s166-release.md; WU-07..WU-09 and WU-10 for them, #48: the Policies tab, the offline scan and manual download with install from folder; the S165 real-agent Windows Sandbox run). Earlier 2026-12-10/spec1.154: S165 RELEASED as 1.1.195 (v1.1.195 = 8344aba; docs/verification/2026-12-10-s165-release.md; WU-01..WU-06, #48: Maintenance → Windows Update rebuilt from the owner's WuMgr fork). Earlier 2026-12-10/spec1.153: S164 RELEASED as 1.1.194 (v1.1.194 = ad493e8; docs/verification/2026-12-10-s164-release.md; OPUS-11, #46 item 11: the Operation history window with state pills and a detail card). Earlier 2026-12-10/spec1.152: S163 RELEASED as 1.1.193 (v1.1.193 = eb6184d; docs/verification/2026-12-10-s163-release.md; MONITOR-32, #46 item 10: the System analysis detail bar with a range pill and state chips, and the investigation table with Signal chips, Started, Handles and Parent columns, KB/MB/GB working sets and slow-boot chips). Earlier 2026-12-09/spec1.151: S162 RELEASED as 1.1.192 (v1.1.192 = 2ca350f; docs/verification/2026-12-09-s162-release.md; MAINT-93, #46 item 9: the Maintenance status bar with a step bar during batches and coloured pills for summaries). Earlier 2026-12-09/spec1.150: S161 RELEASED as 1.1.191 (v1.1.191 = da38534; docs/verification/2026-12-09-s161-release.md; MAINT-92, #46 item 8: semantic dots in the Maintenance State, Result and Status cells and proportional bars behind Size). Earlier 2026-12-09/spec1.149: S160 RELEASED as 1.1.190 (v1.1.190 = 3d26049; docs/verification/2026-12-09-s160-release.md; NET-68, #46 items 15 and 7: bars and a new-apps badge on the Protect and Network Scanner widgets; the unshown New apps panel removed; #47 render crash fixed). Earlier 2026-12-09/spec1.148: S159 RELEASED as 1.1.189 (v1.1.189 = 8328765; docs/verification/2026-12-09-s159-release.md; MONITOR-31, #46 item 6: the RAM summary as a bar with a legend and a handle badge, Handle types as a panel of bars). Earlier 2026-12-09/spec1.147: S158 RELEASED as 1.1.188 (v1.1.188 = 340e332; docs/verification/2026-12-09-s158-release.md; NET-67, #46 item 5: the Rules report as tiles, an owner bar with a legend and a checklist with count badges). Earlier 2026-12-09/spec1.146: S157 RELEASED as 1.1.187 (v1.1.187 = a9634ad; docs/verification/2026-12-09-s157-release.md; DRIVE-03, #46 item 4: the physical drive's health in Performance > Drive I/O as a strip with a health pill, life and temperature bars and tiles). Earlier 2026-12-09/spec1.145: S156 RELEASED as 1.1.186 (v1.1.186 = 61f7c44; docs/verification/2026-12-09-s156-release.md; SERVICES-03, #46 item 3: the Pathweft index and Indexed contents on the Services page as chips, tiles, panels and progress bars). Earlier 2026-12-09/spec1.144: S155 RELEASED as 1.1.185 (v1.1.185 = efcb47a; docs/verification/2026-12-09-s155-release.md; PREVIEW-54: AngleSharp 1.11.1, AngleSharp.Css 1.6.0, HtmlSanitizer 11.0.88 for advisory GHSA-h5fx-ppwm-hhh5). Earlier 2026-12-09/spec1.143: S154 RELEASED as 1.1.184 (v1.1.184 = f58d8ec; docs/verification/2026-12-09-s154-release.md; MAINT-90 Security check rows with one registry value applied and restored through the maintenance journal, one or several at a time; MAINT-91 Why column and readable Why text). Earlier 2026-12-09/spec1.142: S153 RELEASED as 1.1.183 (v1.1.183 = b945fd71a44ee4f88040fdbb014452dbc49a83e4; docs/verification/2026-12-09-s153-release.md; PREVIEW-53 a preview still loading after 3 s says which step it waits on, with Try again, and slow loads are logged). Earlier 2026-12-09/spec1.141: S152 RELEASED as 1.1.182 (v1.1.182 = 639709aeaece6fcb8d90230249d77160bd63a5a4; docs/verification/2026-12-09-s152-release.md; BROWSE-16 a folder without its own sort takes the nearest sorted folder's above it). Earlier 2026-12-09/spec1.140: S151 RELEASED as 1.1.181 (v1.1.181 = a7dda1c114d6250f025472d960c7cfa144926856; docs/verification/2026-12-09-s151-release.md; SAB-31 pinned Start menu programs sorted by dragging; programs dropped on the pinned list pinned there). Earlier 2026-12-09/spec1.139: S150 RELEASED as 1.1.180 (v1.1.180 = 8802ae4; docs/verification/2026-12-09-s150-release.md; MAINT-88 every Maintenance category's details as labelled fields with chips; MAINT-89 the other five cards' breakdowns as bars and legends; issue #46 items 1 and 2). Earlier 2026-12-08/spec1.138: S149 RELEASED as 1.1.179 (v1.1.179 = 358ef50; docs/verification/2026-12-09-s149-release.md; MAINT-86 a reason and Windows' description for every Security check row, as fields; MAINT-87 the Windows apps card's managers as a bar and a legend that fits; owner on 1.1.178). Earlier 2026-12-08/spec1.137: S148 RELEASED as 1.1.178 (v1.1.178 = 9d55463; docs/verification/2026-12-08-s148-release.md; PREVIEW-52 folder preview rows get Windows' menu, opening, copying and dragging; owner on 1.1.177). Earlier 2026-12-08/spec1.136: S147 RELEASED as 1.1.177 (v1.1.177 = 8372d56; docs/verification/2026-12-08-s147-release.md; MAINT-83 toggles and highlights survive a rebuild; MAINT-84 one row for a program with an unknown version; MAINT-85 Windows apps card counts per package manager; owner on 1.1.176). Earlier 2026-12-08/spec1.135: S146 RELEASED as 1.1.176 (v1.1.176 = 9c69879; docs/verification/2026-12-08-s146-release.md; MAINT-81 one queue card per operation; MAINT-82 unknown-version updates off by default and Discover details say Version; PREVIEW-51 media seek crash; owner on 1.1.174). Earlier 2026-12-08/spec1.134: S145 RELEASED as 1.1.175 (v1.1.175 = fc2647d; docs/verification/2026-12-08-s145-release.md; MAINT-79: Installed actions follow toggles; package-manager-only apps uninstall through their manager; owner on 1.1.174). Earlier 2026-12-08/spec1.133: S144 RELEASED as 1.1.174 (v1.1.174 = c8829d1; docs/verification/2026-12-08-s144-release.md; MAINT-78: Discover marks installed results, separator search retry, status line counts changes; owner on 1.1.173). Earlier 2026-12-07/spec1.132: S143 RELEASED as 1.1.173 (v1.1.173 = 4a8ff1a; docs/verification/2026-12-07-s143-release.md; MAINT-74..MAINT-77: failed updates that removed the app, running apps, install folder and name retries; owner on 1.1.172). Earlier 2026-12-07/spec1.131: S142 RELEASED as 1.1.172 (v1.1.172 = 46008bf; docs/verification/2026-12-07-s142-release.md) (MAINT-73: Windows apps says it is checking while the managers list; PREVIEW-50: the maximized picture window crash; owner on 1.1.171). Earlier 2026-12-07/spec1.130: S141 RELEASED as 1.1.171 (v1.1.171 = 51d5872; docs/verification/2026-12-07-s141-release.md) (MAINT-69..MAINT-72, AUDIT-01, AUDIT-02: the operation queue panel, WinGet through the administrator session, update resolvers, the audit's confirmed fixes; deferred findings in #41-#45). Earlier 2026-12-07/spec1.129: Windows Search disabled on the host at the owner's request (S7's EVERYWHERE-04 and the Outlook part of EVERYWHERE-05 superseded). Earlier 2026-12-07/spec1.128: S140 RELEASED as 1.1.170 (v1.1.170 = 336ce00; docs/verification/2026-12-07-s140-release.md) (PREVIEW-47..PREVIEW-49: resizable picture in picture, preview arrows browse files; owner on 1.1.168). Earlier 2026-12-07/spec1.127: S139 RELEASED as 1.1.169 (v1.1.169 = 424ed3d; docs/verification/2026-12-07-s139-release.md) (MAINT-64..MAINT-68: Windows apps filter pane closed by default, whole select-all toggle, faster load, automatic fork detection; owner on 1.1.168). Earlier 2026-12-07/spec1.126: S138 RELEASED as 1.1.168 (v1.1.168 = 558c026; docs/verification/2026-12-07-s138-release.md) (MAINT-50..MAINT-63: Windows apps as a package manager across nine managers with My forks and ignored updates, P1a; P1b in a later stage, issue #39). Earlier 2026-12-07/spec1.125: S137 RELEASED as 1.1.167 (v1.1.167 = a416dcb; docs/verification/2026-12-07-s137-release.md) (PREVIEW-46, COLS-09, MAINT-80: .blend preview, column drag, Maintenance cards). Earlier 2026-12-07/spec1.124: S136 RELEASED as 1.1.166 (v1.1.166 = e6757d1; docs/verification/2026-12-07-s136-release.md) (NET-63..NET-66: owner on 1.1.165, the apps panel closed by default, Live Connections remembered, faster Columns, the expanded Protect row). Earlier 2026-12-07/spec1.123: S135 RELEASED as 1.1.165 (v1.1.165 = 36b15b9; docs/verification/2026-12-07-s135-release.md; SERVICES-02: owner on 1.1.164, the Services page's network monitor as interface instead of text). Earlier 2026-12-07/spec1.122: S134 RELEASED as 1.1.164 (v1.1.164 = 5dd1732; docs/verification/2026-12-07-s134-release.md; SERVICES-01: owner on 1.1.162, a Services page in Settings with the index and network monitor services' details and the index folders in one place). Earlier 2026-12-07/spec1.121: S133 RELEASED as 1.1.163 (v1.1.163 = a71ca79; docs/verification/2026-12-07-s133-release.md; NET-60..NET-62: unreadable programs and disconnected drives stay in the GlassWire move, a repair adds the rules the last move missed, the move card as a dialog). Earlier 2026-12-07/spec1.120: S132 RELEASED as 1.1.162 (v1.1.162 = 76fc134; SAB-30: the Start menu search lists the programs opened most first; docs/verification/2026-12-07-s132-release.md). Earlier 2026-12-06/spec1.119: S131 RELEASED as 1.1.161 (NET-57..NET-59: widgets usable at once, scanner palette, review mark in the Apps cell; docs/verification/2026-12-06-s131-release.md). Earlier 2026-12-06/spec1.118: S130 RELEASED as 1.1.160 (v1.1.160 = 8952df2; NET-53..NET-56: pin cards, soft curves, the GlassWire move's rule conditions and the switch). Earlier 2026-12-06/spec1.117: S129 RELEASED as 1.1.159 (v1.1.159 = b3370d0; NET-51, NET-52: owner on 1.1.158, the apps panel reopens and the map animates without Live Connections; arrows only while an arc draws in). Earlier 2026-12-06/spec1.116: S128 RELEASED as 1.1.158 (v1.1.158 = 62e880b; MONITOR-30: owner on 1.1.157, the cards rescale the whole recorded window, "this is not a music equializer"; a rolling 60-second window). Earlier 2026-12-06/spec1.115: S127 RELEASED as 1.1.157 (v1.1.157 = aef6390; COLS-08: owner on 1.1.156, "more delayed update issues", a folder's Content counts follow its size when its contents change). Earlier 2026-12-05/spec1.114: S126 RELEASED as 1.1.156 (v1.1.156 = 03165b5; docs/verification/2026-12-05-s126-release.md; NET-45..NET-50: the collapsible apps panel, map arrows and pulses, a crisp switch, a clicked country's hosts with apps, the map laid out as GlassWire's; SAB-29, issue #17: no avatar flash between right-column items; network service rebuilt; SAB-29 owner check after install). Earlier 2026-12-05/spec1.113: S125 RELEASED as 1.1.155 (NET-39..NET-44: world map, countries from shipped data, per-app Columns with WAN & LAN and export, Protect First Seen/Last Seen and row menu, scanner device names; NETWORK-MONITOR.md section 3f). Earlier 2026-12-05/spec1.112: S124 RELEASED as 1.1.154 (v1.1.154 = 3c08de5; docs/verification/2026-12-05-s124-release.md; PREVIEW-45: the floating preview window follows the preview toggle and hides instead of closing; DELIVERY-07: pathweft-netd.exe from the retained 1.1.153 build while native/pathweft-network is unchanged, issue #31). Earlier 2026-12-05/spec1.111: S120 RELEASED as 1.1.153 (v1.1.153 = c0c431f; docs/verification/2026-12-05-s120-release.md; owner on 1.1.152: "I want GlassWire but adapated to PathWeft to make it look native" and "the widgets should be 1 for Traffic Monitor, 1 for Glasswire Protect and 1 for Network scanner. And those would be our tab selectors"; NET-32..38: the empty view's pipe defect, a continuous widget graph, 24 Hours with Pause, widgets as tab selectors, Traffic Monitor and Protect as GlassWire's in Pathweft's look, Log dropped, a first Network Scanner; TOOLBAR-03: the toolbar stays enabled while only cards or widgets show; CORE-44 a shown folder moved, deleted or renamed elsewhere, CORE-45 type-to-find prefixes; PREVIEW-43 a double-clicked picture in the preview's window, PREVIEW-44 preview window close crash); next S124 countries and the map (#26), S122 Network Scanner discovery details (#25), S123 VirusTotal (#27) with Block all and firewall profiles (#28). Earlier 2026-12-05/spec1.110: S119 RELEASED as 1.1.152 (v1.1.152 = 9a6f93b; docs/verification/2026-12-05-s119-release.md; owner check after install) (owner on 1.1.151: "Since when clicking on the button directly opens any window?"; the Network button swaps the bottom strip to the network widgets and a widget opens the view, NET-30; widgets with the cards' height and scale, scope bars beside the figures, NET-31; Performance, Network and Maintenance as one special-mode template that disables every other toolbar command, TOOLBAR-02). Earlier 2026-12-05/spec1.109: S118 RELEASED as 1.1.151 (owner request on 1.1.150: the Network view as its own mode with three widgets after GlassWire's gauge and scope bars, a one-row header, GlassWire-style pills and the wired network icon, NET-26..29). Earlier 2026-12-04/spec1.108: S117 RELEASED as 1.1.150 (verification docs/verification/2026-12-04-s117-release.md; GitHub issue #29, owner "go ahead": the GlassWire rule migration with preview, check and undo under the owner's golden rule, and folder blocks, NET-23..25). Earlier 2026-12-04/spec1.107: S116 RELEASED as 1.1.149 (owner request after 1.1.148: a Network toolbar button and GlassWire-style Traffic Monitor, Protect and Log, NET-14..21; and the owner's rules optimizer, NET-22); verification docs/verification/2026-12-04-s116-release.md. Earlier 2026-12-04/spec1.106: S106 RELEASED as 1.1.148 (network monitor NET-01..13 from branch net1-network-monitor f97b8f5; the service crate links the C runtime statically as DELIVERY-06 requires; release build passes NetworkServiceRoot). Earlier 2026-12-04/spec1.106: S115 RELEASED as 1.1.147 (v1.1.147 = c28b390; docs/verification/2026-12-04-s115-release.md; owner report on 1.1.146: All Programs grey with nothing new, the accent fill; new programs get an accent dot, All Programs and folders a counter, SAB-08; issue #24: Default dark band and panel as StartAllBack's, SAB-07). Earlier 2026-12-04/spec1.105: S114 RELEASED as 1.1.146 (v1.1.146 = 4bafa87; docs/verification/2026-12-04-s114-release.md; issue #22: Windows 7's search box 223 x 24 with its frame drawn twice, SAB-27; issue #23: StartAllBack's new-program rule, new programs listed in the left column and drawn as StartAllBack's, SAB-08; owner check after install); Default dark glass over a black wallpaper tracked as issue #24. Earlier 2026-12-04/spec1.105: S114 IN PROGRESS for 1.1.146 (issue #22: Windows 7's search box 223 x 24 with its frame drawn twice, SAB-27; issue #23: StartAllBack's new-program rule, SAB-08). Earlier 2026-12-03/spec1.104: S112 RELEASED as 1.1.145 (v1.1.145 = 516ae4e; docs/verification/2026-12-03-s112-release.md; issue #21: SAB-27's glass, right column, separators, search box, placement and picture matched in the guest; SAB-28: Recent Items' icons and hover picture, no account flash between items; owner check after install); the Windows 7 search box edge (#22) and the new-programs rule (#23) tracked. Earlier 2026-12-03/spec1.104: S112 IN PROGRESS for 1.1.145 (issue #21: SAB-27's glass from StartAllBack's own glass routine, the right column's items and separators, the no-picture stand-in; SAB-28: owner report, blank icons and no picture change in Recent Items' menu). Earlier 2026-12-03/spec1.103: S113 RELEASED as 1.1.144 (docs/verification/2026-12-03-s113-release.md; DELIVERY-06, issue #19: the index service links the C runtime and installs, starts and answers in a clean guest without the Visual C++ runtime; owner check after install); next S112 (issue #21). Earlier 2026-12-03/spec1.102: S108 RELEASED as 1.1.143 (docs/verification/2026-12-03-s108-release.md; SAB-27: Pathweft-drawn Windows 7 and Plain8, the presets, issue #20's WinkeyFunction and Start_AskCortana; owner check after install); next issue #19, and S112 (issue #21: the themed styles' glass tone and right column against StartAllBack's). Earlier 2026-12-03/spec1.102: S110 RELEASED as 1.1.142 (v1.1.142 = 85a0d91; docs/verification/2026-12-03-s110-release.md; COLS-07, the Content column: folder and file counts with what needs administrator access, content kinds from the index service; owner check after install); next S108 (SAB-27, with issue #20's remaining two values). Earlier 2026-12-03/spec1.102: S111 RELEASED as 1.1.141 (v1.1.141 = 712a858; docs/verification/2026-12-03-s111-release.md; the Start menu page in Pathweft's theme; owner check after install); S110 IN PROGRESS for 1.1.142 (COLS-07, a Content column), then S108 (SAB-27, with issue #20's remaining two values). Earlier 2026-12-03/spec1.102: S107 RELEASED as 1.1.140 (v1.1.140 = 848813d; docs/verification/2026-12-03-s107-release.md; SAB-26, Pathweft's own Start menu settings in startmenu.txt, initialized once from StartAllBack; a Start menu page in Settings; owner check after install); S111 IN PROGRESS for 1.1.141 (owner report: the Start menu page in Pathweft's theme); S110 next for 1.1.142 (COLS-07, spec1.102, a Content column), then S108 (SAB-27, with issue #20's remaining two values). Earlier 2026-12-03/spec1.101: S107 built for 1.1.140 (SAB-26, Pathweft's own Start menu settings in startmenu.txt, initialized once from StartAllBack; a Start menu page in Settings); then S108 (SAB-27, with issue #20's remaining two values). Earlier 2026-12-03/spec1.101: S109 RELEASED as 1.1.139 (v1.1.139 = 7641c2a; docs/verification/2026-12-03-s109-release.md; COLS-06, a folder's date is the latest change inside it); next S107. Earlier 2026-12-03/spec1.100: S104 RELEASED as 1.1.138 (v1.1.138 = ce3d1e2; docs/verification/2026-12-03-s104-release.md); next S107 Pathweft's own Start menu settings initialized from StartAllBack (SAB-26, with issue #20), then S108 own styles (SAB-27); the S6e trial continues, then issue #19. Earlier 2026-12-03/spec1.99: S106 network monitor (GlassWire replacement, NET1: NET-01..13, docs/NETWORK-MONITOR.md) adopted, NOT STARTED, in its own thread beside the Start menu work; its first step is the NET-02 live ETW measurement. MONITOR-04 revised for the network service module. Earlier 2026-12-03/spec1.98: S104 light update from any of the last releases (LIGHT-05) for 1.1.138; next S6e trial continues, issue #20 (four StartAllBack settings), then issue #19. Earlier 2026-12-02/spec1.97: S103 RELEASED as 1.1.137 (v1.1.137; docs/verification/2026-12-02-s103-release.md; owner check after install) (SAB-22 menu centred with a centred taskbar; SAB-23 All Programs menu made once and kept; SAB-24 power menu leaves out the button's action; SAB-25 Customize the Start menu opens StartAllBack's settings); next S6e trial continues, then issue #19. Earlier 2026-12-02/spec1.96: S102 RELEASED as 1.1.136 (v1.1.136; docs/verification/2026-12-02-s102-release.md; owner check after install) (MAINT-49 leftover startup records listed as Leftover with Clean/Restore, several at once; packaged app names resolved from ms-resource references); next S6e trial continues, then issue #19. Earlier 2026-12-02/spec1.95: S101 RELEASED as 1.1.135 (v1.1.135; docs/verification/2026-12-02-s101-release.md; owner check after install) (MAINT-46 Startup lists packaged app startup tasks, approval records left without a source and other software's automatic services; MAINT-47 filter box placeholder and text aligned; MAINT-48 guidance catalog reviewed range extended to Windows build 26300; SAB-21 Start search results show their folder); next S6e trial continues, then issue #19. Earlier 2026-12-02/spec1.94: S100 RELEASED as 1.1.134 (v1.1.134; docs/verification/2026-12-02-s100-release.md; owner check after install) (SAB-19 All Programs row keeps its height after loading; SAB-20 power menu icons, separators and Windows Update items with the pending dot; MONITOR-28 pins in the Drive and Folder I/O tables; MONITOR-29 command lines of other accounts' processes); next S6e trial continues, then issue #19. Earlier 2026-12-02/spec1.93: S99 RELEASED as 1.1.133 (v1.1.133; docs/verification/2026-12-02-s99-release.md; owner check after install) (CORE-43: owner report, a folder Windows Update kept writing to starved the window; outside changes now re-read at most every 5 s, never overlapping, and Quit ends the process); next S6e trial continues, then issue #19. Earlier 2026-12-02/spec1.92: S98 RELEASED as 1.1.132 (v1.1.132; docs/verification/2026-12-02-s98-release.md; owner check after install) (SEARCH-13: owner request, the Start menu asks the index once typing pauses for half a second); next S6e trial continues, then issue #19. Earlier 2026-12-02/spec1.91: S97 RELEASED as 1.1.131 (v1.1.131; docs/verification/2026-12-02-s97-release.md; owner check after install) (SEARCH-12: owner report on 1.1.130, the Start menu search said the index connection was lost); next S6e trial continues, then issue #19. Earlier 2026-12-02/spec1.90: S96 RELEASED as 1.1.130 (v1.1.130; docs/verification/2026-12-02-s96-release.md; owner check after install) (SAB-18: owner report on 1.1.129, the menu changed height with a jump list); next S6e trial continues, then issue #19. Earlier 2026-12-01/spec1.89: S95 RELEASED as 1.1.129 (v1.1.129 = 43c24ee; docs/verification/2026-12-01-s95-release.md; owner check after install) (SAB-16, SAB-17, BROWSE-15: the owner's S6e trial reports on 1.1.128); next S6e trial continues, then issue #19. Earlier 2026-12-01/spec1.88: S94 RELEASED as 1.1.128 (v1.1.128 = f82e6e3; docs/verification/2026-12-01-s94-release.md; owner check after install) (UPDATE-05: owner report, the update window kept offering 1.1.126 after 1.1.127 was published and could not recheck); next S6e, then issue #19. Earlier 2026-12-01/spec1.87: S6f RELEASED as 1.1.127 (v1.1.127 = 6a3d9b1; docs/verification/2026-12-01-s6f-release.md; owner checks after install) (SAB-09: owner decision, the quick search popup folded into the Start menu; Ctrl+Alt+Space opens the menu's search with match switches, size and date, More and Space preview); next S6e, then issue #19 (index service needs VCRUNTIME140.dll, found by the S6f guest check). Earlier 2026-12-01/spec1.86: S91 RELEASED as 1.1.126 (v1.1.126 = d868295; docs/verification/2026-12-01-s91-release.md; owner check after install) (SAB-15: the Start menu fades in over 135 ms and out over 105 ms as StartAllBack's); next S6f (SAB-09), then S6e. Earlier 2026-12-01/spec1.85: S93 RELEASED as 1.1.125 (v1.1.125 = 2f72866; docs/verification/2026-12-01-s93-release.md; owner checks after install) (CORE-42: owner direction, the folder handler and its integration helper and the index service become update modules replaced only when they change; the index service keeps running through updates); next S91 (SAB-15), then S6f (SAB-09), then S6e. Earlier 2026-11-30/spec1.84: S92 RELEASED as 1.1.124 (BROWSE-14: owner request, right-click on Back and Forward lists the tab's earlier and later folders); next S91 (SAB-15), then S6f (SAB-09), then S6e. Earlier 2026-11-30/spec1.83: S90 RELEASED as 1.1.123 (SAB-14: owner report, the Start menu changed width without StartAllBack's transition); next S91 (SAB-15, the menu's fade in and out, found by the S90 analysis), then S6f (SAB-09), then S6e. Earlier 2026-11-30/spec1.82: S89 RELEASED as 1.1.122 (CORE-41: owner report, folder openings did nothing after Pathweft updates; PREVIEW-42: owner report, the preview held a file a move needed); next S6f (SAB-09), then S6e. Earlier 2026-11-30/spec1.81: S88 RELEASED as 1.1.121 (SAB-13: owner report on 1.1.120, All Programs waited for its list and a click outside did not close the menus); next S6f (SAB-09), then S6e, then S7. Earlier 2026-11-29/spec1.80: S87 RELEASED as 1.1.120; next S6f (SAB-09), then S6e, then S7 (SEARCH-11: owner report on 1.1.119, an indexed search listed a file his share no longer shows; every indexed hit is checked on disk in his session. MENU-12: owner request, every menu command has an icon and other programs' pictures follow the menu's colors), released as 1.1.120 before S6f. Earlier 2026-11-29/spec1.79: S86 RELEASED as 1.1.119 (v1.1.119 = 330c501; docs/verification/2026-11-29-s86-guest.md; SAB-12: owner reports on 1.1.118, icons and lists read in the background before the first opening, StartAllBack's cascading All Programs columns, wider menu while a jump list is open, 13 jump-list items); next S6f. Earlier 2026-11-29/spec1.78: S85 RELEASED as 1.1.118 (v1.1.118 = 142c2f4; docs/verification/2026-11-29-s85-guest.md; CORE-40, SAB-11: owner reports on 1.1.117, mouse freezes while the Start menu works, jump lists opening on hover, icons blinking, accent colour not followed; issue #18 moved here from S6f); next S6f. Earlier 2026-11-29/spec1.77: S84 RELEASED as 1.1.117 (v1.1.117 = 1970961; CORE-39, SAB-10: owner reports on 1.1.116, the sign-in start's maximized window threw and Explorer's folders did not open; the Start menu's program list scrolled; docs/verification/2026-11-29-s84-guest.md; SAB-10 not exercisable in the guest, owner check after install). Earlier 2026-11-28/spec1.76: S6d RELEASED as 1.1.116 (SAB-07 visual styles: StartAllBack's Default, Windows 7 and Plain8 styles, translucency, blur, light and dark, followed live; docs/verification/2026-11-28-s6d-guest.md; issues #16 and #17). Next S6f, then S6e. Earlier 2026-11-28/spec1.75: S83 RELEASED as 1.1.115 (SAB-08, issue #15 closed: jump-list arrows only for programs whose jump list has items; recent programs by actual use and the All Programs highlight kept by the owner's decision). S6f added (SAB-09, owner decision 2026-11-28: the quick search popup is folded into the Start menu), before the S6e trial. Earlier 2026-11-27/spec1.74: S6c RELEASED as 1.1.114 (v1.1.114 = 56963e1; docs/verification/2026-11-27-release-1.1.114.md), verified side by side on the owner's laptop (owner-allowed, replacing the Sandbox comparison blocked on llm-coordinator#58; docs/verification/2026-11-27-s6c-side-by-side.md), release 1.1.114: StartAllBack's icon sizes, sort order, glyph icons, user picture, power button default action (and its policy), search scope, recent-item tracking, jump-list length, pin list (StartPage2 Favorites, Windows' pin handler), custom folders, names, grouping and row height, followed live (StartMenuSettingsWatcher; the live change is checked in the S6d guest now that llm-coordinator#58 is fixed, Pin/Unpin through Windows' handler in the S6e owner trial). Next S6d (visual styles). Remaining differences tracked in issue #15 (recent programs, jump-list arrows, All Programs highlight). Inventory evidence: .local/research/startallback/s6c-guest-20261127. Earlier: S6a and S6b RELEASED as 1.1.113 (v1.1.113 = ea61765; docs/verification/2026-11-27-release-1.1.113.md): Pathweft's own Start menu beside StartAllBack, its contents, search, power and folder routing. Next S6c (layout and contents settings parity). S82 RELEASED as 1.1.112 (docs/verification/2026-11-27-release-1.1.112.md): TABS-09, the new-tab + right after the last tab. S81 RELEASED as 1.1.111 (docs/verification/2026-11-27-release-1.1.111.md): CORE-38, a search page of only hidden hits loads the next page. Next S6a. S80 RELEASED as 1.1.110 (docs/verification/2026-11-27-release-1.1.110.md): CORE-37, web pages open in the browser.  S79 RELEASED as 1.1.109 (docs/verification/2026-11-27-release-1.1.109.md): ACCESS-10, preview and editor with administrator access. S6 revised by the owner's decision of 2026-11-27 into a Pathweft-owned Start menu beside StartAllBack, sub-stages S6a-S6e with SAB-07 settings and visual-style parity; next after S79: S6a. Earlier 2026-11-26/spec1.69: S78 RELEASED as 1.1.108 (docs/verification/2026-11-26-release-1.1.108.md): PREVIEW-41, the preview inside the pane under its tabs, one picture-in-picture card per pane in two panes; CORE-36, the double-click guard; CORE-35 revised. Next after S78: S6, S7. Earlier 2026-11-26/spec1.68: S77 RELEASED as 1.1.107 (tag v1.1.107 = c52ff87; docs/verification/2026-11-26-release-1.1.107.md; existing 96/0 with the Loop checks, packaged checks ok after correction 1): PREVIEW-40, a Loop button in the media preview. Next: S6 (revision pending the owner's decision on a Pathweft-owned Start menu), S7. Earlier 2026-11-26/spec1.67: S76 RELEASED as 1.1.106 (tag v1.1.106 = f83f3fa; docs/verification/2026-11-26-release-1.1.106.md; browse 98/0, packaged checks ok): CORE-35, the preview pane's top moves the window; owner drag check after install.  Earlier 2026-11-26/spec1.66: S58 RELEASED as 1.1.105 (tag v1.1.105 = 2cd17c4; docs/verification/2026-11-26-release-1.1.105.md; browse 98/0, transfers 40/0, packaged checks ok): OPUS-09 batch embedded-metadata editing, matrix OPUS-09a, OPUS-10 measured (11 files of 11 formats in 177 ms). S75 RELEASED as 1.1.104 (tag v1.1.104 = 23412f2; docs/verification/2026-11-26-release-1.1.104.md; browse 71/0 with the busy-clipboard check, transfers 40/0, package checks 2508/0): CORE-34 (a text copy while another program holds the clipboard reports it instead of ending Pathweft; owner: "Did pathweft crash?"). S74 released as 1.1.103 (docs/verification/2026-11-25-release-1.1.103.md): RAR-06. Next after S58: S6, then S7.

Earlier 2026-11-25/spec1.64: S74 RELEASED as 1.1.103 (docs/verification/2026-11-25-release-1.1.103.md): RAR-06, rars 0.13.0 qualified (RarContracts 52/0, UnRAR, missing/incompatible DLL, package checks 2508/0; S4 UI trial not run: it uses the owner's clipboard). S73 released as 1.1.102 (docs/verification/2026-11-25-release-1.1.102.md): CORE-33. S72 released as 1.1.101; LIT preview is pending issue #14. Next: S58 (OPUS-09/10), then S6, S7.
Earlier 2026-11-24/spec1.61: S71 RELEASED as 1.1.100 (tag v1.1.100 = 4c934e2; docs/verification/2026-11-24-release-1.1.100.md): MONITOR-27, issue #13 (the live analysis's UI Automation cost: no window Name changes; the listening client adds 7.93 points against at most 9.80); the owner's installed window is measured after he installs. Next: S58. Earlier 2026-11-24/spec1.60: S70 RELEASED as 1.1.99 (tag v1.1.99 = 5b29e3e; docs/verification/2026-11-24-release-1.1.99.md): BROWSE-13, the address field suggests %variables% naming a folder (owner: "what I miss is any autocomplete suggestions" after typing %Lo). Earlier 2026-11-24/spec1.59: S69 RELEASED as 1.1.98 (tag v1.1.98 = aa16b6b; docs/verification/2026-11-24-release-1.1.98.md): index service IDX-20 (a folder root's index is saved and answers at once after a restart) and IDX-21 (a mapped network drive uses its share's store), owner: "Why is browsing M: so slow and lagging? Isn't everything indexed?". Pending: the owner's installed check (M: rows indexed; the share ready right after an update). Earlier 2026-11-24/spec1.59: S68 RELEASED as 1.1.97 (tag v1.1.97 = 4e3396b; docs/verification/2026-11-24-release-1.1.97.md): CORE-32, Analyze space reads the index with no timed disk fallbacks, and UPDATE-04, setup keeps a log and a failed update reopens Pathweft, which reports it (owner: "So it did crash on the other update"). Earlier 2026-11-24/spec1.58: S67 RELEASED as 1.1.96 (tag v1.1.96 = 2f3fd9c; docs/verification/2026-11-24-release-1.1.96.md): CORE-31, a view switch keeps Analyze space indexed (owner F5 test: instantaneous; the 7-minute walk was the view switch). Earlier 2026-11-24: S66 RELEASED as 1.1.95 (tag v1.1.95 = 1aee118; docs/verification/2026-11-24-release-1.1.95.md): index service IDX-03/IDX-08, administrator view keeps the index (owner report after installing 1.1.94). Earlier 2026-11-24/spec1.57: S65 RELEASED as 1.1.94 (tag v1.1.94 = ee0d9a1; docs/verification/2026-11-24-release-1.1.94.md): CORE-30, Analyze space is a snapshot refreshed by F5 (owner, after the 1.1.93 report); supersedes S64's watcher-driven refresh. Pending: the owner's installed 1.1.94 D:\ analysis (Indexed rows, quiet processor). Earlier 2026-11-23/spec1.56: S64 RELEASED as 1.1.93 (tag v1.1.93 = 6508f82; docs/verification/2026-11-23-release-1.1.93.md): CORE-29, Analyze space refreshes from the index after changes (owner report on D:\). Pending: the owner's installed 1.1.93 D:\ analysis showing Indexed rows and his window measured (1.1.92: 148.6% of one processor with the D:\ analysis open). Earlier 2026-11-23/spec1.55: S63 RELEASED as 1.1.92 (tag v1.1.92 = 413eefc; docs/verification/2026-11-23-release-1.1.92.md): MENU-11, other programs' "Send with ..." entries (Send with Tailscale...) in the item menu's Transfer group (owner request). S62 RELEASED as 1.1.91 (tag v1.1.91 = b4742fb; docs/verification/2026-11-23-release-1.1.91.md): CORE-28 folder sizing of busy drives, and the addendum: Analyze space waits for a loading index, the administrator analysis uses the index, the index service keeps sizes across NTFS record reuse. Pending: the owner's installed 1.1.91 window (below 10% of one processor with his C: panes once the index is ready; Analyze space on C: shows Indexed rows). S61 RELEASED as 1.1.90 (owner window measured: UI thread about 12%). Next: issue #13, then S58.
Earlier 2026-11-23/spec1.52: S60 RELEASED as 1.1.89 (tag v1.1.89 = 27af2f9; docs/verification/2026-11-23-release-1.1.89.md): MCP-08 get_index_status, get_content_status, get_content_state, search_files updating/updating_stores/elapsed_us, visible_only and locations, batched get_folder_size; performance-analysis 218/0, index-service 26/0, package checks 2,504/0, the MCP read-only against the installed index service. Limit: no content scope on this PC, so the installed service returned no location entries. Next: S58 (OPUS-09/10), then S6, S7.
Earlier 2026-11-22/spec1.51: S46b RELEASED as 1.1.88 (tag v1.1.88 = f44dff4; docs/verification/2026-11-22-release-1.1.88.md) with the 100 ms process-session flush (b0d2f97) and the parent-ended badge (f44dff4, owner report): package checks 2,502/0, self-test passed, private recorder run 2 kernel command lines, masking held, starting folders for every stored process over 250 ms, light package 1.1.87 to 1.1.88 (6 files, 18,873,608 bytes). Pending issue #12: 3 short runs had no command line (cause unconfirmed; its verification condition is in the issue). S59 COMPLETE: LIGHT-04's last criterion met by the owner's installed update 1.1.87 to 1.1.88 (2026-11-22 23:07): the activity recorder logged Pathweft-1.1.88-update.exe (light package) running about 130 s, no full setup.exe followed, and the installed product is 1.1.88+f44dff4. Next: S58 (owner go-ahead), then S6, S7.
Earlier 2026-11-22/spec1.51: ACTIVITY-07 (owner request 2026-11-22: command lines and starting folders in the activity recorder, secrets masked, store 1 GiB) is S46b ACTIVE, source ready for validation (not verified): ActivityRecorder.cs (kernel CommandLine from start/rundown, Clean, StartDirectory, texts table, 1 GiB limit with trim-and-retry; after the first private recorder run found no starting folder for processes under 2 s, a 100 ms flush of its process session), StartupTasks.cs (Instance suffix), ActivityQuery.cs (command_line, working_directory, root_command_line, old-store detection), SettingsWindow.xaml hint, HelpWindow.xaml.cs entry, App.xaml.cs self-test, tests/PackagedChecks/Performance131.cs store check; owner report 2026-11-22 (the parent-ended text looked like part of the process name): PerformanceProcesses.cs ProcessCell badge for CPU/RAM/GPU tables; release 1.1.88, which also carries LIGHT-04's first light update from 1.1.87.
Earlier 2026-11-21/spec1.50: MCP-07 recorded (agents reach the MCP through LLM Coordinator's Pathweft gate; docs only, no product change). S59 RELEASED as 1.1.87 (tag v1.1.87 = 25d2dac; docs/verification/2026-11-21-release-1.1.87.md) with UNDO-01 and HELP-01: package checks 2,498/0, self-test all passed, harness 136/136, light-update 17/17, menus-ui 222/0, index-service 26/26, indexed-sizes 5/5, workflows-22 55/55. Remaining for S59: LIGHT-04's owner installed update from 1.1.87 to 1.1.88 (the first light update; 1.1.86 downloads 1.1.87 whole), checked with that release. Next by the owner's order: S58 (OPUS-09 batch metadata), then S6, S7.
Earlier 2026-11-21/spec1.49: S59 ACTIVE; owner requests UNDO-01 (tab-scoped Undo) and HELP-01 (Help entries for every feature since 1.1.82) added to the 1.1.87 scope, source ready for validation (not verified): FileOps.cs LatestUndo/UndoTouches, ContextMenus.cs FolderMenu, App.xaml.cs self-test checks, HelpWindow.xaml.cs entries. The first 1.1.87 build chain stopped while the Coordinator's native runtime was not answering (attempt 6 queued since 02:55, never started); its app attempts would have built superseded source.
Earlier 2026-11-21/spec1.48: S59 ACTIVE, source ready for validation (not verified): LIGHT-01 scripts/New-LightUpdate.ps1 from build.ps1 -LightBaseManifest (diff, staged files, removal list, base/new check lists, logical base+package=new check, Pathweft-<v>-update.exe/.json in SHA256SUMS); installer/Pathweft.iss LightBase mode (only the generated removals, check of the base before changing anything, check of the written files, `--desktop-launch --full-update` fallback); LIGHT-02 Updater.Latest/Choose and UpdateDialog (choice, reason, size, cancellable check progress); LIGHT-03 App/DesktopLaunch/MainWindow --full-update continuation. Prepared checks: scripts/Invoke-UpdateProgressChecks.ps1 light cases (applies, changed file, other base) and DEBUG scenario light-update (LightUpdateVerification.cs). Validation: the gated 1.1.87 build, those checks, the usual scenarios, then release 1.1.87 with its light package from 1.1.86. LIGHT-04 wording revised prospectively from Windows Sandbox to the isolated per-user installer harness (spec 1.48).
Earlier 2026-11-20/spec1.47: owner decision: S59 (light update packages, LIGHT-01..04) is added after S22 and before S58. Order: S59, S58, S6, S7.
Earlier 2026-11-20/spec1.46: S22 COMPLETE: OPUS-01..08 released as 1.1.86 (tag v1.1.86 = 96ebb1d; docs/verification/2026-11-20-release-1.1.86.md). Next by the owner's order: S58 (OPUS-09 batch metadata), then S6, S7.
Earlier 2026-11-20/spec1.45: S19a COMPLETE: released as 1.1.83 (tag v1.1.83 = 6b62885; docs/verification/2026-11-20-release-1.1.83.md) with SPACE-01 and DELIVERY-05 (owner decision: framework-dependent on the .NET 10 Desktop Runtime, which Setup installs when missing; updates remove the runtime copy earlier releases left). Installed update from 1.1.82 verified 2026-11-20 (service registered in {app}\services\file_index and answering, old PathweftIndex folders and {app}\index gone, no runtime members in {app}, shared .NET 10.0.15 runtime loaded); S57 (1.1.82) COMPLETE by the same check. S19 COMPLETE with S19b: the content store in the index service (service thread, IS10, specified, not built yet) with Pathweft's worker, toggle, badges and results (this thread: implemented 2026-11-20, content-index 24/24 against a fake service, content-live 18/18 against a private IS10 instance), released as 1.1.84 (tag v1.1.84 = 31bfba4, with index-service 5980b69 merged as f0d777e; docs/verification/2026-11-20-release-1.1.84.md). Installed update from 1.1.83 verified 2026-11-20 (1.1.84+31bfba4, service in services\file_index answering protocol 2 with its content store, Index contents offered). S19 COMPLETE. 1.1.85 (tag v1.1.85 = 1855e29, docs/verification/2026-11-20-release-1.1.85.md) fixes WIDGET-03: the Ctrl+Alt+Space popup no longer raises or activates the folder window; the owner's installed shortcut check is pending. Spec 1.46: S22 ACTIVE (owner go 2026-11-20) for OPUS-01..08; OPUS-09 moved to S58. Next S22, then S58, S6, S7.
Earlier 2026-11-19/spec1.40: S21 (browsing productivity, BROWSE-01..12) COMPLETE: design decisions in SPECIFICATION.md (S21 design decisions); validated and released in 1.1.81 with MONITOR-25 (owner proposal 2026-11-19: top-centre process filter for graph and table, Pause): tag v1.1.81 = 7f9bfd1, browse 68/0 and regression scenarios clean, package checks 2496/0 (docs/verification/2026-11-19-release-1.1.81.md). Installed update verified: Program Files\Pathweft reports 1.1.81+7f9bfd1 and matches the portable zip file for file (11,340 identical; only unins000.* added, portable.txt absent), so the 1.1.80 [InstallDelete] pending issue is closed; the index service matches and runs. Next by the owner's order: S19. Pending issue for the next release: an indexed subfolder size can lag a fresh write (SpaceScan takes it without a freshness check; seen once in the Sizing119 package check, passed on rerun). Previous: S56 (replace Everything with the Pathweft index service, SEARCH-09; owner request 2026-11-19, before S21; index-service merged at ef3f204 as 2c82aee) COMPLETE: 1.1.80 released (tag ed56333) and verified after install (live-indexed-sizes 6/0, space 39/0, repeated folder-size check 8/8; docs/verification/2026-11-19-release-1.1.80.md); Everything uninstalled. Pending issue for the next release: Setup's new [InstallDelete] removes members earlier releases left in {app} (bundled Everything, Everything SDK, old versioned .NET DAC); verify with the next release's installed update that none remain. Next by the owner's order: S21.
Earlier 2026-11-18/spec1.38: S55 (fixed shell handler file names, SHELL-06; owner request before S21) COMPLETE in verified 1.1.79 (verification/2026-11-18-release-1.1.79.md). Next by the owner's order: S21.
Earlier 2026-11-18/spec1.37: S54 (Pathweft index service integration: SEARCH-06..08, with the merged index service; IDX-10 memory target open as the owner's call) COMPLETE in verified 1.1.78 (verification/2026-11-18-release-1.1.78.md). Next by the owner's order: S21. S50 (details columns, file hashes and Copy details: COLS-01..05, HASH-01..04, COPY-01..02, with TABS-08 Duplicate tab and + / Ctrl+T at This PC, and SEARCH-05 revision 2026-11-18) COMPLETE in verified 1.1.77 (verification/2026-11-18-release-1.1.77.md). S20 (PowerToys file tools TOOLS-01..10, with ARCHIVE-13/14) COMPLETE in verified 1.1.76 (verification/2026-11-18-release-1.1.76.md). S49H (space analysis keeps its tab, Delete removes rows at once, SPACE-11) COMPLETE in verified 1.1.75 (verification/2026-11-17-release-1.1.75.md). S49G (Compress... settings dialog, ARCHIVE-12) COMPLETE in verified 1.1.74 (verification/2026-11-17-release-1.1.74.md). S49F (MENU-10, ARCHIVE-11, UPDATE-03) COMPLETE in verified 1.1.73. Owner order: S49 -> S20 -> S21 -> S19 -> S22 -> S6 -> S7.
Earlier 2026-11-16/spec1.29: S4P (archive parity, issue #9: ARCHIVE-06..10, TRANSFER-19, BIN-01, SPACE-10) was released in 1.1.71 (COMPLETE; verification/2026-11-16-release-1.1.71.md).
Earlier 2026-11-15/spec1.28: S12b (TRES-05..08, issue #8, with SHELL-05, the folder-router hand-off fix 8f607e4) was released in 1.1.70 (COMPLETE);
TRES-06/07 mutation checks need a disposable tresor from the owner. S19 follows S12b.
Earlier 2026-11-15/spec1.26: S48b (MCP-06, administrator-only reads through the administrator session) is COMPLETE, published as 1.1.69 (ecbf1ac);
evidence verification/2026-11-15-release-1.1.69.md; its installed-copy elevated read awaits the owner's update.
S48 (read-only MCP expansion, MCP-01..05, with MONITOR-24 and PREVIEW-39 #4) is COMPLETE, published as 1.1.68 (044bd03). Release evidence: verification/2026-11-15-release-1.1.68.md.
Delivered since S47: 1.1.65 (6f6cc3f); 1.1.67 (880b95f) with MONITOR-23 (#5), SEARCH-05 (#6), TRANSFER-18, SPACE-09 and
ACCESS-08 (#7); 1.1.66 was built but never published (stale packaged check). ACCESS-08's prompt-free start awaits its
first use on the installed copy. S12 (Tresorit investigation) is COMPLETE: research/S12-TRESORIT.md, follow-up proposed as issue #8. Then S12b; next: S19 (selected-folder content indexing). S46 deferrals #1-#3 stay due before the final stage closes.

Current 2026-11-10/S45: S44 and S45 are COMPLETE. SHELL-04 and DELIVERY-04
passed protected Program Files installation and ACL checks, x64/x86 machine COM
ownership, opted-in route and profile migration, normal and packaged callers,
the actual Codex and Helium actions, protected update/restart, uninstall and
restoration, rollback by reinstalling the published package, and independent
normal v1.1.51 release/installed readback. The 1.1.49 installation was retired
through its own uninstaller during migration; the published v1.1.50 installer
remains available as the prior-version recovery package. See
[2026-11-10-s45-delivery.md](verification/2026-11-10-s45-delivery.md). No blocker
or tracked deferral remains.

QA review 2026-11-11 (Claude session, source-only): a deep review of the implemented source fixed
unhandled-exception paths in the administrator session, Maintenance clean, Ferry jobs, archive release,
update cancel, Settings, drive health, administrator and archive listing, the preview host and the
performance sampler; the single-instance listener now survives a dropped client; MultiRename rejects
trailing-dot names; Scoop cleanup now preserves a version whose .exe is running (write-access probe)
instead of partially deleting it. A follow-up bounds package-manager cache counts, rejects CONIN$/CONOUT$
archive entry names and guards This PC breadcrumb drive enumeration. Gated Debug and Release builds, Release --selftest and a
focused running-.exe Scoop test (version preserved while running, removed after exit) passed.
Accepted by the user: Ferry Overwrite replaces the existing target directly; a cancelled or failed
overwrite does not restore the original (no hidden temporary copy, which would double disk use and work).
The remaining QA findings were fixed for normal release 1.1.52 at the user's request: Setup's desktop
result channel connect and the child's wait are bounded (2 minutes) while the result stays untimed;
the single-instance hand-off refuses a listener owned by another account (owner must be this user or,
for this user's elevated window, Administrators); storage-move results are written atomically (the
location pointer already was); the Maintenance journal mutex carries a this-user/SYSTEM ACL so normal
and elevated windows share it; the Release elevated worker accepts only this profile's Maintenance
journal and review folder; the editor saves a symbolic link's final target. Normal v1.1.52/308ad07
was published, its six assets verified against the local package, and the user updated from within the app.

Current 2026-11-12/spec1.16: S46 is COMPLETE through normal v1.1.59/eaf0e26 (published, six assets verified; Sandbox C:-only, UAC-off fresh install passed; installed startup UAC approve and in-app 1.1.58->1.1.59 update passed). Tracked deferrals (user decision 2026-11-12: not blockers, deferred with zero impact to the closure of the final stage of the full plan): (a) one sign-out/sign-in start-order readback (#1); (b) the multi-day MCP activity history compared with AppControl before any removal recommendation (history accrues from 2026-11-11) (#2) - DONE 2026-11-15, recorded in the S46 evidence document: 99.98% start coverage, monitoring replaceable, enforcement not; (c) Maintenance recognition observed on the installed build (code inspection only so far) (#3). Verification condition: each is read back from the installed build's logs/activity store and recorded in verification/2026-11-11-s46-activity.md before the final stage closes. History: 1.1.59 fixes a startup crash on PCs without D: (CORE-17 first data drive, found by a clean Sandbox install), quotes Copy path (FILEUI-05) and counts hidden items in the footer (FILEUI-04); 1.1.58 applies one command-bar rule (TOOLBAR-01); 1.1.57 limits the shield to file browsing (ACCESS-06); 1.1.56 hardens updates (Setup copies the versioned shell handler first and holds Global\PathweftSetup, during which the router opens folders in Windows; the window tolerates a missing handler) after an interrupted 1.1.55 update left the app crashing at start; 1.1.55 fixes 1.1.54's Settings crash and missing post-update reopen (a missing task surfaced as FileNotFoundException); 1.1.54 released with ACCESS-04, LAUNCH-01 and ACTIVITY-01..05 (burst 0.018% normalized CPU, 26 MiB peak private memory at 4,850 starts/minute, no loss; docs/verification/2026-11-11-s46-activity.md). ACTIVITY-06 done: installed task registration, uninstall removal (Sandbox), real-build burst, startup UAC cancel; Maintenance recognition by code inspection. Startup UAC approve passed 2026-11-12 20:43; the rest became the tracked deferrals above. Plan: (1) ACCESS-04 startup request and passive Performance view; (2) LAUNCH-01 logon tasks with normal priority and Run-value migration; (3) ACTIVITY-01/03 elevated recorder task and activity store; (4) ACTIVITY-02 workload roll-up; (5) ACTIVITY-05 MCP tools; (6) ACTIVITY-04/06 burst budget, qualification and normal release, then a multi-day comparison with AppControl before recommending its removal. Later, separately: read-only MCP expansion (Maintenance, files, boot/changes) and a Windows tweaks review by objective.

Current 2026-11-11/spec1.14: S25 is COMPLETE for normal release 1.1.53 (findings fixed or rejected with reasons,
measured before/after in docs/verification/2026-11-11-s25-ui-review.md). It was widened at the user's request into a full UI QA review
(performance and design), an improvement round and an elegant animation enrichment round (UIQA-01..03,
MOTION-01..04). Plan: (1) rendered and source review with measured baselines; (2) findings list,
each fixed or rejected with a reason; (3) design and performance fixes through the shared owners;
(4) motion through Motion.cs; (5) rendered/measured acceptance, then one normal release.
Build stages: `s25-baseline` (Debug review harness S25Verification.cs: renders of every main surface per
theme/layout and in-process timings of ordinary browsing paths, run before any fix), `s25-refinement`
(design, performance and motion source changes, re-run of the same harness for before/after),
`s25-tuning` (corrections for any path the s25-refinement run measured as regressed, re-measured
with the same harness), `s25-qualification` (harness precision on a loaded host: idle control, five runs for
the short paths and frame pacing inside each transition window, then the final Debug measurement) and `s25-release` (normal 1.1.53 package, checks and publication).

Historical S45 investigation: after the protected 1.1.50 migration and a fresh Helium
restart, the exact completed PDF exists and the enabled Show in folder control
dispatches its native Show request for download 858, but Pathweft remains hidden
with no new tab. The same Windows API from an independent process opens and
selects that PDF when given canonical shell IDs.
The user restored the desktop and the managed administrator gate completed the
Process Monitor trace. At the click, Helium successfully queries the PDF, but
the trace contains no Pathweft launch. Chromium's exact desktop parser and
absolute item sequence returns E_ABORT against installed 1.1.50. Pathweft's
FolderView joined that absolute item to its folder again. The native correction
accepts an absolute item only when it resolves inside the registered folder;
relative and Chromium forms now pass the private x64/x86 shell test. The installed
Chromium-form probe now returns S_OK, and the user confirmed the real Helium
Show in folder action opened Downloads with the PDF selected. The protected
update returned zero and restarted the desktop app. Final delivery is recorded
above.

The first 1.1.51 candidate installed its files but hung while restoring the
desktop Win+E helper: the medium-integrity child completed the helper work and
then crashed with UnauthorizedAccessException writing to an elevated named
pipe. The exact waiting pipe received a failure result through the managed
administrator broker, allowing Setup to exit without terminating either process.
Setup nevertheless returned zero after a post-install exception. The correction
puts the result pipe in the desktop child and makes Setup return a nonzero custom
exit code if integration or restart fails. This candidate does not pass S45.
The installed native probe also exposed a second browser identity mismatch:
Chromium's desktop parser gives the Downloads known folder a distinct PIDL from
the canonical shell parser. A private test against the actual Downloads folder
shows that registering both identities lets the Chromium call select the PDF.
  The next protected installer correctly returned exit 9 rather than falsely
  acknowledging success, but its medium-integrity result child found the pipe
  disconnected. The elevated broker and medium child have the same user SID;
  elevation changes the token owner to Administrators. .NET's
  `PipeOptions.CurrentUserOnly` client compares token and pipe owners, so it
  rejects this legitimate connection. The correction checks the pipe's owner
  against the actual signed-in user SID, then reads the child result. Its managed
  build and protected installer passed; Setup logged integration restoration and
  desktop restart, and returned exit 0. The installed browser action passed.

S45 migration checkpoint: normal 1.1.50 was published with six downloaded and
hash-verified assets at 46096fa. Its protected installer and machine class
passed Program Files ACL and Codex package-context readback. The first migration
preflight exposed two PowerShell script defects (untranslated built-in App
Package ACL identities and ambiguous null-conditional parsing) before any old
installation change. The corrected script then retired the old copy, restored
the opted-in routes and agent, and verified preserved profile file hashes.
The correction shipped in normal 1.1.51. Codex's actual Playground action passed
in protected 1.1.50; the final published 1.1.51 installation passed both live
Codex and Helium actions. Final release evidence is recorded above.

Historical 2026-11-10/S44 checkpoint (superseded by the verified 1.1.49
installation above): S41-S43 remain COMPLETE. S44 covers MAINT-20..24 and
the normal corrective release. It is BLOCKED on its installed-update criterion;
no stage is ACTIVE. It resumes when the user chooses Quit from the installed
Pathweft tray menu. Remove manual Refresh and
generic Analyze, refresh cached categories on activation without delaying the
tab, re-review Cleanup after actions, and keep technical details out of its
table summaries. Show Recommendation only in Windows tweaks, where its catalog
covers the rows; Startup, Services and Windows apps keep exact matched advice
in selected assessments. Subordinate inactive Performance, disable the Explorer-only
administrator shield in Maintenance and route protected reviews/actions through
Maintenance's independent elevated session. Acceptance requires the owned external-change/cleanup/UI
workflow, delivered-package verification, independent published-asset readback
and installed 1.1.49 verification. Normal 1.1.48 was published and its six
assets independently downloaded with matching hashes; installed ProductVersion
is 1.1.48, but its Npm cache Clean ends at zero because the manager's own logs
invalidate the whole-root comparison. MAINT-24 requires exact `_cacache` review,
truthful manager-command progress and a verified corrective delivery. The
owned Npm fixture, full Maintenance UI workflow and actual delivered package
passed; normal 1.1.49 is published with all six assets. Installed 1.1.48 is
still running with Close to tray enabled: a normal close hid its window, so the
installer was not launched. This external blocker affects only installed
1.1.49 update/readback. The user was asked to choose Quit from Pathweft's tray
menu; after exit, run the prepared exact 1.1.49 setup, read installed version
and app result, then close S44. No tracked deferral is open.
The bundled guidance has 40 reviewed tweak rules, but no general Startup rule;
the sole installed Startup advice is Pathweft's exact-command match. The pinned
Win11Debloat and SysOptimizer imports do not qualify arbitrary Run entries,
scheduled tasks, or the current installed app list for a blanket recommendation.
Previous source checkpoint: automatic category activation and post-clean review,
concise Cleanup summaries and tweak-only Recommendation headers compiled. The
2026-11-10 Explorer-only shield correction is now integrated but not yet compiled;
independent Maintenance elevation, the delivered package, publication and installed
behavior remain unverified.

Current2026-11-10: S41-S43 are COMPLETE. S43's four qualified native actions
and exclusion of unsupported managers passed the owned Maintenance UI trial
(220 checks), the delivered package probe (1,193 checks), release-source audit
and downloaded-asset SHA-256 readback. Normal v1.1.47 at c275de26 is published
at https://github.com/Darkaxt/Pathweft/releases/tag/v1.1.47. Its built-in
updater replaced installed 1.1.46; all 11,309 installed members match the
independently downloaded release manifest, the uninstall entry reports 1.1.47,
the original profile path was retained, both app processes restarted and the
installed --selftest exited 0. No ACTIVE stage, blocker or tracked deferral.

Previous2026-11-09: S41 and S42 are COMPLETE after normal v1.1.46 publication
and installed readback. S43 is the sole ACTIVE stage. The installed 1.1.46
Cleanup UI exposed seven unusable placeholder rows, a NuGet HTTP cache flag
without count or size, and a false missing-Python result for the installed
Scoop Python. The user's correction requires real supported actions without
placeholder rows. Source now targets four installed native cache actions, counts
and sizes NuGet HTTP files, sizes the Pip and Npm caches, and resolves Scoop
Python when the app's PATH is stale. Source integration, managed build, actual
UI/native read-only checks, independent package verification, normal v1.1.47
publication and installed readback remain. No tracked deferral is open.
Source ready for validation: the S43 table, manager discovery, reviewed counts
and byte estimates, changed-cache rejection, cleanup result reporting, owned
fixture and delivered-package assertions are wired in source. The seven
excluded managers remain documented without cleanup rows. No known source
implementation gap remains. The first compilation will use one Coordinator-owned
integrated Debug, Release Publish and independent-probe tree against the
committed v1.1.47 source; actual UI, native read-only inventory, package and
installed correctness are unverified until those checks complete.
Integrated ticket `15b17f87457117bfebabbaa3f093ce5b` completed managed
Debug and Release Publish compilation on attempt 4, workflow
`b21c49d120a34b2a6e9aa2122d685fcb`, with native exit 0 and verified tree
exit. The first actual hidden Maintenance trial passed the new Scoop ReadOnly,
manager-cache and cached Startup checks, then failed on Startup header reversal.
The trial raised a click before laying out the newly replaced GridView header;
the old assertion accepted the default Name sort as proof of its first click.
The DEBUG fixture now realizes each category before header clicks and requires
the first click to change direction. Corrected managed workflow
`622528e0838a88bce0c7ab1d12c6c677` completed Debug and Release Publish
with native exit 0 and verified tree exit. Its full 216-criterion hidden
Maintenance trial passed with no failure. Final package scripts now consume a
managed prebuilt independent assembly probe, avoiding an unmanaged .NET build
inside package verification. Source/release/probe rebuild, package and normal
1.1.46 publication/installed verification remain. The user's 20-second limit
applies to Scoop deletion only.

Previous2026-11-09: S43 was BLOCKED at compiled acceptance for MAINT-19.
Coordinator 0.26.1 is active and the integrated S41-S43 build receipt
`15b17f87457117bfebabbaa3f093ce5b` was admitted. Debug workflow
`7ee8b69f79faeb380373c9c81cb8a428` restored the project, then was
stopped at 18.5 seconds after the assistant misapplied the user's 20-second
Scoop-deletion limit to compilation; it exited
with a verified empty process tree and no compiled result. Release workflow
`c7e2c2be244b4c04bd8581cba4e3b20b` failed before launch because the
.NET gate accepts `dotnet build`, not `dotnet publish`. Its failure-linked
correction can declare a Release build, but that build and packaging remain
unrun. The cancelled Debug target cannot be corrected as a failed attempt;
resolve its admission through the Coordinator's supported owner route without
replaying or disguising the consumed ticket. The user's clarification removes
the build duration limit; allow the properly admitted build to complete.
The 1.1.46 release is absent and the installed app is still 1.1.45. The
original S41 receipt `194fa54cbc569b5cb29534bbe68aeec1` and its rejection
history remain intact. No stage is ACTIVE and no tracked deferral exists.

Previous2026-11-09: S43 was BLOCKED on the 0.26.0 gate admission defect.
UniGetUI enables eleven managers besides Scoop. Its installed 2026.3.3 API exposes no cache-clean action for
them despite newer upstream documentation. Native manager contracts are now
integrated in source for Chocolatey expired user HTTP entries, Npm package
cache, Pip HTTP/wheel cache and .NET Tool's NuGet HTTP cache; seven other
managers show explicit unavailable reasons. WinGet's installer download
location is the user's `D:/Downloads`, so it is not a cleanup target. The
native commands run in an owned process tree, with reviewed cache recheck and
post-action readback. The DEBUG owned contract fixture is prepared but unrun;
actual UI/resource behavior and final delivery remain unverified. The source
diff passes whitespace checks and is ready for compiled validation. The same
original managed gate ticket rejects before compiler dispatch, so S43 is parked
with S41/S42. See [manager review](verification/2026-11-09-manager-cleanup.md).
S42 is parked BLOCKED on the same managed-build admission as S41: its cached Startup
navigation and native regression checks are committed but uncompiled. No other
ACTIVE stage or tracked deferral.

Previous2026-11-09: S42 was ACTIVE for MAINT-18. The Startup transition was
rereading its Windows sources despite Overview having already loaded them for
the summary cards. Source now presents those cached rows on tab selection and
shows the selected empty table/loading state if the cache is absent. Refresh
and post-action loading still reread Windows. Actual UI timing, freshness and
combined release acceptance remain. S41 is parked BLOCKED on its original
managed-build ticket below; S42 has no dependency on a compiled S41 result for
source implementation. No second ACTIVE stage or tracked deferral.

Current2026-11-09: S41 is BLOCKED on the managed .NET compilation boundary.
The 1.1.46 source correction and owned ReadOnly-file fixture are present, but
Coordinator build ticket `194fa54cbc569b5cb29534bbe68aeec1` rejects exact
Debug attempt 1 before a workflow starts with `BUILD_INPUTS_CHANGED`; the
source pins match their files, and the same native rejection occurs with the
issued command/environment through the supported wrapper. `build-status`
reports no workflow or compiler result. The supported correction path requires
a failed workflow identity, which the predispatch rejection did not create.
Inspection of the installed 0.26.0 native client and its source at `2cbd031`
identified the cause: execution constructs an empty environment while the
issued check contains the declared build environment. An independently owned
0.26.1/`26ff1e1` candidate binds the issued environment and has passed package
verification, but its install is awaiting broker consent in its original owner
session. Separately, S42/S43 modified original pinned source documents, so the
old ticket's source digest is now stale. Do not create a replacement S41 scope
or bypass its correction history; resolve the original receipt through a
supported owner path after the Coordinator repair is installed.
This external gate condition blocks compiled fixture acceptance, final commit,
1.1.46 packaging/publication and installed readback. Resolve the original
ticket through the Coordinator's supported owner path; do not run a competing
direct build. The 15 user-reported host obsolete folders are now absent,
current bindings and six persist roots remain, and installed 1.1.45 passed
member/profile/routing readback. No other ACTIVE stage or tracked deferral.

Previous correction2026-11-09: S41 remained ACTIVE. Normal 1.1.45/113ae07 was
published with six hash-matched assets, independently downloaded and source
verified, then installed with 11,309 matching members, unchanged profile and
22 live shell values. Its exact host retry removed 14 of 15 reviewed obsolete
versions in 14.5 seconds. The sole MSYS2 residual stopped at a regular ReadOnly
`cacerts` file after partial deletion; current bindings and six persistent
targets remain intact. Correct direct deletion's ReadOnly recovery, verify an
owned fixture, deliver and installed-verify 1.1.46, then remove the exact
remaining residual. No other ACTIVE stage or tracked deferral.

Current correction2026-11-09: S41 is ACTIVE again for the installed MAINT-17
ReadOnly-junction regression. Live Cleanup completed 3 of 18 versions and
skipped 15 at persistent-data junction names with access denied. All 15 names
are ReadOnly junctions into Scoop persist. An owned NTFS reproduction and the
app's unfixed red trial confirmed nonrecursive .NET deletion fails on the link.
The corrected owned Maintenance trial passes ReadOnly-junction removal with the
persistent target unchanged, genuine busy/current failures, cancellation and UI
integration. Prepare, independently verify, publish and installed-verify normal
1.1.45, then retry the user's remaining reviewed host obsolete versions. No
other ACTIVE stage or tracked deferral.

Current closure2026-11-09: S41 is COMPLETE. The user superseded the earlier
executable-only preflight with direct deletion; the 23.217-second preflight
for 18 host candidates is gone. Owned-fixture UI verifies immediate deletion,
locked-member/incomplete reporting, cancellation, current-binding and
persistent-link protection. Normal1.1.44/a88da1d is published with six
hash-verified assets; independent package/source/native/application checks and
installed readback pass. The installed 11,309 members match the release;
settings/editor hashes and live routing are verified. Exact spent scratch and
obsolete local release copies are transactionally cleaned. No host Scoop
package was deleted as a test. No S41 blocker, tracked deferral or ACTIVE stage.

Previous delivery2026-11-09: S41 was BLOCKED only on installed verification.
Normal v1.1.43 at 7c26ab4 is published with six assets; final local and
independently downloaded packages pass source/package/application checks,
including real Everything search, compact popup, Maintenance and Office.
Owned-fixture MAINT-17 UI and host read-only timing acceptance passed below.
Obsolete local dist1.1.41/1.1.42 matched their published assets before exact
transactional removal; spent D:/E: scratch has been cleaned. Installed 1.1.41
is still running from D:/Tools/Pathweft. External blocker: its update/readback
criterion remains unsatisfied until the user closes it or authorizes closing
that live session. Resume S41 for the actual update, member/identity/profile
readback and final reconciliation. No other ACTIVE stage or tracked deferral;
do not claim installed parity from package verification.

Previous correction2026-11-09: S41 remains ACTIVE through final delivery.
MAINT-17 source and owned-fixture UI acceptance pass: Everything index misses
remain candidates without recursive fallback; consumer checks are batched;
Clean presents modeless progress/cancellation and permits navigation. The
started-folder cancellation test finishes that version and stops before the
next. Actual host read-only timing finds18 candidates in72ms, indexed sizes in
about1s, and batched consumer detection in23.5s. No host Scoop mutation.
Final/independent1.1.42 package acceptance, publication, installed verification
and cleanup remain. Published1.1.41's independent popup search failed because
Everything was not responding; a later original-consumer query passes but does
not explain the earlier failure. Preserve it and require unchanged full checks.
No host Scoop mutation, other ACTIVE stage or tracked deferral.

Delivery checkpoint2026-11-09: normal1.1.42/dd8d730 is published with six
hash-verified assets and passed local package checks. Its independently
downloaded package reproduces two availability defects: an intermittent
Office snapshot sharing violation on close and repeatable search rejection
from the advisory Everything hung-window check. The official asynchronous SDK
contract and read-only CLI query establish the latter as a Pathweft preflight
error. Remove that check and verify final/independent1.1.43 before S41 closure.
Office owner and transient-lock cause remain under investigation; do not mask
its package assertion. No host Scoop mutation or live-app closure.

Previous correction2026-11-09: S41 remains ACTIVE for final1.1.41 delivery.
Actual UI196476/result0 verifies Everything-based version estimates without
Restart Manager or deletion manifests, whole obsolete-folder removal with
current/active/external-data preservation, cards-first Maintenance, category/file
navigation during analysis/drainage, visible neutral eye and stable disk state.
Read-only host Scoop inventory returned34 versions/4,814,387,987 bytes in1,764ms,
fully indexed, without consumer registration. Native guest4340 donor-action and
exact Restore evidence remains applicable. Independent1.1.40/session78571 finished
result0; its spent retrieval/extraction and hash-verified obsolete local releases
were transactionally cleaned. Require final and independently downloaded1.1.41
package checks and publication. No external blocker, deferral or other ACTIVE stage.

Previous checkpoint2026-11-09: S39 COMPLETE: source98992 and guest4040/build26100;
normal1.1.38/5df239e final235436/independent233852 pass. Installed230000 verifies
11,305 members, ready restarted main232036/helper213028,22 routes and unchanged
profile/shortcut identity. Spent scratch and obsolete local dist1.1.37 are cleaned.
S40 COMPLETE through actual UI204416 for MAINT-12..13: direct actions, Startup
double-click/exact Restore, selection/Copy, ignored header/blank gestures and busy
gates with themed layouts. No required refactor. S41 ACTIVE: native guest4340
checks all24 adopted donor actions and exact Restore; actual UI205736 verifies
40-action catalog, compact complete details, exact guidance, Scoop cleanup and
active/current/persistent/changed-member preservation. MAINT-16 additionally
corrects read-only inspection/navigation gating, native Scoop cancellation and
the inherited Hidden command. Current UI213476 passes the full event-held scan,
native registration cancellation, category-result binding, cancellation ownership
and repeat-entry workflows. Normal1.1.39
is published; its final package passed but the independent popup assertion
failed. Unchanged delivered-widget recheck226712 passes with actual indexed
README results and its original row style; the first failure remains unexplained,
not claimed repaired. Corrected1.1.40 must pass full final and independent
delivery checks. No external blocker or tracked deferral.
S25 remains NOT STARTED. Native scratch D:/Temp/pathweft-s40 uses D for native/
small-file I/O; clean each spent output after its last consumer exits.

Current2026-11-08: S38 is COMPLETE at the user's explicit source-only boundary
after the already completed source/native/UI checks205020 and226536, and consumer
compilation. Exact cleanup5817d834423e7809b825b2c1e98a7395 removed26 retained-release
checksum-matching obsolete setup downloads,8,906,892,051 bytes. No further build,
package, version bump or release is authorized for this fix. Profile location
is unchanged. Spent build/test scratch is cleaned. The user-requested workplace
cleanup removes48,002,348,829 bytes of hash-matching published release copies and
5,586,164,979 bytes of superseded evidence; current delivery and reusable inputs
remain. STORAGE-LIFECYCLE.md replaces blanket local retention. Final source
commit follows; no other stage is activated. See verification/2026-11-08-s38-storage.md.

Initial S38 investigation (historical):
Evidence:26 updater setup files in the exact relocated Runtime/Temp; Download
only discards failed transfers. Expanded tree reads await the entire prior
scan, and changed cache measurements share the terminal Incomplete state with
unreadable subtrees. Remaining acceptance: lifecycle correction, responsive
direct membership, accurate states, real regression verification, exact legacy
cleanup and final verified release. The subsequent user instruction replaces
that release boundary with source-only completion. Initial internal blockers:
no tracked deferral. Preserve current profile and unrelated runtime consumers.

Current2026-11-08: S36 COMPLETE for ACCESS-04..05 through actual hidden UI161520
and helper198244: typed pane denial/action/ribbon, protected root and expanded
branch analysis mode changes, no privileged-row restoration and natural lifecycle.
Themes/scales/narrow and existing resource budgets pass. See verification/2026-11-08-s36-access.md.
S37 is COMPLETE. Normal1.1.37/6097ce4 is
published with six verified assets. Final application233952 and independently
downloaded199512 pass source/native/self-test/application acceptance. A retained
first-pass Office recovery sharing violation has no identified holder; focused
crash/cancel/close226780 and the full unchanged delivered application pass. No
renderer patch or root-cause repair is claimed. User-updated installed readback
222108 verifies11,305 matching members, restarted main234396/helper230560,
readiness,22 routes and preserved profile/shortcut identity. Exact spent
verification/download/installed-check scratch is cleaned through the helper.
No ACTIVE stage, blocker, tracked deferral or required refactor remains.

Prepublication source acceptance: DRIVE-01..02 source/native/UI
acceptance passes final UI187912 and approved UI176888/helper230364. Captured
elevated WMI DBNull conversion failure is corrected at the missing-value boundary;
actual shared helper health/read/analysis/editor/Cleanup/I/O reuse and natural
retirement pass. CPU/memory budgets, historical moment/range, physical identity,
virtual/network refusal, two-real-drive navigation and dark/light/scaled/narrow
layouts pass. Full specialist166052 remains applicable to unchanged paths;
the final delivered consumer compiles. Historical candidate186008 predates the
narrow correction and is not final delivery. Subsequent clean-source1.1.37
packaging, native/application/source checks, normal publication, independent
retrieval and installed readback are recorded above. No source blocker, tracked
deferral or concurrent implementation stage. Failed and successful evidence is
retained; spent candidate and native-test scratch is transactionally cleaned.
S35 is COMPLETE and remains included without an icon-only release. S37 owns the
combined release; no intermediate S36 publication.

Previous2026-11-08: S35 COMPLETE for CORE-25 source-only accents through actual
UI206648. Palette changes, glyph details/neutral outlines, themes/scales/DPI,
actual Hidden/pane/preview and file commands pass. No remaining source criterion,
blocker, tracked deferral or required refactor. No icon-only publication/version
bump. No stage ACTIVE. Establish separate S36 for the subsequently requested
protected-folder denial UX and analyzer administrator-mode qualification.

Delivery2026-11-08: S34 and S30 COMPLETE. Normal1.1.36/12807d2 is published;
final197288 and independent227432 pass source/native/self-test/application checks.
Installed readback236392 verifies11,305 matching members, restarted ready
main236072/helper123040,22 routes and preserved profile/shortcut identity.
Diagnostic scratch is transactionally cleaned. No blocker, tracked deferral or
required consolidation remains. No stage ACTIVE. Older records below are historical.

Current2026-11-08: S34 COMPLETE for MAINT-06..07 source/integration acceptance
through actual UI232500: automatic incremental/cancellable Cleanup queue,
numeric/bidirectional sorting across five tables, retained selection/reviews,
exact cleanup/restore and dark/light100/150-percent/narrow layouts. No blocker,
tracked deferral or required consolidation. S30 is now the single ACTIVE stage
for the renewed reusable administrator-toggle request. ACCESS-01..03 implementation,
real privilege/lifecycle/resource qualification now pass in UI218544 with helper235336:
protected browser/analysis/editor saves, concurrent-read admission, Cleanup/I/O reuse,
denial, exact owner/non-owner and natural retirement. UI229196 verifies compact toolbar
themes/scales and existing file commands; Maintenance234920 passes integrated queue/sort.
Final integrated release and independent/installed readback remain acceptance blockers.
The unpublished first1.1.36 package's independent header consumer was corrected
and now asserts actual sorted values. A transient Office temporary-file lock was
retained; twelve repeated fallback close cycles pass without a renderer patch.
The replacement committed package still requires full final acceptance.
No intermediate S34 publication. S30 owns final delivery. See verification/2026-11-08-s30-access.md.

Previous 2026-11-08: S31 COMPLETE through installed1.1.34 readback233140:
11,305 matching members, restarted main232344/helper233336, ready event,22 routes
and preserved profile/shortcut identity. Normal publication and independent
checks remain verified. S33 is COMPLETE for MAINT-01..05: shared
table busy-state palette, Startup source/type/action coverage, all installed
services and Performance command ownership. Source app134872 and native guest3620
pass affected table/native/workflow criteria; see verification/2026-11-08-s33-maintenance.md.
Normal1.1.35/2f62564 is published; final211320 and independent230548 pass native,
self-test and actual application acceptance. Installed readback203112 verifies
11,305 matching members, restarted main231460/helper207140, readiness,22 routes
and preserved profile/shortcut identity. Diagnostic scratch is cleaned. No stage
is ACTIVE.
No tracked deferral. S32 COMPLETE and
S30 NOT STARTED. No live user startup/service settings will be changed by tests.

Previous 2026-11-08: S32 COMPLETE for the user-authorized source-only ADOPT-01..06
outcome: five bottom Maintenance summary tabs, scoped native actions/exact
restore, app charts, boot/changes/insights and selected-query reports. Actual
Maintenance172948, adoption177288, history162888, Performance128464,
resource166776 and disposable native guest4300 pass. Reconciliation and limits:
verification/2026-11-08-s32-maintenance.md. No source blocker, tracked deferral
or required refactor remains. Natural close passes with a pending chart UI
presentation, draining background reads without awaiting the UI. No stage ACTIVE.
S31 delivery remains BLOCKED by the explicit
pre-release pause; do not publish/install. S30 NOT STARTED.
Network and hardware monitoring remain excluded. The user's profile is preserved.

Previous 2026-11-08: S31 BLOCKED by the user's explicit pre-release pause.
MONITOR-21 source/integration/resource acceptance passes: the recording switch
and setting are removed, startup/tray collection and saving are automatic,
hover/moment/range/app facts work, retention/capacity/WAL/migration/reopen/MCP
and existing layouts/lifecycle pass. Full app182592, final focused113480,
self-test152916 and resource181064 supply inspected evidence; the independent
consumer sources compile. See verification/2026-11-08-s31-automatic-history.md.
Remaining S31 criteria are publication, independently retrieved package checks
and installed delivery verification. Their external execution boundary is the
user's pause, not a technical failure. Resume S31 delivery when the user resumes;
do not start S30 or publish/install now. No stage is ACTIVE, no source blocker or
tracked deferral remains. The closure below is historical.

Historical 2026-11-08: S31 COMPLETE for MONITOR-17..20.
Source/integration/background acceptance now passes: app176784 measures cards,
expanded inspection and tray cost; final focused trialb8168940 passes the themed
filter/checkmarks, real WMI metadata, identity/pins, range recovery and natural
exit; resource19744 passes aggregate/recording/full-hour bounds and card switches.
Local donor comparison is recorded in SYSOPTIMIZER-PERFORMANCE-COMPARISON.md.
Normal 1.1.33 from 97e6cd2 is published with six hash-verified assets. Final
application 12344 and independently downloaded application 113332 pass source,
native, self-test and full application acceptance. Installed readback183244
verifies 11,304 files, restarted main182512/helper181108, readiness, 22 routes
and preserved shortcut/profile identity. S30 NOT STARTED; no tracked deferral
or required refactor. No stage is ACTIVE.
The persistent-only query defect and process inspection requirements are repaired
and verified. No acceptance blocker remains. S29 closure below
is historical.

Current2026-11-08: S29 COMPLETE for MONITOR-14..16 through normal1.1.32/2f3b1cd.
Source163416 passes graph moment/range/events -> linked facts -> reset/navigation/
back, routed keyboard/wheel, identity/gap/error, themed/scaled rendering and natural
lifecycle checks. Resource8824 observes expanded CPU0.454% normalized/138MiB
private, tray0.025%, without retained growth. Final165444 and independent175768
pass complete source/native/self-test/application checks; six published assets
match. Installed171532 verifies11,304 members, restarted main158024/helper169160,
readiness,22 routes and preserved shortcut/profile. The earlier shell-DLL load
attempt preceded actual setup completion; the final readback followed owner exit.
Evidence/releases retained; spent scratch transactionally cleaned. All assigned
criteria pass, no blockers or tracked deferrals. Closure review retains one
history/sampler owner; no required refactor. No stage ACTIVE. S30, S25 and
maintenance remain NOT STARTED.

Previous closure2026-11-08: S28 COMPLETE through normal1.1.31/e8dc64f. Native170636 passes real CPU/GPU/file
attribution, focus, navigation, tray and exact worker/session retirement;
protected request0ecad834edd14848bf3b40068299c752/ticket25 launched and exited0.
The earlier ticket24 expired without launching and is historical. Source116416
and analysis130208 pass the integrated browser/history/MCP workflows, actual
scrolled return, themes/scales, identity/retention/limit/gap and storage-error
shutdown checks. Resource172048 passes: recording0.1093% normalized CPU,
448KiB private growth, with existing off-mode/ring limits preserved. Installed
readback179008 verifies11,304 matching members, restarted main169944/helper169508,
readiness,22 routes and preserved shortcut/profile identity. Normal1.1.31/
e8dc64f is published with six checksum-verified assets. Final92112 and independent
download163252 pass complete source/native/application checks. All MONITOR-09..13
criteria pass; no blocker, required refactor or tracked deferral remains. No stage
is ACTIVE; S25 and maintenance
remain NOT STARTED. See
verification/2026-11-07-s28-system-analysis.md.
Exact D:/Temp/pathweft-s28 native/build scratch uses D: for sustained small-file
I/O and was transactionally cleaned after its final consumer. Installed-check
scratch was cleaned through transactioned7cd4770b60779ee597a2f9df543d49 with no errors.

Current2026-11-07: S27 COMPLETE through normal1.1.30/659691f. MONITOR-06..08
pass source104260, native160216 and sampler115172: actual counters/RAM,
statistics-height five-card dark/light100/150% narrow/wide layouts, automatic
folder-scope/navigation/visibility/lifecycle and numerical resource budgets.
Final154828 and independently retrieved168072 pass source/native/application
and actual short/hour/gapped rendered graph acceptance. Installed159192 verifies
11,301 matching members, restarted main174956/helper174452, readiness,22 routes
and preserved shortcut/profile identity. No blocker or tracked deferral remains.
Refactor assessment: existing collector/panel/worker ownership remains cohesive;
no required abstraction or restructuring. Retain evidence and transactionally
clean spent scratch. No stage is ACTIVE; S25 remains NOT STARTED.
SysOptimizer performance/MCP research is separate; security, DNS and app management
are excluded. Later adoption must fit existing Pathweft cards, detail layout,
themes/type/spacing and narrow/high-DPI behavior as requested by the user.

Previous closure2026-11-07: S26 COMPLETE through normal1.1.29/d66f0c6. Final163400 and
independent retrieved174916 pass corresponding-source/native/application checks.
Installed164052 verifies11,301 members, restarted main111432/helper157636,
readiness,22 routes and preserved identity/profile. Upstream8ceb281 ancestry and
CodeQL42392128695 pass; alert1's false-positive disposition is read back and
scanning remains enabled. All assigned criteria pass; no blocker/deferral. No
stage is ACTIVE. Evidence retained; generated scratch transactionally cleaned.

Historical checkpoint2026-11-07: S18 COMPLETE through normal1.1.28/cc9f0ea. Final and
independently downloaded packages pass source/native/application workflows;
installed readback152724 verifies11,301 members, restarted main173864/helper171780,
helper readiness,22 routes and preserved Darkaxt.Pathweft/profile identity.
All MONITOR-01..05/CORE-25..27 criteria pass; no blocker or tracked deferral.
S26 is now the only ACTIVE stage for the explicitly requested thirteen-commit
upstream sync through8ceb281 and code-scanning alert1. Static assessment shows
the alert's optional Monaco importScripts configuration is app-owned, unset and
unreachable from opened file/Markdown contents; GitHub false-positive dismissal
was written and read back, with the rule retained. Remaining: integrated merge,
affected real transfer/undo/filter/search/icon acceptance, final source/package
verification, commit, normal publication and independent/applicable installed
delivery. Preserve fork identity and omit upstream promotional changes.
S25 and later stages remain NOT STARTED.

S26 source checkpoint: application113800/restart163084 pass integrated native
move/Undo (including later additions, original-location collisions and partial
failure), exact Windows recycling/restoration, durable startup history, rename
rollback, unified query contracts and virtualized Drop bin. Native containing-
volume lookup and existing compact action styling are retained. See the exact
adoption/security record in docs/verification/2026-11-07-s26-upstream.md.
S26 remains ACTIVE for clean merge/package/native/runtime acceptance, normal
1.1.29 publication, independent retrieval and applicable installed verification.

Historical qualification2026-11-07: S18 was ACTIVE. The current native and
cross-integrity request8639b6fca3344a1bbb211db3c56587b8/ticket20 passed actual
attribution/focus/scope/cleanup and active/idle budgets. Worker171800 exited0
naturally after medium client171624 disposed it. The shutdown self-join and
scope acknowledgement race are corrected and requalified. CORE-26 now follows
the user's outer-pane edge and faint-opacity ribbon refinement; CORE-27 keeps
the current address color over a black loading track without replacing input.
Final UI app173512 verifies the faint ribbon's outer-pane edge alignment and
pending-read input/loading workflow; the user accepts its rendered appearance.
Candidate package app170864 passes complete native/self-test/application and
delivered counter/toggle/annual-resource workflows.
Remaining acceptance: final committed package/source/app
qualification, commit, normal release, independent retrieval and applicable
installed verification. No tracked deferral; S25 stays NOT STARTED.
Earlier qualification checkpoints below are historical, not current blockers.

Earlier qualification2026-11-07: S18 was ACTIVE, resumed when the user returned.
Native request900eaac1ed8541d087aa3a85e1646757/ticket13 completed successfully:
real CPU/GPU/file attribution, focus/scope transitions and owned cleanup pass.
Remaining detailed qualification covers medium-client/elevated-worker IPC and
measured trace cost. The user also requested removing the duplicate address-bar
capacity strip; preserve archive context, sidebar/lower capacity and real loading.
Independent source/artwork/resource checks are already complete.
MONITOR-01..05/CORE-25 are the current scope; S24 remains COMPLETE and S25 stays
NOT STARTED. CORE-26/27 add the user-directed strip removal, centered read-only
corner ribbon and address-background loading with draft/caret preservation.
The owned worker shutdown self-join and the in-flight scope acknowledgement race
are current-stage corrections; actual lifecycle requalification remains required.
Complete one real workflow: shared Windows aggregate collection ->
toolbar toggle/cards -> current path/device/GPU details -> focused folder trace
and truthful privilege handling -> tray/reopen history and scope cleanup.
Then finish all sources/states/resources/UI qualification, twelve actual
ImageGen banners and packaged annual selection; reconcile and deliver one
normal independently downloaded/applicably installed verified release.
Huashu uses existing StatCard/command/auxiliary references; the design contract
and numerical collection budgets are in the specification. Internal acceptance
blockers: native attributed-I/O/focus/lifecycle qualification, its measured cost
and final package/delivery qualification.
Source checks verify the toolbar/cards/tables, actual aggregate sources, tray
history, hour bound, pane ownership and light/dark100/150% layouts. Twelve
ImageGen banners render centered and select by release month across years.
Debug/Release compilation and Release self-test pass; the independent package
consumer compiles but awaits a delivered package. The isolated
sampler meets the initial CPU/memory budgets, and non-admin I/O reports actual
access denial. Native focus/ETW qualification is externally pending: Coordinator
request6d675d773db2494aaf8ba495572ef098 was not launched because fullscreen quiet
mode rejected it. Resume that exact test after user readiness/approval; no
automatic retry or bypass. No tracked deferral. Native/small-file task scratch is
D:/Temp/pathweft-s18 (D: required for native/build sustained I/O), registered for
transactional cleanup after each consumer exits; final assets/evidence stay in
the repository. The current app/native build is the preserved input for that
pending test. S18 is the only ACTIVE stage.
Do not change installed settings or start S25. See
verification/2026-11-07-s18-performance.md for evidence and remaining criteria.

Planning refinement2026-11-07: S18 is NOT STARTED. MONITOR-01/04/05 now require
the Task Manager Performance icon with active state, a shared bounded rolling
hour of CPU/GPU/drive-unit I/O while Pathweft runs in the tray, demand-driven
attribution and folder I/O only while its widget is focused. This supersedes
the earlier visible-only aggregate sampling rule. Qualify idle cost, retention,
session/sleep gaps, focus release and collector ownership; no collector runs now.
S25 Summary-card motion is NOT STARTED after S18 and before S12: upward card
entry/pane squeeze, Statistics/Performance rotation, reversible non-blocking
transitions and reduced-motion behavior. S25 owns motion acceptance and its later
delivery; S18 has no motion prerequisite. No stage is ACTIVE. Remaining order:
S18 -> S25 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.

Next-release companion2026-11-07: CORE-25 is NOT STARTED, assigned to S18's
next planned release. Generate twelve distinct monthly changelog banners with
ImageGen in a consistent Pathweft style and the existing960:170 presentation;
bundle and qualify all January–December selections by release month, including
year rollover. Inspect each asset and actual packaged rendering. No image
generation, implementation or stage activation occurs in this plan-only update;
S24 remains COMPLETE and no stage is ACTIVE.

Current2026-11-07: S24 is COMPLETE for the requested transfer progress refinement
(TRANSFER-17), before S18. Root cause: the concurrent-copy template renders a
secondary CurrentFraction track that is always zero; Fluent glyph and text runs
share an unsuitable baseline. Final source acceptance45728/113412 passes actual
visible-ink alignment, progress/counter/header/action layout, real transfer
lifecycle/error/conflict behavior and rendered themes/scaling/minimum width.
Normal1.1.27/6b294cf is published with all six assets. Final99016 and independently
downloaded85284 pass actual source/native/application qualification. Installed
readback99016 verifies11,287 matching members, restarted main90828/helper89284,
readiness,22 owned routes and preserved shortcut/profile identity. All assigned
acceptance criteria pass; no remaining blocker or tracked deferral. No stage is
ACTIVE and S18 is not activated.
Native/build/test scratch: exact D:/Temp/pathweft-transfer-progress and
D:/Temp/pathweft-transfer-progress-delivery for sustained native/small-file I/O;
register and clean disposable output after its last consumer. S18 stays NOT STARTED.

Previous closure2026-11-07: S16 is COMPLETE through installed1.1.26 acceptance.
All CRAFT-01..07/CORE-24 criteria pass with
no required blocker or tracked deferral. Final110748, independent42084 and
installed108640 establish delivery; see the S16 verification record.
The following implementation sequence records the completed authorized work.
CRAFT-01..07 and
CORE-24 are authoritative. Execute complete workflows sequentially: Office core
refresh/extraction; Photo; Vector; Fig; PDF extraction/comparison; icon sizing;
combined integration/source reconciliation; one normal final release with
independent and applicable installed verification. These are work units within
S16, not concurrent ACTIVE stages or separate publication checkpoints.

Acceptance satisfied at source: refreshed Office cores retain actual declared
formats/navigation, sidebar/Space/widget/archive ownership, source/MOTW and
single-attempt LibreOffice crash recovery. Located Office extraction passes
bounded Unicode continuations, native coordinates, empty/protected/malformed
input, actual sent-response cancellation and subsequent rendering/worker exit.
Old/new representative pagination/geometry matches; six rasters are identical,
one Excel page differs at31 pixels with unchanged inspected content/layout.
Native/source hashes, locks and selected Office graphs are recorded.
Photo source workflow96640 also passes actual native/PSD/PSB layer composition,
located Unicode/type-layer extraction, image-only/malformed states, sent-response
cancellation, all three preview hosts, archive/disable behavior and source/MOTW/
worker exit. Independent merged-image references retain inspected content/layout;
recorded raster differences are not concealed by a new tolerance gate.
Vector source workflow11704 passes actual native/SVG/SVGZ/PDF-AI artboards,
located imported Unicode text/continuations, cancellation, all three hosts,
archive/disable and source/MOTW/native exit. Inspected layout and exact sampled
solid-fill reference colors pass; legacy AI/EPS limits are explicit. Spent trials
and fixture executables were cleaned after evidence retention.
Fig source workflow97564 also passes native/Figma frame rendering, located text,
all hosts/archive/thumbnail priority, cancellation/source/MOTW and actual exit;
the exact stable-Rust donor compatibility edit is recorded reproducibly.
PDF source workflow98700 passes actual optional rendering and located extraction,
Unicode/order, empty/image-only/protected/malformed inputs, all hosts/archive,
cancellation and native exit. Windows remains the default. CORE-24 source icon
footprint/contrast and actual packaged native/WPF identity checks pass.
Selected source/dependency/license/advisory and Windows import review now passes;
all seven native builds/format/extraction/resource workflows are recorded in
docs/verification/2026-11-06-s16-craft.md. Combined candidate consumer106552
passes all seven core/extraction workflows and the existing application/native
checks. Actual executable icons at32/40/48/64px pass transparency/contrast and
visual inspection. Normal1.1.26/0856498 is published; actual final110748 and
independently downloaded42084 pass complete source/native/application checks.
All six remote assets, digests and exact source/tag identity pass readback.
Installed108640 verifies11,287 members, restarted main106840/helper84768, helper
readiness,22 owned routes and preserved Windows/shortcut/profile identity.
Acceptance remaining: none. No blockers or tracked deferrals. S19 indexing remains NOT STARTED and
consumes the extraction contract later. Native/source/build scratch uses exact
D:/Temp/pathweft-s16 paths for sustained small-file I/O; cleanup follows actual
last consumers. No installed Craft/Coordinator change; Pathweft was adopted
through the user's normal updater, with read-only installed verification.

Historical next-release refinement2026-11-06: CORE-24 was NOT STARTED, assigned alongside
S16 for the next planned release. Enlarge the taskbar icon's visible artwork
approximately10-15% relative to1.1.25, preserving the folder/compass design,
transparency, unclipped bounds and Windows identity. Acceptance requires actual
packaged taskbar/small-size display-scale checks. No implementation or stage
activation is authorized by this planning update; existing stage order remains.

Current2026-11-06: S23 Missing-folder tab recovery is COMPLETE for CORE-23 and
affected CORE/LIFE/DELIVERY behavior. Source92776 and actual Release consumer93428
verify nearest-existing ancestor recovery, selected header/list, keyboard/external
activation, restored pin/order/settings identity, archive/UNC preservation and
actual access-denied behavior. All original integrated consumer assertions pass.
The corrected consumer restores its isolated initial folder; no assertion was
weakened. Normal v1.1.25/11e5d292 is published with all six required assets;
independent downloaded-source/native/app verification passes in consumer87644.
Installed readback94548 verifies10674 matching members, restarted main78384/
helper59432, helper readiness,22 owned routes and preserved shortcut/profile
identity. The user confirms the updated behavior. All acceptance criteria pass;
none remain, no blocker or tracked deferral remains, and no stage is ACTIVE.
S16/S18/S12/S19/S20/S21/S22/S6/S7 remain unactivated.

Plan addition2026-11-06: S22 - Focused file workflow enhancements is NOT STARTED
immediately after Linux-inspired S21 and before S6. OPUS-01..10 register named
project workspaces, paired navigation, expandable/flat browsing, persistent
collections, operation history and listing export, followed by lower-priority
aliases, image marking and batch embedded-metadata/timestamp editing. Prefer
focused implementation in existing Pathweft owners; bounded REA only for a
concrete unresolved behavior/interoperability question, with qualified artifacts
and retained evidence before adoption. No installed Opus dependency or generic
framework. No criteria verified, stage activated, blocker asserted unresolvable
or tracked deferral introduced. Documentation only; remaining order:
S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.

Plan addition2026-11-06: S21 - Browsing productivity and smart destinations is
NOT STARTED after S20 and before S22. BROWSE-01..12 register the accepted Linux
suggestions and unified address dropdown: recent/pinned/open-tab/saved-query/path
matches; saved searches; configurable actions; per-folder profiles; recursive
comparison/reviewed sync; tags/ratings/comments; embedded synchronized terminal;
direct SSH/SFTP/WebDAV; temporary current-list filtering; and native link tools.
Reuse existing working features/owners, preserve address drafts/focus and user/
remote data, and qualify actual storage/runtime/protocol/resource boundaries.
No criteria are verified, no unresolvable blocker or tracked deferral is claimed,
and no stage is ACTIVE. This request updates documents only. Remaining order:
S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.

Plan addition2026-11-06: S20 - Integrated PowerToys file tools is NOT STARTED
after S19 and before S21. TOOLS-01..09 cover source-borrowed PowerRename, File
Locksmith, Image Resizer, OCR, Registry Preview, deterministic Advanced Paste
and lower-priority New+. Keep them in Pathweft's own commands/previews/operation
lifecycle, without installed PowerToys, runner, hooks or endpoint dependencies.
No acceptance criteria are satisfied; extraction, compatibility, dependency terms
and resource costs remain to qualify. No blocker is claimed unresolvable and no
tracked deferral is introduced. This request registers the stage only; no stage
is ACTIVE. The subsequent S21 request registers the Linux-inspired findings.

Plan addition2026-11-06: S19 - Selected-folder content indexing is NOT STARTED,
immediately after S12. CONTENT-01..06 cover a folder toolbar toggle, current-index
magnifier badges, qualified Craft/plain-text extraction, lean strings/location
storage without retained whole-document text, periodic metadata reconciliation
and cloud-cache independence. SQLite FTS5 remains a candidate requiring actual
qualification. No implementation/extraction criterion is satisfied; extractor APIs,
query granularity, metadata reliability and resource budgets remain unresolved.
This is documentation only; no indexer, schedule, download or settings change.
No tracked deferral or ACTIVE stage is introduced.

Plan addition2026-11-06: S18 - Contextual performance monitoring is NOT STARTED,
between S16 and S12. Remaining execution order: S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.
MONITOR-01..05 cover the Statistics/Performance toggle, four contextual cards,
Resource Monitor-inspired process/file details, qualified measurements and bounded
visible-only collection. This is documentation-only authorization; no stage is
activated and no collector/helper/system configuration is changed. No criteria
are satisfied yet; source/privilege feasibility and resource budgets must be
resolved before implementation acceptance. No tracked deferral is introduced.

Current delivery2026-11-06: S17 COMPLETE through the user-owned installed1.1.24
update and readback35716. Normal v1.1.24 is published
at abacf4171f753616dd50ac2233b58df364036692 with all six required assets.
Independent retrieval verifies asset hashes, corresponding sources, native
x86/x64 routing and actual app-host selftest. Full actual consumer57492 passes
the original assertions against the downloaded application; only its initial
folders were isolated and additional search diagnostics collected. All package
members remain hash-matched. The approved local Everything lvm=0/GUI recovery
restored SDK readiness and queries; its service and saved data are preserved.
Installed readback verifies10674 members, restarted main45604/helper68276,
readiness,22 owned routes and unchanged Darkaxt.Pathweft shortcut/profile identity.
All assigned acceptance criteria pass, with no unresolved blocker or tracked
deferral. No stage is ACTIVE; no later stage is activated. The existing design
assessment below remains applicable; no new consolidation is required.
See [S17 verification](verification/2026-11-06-s17-refinements.md).

The following authorization and source checkpoints are historical.

Current next-update request: S17 ACTIVE for TRANSFER-16, differences-first
conflict review with newer-destination warnings, precise conditional values,
explicit matching-file reveal and preserved full-set resolution. S15/1.1.23 is
delivered. Implement this complete feature, qualify real metadata/conflict/choice
flows and UI, then commit and deliver one normal independently/installed verified
release. Current advancement blockers are implementation/verification/delivery;
none are external or deferred. No other stage is ACTIVE; S16 stays NOT STARTED.

The user's additional PREVIEW-38 belongs to this same S17 release: smaller host
glyphs and selection-following PiP/Windowed content, replacing the former pinned
behavior. Qualify each complete feature sequentially, then integrate and deliver
the combined outcome. Previous host-mode state/restore/lifecycle criteria remain.
Explicit pin is also authorized: default follows; pinned retains the current
preview; unpin catches up immediately in the same host. The subsequently approved
CORE-22 folder/compass icon joins this same release, with transparent multiresolution
assets and preserved Windows identity. Source preview-selection61048 and broader
modes57588 pass actual following/pin/unpin and existing renderer/host lifecycle.
At that checkpoint transfer review, icon and final combined delivery remained;
the current source reconciliation below supersedes those implementation gaps.
Source60620 now verifies TRANSFER-16 actual four-choice outcomes, filtered metadata
matches with different contents, precise size/time differences, matching-file
binding and all-matching review. Rendered dark/light100/150 and prior virtualized
120-file/cancellation behavior pass. CORE-22 master/ICO size-sheet checks pass;
embedded final-package/Windows identity checks remain. Reconciliation/refactoring
assessment: one preview session still owns content; explicit pin replaces the old
implicit guard, and one filtered projection leaves the transfer plan authoritative.
No additional abstraction or consolidation stage is required. Final combined1.1.24
package/publication/independent/installed gates remain internal advancement blockers.
Reconciliation correction: the icon is CORE-22. CORE-12 already belongs to the
delivered useful-statistics behavior; this numbering correction preserves both
requirements and their original scope. No production behavior changes here.

The prior authorized round below is complete.

Current authorized round2026-11-05: continue implementing the native-category
correction, popup/update feedback and current-pane disk analysis. Sequence:
S11 COMPLETE -> S14 COMPLETE -> S15 COMPLETE. No ACTIVE stage.

Final delivery2026-11-05: normal1.1.23/fc01ce1 is published with six verified
assets and matching independently downloaded sources/package. Full final57312
and independent51296 pass actual native/app behavior. Installed58076 verifies
10674 members, restarted main/helper, helper readiness,22 owned routes and
unchanged shortcut/pin identity. S15's startup/loading, capacity-health colors
and TRANSFER-15 addition are satisfied. No required blocker or tracked deferral
remains in this round; later stages stay NOT STARTED/parked as assigned.

The dated checkpoints below are historical and superseded by this closure.

Resumed after the user's cleanup/pause instruction and subsequent "continue":
1.1.22/c3463e7 is normally published. Final local consumer30252 passes; the
independently retrieved assets/source hashes match, but consumer21780 fails
the actual index/widget workflow with Everything not responding. Installed
manifest22 was observed; full installed verification remains. The user also
reports an empty Pending tree in22, so its bounded stale-entry correction does
not close SPACE-01..03. Current internal blockers: cancellation/admission while
the optional SDK dispatcher is occupied, truthful initial loading feedback,
and the CORE-11 amendment making all healthy disk-capacity bars blue rather
than accent-colored. Verify cancellation, traversal fallback, repeated mode
entry/navigation and quiet background refresh before corrected final delivery.
Preserve the shared engine and all settings; no forced restart or index change.

The user's subsequent transfer-popup/Huashu request adds TRANSFER-15 to ACTIVE
S15 and the same final release: content-ready compact layout and conflict table,
completion-owned clean cancellation dismissal, preserved native clipboard/repeat
Paste, one aggregate speed for a single job and actual file-specific failures
separated from informational notes. This is additional acceptance work; no
partial publication or second ACTIVE stage. Native clipboard verification must
use an isolated station or managed guest, never the user's clipboard.

1.1.21 is published/independently verified and now observed installed. S15
remains ACTIVE for the reported entry regression: delayed admission was outside
the view's Work task, allowing an exited entry to resume over a newer tree.
The actual delivered-assembly reproduction retains valid current nodes/totals
while replacing its visible rows with an empty older collection. This internal
SPACE-01/03/LIFE acceptance blocker requires owned startup/admission, immediate
mode presentation, repeated-toggle/navigation/cancellation verification and final
corrected delivery; it is not deferred to S16. Separate live Everything health
reports process24032 unresponsive; do not restart or alter the shared engine.

Correction source acceptance now passes actual consumer18256 (admission,
repeated buttons, exact restore, re-entry and pending-entry navigation),15116
(watched refresh/selection/status/layout),43080 (broad tree/accounting/restore/
copy/cancellation and real index) and25848 (ordinary sizing/address/mutation/
overflow). The original native query completed on the same unchanged engine.
No additional architecture/consolidation requirement is justified by this
bounded lifecycle correction. Final1.1.22 package/source, normal publication,
independent retrieval and installed readback remain S15 acceptance blockers.

Latest steering during1.1.20 publication keeps S15 ACTIVE for entry row focus,
unclipped compact expanders, targeted/coalesced analysis refresh with stable
completed states, and consistent bottom-toolbar toggle state/icons. These are
internal acceptance blockers; verify real watched growth/shrink/rename/delete,
unrelated-branch preservation and actual input/rendered states.1.1.20 source,
final package154064 and normal publication at e8f9038 pass; independently retrieved
consumer164632 passes too. The next integrated correction owns final installed readback.
Do not activate S16 or ask for an intermediate installed update.

1.1.21 source/integration acceptance passes:171880 actual held-pass invalidation,
branch replacement/stable status/selection and compact toggle states; native
163812 first-row keyboard focus/private-desktop lifecycle;156464 broader tree/
restore/real-index/copy/cancellation;170340 ordinary address/size/overflow. No
additional architecture/consolidation requirement was found. S15 stays ACTIVE
for final committed package, normal release, independent delivery and installed
update/identity readback. This is one integrated correction, not a new stage.

Normal1.1.19 at2339fd0 is published and independently retrieved; installed
readback verifies10674 members, main154988/helper149844 readiness,22 routing
values and shortcut identity. S15 remains ACTIVE: user-reported stale disabled
analysis command, noisy known-size refresh status and interrupted address edits
are corrected and source50836 verifies actual watcher/edit behavior. The complete
1.1.20 candidate consumer passes actual toolbar invocation, quiet known totals,
row replacement, address editing/Enter, real-index search and existing previews.
Final committed-source packaging, normal publication, independent retrieval and
installed readback remain acceptance blockers. No S16 implementation is activated.
S11/S14 source/integration criteria close before advancement; S15 owns the one
combined normal release, independent source/package and installed verification
for this round. This supersedes their earlier plan-only/per-stage-delivery
wording without weakening any acceptance criteria. Source-only closure of a
predecessor does not claim final delivery. S12/S6/S7 remain outside this request.
The user confirms real folder pinning and restart persistence in installed1.1.18.
Native removal/reconstruction is verified by126032; do not request redundant
manual upstream checks. Installed update identity/pin preservation remains.

Latest S14 addition: TRANSFER-14 automatically dismisses successful transfers
and hides an empty Transfers window; unsuccessful/active work stays available.
Source acceptance includes real completion, multi-job and failure/cancel/partial
regressions; delivery remains the combined S15 release.

Current source checkpoint: S11/S14 COMPLETE for assigned source/integration
acceptance; S15 ACTIVE. Native91140 qualifies shared auxiliary/HTTP/update,
102436 transfer completion/adverse outcomes and103700 preview host/lifecycle.
See [S14 reconciliation](verification/2026-11-05-s14-windows.md). The unchanged
publisher reproduction133840 fails the native category contract. Corrected
native126032 passes actual Frequent readback/removal/privacy/reconstruction,
direct cold/warm launches and installed-list preservation. See
[the S11 reconciliation](verification/2026-11-05-s11-categories.md).
S15 explicitly owns actual packaged source/runtime/release/installed acceptance
and installed update/identity/pin-preservation evidence. These
do not gate independent S14 source work; they are required before overall
completion. No intermediate publication and no second ACTIVE stage.

S15 sizing addition already authorized2026-11-05: CORE-20/21 reuse Everything's
available indexed totals first, scoped metadata traversal otherwise, a bounded
RAM cache and transactional SQLite fallback persistence. The user subsequently
authorized enabling folder-size indexing in the existing engine; normal background
restart58916 and actual SDK/ordinary/analysis/mutation121860 pass. No engine
upgrade or other setting/scope/service changes. CORE-19 regression103988 passes;
metadata workflow22428 and isolated million-record migration/memory comparisons
pass. Current136168 passes the full analysis workflow, including repeated mutation,
real IPC coverage, bounded hot-cache persistence and virtual-pane ownership.
Final actual Release package/release/installed checks remain before S15 closure.
The user's2026-11-05 Craft maintenance handoff is assessed in
[Craft core review](CRAFT-CORE-REVIEW.md). Proposed S16 is NOT STARTED:
refresh existing source-built Office cores and qualify additional Photo/Vector/
Fig/PDF rendering libraries. This consideration request does not activate a
second implementation stage or change the current combined release scope.
Clean-machine Sandbox qualification passes absent/disabled/enabled Everything
capability paths. The full delivered workflow found a RAR loading blocker:
VCRUNTIME140 was not app-local to that module. The guest lacks the system runtime;
preloading the exact bundled runtime makes the unchanged RAR DLL load. S15 stays
ACTIVE while the deterministic app-local packaging/loader correction is verified
and the final combined artifacts are rebuilt. No host restart is required.

Current execution checkpoint (2026-11-04): user authorization covers S13, S9 and
S11 as one implementation/release outcome. S13 is COMPLETE against all assigned
source/integration acceptance; S9 is COMPLETE for its assigned source/integration
acceptance and S11 is ACTIVE. S12/S14 remain
NOT STARTED and S6 remains parked. S13 owns PREVIEW-21..37, CORE-18 and the
bounded MENU-03 presentation additions. S9 owns MENU-01/02 and the search-widget
containing-folder/Properties actions; S11 follows verified S9 acceptance.
S11 owns one shared final normal release and
independent/installed delivery verification for all three stages. That required
delivery work is tracked explicitly to S11, with no intermediate publication.
No implementation stage is complete until its assigned criteria pass.

Delivery checkpoint2026-11-05: normal1.1.18 is published at8191b55972700af87f963f6266c6373f61d64dc2.
All six published asset digests, independently retrieved source/dependencies and
native/app packaged workflows pass. Actual installed readback verifies10672
members, restarted main123876/helper130928, readiness,22 route values and
Darkaxt.Pathweft shortcut identity. Final local package127596/independent29992 receipts and
the installed receipt remain private; the prior candidate-only checkpoint below
is historical. S13/S9's shared delivery assignments are now satisfied.
The user shows StartAllBack's actual Pathweft destinations and confirms working.
Full native pin/unpin/remove/restart acceptance is still not independently proven.
The requested Explorer-style category correction is an additional internal
JUMP-01 acceptance blocker:1.1.18 still publishes custom groups/tasks. Keep S11
ACTIVE until native Pinned/Frequent publication, privacy/removal/direct launch
and final delivery of the correction are qualified. The resolution condition is
actual corrected native behavior, not renaming custom headings or relying on
the existing1.1.18 package. No other implementation stage is ACTIVE.

Current bounded investigation: [Diskweft source-integration assessment](DISKWEFT-INTEGRATION.md).
The user selected a reversible analysis mode in the current pane: Terminal-adjacent
toggle, Pathweft styling, current-path root, expandable tree, Space used column,
largest-first sibling order and exact standard-view restore. No standalone UI,
new window or new tab. Source feasibility is assessed; runtime/performance and
integration acceptance are unverified. No new implementation stage is activated.
S14 remains outstanding and ahead of unrelated StartAllBack work; the assessment
does not reprioritize or silently implement its proposed scanner integration.

Plan addition2026-11-04: S14 is NOT STARTED after the combined S13/S9/S11
delivery. WINDOW-01..03/UPDATE-02 cover a complete auxiliary-window design
inventory/contract, consistent actual layouts and immediate manual update-check
feedback/results. Preserve quiet automatic checks and existing deployment
protection/progress. It owns its later normal release and independent/installed
verification. Priority: S13 -> S9 -> S11 -> S14 -> S12 -> S6 -> S7. No S14
implementation or second ACTIVE stage is authorized by this plan-only request.
The user's search-widget QoL request belongs to S9: result-context Open
containing folder with selection and native Properties for the selected object
(including the .lnk itself), keyboard access and capability-aware states.

Latest user additions: S13 must replace the verbose Office recovery footer with
a concise orange bottom-right `Error loading: {filename}` status and full hover
details. The user's subsequent direct implementation request assigns MENU-03
compact icons to S13; S9 owns MENU-01/02 and is COMPLETE as recorded below.
Keep16-DIP command art in30x24 buttons and14-DIP pane art in28x22 buttons, no new
toolbar row, with accessible names/shortcuts and current state on hover.
Group creation, selected-item actions, transfers, Terminal and view controls with
four narrow dividers; verify order and fit after the user's screenshot correction.
Read installed SVGs with glyph compatibility; do not bundle Windows assets. Exact
local SVG variants and source hashes are retained
under .local/evidence/2026-11-04-specialists/explorer-icons; see EXPLORER-ICONS.md.

User extension2026-11-04: PREVIEW-37 Windowed and PiP modes belong to S13. After
Office integration, add adjacent mode icons. Windowed uses a resizable external
window and restores the same preview to the sidebar when closed. PiP uses a compact
corner overlay inside Pathweft, frees the column and offers return to sidebar.
Preserve actual viewer state and ownership across host changes. Verify Office/
media/3D/HTML/ordinary previews, navigation away, restoration, compact/narrow sizing,
source/archive leases, active-disable and app-exit cleanup. This is
assigned S13 acceptance, now verified below rather than moved to a later stage
or separate release. Existing S9/S11 prerequisites remain unchanged.

Office decision2026-11-04: use the pinned Craft source cores as they behave now,
with thin native-library bridges and no bundled Craft GUI/CLI/MCP application.
The user selected a small Pathweft-owned worker for genuine crash recovery and
authorized LibreOffice fallback for unsupported Office formats and failed/crashed
Craft rendering. Keep document state while navigating and render requested content
directly. Preserve original/MOTW, macro/link policies and process ownership.
New fallback starts only after actual primary failure/exit, once per request;
cancellation or policy rejection cannot start it. Source integration must preserve
upstream behavior, not invent missing Craft format implementations. No S9/S11 work
begins before complete S13 implementation/integration acceptance.

User extension2026-11-04: CORE-18 live ancestor-size updates belong to S13.
Root cause: SizeCache trusted only a folder's own timestamp; the view watched
direct children only, Patch updated directory sizes only when Modified differed,
and queued sizing results lacked a generation check. Source PID84388 now verifies
the complete CORE-18 workflow: external nested213MB installation, growth/shrink,
rename/removal, both panes and return navigation, unchanged sibling cache,
invalidated-scan rejection, overflow recovery and actual watcher teardown with
zero foreground activation. The extended workflow also verifies that a refresh
preserves selection atomically, without an intermediate empty-selection event
disposing a live preview. Unknown totals show measuring/partial state.
Source acceptance passes; shared final delivered-package verification remains
assigned to S11. The complete S13 source closure is recorded below.

S13 closure2026-11-04: all fourteen specialist categories now satisfy assigned
source/integration acceptance. Source PID101788 verifies actual64-page Word,
three-sheet workbook, distinct-slide navigation, native side/Space/widget/archive
surfaces, active-disable/locked-input release, original/MOTW and Native/Original
100%/150% layouts. PID117348 supplies the remaining DOC/DOCM/ODT/XLS/XLSB/ODS/XLSM
and protected-document workflows. PID108864 verifies real PPT/ODP/VSD/VSDX,
one fallback after exact primary-worker termination,64-page recovery, explicit
combined failure and policy/cancellation exclusion with actual tree/workspace exit.
No Craft GUI/CLI/MCP/installed product participates. Manifest status is qualified
for this source integration; final delivery is explicitly still unmet in S11.

PREVIEW-37 PID114112 verifies sidebar/in-app PiP/floating restoration, actual
Office navigation including fallback icons/orange bottom-right warnings, table/
HTML scroll, paused/playing native MPV HWND, F3D camera/animation and archive leases.
Native light/dark/Original150% Office mode moves preserve the same worker/page;
narrow sizing, active-disable and app-exit drainage pass. PID39948 verifies the
compact grouped/native icons, terminal glyph, real Copy/Move, View/Sort, hover/
keyboard/state, minimum sidebar/header and corrected About/child-row spacing,
with actual96/144DPI transitions and zero foreground activation. An initial
What’s New diagnostic exposed its missing Debug hidden guard; that guard is
corrected and the complete affected workflow passes, without Release changes.

Source/runtime closure:9584 Office runtime/manifest/notice members match;450
notice hashes and actual142/93/100 Windows build graphs are retained. The actual
176-query core/NuGet advisory review has only zip3.0.0 matches; selected read-only
named-part import excludes the affected extraction/decryption/streaming paths.
LibreOffice's233 distributed PE imports and149-entry official external build
source universe are inventoried without claiming all platform/build inputs linked.
622 corresponding-source members stage/hash-check successfully: complete donor/
font packs,156 dependency archives,450 notices and complete official core/dictionary
sources/recipes. Review the26.2 fallback maintenance transition before2026-11-30;
current official advisories are fixed in the selected26.2.7. Source/package docs
describe the actual DLL/worker architecture rather than the obsolete CLI baseline.

Closure assessment: one existing preview/session owner serves all specialist and
mode paths; native models/workers retain one explicit lifetime and one fallback
boundary. No material consolidation is required before S9. No required S13
implementation blocker or tracked implementation deferral remains. The only
required later work is the explicitly assigned S11 final combined delivery.

Spent candidate scratch and compiler/PDF-test output are removed through reviewed
transactions6618f469/45582aca/4188d3e9 (all applied without residuals); source,
native output baselines, lifecycle receipts and active dependency caches remain.
The older cleanup30534b06 still has locked Office logs under the exact
specialists-73d67fb1b8ed4fd1827e8a30c5b42d9c/temp path. WINWORD102304 remains
alive; preserve that consumer and retry its original ticket after actual release.
This residual is cleanup work, not evidence of passed Office integration.

### Current acceptance ledger

| Stage | Status | Satisfied | Remaining / blockers | Tracked delivery work |
| --- | --- | --- | --- | --- |
| S13 | COMPLETE | PREVIEW-21..37, CORE-18 and bounded MENU-03 source/integration acceptance pass. Thirteen specialist content/policy/lifecycle paths retain PID101932/102932/97712 and prior integrated receipts; Office closes with PID101788/117348/108864. CORE-18 PID84388, existing previews PID79048, shared PDF PID87760, modes PID114112 and compact/header/settings UI PID39948 pass. Source/license/runtime inventory and corresponding-source staging pass as recorded above. Shared1.1.18 independent/installed delivery passes | None within assigned source/integration acceptance | Shared S11 delivery assignment satisfied in1.1.18 |
| S9 | COMPLETE | Inventory/grouped menus, routed keyboard/theme100/150%, real archive edits/extraction and widget reveal pass PID127940/122788. Native122788 verifies Windows clipboard Copy/Cut/Paste and actual Shell Open. Native128032 verifies exact file/folder/shortcut Properties visibility/shown state, search dismissal and actual HWND destruction, regular native recycle completion and exact hash-matched restore. Owned job empty, user input desktop unchanged, no host activation. Actual independently retrieved/installed1.1.18 delivery passes | None within assigned source/integration acceptance. Test observations distinguish noninteractive station from private WinSta0 desktop; no native reparenting or product recycling workaround | Shared S11 delivery assignment satisfied in1.1.18 |
| S11 | COMPLETE | Corrected native126032 source/integration: actual Frequent readback/removal/privacy/reconstruction, cold/warm links and installed-list preservation; user reports pin/restart persistence | None in assigned source/integration scope | S15 final packaged/independent/installed delivery, including native menu update preservation |
| S14 | COMPLETE | Native91140 verifies shared layouts/themes/text/96-144DPI, navigation, actual updater HTTP/retry/cancellation/download/handoff.102436 verifies real successful transfer dismissal, Undo and adverse/multi-job retention.103700 verifies preview host/session/lease/lifecycle preservation. Scope reconciliation and closure assessment pass | None within assigned source/integration acceptance | S15 combined final release/independent/installed delivery |
| S15 | COMPLETE | SPACE/CORE source workflows44956/19244/51812/48584, transfer53320 and private native clipboard26532 pass. Full final57312/independent51296 verify actual1.1.23 package, sources and native/app boundaries. Installed58076 verifies10674 members, restarted main/helper/readiness,22 routes and shortcut/pin identity | None in assigned scope | None; combined normal1.1.23 delivery verified, no later stage activated |
| S17 | COMPLETE | TRANSFER-16/PREVIEW-38/CORE-22 source, combined package, normal1.1.24 release, independently retrieved full consumer57492 and installed readback35716 pass | None | None |

The earlier planning snapshot and historical per-stage delivery wording below
are superseded only for this combined request's sequencing by spec0.40. No
acceptance behavior or delivery evidence is waived. The stage map statuses will
be reconciled at meaningful feature/stage checkpoints.

S9 design/eligibility inventory is in CONTEXT-MENUS.md. Preserve existing action
owners; group secondary native commands under Transfer, Copy details, Archive,
Tools and More actions, with primary file commands at the root. Background uses
New/View/Sort/Select/Tools groups. Writable/read-only archive capabilities remain
explicit, and This PC/native extension ownership stays unchanged. The widget gets
its own selection-bound actions and keyboard paths, never the main pane's state.
S9 checkpoint: normal hidden source/UI PID127940 passes the complete menu/layout,
routed Right/Left keyboard, archive preview/rename/delete/read-only extraction and
widget reveal/dispatch workflow; retained receipts/PNG/JSON are private. Native
PID130144 on a genuinely private window station also passes real Copy/Cut/Paste
through the Windows clipboard and Ferry plus Shell Open of a windowless owned
receiver. It fails at the first native Properties widget-ownership assertion;
the observer may need to distinguish a child dialog from the top-level sheet,
but that remains a hypothesis. Do not modify production behavior speculatively
or claim native Properties/lifetime acceptance from the successful dispatch seam.

S9 closure: accepted native diagnosis129196 identifies the Shell's StubWindow32
owner; direct ownership of the invoking widget was an over-specified diagnostic.
The DEBUG observer callback is rooted statically through hook disposal. Native
122788 passes the complete clipboard/Open/grouped/archive/theme paths. Its final
recycle restoration fails because Microsoft.VisualBasic ignores recycling when
Environment.UserInteractive is false: this is a private-station test limitation,
not evidence of normal product recycling. Native128032 on an exact private,
never-switched WinSta0 desktop verifies actual visible Properties for all three
object types, exact selection and keyboard/reveal, regular native recycle
completion, exact restored hash, actual dialog destruction and full owned-tree
exit. The launcher verifies the user's input desktop is unchanged; the observer
distinguishes private-desktop activation from host-input-desktop activation.
No user clipboard/input/installed settings change. Raw target/owner/style and
lifecycle receipts remain private; do not claim an on-screen manual inspection.
Stage-closure assessment: existing action owners and menu nodes remain the single
source of behavior; no material consolidation is needed before S11. S9 has no
remaining source/integration blocker or tracked implementation deferral. S11 owns
its final delivery and is now the single ACTIVE stage.
The source distribution staging remains for final S11 packaging; all622 staged
sources and9584 Office runtime/notice members reverify against current pins.
No final commit, version bump or publication has occurred; installed1.1.17 and
its running main/helper remain unchanged.

Current plan revision (2026-11-02): add S13 for all fourteen remaining specialist
preview categories, PREVIEW-21..36. Remaining execution order:
**S13 -> S9 -> S11 -> S12 -> S6 -> S7**. Stage IDs are stable historical
identifiers, not execution priority. Pathweft improvements precede the final
StartAllBack/Windows-search block; S7 still depends on S6 before indexing changes.
This is a documentation-only update. S13/S9/S11/S12/S7 are NOT STARTED; S6 stays
BLOCKED/parked. No stage is ACTIVE, no implementation starts and the installed
1.1.17/release state remains unchanged. Completed S8 evidence below is preserved.

Current S8 status: COMPLETE through installed1.1.17 for PREVIEW-20/spec0.38.
Both approved fixes are implemented and source-qualified (PID194432); native173
verifies exact new FriBidi linkage and unchanged borrowed libraries, with empty
group/released mounts. Native RTL subtitles, editor50k Unicode/sandbox/formatting,
SDR/audio and paused/playing DV seeks/teardown pass; paired SDR/DV pixels match.
Normal1.1.17 at5019884 is published with six assets and matching source/notices.
Local package167100 and independently downloaded package202232 pass complete
native/app workflows, hashes and source/signing identity. All task scratch is
removed. The user updated/reopened; fresh desktop readback verifies all879
installed members, restarted main161564/helper167740, helper readiness and22
actual route values. Diagnostic scratch cleanup f81e354c1f3c1658cae444d1cf8ea9f6
is applied without residuals. No blocker, tracked deferral or ACTIVE stage remains.
Preserve the dirty donor worktree, retained caches, release assets and private
receipts. Other candidates/S12 remain unstarted. No further software release.
See verification/2026-11-02-deps117.md and .local/evidence/2026-11-02-deps117.

Previous S8 status: COMPLETE through installed1.1.16 for PREVIEW-19/spec0.37.
Normal release source35f01f6, six assets and matching sources pass. Independent
delivered native/app workflows PID149196 pass, as do all878 installed members,
restarted main134568/helper139436 readiness and22 actual desktop route values.
The user confirms the reported file now renders. All task scratch is removed;
no stage is ACTIVE and no current S8 blocker/tracked deferral remains.
See [evidence](verification/2026-11-02-html116.md). S12 is NOT STARTED and plan-only.

The mapped-drive HTML
regression is confirmed by metadata-only opened handles: a drive-letter path
resolves to its legitimate UNC share and fails literal path equality. Resolve
only the drive/share root, preserve checked remaining path components and all
static-resource restrictions. The complete source workflow passes in hidden
native PID151332: provider mapped/extended paths, local/archive assets, source
preservation, escape/junction rejection and browser teardown.

Previous S8 status: COMPLETE through installed1.1.15 for PREVIEW-17/18.
Both features are implemented and released together;
normal publication and independently downloaded native/app workflows pass at
85de43ec3b9385b11e803409dc898ed948e79ede. No stage is ACTIVE.
Both complete features pass the real native source workflow (PID143240), including
SNES playback/seek/clip/full-range and actual local/archive HTML, source fallback,
zero endpoint connections, boundaries and teardown. See
[acceptance](verification/2026-11-02-preview115.md). Package qualification,
normal release/retrieval and the user-controlled installed update are verified,
including actual local/archive fonts and matching source archives. All878
installed members, restarted main/helper ownership/readiness and22 real desktop
route values pass. Scratch cleanup0a36020d41ddd9f62cc84f5ba802568e is applied
without residuals. No current advancement blocker or tracked deferral remains.
Use D:/Temp/pathweft-s8-delivery for native/browser/compiler I/O and clean spent
output through transactional-cleanup. Retain required private evidence in
.local/evidence/2026-11-02-preview115. No Sandbox or desktop takeover.

Previous S8 status: COMPLETE through installed1.1.14 for UPDATE-01/PREVIEW-16.
Implementation, normal release, independent delivery and installed verification
pass. No stage is ACTIVE; no remaining S8 blocker or tracked deferral.
Previous1.1.13 acceptance is COMPLETE:871 installed member hashes, reopened main
PID125152/helperPID137620 readiness and22 actual desktop route values pass.
Current scope: installer-owned themed deployment progress that survives parent
exit, and video/3D timeline seeking while playing. Native installer progress
callbacks own deployment state; existing WPF update UI owns download/checking.
One shared preview timeline distinguishes user ValueChanged from engine feedback;
3D seeks must re-anchor its running animation clock. No new updater service.
Both features are integrated and source-qualified: real paused/playing libmpv
and F3D seeks, retained dragging/clock/cleanup, actual HTTP download/checksum/
cancellation, and hidden WPF/native light/dark100/150 layouts pass. The native
installer reports real file callbacks, integration/reopen phases and preparation
failure with no fake success. Its popup matches the existing updater's typography,
spacing and low progress track; no foreground input is used. Native paint/DPI
diagnostics resolved ParentBackground and capture-awareness defects, rather than
accepting clipped/blank screenshots. Private receipts are retained in the audit.
The complete1.1.14 candidate also passes its delivered native32/64 folder/reveal,
real-index, archive, storage, preview and playback workflows, including actual
paused/playing libmpv seeks and shipped updater palette arguments. Production
output contains no debug verification hooks. Source/native receipts and relevant
rendered states are retained privately; no live window was controlled.
Scope-closure assessment: no required consolidation finding. The small shared
timeline directly serves the two current engines; the existing installer owns
deployment state and uses the real requesting-process/event lifetime. No new
service, timer-based synchronization or competing state owner was introduced.
Normal1.1.14 is published at1d20122f52768c2760dd1f552d37e19f07ca67b0;
main/branch/tag readback, six asset digests, independent retrieval and the actual
downloaded package's native/app workflows pass. Its documented unsigned state
is verified. Source and downloaded updater/timeline checks pass. Reuse the
unchanged scope-closure assessment above; no required consolidation finding.
The user updated/reopened1.1.14. Fresh2026-11-02 Invoke-InstalledDesktop114.ps1
verification passes all871 installed member hashes against the independently
qualified release, main132612/helper130388 ownership and helper readiness,
plus22 actual desktop route values and configured/applied route equality.
Folder/open remains disabled; existing opted-in routes retain ownership. No
desktop input, folder launch or handler mutation was used. Retained private
installed114-via-updater.json and installed114-desktop.json close the last
acceptance blocker. The unchanged scope-closure assessment remains applicable;
no required consolidation, further release or postponed-stage implementation.
All exact task scratch D:/Temp/pathweft-s8-delivery is removed through reviewed
transactional-cleanup tickets with zero residuals; final transaction
3c1f187466b43f8bb132e78beaa50935 is applied. Preserve dist/1.1.14 and required
private evidence under .local/evidence/2026-11-01-update114.
Earlier1.1.13 delivery checkpoint follows as history.

Previous S8 status: BLOCKED only on installed1.1.13 verification.
Normal1.1.13 is published at26143f4b1dee768e587da6e13704005bbc71fede;
all six published assets match their source/tag and SHA-256 digests. Independent
retrieval passes native32/64 browser routing/selection, actual app-host self-test,
bundled media GPU rendering/teardown and integrated app checks with unchanged
packaged member hashes. No visible windows or live routing changes were used.
Source criteria for SHELL-02, PREVIEW-15 and drive-label consistency pass below.
Remaining criterion: actual installed/updater integration and all installed-member
hashes, process/helper readiness and desktop routing readback. The existing1.1.12
main/helper remain active and preserved. This is external/user-controlled update
readiness; the user has been asked once to update/reopen. Resolution/next action:
run the prepared read-only installed113 desktop-context verifier after reopen.
Until then S8 is not COMPLETE. No tracked deferrals or other ACTIVE stage.
Reviewed task scratch cleanup passes with no residuals; normal deliverables
remain in dist/1.1.13 and required private verification evidence is retained.
The earlier ACTIVE checkpoint follows as history.

Current reconciliation (1.1.13 candidate): native RegisterPending/Register folder
views preserve multi-selection and inactive-tab selection; opting out revokes
them. Actual Helium PID109860's controlled native request returned S_OK and the
hidden product selected the exact supplied file (PID58968), with no foreground
takeover. This is an actual caller-process boundary replay, not a browser UI click.
Folders/Drives C:/D: fallback labels pass. Bundled native media passes real SDR/
audio playback, seek/EOF, side pause, Space autoplay, module-disable and shutdown
cleanup. P5/P8.1/P8.4 preserve Dolby Vision metadata through D3D11VA; GPU frames
pass comparisons with source-bound fork references and the P5 negative control.
The Nuvio BT.2390 curve with explicit sRGB output and the fork's contrast/peak
settings is the qualified preset. No PNG roundtrip is used in product playback.
Closure assessment: one media client/event owner per preview, native-window
teardown awaits actual renderer exit; no duplicate installed-codec path remains.
The complete1.1.13 qualification candidate passes delivered native32/64 folder
selection/browser routing, actual portable app-host self-test and independent
assembly checks, including real bundled media GPU output and teardown. No visible
WPF window or live defaults were changed. Packaged member hashes remain intact.
Required remaining acceptance: committed final package, normal six-asset1.1.13
release, independent retrieval and installed/updater verification.
No tracked deferral or second ACTIVE stage. Earlier investigation below is history.

Helium's normal desktop restart resolves class visibility: the real user action
loads the shipped native handler, CoCreateInstance returns S_OK and ShellExecute
successfully launches Pathweft for Downloads. The user confirms folder opening.
File highlighting is explicitly requested and remains unsatisfied: the handler
passes only the folder and SHOpenFolderAndSelectItems returns E_ABORT afterward.
Complete native selection handoff and preserve Explorer/virtual/opt-out behavior,
then verify source, shipping package and real caller before one final release.
Folders now uses DriveRow.Label, like Drives, instead of raw VolumeLabel; the
reported C: has an empty label and D: is actually labeled Local Disk. Verify the
actual sidebar labels with the integrated change; no volume rename is intended.
The user subsequently authorizes bundled libmpv/DV integration as PREVIEW-15.
Implement complete native media playback/controls/lifecycle with the pinned
fork-derived runtime, then real media/color and packaged/installed verification.
Finish the current native selection contract before opening that implementation
front; keep one final release for the whole requested extension. No other stage
is ACTIVE. Prior1.1.12 source/package/installation evidence remains applicable
to unchanged behavior. The previous BLOCKED checkpoint follows as history.

Previous S8 status: BLOCKED for SHELL-02; SHELL-03 is verified and delivered.
Normal1.1.12 at363a266 is installed through the user's updater; all792 members,
reopened main/helper ownership/readiness and actual desktop22 registry values
pass. The user's real action was Show in folder. The native trace records
SHOpenFolderAndSelectItems and a Folder/open activation; the trial returned
REGDB_E_CLASSNOTREG. Only the added Folder/open test row is now disabled and
Windows' original handler is restored. Other desired/applied routes are retained.

Acceptance blocker: the real Helium request must open Pathweft and preserve its
supplied file selection, alongside the separate Open downloads folder behavior.
The caller and a fresh hidden child cannot see the registered Pathweft CLSID;
fresh desktop-context reads can. The cause is unresolved. This is an external
process/registry visibility impediment to the live acceptance check, not proof
that a product source fix is complete. Package-hive read returned access denied;
do not circumvent that boundary or copy registrations speculatively.
Resolution condition/next action: normal state-preserving Helium exit and desktop
relaunch, then repeat the bounded class-visibility check before the real request.
The supported wrapper exposes no explicit healthy-browser restart action; the
existing browser is user-owned and retained. User completion of that normal
close/reopen is needed. Required native reveal behavior and the final browser
acceptance remain unresolved; no dependent S8 completion/release claim is valid.
No other ACTIVE stage and no tracked deferral. All original delivery scratch and
the final REA staging are cleaned; retained authenticated diagnostic evidence is
private. REA/AppControl sessions are closed. No additional product release was
made for this investigation. Historical implementation checkpoint follows.

Previous S8 status: ACTIVE for SHELL-02/03. The user extends the pending update
with JSON-backed dynamic folder verbs and a Settings editor. Existing fixed
registration/source checks pass; b3f583c's unpublished1.1.12 package is superseded.
Dynamic configuration/editor, applied snapshot recovery, exact failed-apply
rollback, malformed JSON handling and version1..4 migration pass the complete
hidden feature check (PID113288). Actual row actions and dark/light100/150%
layouts pass; four screenshots are reviewed. The native router is unchanged.
Closure assessment: configuration owns desired routes; recovery owns applied
routes, using the existing native registration lifecycle. No speculative plugin
framework or additional state owner, and no required consolidation finding.
Normal1.1.12 is published at363a266. Local and independently downloaded six-asset
packages pass actual shipped editor/JSON and hidden native32/64-bit/app checks.
Remaining blockers: installed readback, user-controlled Helium action and final
scratch cleanup. The user has been asked once to update and click Helium's real
button; the active app remains untouched. One ACTIVE stage; no
tracked deferral or postponed-stage implementation.

SHELL-02 was already authorized by the user's go ahead.
Implement the missing explicit Folder/explore route using the existing opt-in
native handler; verify migration/restoration, the exact shipping Folder/explore
mapping, hidden32/64-bit COM/browser routing and a user-controlled final Helium
click. Host ShellExecute fixture checks opened unwanted Explorer windows; they
were stopped and are failed diagnostics, not acceptance. Registration migration/
restoration and hidden native32/64-bit COM/browser source checks pass. Remaining
internal blockers: packaged shipping-mapping verification and one final1.1.12 release/retrieval/
installed readback plus scratch cleanup. No tracked deferral; other stages stay
unchanged. Historical1.1.11 closure follows.

Previous S8 status: COMPLETE, CORE-16 general file opening and CORE-17 storage. Already authorized by
the reported silent Open regression and direction to verify all file types.
Root cause: Inno6.7.4 lowest-privilege installer passes enforcing RedirectionGuard
to launched apps, unlike the desktop. Native junction and association failures
are proven. Actual existing-desktop launch retains installer protection and
passes native32/64 checks and isolated installer/helper completion. General
double-click/context/Enter-F3 dispatch, row Message rendering/retry, real fixture
associations and editor/archive boundaries pass (PID61648).
Storage/drag source acceptance passes, including Change location, verified moves,
failure preservation/cleanup, an actual parent/worker exit handoff and themed
100/150% Storage layouts (PID66244). The historical abandoned copy is removed;
cache/editor data are migrated offline with hashes and private permissions retained.
Final normalv1.1.11 at76694a9 is published with all six assets; source/tag and
GitHub digests match. Local and independently downloaded native/app package
workflows pass (PID69544/57644). All792 installed members, reopened mainPID63812,
helperPID69224 ownership/readiness and desktop audit mode pass. The shipping
worker moved the actual desktop profile with exit0, preserved settings/runtime
content and left only a76-byte Roaming pointer. External diagnostic and desktop
Roaming views differed; actual desktop-context acceptance and pointer readback
resolve that verification issue without production workarounds. Exact abandoned
output, obsolete migration output and final scratch cleanup pass. Closure
assessment found no required consolidation. No S8 blocker, tracked deferral or
ACTIVE stage. Preserve the running app; no Sandbox/desktop takeover.

S8 COMPLETE through1.1.10 for PREVIEW-13/14. Historical1.1.9 was published/retrieved and the installed
792 hashes/new mainPID58436/helperPID24392 readiness pass, but rendering has
regressed. Native Rotate renders each input sample, defeating batching. The
selected native-equivalent math is now separate from draws, with camera/burst
parity and verified1.1.10 delivery. No ACTIVE stage, S8 blocker or tracked deferral.

Current source acceptance passes: native camera parity and ordered burst work
PID28160, complete mouse/resize/teardown PID62544, preview integration PID64724,
and pending-frame/layout lifecycle PID29524. The24-sample input path drops from
24 implicit draws/689.9ms to0 draws/2.77ms while retaining the same endpoint.
Normalv1.1.10 ataf82ca2 and six assets pass. Packaged consumer PID36932 and
independently retrieved consumer PID54992 pass real32/64-bit native/app workflows.
All792 installed files and reopened mainPID52824 match; user reports fixed.
No current helper-owner/startup/stored wine opt-in is visible, so no fresh Win+E
readiness claim or live setting rewrite. Exact cleanup applies7696 final members
after spent-output checkpoints; both scratch roots are absent. See
[current evidence](verification/2026-11-01-render1110.md).

Prior PREVIEW-13 correction used F3D's native
default input controller. Source confirms camera-local azimuth/elevation differs
from native fixed-up orbit/pole limits. Verify complete circular/reverse/pole and
pan/zoom/reset/DPI/lifecycle behavior, then package/publish/retrieve/install1.1.9.
The unsatisfied gesture contract and final delivery block closure; both are
internally actionable. No external blocker or tracked deferral. S9/S11 remain
NOT STARTED, S6/S7 postponed. Previous1.1.8 acceptance remains historical below.

Source gesture acceptance now passes (PID46772); preview regression PID55864
and completed-frame pressure/lifecycle PID18152 also pass. The old circular-roll
failure is reproduced before the change (PID46944). Native source/API inspection
and complete model image were reviewed; package consumer compiles with an added
delivered native-circle check. Only final1.1.9 package/publication/retrieval and
installed updater verification remain. See [evidence](verification/2026-11-01-orbit119.md).

S8 is COMPLETE through1.1.8 for PREVIEW-12 (continuous native 3D interaction/quality), CORE-14
(vertical Settings categories) and CORE-15 (Help reading-position highlight),
plus bounded JUMP-03 research/planning for S11. Complete user-facing workflows,
normal publication, independent retrieval and installed updater verification
pass. Source/API/render pipeline and existing Settings/Help control owners are
reused. No remaining S8 criterion, blocker or tracked deferral. S11
implementation and S6/S7/S9 remain unstarted/postponed.

Current source acceptance passes: complete Settings/Help/continuous-render
workflow PID10212; broader preview regression PID61704. Screenshots were visually
reviewed and source inputs preserved. The independent packaged consumer compiles
against the new assembly. JUMP-03's documented native destination plan is complete,
without claiming S11 runtime implementation. The scoped closure assessment found
no required consolidation. See [current evidence](verification/2026-10-31-render118.md).
Normal1.1.8/tagv1.1.8 source64118e9 is published with six verified assets.
Local packaged consumer PID61916 and independently retrieved consumer PID16188
pass, including actual32/64-bit Shell/COM and hidden app workflows. All792
installed files match; reopened mainPID4748/helperPID37904 and helper identity/
readiness pass after the user's updater. Final exact cleanup applies7692 members
after spent-output checkpoints; both scratch roots are absent and the older
partial ticket is closed. No ACTIVE stage or required consolidation remains.

Prior S8 is COMPLETE through1.1.7. CORE-12/13, integrated source and actual packaged
workflows, normal publication, independent retrieval, the actual user-updater
installation and exact cleanup pass; see the current verification document.
Published source: eeb5d40a0b7ef2a3799445ad352ec21a5bad2c3b. The installed
manifest's792 members match, reopened mainPID12928/helperPID40692 are current,
and helper owner/start identity and ready event pass. No forced close, reinstall
or desktop control. No required S8 blocker, tracked deferral or ACTIVE stage.
S6/S7 remain postponed; S9/S11 are NOT STARTED.

Current refinement contract: make bottom statistics reflect useful data, collapse
unavailable cards/columns and the entire empty strip, reclaim layout space and
restore applicable information without changing the stored full/compact/off
preference. This PC counts locations, not zero-byte folders. Verify the complete
hidden navigation/selection/search/archive/settings and themed layout contract,
then commit/publish/retrieve the integrated update. In the same S8 reconciliation,
verify the user's1.1.6 updater result without reinstalling over their live app.
The user confirms Explorer navigation and Win+E are correct; physical external
folder-link testing is explicitly left until a real use case. Its existing hidden
native proof remains distinct. The source/package requirements below are now
satisfied, including the installed1.1.7 update/verification boundary.
CORE-12 passes current integrated hidden navigation/selection/archive/search,
full/compact/off and dark/light100/150% layout acceptance (PID22756); CORE-13
passes the real two-account quota, all capacity surfaces, account/mount binding,
unknown/quota-unavailable handling and local/network preservation checks
(PID50104). Targeted dark/light screenshots were visually reviewed. The source
reads only the DriveFS account quota properties through Windows' read-only
SQLite interface, without auth access or cache/client setting changes. See
[current evidence](verification/2026-10-31-cloud117.md). Final packaged consumer
PID54992 and independently downloaded consumer PID45068 pass, including actual
32/64-bit Shell/COM/browser and external-launch verification, real quota values,
statistics collapse, index/archives/transfers/previews. Six published asset
sizes/digests and immutable tag/source match. Final cleanup applied9706 members
without residuals after two spent-output checkpoints. Actual installed identity,
files and reopened helper/main verification also pass. No implementation gap or
tracked deferral in CORE-12/13. Closure review found no design debt preventing
current acceptance; retain the existing bounded drive/statistics flow without
unrelated refactoring. This unchanged assessment applies to final reconciliation.

Previous checkpoint: S8 was BLOCKED on installed verification of SHELL-01.
Normal 1.1.6/source a7648b9d51c63d5aadac9e96b48ecbd8a428581c is published with
all six required assets and independently retrieved/verified. Downloaded native
handlers pass actual 32/64-bit COM/context-menu/browser and external launch checks;
the independently delivered app consumer PID 41776 and app-host checks pass.
The existing 1.1.5 main process still prevents host installation. This is an
external user-controlled exit requirement: finish transfers/editors and exit
normally, then run the prepared installed update and its exact registration,
program identity, profile/startup preservation and native-byte checks. No forced
close, desktop control, new publication approval or additional product release
is needed. Task scratch is cleaned through the reviewed helper: transaction
add460bb2ea452db26d38495899cdf8e applied 20,072 members / 3,677,774,353 helper bytes
with no residual; earlier spent diagnostics cleanup applied 201 members.
There is no ACTIVE stage or tracked deferral. S9 is NOT STARTED.

Investigation and implementation evidence:
The old UI label is cached at window construction; passive CLR inspection confirmed
that cached enabled text and the normal live profile, while fresh registry reads
show no owned values. Do not infer current registration from that label. Existing
code replaced the canonical open command with a context-free executable launch.
The correction preserves the native browser site through DelegateExecute and
refreshes Settings ownership on activation. Real hidden Shell IContextMenu calls
and actual ExplorerBrowser navigation pass for 32/64-bit handlers; external
receiver launch/path and original-process exit plus DLL unload pass. Private
registry checks pass for both legacy opt-ins, disabled integration and owner
restoration. Full current-source qualification, actual COM registry activation,
package/publication/retrieval and cleanup now pass. Installed verification remains
the external blocker above, with a prepared controller retained privately.
Prior S8 is COMPLETE for CORE-11 / PREVIEW-08..11: free percentages, consistent capacity
warnings, provider-based cloud labels, icon preview actions, themed animation
selection, seamless model composition, executable metadata, shared native/virtual
folder trees and selection-driven preview collapse. Source qualification,
normal1.1.5 publication at3fa4b465775ce411a89ba2628b1907420facac50,
independent downloaded consumer PID15184, installation and exact cleanup pass.
That prior closure had no remaining acceptance, blocker or tracked deferral.
S6/S7 remain postponed. The immutable release tag remains at its verified source.
S8 was COMPLETE through1.1.4: CORE-09/10, PREVIEW-06/07 and About are verified in
source and the final Release package, normal publication, independent retrieval,
installation and exact cleanup. The prior release source is
8552fbdc4a0c38acf7cbb76d98d1ef3d227b6063; documentation closure leaves its tag
unchanged. User settings and folder/startup registrations are preserved.
Current authorization also includes core file-explorer integration and delivery, explicitly
reprioritized by the user ahead of S6/S7 on 2026-10-30. Keep shell integration
opt-in in its Windows integration settings section; selectively adopt relevant
upstream changes before compilation; add an alternate Native theme/accent controls
under Appearance using Huashu and the supplied Explorer screenshot as references.
S6 is parked by this user-directed execution boundary, not technically complete;
S7 stays unstarted. Their requirements remain later program work, outside this
core release. Final current-source delivery passes, including actual downloaded
consumer PID4672, installed-member/app-host checks and removed task roots.
Prior S8 is COMPLETE through v1.1.3, normally published at source9ed2de0,
independently retrieved and installed with all member hashes and preserved user
settings/routing. Native OLE custom-format/CF_HDROP consumer checks also pass.
The user verified Explorer subfolder navigation stays in Explorer. Exact old
large-archive physical dragging was not replayed. Prior task scratch is cleaned.
No required blocker or tracked deferral remains in the current S8 scope.
Historical authorization follows.
S6 native StartAllBack search was authorized after S5 closure.
Earlier S5 REA-driven transfer implementation was requested after
S4U closure. Earlier S3 work was requested on
2026-10-29 after S2 completion. The user also added the F3D prototype and a separate
archive-browsing/editing stage. On 2026-10-29 the user added native StartAllBack
search integration and the long-term all-Everything/Windows Search retirement
goal, then revised S7 to retain WSearch for Outlook while reducing filesystem
indexing overlap. This authorized specification change does not alter live settings.
On 2026-10-30 the user clarified bounded Everything-backed results per existing
StartAllBack category plus See more results into the full integrated search view,
and requested Pathweft folder routing with Directory Opus as the Explorer
replacement reference. Compact results must not depend on WSearch filesystem
indexing. Programs/Settings independence remains to be qualified, not assumed.
S1-S5, S4R and S4U are COMPLETE; S6 is BLOCKED by the user's reprioritization;
S7 is NOT STARTED; S8 became ACTIVE after the delivered v1.1.4 correction.
The user authorized trying rars on 2026-10-29 and delegated its integration
choice. The user approved read-only icon cues and Ctrl+H/dot-name visibility;
Historical S6 investigation following the user's reboot: the guest Windows kernel/build and
relevant Shell DLL bytes match the host. Following the user's update clarification,
current native qualification targets signed StartAllBack 3.9.28 rather than holding
the guest on the host's 3.9.25. Earlier 3.9.25 evidence remains version-specific;
updated private interfaces/offsets require qualification. There was no Windows
downgrade. Native query/provider contracts remain under investigation.
Programs/Settings baseline results and launches on 3.9.25 were observed with
WSearch stopped, including real guest Win-key/typing input; running-service and
indexing-exclusion comparisons remain unverified. See
[current S6 evidence](verification/2026-10-30-s6.md). A wider Rust port is not in scope.
Native source/SDK integration is preferred. This
plan neither authorizes itself nor adds approval checkpoints.

| S1 - Isolated product and real pane search | COMPLETE | CORE-01..03, SEARCH-01..04, applicable LIFE-01/DELIVERY-03 | Implementation authorized, setup available | Real index/search/coverage, isolation, rendered UI, browsing, physical OLE drag and OS clipboard copy/paste/restoration pass; see S1 evidence |
| S2 - Connected taskbar workflow | COMPLETE | WIDGET-01..03, affected CORE-02/03, LIFE-01/DELIVERY-03 | S1 COMPLETE | Real widget query/handoff/reveal, shared actions/queue, actual native hotkey/typing before and after Explorer restart, hidden real mixed-DPI transitions and inspected File Labs layouts; see S2 evidence |
| S3 - Internal selectable previews | COMPLETE | PREVIEW-01..05, affected CORE-03, LIFE-01/DELIVERY-03 | S2 COMPLETE | Selected source/native inventory; complete real preview/toggle/file-release workflow with QuickLook absent; separate-process persistence; F3D model/camera/native teardown; hidden rendered acceptance and source self-test; see S3 evidence |
| S4 - Native archive browsing and editing | COMPLETE | ARCHIVE-01..05, affected CORE-02/03, PREVIEW-04, LIFE-01/DELIVERY-03 | S3 COMPLETE | Pinned native library/source/terms, real pane/clipboard/edit/open/preview workflows, source/destination volume ownership, preservation and actual consumer cleanup verified; see S4 evidence |
| S4R - Embedded writable RAR | COMPLETE | RAR-01..05, affected ARCHIVE-02..05/CORE/LIFE/DELIVERY-03 | S4 COMPLETE | Pinned loaded Rust DLL, real hidden pane/actions/queue, qualified solid/encrypted preservation and refusals, independent 7-Zip/UnRAR extraction, original/cut-source protection, clipboard rollback, cleanup and source commit/remote readback; see S4R evidence |
| S4U - Read-only cues and hidden visibility | COMPLETE | FILEUI-01..03, affected CORE/SEARCH/ARCHIVE/LIFE | S4R COMPLETE; user-approved icon direction | Real hidden browser/widget/tree/archives and native index workflow, persisted global toggle, grayscale/lock rendering, preservation, focused regressions, exact cleanup and source commit/remote readback; see S4U evidence |
| S5 - REA-driven transfer improvements | COMPLETE | TRANSFER-01..07, archive/caller and WIDGET-02 revalidation, affected CORE-02/03, LIFE-01/DELIVERY-03 | Initial S5 criteria passed at e478986; user extended comparison/implementation | Finite findings inventory resolved; source/target handle reuse, copy-time hashing, metadata/EOF reductions, storage decisions, matched profiles, actual callers, adverse/preservation/cleanup and Release checks pass; see [evidence](verification/2026-10-29-s5.md) |
| S8 - Core integration and delivery | COMPLETE | PREVIEW-20 targeted Marked/FriBidi maintenance; prior core criteria and DELIVERY-01..03 | Source/native, delivered1.1.17 package/source and installed879-member/main/helper/route checks pass; scratch removed | None within S8. No tracked deferral. |
| S13 - Remaining specialist preview modules | COMPLETE | PREVIEW-21..37, CORE-18, bounded MENU-03; affected CORE/LIFE | S8 COMPLETE | All assigned source/integration criteria pass; S11 owns shared final independent/installed release verification. |
| S9 - Context menu and command presentation | COMPLETE | MENU-01/02; affected CORE-03/04 and archive/file actions; MENU-03 compact presentation completed in S13 | S13 source/integration COMPLETE | Complete source/integration acceptance PID127940/122788/128032; S11 owns shared final delivery. |
| S11 - Native pinned/frequent folder Jump Lists | COMPLETE | JUMP-01..02; affected CORE-01/02 and LIFE/DELIVERY | S9 COMPLETE | Corrected native126032 source/integration passes; S15 owns combined final delivery/native update preservation. |
| S14 - Window design consistency and update feedback | COMPLETE | WINDOW-01..03, UPDATE-02, TRANSFER-14; affected CORE-03/LIFE/DELIVERY | S11 source/integration COMPLETE | Actual auxiliary/HTTP/update91140, real completion/error/multi-job transfer102436 and floating-preview lifecycle103700 pass. Combined delivery remains S15. |
| S15 - Current-pane disk analysis | COMPLETE | SPACE-01..05, CORE-11/19..21, TRANSFER-15; affected CORE/LIFE/DELIVERY | S14 source/integration COMPLETE | Source/native acceptance plus full final57312/independent51296 and installed58076 close normal1.1.23 delivery. No required blocker or deferral remains. |
| S17 - Transfer review, preview and icon refinements | COMPLETE | TRANSFER-16, PREVIEW-38, CORE-22; affected LIFE/DELIVERY | S15 delivered | Difference-only review/newer warnings/full-set actions; selection-following/pinned PiP/Windowed; transparent folder/compass icon and preserved Windows identity. Normal1.1.24 independently downloaded and installed-verified. |
| S23 - Missing-folder tab recovery | COMPLETE | CORE-23; affected CORE/LIFE/DELIVERY | User-reported vanished local version folder; correction precedes future feature stages | Source92776, final Release93428 and independent retrieved87644 pass recovery/restoration and preservation regressions. Normal1.1.25/11e5d292 published with verified sources/assets. Installed94548 verifies matching files, restarted app/helper, readiness, routes and shortcut/profile identity; user confirms behavior. No remaining criteria, blockers or tracked deferrals. |
| S16 - Craft core refresh and additional renderers | COMPLETE | CRAFT-01..07; CORE-24; affected PREVIEW/LIFE/DELIVERY | S23 delivered; existing worker and LibreOffice baseline | Refreshed Office plus Photo/Vector/Fig/optional PDF and bounded located extraction qualify in actual source/preview/worker workflows. Native/icon/source/advisory qualification, normal1.1.26/0856498, final110748, independent42084 and installed108640 pass. No acceptance criteria remaining, blockers or tracked deferrals. No next stage activated. |
| S24 - Transfer progress presentation | COMPLETE | TRANSFER-17; affected TRANSFER-14..16/CORE/LIFE/DELIVERY | S16 delivered; user requests compact progress/counter/action corrections | Source45728/113412 and final99016/independent85284 verify actual layouts, rasterized icon/text alignment, labels, transfer lifecycle and delivered behavior. Normal1.1.27/6b294cf published; installed99016 verifies matching members, restarted main/helper, readiness, routes and preserved identity. No remaining criteria, blockers or tracked deferrals. |
| S18 - Contextual performance monitoring | COMPLETE | MONITOR-01..05; CORE-25..27; affected CORE-03/LIFE/DELIVERY | S16/S24 COMPLETE | Normal1.1.28/cc9f0ea independently verifies source/native/app workflows. Installed152724 verifies11,301 members, new main/helper, readiness,22 routes and identity. All assigned criteria pass; no blocker or tracked deferral. |
| S26 - Upstream synchronization and security alert disposition | COMPLETE | User request2026-11-07; affected CORE-05/TRANSFER/LIFE/DELIVERY | S18 COMPLETE; before S25 | Normal1.1.29/d66f0c6 retains upstream8ceb281 ancestry and documented adoption/supersession. Final163400/independent174916 pass source/native/application workflows; installed164052 verifies11,301 members, restarted main/helper, readiness,22 routes and identity. Alert1 justified false-positive disposition is read back; rule retained and CodeQL42392128695 succeeds. No blocker or tracked deferral. |
| S27 - Compact automatic performance widgets | COMPLETE | MONITOR-06..08; affected MONITOR/LIFE/DELIVERY | S26 COMPLETE; before S25 | Source104260/native160216/sampler115172 qualify compact RAM/counter/layout, automatic folder-scope and lifecycle/resource behavior. Final154828/independent168072 pass actual graph/source/native/application workflows; installed159192 verifies normal1.1.30/659691f, matching files, restarted main/helper, readiness, routes and shortcut/profile. No remaining criterion, blocker or tracked deferral. |
| S28 - Integrated system analysis and recorded history | COMPLETE | MONITOR-09..13; affected MONITOR/LIFE/DELIVERY | S27 COMPLETE; user selected performance/history/read-only MCP before maintenance | MONITOR-09..13 verified by source116416/analysis130208/resource172048/native170636 and final92112/independent163252. Normal1.1.31/e8dc64f and six assets published/read back; downloaded hashes/source/native/application checks pass. Installed179008 verifies11,304 matching members, restarted main169944/helper169508, readiness,22 routes and preserved shortcut/profile identity. Spent scratch cleaned; no blocker, required refactor or tracked deferral. |
| S29 - Interactive performance investigation | COMPLETE | MONITOR-14..16; affected MONITOR/LIFE/DELIVERY | S28 COMPLETE; user reference2026-11-08 | Source163416/resource8824 pass graph-led investigation and preserved scope/layout/lifecycle. Normal1.1.32/2f3b1cd published; final165444/independent175768 pass source/native/application checks. Installed171532 verifies11,304 members, restarted ready main/helper,22 routes and preserved identity/profile. Scratch cleaned; all criteria pass. No blocker, deferral or required refactor. |
| S31 - Performance continuity and process inspection | COMPLETE | MONITOR-17..21 and final S32 delivery | S29 and S32 COMPLETE; before S30 | Normal1.1.34/2de366d published; final215364/independent172600 pass all delivered checks. Installed233140 verifies11,305 members, restarted ready main/helper,22 routes and preserved profile/shortcut. No blocker or tracked deferral. |
| S32 - Local SysOptimizer adoption | COMPLETE | ADOPT-01..06 | Source work authorized during the former S31 publication pause | Five bottom Maintenance summary tabs, scoped native actions/exact restore, app charts, boot/changes/insights and reports pass source/native/rendered/lifecycle/resource acceptance. Delivered in normal1.1.34; final and independent actual assemblies pass. Installed parity remains in S31. No source blocker or tracked deferral. |
| S33 - Maintenance coverage and table states | COMPLETE | MAINT-01..05 | S31/S32 COMPLETE; before S30 | Source134872/native3620/Performance60844 pass shared disabled-state theme, Startup source/Type/exact Restore, full SCM inventory and mutually exclusive toolbar modes. Normal1.1.35/2f62564 is published; final211320 and independent230548 pass actual native/self-test/application checks. Installed203112 verifies11,305 matching members, restarted ready main/helper,22 routes and preserved profile/shortcut identity. Scratch cleaned. No blocker, tracked deferral or required refactor. |
| S34 - Automatic Maintenance review and sorting | COMPLETE | MAINT-06..07 | S33 COMPLETE; before S30 | Actual UI232500 verifies sequential automatic review, incremental summaries/cancel, real headers/numeric units, selection/sort retention and existing exact cleanup/restore with themed layouts. No blocker/deferral/refactor. Final delivery is integrated with S30. |
| S30 - Reusable administrator access session | COMPLETE | ACCESS-01..03; affected CORE/LIFE/DELIVERY | After S34, before S25; renewed user request2026-11-08 | Source218544/helper235336 and owner233356/helper225008 pass protected browser/analysis/editor saves, concurrency, reuse, denial, owner/lifecycle and original resource budgets. Normal1.1.36/12807d2 final197288/independent227432 pass. Installed236392 verifies11,305 matching members, restarted ready main236072/helper123040,22 routes and preserved profile/shortcut. No blocker, deferral or required refactor. |
| S35 - Toolbar action accents | COMPLETE | CORE-25 | S30 COMPLETE; source-only user instruction2026-11-08 | Actual UI206648 verifies accent mapping, original terminal lettering, smaller gear/brush collar/two-pane divider, neutral outlines,16-DIP geometry, themes/scales/DPI and real commands. Source-only verified scope; no blocker, deferral or required refactor. Publication held against an icon-only release. |
| S36 - Protected-folder presentation and analyzer access | COMPLETE | ACCESS-04..05 | S35 COMPLETE; before S37 | Actual UI161520/helper198244 pass typed pane denial/action/ribbon, root/expanded analysis privilege changes, no stale privileged listing, layouts and lifecycle/resources. No source blocker/deferral. Final delivery belongs to S37. |
| S37 - Drive-scoped performance detail | COMPLETE | DRIVE-01..02; final combined DELIVERY | S36 COMPLETE; before S25 | Source/native/UI and helper acceptance pass. Normal1.1.37/6097ce4 is published; final233952 and independently downloaded199512 pass source/native/self-test/application checks. Retained uncertain Office sharing failure is followed by exact crash/cancel/close226780 and full unchanged-package acceptance; no speculative renderer patch. Installed222108 verifies matching members, restarted ready main/helper, routes and profile/shortcut identity. Spent scratch cleaned; no blocker or deferral. |
| S38 - Updater scratch and live analysis disclosure | COMPLETE | STORAGE-01/SPACE-08 | S37 COMPLETE; explicit source-only boundary | Actual source205020/226536 and consumer compilation pass. Legacy cleanup removes26 checksum-verified updater downloads,8,906,892,051 bytes. Preserve relocated profile; no further compilation, version bump or release for this fix. No blocker/deferral/refactor. |
| S39 - Maintenance guidance and categorized settings | COMPLETE | MAINT-08..11; final DELIVERY | S38 COMPLETE | Source98992/guest4040; published1.1.38/5df239e final235436/independent233852 and installed230000 pass. Pending recommendations/dropdown alignment verified; spent scratch cleaned. No blocker/deferral or required refactor. |
| S40 - Direct Maintenance actions | COMPLETE | MAINT-12..13 | S39 COMPLETE | Actual UI204416 verifies owned Startup double-click/exact Restore, direct buttons/external-change refusal/Cleanup, selectable exact assessment, ignored header/blank and busy gating, dark/light/scaled/narrow presentation. No required refactor/blocker/deferral. S41 owns combined final delivery. |
| S41 - Complete Maintenance adoption and cleanup | COMPLETE | MAINT-14..17 and final DELIVERY | S40 COMPLETE | Scoop cleanup checks passed and normal v1.1.46 was independently verified, published and installed with exact member readback. No blocker or tracked deferral. |
| S42 - Fast Maintenance tab navigation | COMPLETE | MAINT-18 and combined final DELIVERY | S41 required UI checks passed | Actual Cleanup-to-Startup transition, Refresh and action results passed; normal v1.1.46 delivery and installed readback completed. No blocker or tracked deferral. |
| S43 - UniGetUI manager-aware Cleanup | COMPLETE | MAINT-19 and corrective final DELIVERY | S41/S42 COMPLETE | Four actionable native caches and exclusion of unsupported managers passed actual UI, package and installed checks. Normal v1.1.47 was published, independently downloaded and installed with exact member readback. No blocker or tracked deferral. |
| S44 - Maintenance clarity and automatic freshness | COMPLETE | MAINT-20..24 and final DELIVERY | S43 COMPLETE | Npm correction, owned UI, delivered package and published 1.1.49 passed. Installed D:/Tools/Pathweft executable reports 1.1.49+2b2adf6f and its SHA-256 matches the release manifest; the running front and agent use that installation. No blocker or tracked deferral. |
| S45 - Protected shell installation and packaged callers | COMPLETE | SHELL-04, DELIVERY-04 | S44 COMPLETE | Protected migration, actual Codex/browser action, update/restart, uninstall/restoration and published-package reinstall passed. Normal v1.1.51/5a6aadd was independently retrieved, installed and read back. Prior v1.1.50 installer remains published for recovery. No blocker or tracked deferral. |
| S25 - UI quality review, refinement and motion | COMPLETE (1.1.53) | UIQA-01..03, MOTION-01..04; affected MONITOR/CORE-03/LIFE/DELIVERY | S18 COMPLETE; after S28 and before S12 | Upward card entry with smooth file-pane squeeze; rotation between Statistics/Performance; reversal/interruption and focus/scroll preservation; reduced-motion support and actual frame/layout/resource qualification. One final independently/installed verified release after implementation authorization. No criteria verified yet. |
| S46 - Startup administrator access and process activity recording | COMPLETE (1.1.59; deferrals #1-#3) | ACCESS-04, LAUNCH-01, ACTIVITY-01..06; affected ACCESS-02, MONITOR-10..13, DELIVERY | S25 COMPLETE | Specified 2026-11-11 |
| S47 - Maintenance expansion from donor tweak projects | COMPLETE: S47a implemented and guest-qualified for 1.1.60 (verification/2026-11-13-s47a-tweaks-by-goal.md); S47b implemented and guest-qualified for 1.1.61 (verification/2026-11-13-s47b-windows-apps.md); ACCESS-07 shared administrator session for 1.1.62 (verification/2026-11-13-access-07-shared-session.md); S47c implemented and guest-qualified for 1.1.64 (built as 1.1.63, not published) with MONITOR-22 memory growth (verification/2026-11-13-s47c-security-check.md) | S47a MAINT-25..31; S47b Windows apps with Bulk Crap Uninstaller capabilities; S47c read-only security check and opt-in hardening | S46 COMPLETE; owner asked on 2026-11-12/13 to expand Maintenance before S12 | Inventory the owner-listed projects (WinUtil, Win11Debloat, Bulk Crap Uninstaller, AtlasOS, Tiny11 Builder, Winhance, RemoveWindowsAI, optimizerDuck, Sophia Script, privacy.sexy, UnattendedWinstall, Bloatynosy, RyTuneX, SophiApp, Harden Windows Security, WinScript, HardeningKitty, CrapFixer); organise tweaks by goal (debloat, privacy, performance, security) with no security-weakening performance tweaks; read-only security check; merge and repurpose Bulk Crap Uninstaller capabilities into the Windows apps tab. Inventory and selection: research/2026-11-13-s47-donor-inventory.md (owner accepted, 2026-11-13, adding risk colour coding). S47a plan: (1) catalog schema goal/risk, assess existing rules; (2) scheduled-task journaled action; (3) adopt MIT/Microsoft-sourced rules with vendor manifests; (4) goal filter and risk markers, confirmation; (5) policy-leftover detection; (6) Sandbox qualification, UI evidence, release. The read-only MCP expansion follows S47, before S12. |
| S48 - Read-only MCP expansion | COMPLETE (1.1.68) | MCP-01..05; MONITOR-24; PREVIEW-39 (#4) | S47 COMPLETE; owner confirmed 2026-11-15 | Real subprocess protocol checks of every new tool, unchanged journal/settings/baseline files, no elevated or windowed process, then a normal release. |
| S48b - Administrator-only reads | COMPLETE (1.1.69) | MCP-06 | S48 COMPLETE; owner direction 2026-11-15 | Worker boot action, no helper launched without a session, prompt structured list_folder error unelevated; installed-copy MCP boot read after the update. |
| S12 - Tresorit capability investigation | COMPLETE (2026-11-15; research/S12-TRESORIT.md; follow-up TRES-05..08 activated as S12b) | TRES-01..04 | S15 delivered; S16/S18/S25 considered first in the selected execution order | Supported API/client assessment, bounded REA as needed, evidence-backed capability matrix/decision and implementation proposal. Investigation only; no cloud mutation or integration implementation. |
| S12b - Tresorit Drive integration and router hand-off | COMPLETE (1.1.70, 2026-11-15; verification/2026-11-15-release-1.1.70.md; tracked deferral: TRES-06/07 mutation checks on an owner-created disposable tresor, before the final stage closes) | TRES-05..08, SHELL-05 | S12 COMPLETE; owner go-ahead 2026-11-15 | Router probe hand-off check (both architectures) and real This PC hand-off; Tresorit verbs listed, never invoked, for a main folder and a child on T:; TRES-06/07 delete wording, refusal and restore on an owner-created disposable tresor (pending until one exists); release 1.1.70 with independent retrieval. |
| S4P - Archive parity (issue #9) | COMPLETE (1.1.71, 2026-11-16; verification/2026-11-16-release-1.1.71.md) | ARCHIVE-06..10, TRANSFER-19, BIN-01, SPACE-10 | S4 COMPLETE; owner direction 2026-11-16 | S4 and menus scenarios (archive menu inventory, password on opening), archive drag regression, package checks, normal 1.1.71 release with verified publication. |
| S49 - One organized Pathweft menu | COMPLETE (1.1.72, 2026-11-17; verification/2026-11-16-release-1.1.72.md) | MENU-05..09; affected MENU-01..04, CORE-03/04 | First in the owner's 2026-11-16 order, before S20; inventory the registered entries before acceptance | Upstream tie-ins removed, registered third-party entries in Pathweft's groups without duplicates, Ctrl+right-click standard menu, menus-ui inventory and one normal verified release. Source ready for validation 2026-11-16 (not verified): MENU-05 Sisters.cs/Backups.cs/PreviewDetails.cs removed, Backup Labs/Reel/Shelf/Lume/Stash items, help rows and tests removed, lume.txt deleted once by LoadQuickAccess (filelabs*.json belong to upstream File Labs and stay); MENU-06 ShellMenu.LoadExtensions takes Explorer's own menu for the selection or background (every handler, static verb and packaged app command, with the shell's own rules and order), minus Pathweft's own verbs and the New submenu (Tresorit drive keeps only Tresorit's), ContextMenus.AddOthers puts them beside Open / in Tools (opens-in-app) or More actions, dropping duplicates by Comparable label; MENU-07 Ctrl+right-click, Ctrl+Shift+F10 and Ctrl+Menu key open the other menu (ShowMenu ctrl, OtherMenuKey, widget ShowResultMenu(ctrl)), "Windows menu…" removed; MENU-08 LastLoadMilliseconds; MENU-09 help/settings text. Prepared check: MenuOrganizedVerification.VerifyOrganizedMenu49 inside menus-ui (inventories for file/folder/mixed/multiple/background, parity with Explorer's verbs (Shell.Application) for file and folder, taken-in VS Code/Git Bash/VLC and a handler entry, invoke seam, Ctrl paths, warm build < 500 ms, no ecosystem strings, lume.txt). First build: dotnet-build-gate windows-debug, then menus-ui/menus, S4, OPEN1111, archive drag, package checks, release 1.1.72. Live invocation of handler-based entries is not executed (it would open their UI on the desktop); they run through the existing IContextMenu Invoke path. Correction after attempt 4's menus-ui run: per-class handler/verb enumeration missed packaged-app commands (Ask Copilot); replaced by Explorer's composite menu. Verified 2026-11-17 in 1.1.72 (33170ce): menus-ui 187 checks/0 failures (Explorer parity file 20 and folder 25 entries, warm builds 90-302 ms), S4 exit 0, OPEN1111 144/0, archive drag 17/0, package checks 2490/0, published assets byte-identical. Not verified: taken-in commands launched live (verbs observed through the seam); Defender's entry (absent from Explorer's menu on this PC). Refactoring assessment: the per-class enumeration was removed rather than kept beside the composite menu; no further material debt. Blockers 0, tracked deferrals 0. |
| S49F - Menu follow-up and update dot (1.1.73) | COMPLETE | MENU-10, ARCHIVE-11, UPDATE-03; affected MENU-06/09, ARCHIVE-06 | Owner feedback on 1.1.72, 2026-11-17, before S20 | Open with submenu for every taken-in open/play/edit program, one 16-DIP icon slot, Compress to 7z, the update dot instead of the automatic popup; menus-ui, S4, OPEN1111, archive drag, update checks, package checks and one verified release. Source ready for validation 2026-11-17 (not verified): ContextMenus.OpenWithGroup (item and folder-background menus), App.xaml MenuItem icon slot, Compress to 7z in ContextMenus/ArchiveItems, UPDATE-03 (c7f96b6); checks in MenuOrganizedVerification, S4Verification and AuxiliaryWindowVerification. ZCode's stale HKCU Directory/Drive verbs removed at the owner's request (backup E:\Temp\pathweft-s49f). Verified 2026-11-17 in release 1.1.73 (tag 4351454; docs/verification/2026-11-17-release-1.1.73.md): menus-ui 195/0, windows 665/0 (UPDATE-03), S4 157/0 (ARCHIVE-11), OPEN1111 144/0, archive drag 17/0, package checks 2490/0; one compile correction on the original ticket (leftover Later dismissal). Refactoring assessment: the dismissal path was obsolete after UPDATE-03 and is removed; no other material debt. Blockers 0, tracked deferrals 0. |
| S49G - Compress... settings dialog (1.1.74) | COMPLETE | ARCHIVE-12; affected ARCHIVE-01/03/11, RAR-01/02 | Owner request 2026-11-17 after 1.1.73: "I want to select my compression settings, password and everything in between"; before S20 | CompressDialog (format, level, method, dictionary, word, solid, threads, volumes, password/encrypted names/ZipCrypto, recovery record, delete after), ArchiveOptions, Archive.Create with options, password-aware read-back and all-or-nothing volume publication, rars runtime 0.12.3-pathweft.2 (ABI 2: level, solid, header encryption, recovery record, volumes); S4 (each format through the real menu), auxiliary windows (dialog in every theme and scale), menus-ui, package checks and one verified release. Source ready for validation 2026-11-17 (not verified): CompressDialog.xaml(.cs), Archives/ArchiveOptions.cs, Archive.Create/Compressor/NameTaken/UniqueNew, RarNative ABI 2, FileOps.CompressWithOptions/CreateArchive, ArchiveItems/ContextMenus Compress..., Settings compress key, Help; checks in S4Verification, AuxiliaryWindowVerification, MenuOrganizedVerification; rars 0.12.3-pathweft.2 built through rust-gate ticket 9ee87def (exit 0, DLL f4e4fcab...). Verified 2026-11-17 in release 1.1.74 (tag 87b3ed9; ticket 4f265b23, attempts 7-9 after corrections 08e9db3 and 87b3ed9): S4 193/0 with 27 ARCHIVE-12 checks, menus-ui 196/0, windows 760/0, OPEN1111 144/0, drag 17/0, package checks 2490/0; verification/2026-11-17-release-1.1.74.md. Blockers 0, tracked deferrals 0. Refactoring assessment: no material finding (one ArchiveOptions record feeds the dialog, Archive.Create and settings; the RAR size loop and 7z/ZIP/TAR byte split each have one owner). Found outside S49G: issue #11 (cold shell submenus, MENU-06). |
| S49H - Space analysis tabs and delete (1.1.75) | COMPLETE | SPACE-11; affected SPACE-02/03/08 | Owner report 2026-11-17 after 1.1.74: the analysis reset when its own tab was clicked, was lost on tab switches, and Delete on a tree row seemed to do nothing; before S20 | Same-tab click is a no-op; tab switch/close/new/drag parks the analysis (measurement continues, sizing suspended while it runs) and the tab's return resumes the same tree; closing its tab discards it; Delete/menu Delete removes the rows and their totals at once, selects the row in its place, then re-measures the branch. Checks in SpaceRefreshVerification (space-refresh, space-ui). Verified in 1.1.75 from 3f11ff3 (verification/2026-11-17-release-1.1.75.md): space-refresh 65/0, space-ui 70/0 on the private desktop, package checks 2490/0. PaneSpace.cs (ParkSpace/ResumeSpace/SpaceRemoved/RemoveSpaceRow), PaneView.xaml.cs (tab operations), MainWindow.xaml.cs (Recycle, SpaceWorking). |
| S19 - Selected-folder content indexing | COMPLETE 2026-11-20 (1.1.84, installed; owner go 2026-11-19; revised spec 1.44) | CONTENT-01..06 (spec 1.44 owner decisions); BROWSE-03 content part; affected SEARCH/CORE/LIFE/DELIVERY | After S57's release; joint with the index service thread (D:\Projects\Pathweft-index, branch index-service) | S19a install move: service binaries in {app}\services\file_index (csproj links, build.ps1 members, Pathweft.iss [Files]/[InstallDelete] {app}\index/PrepareToInstall `stop`/ssPostInstall `install`/UninstallRun), IndexServiceSetup reads the registered ImagePath (an old %ProgramFiles%\PathweftIndex registration counts as an update), service-side in-place install, migration and `stop` from the service thread; verify: IndexServiceVerification, packaged members, installed upgrade from 1.1.82 (service registered from the new path, old copy gone, roots kept); release 1.1.83 with SPACE-01. S19b content: service-owned FTS5 contentless store (schema from Pathweft's draft: scopes, files with published stamp and state pending/current/stale/failed/unsupported/unavailable, chunks with location JSON, staged swap) and ops content_scope_add/remove/list, content_next/put/fail, content_state, content_status, `content:` in the query with locations, read-access filtering (service thread); Pathweft: --content-index-worker (background mode, job memory cap, per-file timeout; text readers and Craft extract for Word/Excel/PowerPoint/PDF; pushes terms), toggle, badges, Settings scopes, results with locations and open-at-location, FakeIndexService scenario on owned D:\Temp fixtures with measured budgets. Pathweft side implemented 2026-11-20 against the service's IS10 protocol spec (index-service 1bb166c; ops not built yet): Search/ContentIndexing.cs (coordinator, worker launch in a job), Search/ContentIndexer.cs (worker), client ops, toggle, badges, Settings section, result locations and Open at line; scenario `content-index` (ContentIndexVerification.cs, FakeIndexService with in-memory content ops, real worker process). Debug build 2026-11-20 (dotnet gate ticket eb9a96cc, attempt 4 at 80a3c62; attempts 1-3 failed and were corrected: a namespace clash in PaneView, the worker's mutex released on a pool thread, WordCraft paragraph index paths dropped from locations): content-index 24/24 against the fake service with the real worker process (text, JSONL, 1.5 MB log in 3 puts within 64 KiB chunks, Word via WordCraft, unsupported and binary files, refused put, badges, covered subfolder, locations and Open at line in the menu, Settings counts, stop and badge removal, protocol 1 hides everything); regressions index-service 26/26, menus-ui 220/0. Live 2026-11-20 at db68581 (renewed ticket 82bc51b2, attempt 2): content-live 18/18 against a private console instance of the service thread's IS10 build (pipe pwis10-pathweft-ui, never the installed service): text, JSONL, Word and a generated PDF current, the image unsupported, indexed in 18.4 s; content: word, prefix (PDF page 1), phrase and ext: combination found in 0-11 ms; results read "near line 1" (chunk starts) and the menu offers the exact line (Open at line 5); the editor moves an open tab's cursor (Ln 12, Col 1); an edited file is re-read and its new words found after 42 s; Settings counts and store size; Stop indexing removes the scope. Measured: worker peak working set 32 MB, CPU 1.9 s, one worker run; content store 269 KB. content-index rerun 24/24 with exact-line expectations (near line 3, 38; Open at line 3 and 40). Release 1.1.84 (gate ticket c1d11e08, attempts 1-4 COMPLETED exit 0: index service, debug, framework-dependent publish, packaged-checks probe): package checks 2,498 passed, 0 failed; scenarios on the release-source debug build: content-live 18/18 against a private instance of the release-built service, content-index 25/25, menus-ui 220/0, indexed-sizes 5/5, index-service 26/26 on rerun. Its first run failed SEARCH-06 folder sizes (5 passed, 1 failed): the content coordinator's once-a-minute status request reached the fake service between the request under test and its read; the scenario now ignores status requests (verification code only, source after v1.1.84, built with the next release). Published 2026-11-20 with six assets whose GitHub digests match the local files. Installed update from 1.1.83 verified 2026-11-20 (docs/verification/2026-11-20-release-1.1.84.md). |
| S20 - Integrated PowerToys file tools (1.1.76) | COMPLETE | TOOLS-01..10, ARCHIVE-13/14; affected CORE/LIFE/DELIVERY and existing rename/preview/clipboard actions | After S49, before S21; qualify pinned donor boundaries/dependencies before acceptance | Integrated rename, file-holder discovery, image resizing, preview OCR, structured .reg preview, Paste as file and lower-priority templates; real workflow/data/Undo/lifecycle/resource checks and one final independently/installed verified release. Owner authorized implementation 2026-11-18 together with ARCHIVE-13 (Archive icons, NanaZip menu parity, NanaZip left out of Pathweft menus), ARCHIVE-14 (two-column Compress...) and TOOLS-10 (consistent design). Verified and released in 1.1.76 (tag v1.1.76 = 4e008b2): tools 320/0 on 20e0383, menus-ui 212/0, windows 949/0, S4 193/194 (the one failure is host clipboard interference by ClipCascade), package checks 2490/0, corresponding sources verified; payload +285,777 bytes; docs/verification/2026-11-18-release-1.1.76.md. Corrections: solid 7z testing through 7-Zip test mode, image-safe clipboard snapshot, Reset keeps imageresize/renameoptions. Recorded limits: EXIF/XMP rename tokens, long-tail NanaZip hashes, host-dependent OCR languages, File Locksmith non-elevated visibility and no termination, Compress and email verified to the MAPI call. No tracked deferrals. |
| S50 - Details columns, file hashes and Copy details | COMPLETE | COLS-01..05, HASH-01..04, COPY-01..02, TABS-08, SEARCH-05 revision 2026-11-18 (Everything monitor); affected CORE/SPACE/ARCHIVE/LIFE/DELIVERY | After S20 (1.1.76), before S21, by the owner's request and authorization 2026-11-18 | Column-header menu (fit, checkable columns, More... with Windows properties), columns per view kind across tabs, space-analyzer columns, hash columns with one read per file, on-screen-only low-priority per-disk queue, size/placeholder/network limits, persistent hash cache shared with Checksum, Copy details `Copy <column>` entries and the Copy... dialog with formats; one normal release. Released and verified as 1.1.77 (6a2153d): CrcOnly 35/0, DrivesOnly 42/0, S4 193/0, tools 320/0, windows 949, menus-ui 212, package checks 2490/0; six assets downloaded and hash/byte verified. Archive hash columns are limited to the stored CRC-32 by design (HASH-01). No blocker or tracked deferral. |
| S54 - Pathweft index service integration (1.1.78) | COMPLETE | SEARCH-06..08; docs/index-service IDX-01..14 (merged 040fac7, built and measured by the index-service thread; IDX-10 memory target open as the owner's call); affected SEARCH/SPACE/MCP/DELIVERY | After S50 (1.1.77), before S21, as agreed with the owner 2026-11-18 | IndexServiceClient beside EverythingSearchClient with one engine router for panes, widget, MCP, folder sizes and Scoop cleanup; updating hint; visibility handling; Settings section with status, folder roots and administrator install/update/remove; package the service binaries; one normal release. |
| S55 - Fixed shell handler file names (1.1.79) | COMPLETE | SHELL-06. Installer moves a held handler aside and deletes old per-version copies; app, registration and migration use PathweftShell-x64/x86.dll. Verify: update progress checks with a held handler, package checks, installed update. |
| S56 - Replace Everything with the Pathweft index (1.1.80) | COMPLETE | SEARCH-09 (SEARCH-05 retired, SEARCH-08 revised); index service IS7/IS8 (adaptive folder checks, dm:/dc:/parent:) merged at ef3f204; affected SEARCH/SPACE/MCP/CLEANUP/DELIVERY | After S55 (1.1.79), before S21, by the owner's request 2026-11-19 | Remove the Everything client, SDK, bundled engine, monitor and named instance; the index service alone answers panes, widget, MCP, folder sizes, space analysis and Scoop cleanup, with pane/analysis waits bounded at 5 s; setup installs/updates the service silently; package checks prove no Everything member ships. Verify: Rust index release build, Debug scenarios (index-service, S1, Appearance, space startup, live indexed sizes, specialists), update progress checks, package checks, installed update. |
| S57 - Folder-level tools and indexed size freshness (1.1.82) | COMPLETE (installed check 2026-11-20, via the 1.1.83 update) | TOOLS-11, SEARCH-10 (spec 1.41) | Owner report 2026-11-19, before S19 | A folder's background menu offers Rename all…, Resize images… and What's using this? in Tools; PowerToys' PowerRename, File Locksmith and Image Resizer entries are left out of Pathweft's menus; space analysis measures a folder written in the last two seconds instead of taking its indexed size (pane rows keep their watcher-driven freshness). Released v1.1.82/c2572a1: tools 322/0, menus-ui 219/0, live-indexed-sizes 6/0, indexed-sizes 5/0, space 39/0, sizes 17/0, package checks 2496/0 (docs/verification/2026-11-19-release-1.1.82.md). Remaining: the installed 1.1.82 check. |
| S21 - Browsing productivity and smart destinations | COMPLETE | BROWSE-01..12; affected SEARCH/CORE/LIFE/DELIVERY and existing browsing/operation owners | After S20 and before S19; BROWSE-03's content-query part is delivered by S19; qualify metadata storage, terminal/protocol/donor boundaries | Address suggestions/history/pins/tab switching and saved searches; configurable actions/profiles; recursive compare/reviewed sync; tags/ratings/comments; embedded terminal; direct SSH/SFTP/WebDAV; local filtering and link tools. Verify all real workflows, preservation/privacy/resources and one final independently/installed verified release after implementation authorization. Released 1.1.81 (7f9bfd1) 2026-11-19: BROWSE-01..11 and MONITOR-25 verified by the browse scenario (68/0) and regressions, package checks 2496/0; three product defects found and fixed (BROWSE-05 first save, BROWSE-08 terminal start/follow, BROWSE-09 WebDAV no-replace); installed update verified (1.1.81+7f9bfd1, identical to the portable zip); no tracked deferrals. |

#### S21 source-ready record (2026-11-19)

Source ready for validation, not verified. Scope: BROWSE-01..11 and MONITOR-25 in Pathweft (FileExplorer.csproj); BROWSE-12 is the validation below.

- BROWSE-01/02: PaneSuggestions.cs (one ranked list from both panes' tabs, every Quick access list, saved searches, RecentFolders and the async path completion; match highlight, kind glyph, location; history-row remove; empty field lists recents); PaneView.xaml.cs key handling (Up/Down, Tab completes, Enter activates, Escape keeps the draft); MainWindow hooks (OpenTabs, PinnedFolders, TabRequested, SavedSearchRequested); Settings > Privacy > Clear history (SettingsBrowsing.cs, MainWindow.ClearHistory shared with the history menu).
- BROWSE-03: Notes/SavedSearches.cs, sidebar section, Save this search, suggestions.
- BROWSE-04: Notes/CustomActions.cs, Actions menu, Settings > Actions editor (Notes/ActionDialog.cs, SettingsBrowsing.cs), docs/CUSTOM-ACTIONS.md.
- BROWSE-05: Notes/FolderProfiles.cs, PaneProfiles.cs, View > Folder view. Clarification: Pathweft always lists folders first, so a profile does not store it; a change in a profiled folder updates the applying profile.
- BROWSE-06: Notes/FolderSync.cs (Compare subfolders/contents, per-row direction, conflicts Skip), Synchronize with other pane through Submit and RecycleUndoably.
- BROWSE-07: Notes/FileNotes.cs (notes.sqlite keyed by volume serial + file ID), Tags/Rating/Comment columns, NotesDialog, live-filter tag:/rating:/comment:, Settings > Privacy stale list and Forget missing.
- BROWSE-08: Terminal/ (TerminalPanel, ConPtyConnection; DONOR.md, THIRD-PARTY-NOTICE.txt), PaneTerminal.cs (one panel per pane above the footer, resizable, height persisted), View > Terminal panel and Ctrl+Shift+`; Ctrl+` stays the external terminal; window shortcuts stay out of a focused terminal; CloseView ends the session.
- BROWSE-09: Remote/ (SSH.NET SFTP, own WebDAV, connections.json, Credential Manager, known_hosts.json), RemoteUi.cs, PaneRemote.cs, RemoteTransfers.cs (transfer window, conflicts asked once, cancellation, no Undo), preview through a temp copy (64 MB limit).
- BROWSE-10: PaneView live filter (Ctrl+Shift+F, View > Filter).
- BROWSE-11: Notes/Links.cs (symbolic/hard/junction, Unavailable reasons, Link target column), Properties of a single link opens Link properties (kind, target, broken) with Windows Properties one click away.
- MONITOR-25: Performance*.cs top-centre process filter for graph and table, Pause/Resume.
- Packages: SSH.NET 2026.0.1, CI.Microsoft.Terminal.Wpf 1.25.260303002, Microsoft.Windows.Console.ConPTY 1.24.260710001 (ConptyRequiresx64Host; terminal .pdb files dropped); notices copied to licenses\Remote and licenses\Terminal.
- Tests prepared, unexecuted: specialist scenario `browse` (Notes/BrowseVerification.cs; remote checks on local rclone WebDAV/SFTP endpoints over a folder under the scenario root). Unverified until build: SSH.NET 2026.0.1 API names.
- Validation plan: gated Debug build (dotnet-build-gate), `browse` plus regression scenarios (menus-ui, windows, tools, index-service, S4), Release package with package checks (new notices/assets, no terminal .pdb, x64 only), release 1.1.81, independent retrieval, installed update verification (including the [InstallDelete] pending issue from 1.1.80).

| S22 - Focused file workflow enhancements | COMPLETE (owner go 2026-11-20, spec 1.46; released 1.1.86, verification/2026-11-20-release-1.1.86.md) | OPUS-01..08, OPUS-10 for them; affected CORE/LIFE/DELIVERY and existing tabs/panes/operations/previews/settings | After S19 and before S58; any concrete REA boundary qualified before acceptance | Plan: 1. OPUS-01 Workspaces: Notes/Workspaces.cs JSON store (workspaces.json in Settings.Dir, tmp+move like SavedSearches) holding per pane OpenTabs/ActiveTab/PinnedTabs and the active pane. Sidebar "Workspaces" section (SidebarSections) and a command-bar/menu entry: Save current as..., Open (Replace current | Add to current), Rename, Remove. Replace closes unpinned tabs and keeps pinned tabs; the editor keeps its own unsaved-edit contract (EditorWindow is not a pane tab). Missing folders open as missing-folder tabs (S23 recovery), never silently dropped. Remove deletes only the record. 2. OPUS-02 Paired navigation: View -> Link panes (relative). Records the two current folders as roots; FolderVisited on one pane resolves the relative path below the other root and navigates it; a missing counterpart shows a pane notice ("No matching folder: ...") and leaves the pane where it is; leaving a root ends following on that step with the notice; Unlink / Rebase (re-take both current folders). Never creates, copies or syncs. Link state is session-only (not persisted) unless set in a workspace. 3. OPUS-03 Expandable and flat browsing: View -> Expandable folders (inline tree reusing SpaceEntry's Expanded/Depth/indent/glyph in normal browsing, outside SpaceAnalyzing) and View -> Flat view (all files below the folder, bounded and cancellable enumeration with OneLevel/FileVisibility policies, reparse points not traversed, Location column sorting by Location). Selections that include a folder and its descendants send each item once; copy from tree/flat asks Keep folder structure or Flatten when nested items are selected, via the existing transfer engine and conflict dialogs. 4. OPUS-04 Collections: Notes/Collections.cs (collections.json), sidebar "Collections" section; Add to collection (menu, Drop bin "Save as collection"); a collection opens as a pane listing of its members (missing/offline members shown with their state); Remove from collection vs Delete (original) as separate commands; Open file location; rename/remove a collection. Drop bin keeps its temporary behaviour. 5. OPUS-05 Operation history: Notes/OperationHistory.cs (history.json in DataFolder.Bulk, bounded to 500 entries / 90 days, cleared from Settings -> Privacy) recorded at job completion: kind, result (done/partial/failed/cancelled), time, sources, destination, counts, error text. A History window (command bar overflow / Ctrl+H) lists them with Open folder actions and an Undo button only where the existing undo stack still has that entry; undo after restart uses the existing undo.json eligibility and checks destinations before acting. Nothing replays automatically. 6. OPUS-06 Copy rows / Export listing: Copy as table (selected rows, shown columns, header line, TSV on the clipboard via the existing CopyDetails path, only on the user's command) and Export listing... (CSV or TSV file of ShownRows in view order with shown columns, RFC 4180 quoting, UTF-8 BOM for CSV). Uses displayed values only; no content reads, hydration or recursion. 7. OPUS-07 Aliases: Settings -> Navigation aliases (name -> path), "@name" syntax in the address bar (@name\sub too), an Alias suggestion kind ranked above recent folders, validation (letters, digits, - _), real paths win over aliases, a missing target reports "Alias @x points to a missing folder" and does not navigate elsewhere; rename/remove; persisted in aliases.json. 8. OPUS-08 Image marking: in image preview, M (and a Mark button) toggles a mark on the shown image; marks are a built-in "Marked images" collection (OPUS-04 store) separate from selection, ratings and pin/follow; Previous/Next marked (Shift+Left/Right in the preview) steps through marked images present in the listing; works in sidebar, PiP and windowed hosts. 9. Verification (OPUS-10 for 01..08): scenario workflows-22 on owned D:/Temp fixtures covering each workflow through UI state, files and restart (profile reload), clipboard checks through a private clipboard owner only where the scenario owns it, resource figures (collection/history/flat enumeration bounds); regressions menus-ui, index-service, content-index; one release with package checks and the installed check. Source ready for validation 2026-11-20 (not verified): OPUS-01 Notes/Workspaces.cs + PaneWorkflows.OpenTabSet (sidebar Workspaces: click replaces, middle click adds, menu Rename/Update/Remove; missing folders recover to the nearest existing folder with a pane notice); OPUS-02 Notes/PairedPanes.cs (folder menu Tools group: Link panes / Unlink panes / Re-link at current folders; the link belongs to the panes, not a tab: outside its root following pauses with a notice in the other pane and resumes below the root; tab closes do not change it; saved in a workspace when linked); OPUS-03 PaneWorkflows nesting (View: Expandable folders, Right/Left keys, NestSort keeps members under their folder, Selected drops items carried by a selected folder) and Flat view (bounded FileVisibility.Subtree, Location sort), MainWindow.SubmitShaped asks Keep folder structure / Flatten for Copy/Move to other pane and Send to; OPUS-04 Notes/Collections.cs (sidebar Collections, item menu Add to collection, Drop bin Save as collection, Remove from collection separate from Delete, Forget missing items keeps offline members); OPUS-05 Notes/OperationHistory.cs (DataFolder.Bulk/history.json, 500/90 days, History menu Operation history window with Open folder and Undo only while the Undo history holds the same entry, Settings Privacy clear; Ctrl+H stays Show hidden files); OPUS-06 Columns/ListingExport.cs (Copy as table, Export listing CSV/TSV with BOM through CopyText.Render); OPUS-07 Notes/Aliases.cs (@name and @name\below in the address after real paths, Alias suggestions before recent folders, folder menu Add alias / Path aliases dialog instead of a Settings page, missing targets reported without navigation); OPUS-08 Notes/ImageMarks.cs (preview header Mark / previous / next marked, moving with the preview to PiP and windowed hosts; M and Shift+Up/Down in Quick View). Scenario workflows-22 (Workflows22Verification.cs). Validated 2026-11-20: ticket 50ac97d6 stage s22-workflows-1.1.86 (debug attempt 2 failed CS0136, corrected in 96ebb1d on the same ticket), package checks 2,498/0, workflows-22 55/55, menus-ui 228/0 failures, index-service 26/26, content-index 25/25, indexed-sizes 5/5; released as 1.1.86 (tag v1.1.86 = 96ebb1d). Stage-closure assessment: no material design debt (stores share JsonStore; nesting and listings live in PaneWorkflows). Blockers 0, tracked deferrals 0. |
| S59 - Light update packages | COMPLETE (1.1.87; LIGHT-04 met by the owner's installed light update 1.1.87 to 1.1.88, 2026-11-22) | LIGHT-01..04, with UNDO-01 and HELP-01 (owner requests 2026-11-21, spec 1.49); affected DELIVERY-04, UPDATE-01..03 and the installer | After S22 and before S58 (owner decision 2026-11-20, spec 1.47) | Plan: 1. Release build: manifest diff against the previous release, `Pathweft-<v>-update.exe` (Inno Setup, same AppId) with changed/new files, removal list, base version and base-manifest hash, in SHA256SUMS. 2. Updater: pick the light package only after the base version, base manifest and every installed file hash match; otherwise the full installer; dialog shows the choice and size, cancellable check. 3. Light installer recheck before changing anything, fallback to the full installer in the same dialog, post-install manifest check. 4. Verification: base + light = new manifest in the release build; update scenarios with the actual installer in the isolated per-user harness (light path, changed file, other base) and the app scenario (choice, reasons, skipped release, cancel); one release, then the owner's installed update to the next release confirms the light path. Released 1.1.87 (25d2dac), verified as recorded in docs/verification/2026-11-21-release-1.1.87.md; LIGHT-04's installed light update is checked with 1.1.88. |
| S46b - Activity command lines | RELEASED (1.1.88, 2026-11-22); pending issue #12 (some short runs have no command line) | ACTIVITY-07; affected ACTIVITY-03 (store limit), ACTIVITY-05 (MCP fields) | Owner request 2026-11-22, before S58 | Plan: 1. Recorder: kernel process start/rundown CommandLine, masking and cap, starting folder from the process parameters, shared texts table, 1 GiB store with trim-and-retry, profile-instance names. 2. MCP: command_line, working_directory, root_command_line, name filter on the command line, old stores answer. 3. Settings hint and Help. 4. Verification: self-test masking checks, packaged check of old and new stores, private elevated recorder run (PATHWEFT_PROFILE) whose store holds masked command lines and folders, then release 1.1.88. |
| S60 - MCP index and content status | RELEASED 1.1.89 (27af2f9; docs/verification/2026-11-23-release-1.1.89.md) | MCP-08; affected MCP-01, MCP-03, MCP-05, SEARCH-09 | Owner request 2026-11-23, before S58 ("Start working in S58 but implement this first") | Plan: 1. MCP tools passing through the installed service's read-only status, content_status, content_scopes and content_state; structured updating fields, visible_only and capped locations on search_files; batched get_folder_size. 2. Help, PERFORMANCE-MCP.md, whatsnew, release notes. Verification: debug MCP checks (replies or stated unavailability, structured rejections, 23 read-only tools), packaged checks on the delivered MCP, a read-only call of each new tool against the installed index service, gated release 1.1.89 with its light package from 1.1.88. |
| S61 - Live analysis CPU | RELEASED 1.1.90 (b83dd05; docs/verification/2026-11-23-release-1.1.90.md); owner-window measurement and issue #13 pending | MONITOR-26; affected MONITOR-24, MONITOR-25 | Owner question 2026-11-23, before S58 | Plan: 1. Incremental live tables: sort and filter only on change, the process table ordered by moving only out-of-order rows (WPF live sorting measured at about 160 moves per sample), no table replacement without a new sample. 2. whatsnew and release notes. Verification: performance-analysis scenario (existing process table, pin, filter and sort checks, plus the MONITOR-26 automation-client measurement), packaged checks, gated release 1.1.90 with its light package from 1.1.89, then the owner's installed window measured again by thread CPU and a dotnet-trace (at most half of the 1.1.89 window's 65.8% of one processor). Criterion revision 2026-11-23, prospective, after attempts 1-12 of ticket b806f2b3 (their failures stand): the fixture bound of 10% of one processor became the client's added cost above the no-client baseline at most half of the reset cost, and the listening check became provider-side registration plus delivered events, because the in-process test client's delivery stalled in some runs while WPF kept raising events. Renewed ticket c91414c5 attempt 1 then measured an added cost of 28.9 points against a limit of 27.7 (failed, recorded); its comparison replayed three resets per sample, half of the six that 1.1.89 performed (two refreshes of three resets), so it now replays six, and the scenario records how many row containers are realized. Correction attempt 4 then showed the in-process client registered but receiving no events at all and the reset window stalled (one sample in 20 s): a UI Automation client inside the provider's process is unreliable, so the measurement now uses an out-of-process client (Windows PowerShell with a compiled UIAutomationClient listener, the same subtree handlers and cache), as real accessibility, text and capture tools are. |
| S62 - Folder sizes on a busy drive | RELEASED as 1.1.91 (tag v1.1.91 = b4742fb; docs/verification/2026-11-23-release-1.1.91.md); owner-window check pending | CORE-28; affected CORE-18, CORE-20, SEARCH-10 | Owner report 2026-11-23 after installing 1.1.90, before issue #13 and S58 | Plan: 1. Drive-root containment in SizeCache.Within. 2. Changes below a row taken once a second; changed rows take the index total after it read the journal; a walk interrupted by a change is not restarted at once. 3. Repeated invalidation of the same path skips repeated cache deletions. 4. Help: folder sizes. 5. Analyze space waits for a loading index store; the administrator analysis uses the index; the index service keeps sizes across record reuse in one journal batch. Verification: sizes and live-indexed-sizes scenarios on a debug build, package checks, then the owner's window with C:\ panes below 10% of one processor once the index is ready.; index store unit tests and a release build of the index service |
| S63 - Send with in Transfer | RELEASED as 1.1.92 (tag v1.1.92 = 413eefc; docs/verification/2026-11-23-release-1.1.92.md) | MENU-11; affected MENU-06 | Owner request 2026-11-23 | ContextMenus.cs AddOthers tags "send with" entries shell:transfer, GroupItemMenu puts them in Transfer; MenuOrganizedVerification checks Send with Tailscale... under Transfer; Help entry. Verification: windows-debug, menus-organized scenario, release package checks. |
| S64 - Analysis refresh from the index | RELEASED 1.1.93 (6508f82; docs/verification/2026-11-23-release-1.1.93.md); owner check pending | CORE-29; affected CORE-28, SEARCH-10 | Owner report 2026-11-23 after installing 1.1.92 | PaneSpace.cs: watcher-driven refreshes wait IndexCatchUp after the last change and take index totals (branch walk with preferIndex; full refresh on overflow or root change with preferIndex); Ctrl+R/Try again still measure. SpaceRefreshVerification CORE-29 check; Help, whatsnew. Verification: windows-debug, space-ui refresh scenario, release package checks, then the owner's D:\ analysis showing Indexed rows. |
| S65 - Analysis snapshot | RELEASED (1.1.94, v1.1.94 = ee0d9a1) | CORE-30; supersedes CORE-29's watcher refresh; affected CORE-28, SEARCH-10 | Owner 2026-11-23 after the 1.1.93 report | PaneSpace.cs: a non-forced refresh only marks the analysis stale (footer); F5 runs the full refresh from the index with the known rows kept (QuietRefresh); Ctrl+R (MainWindow, PaneView.Refresh measure) and Try again measure on disk; RefreshSpaceBranches, the IndexCatchUp wait and the branch bookkeeping removed. SpaceRefreshVerification rewritten (change reads nothing; F5 from the index; coalescing; shrink/rename/removal after F5; Ctrl+R on disk; private-desktop delete steps press F5); SpaceAnalysisVerification uses Ctrl+R for its exact metadata pass and F5 after external writes. Help, whatsnew. Verification: windows-debug, space-refresh and space scenarios, release package checks, then the owner's D:\ analysis (Indexed rows, quiet processor). |
| S66 - Administrator view keeps the index | RELEASED (1.1.95, v1.1.95 = 1aee118) | Index service IDX-03, IDX-08 (docs/index-service/SPEC.md) | Owner 2026-11-24 after installing 1.1.94: switching to administrator view "broke the indexing status" | security.rs: the scan TokenCache keeps only standard (not elevated) tokens, an elevated-only owner waits; AccessCache keyed by SID and elevation; ffi token_elevated. Unit tests; Help, whatsnew. Verification: Rust gate cargo test (lib and bins) and release build; scripts/Test-ElevatedClient.ps1 on private elevated console instances (1.1.94 binary fails, new passes); packaged checks; release 1.1.95 with its light package from 1.1.94; then the owner's switch to administrator view with T:/H: staying ready. |
| S67 - View switch keeps the analysis indexed | RELEASED (1.1.96, v1.1.96 = 2f3fd9c) | CORE-31 | Owner 2026-11-24: F5 in the D: analysis "is instantaneous", the earlier 7-minute walk was not | PaneView.RefreshAccessMode re-runs the analysis with preferIndex true (was false since the administrator session predated the index); space-refresh scenario check; Help, whatsnew. Verification: debug build and space-refresh/space-ui/space scenarios; release publish; packaged checks; release 1.1.96 with its light package from 1.1.95. |
| S68 - Analyze space trusts the index; failed updates are reported | RELEASED (1.1.97, v1.1.97 = 4e3396b) | CORE-32, UPDATE-04, SEARCH-10 (revised) | Owner 2026-11-24: "with the current index implementation there is no way this behavior makes sense"; "So it did crash on the other update" (1.1.96 not applied, no setup log) | IndexedSearch.WaitForStoreAsync (no deadline, Ctrl+R cancels) and CurrentFolderSizesAsync (600 ms catch-up) replace LoadWait/Settle in PaneSpace and SpaceScan; Updater /LOG, started-update record, TakeOutcomeAsync and Failure; UpdateDialog.ShowInstallFailure with Open log; setup DeinitializeSetup logs the failure and reopens Pathweft; Help, whatsnew. Verification: debug build; space-entry, indexed-sizes, space-refresh, space-ui, space and light-update scenarios; release publish; packaged checks; release 1.1.97 with its light package from 1.1.96 |
| S69 - Mapped network drives use the index | RELEASED (1.1.98, v1.1.98 = aa16b6b) | IDX-20, IDX-21 (docs/index-service/SPEC.md) | Owner 2026-11-24: "Why is browsing M: so slow and lagging? Isn't everything indexed?" (pwindex sizes on M:\Books: not indexed; the share's store was rebuilt for about 30 minutes after every service start) | NetworkDrives maps a mapped letter to its share's UNC store (requests, queries, hits, Analyze space coverage) unless the letter has its own store; a rescanning store counts as ready; Store export/import, saved folder indexes (SYSTEM/administrators ACL) loaded at start, saved after scans, every 10 minutes and at shutdown, deleted with the root; parallel listing of UNC roots; Help, whatsnew. Verification: index-service cargo tests (saved tree round trip, parallel walk) and release build; Test-SavedFolderIndex.ps1 on a private console instance; debug build; indexed-sizes scenario (IDX-21 checks); release publish; packaged checks; release 1.1.98 with its light package from 1.1.97 |
| S70 - Address bar suggests variables | RELEASED (1.1.99, v1.1.99 = 5b29e3e) | BROWSE-13 | Owner 2026-11-24: "what I miss is any autocomplete suggestions" after typing %Lo in the address field | PaneSuggestions lists %NAME% rows for the environment variables naming a local folder; Enter opens, Tab writes %NAME%\; Help, whatsnew. Verification: debug build; browse scenario (BROWSE-13 checks); release publish; packaged checks; release 1.1.99 with its light package from 1.1.98 |
| S71 - Live analysis UI Automation cost (issue #13) | RELEASED (1.1.100, v1.1.100 = 4c934e2) | MONITOR-27 | Pending issue #13 from 1.1.90 (MONITOR-26 acceptance failed at 24.5 against 21.5 points); owner 2026-11-24: "you can continue onto the next stage" | The process table recycles row containers when rows move, realizes only its visible rows, and its rows raise only the values that changed (first scenario run: added cost 13.16 against at most 13.0, every realized row rebuilt its cell peers each sample; correction on the same ticket); the scenario's out-of-process client records every window Name change with its window and values, and the source is removed; whatsnew. Verification: debug build; performance-analysis scenario (MONITOR-24..27 checks); release publish; packaged checks; release 1.1.100 with its light package from 1.1.99; the owner's installed window measured read-only |
| S72 - eBook previews, network folders in administrator view, MCP paging | RELEASED (1.1.101) | EBOOK-01, ACCESS-09, MCP-09 | Owner requests 2026-11-24 ("Can we consider adding eBook previewers like the PDF ones?", "Like before, we can borrow the code from https://github.com/kovidgoyal/calibre", "I hope that you are also considering EPUB"; "M: break when I enable the admin view"; "If you, the owner of this product, couldn't tell the pagination system in the MCP... something needs improvement there"); before S58 | eBooks preview module (Preview/Ebook: EPUB and FB2 readers, MOBI/KF8 reader adapted from calibre, AngleSharp-to-FlowDocument layout, paged viewer with the PDF controls and contents); vendor/Calibre provenance and notices; NetworkDrives.IsNetwork and AdministratorSession.BrowsingFor route network listing, prefetch, Analyze space and the denied prompt to standard access; McpTools.Page and search_files paging fields and schema text; Help, whatsnew, release notes, version 1.1.101. Verification: debug build; ebook scenario (fixtures and the owner's library read-only), indexed-sizes scenario (ACCESS-09 check), performance-analysis scenario (MCP-09 checks); release publish; packaged checks; release 1.1.101 with its light package from 1.1.100; the owner checks M: in administrator view after installing |
| S73 - Clicks never drag; no transfer into the same folder | RELEASED (1.1.102, cf49120) | CORE-33 | Owner 2026-11-25: a double-click and then a single click on a video started a drag onto its own folder while the preview panel opened, and a failed Transfers card appeared | PaneView: drag distance measured on the screen from the press point, not in list coordinates that move when the preview panel resizes the list; no drag from the second press of a double-click; DropEffects compares folders without a trailing separator. MainWindow.Submit: a move drops items already in the destination folder and submits nothing when none remain. whatsnew, release notes, version 1.1.102. Verification: debug build; transfers scenario (drag and drop, same-folder rules, Ctrl+drop duplicate); release publish; packaged checks; release 1.1.102 with its light package from 1.1.101; the owner checks clicks on videos with the preview panel after installing |
| S74 - rars 0.13.0 qualification | RELEASED (1.1.103, d004460) | RAR-06; affected RAR-01..04, ARCHIVE-12 | Upstream review 2026-11-23 (rars 0.13.0 reader, writer and split-volume fixes; breaking Rust API); after issue #13 (closed in 1.1.100) | native/pathweft-rars ported to 0.13.0 (VolumeOutput sink type, rars::Timestamp, copy_times_by_id, stored_modification_time/times), version op 0.13.0/f7098c7, Cargo.lock; RarNative identity; build, provenance and qualification scripts to 0.13.0-pathweft.1; Reuse-ReleaseSources -RefreshRust re-vendors the Rust sources from the lock and build.ps1 refuses vendored sources that differ from it; RarContracts malformed-input and ARCHIVE-12 RAR writer settings contracts, UnRAR on that volume set; notices, ARCHIVES, whatsnew, release notes, version 1.1.103. Verification: DLL through the Rust gate and Export-RarsProvenance; RarContracts; UnRAR interoperability; missing and incompatible DLL (S4 UI trial not run: it uses the owner's clipboard); release publish; packaged checks; release 1.1.103 with its light package from 1.1.102 |
| S75 - Busy clipboard never ends Pathweft | RELEASED (1.1.104, v1.1.104 = 23412f2) | CORE-34 | Owner 2026-11-26: "Did pathweft crash?" (1.1.103 ended on Copy path from the item menu: CLIPBRD_E_CANT_OPEN) | ClipboardText.TrySet/TryGet and MainWindow.PutText; every text copy (item and archive menus, Ctrl+Shift+C, copy details, Copy as table, checksums, OCR text, remote addresses, report rows, search widget) and the checksum clipboard read go through it; transfers-clipboard scenario check on the private station; Help, whatsnew, release notes, version 1.1.104. Verification: debug build; transfers-clipboard scenario; release publish; packaged checks; release 1.1.104 with its light package from 1.1.103 |
| S76 - Move the window from the preview pane's top | RELEASED (1.1.106, v1.1.106 = f83f3fa) | CORE-35 | Owner 2026-11-26: "Can we make it so the top right area also allows draging?" | Chrome.cs PreviewPane_MouseDown (empty preview header area, down to the header's bottom, goes to CaptionDown), MainWindow.xaml PreviewPane MouseDown; Help (Top row), whatsnew, release notes, version 1.1.106. Verification: debug build; browse scenario; release publish; packaged checks; release 1.1.106 with its light package from 1.1.105; owner drag check after install |
| S77 - Loop button in the media preview | RELEASED (1.1.107, v1.1.107 = c52ff87) | PREVIEW-40 | Owner 2026-11-26: "Can we add a loop button in the playback preview section?" | Preview/MpvViewer.cs Loop button (CompactCommand accent toggle) and MpvPlayer loop-file option; Settings.PreviewLoop (previewloop); Media113Verification loop checks; Help (Space), whatsnew, release notes, version 1.1.107. Verification: debug build; existing scenario (media); release publish; packaged checks; release 1.1.107 with its light package from 1.1.106 |
| S78 - Preview inside the pane | RELEASED 1.1.108 | PREVIEW-41, CORE-36; CORE-35 revised | Owner 2026-11-26: "it opened inside the tab content and pushed left the navigation and content areas", "forcing the PiP mode in each panel and showing both previews" | PreviewCard.xaml(.cs) (the card: header and body moved from MainWindow.xaml, its own session, pin, mode and window); PanePreview.cs and PaneView.xaml (PreviewSlot docked right under TabsArea with the PreviewDivider strip, PipLayer over the list, slide, CORE-36 guard); PreviewModes.cs/QuickView.cs (cards per pane, PlaceCard, MoveHost, Follow per pane, RefreshPreviewHosts on pane changes); Notes/ImageMarks.cs per card; Chrome.cs PlaceCaption without the preview, PreviewPane_MouseDown removed; MainWindow.xaml preview column removed; PreviewCardsVerification.cs; PreviewCorrection/PreviewModes verification and packaged checks moved to the new hosts; Help, whatsnew, release notes, version 1.1.108. Verification: debug build; preview check (appearance -PreviewOnly); modes and preview-selection scenarios; existing scenario; release publish; packaged checks; release 1.1.108 |
| S58 - Batch embedded metadata | RELEASED (1.1.105) | OPUS-09, OPUS-09a, OPUS-10 for it; S21 metadata contracts, Properties/operation ownership | After S59 and before S6 (owner decision 2026-11-20) | Matrix established as OPUS-09a (spec 1.66). Source: Notes/EmbeddedMetadata.cs (handler read/write, capabilities, dates, Restore), Notes/MetadataDialog.cs (mixed values, review, Apply with Stop, per-file results; MainWindow.EditMetadata/RecordMetadata into Undo and Operation history), FileOps Undo kind meta, ContextMenus Tools → Edit metadata…, Help, whatsnew, release notes, version 1.1.105; also fixes ShellProperties.Read asking GPS_READWRITE (0x2) instead of GPS_FASTPROPERTIESONLY (0x8) for placeholders. Verification prepared: browse scenario step metadata (Notes/MetadataVerification.cs) on copies of .local/evidence fixtures (2026-11-26-metadata: mp3 flac m4a wma wmv made with ffmpeg from the specialist audio.wav; specialist sdr.mp4, docx, xlsx, pptx; JPEG/TIFF encoded in the test). Attempt 1 (ticket 0aa45566): debug ok, transfers 40/0, browse 92 passed 1 failed (FLAC's handler reports Rating writable but doesn't keep it, so its read-back and Undo failed; the busy-clipboard check compared the shared clipboard's sequence number, which the owner's own copies can move). Correction 1: FLAC not offered a rating, every write read back with what wasn't kept named per file, busy check compares the clipboard's text with the path. Attempt 2 (after correction 1): debug ok, browse 95 passed 1 failed (FLAC Undo: its handler also stores Album artist when Contributing artists is written, and drops part of several removals saved together; the busy-clipboard check could not tell its path from the same path left there by an earlier run's Copy path). Correction 2: a write also records for Undo any other detail the handler changed, Restore reads back and writes again on its own each detail left as it was, naming any still not put back; the busy check passes when the clipboard sequence is unchanged or its text is not the path. Attempt 3 (after correction 2): debug ok, browse 96 passed 1 failed (OPUS-09 all passed, FLAC Undo included; the busy-clipboard check failed again: the clipboard was written after the holder released and held the same path an earlier run copied, which the owner's clipboard sync can put back). Correction 3: the busy check fails only when the clipboard was written since and Pathweft's own process owns it, and says who wrote it. Attempt 10 did not compile (CS0111, a second GetClipboardOwner declaration; removed). Ticket 0aa45566 closed at the correction limit and renewed as cb6288e8: debug ok, browse 96 passed 1 failed (busy clipboard: not written, Pathweft reported the refusal, but the test's own holder couldn't open the clipboard, which another program on the shared desktop had open at that moment). Correction 4: the holder waits until it holds the clipboard, and the result says when it couldn't. Attempt 4 (cb6288e8): debug ok, browse 96 passed 1 failed: the session was locked (LogonUI), so Windows refused the clipboard to every program (OpenClipboard error 5, confirmed by a read-only probe); Pathweft reported the refusal, wrote nothing and kept running, but the holder could not hold it. Correction 5: a Windows refusal (error 5) counts as the refused write, named as such in the result; the refusal message, nothing written by Pathweft and no crash stay required. Attempt 7 (cb6288e8, after correction 5, 2cd17c4): debug ok, browse 98/0, transfers 40/0, release publish ok, packaged checks ok; released as 1.1.105 with its light package from 1.1.104 (docs/verification/2026-11-26-release-1.1.105.md). |
| S79 - Preview with administrator access | RELEASED (1.1.109, v1.1.109 = dc5ff2e) | ACCESS-10 | Owner 2026-11-27: "the previewer is not properly wired to use the admin toggle?" | AdministratorCopies.cs (new: Needed, Copy, Release, Cleanup and the worker side Apply); MaintenanceWorker.cs copy-file action (no prompt, like list); Preview/PreviewSession.cs (a refused local file previews from the copy, released with the preview); Preview/ArchiveTree.cs ReadDirectory (a refused folder lists through the session); EditorWindow.cs ReadBytes; AdministratorWindow.cs RefreshAdministratorPanes re-shows previews; MainWindow exit cleanup; AdministratorVerification.cs VerifyAdministratorCopies10; Help, whatsnew, release notes, spec 1.70, version 1.1.109. Verification: debug build; administrator scenario; existing scenario; release publish; packaged checks; release 1.1.109 with its light package from 1.1.108; owner check of C:\DumpStack.log in administrator view after install |
| S80 - Web pages open in the browser | RELEASED (1.1.110, v1.1.110 = b32bf85) | CORE-37; CORE-06 revised | Owner 2026-11-27: "Double click on an html file seems to be opening the code viewer instead of opening it in a browsesr" | EditorWindow.cs OpensInViewer (.html .htm .xhtml .shtml .svg) and TryOpen declining them; Open1111Verification.cs web-page double-click checks; AppearanceVerification.cs editor-routing check moved to .css; Help (Enter on a web page), whatsnew, release notes, spec 1.71, version 1.1.110. Verification: debug build; open check; existing scenario; release publish; packaged checks; release 1.1.110 with its light package from 1.1.109; owner HTML double-click after install |
| S81 - Search never shows an empty page of hidden hits | RELEASED (1.1.111, v1.1.111 = f1c20b4) | CORE-38 | Found by the appearance check on 2026-11-27 (its Match path criterion failed twice with 1.1.110: the first 200 name-sorted hits were .git and .local items, all hidden) | PaneSearch.cs LoadIndexedPage requests the next page while a page adds no visible rows and more results exist (was widgets and the first page only); Help (Search coverage), whatsnew, release notes, spec 1.72, version 1.1.111. Verification: debug build; full appearance check (the real Match path criterion); existing scenario; release publish; packaged checks; release 1.1.111 with its light package from 1.1.110 |
| S82 - New-tab + after the last tab | RELEASED (1.1.112, v1.1.112 = f4b063b; docs/verification/2026-11-27-release-1.1.112.md) | TABS-09 | Owner 2026-11-27: "Can we move the open new tab to always be at the right of the last tab instead of floting in the header?" | PaneView.xaml.cs PlaceNewTab moves the docked + onto the last tab's row at its right edge (after each strip layout); PaneView.xaml NewTabBox top-aligned; PreviewCardsVerification.cs TABS-09 check; Help, whatsnew, release notes, spec 1.73, version 1.1.112. Verification: debug build; full appearance check (with the preview card checks); existing scenario; release publish; packaged checks; release 1.1.112 with its light package from 1.1.111; owner check with his wrapped tabs |
| S83 - Start menu: correct behaviour over StartAllBack's flaws | RELEASED (1.1.115) | SAB-08 | Owner 2026-11-27: "That feature from StartAllBack is worse", "I don't need flawed implementations in post of being a real replica" (issue #15) | StartMenuShell.HasJumpList shows the arrow only when the jump list has items (kept until its files change); shortcuts' BSTR AppUserModelIDs are read (Pathweft's and Directory Opus's jump lists were looked up under the wrong ID); recent programs and the All Programs highlight keep Pathweft's behaviour (SAB-08); the DEBUG render lists the programs with and without a jump list; Help, whatsnew, release notes, spec 1.75, version 1.1.115. Verification: debug build; debug render on the owner's laptop; full appearance check; existing scenario; release publish; packaged checks; release |
| S84 - Sign-in start and Start menu size fixes | RELEASED as 1.1.117 (v1.1.117 = 1970961; docs/verification/2026-11-29-s84-guest.md) | CORE-39, SAB-10 | S6d | Owner 2026-11-29: "The explorer integration also doesn't work (open with). And the start menu has size issues with scrollbars apearing were the original don't have" | Chrome.FinishHiddenStart shows with focus again (a maximized window saved before a sign-in start threw on its next showing, and folders from Explorer never opened); Transfers takes focus when maximized; StartMenuWindow.Refit sizes and places the open menu again once its rows are read; whatsnew, release notes, Help, spec 1.77, version 1.1.117. Verification: debug build; Sandbox guest: --tray start with a saved maximized window, then a folder from a second launch; the Start menu's left list not scrollable after the recent programs change; full appearance check; existing scenario; release publish; packaged checks; release |
| S85 - Start menu freezes, jump-list click, accent | RELEASED as 1.1.118 (v1.1.118 = 142c2f4; docs/verification/2026-11-29-s85-guest.md) | CORE-40, SAB-11 | S84 | Owner 2026-11-29 on 1.1.117: "the menu is glitching a bit, instead of waiting for me to click on the arrow to access the quick actions, they get actioned automatically. On the first load, the icons loaded, unloaded and loaded again", "which also freezes my mouse", "That happens with all programs and every other action", "the accent color/style is also not followed" | Agent.cs runs the keyboard hook and StartMenuHost.HookMouse on a dedicated hook thread (GetMessage loop, WM_QUIT on exit); jump lists open on an arrow click; StartMenuWindow icon cache; StartMenuOptions.StartAccent (ColorPrevalence + StartColorMenu) tints StartMenuSkin.Tint, watched live (Explorer\Accent); Sleep/Hibernate moon; issue #18 (Chrome.FinishHiddenStart, moved here from S6f); Help, whatsnew, spec 1.78, version 1.1.118. Verification: debug build; Sandbox guest: hook thread, Win/orb open, hover opens no jump list and an arrow click does, accent tint; existing scenario; release publish; packaged checks; release |
| S86 - Start menu warm-up, cascading All Programs, jump-list width | RELEASED as 1.1.119 (v1.1.119 = 330c501; docs/verification/2026-11-29-s86-guest.md; columns, jump-list view and picture icon are owner checks after install) | SAB-12 | S85 | Owner 2026-11-29 on 1.1.118: "The loading still needs tuning, it loads without cached icons and similar, that should happen in background as soon as the start menu becomes available. Aside from that, look at all these differences between reference and ours", "Have you also identified the change in widht of the menu?" | StartMenuWindow.Warm reads All Programs, jump lists and icons in the background at Prepare and after each Refresh (shared icon cache, jump-list cache); StartMenuCascade (new) draws All Programs and right-column menus as glass columns without scrolling; "Apps" folder; jump list widens the menu by 49 (StartMenuSkin.JumpWiden), 22-pixel rows, plain headings; Start_JumpListItems default 13; left-row hover and open jump list show the program's icon in the picture; Help, whatsnew, spec 1.79, version 1.1.119. Verification: debug build; Sandbox guest: first opening icons at once, All Programs columns without scrollbar, folder cascade; existing scenario; release publish; packaged checks; release |
| S87 - Indexed results checked on disk; menu icons | RELEASED as 1.1.120 (v1.1.120 = ab2ed2d; docs/verification/2026-11-29-s87-release.md; the ebook search and menu pictures are owner checks after install) | SEARCH-11, MENU-12 | S86 | Owner 2026-11-29 on 1.1.119: "I believe Pathweft itself could ping each result to validate that it at least exist on each search", "or that could be added to othe index API"; "when possible fix all these missing icons and review anything else missing. Also consider applying a filter/mask on any 3rd party icon like Transfer "Send with tailscale"". | FileVisibility.ProbeAll/HitsShown probe hits in the user's session (8 at once); PaneSearch hides gone hits, counts them in the status and compares paths exactly; StartMenuSearch drops gone hits; McpTools search_files adds exists. MenuIcons: one glyph table filled on ContextMenu.Opened and MenuItem.SubmenuOpened, other programs' pictures masked in the glyph brush or greyed (Themed), a generic glyph for a program's command without one; the menu template shows a tick for a checked row. Help, whatsnew, release notes, version 1.1.120. Verification: the index-service scenario (SEARCH-11 checks), the menu scenario (MENU-12 checks) and the existing scenario set; release. |
| S88 - All Programs opens at once; a press outside closes the menus | RELEASED as 1.1.121 (v1.1.121 = bdf9acc; docs/verification/2026-11-30-s88-release.md; both dismissals and the opening after a re-read checked in the guest; owner checks after install) | SAB-13 | S87 | Owner 2026-11-30 on 1.1.120: "More differences, `All programs` have a list population delay when loading. Also, it doesn't know when to autodismiss it, clicking outside still leaves it focused." | StartMenuWindow: a stale All Programs list is read again in the background (Reread) while the list already read is shown, only a list setting forgets it at once; PreviewMouseDown closes the cascade on a press away from its row; PressedAt, called by StartMenuHost's mouse hook for each press while the menu is shown, dismisses the menu for a press outside its windows and popups. Help, whatsnew, release notes, version 1.1.121. Verification: guest check of both dismissals and the opening after a re-read; the existing scenario set; release. |
| S89 - Folder openings never do nothing; previews let go of files | RELEASED as 1.1.122 (v1.1.122 = d0bfb0c; docs/verification/2026-11-30-s89-release.md; cause not reproduced, hardened; owner checks after install) | CORE-41, PREVIEW-42 | S88 | Owner 2026-11-30: "The windows integration is more time broken than working. Helium open in folder is already working after updating the program", "The opening action just doens't trigger. It is unlinked from Explorer.exe but it doesn't fall into Pathweft either", "I will remember you, that it breaks after every Pathweft update"; with a screenshot of a failed move: "The previewer shouldn't hold files captive" | App.xaml.cs: HandOff waits at most 10 s and logs a failure, OpenUnanswered opens an untaken folder in Windows' explorer, Listen survives any caller and failure, logs each request and opens it in the main window by type; HandOffLog.cs (handoff.log, 64 KB); QuickView.cs ReleasePreviews/EndPreviewHold/PreviewHeld; Ferry.Submit `ready`; MainWindow Submit (moves), Recycle, RenameCommitted and FileOps RenameManyAsync wait for the release; Help, whatsnew, release notes, version 1.1.122. Investigation: host read-only (routes intact, Setup mutex absent, listener pipe alive, elevated helpers leave before the mutex); three Windows Sandbox runs of the 1.1.120 to 1.1.121 update did not reproduce it (run 1 and 2: Setup could not get .NET, then waited on the index service install in the guest; run 3: `pathweft-indexd install` blocked in an LPC wait before registering the service, the guest's event log hung too). Verification: debug build; existing browse scenario; release publish; packaged checks; release 1.1.122; owner checks after install |
| S90 - The Start menu changes view as StartAllBack's, with its transition | RELEASED as 1.1.123 (v1.1.123 = 90e1232; docs/verification/2026-11-30-s90-release.md; owner checks after install) | SAB-14 | S89 | Owner 2026-11-30: "Another "issue" with [screenshot] the panels in StartAllBack transition between narrow and wide views, Pathweft just changes the value without any transtion animation." | StartMenuWindow.cs: Transition (snapshot of the view being left over the new one, 202 ms linear, StartAllBack's step), TransitionFrame on CompositionTarget.Rendering, EndTransition, Animated (TaskbarAnimations, client-area animation, high contrast); widened drives MenuWidth and PlacePicture; Place keeps the monitor during a transition; jump list, search and in-place All Programs switch through it; Help, whatsnew, release notes, version 1.1.123. Research: REA static analysis of StartAllBack (s90-rea-jump-widen.md). Verification: debug build; existing scenario; release publish; packaged checks; release 1.1.123; owner checks after install |
| S93 - Integration module and optional update modules | RELEASED as 1.1.125 (v1.1.125 = 2f72866; docs/verification/2026-12-01-s93-release.md; owner checks after install) | CORE-42 | S92 | Owner 2026-11-30: "maybe it would be smart to have a helper-service that doesn't need to be replaced on each update and redirect the call into a format that pathweft can understand", "I mean, we already have the index service, so we may as well, add this feature to a integration service and make both the index and integration helpers be optional update modules since they don't really need to change", "The first question is why we are stopping and resuming the index service each time", "ok, lets try it that way" | native/pathweft-shell: Router.cpp starts the helper beside it and logs each opening (HandOffLog.h); native/pathweft-integration/Integration.cpp: the helper (waits for Setup, starts Pathweft, falls back to Windows' explorer, logs); ShellRouter.proj (gated native build); Build-ShellRouter.ps1 builds the helper and probes the handler through it with handoff.log; FileExplorer.csproj: services\integration members; WindowsIntegration.cs: registration names the module handler, moved once from the copy beside Pathweft.exe; installer/Pathweft.iss: module SHA-256 checks, files replaced only when changed, index service stopped and installed only when changed or not registered here, machine class in the module, uninstall cleanup; build.ps1, Complete-ProtectedMigration.ps1, Invoke-UpdateProgressChecks.ps1 (unchanged module left in place), PackagedChecks; Help, whatsnew, release notes, version 1.1.125. Verification: source inspection; native build through the build gate; router probe through the helper in the package checks; debug build; existing scenario; release publish; packaged checks; update-progress checks; release 1.1.125; owner checks after install (the next update leaves the index service running; folder openings; handoff.log) |
| S91 - The Start menu fades in and out as StartAllBack's | RELEASED as 1.1.126 (v1.1.126 = d868295; docs/verification/2026-12-01-s91-release.md; guest check passed after correction d868295, found by the guest check: reopening during the fade-out blinked; owner check after install) (StartMenuWindow StartFade/FadeFrame/EndFade: the window layered only while it fades, alpha by SetLayeredWindowAttributes as StartAllBack's, kept against WPF by a WM_STYLECHANGING hook; picture Opacity with it) | SAB-15 | S90 | Found by the S90 analysis of StartAllBack: 135 ms fade in, 105 ms fade out, linear, same conditions as SAB-14 | StartMenuWindow open and Dismiss, the picture window; Help, whatsnew, release. Verification: debug build; existing scenario; release; owner check after install |
| S92 - Back and Forward list the tab's history on right-click | RELEASED as 1.1.124 (v1.1.124 = 32db30a; docs/verification/2026-11-30-s92-release.md; owner check after install) | BROWSE-14 | S90 | Owner 2026-11-30: "Can we add right click context menu to the back and forward explorer buttons to show the history of previous and next file paths?" | PaneView.xaml: right-click on Back and Forward; PaneView.xaml.cs: Nav_History (menu of the back or forward stack, icon, name, parent, tooltip, click and middle click), Back(steps)/Forward(steps) through Step; Help, whatsnew, release notes, version 1.1.124. Verification: debug build; existing scenario; release publish; packaged checks; release 1.1.124; owner check after install |
| S94 - Update checks refresh an offered release | RELEASED as 1.1.128 (v1.1.128 = f82e6e3; docs/verification/2026-12-01-s94-release.md; owner check after install) | UPDATE-05 | S6f | Owner 2026-12-01: "Why does pathweft only detects 126 [screenshot] ? I cannot recheck ?" | UpdateChecks.cs CheckForUpdate checks again while the window offers a release (not while choosing, downloading or installing) and RunUpdateCheck replaces an older offer; MainWindow CheckUpdates_Click opens the dot's release at once and starts a quiet check; UpdateDialog RestoreButtons returns to the offered state; AuxiliaryWindowVerification update checks; Help, whatsnew, release notes, version 1.1.128. Verification: debug build; windows scenario; existing scenario; release publish; packaged checks; release 1.1.128; owner check after install |
| S95 - Start menu first opening, jump lists, Quick access, Back and Forward | RELEASED as 1.1.129 (v1.1.129 = 43c24ee; docs/verification/2026-12-01-s95-release.md; owner check after install) | SAB-16, SAB-17, BROWSE-15 | S94 | Owner 2026-12-01 on 1.1.128: "I enabled/disabled it and the next time the rendering was broken for a few seconds [screenshot] this capture shows how it looked before loading the icons, but for a second everything loaded empty", "Also, the quick access items are not showing", "When I click in the explorer jump list, everything gets glitched", "the forward button shouldn't be enabled when there is nothing to forward to" | StartMenuWindow: Toggle waits for the first lists (listed, OpenWhenListed), Refresh reads the rows' icons before making them, ShowJump clears another program's list, FitJumpList fits the right column's height; StartMenuShell: StandIn stock icons, QuickAccess as Pathweft's Pinned (HasJumpList too); PaneView: BackButton/ForwardButton enabled by the history; Help, whatsnew, release notes, version 1.1.129. Verification: debug build; existing scenario; release publish; packaged checks; release 1.1.129; owner check after install |
| S96 - Start menu keeps its height | RELEASED as 1.1.130 (docs/verification/2026-12-02-s96-release.md; owner check after install) | SAB-18 | S95 | Owner 2026-12-02 on 1.1.129: "you need to try to avoid all these resizing"; he chose to keep StartAllBack's 49-pixel widening | StartMenuWindow: Fit takes the home view's height for every view, Refit re-places only from the home view; Help, whatsnew, release notes, version 1.1.130. Verification: debug build; existing scenario; release publish; packaged checks; release 1.1.130; owner check after install |
| S97 - Index connections per process | RELEASED as 1.1.131 (docs/verification/2026-12-02-s97-release.md; owner check after install) | SEARCH-12 | S96 | Owner 2026-12-02 on 1.1.130: Start menu search "The connection to the Pathweft index was lost. Search again to reconnect." | IndexServiceClient: at most 3 connections per process (turns), requests wait for one; Help, whatsnew, release notes, version 1.1.131. Verification: debug build; existing scenario; release publish; packaged checks; release 1.1.131; owner check after install |
| S98 - Start menu search waits for typing to stop | RELEASED as 1.1.132 (docs/verification/2026-12-02-s98-release.md; owner check after install) | SEARCH-13 | S97 | Owner 2026-12-02: "Can you not white half a second at least before sending the first connection?", "I mean to wait for me to stop writting" | StartMenuWindow.Search waits FilesDelay (500 ms, restarted by each letter) before FilesAsync; Help, whatsnew, release notes, version 1.1.132. Verification: debug build; existing scenario; release publish; packaged checks; release 1.1.132; owner check after install |
| S99 - Folder views refresh at most every 5 seconds | RELEASED as 1.1.133 (docs/verification/2026-12-02-s99-release.md; owner check after install) | CORE-43 | S98 | Owner 2026-12-02: "Remember that this is what F5 is for, real time update dones't make sense. It should show the snapshot as the folder was when I opened it", "You may include live update if you want to keep it, but it should happen no more frequent that every 5 seconds", "The context menu `Quit` also doesn't work" | SizeCache.Key uses a full path as it is; PaneView: outside changes re-read at most every LiveRefresh (5 s), not while a read runs (listingReads); MainWindow.Quit closes the other windows; Help, whatsnew, release notes, version 1.1.133. Verification: debug build; existing scenario; release publish; packaged checks; release 1.1.133; owner check after install |
| S100 - Start menu All Programs row, power menu, I/O pins and command lines | RELEASED as 1.1.134 (docs/verification/2026-12-02-s100-release.md; owner check after install) | SAB-19, SAB-20, MONITOR-28, MONITOR-29 | S99 | Owner 2026-12-02: "For whatever reason the all programs button increases in size by close to 20% after loading", "Missing icons and the update pending notification", "Pinning a process doesn't work in the disk i/o table, only in CPU and RAM", "why is the command line unavailable?" | StartMenuWindow NaturalHeight invalidates its unbounded measurement; StartMenuPower.Menu/UpdatePending/Estimate and PowerMenu icons, separators, update items, placement and badge; Drive/Folder I/O pins (PerformanceIoTableRow, ioPins); native and administrator-session process metadata; Help, whatsnew, release notes 1.1.134 | Build and packaged checks through the gated release chain; owner check after install |
| S101 - Startup sources, filter box alignment and Start search paths | RELEASED as 1.1.135 (docs/verification/2026-12-02-s101-release.md; owner check after install) | MAINT-46, MAINT-47, MAINT-48, SAB-21 | S100 | Owner 2026-12-02: "The text alignment is not right in the input box of Start Up optimization.", "Also lghub doesn't appear anywhere listed there... we may be missing some sources.", "lghub keeps launching itself somethow", "Any way we can highlight the fullpath in the start search?", "Not just tooltips, that requires me hovering the mouse one entry at a time." | MaintenanceStartup packaged startup tasks, approval records without a source and other software's automatic services; StartupEdits/ValidateRestore for packaged task State; PerformanceFilter template padding; StartMenuWindow result path line (FitPath); MaintenanceGuidance.json maxBuild 26300; Help, whatsnew, release notes 1.1.135 | Build and packaged checks through the gated release chain; owner check after install |
| S102 - Leftover startup records and packaged app names | RELEASED as 1.1.136 (docs/verification/2026-12-02-s102-release.md; owner check after install) | MAINT-49 | S101 | Owner 2026-12-02: "what is the meaning of Not registered? This feels like a workaround... is this behavior at least generalized?", "Any way we could add a clean button to that not registered type of event? I see quite a few even for uninstalled software" | MaintenanceStartup Leftovers/LeftoverEdit/LeftoverRecords and PackageString; Maintenance StartupEdits/ValidateRestore for leftover records; MaintenancePanel Clean label, multi-select and CleanLeftovers; Help, whatsnew, release notes 1.1.136 | Build and packaged checks through the gated release chain; owner check after install |
| S103 - Centred Start menu, kept All Programs menu, power menu and customization | RELEASED as 1.1.137 (docs/verification/2026-12-02-s103-release.md; owner check after install) | SAB-22, SAB-23, SAB-24, SAB-25 | S102 | Owner 2026-12-02: "For whatever reason the start menu is not that centered", "why is the rendering not cached and refreshed only if/when the entries change?", "Hibernate shouldn't appear when expanded", "do we have any settings page to customize like it can be done in StartAllBack?" | StartMenuWindow Place centring, AllProgramsMenu/EntriesKey and warm-up; StartMenuCascade HideAll and one-time glass; StartMenuPower Menu(button); Settings Customize the Start menu; Help, whatsnew, release notes 1.1.137 | Build and packaged checks through the gated release chain; owner check after install |
| S104 - Light update from earlier releases | RELEASED as 1.1.138 (v1.1.138 = ce3d1e2; docs/verification/2026-12-03-s104-release.md; owner check after install) | LIGHT-05 | S103 | Owner 2026-12-03: "137 directly download 407 MB... I find the update logic a bit all over the place... even if the jump is  2 subversions, the modified files are likely still the same" | build.ps1 and New-LightUpdate.ps1 several bases; installer content check; Updater.Choose bases; LightUpdateVerification and Invoke-UpdateProgressChecks cases; Help, whatsnew, release notes 1.1.138 | Build, packaged checks and installer harness through the gated release chain; owner's update to the release after 1.1.138 |
| S109 - A folder's date is the latest change inside it | RELEASED as 1.1.139 (docs/verification/2026-12-03-s109-release.md) | COLS-06 | S104 | Owner 2026-12-03: "14:12 childs ... 15:48" | Index service: newest change per folder kept with the sizes and answered by folder_sizes; Pathweft rows, age badge, date group, sort, tooltip and Latest change use it; Help, whatsnew, release notes | Index unit tests; debug build; existing scenarios; packaged checks; owner check after install |
| S110 - Content column | RELEASED as 1.1.142 (v1.1.142 = 85a0d91; docs/verification/2026-12-03-s110-release.md) | COLS-07 | S109 | Owner 2026-12-03: "add a "content" column ... help detect nested empty folder trees, of exe files with html in its content"; "the indexing service can handle the header analysis"; "a way to indicate that some of the files may be admin protected" | Index service: recursive file and folder counts per folder kept with the sizes, hidden counts under folders the caller cannot list, answered by folder_sizes; magic.rs header detection and extension mismatch; a background header reader (low priority, throttled, no recall) with the kinds kept per volume; file_kinds op with on-demand reads in the caller's identity; magic: and mismatch: query filters; PROTOCOL.md. Pathweft: the Content column (counts with glyphs, shield for hidden, empty-tree mark; file kind with mismatch warning), on-disk counts outside the index; Help, whatsnew, release notes | Index unit tests; index release build; debug build; existing scenarios; packaged checks; owner check after install |
| S111 - Start menu page in Pathweft's theme | RELEASED as 1.1.141 (v1.1.141 = 712a858; docs/verification/2026-12-03-s111-release.md) | SAB-26, TOOLS-10 | S107 | Owner 2026-12-03, on 1.1.140, with screenshots of Windows integration and Start menu: "the theme is not consistent in the new menu" | SettingsStartMenu: the page title, PreviewClipCombo for every choice, Tab-style Add folder, the bin remove button as Folder routes; whatsnew, release notes | Debug build; existing and light-update scenarios; packaged checks; owner check after install |
| S107 - Pathweft's own Start menu settings | RELEASED as 1.1.140 (v1.1.140 = 848813d; docs/verification/2026-12-03-s107-release.md) | SAB-26 (and issue #20) | S104 | Owner 2026-12-03: "initialize our settings based on StartAllBack and then use our custom wired overrides" | StartMenuSettings: the values in startmenu.txt in Pathweft's settings folder (their own file, revised from Settings.cs: the menu runs in the helper process and Settings saves all its lines from the window's process), initialized once from StartAllBack and Explorer\Advanced, watched by StartMenuSettingsWatcher; StartMenuOptions read from them; a Start menu page in SettingsWindow (SettingsStartMenu.cs) with Copy from StartAllBack; the Customize button opens it; Help, whatsnew, release notes. Issue #20 (tracked deferral to S108's guest session): BottomDetails and DriveGrouping are Explorer settings (StartAllBackCfg's strings), Start_AskCortana is "Use search flyout for more results", WinkeyFunction's values unknown; the last two are checked in the S108 guest side by side and added then | Debug build; existing and light-update scenarios; packaged checks; source inspection; owner check after install |
| S108 - Pathweft's own Start menu styles | RELEASED as 1.1.143 (docs/verification/2026-12-03-s108-release.md; SAB-27's themed glass tone and right-column differences go to S112, issue #21) | SAB-27 (and issue #20's Start_AskCortana and WinkeyFunction, from S107) | S107 | Owner 2026-12-03: "Own styles in code, but the first versions should be a 1 to 1 copy/inspired on the SAB files." | StartMenuSkin: code-drawn Windows 7 and Plain8 styles and the presets, measured from the installed style files; the style choice on the Start menu page | Guest side by side per style, light and dark, with StartAllBack's files absent for Pathweft; packaged checks; owner check after install |
| S112 - Themed Start menu glass and right column parity | RELEASED as 1.1.145 (v1.1.145 = 516ae4e; docs/verification/2026-12-03-s112-release.md; issue #21; Windows 7 search box edge tracked in #22, new-programs rule in #23) | SAB-27 (the colour acceptance left from S108), SAB-28 (owner report 2026-12-03) | S108 | Found by the product thread in S108's side by side | StartAllBack's glass colour under themed styles (static analysis and guest measurement) in StartMenuSkin.ApplyGlass; the right column's items and separators as StartAllBack lists them | SAB-27's side by side unchanged: each style, light and dark, matching colours; owner check after install |
| S113 - Index service without the Visual C++ runtime (issue #19) | RELEASED as 1.1.144 (docs/verification/2026-12-03-s113-release.md) | DELIVERY-06 | S6f (found there) | Found by the product thread in the S6f guest check | native/pathweft-index/.cargo/config.toml (+crt-static) with the index's cargo checks run from native/pathweft-index; PackagedChecks reads the packaged executables' imports | Index tests and release build; packaged checks (no VCRUNTIME/MSVCP import); clean Windows Sandbox guest without the runtime: install, start and a query answered; release 1.1.144 |
| S114 - New programs and the Windows 7 search box as StartAllBack's (issues #22, #23) | RELEASED as 1.1.146 (docs/verification/2026-12-04-s114-release.md; Default dark glass over a black wallpaper tracked as issue #24) | SAB-08 (revised), SAB-27 | S112 | Found by the product thread in S112's guest comparison | StartMenuItems.NewPrograms (StartAllBack's rule from its code); StartMenuItems.Recent lists new programs after the opened ones, newest first, drawn with the style's new-program row (StartAllBack's list builder, S114 guest check); StartMenuSkin.SearchRect and SearchFrame (223 x 24 at (20,11), the frame drawn twice) for a style with a SearchBox part | Debug build; guest side by side at Windows 7 (search box edges) and Default (All Programs not marked in a fresh guest; a program made during the session two hours past the start time is marked in both, or the stamp moved back for the check); existing and light-update scenarios; packaged checks; owner check after install |
| S115 - New-program dots and counters; Default dark glass (owner report on 1.1.146, issue #24) | RELEASED as 1.1.147 (docs/verification/2026-12-04-s115-release.md) | SAB-08 (revised), SAB-07 | S114 | Owner 2026-12-04 on 1.1.146; issue #24 found by the product thread | StartMenuSkin.NewMark (accent dot, accent counter) and Marked; StartMenuWindow.Row marks All Programs rows, the All Programs row's counter (no fill, the grey ClearValue bug gone); StartMenuCascade rows; StartMenuSkin.BottomBand bare and BodyLift white 0x07 in Default dark | Debug build; existing scenarios; guest Default dark side by side over black, grey and white wallpapers (panel and band within 3 levels of StartAllBack's); packaged checks; owner check after install |
| S121 - Countries and the map (GitHub issue #26) | SUPERSEDED by S125 (NET-39, NET-40) | Done in S125 with DB-IP IP to Country Lite | S120 | Same owner request | PerformanceNetwork.cs Columns | Network scenario; release |
| S124 - Preview window hides instead of closing; network service kept across updates (issue #31) | RELEASED 1.1.154 (v1.1.154 = 3c08de5; PREVIEW-45, DELIVERY-07; PREVIEW-43 revised; docs/verification/2026-12-05-s124-release.md) | Owner on 1.1.153's crash fix: "why should this window close? Isn't it dependent on the preview pane toggle? It should only hide when nothing is focused, not close": the floating preview window's own close hides it and turns the preview off; it only closes when the preview is docked or in picture in picture, or Pathweft exits. Issue #31: netd supplied from a retained build while native/pathweft-network, its Cargo.lock and the toolchain are unchanged | S120 | Owner, 2026-12-05; Network Index service thread | PreviewModes.cs; release scripts NetworkServiceRoot | browse scenario; a release with no network change ships the previous netd hash; release |
| S125 - World map, countries, per-app columns, Protect seen columns, scanner device names (issue #26) | RELEASED as 1.1.155 (NET-39..NET-44; NET-37 and NET-38 revised; docs/verification/2026-12-05-s125-release.md) | Owner on 1.1.153: "much better, still missing the world map."; on the new-apps card: "the log on top is not a good idea, and there is no way to dismiss it? I would probably just add a first/last/total seen column into the table"; on the scanner: "not everything can just be generic, [...] It seems to be missing a translation table."; "world map"; "per app filter". A globe segment shows the map; countries, flags and makers come from shipped tables (vendor/NetworkData); Columns keeps the apps panel as its left column with WAN & LAN and Export; Protect gets First Seen, Last Seen, New apps and a row menu; the scanner asks the devices that answered for their names (NetBIOS, mDNS, SSDP) | S124 | Owner, 2026-12-05 | NetworkGeo.cs, NetworkMap.cs, NetworkProbe.cs, PerformanceNetwork.cs, NetworkProtect.cs, NetworkScanner.cs, scripts/build-network-data.py | network scenario (countries, map, WAN & LAN, CSV, Protect columns and menu, fake probes), Help checks, captures, package; release 1.1.155 |
| S136 - Traffic Monitor defaults, faster Columns, Protect details | RELEASED as 1.1.166 (v1.1.166 = e6757d1; docs/verification/2026-12-07-s136-release.md; NET-63..NET-66) | Owner on 1.1.165: "the filter should be disabled by default and the 3 columns take a while to load"; "It doesn't remember the Live Connections togle, by default it should be enabled."; "for the epxanded app row you can use your guts on what could be useful". Apps panel closed by default and remembered, Live Connections on by default and remembered, one-pass hosts in the service with the traffic types on their own connection, the expanded Protect row | S135 | Owner, 2026-12-07 | native/pathweft-network/src/api.rs, Settings.cs, PerformanceNetwork.cs, NetworkProtect.cs, NetworkProtectDetails.cs, NetworkVerification.cs, HelpWindow.xaml.cs, whatsnew.txt | cargo tests; netd release build; debug build; network scenario; existing; light-update; packaged checks; release 1.1.166 |
| S137 - .blend preview, column drag, Maintenance cards | RELEASED as 1.1.167 (v1.1.167 = a416dcb; docs/verification/2026-12-07-s137-release.md; PREVIEW-46, COLS-09, MAINT-80) | Owner on 1.1.165: "Why .glb can be previewed but .blend cannot?" (blend-viewer); "the widget takes a long wile to load"; "windows apps is not clickable otherwise". Owner on 1.1.166: "consider allowing me to drag the columns in the file explorer". Bundled pathweft-blend converter (blend-viewer crates) feeding F3D, data column headers so WPF's column drag starts, Cleanup sized alongside the other Maintenance reads | S136 | Owner, 2026-12-07 | native/pathweft-blend, Preview/BlendConverter.cs, Preview/F3dViewer.cs, BlendVerification.cs, PaneColumns.cs, PaneView.xaml.cs, ColumnDragVerification.cs, MaintenancePanel.cs, MaintenanceVerification.cs, FileExplorer.csproj, HelpWindow.xaml.cs, whatsnew.txt | converter cargo tests and release build; debug build; existing; light-update; packaged checks; release 1.1.167 |
| S138 - Windows apps package manager (P1a) | RELEASED as 1.1.168 (v1.1.168 = 558c026; docs/verification/2026-12-07-s138-release.md; MAINT-50..MAINT-63) | Windows apps Discover/Updates/Installed views across 9 package managers (WinGet CLI, Scoop, Chocolatey, npm, pip, Cargo source builds, .NET Tool, PowerShell 5/7), collapsible filter pane, options dialog, serialized queue, typed elevated `package-operation`, My forks and ignore/skip/pause hard gate, Help/notices/fixture verification (MAINT-50..MAINT-63) | S137 | Owner, 2026-12-07 | Packages/*.cs, Maintenance.cs, MaintenancePanel.cs, MaintenanceProcess.cs, MaintenanceWorker.cs, MaintenancePackagesVerification.cs, MaintenanceAppsVerification.cs, MaintenanceVerification.cs, SpecialistVerification.cs, Settings.cs, SettingsWindow.xaml.cs, FileExplorer.csproj, HelpWindow.xaml.cs, whatsnew.txt, docs/THIRD-PARTY-NOTICES.md, vendor/UniGetUI/*, tests/PackagedChecks/Maintenance134.cs | debug build; host-safe maintenance-packages scenario + screenshots; selftest; packaged checks |
| S155 - HTML parser security advisory | RELEASED as 1.1.185 (v1.1.185 = efcb47a; PREVIEW-54; docs/verification/2026-12-09-s155-release.md) | Owner on 1.1.184: "Feel free to fix the security advisory". AngleSharp advisory GHSA-h5fx-ppwm-hhh5 (quadratic duplicate-attribute scan, fixed in 1.8.2): AngleSharp 1.11.1, AngleSharp.Css 1.6.0, HtmlSanitizer 11.0.88; PREVIEW-54 checks in existing. |
| S156 - Services index as proper UI | RELEASED as 1.1.186 (v1.1.186 = 61f7c44; SERVICES-03; docs/verification/2026-12-09-s156-release.md) | Owner: "Start working on #46" (item 3). SettingsIndex.cs builds index chips and tiles, root rows with kind, entries, state dot and error, content tiles and per-folder panels with a progress bar and count chips; SettingsWindow.xaml templates. Verification: index-service and content-index scenarios (substitute services) with captures; existing, light-update, maintenance-packages, appearance-preview and packaged checks. |
| S157 - Drive health strip | RELEASED as 1.1.187 (v1.1.187 = a9634ad; DRIVE-03; docs/verification/2026-12-09-s157-release.md) | Owner: "Start working on #46" (item 4). PerformanceDrive.cs builds the health strip: name and health pill with a coloured dot, life and temperature bars, tiles for hours, writes and Windows Storage status. Verification: the drive scenario's four given readings with captures; existing, light-update, maintenance-packages, appearance-preview and packaged checks. |
| S158 - Firewall rules report as a card | RELEASED as 1.1.188 (NET-67) | Owner: "Start working on #46" (item 5). NetworkProtect.cs builds the report: count tiles, owner bar and legend, checklist with count badges and Remove stale; FirewallRules.cs keeps the counts only. Verification: network scenario checks and capture 4b-protect-rules; existing, light-update, maintenance-packages, appearance-preview and packaged checks. |
| S159 - Memory bar and handle types panel | RELEASED as 1.1.189 (MONITOR-31; also #47 F3D teardown fix) | Owner: "Start working on #46" (item 6). PerformanceRamSummary.cs builds the RAM bar, legend and handle badge and the handle types panel; PerformanceProcesses.cs wires them in place of the text lines. Verification: drive scenario checks and capture ram-summary-handle-types; existing, light-update, maintenance-packages, appearance-preview and packaged checks. |
| S160 - Network widgets with bars | RELEASED 1.1.190 (NET-68; v1.1.190 = 3d26049; docs/verification/2026-12-09-s160-release.md) | Owner: "Start working on #46" (items 15 and 7). NetworkWidgetBars.cs builds the Protect widget's allowed and blocked bar and new-apps badge and the Network Scanner widget's online and offline bar; PerformanceNetwork.cs and NetworkScanner.cs use them in place of the fixed foot lines; NetworkDigest.cs drops the New apps panel that had no place in the UI since NET-42. Verification: network scenario checks and captures 7-network-widgets-protect and 7b-network-widgets-scanner; existing, light-update, maintenance-packages, appearance-preview and packaged checks. |
| S161 - Coloured state and size cells in Maintenance | RELEASED 1.1.191 (MAINT-92; v1.1.191 = da38534; docs/verification/2026-12-09-s161-release.md) | Owner: "Start working on #46" (item 8). MaintenanceCells.cs builds the State, Result and Status cells with a dot in one of five tones and the Size cells over a bar in proportion to the largest row; MaintenancePanel.cs and Packages/WindowsAppsController.cs use them; MaintenancePackagesVerification.cs checks the tones, a fixture Cleanup table and the real Discover, Security check and Installed tables, with capture maintenance-security-result. Verification: debug build; existing, light-update, maintenance-packages and appearance-preview scenarios; captures inspected; release publish; packaged checks; release 1.1.191. |
| S162 - Maintenance status bar | RELEASED 1.1.192 (MAINT-93; v1.1.192 = 2ca350f; docs/verification/2026-12-09-s162-release.md) | Owner: "Start working on #46" (item 9). MaintenanceStatus.cs turns the footer into a status bar: a step bar with "i / N" while a batch runs, outlined pills in five tones for summaries, and summary builders for Clean leftovers, Security check Apply and Restore and Uninstall; MaintenancePanel.cs uses it and keeps the Analyze all step count; MaintenancePackagesVerification.cs checks the real Security check summary, sample summaries, a step, an Apply summary and the builders, with captures maintenance-status-step and maintenance-status-summary. Verification: debug build; existing, light-update, maintenance-packages and appearance-preview scenarios; captures inspected; release publish; packaged checks; release 1.1.192. |
| S163 - Performance detail bar and investigation table | RELEASED 1.1.193 (MONITOR-32; v1.1.193 = eb6184d; docs/verification/2026-12-10-s163-release.md) | Owner: "Start working on #46" (item 10). PerformanceDetail.cs: PerformanceDetailBar turns the System analysis detail line into a range pill, TransferWarn, RiskHigh and Accent state chips and a trimming note; PerformanceCells builds the investigation table with Signal chips, Started, Handles and Parent columns, KB/MB/GB working sets for a RAM moment and slow-boot chips. PerformanceHistory.cs (table-only fact fields, not in the MCP payload), PerformanceAdoption.cs (boot slow starters), PerformanceInvestigation.cs (moment rows carry their start time), PerformanceAnalysis.cs uses both. PerformanceDetailVerification.cs checks them in the network scenario, with captures performance-detail-bar and performance-moment-ram. Verification: debug build; existing, light-update, maintenance-packages, network and appearance-preview scenarios; captures inspected; release publish; packaged checks; release 1.1.193. |
| S164 - Operation history card | RELEASED 1.1.194 (OPUS-11; v1.1.194 = ad493e8; docs/verification/2026-12-10-s164-release.md) | Owner: "Start working on #46" (item 11). Notes/OperationHistory.cs: state pills (green done, red failed, amber partly done and cancelled, grey undone) in the list, and a card for the selected operation with the pill, When, From, To, Items and Undo rows, a red first-problem callout and a collapsed list of the affected items, instead of a tooltip; OperationRecord.Undone, set by Undo (FileOps.cs) when it puts everything back. OperationHistoryVerification.cs checks them in the network scenario with fixture records, with captures operation-history-done, operation-history-failed and operation-history-items. Verification: debug build; existing, light-update, maintenance-packages, network and appearance-preview scenarios; captures inspected; release publish; packaged checks; release 1.1.194. |
| S165 - Windows Update manager | RELEASED 1.1.195 (WU-01..WU-06, WU-10 for them on the host) | Owner (#48): "maybe we could integrate as well the code from my [fork folder] fork", as a rebuild for Windows 11; scope chosen by the owner: search and install, hide and unhide, installed and history, update policy controls. WindowsUpdate/WindowsUpdateAgent.cs (WUA search, history and Microsoft Update registration as the user; install, download, hide, unhide, uninstall and registration in the administrator session's maintenance worker, "windows-update", with COM progress callbacks and abort), WindowsUpdateErrors.cs (the fork's HRESULT table), WindowsUpdateView.cs (tabs, groups, pills, review card, progress bars, restart banner, history table) and the seventh Maintenance card. WindowsUpdateVerification.cs checks the page against a fake agent in the maintenance-packages scenario with captures windows-update-available, -review, -progress, -results, -history and -error. Verification: debug build; existing, light-update, maintenance-packages, network and appearance-preview scenarios; captures inspected; release publish; packaged checks; release 1.1.195. The real agent in a Windows Sandbox guest (WU-10) is tracked to S166. |
| S166 - Windows Update policies, offline scan, manual download | RELEASED 1.1.196 (WU-07..WU-09, WU-10 for them and the S165 real-agent guest run) | WindowsUpdate/WindowsUpdatePolicies.cs (three policies with states, recommendation and reason; "wu-policy" in the maintenance worker with the journal, Restore through "restore"; the drivers row keeps the former tweak's journal identity), WindowsUpdate/WindowsUpdateFolder.cs (the folder's download list), WindowsUpdateAgent.cs (wsusscn2.cab download, "offline-search" and "install-folder" in the worker, file downloads), WindowsUpdateView.cs (Policies tab, Offline scan source, Manual download, Download files, Install from folder with a review card), fake-agent checks with a test-owned HKCU policy key. Policies tab (automatic updates, drivers, Settings page visibility) through the tweak journal; offline scan with wsusscn2.cab; manual download and install from folder; a Windows Sandbox guest with networking runs the real agent: search, hide and unhide, history, Microsoft Update registration and one Defender definitions install. |
| S167 - Firewall move, uninstall and package dialogs, metadata review, tag chips | RELEASED 1.1.197 (NET-69, MAINT-94, OPUS-12, BROWSE-17) | NetworkMigration.cs (MigrationStep progress strip, MigrationOutcome pill, tiles, Changed outcomes expander, MissingRuleRow banner), MaintenanceAppWindows.cs (MaintenanceDialogParts, row-based UninstallConfirmWindow, UninstallResultsWindow, Leftovers confidence pills and outcome), MaintenancePanel.cs (results window instead of a message box), Packages/PackageDialogs.cs (package rows and fork callout), Notes/MetadataDialog.cs (ShowReview table, LeftAlone expander), Notes/NotesDialog.cs (tag chips); checks in the network, maintenance-packages (MaintenanceDialogsVerification.cs) and browse scenarios with captures 4f-protect-moved, maintenance-uninstall-confirm, maintenance-uninstall-results, maintenance-package-confirm, maintenance-leftovers, maintenance-leftovers-removed, metadata-review and notes-tag-chips. |
| S168 - Content of UTF-16 text, Leftovers table width | RELEASED 1.1.198 (COLS-10, MAINT-95) | native/pathweft-index/src/magic.rs (utf16_text keeps FF FE text out of MP3; tests with the owner's .ini bytes and a Layer I frame), src/bin/pathweft-indexd/kinds.rs (PWKINDS2; PWKINDS1 loads without MP3 kinds), MaintenanceAppWindows.cs (Location 290 px, no horizontal scrolling); index-test and index-release rust checks, debug build, existing, light-update and maintenance-packages scenarios with capture maintenance-leftovers inspected, release publish with the new index build, packaged checks. |
| S169 - Folder-size cache failure, cold right-click submenus | RELEASED 1.1.199 (CORE-46, MENU-13; v1.1.199 = 30ad89e; docs/verification/2026-12-10-s169-release.md) | SizeCache.cs (rollback-journal fallback, memory-only degrade, no exception out), PaneView.xaml.cs (watcher callbacks catch), Chrome.cs (StartupClock.Note), ShellMenu.cs and ContextMenus.cs (lazy submenus), FolderSizeVerification.cs and MenuVerification.cs (checks); debug build, sizes, existing and light-update scenarios, release publish, packaged checks. |
| S170 - Network service stop gaps | RELEASED 1.1.200 (NET-70; v1.1.200 = edd94aa; docs/verification/2026-12-10-s170-release.md) | native/pathweft-network/src/service.rs (stopped_at kept by shutdown and written as last_alive on a clean stop; the service_stopped gap recorded after Session::start; stopped_gap unit tests), scripts/network/Net30-GapCheck.ps1 (Sandbox guest stop and start); network service unit tests and release build, debug build, existing and light-update scenarios, Sandbox guest check, release publish with the new network service, packaged checks. |
| S171 - Command lines of short recorded runs | RELEASED 1.1.201 (ACTIVITY-08; v1.1.201 = b88f4df; docs/verification/2026-12-10-s171-release.md) | ActivityRecorder.cs (the command-line kernel session flushed every 100 ms; finished runs without a command line that ended within 5 s of a write held for the next write, none held at the last write), scripts/activity/Activity12-CommandCheck.ps1 (Sandbox guest check); debug build, existing and light-update scenarios, Sandbox guest check with the built application, release publish, packaged checks. |
| S178 - What caused a spike, ranges, traffic top apps | RELEASED 1.1.207, v1.1.207 = df3ada3 (MONITOR-33, MONITOR-34, MONITOR-35, NET-73) | PerformanceCounters.cs (CpuTracker, per-second shares in the sample), PerformanceInvestigation.cs (spike text, Detail, ended programs), PerformanceMarkerCard.cs (new), PerformanceTimeline.cs, PerformanceAnalysis.cs (ranges, Show in table), PerformanceNetwork.cs (hover top apps), PerformanceMarkerVerification.cs (new), NetworkVerification.cs, SpecialistVerification.cs and scripts/Invoke-SpecialistVerification.ps1 (performance-timeline scenario), HelpWindow.xaml.cs, whatsnew.txt, docs/releases/1.1.207.md | Gated debug build; scenarios existing, light-update, appearance-preview, network and performance-timeline pass; packaged checks, package and release 1.1.207 |
| S182 - Wrong archive passwords | RELEASED as 1.1.211 (v1.1.211 = ee99355; docs/verification/2026-12-12-s182-release.md; ARCHIVE-15) | Archive.cs (ArchivePasswordException, a failed password forgotten, inherited outer passwords told apart, Resolve names the nested archive), PaneView.xaml.cs (prompt for the archive that failed, failure panel), PaneAccess.cs (ShowArchiveFailure, Enter password), ArchiveCommands.cs (wrong line in the prompt), ArchivePasswordVerification.cs (VerifyArchivePassword182 in the existing scenario), Help, What's new, release notes, spec 1.171 | existing scenario: ARCHIVE-15 wrong then right, cancel then Enter password, wrong extraction forgotten; debug build, release publish, packaged checks. |
| S183 - Fork build tags | RELEASED as 1.1.212 (v1.1.212 = fbab323; docs/verification/2026-12-13-s183-release.md; MAINT-105) | PackageForkDetector.cs (rule C, ForkTag), MaintenancePackagesVerification.cs (tagged and untagged versions, My forks, gate), Help, What's new, release notes, spec 1.172 | maintenance-packages scenario: MAINT-105 tags flagged, pre-release/build/hash/kept tags not, held and refused; debug build, release publish, packaged checks. |
| S184 - Terminal as administrator from the Start menu; Protect pill menu | RELEASED 1.1.213 (SAB-32, NET-74) | ShellMenu.cs (HasVerb), StartMenu/StartMenuWindow.cs (Run as administrator for packaged apps with the runas verb, looked up when the menu opens), StartMenuPinsVerification.cs and SpecialistVerification.cs (VerifyStartRunAsAdmin184 in light-update); NetworkProtect.cs (PillMenu, SetProtect, Firewall Mode list removed), NetworkVerification.cs (NET-74 checks in network); Help, What's new, release notes, spec 1.173 | light-update scenario: SAB-32 verb found for Terminal, not Calculator or a Shell folder; network scenario: NET-74 menu checks; debug build, release publish, packaged checks. |
| S193 - One set of time windows, 3 hours by default | RELEASED 1.1.222 (v1.1.222 = 63f3a6a; docs/verification/2026-12-14-s193-release.md; issue 59; MONITOR-46, CTRLD-11, CTRLD-08) | TimeWindows.cs (the shared windows, Fill keeps a still-offered window, else 3 hours or the longest); PerformanceNetwork.cs (Traffic Monitor: every window, 15 minutes on 5-second buckets); NetworkControlD.cs and ControlD.cs (windows up to the kept days; Buckets: the capped graph from the store); PerformanceAnalysis.cs (windows up to the retention, refilled when it changes); Help, What's new, release notes; tests NetworkVerification, ControlDVerification, PerformanceRedesign/MarkerVerification, Drive137 | Scenarios network, performance-adoption, performance-timeline, sizes, browse, existing; package checks |
| S194 - Thermals: hardware service and taskbar-thermals replacement (issue 60, TH1) | RELEASED 1.1.223 (v1.1.223 = 52ff480; docs/verification/2026-12-14-s194-release.md; THERM-01..13, CTRLD-06 revised) | native/pathweft-hardware (service: LibreHardwareMonitor reader, four-tier history, spikes, v1 pipe, console and fixture modes, service commands); installer and build.ps1 (services\hardware, stop before replace, install after); Thermals/ (HardwareClient, ThermalsHost readout/menu/alerts, ThermalsFlyout, ThermalsView, StabilityWatcher, CoolerTelemetry/ThrmObserver, ThermalsSettings); Agent.cs (helper hosts the readout); PerformanceThermals.cs (widget, page, CPU/GPU subtitles); SettingsThermals.cs, SettingsServices.cs; McpThermals.cs (get_thermals); ControlD*.cs (profile picker); Help, What's new, release notes; test ThermalsVerification, ControlDVerification | Scenario thermals (console service on a test pipe with a fixture, fake THRM pipe, fixture stability events), network, performance-adoption, performance-timeline, sizes, browse, existing; package checks; Sandbox guest installer/service check |
| S195 - Directory junction sizes | RELEASED 1.1.224 (v1.1.224 = 3cdb5b7; docs/verification/2026-12-14-s195-release.md; CORE-47) | PaneView.xaml.cs (Entry.IsLinkFolder, SourcePath, CountedSize, LinkNote; SizeRows sizes the target; FolderTotal and the footer skip link rows), Columns/ContentColumn.cs (counts of the target, tooltip line), MainWindow.xaml.cs (kinds bar and selection card), FolderSizeVerification.cs (VerifyLinkFolderSizes in the sizes scenario), Help Folder sizes, What's new, docs/releases/1.1.224.md |
| S196 - Taskbar readout beside other taskbar strips | RELEASED 1.1.225 (v1.1.225 = b2e62b9; docs/verification/2026-12-15-s196-release.md; THERM-05 revised) | Thermals/ThermalsHost.cs (ReadoutNative.TaskbarStrips; Place steps left of them unless dragged), ThermalsVerification.cs (placement beside strips), Help Thermals, What's new, docs/releases/1.1.225.md, docs/THERMALS.md THERM-05 |
| S197 - THRM cooler control and the Components heat map (TH2a) | RELEASED 1.1.226 (v1.1.226 = 93d585a; docs/verification/2026-12-15-s197-release.md; THERM-14..23) | native/pathweft-hardware/Cooler/ (protocol, link with the fake cooler, device, lights, config, control loop, import), Program.cs, Sampler.cs, SensorReader.cs (parts); Thermals/CoolerClient.cs, CoolingView.cs, ComponentsView.cs, ThermalsView.cs (tabs), HardwareClient.cs, ThermalsWatchers.cs, ThermalsHost.cs, ThermalsMetrics.cs, PerformanceThermals.cs, SettingsThermals.cs (Cooler); McpCooler.cs, McpTools.cs, McpReview.cs; ThermalsVerification.cs (THERM-14..23 with the fake cooler); Help, What's new, docs/releases/1.1.226.md, docs/THERMALS.md |
| S198 - Cooler behind THRM's Flydigi setting, Thermals header and Import placement | RELEASED 1.1.227 (v1.1.227 = d702a39; THERM-14, THERM-19 revised; thermals 63/63, network 343/343, packaged 2,472/2,472; record docs/verification/2026-12-15-s198-release.md) | native/pathweft-hardware/Cooler/CoolerLink.cs, ConsoleUser.cs (open as the console user when refused); PerformanceNetwork.cs, PerformanceThermals.cs (caption inset for the Thermals header); Thermals/CoolingView.cs (Import at the right); ThermalsVerification.cs; build.ps1, scripts/New-LightUpdate.ps1 (light update bases); Help, What's new, docs/releases/1.1.227.md, docs/THERMALS.md |
| S199 - Thermals header as the CPU page, curve chart RPM labels, brightness percent | RELEASED 1.1.228 (v1.1.228 = 3e82fce; thermals 63/63, network 343/343, packaged 2,472/2,472; record docs/verification/2026-12-15-s199-release.md; THERM-19 revised; build ticket 0813358e was closed before any attempt because its reconciliation text was carried over from S198 by a template error; renewed with the same plan, which publishes the unchanged hardware service again) | PerformancePanel.cs (Thermals top padding as the CPU page), PerformanceThermals.cs (System analysis heading, tabs row), PerformanceNetwork.cs (caption inset back to Network only), Thermals/CoolingView.cs (RPM labels, brightness percent), ThermalsVerification.cs; Help, What's new, docs/releases/1.1.228.md, docs/THERMALS.md. The hardware service is unchanged (retained 1.1.227 build packaged). |
| S200 - Components drive rows: internal-sensor note, USB mark, Windows name for unnamed drives | RELEASED 1.1.229 (v1.1.229 = 86e7beb; thermals 64/64, network 343/343, packaged 2,472/2,472; record docs/verification/2026-12-15-s200-release.md; build ticket ef0fe300; THERM-23 revised, spec 1.189: the service reads each drive's bus and Windows name with a read-only storage query (native/pathweft-hardware/DiskIdentity.cs, SensorReader.cs Parts); parts carry `bus`; ComponentsView shows "Drive's internal sensor" and USB on hover and a muted USB tag; fixture adds a USB drive and an unnamed drive with a THERM-23 check). Owner question 2026-12-15 about an external SSD at 90 °C. Verification: hardware publish, debug, release publish, packaged checks, thermals and network scenarios. |
| S201 - Components fans: Lenovo laptop fans, speed percent, centred fans, legend inside the board | RELEASED 1.1.230 (v1.1.230 = 325a70b; thermals 66/66, network 343/343, packaged 2472/2472; record docs/verification/2026-12-15-s201-release.md; build ticket f0837ee14e83b26a00e1a805bf02b558; THERM-23 revised, spec 1.190: native/pathweft-hardware/LenovoFans.cs reads the CPU and GPU fan speeds (GetFeatureValue) and maxima (fan table) through Lenovo's WMI as LocalSystem, read only, every 2 s; fans carry `max`; ComponentsView centres the fans in the Fans section and shows RPM with the percent of the top speed (cooler 4,000 RPM top gear), the legend ends inside the board; THERMALS.md records THRM upstream reviewed through 655646ee7 for the daily THRM watch). Owner 2026-12-15. Verification: hardware publish, debug, release publish, packaged checks, thermals and network scenarios. |
| S202 - DNS lookups per app, Control D decision details and applies-to, laptop fans on their parts | RELEASED 1.1.231 (v1.1.231 = b6f3a65; spec 1.191: NET-77 network service records DNS-Client 3008 lookups per minute/app/name/type/outcome into table lookups, `lookups` pipe op, Traffic Monitor Lookups view (NetworkLookups.cs); CTRLD-12 lookup correlation, CTRLD-13 reason details, CTRLD-14 applies-to menu line, CTRLD-05 revised; THERM-23 revised: CPU/GPU fans on their blocks). Owner 2026-12-15. Verified: network service tests 70/70, network 348/348, thermals 67/67, packaged checks 2,472/2,472, 84 light-update bases; also fixed the MCP review App running the main start-up in the MCP server. Record: docs/verification/2026-12-15-s202-release.md. |
| S203 - Laptop fans follow the cooler; Lenovo laptop controls plan | RELEASED 1.1.232 (v1.1.232 = 561cfdf, docs/verification/2026-12-15-s203-release.md; spec 1.192: THERM-24; docs/LENOVO.md LN1..LN5, issue 62) | native/pathweft-hardware/Cooler/LaptopFans.cs (ILaptopFirmware, WmiLaptopFirmware, FakeLaptopFirmware, LaptopFollow: proportional level, minimum table, 64-byte Fan_Set_Table buffer, re-assert, restore), CoolerControl.cs (follow after each control step, restore when off, released, THRM, safe fallback, sleep, stop; `laptop` in cooler_status; `laptop_follow` in cooler_set), CoolerConfig.cs (LaptopFollow, kept on THRM import), Program.cs (`--laptop-fake`); Thermals/CoolerClient.cs (CoolerLaptopInfo), Thermals/CoolingView.cs (Laptop fans follow the cooler, chips), SettingsThermals.cs (the switch), McpCooler.cs and McpTools.cs (set_cooler laptop_follow), ThermalsVerification.cs (THERM-24 with the fake firmware), Help, What's new, docs/releases/1.1.232.md | thermals scenario with the THERM-24 checks; network scenario; packaged checks |
| S204 - Laptop fans safe on cooler loss; learning; widget CPU and GPU; map fixes | RELEASED 1.1.233 (v1.1.233 = 09b158d, docs/verification/2026-12-15-s204-release.md; spec 1.193: THERM-25, THERM-26, THERM-27, THERM-23 notes) | native/pathweft-hardware/Cooler/CoolerLearning.cs (THRM learning port), CoolerControl.cs (immediate restore on cooler loss, waiting until the speed is known, learning and its saving, set_cooler learning fields), LaptopFans.cs (earlier table persisted, flat-table detection), CoolerLink.cs (fake unplug), SensorReader.cs (clean drive names); Thermals/CoolingView.cs (Learn from the temperatures, bias pill, Forget learned, chips), CoolerClient.cs, ComponentsView.cs (fan placement, DriveName); PerformanceThermals.cs (both temperatures) | thermals scenario: THERM-25 unplug and replug, THERM-26 learn and forget, THERM-27 widget, THERM-23 placement and drive names; network scenario; packaged checks |
| S205 - Laptop fans: nearest level | RELEASED 1.1.234 (v1.1.234 = 4fa47b8, docs/verification/2026-12-15-s205-release.md; spec 1.194: THERM-24 revised) | native/pathweft-hardware/Cooler/LaptopFans.cs (LevelFor nearest level), PathweftHardware.csproj (version 1.1.234; it still said 1.1.230); ThermalsVerification.cs (Lenovo-shaped fake levels, 90% and 97% cases) | thermals scenario THERM-24 65%, 80%, 90%, 97%, 800 RPM; network scenario; packaged checks |
| S206 - Marker and pin cards stay open after a click | RELEASED 1.1.235 (v1.1.235 = 9c8aac8; spec 1.195: MONITOR-34, NET-53 notes) | PerformanceTimeline.cs and PerformanceNetwork.cs (NetworkChart): the card opens when the button is released over the marker or pin, not on the press; PerformanceMarkerVerification.cs, NetworkVerification.cs (pressing alone opens nothing) | performance-timeline and network scenarios; packaged checks |
| S207 - Cooler ceiling, laptop fans by chip, Control D rows after a change | RELEASED 1.1.236 (v1.1.236 = 7ca670e; spec 1.196: THERM-24, CTRLD-09 notes) | CoolerProtocol.TopRpm (THRM getReportedMaxRpm), CoolerDevice status code and TopRpm, CoolerControl top_rpm and LaptopCurve, LaptopFans SensorTable_Data points and ChipTable, fake cooler ceiling file; app CoolerSnapshot/CoolerInfo TopRpm, Components percent, Cooling Top and by-chip chips; NetworkControlD rule-now rows; ThermalsVerification, ControlDVerification | thermals and network scenarios; hardware publish; packaged checks |
| S208 - Cooler safety as THRM does it | RELEASED 1.1.237 (v1.1.237 = 24aa71d; spec 1.197: THERM-28; issue 64; docs/verification/2026-12-16-s208-release.md) | CoolerDevice link health, silence, readiness, write probe, verified gear, HasLightStrip; CoolerControl independent replay, lights notice, fresh readings and fallback notice, gap recovery, per-output sleep, unattended-wake hold, shutdown, dropped stale requests, cooler_power test op; Sampler reader restart and fixture stall; Program power events and OnShutdown; fake cooler periodic status, silent, stuckgear and lightfail; app state names; ThermalsVerification | thermals and network scenarios; hardware publish; packaged checks |
| S211 - Cooler profiles, learning inputs and sensors as THRM has them | RELEASED 1.1.240 (v1.1.240 = adf9dfb; audited by gpt-6.3-astra, AUTHORIZE after 3 rounds, 5 findings fixed; spec 1.200: THERM-31; issues 65, 82) | CoolerConfig per-curve TargetTemp and Bias, NoiseProfile and NoiseWeight, CpuSensors, GpuDevice, GpuSensor, ReadGpu, their THRM import; CoolerLearning noise gain; GpuPowerGate (THRM GpuPowerStateGate); SensorReader sensor lists, card keys, Choose, the sleeping-card skip, the laptop power cap; Sampler GPU choice and fixture sensors; CoolerControl ControlTemps, observed speed for learning, control_source, sensor_error, sensors, target_temp and the sensor and sampling keys in cooler_set; CoolerDevice.SetPreset strip on first (issue 82); fake cooler .offloss; CoolerClient sensors and settings; Cooling tab target choice and Sensors panel; ThermalsVerification; Help, What's new, release notes, spec 1.200, version 1.1.240. Review Focus: a chosen CPU sensor that disappears (the curve falls back to the package); a graphics card key that no longer matches (automatic card); Read the graphics card off while the curve uses the GPU (it follows the CPU); switching curves keeps each one's target; a noise profile with fewer than 3 points (gain 1). Ruling: the CPU and GPU sensor choices apply only to the cooler's control temperature, while the card choice and Read the graphics card off apply to the whole service - the point of Read the graphics card off is not waking the card - the readout can differ from the curve's CPU temperature. Ruling: THRM's GpuPowerStateGate is ported and captured on every read - THRM does the same - the GPU readout is empty while the card sleeps. Ruling: THRM's laptop GPU power cap (250 W for names with Laptop) is ported - THRM issue 41 - a real reading above it is dropped. Ruling: THRM's idle cadence and transaction wake are not ported - the sampler serves the 1 s history and the cooler reader is event-driven - none. Ruling: no separate extended-sensor switch - memory, drives and board feed the Components map - none. Ruling: the noise profile is import-only - measuring it is issue 66 - a profile cannot be made in Pathweft yet. Ruling: set_cooler's MCP parameters are unchanged - issue 67 covers them - agents cannot change sensors yet. Ruling: the learning's observed speed is the cooler's reported speed before the send, else the new target (THRM monitoring_tick.go) - none. Ruling: SetPreset switches the strip on unless it is known on (issue 82) - one 46 01 per preset after the cooler turned it off - none. | thermals scenario; hardware publish; packaged checks |
| S214 - The Cooling tab without the clutter | RELEASED 1.1.243 (v1.1.243 = 3089107; docs/verification/2026-12-17-s214-release.md; spec 1.203: THERM-34; GitHub issue 112 with MONITOR-09, NET-27, NET-35 and THERM-19 revised) | CoolingView(settingsPage): the tab adds the switch bar with Cooler settings (MainWindow.OpenCoolerSettings, SettingsWindow.SelectCooler) and the curve, gear or speed body; the settings layout adds Import THRM settings and the lights, options and panels; ShowChips places each chip in the tab, the settings or both; SettingsThermals hosts the settings layout, whose switch and state chip are the view's own (audit issue 113), and drops its own laptop switch and import button; ThermalsVerification drives the moved controls on a settings-layout instance and checks both layouts; Help, What's new, release notes, version 1.1.243 (the hardware service is unchanged and stays 1.1.242). Review Focus: Settings open while the Cooling tab is shown (two views polling once a second, both following each other's changes); Cooler settings pressed with Settings already open on another page (brought forward on Thermals at Cooler); the hardware service not running (the settings layout disabled with its chip, as the tab); a curve edit unsaved on the tab while a setting changes in Settings (the edit kept). Ruling: one view class with two layouts rather than two classes - every control and its service call stay one code path, so nothing behaves differently in its new place; both layouts build every control and attach only their own - cost if wrong: a few unused controls per instance. Ruling: the tab's former Import THRM settings place takes Cooler settings, the owner's 2026-12-15 placement of Import at the right moves with Import to the settings - cost if wrong: one button move back. Ruling: the Space Station running warning shows on both, since it explains a fight for the cooler the tab shows - cost if wrong: one chip. Issue 112 (owner's request relayed by the auditor) ships here: the caption History button is Back to files (E72B, tooltip and name) while AnalysisVisible (PerformanceWindow.UpdateHistoryButton from ShowAnalysis), History_Click goes back instead of opening the menu (BackToFiles: MaintenancePanel.GoBack or PerformancePanel.Select(-1)), and the Back buttons of the analysis, Network, Thermals and Maintenance headings are removed; the network, thermals and maintenance checks click the caption button. Ruling: issue 112 is added to S214 without a new requirement ID (the build ticket's plan is fixed); it revises MONITOR-09, NET-27, NET-35 and THERM-19 text - cost if wrong: one ledger line. Ruling: the panels keep their top padding below the caption buttons - cost if wrong: a little height. Coverage limit: the maintenance scenario is not run on the host, so its caption-button check is read, not run. Audit S214-round1 (BLOCK at 3ccdc7c) fixes: issue 113, Settings, Thermals, Cooler uses the view's own switch and state chip (the separate switch and its one-time LoadCooler are gone), and a poll during a pending change leaves the switch as clicked; issue 114, SelectCooler waits until the Cooler heading is shown and laid out, then scrolls it to the top (cold and reused windows checked); issue 115, the settings layout's switch, Import and options are off until the service answers; issue 116, Back to files focuses the file list after Select(-1); issue 117, the caption button is focusable while it is Back to files, and Escape goes back from Maintenance after its details had their turn (OnKeyDown). Ruling: Escape in the other views keeps its window-level PreviewKeyDown - cost if wrong: a nested Escape there still leaves the view. Coverage limit: the hidden scenarios have no keyboard focus, so issue 116 is checked through logical focus; issue 118 (packaged checks clicking the caption) is maintenance, batched into a later refactor. |
| S213 - Fan speed history and the cooler event timeline as THRM has them | RELEASED 1.1.242 (v1.1.242 = 1511f63; docs/verification/2026-12-16-s213-release.md; spec 1.202: THERM-33; issue 66, second part) | History (per-instance metric list, prefix) with the fan tiers fans-<step>s.bin; Sampler cooler_rpm, cpu_fan_rpm, gpu_fan_rpm; CoolerTimeline (THRM timeline: kinds, 3 s dedupe against the last event, timeline.jsonl, 400-day age prune, compaction) owned by CoolerControl with cooler_timeline; events from Connect, Release, Save (curve switched, automatic control on/off), Suspend, ResumeAutomatic/Resume and the start; Program ACL list; HardwareClient TimelineAsync and HardwareEvent; ThermalsChart (series list, event markers by THRM priority capped at 12, gap shading, drag zoom, peak and average); ThermalsView Fans measure, summary chips, Reset zoom; MCP get_thermals events and fan metrics; ThermalsVerification; Help, What's new, release notes, version 1.1.242. Review Focus: a timeline.jsonl damaged or holding lines from the future (skipped and dropped, the file rewritten); a PC that wakes only automatically and goes back to sleep (one resume per wake); the cooler unplugged while the PC sleeps (one disconnect, no reconnect event until the wake); a Fans measure on a desktop without laptop fans (CPU fan and GPU fan: no data yet); zooming into a span with no readings (empty graph, the markers of the span). Ruling: fan history is always recorded in the existing tiers up to 400 days, with no switch or retention setting - THRM keeps 1 to 24 h, Pathweft's history is longer for every metric - all four fan tiers together take about 2.3 MB on disk. Ruling: events are kept by age (400 days), not THRM's 240-event cap - a cap would drop events within days next to a 400-day graph - a very busy timeline grows the file, which compaction bounds to twice the kept events. Ruling: automatic control is Pathweft's control on in curve mode - THRM's AutoControl is the curve driving the fan - a fixed speed or gear shows as automatic control off. Ruling: fan history lives in its own files - the temperature history files keep their 64-byte rows - none. Ruling: one resume event per wake, whichever of Windows' two resume notices comes first - THRM records it in handleResume for any source - none. Ruling: a disconnect is recorded on every release of an open cooler, also at sleep, turning control off and the hand-off to THRM - it is what THRM records at its own release points - the sleep marker sits next to a disconnect marker, and THRM's priority shows the disconnect first. Audit round 1 (BLOCK at 28f42ad, issues 101-109) fixed: history writes never stop the sample (kept in memory, health history_error); a range picks the finest tier that covers it; the event file is repaired whole at start after a rejected or torn line, and before the next event after a failed write; hover names every marker within 4 px, also on an empty span; a zoom pins its range until reset; laptop fan speeds come only from the laptop fan reader's fresh sample; the cooler's speed only while its status frames are fresh; get_thermals events null with events_error on failure. Audit round 2 (BLOCK at c5f2cc8, issues 102, 106, 110) fixed: the in-memory rows answer only a range whose start they hold (within 5 s); a refresh overtaken by a zoom or its reset is dropped and read again; an event file that cannot be read at the start is never written until it reads whole, and is then merged with the events recorded meanwhile. Audit round 3 (BLOCK at 1a239f3, issues 102, 110, 111) fixed: a range of 20 minutes or less reads the 10 s rows for any part before the oldest in-memory row, and a range wholly before it is the 10 s tier; the event file is opened directly and only a missing file counts as empty; the timeline answers an error while the file cannot be read. Ruling: a resume within a minute of the last recorded resume is the same wake - Windows sends both notices of one wake within seconds - a second wake within a minute without a sleep notice is not recorded. Ruling: while zoomed the periodic refresh is skipped - the zoom is a fixed span - new readings show after Reset zoom. Review Focus: a full or read-only history folder; a torn last event line; two coincident events; a zoom held over a refresh. | thermals scenario; hardware publish; packaged checks |
| S212 - Cooler schedules, share codes, Flydigi Space Station and laptop fan readers as THRM has them | RELEASED 1.1.241 (v1.1.241 = 6635dfe; audited by gpt-6.3-astra, AUTHORIZE after 4 rounds, 11 findings fixed, 1 declined (98); spec 1.201: THERM-32; issue 66, first part; docs/verification/2026-12-16-s212-release.md) | CoolerConfig Schedule and its THRM import, CoolerSchedule (THRM matching and normalization), CoolerControl schedule tick and cooler_set schedule, cooler_curve export and import_code (CurveShare, THRM B2C1); FlydigiCompat (detect, apply with backup, revert, 30 s ensure; IFlydigiHost over the registry, the service and the device, a fixture for verification), cooler_status flydigi, cooler_set flydigi_compat; LaptopFanReader (THRM backends Uniwill, ASUS, older and current Lenovo, lock, probe limit, backoff, 5 s call limit; IWmiCall with a fake table) replacing LenovoFans, owned by the Sampler so a sensor-reader restart keeps its state, merged into real readings and, with the fake, fixture readings; console options --flydigi-fake and --fan-wmi-fake; CoolerClient schedule, share and Flydigi; Cooling tab Schedules panel, Share panel, Space Station chip and setting; MCP set_cooler schedule and flydigi_compat, cooler curve export and import; ThermalsVerification; Help, What's new, release notes, version 1.1.241. Review Focus: a schedule rule running past midnight into a day not listed; a rule switching the curve while you edit it on the Cooling tab (the unsaved edit stays in the editor); a share code pasted with spaces or line breaks; the Flydigi setting turned off after THRM had turned it on; a laptop whose fan reader fails after sleep (the backoff, not a permanent loss). Ruling: an unsaved curve edit stays tied to the curve it was made on (editedProfile) when a schedule makes another curve active, and Save curve saves it there - THRM has no editor to follow and saving to the newly active curve would overwrite the wrong one - if wrong, the edit is saved to a curve that is no longer shown, which the chip names. Ruling: MCP set_cooler confirms a schedule by its switch and its number of periods, not their text - the service normalizes names, times and days as THRM does - if wrong, a normalized period that differs from the request still counts as applied (the answer shows the saved schedule). Ruling: MCP set_cooler_curve export needs no review window - it changes nothing - none. Ruling: the Flydigi setting turned off always runs THRM's revert, also when Pathweft's backup is missing (a value equal to the descriptor is removed) - THRM's own backup file is not read, so a setting THRM made is undone the same way - if wrong, a node THRM had given a different earlier value loses that value. Ruling: import is not capped in curve count, as THRM - the UI's New curve cap of 16 is only for curves made by hand - if wrong, a long code adds many curves, which can be deleted. Audit round 1 (BLOCK at 967242d, issues 89-100, all fixed in source with checks): laptop fans read on their own thread with 12 s freshness, bounded WMI lookups, range-checked speeds and the retry wait from the failure (89, 97); Flydigi backup saved before writes, unreadable backup refused, partial results saved and reported (90, 91); MCP Flydigi before/after from the device entries (92); unique schedule ids (93); periods unlimited as THRM (94); multiline paste and Enter (95); 200,000-character codes over 512 KiB lines (96); base64url and Adler-32 (98); import review from a service preview (99); Flydigi checked before cooler changes (100). Ruling: schedule ids are unique instead of THRM's index ids - Remove must take out only the clicked period - if wrong, an imported THRM schedule's ids change to schedule-<n>, which nothing reads. Ruling: a schedule keeps any number of periods, as THRM (no cap in NormalizeTimeCurveScheduleConfig) - the 64 cap of round 1 was Pathweft's invention - if wrong, a huge schedule is bounded only by the 512 KiB protocol line. Ruling: Space Station compatibility off also needs a console user - Revert compares against the descriptor built from that user - if wrong, turning it off with nobody signed in waits for a sign-in. Ruling: partial Space Station results are saved and then reported as an error - the entries that did change must match the setting - if wrong, the setting reads on while one entry lacks the rule, which the 30 s retry and the text below the setting show. Ruling: the import review uses a service preview on a copy of the settings - the names and the active curve are the service's - if wrong, a second import between preview and Apply changes the names, which the after-check catches. Ruling: Enter in the paste box imports and pasted line breaks are kept - the service strips whitespace - none. Audit round 2 (BLOCK at 9899f8b): at most one outstanding WMI call per reader (BoundedWmiCall), Reset only after a hung call returns, a GPU timeout counts as a failure, the fan thread joined on stop (89); a backup entry with hadValue but no valid descriptor, or a repeated entry, refuses the change (90); a saved partial Space Station change is Partly applied in MCP after the read-back (91); the period cap removed (94); the MCP review scrolls and wraps (99); Space Station compatibility only on its own (100). Ruling: Space Station compatibility is changed on its own - it writes device entries outside the cooler, so a mixed request could leave other settings half saved - if wrong, an agent sends two requests. Ruling: a saved Space Station change that left an entry unchanged is Partly applied in the MCP review - the settings were saved and are read back - none. Ruling: issue 98 declined - the Adler-32 over the whole payload and a complete JSON parse already prove the code is whole; .NET DeflateStream does not expose the final-block flag - if wrong, an encoder-nonconformant but complete code is accepted. Audit round 3 (BLOCK at 47b198d): a Reset during a hung WMI call is only recorded and runs under the admission lock before the next call (89); an earlier rule that is empty or not a security descriptor refuses Space Station compatibility before any backup or write (90); the MCP schedule schema lost its 64 cap and set_cooler names standalone compatibility and Partly applied (94); the on-its-own check runs first in cooler_set, before connection or enabled (100). | thermals scenario; hardware publish; packaged checks |
| S210 - Cooler lights and device information as THRM has them | RELEASED 1.1.239 (v1.1.239 = eb122ac; audited AUTHORIZE, issues 77, 79-81 fixed, 78 declined, 82 next) (spec 1.199: THERM-30; issues 65, 69) | CoolerDevice program cache, rgb state from 0x45, Query into CoolerDeviceInfo (THRM firmware format, setup state, device ID, identity, runtime profile, speeds, work state, read errors), status mode byte; ICoolerLink.Describe (HID strings); CoolerControl smart-temperature port (confirm 3 s, spacing 5 s, no restart for the same bands), cooler_device op; LaptopFollow.Encode FSTL 10; fake cooler answers 02/04/09/0B, work state 5/gear, Describe; Sampler <fixture>.temp; CoolerClient.DeviceAsync and CoolerDeviceDetails; Cooling tab Device information with Refresh; ThermalsVerification; Help, What's new, release notes, spec 1.199, version 1.1.239. Review Focus: a cooler that answers only some of the read (rows missing, Not answered listed); Refresh while the curve runs (the fan keeps its speed); the bands changed while the lights by temperature run (no restart flash); the cooler reconnecting while by temperature (started again once); Device information opened with the cooler disconnected (hidden). Ruling: the by-temperature light's first change after starting goes at once, as THRM (lastLightTry 0) - the 3 s confirmation starts from the first unchanged step - a hot start changes colour one reading after starting. Ruling: the serial number and device ID are shown in the local panel only, never in the log, status or MCP output - they identify the owner's device - an agent cannot read them. Ruling: Refresh re-runs the whole connect read on the control thread, as THRM RefreshDeviceSettings - about a second of commands - a fan step waits that long. | thermals scenario; hardware publish; packaged checks |
| S209 - Cooler control logic as THRM does it, first part | RELEASED 1.1.238 (v1.1.238 = ea9e2e4; spec 1.198: THERM-29; issue 65; docs/verification/2026-12-16-s209-release.md) | CoolerDevice GearLimit, own-manual marks and button detection; CoolerControl gear clamp and refusal, button handling, start-up wait and replay target, Connection (connect, disconnect), DeviceArrived and the arrival test event; CoolerArrival (CM_Register_Notification) in Program; CoolerConfig FollowCoolerButton and its import; fake product and button; Cooling tab Connect/Disconnect, Follow the cooler's button, gear limit; set_cooler follow_cooler_button; ThermalsVerification. Review Focus: the cooler plugged in while the PC sleeps (no reconnect until the wake); Disconnect, then the control turned off and on (connects again); the button pressed during Pathweft's own gear change (not taken as the button); a saved Extreme gear on a BS3 (sent as gear 3, the setting kept); no temperature at all after connecting (the curve's first point after 25 s). Ruling: the button is handled on the curve only, as THRM's AutoControl - a fixed speed or gear is what you set - on a fixed speed the button's gear stays until the next speed request or reconnect. Ruling: Pathweft's own manual statuses are told apart by a 2.5 s window after its soft wake or gear command - THRM's own flag covers only turning auto control on, and Pathweft also leaves realtime itself - a button press inside that window is missed once. Ruling: THRM's 200 ms status refresh after a reconnect's first write is not ported - the cooler sends its status every second - the first status can come up to a second later. Ruling: turning the control on clears a Disconnect - THRM has no on/off switch for the control - none. Ruling: the realtime branch of the start-up replay (keep the cooler's own speed) is checked with the fake started under realtime control at 0 RPM (<log>.realtime, added for the audit) - none. Ruling: THRM's slower health-check polling while arrival notices work is not ported - Pathweft's backoff is unchanged and costs one open attempt per delay - none. Ruling: issue 65's light programs and device information move to S210 - this part already changes the connection handling and is released on its own - they ship one release later. Ruling: the console instance registers the arrival notices too (audit, issue 71) - the verification has to see the native registration and removal succeed, and registering opens nothing - a real cooler plugged in during a verification run only reconnects the fake early. Audit fixes (issues 71 to 76): arrival filter 0, Disconnect guards the wake's quiet hold, the clamped gear's own level, the replay's reading consumed, a gear (from the Cooling tab or a THRM import) confirmed while the curve waits, a plug-in renews the quiet hold. | thermals and network scenarios; hardware publish; packaged checks |
| S191 - Control D All devices view | RELEASED 1.1.219 (v1.1.219 = 7a340cb; docs/verification/2026-12-14-s191-release.md) | ControlD.cs (every endpoint over the kept days); NetworkControlD.cs (All devices picker entry first and default, Device column only for All devices, search by device, "Another device" app); ControlDVerification.cs, NetworkVerification.cs; Help, What's new, release notes, spec 1.179, version 1.1.219 | CTRLD-10, CTRLD-02..05 (revised), CTRLD-08 | network, sizes, browse, existing scenarios; package checks; capture of the All devices view |
| S192 - Control D graph like the Traffic Monitor's | RELEASED 1.1.220 (v1.1.220 = f2d7049; docs/verification/2026-12-14-s192-release.md) | NetworkControlD.cs (ControlDChart: overlaid soft areas per decision through NetworkChart.Curve, grid lines and time axis, hover readout and busiest-domains card, drag to a window with a Window chip, double-click/right-click/Escape back; the shorter search hint); PerformanceNetwork.cs (NetworkChart's text, tint and time-axis helpers shared); ControlDVerification.cs, NetworkVerification.cs; Help, What's new, release notes, spec 1.180, version 1.1.220 | CTRLD-04 (revised), CTRLD-08 | network, sizes, browse, existing scenarios; package checks; capture of the hovered graph |
| S190 - Protect's allow rule, Control D pills, widget order | RELEASED 1.1.218 (v1.1.218 = 79db37e; docs/verification/2026-12-14-s190-release.md) | native/pathweft-network protect.rs (allow rule add/remove/readback, origin allow:<app>, block replaces it) and api.rs (protect_set allow); NetworkProtect.cs (Allow on a default block, Open Windows Defender Firewall, tooltips), NetworkMigration.cs (ProtectExtra.Allowed), McpControlD.cs and McpReview.cs (set_firewall_block allow); NetworkControlD.cs (decision pill from Protect's PillStyle, menu Allow/Block checked, direct apply), ControlDChanges.cs (shared Wanted); PerformanceNetwork.cs (widget order); NetworkVerification.cs, McpReviewVerification.cs, ControlDVerification.cs; Help, What's new, release notes, spec 1.178, version 1.1.218 | NET-76, CTRLD-09, CTRLD-02 (revised), MCP-11 (revised) | network service unit tests; network, sizes, browse, existing scenarios; package checks; captures of Protect after Allow, the Control D pills and the widget order |
| S189 - Control D and firewall tools on the MCP, network service memory | RELEASED 1.1.217 (v1.1.217 = 3fb7323; docs/verification/2026-12-14-s189-release.md) | McpControlD.cs (Control D read tools, set_controld_rule, get_firewall_blocks, set_firewall_block), McpReview.cs (review UI thread, FirewallChangeWindow, debug-only answer hook), ControlDChanges.cs (Ask with proposed rule, origin chip, cancellation), ControlD.cs (Page, TopDomains, Span), McpTools.cs and PerformanceMcp.cs (registration, per-tool annotations, instructions), NetworkProtect.cs; native/pathweft-network (store, identity, procs, collector, etw, service: NET-75 caps, trims, ahead-of-clock restamp, map sizes and hourly lag in health); McpReviewVerification.cs; Help, What's new, release notes, docs/PERFORMANCE-MCP.md | network scenario: MCP-10/MCP-11 child-process checks against the fake Control D and the fake network service; network service release build with cargo test; sizes, browse, existing. |
| S185 - Control D: settings, widget, collection, tab | RELEASED 1.1.214 (CTRLD-01..05, CTRLD-08; docs/verification/2026-12-13-s185-release.md) | ControlD.cs (ControlDApi, ControlDStore, ControlDCollector), SettingsControlD.cs and SettingsWindow.xaml (Services → Control D), Settings.cs (controld, controld.endpoint, controld.days), NetworkControlD.cs (widget, tab, chart, list, app names from the network monitor's hosts), PerformanceNetwork.cs (fourth widget and tab), App.xaml.cs (collector start), ControlDVerification.cs (fake Control D on loopback, test-only Credential Manager target); Help, What's new, release notes, spec 1.174 | network scenario: CTRLD-01..05 checks against the fake Control D and the fake network service; debug build, release publish, packaged checks. |
| S188 - Control D polish and index service memory | RELEASED 1.1.215 (docs/verification/2026-12-13-s188-release.md; CTRLD-01, CTRLD-02, CTRLD-04, CTRLD-08; IDX-10, IDX-11 via IS11 c9fe323) | ControlD.cs (Once, PendingSince, token wording), SettingsWindow.xaml and SettingsControlD.cs (API token row), NetworkControlD.cs (toolbar, chart scale and time axis, Pause, grouping, Folder rule, widget line), ControlDVerification.cs; native/pathweft-index (merge 46382ec); Help, What's new, release notes, spec 1.175 | network scenario CTRLD checks; sizes, browse, existing for the index service; index-service release build; debug build, release publish, packaged checks. |
| S186 - Control D: policy, geography, explorer | RELEASED 1.1.221 (v1.1.221 = 6f6790b; docs/verification/2026-12-14-s186-release.md; CTRLD-06 revised in spec 1.181, CTRLD-08; ships pathweft-indexd IS13 built from source) | The Log/Explorer/Map/Policy switch; the profile's Filters (levels), Services catalog, Options (values) and Rules (on/off) switched at once with read-back; answer countries on the map with a country list; the explorer grouped by domain, reason, app, country or device with CSV export; Help, What's new, release notes | network scenario against the fake server's profile and log. |
| S187 - Control D: changes from the log | RELEASED 1.1.216 (v1.1.216 = 8145cc0; docs/verification/2026-12-13-s187-release.md), ahead of S186 at the owner's request (CTRLD-07, CTRLD-08; with the index service's IS12, 09c907e, merged c2d5873) | ControlD.cs (Send for POST/PUT/DELETE with 403 as write-denied, ProfileOf, Rules, Folders, WriteRule), ControlDChanges.cs (review, Apply after an unchanged re-read, read-back, Write token needed state; ControlDChangeWindow), NetworkControlD.cs (row menu and trailing button, outcome chip), ControlDVerification.cs (fake profile, folders and rules with POST/PUT/DELETE, read-only 403, failures); Search/IndexServiceSetup.cs (installer wait 330 s for IS12's content migration); Help, What's new, release notes, spec 1.176 (Policy switches moved to CTRLD-06, S186) | network scenario against the fake server, including a read-only token, a rule changed between review and Apply (refused), a failed change sent once, Remove rule and a redirect rule; sizes, browse, existing for IS12; index-service release build. |
| S181 - Graph gaps and the single-adapter picker | RELEASED as 1.1.210 (v1.1.210 = 18a0b2e; docs/verification/2026-12-12-s181-release.md; MONITOR-44, MONITOR-45) | PerformanceHistory.cs (GapSeconds for live and saved samples and live collection-gap events; adapter ID left out of Note), PerformancePanel.cs (picker only with more than one adapter, adapter named in the heading), PerformanceAnalysis.cs (GpuHeaderForVerification), PerformanceRedesignVerification.cs (VerifyRedesign181), Help, What's new, release notes, spec 1.170 | performance-timeline scenario: MONITOR-44 one break and one collection gap for a 7 s and a 40 s live pause over 3 hours, GPU row Details empty; MONITOR-45 picker visibility matches the live adapter count; existing, network, performance-adoption unchanged |
| S180 - Analysis table units and second clutter round | RELEASED as 1.1.209 (v1.1.209 = 8a587d7; docs/verification/2026-12-12-s180-release.md; MONITOR-39, MONITOR-40, MONITOR-41, MONITOR-42, MONITOR-43) | PerformanceDetail.cs (Amount, Kind, HistoryView by rows, info icon), PerformanceAnalysis.cs (table shape, threshold, columns button), PerformanceProcesses.cs (End process once pinned), PerformanceTimeline.cs (tooltip), App.xaml (PerformanceThreshold), PerformanceRedesignVerification.cs (VerifyRedesign180 in performance-timeline), PerformanceDetailVerification.cs, PerformanceHandleVerification.cs, Help, whatsnew, docs/releases/1.1.209.md | performance-timeline scenario S180 checks; network scenario MONITOR-32/40/41 table and bar checks |
| S179 - Analysis pages follow now, network layout, Boot times | RELEASED as 1.1.208 (v1.1.208 = 780242d; MONITOR-36, MONITOR-37, MONITOR-38, MAINT-104; docs/verification/2026-12-12-s179-release.md) | PerformanceAnalysis.cs, PerformancePanel.cs, PerformanceAdoption.cs, PerformanceTimeline.cs, PerformanceDrive.cs, PerformanceProcesses.cs, MaintenancePanel.cs (Boot times), tests in the performance-timeline scenario Source ready for validation 2026-12-12 (unbuilt, untested): all four requirements in source (PerformanceAnalysis.cs bar/views/follow/table, PerformanceHistory.PeakTimes, PerformanceDetail chips, MaintenanceBootTimes.cs + MaintenancePanel Startup); checks in PerformanceRedesignVerification.cs run by performance-timeline; earlier S29/S178 checks and packaged checks Drive137/Performance132 adapted to the removed Rolling hour and Summary. |
| S177 - Folder preview on huge folders | RELEASED 1.1.206, v1.1.206 = c3fcc2c (PREVIEW-58) | Preview/ArchiveTree.cs (row limit and +N more chip), PreviewCorrectionVerification.cs, HelpWindow.xaml.cs, whatsnew.txt, docs/releases/1.1.206.md | Gated debug build; scenarios existing, light-update and appearance-preview pass; packaged checks, package and release 1.1.206 |
| S176 - Chips instead of sentences: queue, Traffic Monitor, Protect, and Startup fixes | RELEASED 1.1.205, v1.1.205 = d82abef (MAINT-100 to MAINT-103, NET-71, NET-72, PREVIEW-57, SERVICES-04) | MaintenanceStartup.cs (desktop.ini, packaged-app shortcut targets), Packages/PackageQueueView.cs and Packages/PackageQueue.cs (count chips, segmented bar, card chips, waiting apps, Close and update), Packages/WindowsAppsController.cs (partial-result chips), PerformanceNetwork.cs (legend row), NetworkProtect.cs and MaintenanceStatus.cs (Protect status bar, blocking chip), Preview/PreviewSession.cs (timer chip), SettingsServices.cs and SettingsWindow.xaml (database tiles), HelpWindow.xaml.cs, whatsnew.txt, docs/releases/1.1.205.md; tests in MaintenancePackagesVerification.cs, NetworkVerification.cs, PreviewTimingVerification.cs | Gated debug build; scenarios existing, light-update, maintenance-packages, appearance-preview and network pass; legend and database tile captures inspected (maintenance-packages writes no captures; its checks cover the queue and Startup); packaged checks, package and release 1.1.205 |
| S175 - Startup clean-up and dead entries, Windows Update modes and update downloads | RELEASED as 1.1.204 (MAINT-96 to MAINT-99, WU-11 to WU-15; v1.1.204 = b37bb65) | MaintenanceStartup.cs (Location per source, Target missing for Run entries, startup files and shortcuts, tasks and services), MaintenancePanel.cs (Location column, Open location, Clean all, Restore cleaned, dead entries), MaintenanceCells.cs, MaintenanceWorker.cs (open-regedit), Maintenance.cs, MaintenanceStatus.cs, PerformanceWindow.cs, CleanupReview.cs and McpTools.cs (update downloads and Delivery Optimization rows), WindowsUpdate/WindowsUpdatePolicies.cs (schedule, facilitators, block), WindowsUpdate/WindowsUpdateView.cs (mode pill, schedule pickers, chips, Free update downloads), WindowsUpdate/WindowsUpdateVerification.cs and MaintenancePackagesVerification.cs (maintenance-packages scenario), Round118Verification.cs (eleven Settings categories); Help, What's new, release notes 1.1.204, spec 1.164, version 1.1.204 | Verification: debug build; maintenance-packages, existing, light-update, appearance-preview and Round118 scenarios; release publish; packaged checks; release 1.1.204 |
| S174 - Preview work off the UI thread | RELEASED as 1.1.203 (v1.1.203 = 846b8e2; PREVIEW-56; docs/verification/2026-12-10-s174-release.md) | Preview/MarkdownContent.cs and BuiltinViewer.cs (Parse on a preview thread, Render on the UI thread), Preview/Ebook/EbookFlow.cs (Prepare: parse and decode pictures off the UI thread; Build lays out) and EbookViewer.cs (parts loaded asynchronously, cover decoded with the book), Archives/Archive.cs and ArchiveContent.cs (extraction takes a cancellation token), Preview/PreviewSession.cs (token passed, copies deleted on a preview thread), Preview/F3dViewer.cs (row copy, no second frame buffer), PreviewThreadsVerification.cs (existing scenario); Help (A preview that takes long), What's new, release notes 1.1.203, spec 1.163, version 1.1.203 | Verification: debug build; existing and light-update scenarios; release publish with the retained native services; packaged checks; release 1.1.203
| S173 - Previews independent of other background work | RELEASED as 1.1.202 (v1.1.202 = 09cf1ae; PREVIEW-55; docs/verification/2026-12-10-s173-release.md) | Preview/PreviewThread.cs and Preview/PreviewSession.cs (each off-UI step on a thread of its own instead of the shared worker pool), the preview viewers under Preview/ (their off-UI reading and decoding through PreviewThread; BuiltinViewer reads files on that thread instead of asynchronous file reads, whose completions also need the pool; correction after attempt 1: the check found the picture still waiting in rendering), PreviewTimingVerification.cs (the pool filled with blocked work, the preview still ready within a second); Help (A preview that takes long), What's new, release notes 1.1.202, spec 1.162, version 1.1.202; debug build, existing and light-update scenarios, release publish, packaged checks, release 1.1.202. |
| S172 - Paste as file checks in a Sandbox guest | COMPLETE (TOOLS-12; test-only, no release; 3c0765c, 1381b25; docs/verification/2026-12-10-s172-check.md) | Tools/PasteNewVerification.cs (Paste as file checks only in the Sandbox trial, otherwise the TOOLS-12 line), SpecialistVerification.cs (tools-paste scenario, refused outside the guest), HiddenTrialPresentation.cs (the Sandbox trial admits tools-paste), tests/Verify-PasteAsFileGuest.ps1 (guest launcher; tools-paste works on the guest's own disk, which has a Recycle Bin); debug build, the guest run, the tools scenario on the private desktop, existing scenario. |
| S154 - Apply Security check settings, Why column | RELEASED as 1.1.184 (v1.1.184 = f58d8ec; MAINT-90, MAINT-91; docs/verification/2026-12-09-s154-release.md; corrections on the first build: the packaged check accepts the MAINT-90 Security check status, and the Why column takes the remaining table width after a capture showed it hidden behind sideways scrolling; the publish attempt was stopped for that, so the build ticket was renewed) | Owner on 1.1.183: "How do I apply the change? I don't see any button. Also the Why is not rendering that nice. The Why value should be a column" Verification: debug build; existing (MAINT-90 on a test-owned HKCU fixture key and journal, MAINT-91 table columns and Why colour), light-update, maintenance-packages and appearance preview checks; release publish with the retained netd and converter; packaged checks. |
| S153 - Slow preview loads say what they wait on | RELEASED as 1.1.183 (v1.1.183 = b945fd71a44ee4f88040fdbb014452dbc49a83e4; PREVIEW-53; docs/verification/2026-12-09-s153-release.md) | Owner on 1.1.182: "normally it is instantaneous, but some times it just gets stuck... maybe system overload" Verification: debug build; existing (PREVIEW-53 on a fixture picture held at its first step), light-update and appearance preview checks; release publish with the retained netd and converter; packaged checks. |
| S152 - Folder sort carried down to subfolders | RELEASED as 1.1.182 (v1.1.182 = 639709aeaece6fcb8d90230249d77160bd63a5a4; BROWSE-16; docs/verification/2026-12-09-s152-release.md) | Owner on 1.1.181: "why do I contantly have to sort each folder I go to?" Verification: debug build; existing (BROWSE-16 on fixture folders), light-update and appearance preview checks; release publish with the retained netd and converter; packaged checks. |
| S151 - Start menu pinned drag and sort | RELEASED as 1.1.181 (v1.1.181 = a7dda1c114d6250f025472d960c7cfa144926856; SAB-31; docs/verification/2026-12-09-s151-release.md) | Owner on 1.1.180: "I cannot drag&sort start menu pinned items?" Verification: debug build; light-update (SAB-31 on a fixture pin list), existing and appearance preview checks; release publish with the retained netd and converter; packaged checks. |
| S150 - Maintenance details fields, card bars | RELEASED as 1.1.180 (v1.1.180 = 8802ae4; MAINT-88, MAINT-89; docs/verification/2026-12-09-s150-release.md) | Owner's audit request: "identify how many areas in the app are still using blurbs of text instead of proper UIs" (issue #46, items 1 and 2). Verification: debug build; maintenance-packages (MAINT-88, MAINT-89), existing and light-update scenarios and the appearance preview checks; release publish with the retained netd and converter; packaged checks (the details check now reads the fields). |
| S149 - Security check reasons, apps card bar | RELEASED as 1.1.179 (v1.1.179 = 358ef50; docs/verification/2026-12-09-s149-release.md; MAINT-86, MAINT-87) | Owner on 1.1.178: "why don't we have a description of why each setting is recommended?"; on the Windows apps card: "you can do much better than this". Verification: debug build; maintenance-packages (MAINT-86, MAINT-87), existing and light-update scenarios and the appearance preview checks; release publish with the retained netd and converter; packaged checks. |
| S148 - Folder preview actions | RELEASED as 1.1.178 (v1.1.178 = 9d55463; docs/verification/2026-12-08-s148-release.md; PREVIEW-52) | Owner on 1.1.177: "For the folder previewer, could we enable context menus and other features?" Verification: debug build; existing, light-update and maintenance-packages scenarios and the appearance preview checks (PREVIEW-52); release publish with the retained netd and converter; packaged checks. |
| S147 - Toggles that stay | RELEASED as 1.1.177 (v1.1.177 = 8372d56; docs/verification/2026-12-08-s147-release.md; MAINT-83, MAINT-84, MAINT-85) | Owner on 1.1.176: "the selection gets reset on its own", "show how many binaraies  of each package are installed". Verification: debug build; maintenance-packages, existing and light-update scenarios; release publish with the retained netd and converter; packaged checks. |
| S146 - One card per update | RELEASED as 1.1.176 (v1.1.176 = 9c69879; docs/verification/2026-12-08-s146-release.md; MAINT-81, MAINT-82, PREVIEW-51) | Owner on 1.1.174: "do we really need multiple lines instead of a single one", "Crash". Verification: debug build; maintenance-packages, existing and light-update scenarios; release publish with the retained netd and converter; packaged checks. |
| S145 - Uninstall what you toggle | RELEASED as 1.1.175 (v1.1.175 = fc2647d; docs/verification/2026-12-08-s145-release.md; MAINT-79) | Owner on 1.1.174: "uninstall not available? Winget sync issue". Verification: debug build; maintenance-packages, existing and light-update scenarios; release publish with the retained netd and converter; packaged checks. |
| S144 - Discover shows what is installed | RELEASED as 1.1.174 (v1.1.174 = c8829d1; docs/verification/2026-12-08-s144-release.md; MAINT-78) | Owner on 1.1.173: "the result I installed still apears in Discover". Verification: debug build; maintenance-packages, existing and light-update scenarios; release publish with the retained netd and converter; packaged checks. |
| S143 - Update fixes for running and removed apps | RELEASED as 1.1.173 (v1.1.173 = 4a8ff1a; docs/verification/2026-12-07-s143-release.md; MAINT-74..MAINT-77) | Owner on 1.1.172: "the installer made me remove the old version and never ran again... so puff!"; "for a running app it should ask between updating and restarting the app or monitor for closure and continue to the next update". Verification: debug build; maintenance-packages, existing and light-update scenarios; release publish with the retained netd and converter; packaged checks. |
| S142 - Windows apps loading state and the maximized picture window | RELEASED as 1.1.172 (v1.1.172 = 46008bf; MAINT-73, PREVIEW-50) | Owner on 1.1.171: "Everything is up to date while also saying the it is loading the data"; "Pathweft just crashed". Verification: debug build; maintenance-packages, existing, light-update and browse-120 scenarios; release publish with the retained 1.1.166 netd and 1.1.167 converter; packaged checks; package members; SHA256SUMS. |
| S141 - Operation queue, admin session, update resolvers and audit fixes | RELEASED as 1.1.171 (v1.1.171 = 51d5872; docs/verification/2026-12-07-s141-release.md) (MAINT-69..MAINT-72, AUDIT-01, AUDIT-02) | Owner: "we can do better here, this looks like a blurb of text instead of a proper UI with progress bars, color conding and everything else"; "why is the update manager to using the admin pipeline from pathweft?"; "consider adding resolvers"; and the performance & style audit. Verification: debug build; existing, light-update, modes, workflows-22 and maintenance-packages scenarios; release publish with the retained 1.1.166 netd and 1.1.167 converter; packaged checks; package members; SHA256SUMS. |
| S140 - Resizable picture in picture and browsing arrows | RELEASED as 1.1.170 (v1.1.170 = 336ce00; docs/verification/2026-12-07-s140-release.md) (PREVIEW-47..PREVIEW-49) | Owner on 1.1.168: "When the previewer is in PiP mode, can we make that window resizable?" "I am clicking on the back and forward buttons in the image previewer and it is not moving on to the next file" Verification: debug build; existing, light-update, modes and workflows-22 scenarios; release publish with the retained 1.1.166 netd and 1.1.167 converter; packaged checks; package members; SHA256SUMS. |
| S139 - Windows apps fixes and automatic fork detection | RELEASED as 1.1.169 (v1.1.169 = 424ed3d; docs/verification/2026-12-07-s139-release.md) (MAINT-64..MAINT-68) | Owner on 1.1.168: "Windows App took a while to load, and this time as well the Filters panel was enabled from the start." "The top left toggle is rendering cut off. Also [a VPN client] appears as an available update which likely will conflict with [the owner's fork of it], can you verify that and think of a way to autodetect this type of situation?" Verification: debug build; existing, light-update and maintenance-packages scenarios; release publish with the retained 1.1.166 netd and 1.1.167 converter; packaged checks. |
| S135 - Services page as interface | RELEASED as 1.1.165 (SERVICES-02; docs/verification/2026-12-07-s135-release.md) | Owner on 1.1.164: "I like it, but [screenshot] could probably be redesigned so it looks like an actual UI and not like a blurb of text". The Network monitor section as state chips, tiles three to a row, a database bar, a history table and the last move row | S134 | Owner, 2026-12-07 | SettingsServices.cs, SettingsWindow.xaml, NetworkVerification.cs, HelpWindow.xaml.cs, whatsnew.txt | debug build; network scenario; existing; light-update; packaged checks; release 1.1.165 |
| S134 - Services page | RELEASED as 1.1.164 (SERVICES-01; docs/verification/2026-12-07-s134-release.md) | Owner on 1.1.162: "Could we add a service view in Pathweft to show relevant details and metrics about the indexing and network service status. And to be able to handle things like indexes folder contents and similar from a single place? Probably a settnig page for Services would be the best place for it". Settings > Services: the index section moved from Windows integration with uptime and Add folder for indexed contents; the network monitor's state, memory, capture, writer, database, history, programs and hosts seen, Protect and the last GlassWire move from its health and Protect answers | S133 | Owner, 2026-12-07 | SettingsServices.cs, SettingsWindow.xaml, SettingsWindow.xaml.cs, SettingsIndex.cs, PerformanceWindow.cs, NetworkVerification.cs, HelpWindow.xaml.cs, docs/RELEASE-USAGE.md, whatsnew.txt | debug build; network scenario; existing; light-update; packaged checks; release 1.1.164 |
| S133 - GlassWire move repair and dialog | RELEASED as 1.1.163 (NET-60..NET-62; docs/verification/2026-12-07-s133-release.md) | Network Index service thread after the owner's move on 1.1.162: a program under another account's profile counted as no longer on disk and its block was dropped; owner on 1.1.162 (relayed): "I found the button, but it doesn't really render as a button and the dialogue box doesn't look right". Unreadable programs and disconnected roots count as present in the plan, check and report; the service returns the last move's backup and adds the missing rules validated against it; the card as a dialog with grouped table and styled buttons | S132 | Owner, 2026-12-07 | FirewallRules.cs, FirewallMigration.cs, NetworkMigration.cs, App.xaml, NetworkVerification.cs, native/pathweft-network/src/migrate.rs, native/pathweft-network/src/api.rs, HelpWindow.xaml.cs, whatsnew.txt | debug build; netd cargo tests; network scenario; existing; light-update; packaged checks; release 1.1.163 |
| S132 - Start menu search by use | RELEASED as 1.1.162 (SAB-30; docs/verification/2026-12-07-s132-release.md) | Owner on 1.1.161: "[screenshot] can we sort the results by how often I open them? At least for the program, I haven't openeed [program] in years, and [program] is the result I was looking for". Program results ordered by UserAssist weight (as the recent programs list), then the earlier name order; counts read again as the menu opens | S131 | Owner, 2026-12-06 | StartMenu/StartMenuSearch.cs, StartMenu/StartMenuItems.cs, StartMenu/StartMenuWindow.cs, StartMenuSearchVerification.cs, SpecialistVerification.cs, HelpWindow.xaml.cs, whatsnew.txt | debug build; existing; light-update; packaged checks; release 1.1.162 |
| S131 - Snappy network widgets, scanner palette, review mark | RELEASED 1.1.161 (NET-57..NET-59; docs/verification/2026-12-06-s131-release.md) | Owner on 1.1.160: "Can you audit why the network button is not that snappy?"; "the network scanner palette doesn't look right"; "I am not sure the unsigned notification belongs to the first seen field. You could probably add it as the process row header". Icons, host rows and Protect rows built off the UI thread; Protect on its own service connection; live rate before the hour seed; widget clicks keep running loads; scanner online state from the last scan with GlassWire's status column and palette; review mark in the Apps cell | S130 | Owner, 2026-12-06 | PerformanceNetwork.cs, NetworkProtect.cs, NetworkScanner.cs, NetworkVerification.cs, Thumbnails.cs, HelpWindow.xaml.cs, whatsnew.txt | debug build; network scenario; existing; light-update; packaged checks; release 1.1.161 |
| S130 - Graph events, soft curves, GlassWire move fixes | RELEASED as 1.1.160 (NET-53..NET-56; docs/verification/2026-12-06-s130-release.md) | Owner on 1.1.158: "interaction is missing in the traffic graph and hours looks very squared compared to the softer curves in glasswire"; the Network Index service thread's review of the move (rules limited to a Store app or to listed users counted for every program; the switch turned kept blocks off). Pin cards with a strip for groups; monotone curves; rule conditions; kept rules outside the switch; network service rebuilt | S129 | Owner, 2026-12-06 | PerformanceNetwork.cs, FirewallRules.cs, FirewallMigration.cs, NetworkMigration.cs, native/pathweft-network/src/folders.rs, NetworkVerification.cs, HelpWindow.xaml.cs, whatsnew.txt | network service tests and release build; debug build; network scenario; existing; light-update; packaged checks; release 1.1.160 |
| S129 - Traffic Monitor fixes | RELEASED as 1.1.159 (NET-51, NET-52; docs/verification/2026-12-06-s129-release.md) | Owner on 1.1.158: the filter "seems to reopen itself when I switch to the global view a few time"; the map animations "should reflect live activity, not history". A closed apps panel stays closed; arrows only while an arc draws in ("only during the starting line"), live activity is the pulsing line | S128 | Owner, 2026-12-06 | PerformanceNetwork.cs, NetworkMap.cs, NetworkVerification.cs, HelpWindow.xaml.cs, whatsnew.txt | debug build; network scenario; existing; light-update; packaged checks; release 1.1.159 |
| S128 - Rolling performance cards | RELEASED as 1.1.158 (MONITOR-30; docs/verification/2026-12-06-s128-release.md) | Owner on 1.1.157: the cards "try to  fit the whole recorded window" and "this is not a music equializer". The cards draw a rolling 60-second window at a fixed time scale, newest at the right; System analysis keeps the longer history | S127 | Owner, 2026-12-06 | PerformancePanel.cs, PerformanceAnalysisVerification.cs, HelpWindow.xaml.cs, whatsnew.txt | debug build; network scenario (rolling card graph); existing; light-update; packaged checks; release 1.1.158 |
| S127 - Content counts follow a changed folder | RELEASED as 1.1.157 (COLS-08; docs/verification/2026-12-06-s127-release.md) | Owner on 1.1.156: "more delayed update issues", a folder row showing 0 folders and 0 files while its preview listed its files. The counts are read again with the size whenever a shown folder changes, and counted on disk again outside the index | S126 | Owner, 2026-12-05 | PaneView.xaml.cs, Columns/ContentColumnVerification.cs, HelpWindow.xaml.cs, whatsnew.txt | debug build; indexed-sizes scenario (counts after a change, indexed and on disk); existing; packaged checks; release 1.1.157 |
| S126 - Collapsible apps panel, map arrows, a country's hosts, Start menu picture between items | RELEASED as 1.1.156 (NET-45..NET-50, SAB-29; NET-41 revised; DELIVERY-07: network service rebuilt; docs/verification/2026-12-05-s126-release.md) | Owner on 1.1.155: "the app filter should be collapsible. Glasswire has a floating filter button"; "The global map should show animated arrows and they should pulsate when a live connection update refreshes a country"; on #17: the avatar flashes between right-column items. The apps panel keeps its close button in Columns; arrows and pulses on the map; the switch crisp; a clicked country lists its hosts with their apps; the right column keeps the hot icon between items | S125 | Owner, 2026-12-05 | PerformanceNetwork.cs, NetworkMap.cs, App.xaml, native/pathweft-network api.rs, StartMenu/StartMenuWindow.cs, NetworkVerification.cs, HelpWindow.xaml.cs | network service test and release build; network scenario (Columns close and reopen, arrows, live pulse, country list), Help check, captures, package; owner check of SAB-29 after install; release 1.1.156 |
| S120 - GlassWire's features in Pathweft's look (owner on 1.1.152, 2026-12-05) | RELEASED as 1.1.153 (v1.1.153 = c0c431f; docs/verification/2026-12-05-s120-release.md) | NET-32..38 (NETWORK-MONITOR.md section 3e; NET-14, 15, 17-20, 26, 28, 29, 31 revised), TOOLBAR-03 (SPECIFICATION.md; TOOLBAR-02 superseded for the cards-only phase); CORE-44, CORE-45, PREVIEW-43, PREVIEW-44 (SPECIFICATION.md, owner on 1.1.152) | S119 | Owner: "the widgets should be 1 for Traffic Monitor, 1 for Glasswire Protect and 1 for Network scanner. And those would be our tab selectors" | NetworkClient.cs (NET-32); PerformanceNetwork.cs widgets, ranges, Pause, summary row, navigator; NetworkProtect.cs; NetworkDigest.cs; NetworkScanner.cs; FirewallRules.cs DefaultBlocks; PerformanceWindow.cs ShowAnalysis; PaneView.xaml.cs folder entry watch and FileList type-to-find; PreviewModes.cs OpenImageDetached and the closing-window guard | Debug build; existing, light-update, network and browse-120 scenarios with captures compared with the reference screenshots; packaged checks; release 1.1.153 |
| S119 - The Network button works like Performance (owner on 1.1.151, 2026-12-05) | RELEASED as 1.1.152 (v1.1.152 = 9a6f93b; docs/verification/2026-12-05-s119-release.md) | NET-30, NET-31 (NETWORK-MONITOR.md section 3d), TOOLBAR-02 (SPECIFICATION.md; NET-14 and NET-26 revised) | S118 | Owner: "Since when clicking on the button directly opens any window?" | PerformanceWindow.cs ToggleNetwork and AnalysisChanged; PerformanceNetwork.cs LoadNetwork while the widgets show | Debug build; existing, light-update and network scenarios with captures; packaged checks; release 1.1.152 |
| S118 - A Network view of its own (owner request 2026-12-04 on 1.1.150) | RELEASED as 1.1.151 (docs/verification/2026-12-05-s118-release.md) | NET-26..29 (NETWORK-MONITOR.md section 3c; NET-14 revised) | S117 | Owner: "Decouple network configuration from perfomance monitoring for now"; three widgets after GlassWire's gauge and WAN/LAN bars; "no need to reinvent the wheel when I gave you exact references" | MainWindow networkModes (PerformanceWindow.cs); PerformancePanel five cards and NetworkOnly; PerformanceNetwork.cs networkCards, NetworkGauge, scope bars, one-row header, NetworkPill/NetworkSegment (App.xaml); ExplorerIcons.Network | Debug build; existing, light-update and network scenarios with captures; packaged checks; release 1.1.151 |
| S117 - GlassWire rule migration and folder blocks (GitHub issue #29, owner "go ahead" 2026-12-04) | RELEASED as 1.1.150 | NET-23..25 (NETWORK-MONITOR.md section 3b; NET-19 and NET-22 revised) | S116 | Owner's golden rule: "The golden rule is to not loose any service availability, unless you can provide a reason not to allow the currently allowed programs, everything else should remain with the same behavior as now"; one vendor's suite stays blocked | pathweft-netd: migrate.rs (staged plan, background SYSTEM job by COM with export, backup, validated creates, readback, undo), folders.rs (folder blocks, 10-minute re-check), rules/folders/migrations tables, protect_migrate_*, protect_folder, protect_rule_remove; Pathweft: FirewallMigration.cs (plan and check from all rules and the default actions), NetworkMigration.cs (GlassWire rules card, Block folder), kept rules in the pills; Help and whatsnew | Network service unit tests and release build; debug build; existing, light-update and network scenarios; packaged read-only plan counts on the host; Sandbox guest run (fixture GlassWire rules, move, connections as before, undo, folder block and re-check, reset) |
| S116 - Network Traffic Monitor, Protect and Log (owner request 2026-12-04 after 1.1.148) | RELEASED as 1.1.149 | NET-14..22 (NETWORK-MONITOR.md section 3a; NET-01 and NET-07 revised) | S106 | Owner 2026-12-04: Traffic Monitor and Protect replicas of GlassWire in Pathweft's style; Network Scanner, countries/map, VirusTotal and further Protect modes tracked as issues | pathweft-netd: series step on the fine tier, ports, app_hosts, protect_list/protect_set/protect_enable with the installed-Pathweft caller check, Windows Firewall rules by netsh with readback, protect-reset, uninstall removes the rules; PerformanceNetwork rebuilt as the tabbed Network view (stacked area chart, overview, pins, filter panel, summary, columns, Protect table, Log); Network toolbar button; Help and whatsnew | Network service unit tests and release build; debug build; existing, light-update and network scenarios; Sandbox guest Protect run (block, readback, off/on, unblock, reset); comparison with the reference screenshots; packaged checks |
| S106 - Network monitor (NET1, GlassWire replacement) | RELEASED as 1.1.148 (verification docs/verification/2026-12-04-s106-release.md; built on branch net1-network-monitor, handed over at f97b8f5 after its history was scrubbed of the owner's private data, taken onto main as ee210b0; verification on the branch: docs/verification/2026-12-03-s106-net1-console-runs.md) | NET-01..13 (docs/NETWORK-MONITOR.md); MONITOR-04 revised | None in the Start menu sequence; runs in its own thread. NET-02 needs an elevated or Performance Log Users real-time kernel ETW session | Owner 2026-12-01/03: replace the GlassWire subscription; "lets get ready to start working on it" | NET-02 live capture record first; then services\network\pathweft-netd.exe (Rust, LocalSystem, CORE-42 module), store and tiers, pipe API, Network view, new-app digest, MCP tools, Help; TailD's pathweft source (NET-08) in the TailD repository; at least 3 days in parallel with GlassWire (NET-09); verification on the installed service. S107 and S108 are the Start menu settings and styles (SAB-26, SAB-27, issue #20). |
| S6a - Owning the Start menu | RELEASED (1.1.113 with S6b; 3735ce7; docs/verification/2026-11-27-s6a-guest.md; the Settings card toggle checked in S6b's guest run) | SAB-01 (opening), SAB-02 (opening and closing), SAB-04, SAB-05 (guest) | S79 released | Agent hooks for lone Win, Ctrl+Esc and the orb; native WPF menu window at the orb with the foreground tap; Settings card (off by default), exit/crash/off restores StartAllBack's menu; orb lookup across Explorer restarts. Verification: guest checks of each opening path, Win combinations, exit and setting off; release |
| S6b - Menu contents and search | RELEASED (1.1.113; c2f08d2; docs/verification/2026-11-27-s6b-guest.md: six guest runs, the last on c2f08d2; host read-only index group check) | SAB-02 (contents), SAB-03, SAB-06 | S6a | Pinned and recent programs, All Programs, right column, jump lists, power; search over programs, Settings and the Pathweft index in grouped results, See more results; folder routing to Pathweft. Verification: guest checks of each item and route, search cases of SAB-03; release |
| S6c - Layout and contents settings parity | COMPLETE in 1.1.114 (side by side on the owner's laptop; issue #15 for recent programs, jump-list arrows, All Programs highlight; live change in the S6d guest, Pin/Unpin in S6e) | SAB-01 (settings inventory), SAB-07 (layout and contents) | S6b | Inventory of the Start Menu tab and HKCU\Software\StartIsBack in the guest; every layout and item setting read live from StartAllBack. Verification: side-by-side guest comparison per setting, live change; release |
| S6d - Visual styles parity | COMPLETE in 1.1.116 (guest side by side and live change, docs/verification/2026-11-28-s6d-guest.md; issue #16 for the default right column, issue #17 for the grey square behind the hovered icon; DPI and Pin/Unpin in S6e) | SAB-07 (visual styles) | S6c | Remastered 7, Kinda 10, Proper 11 presets, Windows 7 and Plain8 menu styles, frame, orb, translucency and blur, colours and Recolor, light and dark, DPI. Verification: side-by-side guest comparison per style and colour setting; carried from S6c: a live change in StartAllBack's configuration reaching the open menu, in the guest; release |
| S6f - Quick search folded into the Start menu | RELEASED as 1.1.127 (v1.1.127 = 6a3d9b1; docs/verification/2026-12-01-s6f-release.md; owner checks in the S6e trial) | SAB-09; WIDGET-01..03 retired | S6d | Owner decision 2026-11-28 ("Fold into Start menu (Recommended)"). Remove SearchWidgetWindow and its setting; Ctrl+Alt+Space opens the Start menu's search; match toggles, size and date, paging and Space preview in the menu's search; Help, What's new. Verification: guest check of each; release |

ENV-01..04 belong to the current setup deliverable, not an artificial product
implementation stage. See [setup evidence](verification/2026-10-28-setup.md).

## Complete requirement ownership

### Current S8 compact-popup design and verification contract

The user's reference supersedes the historical S2 destination/action-bar design.
Use the main window's theme background, existing palette/accent and Segoe UI;
no independent toolbar theme. Default 720x520 DIP, minimum 520x320, with 16-DIP
outer inset and a 38-DIP rounded query bar. Keep four accessible match switches;
hide the native caption and all file-browser/action/footer rows. Plain result
rows show icon/name, muted parent location, size and modified date, with theme
selection/focus states. Columns fit the viewport; long values ellipsize and retain
the existing full-path tooltip. Text scaling grows the popup, monitor work-area
constraints and DPI handling remain owned by the existing window.

The complete source workflow is recorded privately in the original-process
`ui112-compact-widget-verification.txt` receipt and rendered snapshots: actual
global index queries and cancellation, option semantics, missing-index error,
scroll-driven paging, file-open boundary without launching another user app,
folder/ZIP opening in the main manager, Ctrl+Enter command, Escape, 100%/150%
minimum/normal sizes and Native/Original theme review. Existing native hotkey
registration is unchanged; these hidden actions do not claim a fresh physical
hotkey/Explorer-restart test. Restore-action red/green receipts measure the actual
final character within the actual button at 440/660 DIP and both text scales.
WIDGET-01/02 and CORE-03 acceptance require these workflows and final 1.1.2
delivery verification; no required deferrals or new infrastructure are added.

Post-release additions are consolidated into the execution-ordered stage map
above: S9/S11 were requested on2026-10-31 and S12/S13 on2026-11-02. Their
requirements remain separate from completed S8. Each future implementation stage
owns its complete release/delivery gate; S12 delivers research documents only.

| Requirements | Owner | Later boundary |
| --- | --- | --- |
| MAINT-08..11 | S39 | Existing-action guidance/category adoption, exact Restore and native guest configuration qualification, actual themed UI and final independently verified normal release |
| MAINT-12..13 | S40 | Direct explicit Maintenance actions, Startup row double-click and selectable selected-row guidance; exact Restore and real owned-fixture UI workflow; S41 owns combined independently verified release |
| CORE-23 | S23 | Complete missing-folder tab activation/restoration recovery, preservation regressions and normal final independently verified release |
| ENV-01..04 | Setup | Committed/remote document and head readback at setup delivery |
| WINDOW-01..03, UPDATE-02, TRANSFER-14 | S14 | Shared auxiliary windows, immediate manual check/results and successful-transfer dismissal; combined S15 independently retrieved/installed release |
| SPACE-01..05, CORE-19 | S15 | Current-pane disk analysis, stable displayed sizes during refresh and one shared S11/S14/S15 final independent/installed release |
| CORE-11, TRANSFER-15 | S15 | Shared capacity-health colors, content-ready conflict table, clean Cancel dismissal after exit, native clipboard preservation/repeat Paste and visible actual file errors |
| TRANSFER-16 | S17 | Metadata-difference review, newer-destination ordering/warnings, matching-file reveal, full-set choices, distinguishing values and verified next release |
| PREVIEW-38 | S17 | Selection-following PiP/Windowed, preserved host state/teardown, small accessible glyphs and combined next release |
| CORE-22 | S17 | Approved yellow folder/darker compass icon, transparent multiresolution assets, embedded WPF/native use and unchanged Windows identity |
| CORE-25 | S35 | Map only blue toolbar details to the app accent; Hidden slash state, compact native/fallback artwork, actual accent/theme/scale/action verification; source-only publication hold |
| CORE-24 | S16 next-release companion | Approximately10-15% larger visible taskbar artwork; preserved design, bounds and identity; actual packaged/display-scale visual verification |
| CORE-25 | S18 next-release companion | Twelve distinct ImageGen monthly changelog banners; consistent Pathweft style/960:170 presentation; selected-release month and year rollover coverage; inspected assets and actual packaged rendering |
| CORE-26..27 | S18 user refinements | Remove duplicate capacity strip; centered edge-to-edge read-only archive ribbon; real foreground loading within address field with quiet background refresh, preserved drafts/caret/focus, reduced-motion and delivered/theme/scale qualification |
| CRAFT-01..07 | S16 | Refreshed Office and additional source-built libraries, reusable located text extraction, preserved worker/preview lifetimes, actual format/fidelity/resource qualification and one final independently/installed verified release |
| MONITOR-01..05 | S18 | Performance icon, contextual cards/details, bounded shared rolling-hour tray CPU/GPU/drive-unit I/O history, focus-only folder tracing, qualified attribution/resources/gaps/lifecycle and verified final delivery after implementation authorization |
| MONITOR-06..08 | S27 | Full-width actual observed histories, separate physical RAM, five statistics-height cards and automatic visible current-folder I/O; supersedes S18 focus-only tracing; real source/render/native/lifecycle and normal independent delivery acceptance |
| MONITOR-09..13 | S28 | Main-pane analysis with preserved browser state; optional bounded recording and shared historical queries; packaged explicit read-only MCP with no client activation; actual UI/protocol/native/resource and final delivery acceptance |
| MONITOR-14..16 | S29 | Interactive event/spike timeline, moment snapshots and selected ranges linked to factual tables; compact widgets preserved; actual interaction/layout/query/lifecycle and final delivery acceptance |
| MONITOR-17..21 | S31 | Automatic bounded collection/saving and recent aggregate/process continuity, CPU columns/pins, local donor comparison/adoption and background audit; integrated regression/layout/resource/delivery acceptance |
| ADOPT-01..06 | S32 | Five scoped bottom Maintenance summary tabs, native actions/exact restore, local performance adoption, donor provenance, integrated workflows/layout/lifecycle checks; source held for user validation |
| ACCESS-01..03 | S30 | Compact UAC shield beside Hidden, standard/admin access mode, authenticated reusable elevated helper and real consent/scope/lifecycle/resource/delivery acceptance |
| UIQA-01..03, MOTION-01..04 | S25 | Rendered design and performance review with fixes; soft view transitions; upward summary-card entry and file-pane squeeze; Statistics/Performance rotation; reversible non-blocking state/focus preservation, reduced-motion settings and actual visual/performance/delivery verification |
| TRES-01..04 | S12 | Evidence-backed Tresorit investigation and implementation proposal; execution remains NOT STARTED |
| MENU-05..09 | S49 | One organized Pathweft menu: upstream tie-ins removed, registered entries taken in without duplicates, Ctrl+right-click standard menu, verified release |
| SPACE-11 | S49H | Analysis kept per tab across switches and closes of other tabs; same-tab click does nothing; Delete removes rows and totals at once; release 1.1.75 |
| ARCHIVE-13 | S20 | Archive icons; Open archive, Extract files.../here/to name, Test archive, Compress and email, Checksum submenu; NanaZip left out of Pathweft menus |
| ARCHIVE-14 | S20 | Compress... in two columns, no scrolling at both scales |
| ARCHIVE-12 | S49G | Compress... settings dialog: format, level, method, dictionary, word, solid, threads, volumes, password and encrypted names, recovery record, delete after; release 1.1.74 |
| UPDATE-03, MENU-10, ARCHIVE-11 | S49F | Update dot instead of an automatic update popup; Open with submenu and aligned icons; Compress to 7z; release 1.1.73 |
| CONTENT-01..06 | S19 | Selected-folder content extraction, compact searchable strings/location arrays, periodic freshness/current badges, original-file navigation and verified final delivery after implementation authorization |
| TOOLS-01..10 | S20 | Seven source-borrowed PowerToys capabilities in native Pathweft workflows; New+ lower priority but required, actual Windows/file/clipboard/lifecycle/resource qualification and verified final delivery after implementation authorization |
| TOOLS-11, SEARCH-10 | S57 | Folder-level integrated tools without PowerToys repeats; indexed folder sizes only for settled folders |
| BROWSE-01..12 | S21 | Accepted Linux-inspired browsing features and unified recent/pinned/tab/saved-query/path suggestions; actual UI/state/filesystem/terminal/protocol preservation and resource qualification, then verified final delivery after implementation authorization |
| OPUS-01..10 | S22 | Focused Opus-inspired workspaces/navigation/browsing/collections/history/export and lower-priority aliases/image marking/batch metadata; direct implementation or bounded evidence-qualified REA, actual complete workflows and verified final delivery after implementation authorization |
| PREVIEW-21..36 | S13 | All fourteen remaining specialist categories, exact format coverage, integrated qualification and final release/installed verification in S13 |
| PREVIEW-19 | S8 | Canonical drive/share identity for static HTML, retained isolation and final1.1.16 delivery |
| PREVIEW-20 | S8 | Patched Marked and FriBidi, preserved native media contract, source/notice closure and final1.1.17 delivery |
| CORE-01 | S1 | Installer/update isolation S8 |
| CORE-02 | S1, affected actions S2/S4/S5/S6/S7 | Integrated package S8 |
| CORE-03 | Each changed interface, including S9/S11/S13 | S8 verified core interfaces; each future stage verifies its own changed interfaces |
| CORE-04..05 | S8 | Native theme/accent, upstream adoption and delivered regression verification |
| SEARCH-01..04 | S1 | Widget S2, native adapters S6/S7, packaged engine S8 |
| WIDGET-01..03 | S2 | Preview S3, archive S4, transfer S5, package S8 |
| PREVIEW-01..05 | S3; archive paths S4 | Packaged dependencies S8 |
| PREVIEW-06/07 | S8 | Archive tree, full embedded F3D interaction/reader support and final delivery |
| PREVIEW-12..14 | S8 | Continuous raw frames, native-equivalent orbit and no per-input redraws; final1.1.10 delivery |
| CORE-09 | S8 | This PC capacity/network/connection details and final delivery |
| CORE-10 | S8 | Dynamic populated detail columns and final delivery |
| CORE-06..08 | S8 | Editor fallback, transparent folder icon and sidebar edge fade delivered in1.1.1 (95f4e81, c57d135); no dedicated verification record. CORE-07 artwork superseded by CORE-22 (S17) |
| CORE-16/17 | S8 | General Windows Open/row errors, desktop-context startup, non-system bulk storage and failed drag disposal; final1.1.11 delivery |
| CORE-11, PREVIEW-08..11 | S8 | Capacity/provider refinements, icon/themed previews, executable details, shared folder trees, empty-selection collapse and final1.1.5 delivery |
| CORE-12/13 | S8 | Automatic useful statistics and mapped Google cloud-account quota; source/package/publication/retrieval and actual installed1.1.7 verification pass |
| ARCHIVE-01..05 | S4 | Transfer revalidation S5; final package S8 |
| RAR-01..05 | S4R | Transfer revalidation S5; final package/source/license/install S8 |
| FILEUI-01..03 | S4U | Delivered icon/visibility/settings package revalidation S8 |
| TRANSFER-01..07 | S5 | Final package S8 |
| SAB-01..06 | S6 | Delivered adapter/recovery in S6; reduced filesystem-index scope behavior revalidated in S7 |
| EVERYWHERE-01..05 | S7 | Delivered migration/compatibility/recovery in S7, after S6 |
| LIFE-01 | Each implementing stage | S8 core reconciliation complete; future stages own affected lifecycle acceptance |
| SHELL-01 | S7 for search migration, S8 for file-manager shell integration | Actual disable/uninstall readback |
| DELIVERY-01..02 | S8 core release; each future implementing stage | Normal release, independent retrieval/qualification and applicable installed verification for the completed stage outcome |
| DELIVERY-03 | Each import/implementation stage | Public source/asset/license review for its actual delivered dependencies |
| DELIVERY-05 | S19a (1.1.83) | Framework-dependent publish on the .NET 10 Desktop Runtime, Setup installs it when missing, updates remove the runtime copy of earlier releases; package probe layout check plus the installed check from 1.1.82 |
| NET-01..13 | S106 (NET1); NET-08 in the TailD repository | docs/NETWORK-MONITOR.md acceptance on the installed service; NET-09 parallel run with GlassWire |

Later packaging verification checks a different boundary; it does not defer
required current-stage wiring or real behavior.

## S13 execution and reconciliation contract

Status: **COMPLETE** (see the stage map). The following paragraph is the original pre-start contract. No acceptance criterion has been implemented or verified
for S13. All PREVIEW-21..36 remain; there is no ACTIVE stage or tracked deferral.
The next action on future implementation authorization is source/dependency and
format qualification, followed by the first complete specialist preview workflow.

1. Use the specification's fourteen-category matrix as the finite required scope:
   Office, CSV tables, databases, mail, certificates, application packages, design
   thumbnails, MediaInfo, hex/binary, ELF/Mach-O/UImage, crash dumps, Prefetch, CHM
   and CLSID. Record exact pinned donor files, native/managed dependencies,
   supported extensions/features, runtime requirements, licenses and acceptance
   fixtures. Keep existing ten-module limits explicit; do not relabel raw text,
   archive listings or icons as a specialist viewer. PluginInstaller and separate
   QuickLook add-ons are excluded.
2. Integrate one complete real selection -> table rendering -> navigation ->
   close workflow first (CSV), using Preview/PreviewModules.cs,
   Preview/PreviewSession.cs, Preview/IViewer.cs, BuiltinViewer where appropriate
   and the existing Settings owner. Then finish the other required viewers within
   this same stage, each with complete input/dispatch/render/cleanup wiring before
   its acceptance checks. CLSID requires the real virtual-input boundary; it is
   not a file-extension alias. Do not invent a dynamic plugin host or a second
   application-action/lifecycle owner. No per-module stages or product releases.
3. Qualify Office/native-handler and other unavoidable process boundaries before
   relying on them; unavailable required support remains a concrete blocker.
   Reuse the isolated HTML resource/security boundary for mail/CHM presentation,
   and retain the accepted MPV/F3D paths. Inspect parsers read-only, bound large
   inputs and preserve originals/sidecars. Do not execute inspected code/macros
   or activate inspected CLSIDs, install certificates, persist secrets or initiate
   unsolicited network access. Qualified renderer/preview-handler activation is
   separate from executing inspected content.
4. Extend the existing hidden app-owned preview/package diagnostics with actual
   rendered or structured-value fixtures for every category, from eligible native
   and archive paths on the side pane, Space and widget. Cover priority, settings
   restart/active-disable, rapid selection, malformed/large/locked/encrypted and
   missing-runtime inputs, readiness/cancellation, browser/native teardown and
   post-close file release. Inspect accessible themed layouts at narrow/normal
   sizes and100%/150%. Mocks/parser tests alone do not qualify the integrated
   feature; revalidate affected current HTML/media/model workflows.
5. Reconcile every PREVIEW-21..36 criterion and source/runtime/format matrix. S13
   stays ACTIVE while required implementation is actionable; record exact
   external impediments before justified parking. Do not defer a missing category
   to S9 or call S13 complete with fewer than fourteen. After all integrated
   criteria pass, commit and deliver one normal release through the established
   build/package channel, independently retrieve and verify assets/behavior and
   verify the actual installed update. Clean spent task output transactionally.
   Only then close S13 and proceed in the recorded priority order.

## S5 execution and reconciliation

Initial S5 criteria passed at e478986. The user's continued comparison/implementation
goal reopened S5, adding TRANSFER-07; the extended stage is now COMPLETE. TRANSFER-01..06
are reconciled to the user's explicit TeraCopy-behavior clarification:
direct writes, no long-lived source locks, and cancellation cleanup of the current
incomplete/unverified output. Former staging/locking assertions are historical
diagnostics, not acceptance for this revised behavior. Extra protections are not
required deferrals. The integrated revised path and affected verification pass;
no later stage is active. The earlier closure evidence below remains historical;
subsequent changes were revalidated before this renewed closure.

| Pipeline finding | Current evidence / action | State |
| --- | --- | --- |
| Repeated volume discovery | Implemented direct stream enumeration with documented unsupported-filesystem result, without a cache. Matched profile: 201 capability queries to 0. Native NTFS/ADS/cancellation/error contracts and real FAT32 refusal/rounding/disk-full pass; VHD detached. | Implemented and verified; no remaining candidate |
| Repeated timestamp opens | Batch three times through SetFileTime. Plain verified copies reuse the target reader with FILE_WRITE_ATTRIBUTES. For 100 files and one directory, explicit timestamp-only opens are now one instead of the initial 303. File/folder creation/access/write checks and current FAT32 precision reporting pass. | Implemented and verified; native/unverified paths retain their existing metadata handling |
| Source hashing reread | Single-stream data, including compressed/sparse contents, hashes from the pooled 1 MiB copy buffer and rereads only the target. The ordinary target digest now reads its planned length, detects premature EOF and uses the existing final metadata stamp to reject growth. Native CopyFileEx/named-stream digests retain EOF behavior. Current source/link/target-length, copying, cancellation and actual callers pass. | Implemented and verified; 100 target reads instead of 200 for 100 small files, and 12 instead of 14 for the storage pair |
| Native metadata / repeated path validation | Removed duplicate read-only scan ancestry checks and already-matching attribute setters. Source stamp validation reuses its normally shared no-follow reader before target creation; verified target timestamps reuse the target reader. Current profile: 0 attribute writes, 907 native opens/closes and 1,103 information queries, versus 1,107 opens/closes before both handle changes. Final path-based readback and required identity/streams/reparse checks remain. | Implemented and verified without replacing removed opens with queries; no remaining candidate |
| Scheduling / buffers / workload sensitivity | Repeated small/large/mixed and serial controls pass independent contents. Current 512 MiB D: and mixed D: to E: workflows pass after the final reader changes. Qualified donor/current payload requests are already 1 MiB. Keep four workers/buffer size; explicitly retain the buffered/unbuffered verification difference and reject unsupported tuning/aligned-I/O expansion. Storage prototypes have documented non-adoption decisions. | Comparisons and adoption/rejection decisions closed; no universal timing or physical-media claim |
| Conflict / progress / pause / failure / recovery | Current native contracts and actual hidden pane/widget/archive controls pass, including partial/failed outcomes, direct overwrites, cleanup, source sharing and no foreground events. Abrupt child exit preserves the source and fresh resubmission verifies the whole copy. Real FAT32 disk-full removes the partial output, retains the source and detaches its VHD. Release self-test/audit pass without test hooks or donor assets. | Affected workflows verified for this iteration; revalidate relevant paths after further pipeline changes |

The user clarified that deterministic support-operation reduction takes priority
over noisy timing. Use matched scoped operation counts and correctness as primary
evidence; keep repeated timings as secondary observations, not a stable speedup
gate or a reason to run endless samples.

Earlier goal iterations implemented and verified copy-time hashing and redundant
attribute-write removal, followed by source/target handle and EOF reductions.
Exact receipts and authenticated REA observations are retained. On 2026-10-29
the user left and requested delaying additional administrator simulations. The
already accepted FAT32 test finished and detached; administrator simulations were
delayed until the user returned. The user subsequently authorized the affected
FAT32 checks, which completed and detached their disposable disks.

The next iteration qualified native storage behavior. The donor normalizes
compression/sparse allocation instead of preserving the flags; the former
Pathweft blanket failure was not donor behavior. The specification/adoption
decision now reports these filesystem limitations while preserving required
contents/basic metadata and encryption constraints. Ordinary buffered copying
also removes the extra source hash pass for these inputs. CopyFile2 sparse and
callback-compression prototypes were experimentally rejected as additional
storage behavior outside the selected workflow, not deferred requirements.
Current real hidden notes use the existing neutral theme, wrap and expose full
detail; actual errors retain their red treatment. The source-handle/EOF iteration removes those redundant
operations while preserving the full transfer contract. Current hidden callers,
Release self-test/audit and the real FAT32 full-destination check pass; the
disposable disk is detached. The user returned and authorized this administrator
check after the earlier delay. Applicable volume/buffer reconciliation and the
final target metadata-handle reduction are now verified. The finite TRANSFER-07
inventory has no unresolved implementation candidate, blocker or tracked deferral.
Remaining identity/stream/path/readback checks serve existing acceptance criteria;
no equivalent cheaper replacement was established by the comparison. Closure
assessment found no material consolidation requirement. All original native/admin
operations completed, VHDs detached, evidence was retained and exact scratch was
transactionally removed. No intermediate product release; S8 owns delivery.

The [adoption contract](S5-TRANSFER-ADOPTION.md) and
[verification record](verification/2026-10-29-s5.md) reconcile TRANSFER-01..07.
The exact signed official 4.0.5 reference is qualified; scoped REA evidence is
retained/authenticated and every owned analysis/gate/trial has exited. Packed
static code did not reveal its algorithm. No donor binary becomes a dependency.
The unrelated installed antivirus-blocked module was not retried, and installed
settings/history/activation and protection remain unchanged.

The revised direct path passes native preservation/adverse contracts, actual
hidden pane/widget/archive actions, Resume/Cancel controls and 100%/150% card
review with zero foreground acquisitions. Real FAT32 error 112, ADS refusal and
timestamp rounding are verified, followed by actual VHD detachment. Actual crash
testing preserves sources and verifies fresh full resubmission; no automatic
restart/offset recovery is claimed. Previous staging/locking results are historical.

Equivalent inherited/TeraCopy/current small/large samples are retained with
wall/CPU/peak working set, cache/verification/storage and native-exit boundaries.
TeraCopy remains faster for 3,000 small files (4,025 ms versus 5,366 ms); the direct
engine is faster in this 512 MiB sample (1,262 ms versus 2,789 ms). These are single
warm-cache measurements with the same presentation instrumentation, not a general
speed promise. Separate I/O profiles show excess per-file opens, repeated volume
queries and timestamp updates; future optional optimization is not a required
deferral. No donor internal algorithm is inferred as recovered source.

Final Release build/self-test and the actual Release assembly/assets audit pass;
diagnostic hooks and donor dependencies are absent. Required receipts/captures
are hash-verified in persistent private evidence. Final source reconciliation and
exact transactional scratch cleanup pass. All 43,732 reviewed members were removed
(4,446,987,153 non-directory bytes), with no residuals in the two exact task roots.
Read-only test attributes on two retained cancellation inputs were restored before
resuming the same ticket; no alternate deletion mechanism was used. There is no
remaining S5 advancement blocker or tracked deferral. Verified source synchronization
accompanies stage delivery; final product packaging/release remains S8.
S6 was not started at that S5 closure; it is now ACTIVE under the subsequent
user authorization. S7-S8 remain NOT STARTED. No intermediate product release.

New persistent analysis, reports and snapshots: `.local/research/teracopy-4.0.5/`
on D:, private because donor binaries/configuration are not public deliverables.
Native staging/build/benchmark scratch: `D:\Temp\pathweft-s5-native` (native and
sustained small-file I/O exception); preflight data: `E:\Temp\pathweft-s5-review`.
Use exact helper cleanup after last consumers, preserve shared REA runtime and
existing Skyrim/legacy E: bindings. New persistent destinations follow D: policy.

## S4U execution and reconciliation

S4U is COMPLETE after S4R and before S5, owning FILEUI-01..03 and affected CORE,
SEARCH, ARCHIVE and LIFE criteria. Finish one integrated outcome: read-only
presentation plus consistent persisted hidden visibility across existing callers.
Actual hidden WPF actions/layouts, native index visibility/counts, archive states,
grayscale/cache/live attributes, widget/tree/settings and preservation checks pass;
see [S4U evidence](verification/2026-10-29-s4u.md). Current acceptance has no
implementation gap. Exact scratch cleanup and source delivery are verified:
`a8a5d9aadb25d20c63da8c172d6cf3d85ee631f3` matches independent remote readback on
`origin/codex/s4u-file-visibility`. No blocker or tracked deferral remains in S4U.
Closure assessment found no material consolidation requirement. S5 had not
started at that closure. Final package/release verification remains S8.
Scratch: `D:\Temp\pathweft-s4-ui` for native WPF/build small-file I/O;
`E:\Temp\pathweft-s4-ui-review` for preflight data. Retain only defined S8 evidence
in the project; helper-clean scratch after its actual last consumer exits.

## S4R execution and reconciliation

- Integrate the pinned rars crate through one narrow native C ABI bridge; keep
  virtual paths, reading/preview, verified publication and queue ownership in
  existing Pathweft code. Rust is the codec/rewrite boundary only.
- Use upstream preservation preflight; refuse unsupported layouts without data
  loss. Start with a real RAR creation/edit/independent extraction workflow and
  finish existing-archive solid/encryption and data-failure criteria before closure.
- RAR-01..04 and integrated hidden WPF behavior pass: pinned loaded DLL, eligible
  solid/encrypted edits, preservation refusals, real transfers, independent
  7-Zip/UnRAR decoding and failure/cancellation/source preservation. See
  [S4R evidence](verification/2026-10-29-s4r.md).
- RAR-05 passes: verification, exact cleanup and source delivery are complete.
  Source commit `3517b8aea1ceadd6955b07f327e96b37f5eaeccf` was pushed to
  `origin/codex/s4r-native-rar`; independent `ls-remote` readback matches.
  S4R has no remaining advancement blocker or tracked deferral. S5 had not started
  at that closure.
- Closure assessment found no material design debt requiring consolidation;
  native ownership and the existing queue/publication owners remain explicit.
- Native build/output scratch: `D:\Temp\pathweft-rars-native` (native compilation
  and sustained small-file I/O); diagnostics/review and small cross-volume fixture:
  `E:\Temp\pathweft-rars-review`. Both roots were helper-cleaned and absence verified.
- Persistent source/tool dependency cache: `D:\BuildCache\Pathweft\cargo` and
  `D:\BuildCache\Pathweft\rars\0.13.0-pathweft.1` (ABI 2, ARCHIVE-12; 0.12.3-pathweft.2 until 1.1.103), retained for current development
  and reproducible S8 packaging. Native source/bridge/lock/notices remain in Git.
- Final native packaging/delivery is owned by S8; this stage adds no release.

## S4 execution and design contract

1. Pin a native 7-Zip DLL/SDK and its managed interop source/dependency. Record
   actual read/write capabilities and terms; no standalone donor GUI or registry
   installation. Prove normal pane -> native ZIP/7z listing -> selected entry
   preview/open before broadening the remaining archive/edit cases.
2. Keep virtual paths in existing panes/tabs/breadcrumbs and shared actions.
   Route archive edits/transfers through the existing Ferry job owner, conflict
   controls and progress surface. Rename/copy/cut/paste must serve filesystem and
   archive sources/destinations; read-only formats expose honest capabilities.
3. Stage edits beside the destination, verify resulting contents, detect source
   changes and publish the replacement only after success. Cancellation/failure
   preserves originals; a cut deletes only verified unchanged source members.
   Reject ambiguous/traversal names and unsafe links before writing outside an
   archive. Exercise the real failures using disposable fixtures.
4. Entry-bound temporary extraction belongs to actual consumers: internal
   previews release on close/change; an external open is retained until its real
   consumer lifetime is established, not a launcher exit or delay. Passwords are
   ephemeral. Use the existing File Labs UI styling and hidden finite diagnostics;
   inspect 100%/150% layouts without introducing another design system.
5. Verify the complete integrated feature against ARCHIVE-01..05, retain required
   evidence for final delivery, clean task scratch with the installed helper,
   assess required debt once, commit/push/read back. No S5 work or product release.

## S6/S7 integration direction and open feasibility

User outcome: use Everything for filesystem search in existing search locations,
retain WSearch for Outlook and reduce duplicate filesystem indexing. This replaces
the earlier service-disable target. StartAllBack is the first new native host.
A redirected hotkey/popup is not acceptance for its existing menu. No live-shell
hook or indexing-scope change has occurred.

Clarified interaction contract: keep the current headings and dividers, including
actual user/library scopes such as Documents, Games and Modding; show a bounded
Everything-backed subset per applicable group. Do not simply retain native
Windows Search file results. Preserve Programs and Settings as separately
qualified result sources. See more results opens the full Pathweft-owned
EverythingToolbar-derived view with the query/scope carried through. That expanded
view is additional to the compact native groups; it does not replace them.
StartAllBack folder links and folder-result actions should route directly to
Pathweft under SAB-06. S8 SHELL-01 owns broader system/default-handler registration.

Programs has plausible index-independent sources: Windows' per-user/common
Programs known folders and AppsFolder enumerate launchable entries. This does not
prove StartAllBack's installed Programs provider already uses them independently.
Settings pages have documented ms-settings URIs, but URI activation is not a
localized keyword-search catalogue. Qualify existing native providers first;
required app/Settings coverage remains blocked if their dependencies cannot be
preserved or replaced. Isolated diagnostics must distinguish excluded filesystem
indexing from a stopped service. A service-stopped test is a diagnostic condition,
not authorization to disable the host's Outlook-dependent WSearch service.
Sources: [Windows known folders](https://learn.microsoft.com/en-us/windows/win32/shell/knownfolderid),
[Settings activation](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings).

The installed signed StartAllBack 3.9.25 x64 artifact is now hash-bound in private
S6 evidence on Windows 25H2 build 26200.9711. Gated REA traces distinct search-box
and results windows, ExplorerBrowser creation, query dispatch and view teardown.
File-provider enumeration and cancellation ownership remain unresolved; no usable
replacement hook is established. Select the smallest native adapter supported by the evidence;
preserve host UI, application/settings commands and original files. Verify one
complete in-menu query/result/open workflow before broadening required cases.
Then finish version rejection, cancellation, backend loss and attach/detach/
Explorer lifecycle before S6 closes. No activation/licensing changes.

Current primary-source evidence and its limits:

- [StartAllBack's official feature page](https://www.startallback.com/) describes
  its restored Start menu/search; it does not establish a replacement-provider
  SDK or usable native hook. No such API has been verified in this review.
- [EverythingToolbar's FAQ](https://github.com/srwi/EverythingToolbar/blob/develop/FAQ.md)
  describes a separate SDK-driven search UI and taskbar modes. Compatibility with
  StartAllBack is not proof of integration into its own results list.
- [Everything's SDK](https://www.voidtools.com/en-us/support/everything/sdk/)
  supplies its own IPC query interface. Replacing Windows Search consumers is
  additional integration work; this interface is not evidence of ABI compatibility.
- [Everything's content options](https://www.voidtools.com/en-us/support/everything/options/)
  document 1.5 content indexing and the `si:` Windows-index query. Neither proves
  mail-store search parity. The revised S7 retains native Outlook indexing;
  filesystem capabilities still require actual selected-engine/resource qualification.
- [Microsoft's Outlook search guidance](https://support.microsoft.com/en-us/outlook/troubleshooting-outlook-search-issues)
  explicitly checks the Windows Search service for classic Outlook. The actual
  installed client's account/offline/search behavior must be inventoried, rather
  than assuming either complete dependence or an unaffected cloud alternative.

S7 starts from a concrete consumer/semantic matrix, not a system-wide hook that
claims all applications. Cover native file search, dialogs and non-file consumers
under EVERYWHERE-01..03; keep genuine unsupported contracts explicit. No alternate
engine or exclusion is authorized merely because a consumer is difficult. Under
the user's revised S7 direction, keep WSearch and Outlook indexing, remove selected
filesystem locations from its scope, and prove native file queries use Everything.
Inventory local/server-assisted Outlook behavior and unavoidable Windows-managed
exceptions. Preserve scope/mode/service state and recovery before mutation;
verify actual local mail search, reboot, unavailable Everything, updates, uninstall
and rollback. Do not delete/rebuild the mail index by default or disable WSearch.
Physical shell trials are coordinated; hidden diagnostics remain the default.

The user authorized enabling Windows Sandbox with NoRestart on 2026-10-30. The
broker command succeeded and readback reports Enabled with restartNeeded=true.
No restart or Sandbox launch occurred. SAB-05's matching isolated runtime cannot
be considered available until the user reboots and the guest build is verified.
The static trace is retained and the owned native analysis has exited. The
remaining data-provider replacement/cancellation contracts need observation of
actual Shell objects in that guest before hook selection; static pseudocode does
not establish those private runtime contracts. S6 was parked at the reboot
dependency. On 2026-10-30 the user reported restarting the laptop; host boot time,
Windows build26200.9711 and both signed DLL hashes were freshly verified. S6 is
ACTIVE again: establish the matching guest identity/storage, then perform isolated
query/result/teardown probes. This does not justify implementing later stages or
a live-shell trial.

The first owned Sandbox is running. Its guest reports 24H2 build26100.9711,
while the host reports 25H2 build26200.9711. The signed searchfolder DLL matches
exactly; this is preliminary diagnostic evidence, not SAB-05 matching-runtime
acceptance. The publisher's exact StartAllBack3.9.25 reference installer was
obtained and its extracted main DLL matches the installed host hash; it has not
been installed in the guest or executed on the host. Resolve the Windows
enablement/build boundary before formal isolated integration acceptance.

At the user's request, evaluated and adopted pinned WinApp CLI0.7.1 plus its two
project-scoped Sandbox/UIA skills; see [evaluation](WINAPP-CLI.md). Read-only
guest window/tree inspection works through the native WSB bridge without host
input. WinApp's host agent transport requires networking, which remains disabled
in this guest. No network changes, host UI input, hook or product dependency was
introduced. This tooling result completes no SAB criterion and does not replace
the required private provider/cancellation runtime investigation.

This is a specified long-term target with unresolved feasibility, not a claim
that Everything already replaces all Windows Search semantics. A requirement
that cannot be met remains a blocker with an exact resolution condition. Do not
silently change the required file-search semantics or leave an undeclared
filesystem WSearch owner. Outlook's retained WSearch owner is explicit and authorized.

## StartAllBack design review and future candidates

Requested analysis, 2026-10-30. These are optional future candidates, not added
specification requirements, implementation stages or tracked deferrals. Priority
and effort below are engineering judgments; native feasibility remains conditional
on the S6 host/view boundary. The installed menu has not received a pixel-level or
physical keyboard audit, so this review does not assert visual or accessibility
defects in the user's current configuration.

Keep the native menu's compact keyboard-first launch workflow. The greatest
potential is a connected file workflow: identify a result, inspect it, then hand
the chosen action to Pathweft. Existing taskbar position/spacing/labels,
translucency, menu styles and context-menu styling are already product features;
reuse their controls before adding parallel styling. See the
[official feature list and change history](https://www.startallback.com/).

| Priority | Candidate | Useful behavior | Feasibility and limits |
| --- | --- | --- | --- |
| 1 | Preview the selected result | Space opens Pathweft's existing preview for a real file; Escape returns focus and selection to the same result. Reuse enabled viewer modules, including the qualified GLB prototype. | Medium. Reuses the existing preview host, but selection/PIDL resolution, key conflicts, menu dismissal and focus restoration need isolated native proof. Keep decoding outside Explorer. |
| 2 | Make similar filenames distinguishable | Show a readable parent path and file type; expose full paths without crowding the name. Clearly distinguish unavailable locations from an empty query. | Medium for metadata in supported view modes; high if a new owner-drawn row is necessary. Determine what the current Shell view already exposes before changing layout. Native provider/backend readiness is already required by S6, not a new feature. |
| 3 | Offer a few consistent result actions | Copy path, open containing location in Pathweft, open the location's terminal, and preview. Reuse existing Pathweft actions and native Shell verbs where applicable. | Low-to-medium once result identity is available; custom StartAllBack menu insertion remains conditional. Native open/reveal is already S6 scope. The installed search code filters rename/link verbs, so restoring every file-manager operation is not merely enabling an existing generic menu. |
| 4 | Reuse saved search scopes | Select a project/folder/type scope while retaining predictable app/settings launching. Explicit scopes should be visible and removable with the keyboard. | Medium-to-high. Query routing and app/file ranking need design beyond a text prefix. Reuse Pathweft's scope state; do not create another indexing or history owner. Global hidden-file behavior must stay consistent. |
| 5 | Align restrained theme details | Match Pathweft's dark surfaces, blue accent, selection, typography and spacing where StartAllBack's own styles allow it. Offer an opt-in coordinated preset rather than changing all Windows colors. | Low for existing settings/skin affordances; high for unsupported per-control repainting. Static code confirms native theme painting and Start_LargeSearchIcons. Actual contrast, focus indication, text scaling and monitor-DPI behavior need rendered review before any visual redesign. |
| 6 | Clarify file capabilities consistently | Reuse the approved grayscale plus lock treatment for read-only results, with an accessible reason. Keep unavailable files, unsupported archive edits, hidden items and administrator-required operations distinguishable. | Medium-to-high. Capability semantics can be reused, but native icon composition/cache invalidation must be qualified. Grayscale alone must not imply a disabled or unopenable item, and administrator requirements cannot be inferred from an icon or file attribute. |

The native evidence supports targeting Shell identities and existing view seams.
SearchResults instantiates CLSID_ExplorerBrowser, sets its site, navigates to a
search-folder PIDL and retrieves a private search-view interface. Microsoft's
[ExplorerBrowser contract](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-iexplorerbrowser)
separates browser, view and data source; its public methods can host Shell items,
but this does not make StartAllBack's private query/view interface a public SDK.
The most economical extension point may be the data source or a result action;
the exact hook must follow the S6 trace and isolated proof.

### Directory Opus Explorer replacement investigation

The user requested this reference for SHELL-01; this is investigation, not S8
implementation or a change to live defaults. Inherited Agent.cs currently moves
new CabinetWClass windows off screen, changes opacity, polls Shell registration
and selected items every 50 ms, then closes Explorer and hands the location to
Pathweft. Selection and focus also use elapsed-time heuristics. This confirms the
underlying lifecycle problem behind the user's concern; it is not a native
launch-boundary default-handler contract.

GPSoftware's developer explicitly identifies a native ShellExecuteHook as part of
Opus's replacement mechanism in a
[2024 support reply](https://resource.dopus.com/t/win11-cant-start-dopus-123synccloud-123cloudstorage/52311/7).
Its developers also document separate coverage of ShellExecute explore requests
and SHOpenFolderAndSelectItems, tested from both 32-bit and 64-bit callers:
[developer diagnostic discussion](https://resource.dopus.com/t/visual-studio-open-folder-in-file-explorer/15274).
Read-only local inspection found Opus version metadata 13.23.0.0 and the cited
CLSID registered to dopuslib.dll with ThreadingModel Both, plus its ShellExecuteHooks
entry. Registration alone does not prove that replacement is currently enabled
or disclose how its selection payload is conveyed. No Opus setting was changed
and no binary was executed. The installed executable's Authenticode check does
not validate, so it is not a qualified signed reference for subsequent runtime
adoption; establish an independently verified exact reference before that investigation.

The replication target is equivalent native folder/reveal routing and explicit
coverage, not a claim that every application invocation is intercepted. A default
folder verb alone does not establish folder-plus-selection handling. Retain
selection, Unicode paths, caller architecture, cold/warm IPC, lifecycle and actual
prior registration restoration as acceptance boundaries. Do not copy a legacy
registration recipe without qualifying it on the target Windows build.
GPSoftware also explains that explicit explorer.exe CreateProcess calls can
bypass its replacement:
[documented limit](https://resource.dopus.com/t/free-download-manager-opens-explorer-instead-of-opus/24963).
Common file dialogs and unsupported Shell virtual locations remain separate
contracts. S6's direct StartAllBack routing can reuse the application boundary;
S8 must replace the inherited timed window takeover and verify broader coverage.

Prioritize previews and modest result/action improvements after the required
native search works. A broad Start-menu/taskbar rewrite, global recoloring, a
second result renderer, or another generalized plugin system has no demonstrated
need here. Taskbar transfer progress is another possible later integration, but
first verify how StartAllBack renders the standard Windows taskbar progress API;
it may need only a Pathweft-side call rather than a StartAllBack hook.

## Required S5 sequence

1. Identify actual installed/official TeraCopy artifact and configuration; record
   version, origin, signature/hash and preserve its installation.
2. Read installed REA/storage/gate guidance; recover matching task-owned evidence
   where available. Submit one gated workflow and retain the original session.
3. Map requested behavior shallowly, then recover necessary copy, scheduling,
   verification, conflicts and interruption dependencies bottom-up. Work in
   bounded coherent behaviors rather than whole-program decompilation.
4. Corroborate static findings with controlled disposable-file observations when
   execution is authorized. Separate observations, inference and unknowns.
5. Produce the finite TRANSFER-02 adoption table. Design-critical unknowns block
   dependent changes; upstream release notes cannot replace this work.
6. Reconstruct/integrate required behaviors through the shared queue/callers;
   verify data preservation before comparisons. Reconcile all TRANSFER criteria.

This sequence belongs only to S5, after S4U; it does not authorize later stages.

## Historical reconciliation ledger

The rows below preserve earlier acceptance evidence. Current statuses and the
remaining execution order are in the opening checkpoint and stage map; the
historical ACTIVE/S8-first wording below does not resume work or supersede them.

Prior post-v1.1.1 correction: S8 COMPLETE; WIDGET-01/02 and CORE-03 cover the
compact search popup and full restore-action label plus v1.1.2 delivery. Historical S8 closure row below
describes v1.1.0 only. S9 NOT STARTED; MENU-01..02 remain unimplemented, with no
tracked deferral assigned to the current S8 correction.

| Stage | Satisfied product criteria | Remaining | Dependency / blocker state | Tracked deferrals |
| --- | --- | --- | --- | --- |
| S1 | All assigned S1 criteria: CORE-01 identity/side-by-side/handoff; CORE-02 navigation/tabs/keyboard/large listing/copy, routed drop, physical source -> OLE -> destination transfer, actual OS clipboard copy/paste, independent process readback and prior-text restoration; CORE-03 rendered controls/settings; SEARCH-01..04 real index/paging/sort/cancellation/coverage/virtual origins; applicable LIFE-01/DELIVERY-03. See [evidence](verification/2026-10-28-s1.md). | None within S1 | None | None |
| S2 | All assigned WIDGET-01..03 and affected CORE-02/03, LIFE-01/DELIVERY-03: complete real query/handoff/reveal/file-action workflow; selected hotkey mode and native input before/after real Explorer restart; original Explorer location restored and Everything processes preserved; actual 96/144-DPI transitions; inspected 100%/150% text layouts; final hidden workflow recorded zero foreground events; Debug/Release builds and source self-test passed. See [evidence](verification/2026-10-29-s2.md). | None within S2 | None | None |
| S3 | All PREVIEW-01..05 and affected CORE-03/LIFE-01/DELIVERY-03: eight internal modules, actual decoding/paging, all active toggles and separate-process persistence; independent widget/Space/side selection; malformed/large/unsupported/inert inputs; actual file release; F3D real model/camera/native teardown and unchanged original; complete final QuickLook-absent run and verified restoration, zero foreground events; Debug/Release builds and Release source self-test. See [evidence](verification/2026-10-29-s3.md). | None within S3 | None | None |
| S4 | All ARCHIVE-01..05 and affected criteria: final integrated PID32156, actual native ZIP/7z/TAR/CAB/RAR5, normal archive-file handling, real clipboard/conflicts/rename/copy/cut/paste/Compress/Extract, cancellation/concurrency and D/E source-volume reservation, actual viewer/consumer release, read-only/encrypted/unsafe states, inspected 100%/150% layouts, zero foreground events and independent clipboard restoration; Debug/Release, archive contracts and updated source self-test pass. See [S4 evidence](verification/2026-10-29-s4.md). | None within S4 | None | None |
| S5 | TRANSFER-01..07 and affected caller/CORE/LIFE criteria; final native/Release/FAT32 evidence and finite findings reconciliation | None within S5 | COMPLETE; no blocker | None |
| S6 | Matching isolated Windows/Shell modules; current StartAllBack 3.9.28; native query/view trace and Programs/Settings groups with WSearch stopped; program launch and See more results URI dispatch observed on 3.9.28; earlier program/Settings launches on 3.9.25; no complete SAB criterion yet | SAB-01..06, including file-provider/cancellation ownership, remaining provider conditions, compact Everything groups/full-results handoff and direct folder routing | BLOCKED by the user's explicit S8-first priority. Investigation is retained; Sandbox was shut down. Native ABI/ownership and remaining service/indexing comparisons are unresolved when this stage resumes. Host configuration is unchanged. | None |
| S7 | None | EVERYWHERE-01..05 | S6 prerequisite not complete. File-surface, indexing-scope and Outlook compatibility inventory remains unresolved; no live scope changes during S6. | None |
| S8 | PREVIEW-13/14 camera/burst/zero implicit draws, gestures, previews, frame ownership, actual package/retrieved workflows, normal1.1.10 release, installed hashes/main identity, user confirmation and exact cleanup pass. | None within S8 | COMPLETE; no blocker. Current external Win+E view preserved without fresh readiness claim. S6/S7/S9/S11 runtime work remains outside this release. | None |

S1 and S2 are COMPLETE. The user confirmed normal unlock; real physical drag and
clipboard checks subsequently passed. A separate STA process read the Windows
file list/copy effect, paste delivered matching contents through the existing
queue, and an independent post-exit read confirmed prior-text restoration.
S2 passed following the user's next-stage request. S3 passed after the next
2026-10-29 request and its user-added F3D prototype. S4 is COMPLETE following the
user's instruction to continue with the next stage after the search-plan update.
S4R and S4U are also COMPLETE. S5 is COMPLETE under the extended goal;
S6 was ACTIVE after the user-controlled reboot, establishing isolated runtime
contract evidence. The later explicit core-first instruction parked S6 as BLOCKED
and activated S8; S7 remains NOT STARTED. S8 subsequently closed with the verified
v1.1.0 release and actual host installation on 2026-10-31. This completes the
authorized core delivery, not the unfinished S6/S7 program requirements.
S1-S4 have no remaining blocker or tracked deferral. Installer/update/
uninstall and packaged integration retain their explicitly assigned S8 boundary.

Source review found one SDK dispatcher/queue owner and independent pane query
generations, with no new timeout-driven search path or external helper product.
At S1 closure, clipboard operations used the already-referenced WinForms API after
an isolated .NET 8 WPF flush/read failure was reproduced; this adds no fallback,
retry mechanism, package or competing clipboard owner. The finite Debug harness
waits for the actual source OLE loop to return. No required consolidation was
identified at S1 closure. All assigned S1 criteria are reconciled with actual
evidence; unchanged real-search/rendered/side-by-side evidence remains applicable.
The development branch is a completed S1 source deliverable, not a product release.

At S2 closure, one SDK owner, one settings owner and one Ferry queue still serve
all callers. Separate widget state and an immutable handoff request avoid shared
query/selection ownership; no required consolidation was found. The selected
supported mode on Windows build 26200 is explicitly reported hotkey mode because
safe taskbar space was not measurable. An attached search box is not claimed as
runtime-verified on this shell. Native shortcut/focus/query and real Explorer
recovery passed; later text-layout and Debug-only hidden-presentation corrections
did not change that native host/input path at the verified default text scale.
The final complete hidden run verified the current source, layouts, actions and
mixed-DPI notifications together with no foreground events.

S2 scratch `D:\Temp\pathweft-s2-native` used the native/small-file I/O storage
exception. All owned processes exited and required final-package comparison evidence was
retained under ignored project evidence storage before cleanup. Transaction
`30901f2e0f6fbb6ab9035fb1ee0bcc91` inspected all 4,660 frozen members and removed
4,659 ordinary candidates (297,611,120 file bytes). Its sole excluded self-test
junction was separately reviewed as an exact leaf in transaction
`6a985393cca3be50b0fc2eb452c3253e` and removed without traversing the target.
Both transactions are applied; the scratch root is independently absent.
These are helper-reported deleted file bytes, not measured free-space growth.

During implementation, update this ledger at meaningful integrated-feature/stage
checkpoints. Record concrete evidence and exact blockers/deferrals. At closure,
assess actual debt within the changed scope without inventing infrastructure or
consolidation stages. No intermediate product publication; final delivery is S8.

The 2026-10-29 archive-stage addition shifted REA transfers from S4 to S5 and final
delivery from S5 to S6. The subsequent StartAllBack and all-Everything migration
requests added current S6/S7 and shifted final delivery to S8. Earlier dated
verification documents retain their original stage labels; the current
requirement/stage ownership above is authoritative.

At S3 closure, one settings owner and per-surface generation/lifecycle host serve
the fixed eight-module inventory; F3D's queue exists for actual OpenGL thread
affinity. No duplicate action owner, dynamic plugin infrastructure or required
consolidation was identified. The final real workflow passed with QuickLook
absent and restored its configuration unchanged. See S3 evidence for the bounded
prototype/codec limits and diagnostic corrections; no acceptance was weakened.

S3 scratch `D:\Temp\pathweft-s3-native` used the native/build I/O exception.
Required private evidence was retained for final packaging comparison before cleanup. Transaction
`a9ce1f29c4b59e39ce0bfa27f3176eed` inspected all 8,286 frozen members and removed
8,285 ordinary candidates (1,055,048,193 helper-reported file bytes). The sole
excluded self-test junction was independently reviewed and removed as an exact
leaf in transaction `806a28e9dfd03055c51e58306c1f7115`, without traversing its
target. Both transactions are applied; independent readback confirms the scratch
root is absent. Persistent pinned build dependencies remain ongoing consumers.

## S3 execution and design contract

1. Port the pinned QuickLook viewer contract, context/lifecycle and selected
   viewer source into fixed, built-in modules. Keep a per-surface generation and
   cancellation owner; initialize only the selected enabled module. Use a stable
   documented priority for Markdown versus text and all other overlaps.
2. Integrate text/code, native Markdown, image, PDF and archive listing; preserve
   media/audio and font previews as selectable modules using existing renderers.
   Record exact formats, dependency/source pins, limits and applicable GPL source
   materials. Replace standalone QuickLook dispatch and unsafe shell-preview
   fallback in the governed preview path; these cannot bypass disabled modules.
3. Reuse the existing side preview and Space window; add widget Preview/Space
   through the same host. Changes of selection/settings/visibility cancel obsolete
   work and release content/resources. Use actual completion for loads/cleanup;
   retain display-only playback position updates where needed, not settling timers.
4. Put module toggles in the existing Settings window using its dark cards, Segoe
   UI and blue accent. Preview window defaults to 1000x720 DIP; side pane retains
   its 200-DIP minimum; controls wrap/scroll at narrow widths and 100%/150% text.
   Native Markdown is read-only; no embedded HTML, scripts, macro handlers or
   automatic link/network navigation. Inspect real WPF renders at these sizes.
   Huashu is reference guidance within the established File Labs design system.
5. Verify complete selected-file -> preview workflows from Space, side pane and
   widget with standalone QuickLook absent. Exercise persisted toggles/restart,
   active-disable, priority, rapid changes, malformed/large/unsupported inputs,
   playback release and post-close rename/delete. Reuse hidden trial presentation,
   collect readiness/rendered evidence, reconcile, clean scratch and commit/push.
   S3 does not publish an intermediate product release or begin S4.
6. User addition on 2026-10-29: PREVIEW-05 includes an opt-in F3D-backed GLB
   prototype, using source/API inspection and a real user-selected model held
   read-only. Pin the F3D source/native dependency; integrate camera controls,
   settings and actual resource cleanup into the same host. Generic source/UI
   diagnostics leave installed QuickLook untouched; its absence is a separate
   final dependency verification boundary.

## S2 execution and design contract

1. Reuse a separate PaneView in the widget with the shared SDK owner. Route
   open/reveal/copy/move through the existing application actions and Ferry queue;
   hand query, explicit scope and sort into a main pane without shared selections.
2. Adapt the pinned donor's toolbar/search focus handling, native taskbar-child
   attachment and UIA layout measurement. Own hotkey, Explorer TaskbarCreated,
   display/DPI and WinEvent subscriptions without timer-driven retries. Default
   integration is off. Report hotkey mode when attachment or safe space is absent.
3. Add controls to the existing settings window; preserve the existing blue accent,
   dark WPF surfaces and Segoe UI typography. Taskbar box: 120-240 DIP wide, no
   overlap with measured shell buttons/tray. Popup: 680x520 DIP, minimum 560x380,
   constrained to the active monitor work area. Inspect 100%/150% text scale,
   increasing popup bounds with the text setting (1020x780 DIP at 150%) so the
   result list retains usable space rather than clipping below fixed controls.
   keyboard focus, scrolling, coverage and action reachability in rendered evidence.
   User clarification: use Huashu design as a reference and align EverythingToolbar
   components with the File Labs theme. Keep results/name and query foremost,
   transfer destination/actions together, and reuse the existing typography,
   brushes and controls. No separate donor-product theme. Hidden trials are the
   default to avoid disrupting current activity; native focus/shell claims need
   their own real boundary verification. Per-monitor-v2 awareness is declared in
   the app manifest so monitor transitions can produce actual DPI notifications.
4. Verify complete real widget query -> handoff/reveal -> file actions/queue,
   independent pane/widget state, opt-in persistence/disable, native shell lifecycle
   and display changes. Reconcile every S2 criterion, preserve private evidence,
   clean scratch, commit/push/read back. No S3 work or intermediate release.
