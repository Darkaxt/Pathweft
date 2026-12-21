# Pathweft specification

Version 1.217 - 2026-12-21. Owner: Darkaxt.

### The BS1 cooler, firmware updates, the cooling-benefit test, quick controls and refactoring (S228)

GitHub issues 66 (its last parts: the BS1 cooler, firmware updates, the cooling-benefit test and the noise profile), 181 (quick controls), and the refactoring issues 118, 150, 151, 164-166 and 202. Owner (2026-12-21): "Implement the next deliverable when possible"; on release size: "you are really pushing very small improvements lately"; then "go ahead". Spec 1.217 adds THERM-53 (the BS1 cooler), THERM-54 (firmware updates), THERM-55 (the cooling-benefit test) and THERM-56 (the fan noise profile) in docs/THERMALS-COOLER.md, and QUICK-01 and MAINT-111 below. New options ship off. With this stage issue 66 is complete.

| ID | Required behavior and acceptance |
| --- | --- |
| QUICK-01 | The quick controls panel (GitHub issue 181; owner, 2026-12-20: "Add to the feature plan to create a layout like [Windows quick settings] with the extended toggles that we are collecting from THRM and Lenovo Legion Toolkit (and any other that may make sense)"). A compact panel laid out like Windows 11 quick settings, in Pathweft's look (theme, accent, Mica): a grid of tiles three per row (icon, label underneath; a tile toggles, a tile with a chevron opens its choices in place, like the Wi-Fi tile), further pages with page dots when the tiles do not fit, an edit mode to choose, hide and order tiles (kept in Settings), sliders below the tiles, and a footer with live readings (cooler RPM, CPU and GPU temperature, battery when present) and a settings button that opens Settings, Thermals. It opens from the thermals tray icon and the taskbar readout (the current flyout gets a button for it) and from an optional global hotkey (off by default, set in Settings). Tiles, shown only when their hardware or feature is present: cooler automatic control, cooler mode (chevron: Fan curve, Gear, Fixed speed; and the profile or gear), Smart start/stop, lights (chevron: the light modes), RTSS overlay, laptop fans follow the cooler; Pathweft's taskbar readout, thermal alerts, Control D protection and firewall Protect. Sliders: the cooler's fixed speed or gear level. The Lenovo tiles (power mode, GPU mode, overdrive, battery modes, locks, keyboard backlight) come with the Lenovo controls of issue 62. Every tile uses the existing paths (cooler_set through the hardware service, the existing Settings keys and Control D and firewall actions with their existing confirmations); a tile whose feature another tool owns (THRM running) shows as unavailable; nothing changes state by opening the panel. Acceptance (thermals scenario, fake cooler, test profile): tiles shown or hidden by capability, a toggle sends exactly one request and shows the read-back state, the chevron lists the choices, edit mode order persists, the footer updates, a THRM-owned cooler shows unavailable, and the hotkey is not registered while off. |
| MAINT-111 | The refactoring batch (GitHub issues 118, 150, 151, 164, 165, 166 and 202, and the check asked for in issue 201's comment). No user-visible change. 118: the packaged Back checks press the shared caption Back action, not a private path. 150: pane navigation and view handling move out of PaneView into their own partial files. 151: launch routing and appearance move out of MainWindow. 164: completed stages move from docs/IMPLEMENTATION-PLAN.md to an archive file, the active ledger keeps the open stages and the last releases. 165: the specification's revision history moves to its own file; docs/SPECIFICATION.md keeps the current requirements. 166: docs/releases notes split by version range while the embedded What's new keeps its history. 202: the stale-timestamp sensor recovery branch can be exercised by the Release service (a fixture hook, not #if DEBUG). 201: after Clear initialization latch, setting the gear light to its current value sends 0x48. Acceptance: the packaged checks, the thermals and maintenance-packages scenarios pass unchanged in count or larger; each issue is closed by its commit. |

### Cooler maintenance, sensor recovery and the debug console (S227)

GitHub issue 66 (its maintenance and diagnostics parts). Owner (2026-12-15): "THRM is open source, there is no reason our replica should not be mimicking all the logic". Owner (2026-12-21): "Implement the next deliverable when possible". Spec 1.216 adds THERM-50 (the controller's maintenance commands: initialize, clear the initialization latch, factory re-initialize, with Pathweft's settings replayed), THERM-51 (testing and recovering the temperature source) and THERM-52 (debug mode: verbose logging, the decoded frame history and the debug console), in docs/THERMALS-COOLER.md. The rest of issue 66 (the BS1 cooler, firmware updates, the cooling-benefit test) follows in later stages.

### The RTSS fan overlay and accent-colour light swatches (S226)

GitHub issue 67 (its RTSS overlay part) and issue 171. Owner (2026-12-18), on the cooler LEDs following Windows' accent colour: "The wiring should like be a color selector instead of a harcoded color, so that when I click on the color pickers, I get that option." Spec 1.215 adds THERM-48 (the RTSS on-screen display of the cooler fan) and THERM-49 (Windows accent colour per light swatch, with a flash-write budget because every custom light upload is saved to the cooler's flash), in docs/THERMALS-COOLER.md. The release also carries three fixes: Control D filter names in full (owner, 2026-12-19: "Filter: Nrd" => "Filter: New Registered Domains"), files dropped on a tab go into its folder, and archive working copies handed to other apps are released automatically.

### The light editor, power hints, the connection guide and Keep settings (S225)

GitHub issue 67 (the cooler UI; its light editor, MCP bands and gear speeds, power-limit hints, connection recovery guide and keep-config parts). Owner (2026-12-18): "Focus on finishing all the cooler related issues and jump into the refactoring issue". Owner (2026-12-18), on Smart start/stop's dropdown with Off, At once and Delayed: "The UI controls are now clearer but still suboptimal", with the Alerts switches as the model (toggle + dropdown). Spec 1.214 adds THERM-45, THERM-46 and THERM-47 (docs/THERMALS.md). The release also carries the size splits of audit issues 122 and 143-147 (Help topics, Windows apps, the Start menu window, the Cooling tab, the cooler control and the thermals host), which change no behaviour.

### Cooling tab curves and gears, the Maintenance order, network service memory (S224)

GitHub issue 67 (the cooler UI; its curve management, learned numbers, gear speeds and fixed-speed warning part). Owner (2026-12-17), on the Maintenance cards: "Consider swapping the Maintenace widgets so that they appear as" the order Windows Update, Windows apps, Cleanup, Startup, Services, Windows tweaks, Security check. The network service's memory growth found on the owner's PC is bounded by NET-75. Spec 1.213 adds MAINT-110, NET-75 and THERM-44 (docs/THERMALS.md).

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-110 | Maintenance's cards are in the order Windows Update, Windows apps, Cleanup, Startup, Services, Windows tweaks, Security check; Cleanup stays the card selected when Maintenance opens. Acceptance (packaged checks): the card order follows this list and the Windows Update checks find their card first. |

### THRM parity: learning inertia, the tray, Fn+Q and hotkeys (S223)

GitHub issues 88 (learning follows the cooler's thermal inertia), 67 (the cooler UI; its tray part) and 66 (cooler features; its Lenovo Fn+Q takeover and hotkeys part). Owner: "THRM is open source, there is no reason our replica should not be mimicking all the logic"; new options ship off. Spec 1.212 adds THERM-40, THERM-41, THERM-42 and THERM-43 (docs/THERMALS.md). The rest of issues 66 and 67 stays open for later stages.

### Programs update by themselves, and the drive order (S222)

GitHub issue 125 (a UniGetUI replacement requirement, superseding the earlier manual-only rule): routine program upgrades must not need opening Maintenance, reviewing a list or clicking Update selected; the owner manages fork exceptions, not routine updates. Owner (2026-12-17): "Shouldn't the internal drives appear together on top of the external ones? Proceed with the next issue". Spec 1.211 adds MAINT-109 and THERM-39 (docs/THERMALS.md) and revises MAINT-60's "nothing updates by itself".

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-109 | Programs update by themselves (issue 125). A background check in the app process, independent of Windows apps being open, runs about 10 minutes after start and then every 6 hours (the last check time is kept across restarts), at most one at a time, its listing bounded to 30 minutes. It covers the program managers WinGet, Scoop, Chocolatey, Cargo and .NET tools (pip, npm and PowerShell modules are libraries and stay manual) and only Ready, enabled managers. It drops forks, ignored, skipped and paused updates and natively pinned packages (as Updates does), holds detected forks (added to My forks, as in Windows apps) and entries the manager doesn't identify exactly (a shortened ID, no version), skips packages pinned to a version in Options… and ones already in the queue, and doesn't retry an update that failed or reported success for the same version within a day. A fork list that can't be read holds every automatic update with the reason. The rest go on the app's one package queue (shared by all Windows apps views and the automatic updates, so operations never run side by side) as unattended updates: each waits for its app to close; the queue's start check and the elevated worker recheck forks and ignores; an update needing administrator rights runs only in an administrator session that runs or starts silently through the registered task, and otherwise waits for the next check (state "Waiting for administrator access", no permission prompt ever); a manager saying an unattended update needs administrator rights is run once more in the session. The result of each (queued, updated, held, waiting, failed, skipped) is kept in packages-auto.json in the profile; the filter pane's "Update programs automatically" (on by default) turns it off and shows the last check's counts; failures, holds and waits show in the banner under "Automatic updates". Acceptance (maintenance-packages scenario, fixture runner, stand-in session and apps): one check without the panel queues WinGet and Chocolatey updates and no npm, pip or PowerShell module, fork or natively pinned package; without a session they wait with no elevated run and are listed as exceptions; after a restart with the session each runs once, and the next check doesn't repeat them; an update marked a fork after it was queued waits for its app, is held at start and never runs; turned off, the line says so. No live upgrade is part of verification. |

### The USB drive temperature on one more bridge (S221)

Owner (2026-12-17, after installing 1.1.249, with a screenshot of Components showing "--°C" for the USB SSD): "still not resolving after the update?". The drive's bridge (0781:55AF) is not in smartmontools' list, which 1.1.249 used as its only list. Spec 1.210 adds THERM-38 (docs/THERMALS.md).

### USB drive temperatures, drive media errors, fork protection and the Control D settings' look (S220)

Owner (2026-12-17): "When is the temperature measurement fix, and the other requests, going to be integrated? You are just focusing on a single tiny improvement at a time". One release carries the USB drive temperature (GitHub issue 127), the media error watch (issue 128), the fork list failing closed (issue 126), the elevated package path hardening (issue 39) and the Control D settings' theming (owner screenshots: a white token field, stock grey choices, Check wrapping to its own line). Spec 1.209 adds THERM-36 and THERM-37 (docs/THERMALS.md), MAINT-107, MAINT-108 and SERVICES-06.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-107 | The fork list fails closed (issue 126). A missing My forks file means no forks. A file that can't be read or parsed (locked, access denied, damaged, empty result) holds every install and update with "Not run: your fork list can't be read (<reason>). Installs and updates wait until it can be read; nothing was changed." at enqueue, at dispatch and inside the elevated worker; uninstalls are unaffected. Windows apps shows the reason in its partial-results banner; My forks, Mark as fork, the fork toggle and automatic fork detection never write while the list can't be read, and the file is never replaced by an empty one. Acceptance: the maintenance-packages scenario covers a missing, locked, access-denied and damaged list, a list turning unreadable after enqueue (held at dispatch), no writes while unreadable (bytes and time unchanged) and the original fork still blocked once readable. |
| MAINT-108 | Elevated package paths (issue 39). As administrator the package worker runs a manager only from a machine-wide install: a program inside the user's folders, or in a file or folder non-administrators can change, is refused with a message saying why (WinGet uses the App Installer package's own program). A fork matched only by its install folder can't block an install from Discover; Help says so and to add the package ID. Discover search and refresh failures show in the partial-results banner. Acceptance: the worker refuses a manager from a fixture user folder and runs nothing; a Discover search failure shows in the banner. |
| SERVICES-06 | Settings → Services → Control D in the settings' look: the token field in the folder routes' field style (fill, edge, corners, accent focus edge) with Save, Remove and Check on its row, and the endpoint and days choices in the settings' choice style. Acceptance: the Control D scenario finds the styles applied and Check on the token's row. |

### The Start menu's menus with pictures and in its colours (S219)

Owner (2026-12-17, with screenshots of Pathweft's file menu, Pathweft's Start menu item menu and StartAllBack's): "The start menu context button is not using any icon yet leaving icon space (I would prefer to have them in, worst case remove the padding). The context menu is also not following the theme as with the native one". Spec 1.208 adds SAB-33. The commands, their conditions and what they run are unchanged; other programs' menu commands are not added (Pathweft has its own Archive and Tools for them).

| ID | Required behavior and acceptance |
| --- | --- |
| SAB-33 | The Start menu's item menu (right-click on a program, pinned, recent, All Programs, the right column) shows a picture beside every command: Windows' UAC shield on Run as administrator, glyphs on Open, Open file location, Pin to / Unpin from Start menu, Remove from this list and Properties. That menu and the power button's menu take the Start menu's colours: the panel's tint behind them (the accent shade when the accent shows on Start), the menu's text colour, and a hover and separators drawn from it. Acceptance: the light-update scenario finds a picture on each of the seven commands with the shield on Run as administrator, and a menu themed from a dark accent skin uses the skin's tint and white text, a light skin black text. |

### Services one at a time (S218)

Owner (2026-12-17): "The Services setting likely need to be rewired again, it already reads like a papyrus dumping everything inside. Likely a subtab system at the top of Services would help". Spec 1.207 adds SERVICES-05.

| ID | Requirement |
| --- | --- |
| SERVICES-05 | Settings → Services shows one service at a time. At the top a segmented pill (the Network view's pill) offers Index, Network, Hardware and Control D, with Refresh beside it; the chosen one is filled and only its section shows below (Index also holds Indexed contents). The page opens on Index; links that open Services for one service (the Network view's checks, Control D) open that tab. The long introduction and the four section headings go, the tab names them. Acceptance: the network scenario sees four tabs, exactly one marked, Refresh visible, only the network monitor shown when Network is chosen, only the hardware service after a click on Hardware and only the index after a click on Index. |

### Smart start/stop as a labelled choice; the sleep steps in the log (S217)

Owner (2026-12-17): the Cooler options dropdown read "Smart start/stop off" ("Shouldn't you have just create the prompt Smart start/stop and a dropdown with off, at once, delayed?"), and the cooler kept running through a hibernate. The hibernate on 2026-12-17 was reached (Windows: target and reached state hibernate) and the hardware service ran its sleep steps with no failure logged, but it logged nothing when a step succeeded. Spec 1.206 adds THERM-35 in [THERMALS.md](THERMALS.md).

### Windows apps opens once during the Maintenance overview (S216)

Owner (2026-12-17, triage filed as issue 124): opening Windows apps left Pathweft unresponsive, painting incorrectly, with the pointer stuttering, and Installed already showed its lists while the footer said Reading Windows state again. A click on Windows apps while the overview was still running asked for a full refresh once the overview finished, although the overview's own last step already loads the category shown, so the Windows apps scan and every package manager ran a second time. Spec 1.205 adds MAINT-106.

### Memory modules and drives show their reading, never their thresholds (S215)

Owner (2026-12-17, relayed by another of his threads): Thermals, Components showed a red 85 °C memory stick, and a USB drive at 90 °C while its enclosure was not even at 40 °C. The memory modules and drives list their thresholds (High Limit, Critical High Limit, Warning, Critical) and the sensor's resolution as temperature sensors, and those were drawn as extra memory sticks or as the drive's temperature. Spec 1.204 revises THERM-23 in [THERMALS.md](THERMALS.md): one reading per memory module and per drive, never a threshold; a drive that reports only its thresholds (a USB bridge that passes nothing else) shows that it has no temperature.

### The Cooling tab without the clutter (S214)

Owner (2026-12-16, with a screenshot of the Cooling tab): "This is starting to look clutered, consider moving some, or many, of the settings to the actual settings window". Spec 1.203 adds THERM-34 in [THERMALS.md](THERMALS.md): the Cooling tab keeps the switch, the mode, Disconnect, the state and the curve, with Cooler settings at the right; the lights, the cooler options, Sensors, Schedules, Share curves, Device information and Import THRM settings move to Settings, Thermals, Cooler. Behaviour is unchanged.

Owner (2026-12-16, to the auditor, GitHub issue 112): "There is no consistency between the placement of `Back to Files` button in Performance and Traffic. Also, the recent folders button/icon is leaking on those panels (and maybe others more), that icon button should probably be replace by an icon for `Back to Files`". Spec 1.203 also revises MONITOR-09, NET-27, NET-35 and THERM-19: the views' own Back to files buttons give way to the window's caption button left of Minimize, which is Back to files (a back arrow, with that tooltip and name) while a view replaces the files (an analysis, the Network view, Thermals, a Maintenance category) and History otherwise (the cards alone included); it goes back as the views' buttons did, keeping the cards, and never opens the history menu there.

### Fan speed history and the cooler event timeline as THRM has them (S213)

Owner (2026-12-15): "THRM is open source, there is no reason our replica should not be mimicking all the logic" (GitHub issue 66, the features, second part). Spec 1.202 adds THERM-33 in [THERMALS.md](THERMALS.md): the cooler's and the laptop fans' speeds kept in the hardware service's history, THRM's event timeline (connect, disconnect, automatic control, curve switches, sleep, resume, service start) shown on the Thermals graph, a Fans measure, recording gaps, drag-to-zoom and each series' peak and average.

### Cooler schedules, share codes, Flydigi Space Station and laptop fan readers as THRM has them (S212)

Owner (2026-12-15): "THRM is open source, there is no reason our replica should not be mimicking all the logic" (GitHub issue 66, the features, first part). Spec 1.201 adds THERM-32 in [THERMALS.md](THERMALS.md): THRM's schedules that switch the fan curve by weekday and time, the B2C1 curve share codes, Flydigi Space Station detection with THRM's compatibility setting, and THRM's Uniwill, ASUS and older Lenovo laptop fan readers with its retry rules.

### Cooler profiles, learning inputs and sensors as THRM has them (S211)

Owner (2026-12-15): "THRM is open source, there is no reason our replica should not be mimicking all the logic" (GitHub issue 65, the control logic, last part). Spec 1.200 adds THERM-31 in [THERMALS.md](THERMALS.md): each fan curve's own target temperature and learning bias, the learning's observed speed and noise weight, THRM's CPU and GPU sensor choices with the sleeping graphics card left unread, the sampling settings, the temperature the curve follows and the sensor error in the status, and the Cooling tab's target choice and Sensors panel. It also switches the light strip on before a colour preset (GitHub issue 82). Issue 65 is complete; issue 66 (features) and 67 (the Cooling tab's editors) follow.

### Cooler lights and device information as THRM has them (S210)

Owner (2026-12-15): "THRM is open source, there is no reason our replica should not be mimicking all the logic" (GitHub issue 65, the control logic, second part). Spec 1.199 adds THERM-30 in [THERMALS.md](THERMALS.md): THRM's light-program cache, the by-temperature light's band switching, the device read and Device information on the Cooling tab. It also sets the laptop fan table's length field (GitHub issue 69). Issue 65's profiles, learning inputs and sensors follow.

### Cooler control logic as THRM does it, first part (S209)

Owner (2026-12-15): "THRM is open source, there is no reason our replica should not be mimicking all the logic" (GitHub issue 65, the control logic). Spec 1.198 adds THERM-29 in [THERMALS.md](THERMALS.md): THRM's gear limits, the cooler's own button, the start-up replay, the reconnect when the cooler is plugged in, and Connect and Disconnect. Issue 65's light programs and device information follow in S210.

### Cooler safety as THRM does it (S208)

Owner (2026-12-15): "I hope you did recycle THRM code and not just create an inferior product" and "THRM is open source, there is no reason our replica should not be mimicking all the logic". The audit of the cooler control against THRM became GitHub issues 64 (safety), 65 (control logic), 66 (features) and 67 (the Cooling tab), in that order. Spec 1.197 adds THERM-28 in [THERMALS.md](THERMALS.md): THRM's link health, readiness, write-failure, gear-verification, settings-replay, stale-reading, sleep, unattended-wake and shutdown rules.

### Laptop fans follow the cooler, Lenovo laptop controls plan (S203)

Owner (2026-12-15) on the laptop's own fans: "I think this is worth implementing, but keeping optional, and probably we could make it proportional to the max speed"; and "we should consider pushing/integrating/importing as well \"Lenovo Legion Toolkit\" since it has a lot of redundancies and bloat features." Spec 1.192 adds THERM-24 in [THERMALS.md](THERMALS.md) and the Lenovo laptop controls plan in [LENOVO.md](LENOVO.md) (issue 62; stages LN1..LN5, each specified before it starts).

### DNS lookups per app, Control D decision details and laptop fans on their parts (S202)

Owner (2026-12-15), asking whether a separate DNS-filter companion on Windows could be retired now that Control D is in Pathweft: "Maybe compare first which features are we missing still". The comparison found three gaps: the app that looked up a blocked name (a blocked name never leads to a connection, so CTRLD-05's hosts never name it), a decision's details and which devices a rule change applies to. Spec 1.191 adds NET-77 and CTRLD-12..14 and revises CTRLD-05. Owner (2026-12-15) on the Components map: "Should we move the CPU & GEPU fans into the respective components in the graph?"; THERM-23 is revised in [THERMALS.md](THERMALS.md).

| ID | Required behavior and acceptance |
| --- | --- |
| NET-77 | The network monitor service records every DNS lookup a program makes (Windows' DNS-Client "query completed" event, in the calling process), failed ones included: per minute, app, name, record type and outcome (Answered, 0.0.0.0 answer, No address, No such name, Refused, Timed out, Failed), with a count and the first and last second, in the same database as the traffic, kept as long as the per-host history and within its size cap. A lookup of a process the monitor does not know at that time counts under Unknown; no pid is attributed across a reuse. The pipe's `lookups` operation returns them grouped per app, name and type (count, failed count, first, last, latest outcome) or, with `detail`, per minute for given names; `apps` resolves apps seen only through their lookups. The Traffic Monitor's view pill gets a fourth view, Lookups: a list of App, Domain (with its record type), Lookups, Failed, First seen, Last seen and Latest outcome (its tooltip says what the outcome means) for the shown range and app. Accepted when the service's tests cover the recording, outcomes, pid reuse, store and operation, and with the fake network service the Lookups view lists an app's answered, 0.0.0.0 and failed lookups, including an app with lookups only. |
| CTRLD-05 (revised) | A decision's App is, in order: Another device for an endpoint other than the main one; the apps that connected to the name (CTRLD-05); the app that looked the name up (CTRLD-12); "Not seen by the network monitor" otherwise ("Network monitor not answering" when its pipe does not answer). |
| CTRLD-12 | A main-endpoint decision whose name no app connected to is matched to the network monitor's lookups (NET-77) of the same name and record type within 5 seconds of the decision: one app shows "<app> · looked up"; several show "Unknown: looked up by <apps>". Accepted when, with the fake services, a blocked name one app looked up names that app, a name two apps looked up stays unknown with both names, and a name looked up only with another record type stays not seen. |
| CTRLD-13 | Hovering a decision's reason shows its details: "Trigger: <trigger>", "Rule, filter or service: <identifier>" and "Category: <category>" (the category from the loaded policy's services and filters), each "unavailable" when Control D gives none. Accepted when a filter's decision shows its trigger and filter and a decision without one shows unavailable. |
| CTRLD-14 | A decision's menu and a policy switch's menu start with a disabled line naming which devices the change applies to: "Applies to <devices> (profile <name>)", or "Applies to the device's profile and every device using it" before the profile is known. The click remains the confirmation (no dialog). Accepted when both menus' first line starts with "Applies to" and the policy's names its profile. |
| THERM-23 (revised) | A Lenovo laptop's CPU fan is drawn on the CPU block and its GPU fan on the GPU block of the Components map, each with its speed and percent of its top speed and its name on hover; the Fans section keeps the cooler and the board's other fans. Accepted with fixture fans: the CPU and GPU fans lie inside their parts, clear of the cores and the GPU memory, and the Fans section shows only the other fans, centred. |

Help (Network: the Lookups view; Control D: looked-up apps, the reason's details, Applies to; Thermals: fans on their parts), `whatsnew.txt` top entry `## 1.1.231 | 2026-12-15 | DNS lookups per app`, release notes `docs/releases/1.1.231.md` and plan S202 row cover them. S202, 1.1.231.

### Thermals: the hardware service and the taskbar-thermals replacement (S194)

Owner (2026-12-14, issue 60): "The end goal with be to have taskbar thermals be another feature similar to the startallback replacement (one less program running)." and "The end goal of Pathweft is to make like PowerToys, to have a single manager instead of 20 different unoptimized tools each one with their own polling and resource requirements." Spec 1.183 adds THERM-01..THERM-13, whose authority is [THERMALS.md](THERMALS.md) (architecture, the hardware service's pipe protocol, the requirements and the taskbar-thermals parity checklist). Stage TH1 (S194) covers THERM-01..13; TH2 (THRM's cooling in the hardware service, the Cooling page and the cooler MCP tools) follows.

Owner (2026-12-14) on the Control D Policy view with All devices: "I can only select one policy? which is likely the one linked to my main device, despite having the dropdown selecting all devices?" CTRLD-06 is revised: the Policy view picks a profile, not a device; a profile picker lists every profile the account's endpoints use, each with the devices using it, the main endpoint's profile first, and hides with one profile; the device picker hides in the Policy view.

### One set of time windows, 3 hours by default (S193)

Owner (2026-12-14): "for the next release consider expanding the ControlD time window settings, and unifiying the values accross most time window selectors. I would like the 3 hours one to be the default sensible value." Spec 1.182 adds MONITOR-46 and CTRLD-11; NET-34's 24 Hours default and the Performance pages' MONITOR-36 last-hour default give way to 3 hours.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-46 | The Traffic Monitor's, Control D's and the Performance pages' range pickers offer one list of windows: 5 minutes, 15 minutes, 1 hour, 3 hours, 8 hours, 24 hours, 7 days, 30 days and 12 months, each up to what its history keeps (the Traffic Monitor all of them; Control D up to the days kept in Settings, Control D; the Performance pages up to the saved history retention), and each opens on 3 hours. A picker keeps its window when the kept days change while that window is still offered, else it shows 3 hours, or the longest offered when 3 hours is not. On the Traffic Monitor 5 minutes stays the live view and 15 minutes reads 5-second buckets and reloads every 5 seconds. Accepted when the Traffic Monitor opens on 3 hours with every window listed, Control D opens on 3 hours with the windows up to 24 hours when one day is kept, the Performance list runs from 5 minutes up to its retention, 15 minutes asks the network service for usage totals and 5-second series buckets, and a fresh picker opens on 3 hours, keeps a still-offered window and falls back to the longest. |
| CTRLD-11 | When a Control D range holds more decisions than the list loads (the newest 5,000), the graph counts every decision of the range from the store in 600 equal parts (the decision pill filtering them), so it covers the whole range; the status shows the range's total with "(list: newest 5,000)", and the hover card's domains come from the listed rows. With a search, the graph follows the listed rows. Accepted when, with the list limited to 1,000, 24 hours of 2,509 stored decisions graphs 2,509 with 1,000 listed and the status "2,509 decisions (list: newest 1,000)", and the Blocked pill graphs the 2 blocked ones. |

### The Control D policy, explorer and map (S186)

Owner (2026-12-14): "lets, focus on the value: features and robustness". Spec 1.181 revises CTRLD-06 to what S186 delivers: the Control D tab gets a Log, Explorer, Map and Policy switch beside the decision pill (in the Traffic Monitor's graph, columns and map pill style); the Explorer groups the shown decisions by domain, reason, app, country or device and exports them as CSV; the Map puts the answers' countries on the world map with a country list (Control D's log carries no network or ASN, so the earlier "network list" is dropped); the Policy view lists the profile's Filters (with their levels), Control D's whole Services catalog, the Options (switches and values) and the Rules (on and off too), each state as Protect's pill, applied at once with a read-back like CTRLD-09 instead of a review window (Edit rule… keeps its review). Pathweft-indexd's protocol addition IS13 (freed shared-name bytes in the status) ships in the same release.


### The Control D graph in the Traffic Monitor's style (S192)

Owner (2026-12-14): "The same way we have the Traffic Monitor tab graph with up and down remarks, can we not use the same style for the one in ControlD? The current bar graph is not consistent with anything before itself". Spec 1.180 revises CTRLD-04: the graph draws each decision as an overlaid soft area like the Traffic Monitor's download and upload, shows the hovered slice's time and counts at the top centre with the slice's busiest domains beside it, and narrows to a dragged window. The search box's hint is shortened to fit (from S186).

### All devices in the Control D tab (S191)

Owner (2026-12-14): "Consider adding for ControlD a unified view with all the devices at once and an extra column indicating the device instead". Spec 1.179 adds CTRLD-10 and revises CTRLD-02 to CTRLD-05: every endpoint is collected over the kept days, the endpoint picker starts on All devices, and a Device column names each decision's endpoint.

| ID | Required behavior and acceptance |
| --- | --- |
| CTRLD-10 | With more than one endpoint, the Control D tab's endpoint picker lists All devices first, then the endpoints by name, and starts on All devices. All devices lists every endpoint's decisions at once with a Device column after Time naming the endpoint; picking one endpoint shows only its decisions and hides the column. The search also matches the device. Decisions of an endpoint other than the main one (this PC) show "Another device" as the app, because the network monitor only sees this PC. Rule changes from a row use that row's endpoint. Accepted when, against the fake server with two endpoints, the picker reads All devices with both endpoints after it, the list holds both endpoints' decisions with the Device column, another device's row names no app, the search finds a device, and picking one endpoint shows only its rows without the column. |

### Protect's allow rule, Control D pills, widget order (S190)

Owner (2026-12-14), on Protect's In pill of a program Windows Firewall's default blocks: "allow doesn't work", and on the message "Pathweft only adds block rules; allow it in Windows Defender Firewall": "what is this that Pathweft only adds blocks rules and that allow requires using the windows firewall? What BS is that?". On the Control D tab's outlined decision chip and … button: "For the rule allow/block setup, why don't you use a logic like [Protect's In/Out pill]? Actually, why don't you first check which controls are in place before creating new ones that don't follow the preivous design decissions?". And: "Can we also move the ControlD widget to the left of Network Scanner?". Spec 1.178: the block-only limit was Pathweft's own design, not an owner rule; NET-76 removes it, CTRLD-09 reuses Protect's pill, CTRLD-02 is revised for the order.

| ID | Required behavior and acceptance |
| --- | --- |
| NET-76 | Allow adds Pathweft's allow rule. Network view → Protect: Allow on an app's In or Out pill that Windows Firewall's default blocks on the current network (no enabled rule allows the program) removes Pathweft's block if there is one and adds Pathweft's own allow rule `Pathweft Protect a<app> <dir>` (action allow, the app's program, all profiles), which the network service adds through netsh, reads back and keeps with origin `allow:<app>` (`protect_set` with `allow: true`; `block` and `allow` both true is refused). The pill then reads Allowed and its tooltip names the rule. Block removes Pathweft's allow rule before adding the block; Protect's switch never touches allow rules; protect-reset removes them with the other Pathweft rules. A block by another program's rule still wins in Windows Firewall: the pill's menu then adds "Open Windows Defender Firewall" and the result names that rule. No text says Pathweft only adds block rules. `set_firewall_block` (MCP-11) with block false on such a direction does the same after Apply, its review showing "Blocked by the Windows default" → Allowed. Acceptance: the service's unit tests (allow added, read back, listed, replaced by a block, skipped by the switch, removed by reset); `network` scenario with the fake service: a default-blocked pill's Allow sends `allow: true` and reads Allowed with the rule in its tooltip, Block replaces it, the toggle on the blocked pill allows it again, the menu of a pill another rule blocks offers Open Windows Defender Firewall; MCP-11 firewall checks: an allow on a default-blocked direction is Confirmed with the allow rule, a repeat is Nothing to change. |
| CTRLD-09 | The Control D tab's decision is Protect's pill (NET-37, NET-74): a filled rectangle tinted Blocked red, Allowed green, Redirected accent, Failed muted, with a chevron. After a change is read back, the rows for that domain on the profile's devices show the rule now in force (Blocked or Allowed, reason Custom rule (changed in Pathweft)), with the decision Control D logged when the question was asked in the tooltip, for the rest of the session; Remove rule shows the logged decisions again (owner, 2026-12-15: "I switched the decision to Allowed, I can see the Confirmed message but it won't change to Allowed"; S207, 1.1.236). A click opens the row's menu: Allow and Block with the decision checked, Edit rule…, and Remove rule when a custom or folder rule decided; right-click opens the same menu, and the … column is removed. Allow, Block and Remove rule apply at once, as Protect's pills do (the menu choice is the confirmation): Pathweft reads the profile, writes the rule (Block or Allow keep the rule's folder and comment), reads it back and shows the outcome as chips; choosing the current rule sends nothing (Nothing to change); spoofing or redirecting rules are Not applied; a read-only token gives Write token needed; a failed change is never repeated. Edit rule… keeps the CTRLD-07 review window, including the refusal when the rule changed between the review and Apply. Acceptance: `network` scenario against the fake Control D: the menu headers and checks, the columns without the … column, Block and Allow written once without a window and confirmed, Nothing to change, Write token needed, a failed change sent once, Remove rule, a redirect refused, Edit rule… reviewed. |
| CTRLD-02 (revised) | The Control D widget sits left of Network Scanner: Traffic Monitor, Protect, Control D, Network Scanner. Acceptance: with Control D shown, the visible widgets are in that order. |

### Control D and firewall tools on the MCP, network service memory (S189)

Owner (2026-12-13): "Are we wiring MCP for ControlD?" and "I understood this when we were integratin AppControl logic since write tools didn't make much sense, but why forbit using Pathweft for firewall management or ControlD whitelisting?". Spec 1.177: the read-only rule of MCP-01 was Pathweft's own design, not an owner rule; MCP-11 adds write tools that change things only after the owner's Apply in Pathweft's own review window. The network service's memory caps (NET-75) follow the "Network Index service" thread's measurement of the installed service.

| ID | Required behavior and acceptance |
| --- | --- |
| MCP-10 | Control D read tools on the MCP-01 server. `get_controld_status`: Control D on or off, `token_saved` (never the token), `write_token_needed` (Control D refused a change because the token can only read), the account's endpoints (id, name) and the main one, the kept days, the last collection, error, retry and windows still to read, and the span of the collected log. `get_controld_decisions(last_minutes, from, to, endpoint, domain, decision, offset, limit)`: the collected decisions newest first (time, endpoint and its name, domain, query type, decision blocked/allowed/redirected/failed, trigger, value, country, answers, profile), an endpoint by id or name, a domain with its subdomains, paged in the MCP-09 shape, with the gaps whose log could not be read. `get_controld_summary(last_minutes, from, to, endpoint)`: counts per decision and the 20 domains asked most often in each, with gaps. `get_controld_rule(domain, endpoint)`: the domain's custom rule in the profile the endpoint uses (default the main endpoint), read from Control D with the saved token, with the profile, its endpoints and folders. Ranges as the network tools (default 60 minutes, at most 366 days); invalid domains, decisions and endpoints are structured errors. Acceptance: the network scenario runs the tools in a child MCP process on a copy of the fake collection with a test-only credential: status (token saved and absent from every answer), a domain filter with subdomains and paging, the blocked filter, the summary counts and top domains, the rule read and refusals. |
| MCP-11 | Write tools on the MCP-01 server, read-only annotations off and destructive on. `set_controld_rule(domain, action block/allow/remove, endpoint, enabled, folder, comment)` changes a custom rule as CTRLD-07 does from a row (with enabled, folder or comment it is the Edit review, prefilled); `set_firewall_block(app, direction in/out, block)` adds or removes Pathweft's own block for an app and direction as the Protect pills do (NET-19, NET-74; allowing a direction Windows Firewall's default blocks adds Pathweft's allow rule, NET-76), through the network service, which accepts it only from the installed Pathweft; the read tool `get_firewall_blocks` lists Pathweft's own blocks (app, name, direction, rule present), whether Protect is on, folder blocks and the count of migrated rules. Each call shows Pathweft's own review window on the owner's desktop (on top, in the taskbar, Pathweft's look, a chip "Asked by an agent through Pathweft's MCP", the change as now → after chips); nothing changes unless the owner presses Apply. The answer's `state` is Confirmed or Not confirmed (read back after the change, never retried), Not applied (refused, with why), Write token needed, Nothing to change (no window) or Declined (closed, the request cancelled, or no answer within 10 minutes; the window then closes). The Control D token stays in Credential Manager and is never in an answer; spoof and redirect rules, other firewall rules and folder blocks are not changed; never-blocked programs (Windows, Tailscale, Pathweft) and non-program identities are refused before any window. Tests never show the window: a debug-only setting answers it (apply or decline). Acceptance: the network scenario applies a Control D block, an Edit with a folder and comment and a removal (each Confirmed and written once at the fake), declines one (nothing written), repeats one (Nothing to change), refuses an unknown folder; for the firewall applies a block (protect_set sent, Confirmed), declines an allow and repeats a block (nothing sent), refuses a tunnel, an unknown app and an unknown direction; tools/list shows the annotations. |
| NET-75 | The network service's memory stays bounded on a long-running PC: the id caches hold at most 4,000 hosts and names and 1,000 apps, writer sources and image identities; a full cache drops its least recently used entries first, every entry unused for 24 hours is dropped (checked at most every 10 minutes on the writer's timer), and a dropped entry is rebuilt with the same store ids when seen again; every SQLite connection (the writer and each pipe client) keeps at most 512 KiB of page cache instead of SQLite's default 2 MB; the per-second collector maps give back memory once mostly empty (capacity over 4 × entries and 1,024); the process-miss cache starts again when still full after expiry; seconds stamped over a minute ahead of the clock (a clock moved back) are written at the current second with their bytes instead of waiting. Health reports each map's entries (`maps`), SQLite's heap in use and its peak (`sqlite_memory`) and the delivery lag as the maximum over the current hour (`delivery_lag_since`) with the previous hour's (`delivery_lag_previous_hour_ms`); events stamped before a resume from sleep do not count. Acceptance: the service's unit tests (cargo test, including the ahead-of-clock case) pass in the release build of the network service, including the evict-and-return test (same app, host and name ids); the ignored measurement tests record the bytes per cached entry and per connection page cache; the "Network Index service" thread re-measures the installed service. |

### Control D in the Network view (S185-S187)

Owner (2026-12-13): "start working on the ControlD integration. Remember to use a similar design to the Network and Perfomance tabs (even if there are still some minor inconsistencies)." Owner on 1.1.214 (2026-12-13): "I don't get this. Read token? It should be write token as well", "working, but the logic needs improving", and the tab's design "is not "very" consistent with" the CPU page "and even less with" the Traffic Monitor. Control D is a DNS filtering service: every DNS question a device asks is answered, blocked or redirected by the profile its endpoint uses, and Control D keeps an activity log of those decisions. Pathweft shows that log beside its own traffic monitor, rebuilt natively in the Network view's style: a fourth widget in the Network view's bottom strip that is also its tab selector, with the Traffic Monitor's toolbar, range picker, pills, chips and graph. New options ship off (owner, 2026-11: "keep them disabled in the settings").

Rules that apply to every Control D stage:

- The API token is read only from Windows Credential Manager (one generic credential, `Pathweft/ControlD/ReadToken/v1`, holding a Read or a Write token; a Write token also reads, and S187's changes need a Write token there), written only when the owner saves one in Settings, and never put in arguments, files, the settings file, logs, diagnostics, the repository or CI.
- Pathweft changes nothing at Control D except a custom rule the owner applies (S187) and, since spec 1.181, a filter, service or option the owner switches in the Policy view (S186); collection and every other view only read.
- Spec 1.176 (2026-12-13): the owner asked for changes with the Write token next, so S187 comes before S186. S187 changes rules from the log's rows (Block, Allow, Edit rule, Remove rule); switching filters, services and options moves to CTRLD-06 with the Policy view S186 creates.
- Requests go to `api.controld.com` and the account's own analytics host (`<instance>.analytics.controld.com`) over HTTPS, with no redirects followed.
- Queried domains, addresses, device names and account IDs stay on this PC: never in public text, fixtures, issues or diagnostics.
- Tests use a fake Control D server on loopback and never reach the real API.

| ID | Required behavior and acceptance |
| --- | --- |
| CTRLD-01 | Settings, Services card, a Control D section: Show Control D in the Network view (off by default), an API token box (Read or Write; a Write token also reads) with Save and Remove (Credential Manager only, the box is cleared after Save; Save and Check start a collection round at once, and a round that fails unexpectedly shows its error and never stops collection), Check, which reads the account and shows chips for the account's analytics region and endpoint count or the error, the main endpoint picker (the endpoints Control D lists, by name; empty until checked) and how long Pathweft keeps the log (1, 3, 7, 14 or 30 days; 7 by default). Help describes it. Accepted when the fake server's account and endpoints show as chips and picker entries, a saved token is read back from Credential Manager and not found in the settings file, and Remove deletes it. |
| CTRLD-02 | The Network view's bottom strip has a fourth widget, Control D (left of Network Scanner since spec 1.178), in the other widgets' card style, shown only while Control D is on and a token is saved. Its value is the share of questions blocked over the last 24 hours, its line "N of M questions blocked in 24 hours", or "N of M blocked so far · still reading the last 24 hours" while windows of those hours are still to collect, and its foot bar the allowed, blocked and redirected counts (NetworkAllowed, RiskHigh, Accent). It counts every endpoint (spec 1.179). Clicking it opens the Control D tab, marked as the selected widget like the others; the toolbar stays enabled while only the widgets show. Accepted when the widget shows or hides with the setting and the token and its value, line and bar match the fake log. |
| CTRLD-03 | While Control D is on, Pathweft collects the activity log in the background into `controld.db` in the profile folder: every 60 seconds, every endpoint over the kept days (at most the past calendar month the API allows; until spec 1.179 endpoints other than the main one were read over the last 2 hours only), newest first, at most 16 log requests per round. A request that comes back full (1000 rows) is split at its midpoint until it isn't; a one-second window still full is kept as a gap. A window read in full replaces what was stored for it, so a read twice keeps each decision once. Decisions older than the kept days are deleted. Failures (no network, rejected token, rate limit with its retry time) are shown, never retried faster than the next round, and leave stored decisions in place. Accepted when, against the fake server, a full window is split and stored once, a window that stays full is a gap, a second read adds nothing and decisions past the kept days are removed. |
| CTRLD-04 | The Control D tab, laid out like the Traffic Monitor and the CPU page: a toolbar row without captions, the search box over domain, reason, app and device on the left (its hint "Search domain, app or device", the full text in its tooltip), the decision pill (All, Blocked, Allowed, Redirected, with icons) in the middle, the endpoint picker (hidden with one endpoint; All devices first and picked by default, CTRLD-10) and the range picker (5 Minutes, 1 Hour, 24 Hours, 7 Days) on the right. Below it a graph of questions over the range in the Traffic Monitor's style (spec 1.180): each decision's questions per slot as an overlaid soft area in its color (NET-54's curve), the same grid lines and time axis, its scale at the top left and Pause at the top right; hovering draws a dashed line with the slice's time and its Allowed, Blocked and Redirected counts in their colors at the top centre, as the Traffic Monitor's ↓ and ↑, and a card of the slice's five busiest domains beside it; dragging across it narrows the graph, the list and the chips to that window (a Window chip), and double-click, right-click or Escape return to the whole range (newest first, refreshed as the collector stores more while not paused); then the chips; then a list. The same question (endpoint, domain, decision and reason) repeated within 60 seconds is one row with its count (×N) and its record types. The list: Time, Device (only while All devices is picked, CTRLD-10), Domain (with the record type), Decision as a colored chip, Reason (the filter or service by name where the log names it, Custom rule with the rule, Folder rule, Profile default, Rebind protection), App, Country and Answers. The status line shows the last collection, a failure and the gaps in the range. Accepted when the fake log's decisions show with their chips, reasons and counts, the pill and search filter them, the graph's slots add up to the list's questions, hovering a slice shows its counts per decision and its busiest domains, a dragged window narrows the list and the graph and double-click returns, repeats are grouped, the order is toolbar, graph, chips, list, Pause stops and resumes, and a gap is listed. |
| CTRLD-05 | A Control D decision is matched to the app that used the name: the domain is looked up in the network monitor's hosts for the same range (their DNS names), and the apps that connected to it are named in the App column, "Not seen by the network monitor" otherwise; a decision of an endpoint other than the main one shows "Another device" (spec 1.179). Accepted when, with the fake network service, a domain one app connected to shows that app and an unknown one shows the not-seen text. |
| CTRLD-06 | Control D's views (S186, revised in spec 1.181): an icon pill left of the decision pill switches the tab between Log (the graph and list), Explorer, Map and Policy. Explorer: the shown decisions (pill, search, endpoint, range and window apply) grouped by domain, reason, app, country or device (a picker beside the endpoint), each group with its questions, a bar of its allowed, blocked, redirected and failed questions, the share blocked, its domains and when last asked; Export saves the groups as CSV; a double-click opens the Log searched for the group (a country by its exact code). Map: the answers' countries on the Network view's world map (home marked, zoom pill, hover for questions, domains and busiest domains) beside a list of the countries with their questions, decisions and busiest domains; a click on the map selects the country in the list. Policy, for the picked endpoint's profile (the main endpoint under All devices): sections Filters (native and third-party; a filter's levels), Services (Control D's whole catalog by category, the profile's rules first), Options (switches, and values edited inline and set with Enter) and Rules (custom rules with folder and comment); each state is Protect's pill whose menu switches it: a filter's levels or On, and Off; a service's Block, Bypass, its redirect kept, or Off; an option On or Off; a rule's Block, Allow, Off (kept, switched off), Edit rule… (CTRLD-07 review) and Remove rule. Switches apply at once like CTRLD-09: Pathweft reads the item again and refuses when it changed at Control D since it was shown, writes once, reads it back and shows Confirmed, Not confirmed, Not applied, Nothing to change or Write token needed as a chip; nothing is retried. Chips name the profile, the endpoints using it, its default and how much is on; the search filters the section. Accepted against the fake server's profile and log. Revised in spec 1.183: the Policy view picks a profile, not a device; a profile picker lists every profile the account's endpoints use, each with the devices using it, the main endpoint's profile first, and hides with one profile; the device picker hides in the Policy view. |
| CTRLD-07 | Changes from the log (S187): a row's menu (right-click, or the decision pill, CTRLD-09; the … button is removed in spec 1.178) offers Block, Allow (bypass) and Edit rule (block or allow, on or off, folder, comment) for its domain, and Remove rule when a custom rule decided it. Changes need a Write token: after Control D refuses one because the token can only read, the menu says "Write token needed" and its items are off until a token is saved again. Rules that spoof or redirect are not changed by Pathweft. Edit rule is reviewed first (Block, Allow and Remove rule apply at once since spec 1.178, CTRLD-09): Pathweft reads the profile again, shows what will change and which endpoints use the profile, and applies it only on Apply; the result is read back and shown. A change that fails is shown as not confirmed and never repeated on its own. Accepted against the fake server, including a profile changed between review and Apply, which is refused. |
| CTRLD-08 | Help, What's new and the release notes describe each stage's Control D features in the same release. |

### Terminal as administrator from the Start menu, and the Protect pill menu (S184)

Owner (2026-12-13): "I cannot right click terminal in the start menu to start it as admin". The Start menu's item menu offered Run as administrator only for programs that are files; Terminal and the other packaged apps are Shell items, so their menu had only Open.

| ID | Required behavior and acceptance |
| --- | --- |
| SAB-32 | A packaged app in the Start menu (Terminal in the right column, an app under Apps, a pinned or recent one) has Run as administrator in its right-click menu when its own Windows menu has the runas verb; it starts the app elevated through that verb. Apps without it, and other Shell items, don't show it. The verb is looked up when the menu opens, once per app. Help says so. Acceptance: `light-update` finds the verb for Terminal and not for Calculator or a Shell folder, without starting anything. |
| NET-74 | Owner (2026-12-13): "blocking apps doesn't work properly, the dropdown works like a click instead of showing the allow/block options". Network view → Protect: an app's In or Out pill, which has a dropdown arrow, opens a menu with Allow and Block, the current state checked, instead of acting on the click. Block adds Pathweft's block for that direction (also when another rule or Windows' default already blocks it); Allow removes Pathweft's block and one kept from GlassWire; when only Windows' default blocks the app it adds Pathweft's allow rule (NET-76, spec 1.178), and when another program's rule blocks it it names that rule and changes nothing. Choosing the current state changes nothing. An app Pathweft cannot block shows the reason in its menu with both choices disabled. The Firewall Mode list, which had only one entry, is removed; tooltips and Help describe the menu. Acceptance: `network` scenario with the fake service: an Allowed pill's menu shows Allow checked and Block, Block sends the block and the menu then checks Block, Allow removes it, choosing the current state sends nothing, a never-block app's menu shows its reason with both choices disabled, and no Firewall Mode list shows. |

### Fork build tags (S183)

Owner, through the Feishin thread (2026-12-13): an upstream install had replaced his own build of a music player whose installed version was 1.15.1-ba.42; the package manager matched the installed entry with the upstream package and offered its 1.17.0 as an update, and My forks had no entry for it. He asked to consider whether automatic fork detection should catch versions carrying a fork suffix.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-105 | Automatic fork detection (MAINT-67) gains rule C: an offered update whose installed version carries a custom build tag (letters, at least two, after the first `-` or `+`, as in `1.15.1-ba.42`) that the offered version doesn't carry is a fork. Ordinary pre-release, platform and release words (alpha, beta, rc, preview, nightly, x64 and the like), bare build numbers (`+89`) and commit hashes are not tags. It is added to My forks once like the other rules, with the note `Found automatically: the installed version V carries the custom build tag "t", which N doesn't`, and refused by every gate. Help and What's new describe it. Acceptance: `maintenance-packages` flags `1.15.1-ba.42` and `1.107.0+td.89` and not `2.0.0-beta.3`, `3.1.0+89`, `4.0.0-abcdef12`, `6.0.0-rc1` or a tag the update keeps, adds the flagged ones to My forks and refuses their update. |
| MAINT-106 | One click on Windows apps while the Maintenance overview is running loads it once: the overview's last step loads the category shown with the rows the overview read for that category, and the click asks for the package managers' lists only when that load did not bring them (it was cancelled or failed). A refresh asked for by returning to a category, a change of category and Cancel keep working as before. The overview's rows go only to their own category (a click after the overview read the apps but before it finished sizing Cleanup gave Windows apps the rows of the category shown before). Acceptance: `maintenance-packages` holds the overview while Cleanup is sized, clicks Windows apps once after Services was shown, and finds one Windows apps scan, one package-manager pass, the managers' lists loaded and no Services row among the Windows apps rows; it also times merging, filtering and drawing 3,000 synthetic packages on the UI thread and reports the times. |

### Wrong archive passwords (S182)

Owner (2026-12-12, with screenshots of a password-protected archive inside an archive listed as "This folder is empty"): "When the provided password is wrong, it just loads empty instead of rejecting it, and now it won't ask for a valid one." A wrong password was kept for the session, so the prompt never came back; and when the encrypted entry belonged to a nested archive, the check looked at the outermost archive and found nothing to ask.

| ID | Required behavior and acceptance |
| --- | --- |
| ARCHIVE-15 | A read that fails for an encrypted archive's password (encrypted names, or an encrypted entry being extracted, previewed or opened as a nested archive) forgets the password tried and reports it: the password prompt is shown for the archive whose password failed, saying when the last password did not work, and asks until the right one is given or the prompt is cancelled. A cancelled prompt leaves the pane with Password needed (Wrong password after a wrong one) and an Enter password button that asks again, never an empty listing; other unreadable archives show Archive unavailable with Try again. Accepted when, for an archive behind an encrypted entry two levels down, a wrong answer is asked again with the wrong flag and the right one lists it; a cancel shows Password needed with Enter password, which then lists it; and an extraction with a wrong password is reported as wrong, leaves no stored password and asks next time. |

### Graph gaps and the single-adapter picker (S181)

Owner (2026-12-12, with a screenshot of the GPU page over Last 3 hours showing dark vertical stripes in the last hour): "quite a few gaps isn't it?"; then: "Is there any point in having a dropdown item with just one entry (GPU for example), maybe we should just hide the UI element in those cases". The saved history for that range had no interval longer than 26 seconds; the stripes came from the live 1-second samples, where any pause over 5 seconds broke the line even when one plotted step was 18 seconds.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-44 | Live and saved samples break the analysis graph, and are listed as a collection gap in Events, on one rule: a pause longer than 15 seconds or one plotted step (a six-hundredth of the range), whichever is longer. True gaps stay gaps. A GPU process row does not repeat the adapter ID in Details, since the page already shows the adapter. Accepted when, over a 3-hour range, live samples with a 7-second and a 40-second pause give exactly one break and one collection gap, and a GPU row's Details is empty. |
| MONITOR-45 | The GPU adapter picker shows only when there is more than one adapter; with one, the heading names it (GPU · adapter name). Accepted when, on this PC's live samples, the picker's visibility matches more than one adapter and a single adapter is named in the heading. |

### System analysis in real units, the second clutter round (S180)

Owner (2026-12-12, on 1.1.208): "much cleaner"; then, with a screenshot of the RAM window table showing averages such as 2775489331.2: "can we translate the metrics into actual units?". The second round takes the remaining clutter seen in the 1.1.208 captures.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-39 | The analysis table shows Average and Peak in the row's unit: KB/MB/GB for a process's memory on the RAM page, bytes per second for drive rows, a handle count for handle growth, and percent for CPU, GPU and usage rows. Sorting stays numeric. Accepted when the fixture CPU window shows 70% as the busy process's peak, the RAM window shows its 512 MB memory formatted, and an Events spike shows its peak in percent. |
| MONITOR-40 | The table shows only the columns its rows fill: Signal, Started, Handles, Parent and Details are left out when every row is empty there. The time and name columns are named for the table: Peak at and Process over a window, Observed and Process for a moment, Time and Event in Events. Accepted when the fixture window table has exactly Peak at, Process, PID, Average, Peak, Samples and Started, and the events table starts with Signal, Time and Event. |
| MONITOR-41 | After chips, the bar's explanatory note is an info icon carrying the note as its tooltip; a line without chips stays text. The graph draws no how-to line under it; its tooltip says how to pin, zoom and move. Accepted when the fixture window bar has its note behind the icon and the graph tooltip names zoom and right-drag. |
| MONITOR-42 | The Events spike threshold reads "Spikes over" with the value and its unit (% or B/s on the drive page), with no search magnifier. Accepted when Events shows the threshold with the % unit in its own style. |
| MONITOR-43 | In Right now, End process and Handle types appear only once a process is pinned, and the column chooser is the last control of the table bar. Accepted when Right now with nothing pinned shows neither button and the column chooser ends the bar. |

Earlier: version 1.168 - 2026-12-12.

### Analysis pages that follow now, the network layout and boot times in Maintenance (S179)

Owner (2026-12-12, verbatim, with screenshots of Last 3 hours showing one CPU row, Rolling hour showing a minute of graph over a live process list, and App history failing with "App name is required"): "WHe I select "last 3 hours" I don't see any process information in the linked table, not any metrics of the activity during those 3 hours window... Nothing. But when I select "Rolling hour", the graph shows the last hour but the process table just the last second? And why the "last 3 hours" shows an static capture? then those are no longer the last 3 hours one second later. I find the interface a bit unintuitive, to the point that the dropdown is actually a tab selector that offers "unavailable" options?" Then: "I think the network design in much more intuitive and consistent. For example, showing 3 export buttons at the top is a bit too much, there are better ways to implement that information. And the network graph allows selecting any time range while keeping the graph working. What is boot diagnostic supposed to show?" After the proposed redesign: "go ahead with this first round, but the CPU tab is so overloaded that it will likely take a few rounds".

This first round supersedes MONITOR-35's range list (Rolling hour and Selected interval are gone) and the analysis-section drop-down.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-36 | The CPU, RAM, GPU and drive analysis ranges are Last 15 minutes, Last 30 minutes, Last hour (the default), Last 3 hours, Last 8 hours, Last 24 hours, Last 7 days and Last 30 days. The graph always reads the saved history together with the live samples, so it is filled after a restart, and while its end is now it keeps following: it is read again every window/720 seconds (at least 2, at most 60; the Events view at least every 30). Previous, a moved selection or Pause freezes it and the bar says so; Now returns to following. Dragging on the graph or its overview selects a stretch: the table follows the selection, which shows as a chip that clears it, and a selection that ends at now moves along with it. Acceptance: the range list and minutes; a fixture range read twice with a newer sample in between shows the newer sample without any action; Previous freezes and Now follows again. |
| MONITOR-37 | In the Graph view the table lists the processes over the shown window or selection (process, PID, average, peak and when, samples), and the bar above it gives the window's average and peak. A Right now switch on the table bar shows the live process list of the current second with its pin, end process and column actions; clicking a moment shows that moment's processes. A refresh keeps the selected row and the scroll position. Acceptance: on fixture history the table lists the fixture processes with the window's average and peak in the bar; Right now shows the live list; a refresh keeps the selected row. |
| MONITOR-38 | The analysis top bar follows the network view: the process filter at the left of the bar, the Graph, Events and App views as a segmented pill in the middle (the drive page has Graph and Events), the range on the right, one Export menu with CSV, JSON and HTML, and no Refresh button. Events lists usage spikes over the threshold, recorded events, Windows changes and insights in one table. App lists the apps seen in the window and asks to pick one, and the process filter, when set, names the app; picking a row shows its CPU, RAM and GPU charts. No view shows an error for a choice not yet made. Acceptance: the three views in the pill, one Export menu with three formats, App without a name lists fixture apps and picking one shows its charts. |
| MAINT-104 | Maintenance > Startup shows Boot times above its table: one bar per recent Windows start (up to 30, seconds to the desktop, newest on the right), read read-only through the administrator session; the selected start (the newest at first) is described below the bars with its date, seconds to the desktop and to settled, startup apps and what slowed it. Without the administrator session it says so in one line. The performance pages no longer show boot diagnostics; the read-only MCP tool get_boots is unchanged. Acceptance: fixture boots draw their bars and the selected one's description; without boots the one-line state. |

### What caused a spike, in-between ranges and top apps in the traffic graph (S178)

Owner (2026-12-12, verbatim, with a screenshot of the CPU graph over 24 hours whose spike row read only a total and a small share of one process with "sampled; not proof of cause"): "Would it be possible to do in the network graph what we do already in the cpu graph? Showing which process was triggering most of the acitivty at a given time? Also the CPU graph is a bit aggresive, it goes as: 15m. 1h, 24h ... No 30m or 3h 8h... nothing in between? And in the cpu graph when I click on a info bullet, instead of having the network style popup, it just reroutes the process table. With the adition of being quite useless ... ok, I have an spike but I cannot see what caused it."

Cause found in the code and a copy of the owner's history: the saved CPU total is a one-second reading, while process usage was read every 10 seconds as an average, only for processes Pathweft could open, and only the heaviest were kept, so a spike's processes added up to a small part of it.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-33 | Each second the sampler reads every process's CPU time from one system process list (no process is opened, so services and protected processes count) over the same window as the CPU total, and saves with that sample the top five processes using 1% or more, the sum over all processes and the drivers and interrupts share. A spike's description names the top processes of that second and says "measured in the same second"; samples saved earlier keep the snapshot estimate. Acceptance: busy threads in the test process appear under its own process ID in a live sample; shares never exceed the total; a fixture spike names its measured processes and an older one does not. |
| MONITOR-34 | A click on a numbered marker of the analysis graph (or Up or Down on the graph) opens a card (when the button is released over the marker, so the card stays open after the click: owner, 2026-12-15: "clicling on these elements is broken, they show the popup but unless I drag the mouse while it is pressed they will autoclose when releasing it"; S206, 1.1.235) in the network pin card's style instead of changing the table: when, what happened, and for a CPU spike the processes of that second as bars with Other processes, Drivers and interrupts and Not attributed as muted rows; with the app activity recorder's store present (read only), up to five programs that ended between 5 s before and 60 s after the spike. Markers that sit together page with numbered dots and arrows; Show in table keeps the earlier table view. Spikes saved before MONITOR-33 show the nearest app snapshot and say so; without the recorder the card says how to turn it on. Acceptance: on fixture history and a fixture recorder store the card shows six bars including Not attributed and the ended program, and Show in table closes it and lists the marker. |
| MONITOR-35 | The analysis range list is Rolling hour, Last 15 minutes, Last 30 minutes, Last hour, Last 3 hours, Last 8 hours, Last 24 hours, Last 7 days, Last 30 days and Selected interval. Acceptance: the list and the minutes of 30 minutes, 1, 3, 8 and 24 hours. |
| NET-73 | Hovering a slice of the Traffic Monitor graph shows a card beside the cursor line with the slice's top five apps (icon, name, download in the accent colour, upload in the upload colour and a share bar), from the network service's usage totals for that slice (a slice under a minute uses its minute), asked on a connection of its own after 150 ms; tunnel overhead and apps with no traffic are left out, and finished slices are remembered. Acceptance: on the fake service the hovered slice lists the app with traffic only, and hovering it again asks nothing more. |

Help (Performance and Network entries), `whatsnew.txt` (CRLF) top entry `## 1.1.207 | 2026-12-12 | What caused a CPU spike, and top apps in the traffic graph`, release notes `docs/releases/1.1.207.md` and plan S178 row cover these. Tests run in the host-safe `performance-timeline` scenario (the analysis timeline without the elevated reads of `performance-analysis`) and the `network` scenario.


### Folder preview on huge folders (S177)

Owner (2026-12-11): a screenshot of Pathweft 1.1.205 "Not Responding" while a folder with tens of thousands of items (30,085) was selected with the preview open, captioned "freeze". A dump of the hung process showed the UI thread adding one tree row per item to the folder preview.

| ID | Required behavior and acceptance |
| --- | --- |
| PREVIEW-58 | The folder and archive preview tree lists at most 500 rows per level, folders first in Explorer order, followed by a muted "+N more" chip whose tooltip gives the total and says to open the folder; expanding a branch applies the same limit. Acceptance: a fixture folder of 3,000 files and one folder previews in under 5 s with 500 rows, the folder first, and a final "+2,501 more" chip. |

Help (Space, the built-in preview), `whatsnew.txt` (CRLF) top entry `## 1.1.206 | 2026-12-11 | Folder preview no longer freezes on huge folders`, release notes `docs/releases/1.1.206.md` and plan S177 row cover PREVIEW-58.


### Chips instead of sentences: queue, Traffic Monitor, Protect, and Startup fixes (S176)

Owner (2026-12-11, verbatim): "I like the subtle UI changes to get rid, or integrate, the blurbs of text, keep working on the remanining" (issue #50 items 6 to 9 and its three small items). On the Startup list (verbatim): "desktop.ini is probably not a valid entry", "[a startup shortcut] is not checked for valid resolution? Can you check that locally?" (the product thread found locally, read-only, that the shortcut points to a Store app ID that is not installed for the account, and the old check skipped it because its file path is empty).

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-100 | A Startup folder's desktop.ini is not a Startup entry. A startup shortcut with no file target whose item is a packaged app (an app ID "Family_publisher!App") is Target missing, naming the app ID, when no package of that family is installed for the user; a lookup that fails counts as installed. The app ID comes from the item's parsing name or, when the shell cannot name an uninstalled app, from the ID stored in the item ID list after its 16-bit size. Acceptance: desktop.ini (any case) is excluded, the app ID is read from an Applications-folder parsing name and from stored ID-list bytes (also when the size reads as a letter) and not from a file path, and a fake lookup decides missing or installed. |
| MAINT-101 | The Windows apps queue header shows count chips in their colours (running Accent, queued grey, waiting for an app amber, done green, failed red, skipped or cancelled grey) over a bar segmented into done, failed, skipped and the running progress, with "X of N finished" in its tooltip; each card shows its manager, action and versions as chips and its current step as an Accent chip, not inside the status sentence. Acceptance: on the fake queue the summary tones and bar segments include done and failed, a card's first chip is its manager and its status carries no " · " step. |
| MAINT-102 | A card waiting for a running app shows a pulsing amber dot and the running apps as chips (at most three, then "+N" with the rest in its tooltip), and offers Close and update (closes the apps now and updates) and Update later instead of Cancel; the messages no longer name the apps. Acceptance: with four fixture apps the chips read three names and "+1", the dot shows, the actions are Close and update and Update later, and Close and update closes the stand-in apps once and the update succeeds. |
| MAINT-103 | Partial results in Windows apps are one amber chip per incomplete source (its first line, the full message in the tooltip) after a "Partial results" label, not one joined sentence. Acceptance: the fixture's msstore failure is one chip without line breaks. |
| NET-71 | Under the Traffic Monitor navigator a legend row shows the resolution ("Per minute", "Per hour"...), "No gaps" in green or "N gaps" in amber (a click lists each gap with its reason and times), "Recorded since", an info icon whose tooltip says loopback and Tailscale tunnel overhead are not in the graph, and while narrowed an Accent "Zoomed from-to" chip whose click returns to the whole range; the graph's coverage tooltip and the status sentence are no longer used for this (the status stays for errors). Acceptance: the fixture legend reads Per minute and a gap chip, the gap list names the recorded gap, the status is hidden, and a narrowed window adds exactly one Zoomed chip. |
| NET-72 | Protect's status under its bar uses the Maintenance status bar: the app as a grey chip, the result as a coloured pill (blocked red, allowed or removed green, kept by another rule or a Windows default amber, failed red, Protect on or off, stale rules removed, N rules missing amber) and a short note with what to do; the full sentence stays the status text; a reload keeps the action's pills and adds a load warning's. The Rules report owner legend shows "N blocking" as a red chip. Acceptance: after blocking a fixture app's outgoing traffic the bar shows the app and "Outgoing blocked" in TransferError and the sentence is hidden; the existing Protect status checks keep passing on the sentence. |
| PREVIEW-57 | A preview still loading after 3 s shows a timer chip ("Still loading… N s") and a "Waiting for" field with the step, then Try again. Acceptance: the timing scenario sees the Accent chip, the step "starting" and Try again. |
| SERVICES-04 | Settings → Services → Network monitor → Database shows the size on disk and the daily growth as two tiles under the usage bar instead of a line of text. Acceptance: the fixture service shows two database tiles and the services text reads "on disk" and "added a day, about". |

Help (A preview that takes long, Windows apps, Services, Startup, Traffic Monitor, Protect), `whatsnew.txt` (CRLF) top entry `## 1.1.205 | 2026-12-11 | Chips instead of sentences: queue, Traffic Monitor, Protect`, release notes `docs/releases/1.1.205.md` and plan S176 row cover MAINT-100 to MAINT-103, NET-71, NET-72, PREVIEW-57 and SERVICES-04.

### Startup clean-up and dead entries, Windows Update modes and update downloads (S175)

Owner (2026-12-11, verbatim, on the Startup list): "can we add a clean all button? Also, why a cleaned button is not deleted?", "What is the purpose of an entry that we know points to nothing?", "Also, the column Details should better be replaced to the actual item reference", "The explanation field in the popup is ok, but the table should show the path (and even allow to inspect the element)", "The program is also missing to identify broken shortcuts" and "or scheduled tasks pointing to deleted binaries". On the Windows Update page (verbatim): "I don't see here how I can manage the updates from automatic to disabled but manual like WUMR" and "The way windows update works is a bit more wasteful since the installers are kept in the system using disk for longer". Standing (verbatim): "I like the subtle UI changes to get rid, or integrate, the blurbs of text, keep working on the remanining": items 1 to 5 of the second-pass audit, issue #50, are the Windows Update page. Found by the product thread: the Round118 appearance check still expected ten Settings categories after the eleventh was added.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-96 | Cleanup lists Windows Update downloads (the Windows folder's SoftwareDistribution\Download) and the Delivery Optimization cache (the network service profile's DeliveryOptimization\Cache) as administrator-only categories, reviewed and cleaned through the administrator session like Windows temporary files; Windows Update downloads are not cleaned while the Windows Update page runs an operation. After each search the Windows Update page shows "Free N of update downloads…" (the size as the user can read it; hidden when it is 0 and on Policies and History), which opens Cleanup at that row. Acceptance: the maintenance-packages scenario finds both rows administrator-only and the button with a forced size, hidden at 0; nothing is cleaned on the host. |
| MAINT-97 | Startup offers "Clean all N leftovers" for every leftover startup record, and a cleaned leftover leaves the list; "Restore N cleaned" brings the cleaned ones back. Acceptance: on fixture rows the cleaned leftover is not listed and both buttons show their counts; nothing is cleaned on the host. |
| MAINT-98 | The Startup table's last column is Location: the Run value's key as Registry Editor shows it (HKLM's 32-bit view under WOW6432Node), the startup file, the task path, the packaged app and task, the leftover record's key, or the service's program. "Open location" shows a file selected in Pathweft, a key in Registry Editor (started by the administrator session, which accepts only HKEY_CURRENT_USER and HKEY_LOCAL_MACHINE keys), Task Scheduler for a task and Startup apps for a packaged task. Acceptance: the maintenance-packages scenario checks the column, the registry locations and the key validation; it opens nothing. |
| MAINT-99 | An enabled Run entry, startup file or shortcut, scheduled task or automatic service whose program is a local file that is gone shows the state "Target missing" in red with a Missing field naming the file; Clean all also disables these (journaled, Restore puts each back) and reads "Clean all N dead entries". A bare program name, an unexpanded variable, a network path, a mapped network drive or a drive that is not ready is never marked. The Startup card counts them. Acceptance: on scratch files and a scratch shortcut whose target was deleted, the maintenance-packages scenario finds the missing ones and none of the others. |
| WU-11 | Automatic updates offers Install on a schedule (AUOptions 4 with ScheduledInstallDay and ScheduledInstallTime) with a day (every day or one weekday) and an hour; Apply names the schedule. A record Automatic updates saved before it managed the day and hour keeps its original values and saves the added ones. Acceptance: on the test-owned key the values are written, the card reads the schedule, and Restore removes them. |
| WU-12 | Update facilitators (Update Orchestrator and Windows Update Medic) can be Disabled: both services start Disabled and their keys deny SYSTEM, as the WuMgr fork does, with the original start values and permissions saved; Restore puts back both exactly; a disabled service is stopped. Acceptance: on fixture service keys under the test-owned key, Disabled writes 4 and the deny, Restore the original values and no deny; no real service is touched. |
| WU-13 | Windows Update servers can be Blocked (DoNotConnectToWindowsUpdateInternetLocations, WUServer, WUStatusServer, UpdateServiceUrlAlternate and UseWUServer, as the fork's block), with its reason that security fixes and Defender definitions stop too; Restore removes them. Acceptance: on the test-owned key. |
| WU-14 | Outside the Policies tab a mode pill in the options row shows how updates are managed: "Updates: <state>" (green when recommended, amber when custom or unreadable, otherwise grey), "Facilitators disabled" (amber) and "Servers blocked" (red); clicking it opens Policies. Acceptance: the scenario reads the chips for a schedule, disabled facilitators and blocked servers, then Windows default alone. |
| WU-15 | The Windows Update page's text becomes chips and fields (issue #50 items 1 to 5): the footer shows the source, the scan file and the search time as chips with one short hint; an operation shows a phase chip and its percent; the first failure is a red callout titled with the update, kept after the following search; Stopped and the refused folder are chips; the review card's totals are chips (download size, license terms, restart); install from folder shows the folder as a field with Open folder, chips for its size, order and restart, and its results as a bar with chips; the Policies tab shows the edition and build as chips and each card's set value as a labelled field. Acceptance: the maintenance-packages scenario's Windows Update checks and captures. |

The Round118 appearance check expects the eleven Settings categories the packaged checks already expect.

Help (Windows Update, Maintenance actions), `whatsnew.txt` (CRLF) top entry `## 1.1.204 | 2026-12-11 | Startup clean-up, Windows Update modes`, release notes `docs/releases/1.1.204.md` and plan S175 row cover MAINT-96 to MAINT-99 and WU-11 to WU-15.

### Preview work off the UI thread (S174)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". The findings P2, P10, P13 and P14 of issue #43 (follow-up from the S141 performance and style audit, found by the product thread): ebook chapters are parsed and their images decoded on the UI thread; the 3D viewer allocates a new RGBA buffer per frame; Markdown is parsed on the UI thread; archive preview content is released on the UI thread, and extraction takes no cancellation token.

| ID | Required behavior and acceptance |
| --- | --- |
| PREVIEW-56 | Markdown is parsed on a preview thread (PREVIEW-55); the UI thread only builds the flow document. An ebook part (the first one and each one opened later by the page buttons, the contents or a link) is parsed and its pictures decoded (frozen, at most 400) on a preview thread, and the cover is decoded with the book; the UI thread only lays out the part. While a part loads, the page buttons do nothing; a newer navigation supersedes a part still loading; a later part that cannot be read says so in the page label. Extracting a file from an archive for its preview takes the preview's cancellation token: leaving the preview stops it between entries and between writes, and a stopped extraction leaves no working copy. The preview copy (and an administrator-session copy) is deleted on a preview thread. The 3D viewer copies each rendered frame row by row from the native image into the frame's own buffer, with no second whole-frame buffer. Acceptance: in the `existing` scenario, a Markdown fixture inside a ZIP is shown and was parsed off the UI thread, and its preview copy is deleted off the UI thread when the preview is left; an EPUB fixture's first part and the next part are prepared off the UI thread and laid out; an extraction with a cancelled token throws and leaves no working copy; the existing RGBA-to-BGRA check still passes. |

Help ("A preview that takes long"), `whatsnew.txt` (CRLF) top entry `## 1.1.203 | 2026-12-10 | Previews: a responsive window while long files open`, release notes `docs/releases/1.1.203.md` and plan S174 row cover PREVIEW-56. #43 keeps P5, P9, P18 and P20 (P12 and P19 were already in place).

### Previews independent of other background work (S173)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". Earlier report on 1.1.182 (verbatim): "normally it is instantaneous, but some times it just gets stuck... maybe system overload". The defect was found by the product thread in `preview-timing.log` (PREVIEW-53): issue #49 (a video preview waited 2.4 s for a worker thread before its first step, with 55 worker threads busy and 13 work items queued).

| ID | Required behavior and acceptance |
| --- | --- |
| PREVIEW-55 | Each preview step that runs off the UI thread (checking access, choosing a viewer, extracting from the archive, checking a module, and the reading and decoding each viewer does) runs on a thread of its own, not on the shared .NET worker pool, so other background work that fills the pool cannot delay a preview. The steps and their logging stay as PREVIEW-53 describes. Acceptance: in the `existing` scenario, with the worker pool filled by blocked work items (some still queued), a picture fixture's preview is ready within a second; the PREVIEW-53 checks still pass. |

Help ("A preview that takes long"), `whatsnew.txt` (CRLF) top entry `## 1.1.202 | 2026-12-10 | Previews: no waiting behind background work`, release notes `docs/releases/1.1.202.md` and plan S173 row cover PREVIEW-55.

### Paste as file checks in a Sandbox guest (S172)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". The defect was found by the product thread: issue #32 (the tools scenario's Paste as file checks write test items to the real clipboard, where a clipboard sync app sends them to other devices before they are restored, and fail while the session is locked).

| ID | Required behavior and acceptance |
| --- | --- |
| TOOLS-12 | The TOOLS-06 Paste as file checks never write to the owner's clipboard. They run only in a disposable Windows Sandbox guest, which has its own clipboard: tests/Verify-PasteAsFileGuest.ps1 starts the Debug build there with the tools-paste scenario, which runs the Paste as file and New+ checks. The tools scenario on the owner's PC does not run them and records that it did not; tools-paste refuses to run outside the guest (the Sandbox trial profile under C:\Coordinator\Work\trial and PATHWEFT_VERIFY_SANDBOX). Acceptance: the guest run passes every TOOLS-06 and TOOLS-07 check; the tools scenario on the gated Debug build records the TOOLS-12 line and passes without writing to the clipboard. |

No user-facing change: Help, What's new and the version are unchanged; plan S172 row covers TOOLS-12.

### Command lines of short recorded runs (S171)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". The defect was found by the product thread: issue #12 (3 of 124 short runs in the Activity store had no command line). In a Windows Sandbox guest, 6 of 300 runs of about one second were stored without their command line, at the 30-second writes.

| ID | Required behavior and acceptance |
| --- | --- |
| ACTIVITY-08 | A recorded run keeps its command line however short it was (ACTIVITY-07). The kernel session that delivers command lines is flushed every 100 ms like the process session, and a finished run still without its command line that ended less than 5 seconds before a write waits for the next write, where its late command line is matched; the write when recording stops keeps nothing back. Acceptance: in a Windows Sandbox guest only, scripts/activity/Activity12-CommandCheck.ps1 starts the recorder of the built application with a guest scratch profile, runs 300 tagged PowerShell processes of about one second one after another and copies the store: all 300 runs are stored and every one has its tagged command line. |

Help ("Record app activity"), `whatsnew.txt` (CRLF) top entry `## 1.1.201 | 2026-12-10 | Activity: command lines of short runs`, release notes `docs/releases/1.1.201.md` and plan S171 row cover ACTIVITY-08.

### Network service stop gaps (S170)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". The defect was found by the product thread: issue #30 (the NET-09 daily check, the 1.1.152 update).

| ID | Required behavior and acceptance |
| --- | --- |
| NET-70 | A stop of the network service is recorded as a service_stopped gap from the moment its collection stopped to the moment the next run's collection started. On a clean stop the service keeps the time just before its event session stops and writes it as last_alive; the next run records the gap after its session has started, ending then. The 2-second threshold (no gap for a shorter span) and the crash rule (a run that ended without stopping: the gap starts 3 seconds before its last_alive) stay. Acceptance: unit tests of the gap rule (a 4-second clean stop gives a gap from the stop to the start, 2 seconds gives none, a crash starts 3 seconds earlier); in a Windows Sandbox guest, the service installed from the build, stopped with the service control manager for about 4 seconds and started again records exactly one service_stopped gap that starts no later than a second after the stop request and ends no earlier than the start request. The installed service on the owner's PC is never stopped or restarted by verification. |

Help (Network), `whatsnew.txt` (CRLF) top entry `## 1.1.200 | 2026-12-10 | Network monitor: short stops recorded`, release notes `docs/releases/1.1.200.md` and plan S170 row cover NET-70.

### Folder-size cache failure, cold right-click submenus (S169)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". Both defects were found by the product thread: issue #40 (S138 Windows Sandbox run, the profile on a folder mapped from the host) and issue #11 (1.1.74 release verification, the cold menu without Send to).

| ID | Required behavior and acceptance |
| --- | --- |
| CORE-46 | The folder-size cache never ends Pathweft. When its SQLite file cannot be opened in WAL mode it opens with a rollback journal; when that fails too, or a later read or write fails, sizes are kept in memory only (the 2,048 recent records) until Pathweft closes, and the reason is written once to startup.log as a note line that About's Last start skips. Folder-watcher callbacks catch every exception and note it in startup.log. Acceptance: the sizes scenario makes the WAL open fail and the cache reopens with its records; makes every open fail and a thread-pool invalidation does not throw, measured sizes are kept in memory, the watched folder's sizes keep updating and startup.log holds the note; the cache opens normally once the failure is gone. |
| CORE-47 | Owner, 2026-12-14, on a C:\ listing where a directory junction showed 0 bytes and "0 | 0" while its folder was full: "could we resolve the content folder and size for the directory junctions? Even if the size shouldn't compute upwards, the current shape is missleading". A directory junction or folder symbolic link row shows the Size and Content of the existing folder it points to (from the index service, else measured and counted on disk), its size marked with an arrow and its tooltips naming the target. It adds nothing to the folder total, the footer total, the kinds bar or a selection of several rows; selected alone, the selection shows the target's size. A link whose target cannot be resolved is sized as before. Accepted in the sizes scenario with a fixture junction. |
| MENU-13 | A submenu of the Windows menu (Send to, a packaged app's commands) that is empty when Pathweft builds the menu is kept and filled when it opens, with WM_INITMENUPOPUP as Explorer does; if it is still empty it shows a disabled (Empty) row. Acceptance: in a fresh process, the sizes scenario's first shell menu for a file keeps Send to, opening it shows its targets, and building the menu does not wait for submenus to fill (under 5 s, a hang guard: a cold build loads every installed shell handler, and the time is reported); nothing in the menu is run. |

Help ("Other apps' commands", "Folder sizes"), `whatsnew.txt` (CRLF) top entry `## 1.1.199 | 2026-12-10 | Two fixes: folder sizes, Send to`, release notes `docs/releases/1.1.199.md` and plan S169 row cover CORE-46 and MENU-13.

### Content of UTF-16 text, Leftovers table width (S168)

Owner (2026-12-10, on 1.1.197, verbatim): "Content detection issue", with a screenshot of a translation .ini file whose Content cell read "MP3 audio". The file is UTF-16 little-endian text: its byte-order mark FF FE also passes the MPEG audio frame-header test, which ran before the text test. Found by the product thread in the 1.1.197 captures: the Leftovers table showed a horizontal scrollbar with nothing to scroll.

| ID | Required behavior and acceptance |
| --- | --- |
| COLS-10 | A file that starts with FF FE is MP3 audio only when the rest is not UTF-16 text; UTF-16 text is a text kind (Text, HTML, XML, JSON and so on), and a .ini holding it is not marked as mismatched. Real MPEG-1 Layer I audio with a CRC (FF FE then audio data) still reads as MP3. Kinds the index service saved before (file magic PWKINDS1) are taken back without their MP3 kinds, so those files are read again; the service saves PWKINDS2. Acceptance: the index service's magic tests detect the owner's UTF-16 .ini bytes as text with no mismatch and an FF FE Layer I frame with audio data as MP3; the index service release build is packaged. |
| MAINT-95 | The Leftovers table (toggle, Confidence, Kind, Location, Why) fits the window's width with no horizontal scrollbar: the Location column is 290 px and the list never scrolls sideways. Acceptance: the maintenance-packages scenario's maintenance-leftovers capture shows no horizontal scrollbar. |

Help (Content column), `whatsnew.txt` (CRLF) top entry `## 1.1.198 | 2026-12-10 | Content column fix`, release notes `docs/releases/1.1.198.md` and plan S168 row cover COLS-10 and MAINT-95.

### Firewall rules move, uninstall and package dialogs, metadata review and tag chips (S167)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Items 12 to 14 of the audit, the last ones open: the GlassWire rules move in Network → Protect showed its steps as plain text and its result as one paragraph with the changed outcomes cut to five, and kept the list of missing rules in a tooltip; several uninstalled apps ended in a message box of text lines, the uninstall and package confirmations listed each item as one " · "-joined line with the fork warning appended to the note, and the Leftovers window showed the confidence uncoloured and its skipped items in one muted text block; the Edit metadata review was a bulleted text block with the files left alone cut to four, and Tags and notes listed the tags in use as one muted line.

| ID | Required behavior and acceptance |
| --- | --- |
| NET-69 | While Move to Pathweft, Undo the move or Add the missing rules runs, the card shows a progress strip under its buttons: an Accent bar and the step beside it. Sending the plan to the service is determinate with "i / N" per chunk; reading the rules, the move, the undo, the repair and the final check are indeterminate (the bar pulses when animations are on). When the job ends the strip goes and the result shows: a state pill (Moved, Undone or Added in NetworkAllowed; Did not finish and Not started in TransferError; Nothing to move Muted), count tiles in tabular figures (GlassWire rules removed and Pathweft rules created; GlassWire rules restored and Pathweft rules from the move removed; Rules added; a Check tile, Identical in NetworkAllowed or "N changed" in TransferWarn, and GlassWire rules still there in RiskHigh when any are), an error callout with a TransferError border, a TransferWarn line when GlassWire is still running, a muted note (all outcomes the same as before; Undo the move puts the rules back or removes the added ones) and, when outcomes changed, an expander "Changed outcomes (N)" listing every one, open up to five. The missing-rules banner states the count, the reason in a muted line, and an expander "The missing rule" / "The missing rules (N)", open up to five, with one row per rule (program, direction chip, Block RiskHigh or Allow NetworkAllowed chip, networks, and the path under it); the banner has no tooltip. Acceptance: the `network` scenario checks the Moved pill and tiles (9 removed, 4 created, Check Identical in NetworkAllowed), that the progress strip is gone after the move and no changed-outcome list shows, the Undone pill and its tile, the Check "3 changed" tile in TransferWarn with "Changed outcomes (3)" naming cr.exe outgoing, the open missing-rule expander with one row and no tooltip, and the Added pill with Rules added 1; captures 4c-protect-migration, 4e-protect-repair and 4f-protect-moved are inspected. |
| MAINT-94 | The uninstall confirmation lists each app as a row: the name, a muted source badge (Desktop program, Store app, Scoop, Chocolatey), an Accent "Quiet available" chip when a desktop program declares a quiet uninstall, and the publisher and version muted under it. Uninstalling several apps ends in an Uninstall results window instead of a message box: a heading ("N apps uninstalled" or "N of M apps uninstalled"), summary pills (removed NetworkAllowed, failed TransferError, not finished Muted) and one row per app with its outcome pill (Removed NetworkAllowed; Failed and Still installed TransferError; Not waited TransferWarn; Cancelled and Not started Muted), its source badge and the uninstaller's message, with Close. The package confirmation lists each package as a row: the name, a muted manager badge, an Accent version chip ("installed → target", or the version), a RiskCaution "Your fork" pill, and the package ID muted under it; when forks are selected, a RiskCaution callout says how many and that Pathweft does not run an update or install of them (for uninstall, that it removes the owner's build), instead of a "Warning:" line in the note. The Leftovers window shows Confidence as a pill (Likely in Accent, others Muted); after Remove, the outcome is pills (removed NetworkAllowed, skipped TransferWarn), the registry backup folder in a muted line and an expander "Skipped items (N)" with one row per skipped item, open up to five. Acceptance: the `maintenance-packages` scenario builds these windows from fixture apps, packages and findings without ShowDialog and without uninstalling or removing anything, and checks the confirmation rows' badges and quiet chips, the results window's summary pills and each outcome's tone and message, the package rows' manager, version and fork chips and the callout text, the leftovers' confidence pills against the theme's brushes, and the outcome's pills, backup line and open expander; captures maintenance-uninstall-confirm, maintenance-uninstall-results, maintenance-package-confirm, maintenance-leftovers and maintenance-leftovers-removed are inspected. |
| OPUS-12 | The Edit metadata review is a table: the heading "N files will be changed", then one row per changed field with the field, its new value (the text, the stars for Rating, or a RiskHigh "Removed" pill when emptied) and how many files have it, a Dates row (which dates, "Set to …" or "Shifted by …") or a Modified dates Kept row, an expander "Left as they are (N)" in TransferWarn listing every file left alone with its reason, open up to five, and the muted Undo note. The edit step shows the files left alone in the same expander instead of a line cut to four. Acceptance: the `browse` scenario's metadata step checks the Title, Rating and Dates rows, the open expander with the three files left alone and the read-only reason, and a second review with the title emptied showing the Removed pill; capture metadata-review is inspected. |
| BROWSE-17 | Tags and notes shows the tags in use (at most 30) as chips under the tags field, headed "In use · click a tag to add or remove it". A click adds the tag to the field, or removes it when it is there (ignoring case); the chips of the tags in the field are highlighted (AccentSoft, SemiBold) and follow typing. With "(various)" in the field a click starts a new list. Acceptance: the `browse` scenario's notes step checks that both chips of the noted file start highlighted, that a click removes "work" from the field and unhighlights its chip, that a second click adds it back, and that typing "Red" highlights only the red chip; capture notes-tag-chips is inspected. |

Help (Network → Protect, Maintenance → Windows apps, Edit metadata, Tags and notes), `whatsnew.txt` (CRLF) top entry `## 1.1.197 | 2026-12-10 | Firewall move, uninstall and metadata dialogs`, release notes `docs/releases/1.1.197.md` and plan S167 row cover NET-69, MAINT-94, OPUS-12 and BROWSE-17.

### Windows Update manager (S165, S166)

Owner (2026-12-10, verbatim): "I got another idea, maybe we could integrate as well the code from my [fork folder] fork." On the approach (verbatim): "Don't care what our license is. Obviously I want a rebuild not an exact dump since many features don't apply that much to Windows 11 and are somewhat redundant. Either way, my fork is the maintained/updated/fixed version". The owner chose the scope: search and install, hide and unhide, installed updates and history, and update policy controls. Source: the owner's maintained WuMgr fork (github.com/Darkaxt/wumgr, v1.2.2, GPLv3, created by DavidXanatos); code taken from it keeps its attribution in the third-party notices. Issue #48.

Dropped as obsolete or redundant on Windows 11: the WinForms shell and Windows 7 search criteria; WuMgr's Skip UAC task, single-instance pipe, tray mode, auto-search schedule, close hooks, translations and ini (Pathweft's administrator session, tray and settings own these); disabling UsoSvc and WaaSMedicSvc with a Deny-SYSTEM ACL (Windows repairs it and servicing can break); "Block Microsoft servers" through a fake WSUS server (breaks Store and Defender updates); scheduled install day and time (ignored by consumer Windows 11); the ProductName edition check (it reads "Windows 10" on Windows 11); the Store auto-download policy; the Insider and Store service sources; WUA's BeginUninstall (works only for WSUS installs).

| ID | Required behavior and acceptance |
| --- | --- |
| WU-01 | Maintenance has a Windows Update category with Available, Installed, Hidden and History tabs. Opening it shows the page at once and searches afterwards, off the UI thread, without elevation, with an indeterminate Accent bar and a Stop button; Search again repeats it. One search (the fork's explicit criteria: not installed and not hidden, installed, hidden, each also with DeploymentAction='OptionalInstallation'; never DeploymentAction=*) fills all three update tabs. Available groups updates under Security, Cumulative, Drivers, Definitions, Optional and preview, and Other, each group with a count; a row shows the title, KB, a category chip, the maximum download size (labelled Max size), the release date and state pills (Downloaded Accent, Mandatory TransferWarn, Restart needed TransferWarn, Preview Muted). Nothing is selected or skipped by category on its own. Superseded updates are included only with the "Include superseded updates" option (OFF). Search errors are a TransferError callout with the HRESULT and its message (the fork's error table, including 0x80072EE6 and 0x80070422 "the Windows Update service is disabled"). |
| WU-02 | The source is a segmented choice: Windows Update, Microsoft Update (also other Microsoft products) and Offline scan (WU-08). Microsoft Update is offered only while it is registered; "Register Microsoft Update" (AddService2 7971f918-a847-4430-9279-4a52d1efe18d with online, pending and Automatic Updates registration) and "Unregister" run elevated and show the result. The choice is remembered. |
| WU-03 | Install selected downloads and installs the checked Available updates through the administrator session (a new MaintenanceWorker action; one UAC approval for the session, never one per action, never runas of its own). The worker re-finds each update by UpdateID before acting, accepts EULAs it shows first in a review card (title, KB, size, EULA required, restart behaviour), and streams progress: a determinate overall bar with "i / N", and per row Downloading n% then Installing n% bars. Results become row pills: Installed NetworkAllowed, Installed, restart needed TransferWarn, Failed TransferError with the HRESULT message; the summary uses MAINT-93's pills. Stop asks for confirmation, then asks Windows Update to abort the download or installation; what finished stays reported, and before the administrator session starts Stop changes nothing. When any result needs a restart, a TransferWarn banner offers Restart now (asks first) and Later. Download only downloads without installing. |
| WU-04 | Hide and Unhide set IsHidden on the checked updates through the administrator session, re-found by UpdateID; a failure is shown on the row (TransferError), never swallowed. Hidden lists the hidden updates with Unhide. |
| WU-05 | Installed lists installed updates (title, KB, category chip, install date from the history when known). Uninstall is enabled only when every checked update is uninstallable (IsUninstallable); it runs `wusa.exe /uninstall /kb:N /quiet /norestart` in the administrator session, maps 0 to Removed, 3010 and 1641 to Removed, restart needed, and any other exit code to Failed with its message; a removal in progress finishes and Stop takes effect before the next one. An update that cannot be removed shows a Muted "Cannot be uninstalled" pill with the reason in its tooltip. |
| WU-06 | History is a table from QueryHistory (skipping entries without a title): date, title, KB, operation (Install, Uninstall), a result pill (Succeeded NetworkAllowed, Succeeded with errors TransferWarn, Failed TransferError, Aborted Muted) and the HRESULT message for failures, newest first, sortable and filterable by result. |
| WU-07 | (S166) A Policies tab on the Windows Update page, with one card per policy, shows and changes the Windows Update policies that Windows 11 still honours, each with a recommended value, its reason and Restore: Automatic updates (Windows default, Notify before download, Download and notify before install, Off: NoAutoUpdate and AUOptions 2/3 under HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU), Drivers from Windows Update (three states: Windows default, Exclude, Include; ExcludeWUDriversInQualityUpdate; the Windows tweaks setting "Drivers in Windows Update" becomes this one row and keeps its journal), and Windows Update in Settings (hidden or shown through SettingsPageVisibility, keeping every other entry of that list). The edition comes from the build number and EditionID, and a Home edition shows a TransferWarn note that Windows ignores these policies. Changes go through the existing tweak apply/restore journal in the administrator session; nothing changes until the owner applies it. |
| WU-08 | (S166) Offline scan (OFF until chosen as the source) downloads Microsoft's wsusscn2.cab (about 700 MB) over HTTPS into Pathweft's cache folder on the data drive, only when the server copy is newer, with a determinate download bar and Stop; it registers the cab with AddScanPackageService for that search only and removes the service afterwards, after releasing every update object from it. |
| WU-09 | (S166) Manual download (option, OFF) fetches each checked update's download files (bundled ones too) into a chosen folder under a KB or sanitised-title folder (KBUnknown kept apart), with a progress bar per file, reports updates without a download address as skipped, and refuses to install while anything was skipped or failed. Install from folder installs .msu with wusa /quiet /norestart, .cab with DISM /Online /Add-Package, .msi with msiexec /i /qn /norestart and .exe with the update's own silent switches, in the administrator session, with the same result pills as WU-03. |
| WU-10 | Verification never installs, uninstalls, hides, registers a service or writes a policy on the host. Host scenarios use a fake Windows Update adapter (search results, progress, results, history, errors) behind the same interface as the real one, and check the tabs, groups, pills, progress bars, review card, restart banner and failure callouts, with captures. A Windows Sandbox guest with networking runs the real adapter: search, hide and unhide, history, Microsoft Update registration, and one Defender definitions install. Help (Maintenance → Windows Update), What's new and release notes cover each stage. |

S165 covers WU-01 to WU-06 and WU-10 for them; S166 covers WU-07 to WU-09 and WU-10 for them.

Help (Maintenance → Windows Update), `whatsnew.txt` (CRLF) top entry `## 1.1.195 | 2026-12-10 | Windows Update`, release notes `docs/releases/1.1.195.md`, the WuMgr notice in docs/THIRD-PARTY-NOTICES.md and vendor/WuMgr, and plan rows S165 and S166 cover WU-01 to WU-06 and WU-10 for them. Help (the same topic), `whatsnew.txt` top entry `## 1.1.196 | 2026-12-10 | Windows Update policies, offline scan, manual download`, release notes `docs/releases/1.1.196.md` and plan row S166 cover WU-07 to WU-09 and WU-10 for them. Specification 1.155: the policy controls are a fifth tab, Policies, with one card per policy (the requirement is unchanged); the Windows tweaks list loses "Drivers in Windows Update", which moves to that tab. Updates found by the offline scan are detected only: Install, Download only and Hide are hidden for that source, and Manual download fetches and installs them.

### Operation history window (S164)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 11 of the audit: the Operation history dialog kept the sources, destination, full time and error in a hover tooltip, the area below the list was one muted sentence, and the state column used the accent colour for every state that was not done.

| ID | Required behavior and acceptance |
| --- | --- |
| OPUS-11 | History → Operation history shows each row's state as an outlined pill in its left column: NetworkAllowed "Done", TransferError "Failed", TransferWarn "Partly done" and "Cancelled", Muted "Undone". Below the list, a card shows the selected operation: the same pill with what it was, then label and value rows: When (the full date and time), From (the one item, the folder the items share, or "N folders"), To (the destination, when there is one), Items, and Undo (available, "No longer available: newer operations replaced it", "Undone" with its time, or "Nothing to undo"). The first problem, when there is one, is a callout with a TransferError border and a "First problem" title. The affected items are a collapsed expander, "Affected items (N)", listing the kept paths (at most 50) and "…and N more, not kept in the history". None of these facts is left only in a row's tooltip. When Undo puts an operation back completely, its history records are marked Undone with the time; a partial undo keeps them as they were. Open folder, Undo… and Clear history are unchanged. |

Help (Operation history), `whatsnew.txt` (CRLF) top entry `## 1.1.194 | 2026-12-10 | Operation history card`, release notes `docs/releases/1.1.194.md` and plan S164 row cover OPUS-11.

### Performance detail bar and investigation table (S163)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 10 of the audit: the System analysis detail line was one muted, ellipsised TextBlock combining the time range, Paused, lost observations, truncated rows and the marker count, so warnings could disappear behind "…"; the investigation table packed start time, handle count, parent-ended and slow-boot contributors into one Details string, and a RAM moment printed working sets as raw bytes.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-32 | The line under the System analysis graph is a detail bar. A leading time range ("A – B", or "Selected A – B") is an outlined Muted pill. Paused ("Paused at T"), truncated rows ("Showing N of M rows") and lost observations ("N observations lost") are TransferWarn chips, an error (History unavailable, App charts unavailable, Export failed, unavailable drive history or file I/O measurement) a RiskHigh chip, and the marker count ("N of M markers") an Accent chip. Chips never trim; only the Muted note after them trims with "…", and the whole sentence is the bar's tooltip and stays the panel's status text. A line without these parts stays a plain note. The investigation table has a Signal column (a RiskHigh "Spike" chip on usage spikes, a TransferWarn "Growing" chip on memory and handle growth, nothing on other rows) and Started (local time), Handles (grouped) and Parent ("Ended") columns, sortable by their values; Details shows the rest of the row's text without those facts, its full text in the tooltip. A RAM moment's value column is "Working set" in KB/MB/GB (MainWindow.Fmt), not raw bytes. A Windows boot row shows its slow starters as TransferWarn chips after the note. The MCP payload is unchanged apart from a moment row's start time. Verification: the network scenario with the CPU card's analysis open: six detail sentences against their pills, tones, theme brushes and notes; fixture spike, growth, handle-growth and boot rows against the Signal chips, the Started and Handles cells and the boot chips; a RAM moment against the KB/MB/GB cell, Parent and the reduced Details; Paused stays a chip; captures performance-detail-bar and performance-moment-ram. |

Help (Performance), `whatsnew.txt` (CRLF) top entry `## 1.1.193 | 2026-12-10 | Performance detail bar and investigation table`, release notes `docs/releases/1.1.193.md` and plan S163 row cover MONITOR-32.

### Maintenance status bar (S162)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 9 of the audit: the Maintenance footer was one muted line for both batch progress ("Cleaning 2 of 6 ...") and multi-count summaries, with no progress indicator and no warning or error colour. Found by the product thread: during Analyze all, each row replaced the step count at once with its own "Analyzing name" line.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-93 | The line under the Maintenance table is a status bar. A batch step (Analyze all, Clean leftovers, Security check Apply and Restore, Uninstall of several apps) shows a determinate Accent progress bar at the step and the label "i / N" in tabular figures beside it, above the step text; the step text stays for the whole step, including during Analyze all. A summary whose counts are separated by " · " (Security check, Windows apps, the other categories, a Cleanup clean) shows one outlined pill per count, and the Clean leftovers, Security check Apply and Restore and multi-app Uninstall summaries show their own pills followed by a note with any failures. Pill tones: NetworkAllowed for done, cleaned, removed, applied, restored, set or changes made; TransferWarn for skipped, cancelled or not removed; RiskHigh for failed, not met, not cleaned or not changed; Accent for can be applied; Muted for totals, sizes and any count of zero. Any other message clears the bar and the pills and shows as text. The panel's status text keeps the whole sentence. Acceptance: the `maintenance-packages` scenario checks the real Security check summary's pills against its parts and the theme's brushes, sample summaries against their tones (steps and sentences stay text), a step at 2 of 6 (bar value, maximum, label, text kept), an Apply summary with two failures (pills, tones, note, full status text), the Uninstall and Clean leftovers summaries' tones, and that a plain message clears both; captures maintenance-status-step and maintenance-status-summary are inspected. The stage also adds capture packages-installed-sizes, the Installed tab once its fixture sizes are loaded, which shows the MAINT-92 Size bars that the themed captures, taken earlier, could not. Analyze all, Clean leftovers and Uninstall are not run by a host scenario (they read or change the real machine); they use the same status bar and summary builders as the checks. |

Help (Maintenance), `whatsnew.txt` (CRLF) top entry `## 1.1.192 | 2026-12-09 | Maintenance status bar`, release notes `docs/releases/1.1.192.md` and plan S162 row cover MAINT-93.

### Coloured state and size cells in Maintenance (S161)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 8 of the audit: in the Maintenance table only the Windows tweaks Recommendation column had a styled cell; State, Result (Not met, Met, Needs administrator access), Status and Size were plain uncoloured text in every other category.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-92 | The State cells (Cleanup, Startup, Services, Windows tweaks), the Security check Result cells and the Windows apps Discover Status cells show an 8-pixel dot before their word, in one of five tones: NetworkAllowed for Enabled, Running, Applied, Installed (with or without a version) and Met; RiskHigh for Not met; RiskCaution for Needs administrator access, a leftover startup record, Set outside Pathweft, Needs review, Access denied, Unavailable, Still installed and pending states, and for Cleanup locations that could not be read or were cancelled; Accent for Cleanup findings with a size and Update available; Muted for the rest (Disabled, Stopped, Not applied, Removed, Available, not checked). The word stays, so colour never carries the meaning alone. The Size cells of Cleanup and of the Windows apps Installed tab show the size right-aligned in tabular figures over a soft Accent bar whose width is the row's share of the largest size in the list (at least 2 pixels when the size is above zero, none without a size), and the bar follows the column's width. Acceptance: the `maintenance-packages` scenario checks each category's states against their tones, a fixture Cleanup table's dots and bar widths (full, one third, none, none), the dots of the real Discover and Security check tables against their rows and the theme's brushes, and the real Installed bars against their rows' shares; captures packages-installed, packages-discover and maintenance-security-result are inspected. The Cleanup table itself is not opened by a host scenario (it reads the real drives); it uses the same cells as the fixture table. |

Help (Maintenance), `whatsnew.txt` (CRLF) top entry `## 1.1.191 | 2026-12-09 | Coloured state and size cells in Maintenance`, release notes `docs/releases/1.1.191.md` and plan S161 row cover MAINT-92.

### Network widgets with bars (S160)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 15 of the audit: the Protect and Network Scanner widgets filled the slot of the Traffic Monitor widget's graph with a fixed muted line ("Windows Firewall · Click to Block", the adapter name) and packed their counts into a subtitle. Item 7 of the audit: the New apps panel (NetworkDigest.cs) joined its counts and listed routine apps as comma-separated text; found by the product thread, that panel has had no place in the Network view since the Log tab was dropped (NET-37, NET-42), so it is removed and its count moves to the Protect widget's badge.

| ID | Required behavior and acceptance |
| --- | --- |
| NET-68 | The Protect widget shows the firewall switch state and "N of M apps blocked", and in the graph slot (18 pixels, NET-31) a slim bar of the allowed apps (NetworkAllowed) against the apps blocked in either direction (RiskHigh), in proportion, with each part's count in its tooltip, and at its right an amber (TransferWarn) badge "N new" of the apps first seen this week, absent when there are none; the badge's tooltip gives how many of them are to review (NET-11 notable, not muted or snoozed). The Network Scanner widget shows in the same slot a bar of the online devices (NetworkAllowed) against the known devices that are offline (Muted), absent before the first scan; the adapter name moves to its tooltip. The unshown New apps panel (header, list, routine app text) is removed; the new-app digest keeps its notices, the Protect rows' review marks and mute and snooze. Acceptance: the `network` scenario checks the Protect widget's text, bar parts, colours and proportions against the fixture apps, the badge's count, colour and tooltip (including 2 to review in the NET-11 digest check), no scanner bar before a scan, and the scanner bar of 4 online and 1 offline; captures 7-network-widgets-protect and 7b-network-widgets-scanner are inspected. |

Help (Network, New apps), `whatsnew.txt` (CRLF) top entry `## 1.1.190 | 2026-12-09 | Network widgets with bars`, release notes `docs/releases/1.1.190.md` and plan S160 row cover NET-68.

### Memory bar and handle types panel (S159)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 6 of the audit: Performance > RAM's memory summary was one muted line, and Handle types wrote the pinned process's types as a line of text.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-31 | Live Performance > RAM shows the memory summary (MONITOR-23) as interface: a headline of the memory in use of the total; a slim bar in proportion of programs and Windows (used minus the kernel pools, Accent), the kernel paged and non-paged pools (TransferWarn) and free memory (Palette.0AFFFFFF); a legend of each part with its size (the pools with paged and non-paged); "Kernel pools unavailable" when the counters are absent; and a badge of the system's open handles when known. Handle types for the pinned process shows a panel: the process and PID, a total badge, the eight largest handle types as rows of name, proportional bar (Accent) and tabular count, More types / Fewer types for the rest, the read issue as text when there is one, and Hide. The total badge and the largest type's bar take TransferWarn over 125,000 handles and RiskHigh from 250,000 (the Handle growth level). Pinning another process, unpinning or leaving RAM closes the panel. Acceptance: the `drive` scenario checks the bar's parts, colours and proportions and the legend against a given reading, the two-part bar without pool counters, a real Handle types read of Pathweft's own pinned process, red and amber totals and More types against given breakdowns, and the panel closing on unpin; capture ram-summary-handle-types is inspected. |

Help (RAM summary and handle types), `whatsnew.txt` (CRLF) top entry `## 1.1.189 | 2026-12-09 | Memory bar and handle types panel`, release notes `docs/releases/1.1.189.md` and plan S159 row cover MONITOR-31.

### Firewall rules report as a card (S158)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 5 of the audit: Network > Protect's Rules report was eight lines of text.

| ID | Required behavior and acceptance |
| --- | --- |
| NET-67 | The Rules report (Network > Protect > Rules > Rules report, NET-22) shows the Windows Firewall rules as interface on the card background: tiles for rules, enabled, block (red, RiskHigh) and allow (green, NetworkAllowed); "Rules by owner" as a stacked horizontal bar, the six largest owners in accent shades and the rest together in the muted colour, with a legend of each owner's rules and blocking rules; the five checks (Duplicates, Missing programs, Overridden allows, Group Policy locked, Stale Pathweft rules) as a two-column checklist, each with a count badge (RiskCaution when above zero, NetworkAllowed at zero) and a line saying what was found or that it is clear, and a Remove stale button on the stale rules check while any exist. A firewall read error shows in red above the tiles. The note that Pathweft changes only its own rules stays below. Acceptance: the `network` scenario checks the tile figures and colours, the owner bar and legend, the five checks with caution badges and Remove stale against its fixture rules, and after Remove stale the stale check at 0 with a green badge and no button; capture 4b-protect-rules is inspected. |

Help (Network > Protect), `whatsnew.txt` (CRLF) top entry `## 1.1.188 | 2026-12-09 | Firewall rules report as a card`, release notes `docs/releases/1.1.188.md` and plan S158 row cover NET-67.

### Drive health strip (S157)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 4 of the audit: Performance > Drive I/O showed the physical drive's health as a line of facts joined with dots.

| ID | Required behavior and acceptance |
| --- | --- |
| DRIVE-03 | Performance > Drive I/O shows the physical drive's health as a strip on the card background and border: the drive's name with a health pill whose dot is coloured by the health level (Healthy in the allowed green; Wear warning and Running hot in the transfer-warning colour; Back up this drive in the transfer-error red; Health unavailable and Reading health muted); a Life remaining bar (0-100%) coloured by the life left (above 10% green, 10% or less warning, 5% or less red) with the percentage; a Temperature bar scaled against the drive's warning temperature (green below 10 degrees under it, warning within 10 degrees, red at or above it) with the reading and the limit; tiles with tabular figures for hours powered on, terabytes written and Windows Storage's status (that tile coloured by the status). Figures the drive does not report have no bar or tile; a drive with none shows why (administrator access needed, the read's issue, or no further details exposed). Acceptance: the `drive` scenario shows four given readings (healthy, worn and warm, failing, no figures with administrator access needed) and checks the pill text and dot, bar values and colours, temperature text and tiles of each, saves the captures drive-health-strip-healthy and drive-health-strip-warning, then returns to the real drive's reading; the captures are inspected. |

Help (Performance), `whatsnew.txt` (CRLF) top entry `## 1.1.187 | 2026-12-09 | Drive health at a glance`, release notes `docs/releases/1.1.187.md` and plan S157 row cover DRIVE-03.

### Services index as proper UI (S156)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 3 of the audit: Settings > Services > Pathweft index and Indexed contents were status sentences joined with dots, and each root and folder a two-line text.

| ID | Required behavior and acceptance |
| --- | --- |
| SERVICES-03 | Settings > Services shows the Pathweft index as the network monitor section does (SERVICES-02): chips for its state (Running in the allowed green, Updating with the roots being read in the caution colour, roots unavailable in red; Not answering in red, Not installed in the caution colour with the reason below) and tiles for entries (with how many drives and folders), memory and running time (with the version). The drives and folder roots sit in a panel, each row with its name, kind and entry count apart, a state pill with a coloured dot, and its error in red on a line of its own. Indexed contents shows tiles for files indexed (of how many in how many folders), index size and files waiting (the transfer-warning colour while any wait, saying whether they are being read now or when Pathweft is idle); each folder is a panel with its path, when it was last checked, a progress bar of files indexed (accent while files remain, the allowed green when complete), the count, chips for waiting and changed (transfer-warning), failed (red), not indexable and unavailable (muted), and its error in red. Acceptance: the `index-service` scenario checks the chips, tiles and root rows against the substitute service and saves a capture of the page; the `content-index` scenario checks the content tiles, the folder's progress (4 of 7) and its count chips and saves a capture; the captures are inspected. |

Help (Settings > Services), `whatsnew.txt` (CRLF) top entry `## 1.1.186 | 2026-12-09 | Index services as cards`, release notes `docs/releases/1.1.186.md` and plan S156 row cover SERVICES-03.

### HTML parser security advisory (S155)

Owner on 1.1.184 (2026-12-09, verbatim): "Feel free to fix the security advisory". The advisory is AngleSharp's GHSA-h5fx-ppwm-hhh5, "Quadratic duplicate-attribute scan enables CPU denial of service" (high; AngleSharp 1.0.0 to 1.8.1, fixed in 1.8.2): a start tag with many unique attributes makes the tokenizer's duplicate check quadratic, about 3 s of CPU per parse at 32,000 attributes. Pathweft parsed untrusted HTML with AngleSharp 1.7.2 in the HTML preview (through HtmlSanitizer 9.2.1039) and in the ebook reader.

| ID | Required behavior and acceptance |
| --- | --- |
| PREVIEW-54 | Pathweft ships AngleSharp 1.11.1, AngleSharp.Css 1.6.0 and HtmlSanitizer 11.0.88 (the sanitizer release built against those parsers), with their pinned source archives, licences, runtime hashes and notices updated. A page whose tag carries the advisory's 32,000 unique attributes no longer stalls the HTML preview or the ebook reader. Acceptance: `existing` checks the loaded parser is AngleSharp 1.8.2 or later with AngleSharp.Css 1.6.0 and HtmlSanitizer 11, that the ebook reader's parser reads the advisory's tag with all 32,000 attributes in under 1 s, and that the HTML preview's sanitizer parser reads it in under 1 s and removes its attributes, all in under 5 s; the release's packaged checks pass with the new parser hashes. |

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.185 | 2026-12-09 | HTML parser security fix`, release notes `docs/releases/1.1.185.md` and plan S155 row cover PREVIEW-54. Help is unchanged: no feature or setting changes.

### Security check settings applied from the list (S154)

Owner on 1.1.183 (2026-12-09, verbatim), with a picture of Maintenance > Security check: "How do I apply the change? I don't see any button. Also the Why is not rendering that nice. The Why value should be a column". Found by the product thread: the Why field had no text colour of its own, so it drew in the dim default while the muted fields below it read brighter. MAINT-90 revises MAINT-40 (the check was read-only) and MAINT-41 (no Apply or Restore); MAINT-91 revises MAINT-41's columns.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-90 | A Security check row that is not met and whose list entry is one registry value with an exact target (operator =, >=, <= or "= or 0", a recommended value, not a wildcard) can be applied: Apply recommended sets the recommended value, keeping the existing value's type, otherwise a DWORD (QWORD past 32 bits) for a number and text for anything else. Several rows can be selected and applied together ("Apply N recommended"), after one confirmation whose default is No; each goes through the maintenance journal like a Windows tweak ("security:<line>"), so Restore puts back the exact original value, or removes a value that did not exist. Machine-wide values use the approved administrator session; when its permission is refused, the remaining machine rows are not started. A second Apply before Restore is refused. Services, scheduled tasks, optional features, Microsoft Defender, BitLocker and registry-list rows are not changed here. The status line counts not-met rows, the rows that can be applied here and the applied rows that can be restored, and the category explanation says what Apply and Restore do and which findings stay read-only. Acceptance: `existing` checks that 290 or more registry rows of the embedded list are applicable and no other method or wildcard row is; on a test-owned HKCU fixture key with a journal in the verification root that Apply writes the recommended DWORD, saves the original and refuses a second Apply, that Restore returns the original and clears the saved state, that a text recommendation is written as text and Restore removes a value that did not exist; that only a not-met registry row offers Apply; and in the Security check table that a not-met applicable row shows Apply recommended and Restore, two selected rows show Apply 2 recommended, and a selection with a met row or a met row alone cannot be applied. No real Security check row is applied by the checks. |
| MAINT-91 | The Security check table has a Why column after Result with the row's reason on one line, cut with an ellipsis and shown whole as its tooltip. The Why field in the selected row's details uses the normal text colour (muted stays for Windows, Checks and Notes). Acceptance: `existing` checks the columns read Setting, Category, Current, Recommended, Result, Why and that the Why field's colour is the normal text colour, not the muted one. |

Note on MAINT-91, found by the product thread on the first 1.1.184 build: with fixed widths the Why column started at the table's right edge, hidden behind sideways scrolling. The Why column now takes the table width the other columns leave (at least 220 px), and long setting names are cut with an ellipsis and shown whole as their tooltip; `existing` also checks that the columns fit the table with Why at least 220 px wide.

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.184 | 2026-12-09 | Apply security check settings`, release notes `docs/releases/1.1.184.md` and plan S154 row cover MAINT-90 and MAINT-91.

### Preview loads that take long say what they wait on (S153)

Owner on 1.1.182 (2026-12-09, verbatim), about a picture on a local drive that showed Loading preview: "how come it needs time to render a png file in D:?", then "normally it is instantaneous, but some times it just gets stuck... maybe system overload". Measured by the product thread: such a picture reads in a few milliseconds and decodes in about a tenth of a second, and the 3D module's reader list loads in under 0.3 s the first time; the stuck case was not reproduced, so its cause is not known.

| ID | Required behavior and acceptance |
| --- | --- |
| PREVIEW-53 | Each preview load notes its steps and when each began (starting, downloading from the server, checking access, copying through the administrator session, choosing a viewer, extracting from the archive, checking a module, rendering), with the time a step waited for a worker thread noted as its own step. When a load is still running after 3 s, the preview replaces Loading preview with "Still loading... N s", the step it waits on and a Try again button that starts the preview over; the load is then logged once to `preview-timing.log` in the settings folder with the file name, the steps with their times and the worker threads (count, queued work, free). A load that ends after more than a second logs its outcome and steps too; quicker loads are not logged. The log keeps its last 500 lines once it passes 256 KB. Acceptance: `existing` checks on a fixture picture held at its first step that after 3 s the preview says how long and "Waiting for: starting" with Try again, that the log line names the file, the steps and the worker threads, that Try again starts the load over, that the finished slow load logs every step including the wait for a worker thread and the Images module, and that a quick load adds no line. |

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.183 | 2026-12-09 | Slow previews say what they wait for`, release notes `docs/releases/1.1.183.md` and plan S153 row cover PREVIEW-53.

### Folder sort carried down to subfolders (S152)

Owner on 1.1.181 (2026-12-09, verbatim): "why do I contantly have to sort each folder I go to? even when browsing down the same window... if I chose sort by modified time it should remember it". The pane remembered a sort only for the exact folder it was chosen in, so every subfolder opened by name again.

| ID | Required behavior and acceptance |
| --- | --- |
| BROWSE-16 | A folder without its own sort (and without a view profile, BROWSE-05) opens in the order remembered for the nearest folder above it, at any depth; with none above it, by name. A sort chosen in a folder is remembered for it only when it differs from the order it would take from above, so choosing a different order in a subfolder sets that subfolder (and the folders below it), and choosing the inherited order again drops its own. Folders above or beside the sorted one are unchanged. Acceptance: `existing` checks on fixture folders that a subfolder two levels down opens newest first after Modified is chosen above it, rows in that order, without a remembered sort of its own; that by name chosen in a subfolder is remembered and reaches the folder below it; that choosing the inherited order again keeps nothing; that the folder above stays by name; and that a path with nothing sorted above it and a shell place open by name. |

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.182 | 2026-12-09 | Sort order carried into subfolders`, release notes `docs/releases/1.1.182.md` and plan S152 row cover BROWSE-16.

### Start menu: pinned programs sorted by dragging (S151)

Owner on 1.1.180 (2026-12-09, verbatim): "I cannot drag&sort start menu pinned items?" The menu showed the pinned programs in the order of Windows' pin list but had no way to change it: Pin added at the end, and nothing moved.

| ID | Required behavior and acceptance |
| --- | --- |
| SAB-31 | A pinned program in Pathweft's Start menu is dragged up or down the pinned list to a new place, with a line showing where it lands; a program dragged from the recent programs, All Programs (in place or the flyout) or a folder (one shortcut or program file) and dropped on the pinned list or just below it is pinned at that place (one already pinned only moves). Resting a drag on Back in the in-place All Programs goes back to the pinned list. The order is written where Windows and StartAllBack keep it: StartPage2's Favorites records and their FavoritesResolve slots move together, byte for byte, and FavoritesChanges counts the change. A pin list in another shape is left alone and a notice says the order is kept. Dragged out of the menu, a program's shortcut is copied or linked, never moved. Store apps and documents cannot be dropped on the pinned list. Acceptance: `light-update` checks on a fixture pin list (a scratch registry key and folder, never Windows' own) that the list is read record by record with names at either byte alignment, a move to the top, to the end and onto its own place, the resolve data moving with its record and the change count, a program pinned between two pinned ones, a pinned one dropped again only moving, the insertion index and drop area, what can be dropped, and a list in another shape left unchanged. |

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.181 | 2026-12-09 | Sort pinned Start menu programs`, release notes `docs/releases/1.1.181.md` and plan S151 row cover SAB-31.

### Maintenance details and cards as proper UI (S150)

Owner on 1.1.178 (2026-12-08, verbatim), asking for an audit: "identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit (issue #46) found 15 areas; its first two are the Maintenance details pane, a single text box in every category, and the five overview cards whose summary is a " · " line cut off with "...". 1.1.179 did the Security check details and the Windows apps card; this stage does the rest of both.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-88 | The details under a selected row are labelled fields in every Maintenance category, as Security check's are (MAINT-86): the title is the row's name only; Status shows the state as a coloured chip (Accent for enabled, running, applied, installed or met; TransferWarn for needs review, access denied, unavailable, not met or set outside Pathweft; otherwise muted) followed by the row's facts as chips: Cleanup its size and a meter of its share of everything Cleanup found; Startup its type and scope; Services its startup type, recommendation and risk; Windows tweaks its recommendation, risk, goal and scope; Windows apps its source, version (installed → available when an update exists), My fork and size. Then Why (the guidance; Note for Windows apps), the row's details as fields (Cleanup: What, Found, Notes; Startup: Registry with its 32-bit view, Command, or Task, Triggers, Actions, or File; Windows tweaks: Changes; Services and Windows apps: an About line, every "Key: value" line as its own field without "Not available" values, later lines as Notes), Windows apps' uninstaller signature as a chip, and Action (what the action button does). Web addresses open in the browser. A package's details from its manager replace the row's own details when read, and keep the signature and action. Every value stays selectable text. Acceptance: `maintenance-packages` checks the fields and chips of a fixture row in Startup, Services, Windows tweaks, Cleanup and Windows apps, the plain title and one clickable homepage. |
| MAINT-89 | The Cleanup, Startup, Services, Windows tweaks and Security check cards show their breakdown as the Windows apps card does (MAINT-87): a thin bar with one segment per part sized by its count, and a legend of the parts that fit the card, then "+N more". Cleanup: the findings with a size, largest first, in accent shades. Startup: Enabled (Accent), Disabled (muted) and Needs review (TransferWarn). Services: Automatic, Manual, Disabled and Other startup types. Windows tweaks: Recommended (pending, Accent), Applied (NetworkAllowed) and Other. Security check: High not met (RiskHigh), Medium/low not met (RiskCaution), Met (NetworkAllowed) and Not read. The subtitle under the count is short ("enabled at startup", "start automatically", "recommended", "not met", "optional of N apps", and for Cleanup "N of M reviewed" until everything is reviewed, then "can be freed"); the card's tooltip keeps the full wording and lists every part. When the cards are compact the bar stays and only the legend is hidden (revises MAINT-87's compact rule). Acceptance: `maintenance-packages` checks the Startup, Services, Security check and Cleanup cards' value, subtitle, segments, legend start, fit and tooltip with fixture rows, and that compact cards keep the bar and hide the legend. |

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.180 | 2026-12-09 | Maintenance details as fields`, release notes `docs/releases/1.1.180.md` and plan S150 row cover MAINT-88 and MAINT-89.

### Security check reasons and the Windows apps card's managers (S149)

Owner on 1.1.178 (2026-12-08, verbatim), with a screenshot of Maintenance > Security check:

- "where does this library comes from and why don't we have a description of why each setting is recommended?"

With a screenshot of the Windows apps card, whose managers line ends in "Store app 13...":

- "you can do much better than this"

Product thread findings: the list is HardeningKitty's machine list (scip ag, MIT, vendor/HardeningKitty); its CSV has an ID, name, method, target, default, recommended value and severity, but no reason, so the details under a selected row showed only how the values were read. The card's line joined every manager into one text line, which the card's width cuts off.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-86 | Every Security check row the check evaluates has a short reason why its recommended value is recommended: Pathweft's own text (SecurityRationale.tsv, written from the reasons Microsoft's documentation, the Microsoft security baseline and the CIS benchmark give), by list ID. A registry row whose value a Group Policy template installed with Windows describes (%windir%\PolicyDefinitions, read only, in the display language or English) also shows that policy's name and the opening of its explanation. The selected row's details are fields, not a paragraph: Why, Windows (when there is one), Result (the state as a coloured chip: not met in TransferWarn, met in Accent, other states muted, then the severity as a chip and the current and recommended values), Checks (the registry value, service, task or Defender setting read) and Notes (how it was read and the Windows tweak that changes it); the source link opens the HardeningKitty project. Acceptance: `maintenance-packages` checks that all evaluated rows have a reason, that at least 100 registry rows get Windows' description on the test PC, that a row carries its reason, list ID and source, and that the selected row shows the five fields in order with its reason and severity. |
| MAINT-87 | The Windows apps card shows the installed apps per package manager (MAINT-85) as a thin bar with one segment per manager, sized by its count, in accent shades from the largest down, and under it a legend of the largest managers that fit the card's width, each after a swatch of its shade, with short names (Desktop for Windows programs, Store for Store apps) and "+N more" for the rest; nothing is cut off mid-word, and each segment and the card's tooltip list every manager. Bar and legend are hidden when the cards are compact. Acceptance: `maintenance-packages` checks one bar segment per manager, the short names, a legend that starts with the largest manager and fits its width. Revises MAINT-85's single text line. |

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.179 | 2026-12-08 | Why each security setting`, release notes `docs/releases/1.1.179.md` and plan S149 row cover MAINT-86 and MAINT-87.

### Folder preview: Windows' menu, opening, copying and dragging files (S148)

Owner on 1.1.177 (2026-12-08, verbatim):

- "For the folder previewer, could we enable context menus and other features?"

Product thread findings: the preview of a folder is a tree of its files and folders that only expands and shows tooltips; right-click, Enter, Ctrl+C and dragging do nothing there, and in the docked preview the window's own Enter and Ctrl+C acted on the pane's selection instead. The preview of an archive's contents uses the same tree, but its rows have no file on disk.

| ID | Required behavior and acceptance |
| --- | --- |
| PREVIEW-52 | In the preview of a folder (not an archive), a row acts as its file or folder: right-click, the Menu key or Shift+F10 opens Windows' menu for it, with Pathweft's Show in folder (the item selected in its folder, as from search) and Copy path above Windows' commands, and selects the row; right-click on empty space opens the folder's background menu (New, Paste and the rest). Enter or a double-click opens a file with Windows, started in its own folder; Enter on a folder expands or collapses it. Ctrl+C copies the row's file for pasting, and a row can be dragged out to another folder or app (copy, move or link). A row whose file is gone after a menu command or a drag leaves the tree. In the docked preview the window's own Enter, Ctrl+C and menu keys leave these keys to the tree. Archive previews keep their read-only tree. Acceptance: the appearance preview checks (`Invoke-AppearanceVerification.ps1 -PreviewOnly`) right-click a nested file's row and the tree's empty space and checks Windows' menu for that file with Show in folder and Copy path and the folder's background menu, checks that the window's shortcuts leave Enter, Ctrl+C and Shift+F10 to the tree and only there, and that Enter opens the file in its own folder through a test hook (no program is started). |

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.178 | 2026-12-08 | Folder preview actions`, release notes `docs/releases/1.1.178.md` and plan S148 row cover PREVIEW-52.

### Windows apps: toggles that survive a refresh, one row per program, and counts per package manager (S147)

Owner on 1.1.176 (2026-12-08, verbatim):

- "The Windows App widget should likely be updated to show how many binaraies  of each package are installed"
- "not only the toggle still doesn't work for uninstall, the selection gets reset on its own"
- "after the rest the uninstall button got enabled"
- "so something in the refreshing pipeline is interfering with the already installed packages"
- With a screenshot of Installed searched for [a package]: one program listed twice, once as a desktop program with no version and once as its WinGet package with version Unknown.

Product thread findings: the Installed view first shows the Windows scan's rows, and when the package managers' lists arrive (and again after every queue operation) it rebuilds every row with its toggle off, so the toggles and the highlighted rows were lost; while that reading runs, Uninstall is disabled, so it only came on after the reset. WinGet entries attach to a Windows program by product code, registry key, package ID or the same name and version; a program Windows reports without a version, listed by WinGet with an unknown version, matched none of them and showed twice, which also counted it twice. The Windows apps card showed only optional preinstalled apps and the Windows scan's count.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-83 | When the Installed, Updates or Discover rows are rebuilt in the same view (the managers' lists arriving, the refresh after a queue operation), every row keeps its toggle and the highlighted rows stay highlighted; rows that were not shown before take the view's default. Uninstall acts on them as soon as the reading is done. Acceptance: `maintenance-packages` toggles an npm app and highlights another row, rebuilds the Installed rows, and checks that the new rows carry the toggle and the highlight and that Uninstall stays on. |
| MAINT-84 | A WinGet entry with an unknown version attaches to the Windows program with the same name (and a Windows program with no version to the WinGet entry with the same name), after the existing product code, registry key, package ID and name-and-version matches, so the program is one row. Acceptance: `maintenance-packages` merges a no-version Windows program with a same-named WinGet entry of version Unknown into one row carrying the WinGet ID. |
| MAINT-85 | The Windows apps card adds a line with how many installed apps each package manager has, largest first (for example "WinGet 120 · Desktop program 80 · npm 14"); Windows programs and Store apps that no manager handles count under their own kind, and the card's installed count and tooltip use the same list as the Installed view. The overview starts the managers' reading for it and opening Windows apps reuses that reading; the line updates after every queue operation and is hidden when the cards are compact. Acceptance: `maintenance-packages` checks that the card's line equals the per-source counts of the Installed list and that they add up to it, and the counting of attached and unattached programs. |

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.177 | 2026-12-08 | Toggles that stay`, release notes `docs/releases/1.1.177.md` and plan S147 row cover MAINT-83, MAINT-84 and MAINT-85.

### One queue card per operation, unknown-version updates, and the media seek crash (S146)

Owner on 1.1.174 (2026-12-08, verbatim):

- With a screenshot of the operation queue showing three cards for one package (a failed update, its uninstall and its install): "do we really need multiple lines instead of a single one for [a package]?"
- After a crash while previewing media: "Crash"
- With a screenshot of Discover search results: "which of these packages?"

Product thread findings: the queue gave every follow-up step, retry and resolution its own card, so one update that needed uninstall-then-install showed as three operations and one failure, and the Windows apps status line counted them that way. The crash was the media preview's seek: dragging the seek bar to the very start sent a position such as `1E-05`, which the player refuses (a minus sign after the sign), and the refusal ended Pathweft. In Discover, a result's details called its version "Installed version" although it was not installed. WinGet updates were listed including apps whose installed version WinGet cannot read ("Unknown"), so those apps are offered as an update every time and updating them reinstalls them; one such update left a package uninstalled on 1.1.172.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-81 | An operation the owner starts keeps one card in the operation queue. Uninstall-then-install, Install after a failed update, the running-app choices and Retry replace that card instead of adding cards; the card keeps the started operation's description (for example "WinGet · Update · 1.0 → 2.0"), shows the current step ("Step 1 of 2: removing 1.0", "Step 2 of 2: installing 2.0") while it runs, and keeps every step's output. A failed removal offers uninstall-then-install again. Acceptance: `maintenance-packages` checks that uninstall-then-install ends as one succeeded card carrying the update and both steps' output, and that Install after a failed update takes the update's card. |
| MAINT-82 | Updates leaves out WinGet apps whose installed version is unknown unless the owner turns on "Include apps whose installed version is unknown" in the Windows apps filter pane (off by default). Discover's details call a result's version "Version", not "Installed version". Acceptance: `maintenance-packages` checks the default setting, the filter with the setting off and on, and both detail labels. |
| PREVIEW-51 | The media preview sends seek positions as plain decimals, so dragging the seek bar to the very start no longer ends Pathweft. Acceptance: the `existing` suite sends the near-zero position to the real player for every playback input without an error, and checks the formatting. |

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.176 | 2026-12-08 | One card per update`, release notes `docs/releases/1.1.176.md` and plan S146 row cover MAINT-81, MAINT-82 and PREVIEW-51.

### Uninstalling toggled and package-manager-only apps (S145)

Owner on 1.1.174 (2026-12-08, verbatim), with a screenshot of Installed showing one npm package toggled on and Uninstall greyed out: "uninstall not available? Winget sync issue".

Product thread findings: not a WinGet issue. Installed's Uninstall followed only the highlighted rows, not the toggles the owner uses to choose them, so a toggled row left it disabled (Ignore updates and Mark as my fork likewise); and Uninstall ran only Windows' uninstallers, so an app known only to a package manager (npm, pip, Cargo, .NET tools, PowerShell modules) had no way to be uninstalled from Pathweft even when highlighted.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-79 | On Installed, Uninstall and the row actions follow the toggled rows, or the highlighted rows when none is toggled, and update as toggles change. Uninstall sends apps that are in the Windows apps list to their own uninstallers as before (MAINT-34/35) and apps known only to a package manager to that manager's uninstall in the operation queue. Acceptance: `maintenance-packages` checks that with nothing chosen Uninstall is off, toggling an npm app turns it on, and the npm app is routed to the package-manager uninstall, not the Windows uninstallers. Help, `whatsnew.txt` (CRLF) top entry `## 1.1.175 | 2026-12-08 | Uninstall what you toggle`, release notes `docs/releases/1.1.175.md` and plan S145 row cover MAINT-79. |

### Discover after an install, separator searches and the status line (S144)

Owner on 1.1.173 (2026-12-08, verbatim), with screenshots of Discover after searching a hyphenated name and installing a result: "why after a few seconds it updated and now it appears as \"not updated\" or something similar?"; then "I mean, the result I installed still apears in Discover".

Product thread findings from the screenshots: the installed result stays in Discover with nothing saying it is installed; the status line under the table still says "no changes made" after the install; the card reads "Succeeded — Succeeded."; and WinGet matches the query literally, so the hyphenated name found nothing there while the joined name finds the package that had been removed, leaving only npm's loose matches.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-78 | Discover has a Status column: a result whose manager and ID are in the installed list shows "Installed <version>" (its details say it is already installed and where to update or uninstall it), others "Available"; it follows the installed list as operations refresh it. A search that a manager answers with no results and no failure is retried once with the query's separators (hyphen, underscore, dot, space) removed. The Windows apps status line counts the operation queue's changes ("N items · 1 change made", with failures) instead of always "no changes made", and updates as operations finish. A queue card does not repeat its state when the message only restates it. Acceptance: `maintenance-packages` searches a hyphenated name WinGet does not match, gets the joined name's result and sees it marked "Installed <version>"; checks the card line and the status line texts. Help, `whatsnew.txt` (CRLF) top entry `## 1.1.174 | 2026-12-08 | Discover shows what is installed`, release notes `docs/releases/1.1.174.md` and plan S144 row cover MAINT-78. |

### Updates that leave the app removed, running apps and WinGet's other update failures (S143)

Owner on 1.1.172 (2026-12-07, verbatim), with a screenshot of the operation queue: "Not sure how critical is [a package] but the installer made me remove the old version and never ran again... so puff!"; then "Yes please, review also the other issues and see how the can be handled. For example, for a running app it should ask between updating and restarting the app or monitor for closure and continue to the next update".

Product thread findings from the owner's WinGet logs for that batch (read only, package names kept private):
1. 0x8A150006: the package's upgrade removes the previous version first; WinGet started the old uninstaller and, a second later, the new installer, which failed (exit 2). The uninstall then finished and nothing was left installed, while the card only offered Retry.
2. Two Store (MSIX) apps were running: the deployment failed with 0x80073D02 ("the following apps need to be closed"), yet WinGet exited with success, so the queue reported them done while the old version stayed installed. For one of them the app to close is a differently named package from the same publisher.
3. 0x8A15005F on an update: WinGet asked for an install folder, which Pathweft knows from the installed app.
4. 0x8A150014 on an update: WinGet found no installed app by the ID it lists for it, while it still finds it by its exact name (by name it then reports a newer version with another installer type, 0x8A15008E, already handled by MAINT-71).
5. 0x8A15008E on three more updates: handled by MAINT-71.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-74 | When an update fails and the package is no longer installed afterwards (a complete installed list without it, matched by ID, truncated ID or name), the card says "The old version was removed, but the new version did not install. Install it to restore the app." and offers "Install <new version>" instead of Retry; it installs the new version with the same options and refreshes the lists. Acceptance: `maintenance-packages` fails an update whose package is not listed afterwards, checks the message and the offer, and checks that the offer runs one install. |
| MAINT-75 | A running app is handled instead of failing silently: an update that fails as in use (0x8A150101, 0x8A150103, 0x8A150111, 0x8A150052, 0x80073D02 or "need to be closed"), or that WinGet reports done while the app is running and the installed list still shows the old version, is a failure naming the running app, with two offers when Pathweft finds the app's processes (processes running from the app's install folder, or from the Store package with the same name, or with the same version and publisher prefix): "Close, update and reopen" asks the app's windows to close (as their close button would, never ending a process), waits up to 15 seconds, updates and then reopens what it closed (Store apps by their app ID); if the app does not close, the card says so and offers both again. "Update when it closes" waits without holding a queue slot, so the next updates run meanwhile, shown as "Waiting for the app to close" and counted as waiting in the queue summary, and updates once the app's processes are gone; it can be cancelled. Installs and uninstalls that fail as in use keep the plain Retry. Tests never look at, close or open real apps. Acceptance: `maintenance-packages`, with a stand-in for the running apps, checks a reported success that kept the old version, Close, update and reopen (closed once, reopened, then updated), and Update when it closes (waits, another operation runs meanwhile, then it updates). |
| MAINT-76 | A WinGet update that needs an install folder (0x8A15005F) is retried once, without asking, in the folder the app is installed in, when Pathweft knows it; otherwise, or if that fails, "Choose folder, then install" (MAINT-71) stays. Acceptance: `maintenance-packages` checks the retry with `--location` set to the app's folder. |
| MAINT-77 | A WinGet update or uninstall that fails because WinGet finds no installed app by its ID (0x8A150014) is retried once by the app's exact installed name (`--name <name> --exact`, the name checked by the administrator worker), whose result is then shown with its own resolver. Acceptance: `maintenance-packages` checks the retry by name. Help, `whatsnew.txt` (CRLF) top entry `## 1.1.173 | 2026-12-07 | Update fixes for running and removed apps`, release notes `docs/releases/1.1.173.md` and plan S143 row cover MAINT-74 to MAINT-77. |

### Windows apps says it is checking while the managers list, and the maximized picture window (S142)

Owner on 1.1.171 (2026-12-07, verbatim), with a screenshot of the Updates tab: "Everything is up to date while also saying the it is loading the data"; and later "Pathweft just crashed".

Product thread finding: the Maintenance panel shows the Windows apps table as soon as the Windows scan finishes, while the package managers' lists are still running; the empty Updates list was then reported as "No updates / Everything is up to date". The crash (Windows event log, read only): a double-clicked picture showed the preview's floating window again after it had been hidden while maximized; WPF refuses to show a window that is maximized and not activated (InvalidOperationException in MoveHost), which ended Pathweft.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-73 | While the package managers' lists are loading (from the start of the managers' work until their lists arrive), an empty Updates tab says "Checking for updates…" and an empty Installed tab "Reading installed packages…", never "No updates" or "No packages found"; the status line says "Checking package managers for updates…". "No updates" appears only after the lists arrived empty. Help, `whatsnew.txt` (CRLF) top entry `## 1.1.172 | 2026-12-07 | Windows apps loading state`, release notes `docs/releases/1.1.172.md`, plan S142 row. Acceptance: `maintenance-packages` checks the Updates banner while loading and after an empty result. |
| PREVIEW-50 | A floating preview window hidden while maximized shows again maximized without ending Pathweft: it is shown activated, then Pathweft's window takes the keyboard back so the arrows keep browsing; release notes and `whatsnew.txt` say so. Acceptance: `browse-120` maximizes the hidden picture window, double-clicks a picture and checks the window is shown, maximized and not set to activate on later shows. |

### Operation queue, administrator session, update resolvers and the audit fixes (S141)

Owner on 1.1.169 and 1.1.170 (2026-12-07, verbatim):
1. "When this last release is ready, consider doing a performance & style audit with several Gemini Neon agents at medium effort"
2. With a screenshot of Windows apps' operation queue: "we can do better here, this looks like a blurb of text instead of a proper UI with progress bars, color conding and everything else"
3. "why is the update manager to using the admin pipeline from pathweft? Why do I always have to remember you using it?"
4. "Also, check later the current update bugs and consider adding resolvers ("A newer version was found, but the install technology is different from the current version installed. Please uninstall the package and install the newer version.")"

Product thread findings: WinGet operations went through Pathweft's administrator session only with Run as administrator or machine scope, so each installer raised its own UAC prompt. The owner's WinGet logs (read only, package names kept private) end with 0x8A15008E (an update with another install technology), 0x8A15005F (install location required) and 0x8A150052 (a portable package whose link could not be replaced while the app ran). The audit's 77 findings were checked against the source by the product thread; the confirmed fixes that need no redesign ship here, the rest are tracked in issues #41-#44, and live progress for administrator-session operations in #45.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-69 | Windows apps' operation queue is a panel, not text: a header "Operation queue" with a summary (running, queued, done, failed, skipped or cancelled), Cancel all, Clear finished and Hide/Show; an overall progress bar (accent, red when something failed, green when all finished); one card per operation with a state stripe, icon and colour (running accent, waiting and restart and blocked amber, done green, failed red, cancelled and queued muted), name, manager, action and version change, a status line, a percentage and progress bar from WinGet's progress lines (pulsing when no figure is known), the output on demand in a themed box, and the Cancel, Retry and resolver buttons. Progress-only lines stay out of the output; the output is capped. Running first, then queued, then finished newest first. Acceptance: `maintenance-packages` checks progress parsing, progress kept out of the output, cards and the summary. |
| MAINT-70 | WinGet installs, updates and uninstalls go through Pathweft's administrator session by default, so installers never raise their own UAC prompts; only a package known to be installed for the current user only (user scope, or installed inside the user profile) runs without it, and the User scope option keeps it unelevated. Acceptance: `maintenance-packages` checks the elevation decision cases and that queue operations took the administrator-session path (in-process under the test fixture). |
| MAINT-71 | Known WinGet failures offer a resolver: a newer version with another install technology (0x8A15008E or WinGet's message) offers "Uninstall, then install" (uninstall, and only when that succeeded install the new version with the same options); an install that needs a folder (0x8A15005F) offers "Choose folder, then install", which retries with the chosen folder (`--location`, checked as a full path by the administrator worker); an app or file in use (0x8A150052, 0x8A150101, 0x8A150103, 0x8A150111) says to close the app, then retry. Acceptance: `maintenance-packages` checks each resolver against the fixture. |
| AUDIT-01 | The audit's confirmed performance fixes: preview viewers found off the UI thread, one database snapshot per preview, referenced files in one row, the PDF document loaded once per file with cancellable rendering, Office pages and HTML profile cleanup off the UI thread, the 3D viewer resized on size and DPI changes only, the OCR language list read once, one Markdown pipeline; network polls refresh only the network card, cards turn only their last minute into points, the saved-changes file read only when Restore shows, the Protect load cancelled and readers disposed on close, Columns drawn once per load, process rows added through a set, scope rows rebuilt only when they change, one service manager handle per list, Cleanup without the saved-changes read, the security-check count computed once, Windows apps reloads cancelled with the panel, its query normalized once and its folder check on click; the selection footer without folder totals, stat cards not computed while hidden, the second attribute read skipped for files that are not archives, one view refresh for sort, groups and filter, the shell notification PIDL freed and deregistered on close, version reads batched, nested collapse through a set. Acceptance: debug build; existing, modes, workflows-22 and maintenance-packages scenarios unchanged. |
| AUDIT-02 | The audit's confirmed style fixes: three missing palette colours, themed text boxes and password boxes in the binary, certificate and archive password views, the Bare caret, theme-following marker count, speed chart axis and grid and inactive pane edge, themed hover on tab close, the Protect switch knob on the right when on and readable in High Contrast, accent focus and selection, success, warning and error colours from the theme in tool reports, rename preview and content badges, Markdown and ebook accents, Ghost and Tab buttons that honour their padding, and accessible names for New tab, Back, Forward, Up, the breadcrumb chevrons and tab close. Acceptance: debug build; existing scenarios; captures inspected. |
| MAINT-72 | Help (Windows apps section) and `whatsnew.txt` (CRLF) top entry `## 1.1.171 | 2026-12-07 | Operation queue, admin session and update fixes`; release notes `docs/releases/1.1.171.md`; plan S141 row; issues #41-#45 for the deferred findings. Acceptance: repo inspection and the release checks. |

### Resizable picture in picture and browsing arrows (S140)

Owner on 1.1.168 (2026-12-07, verbatim):
1. "When the previewer is in PiP mode, can we make that window resizable?"
2. With a screenshot of the floating preview window: "I am clicking on the back and forward buttons in the image previewer and it is not moving on to the next file"

Product thread findings: the picture-in-picture card's size is computed from its pane (at most 400 by 320) and cannot be changed. The header arrows beside Mark are OPUS-08's previous and next *marked* image; with nothing marked they only report "No marked images", and they are hidden for files that are not images. The owner's earlier direction for the preview window still applies: "so that the arrows still allow me to browse other files without having to go back and forward".

| ID | Required behavior and acceptance |
| --- | --- |
| PREVIEW-47 | The picture-in-picture card can be resized: it stays anchored to the pane's bottom right, and its top-left corner, top edge and left edge are drag grips (shown only in picture in picture). The size is at least 220 by 160 and never larger than the list, is saved (`pipwidth`, `pipheight`; 0 = automatic) and used for every picture-in-picture card, and comes back when the pane is wide enough again. A double-click on a grip returns to the automatic size. Docked and floating-window modes are unchanged. Acceptance: the `modes` scenario drags the corner and an edge, checks growth, the smallest size, the saved values, clamping in a narrow pane, restoration, the double-click reset and no grips in the floating window. |
| PREVIEW-48 | The preview's arrows browse files: while no file of the listing is marked, they select the previous or next file of the listing (folders skipped, stopping at the first and last file; tooltips `Previous file` / `Next file`), and the preview follows in every mode, including the floating window. They are offered for any file, not only images. With marked images in the listing they keep OPUS-08's behaviour (`Previous marked image` / `Next marked image`). Acceptance: `workflows-22` clicks the arrows in the floating window with nothing marked and checks the selection, the preview, the stop at the first file and the switch back to marked images. |
| PREVIEW-49 | Help (Preview and Mark images entries) and `whatsnew.txt` (CRLF) top entry `## 1.1.170 | 2026-12-07 | Resizable picture in picture and browsing arrows`; release notes `docs/releases/1.1.170.md`; plan S140 row. Acceptance: repo inspection and the release checks. |

### Windows apps fixes and automatic fork detection (S139)

Owner on 1.1.168 (2026-12-07, verbatim; private names redacted), with two screenshots of Windows apps:
1. "Windows App took a while to load, and this time as well the Filters panel was enabled from the start."
2. "The top left toggle is rendering cut off. Also [a VPN client] appears as an available update which likely will conflict with [the owner's fork of it], can you verify that and think of a way to autodetect this type of situation?"

Product thread findings on the owner's PC (read-only; names kept private): the fork installs inside the VPN client's folder under another publisher, and it has replaced the client's own service and command-line programs with builds that carry no version stamp, while the client's Windows Installer registration still records its own version. A package-manager update would reinstall the client's files over the fork. The filter pane opened because its default was open; the owner's "closed" choice was saved 27 seconds after the screenshot. The header toggle is 40 px wide in a 52 px column whose header padding left 30 px. The load runs the Windows apps scan, then manager detection and installed lists, then the update lists, one after another.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-64 | The Windows apps filter pane is closed until the owner opens it; the saved choice is kept. Acceptance: `maintenance-packages` checks a profile that never opened it shows the pane closed. |
| MAINT-65 | The Updates and Discover select-all toggle is shown whole in its header column (header padding follows the column's own padding; the select column is wide enough for the toggle). Acceptance: `maintenance-packages` measures padding plus toggle within the column width. |
| MAINT-66 | Windows apps loads faster: manager detection and the managers' installed and update lists start when the category opens, alongside the Windows apps scan, and the installed and update lists run at the same time; the merge with the scan, the fork and ignore gate and the details are unchanged. Acceptance: `maintenance-packages` checks a load that used the early work gives the same Installed and Updates lists as one that did not. |
| MAINT-67 | Automatic fork detection for every offered update attached to a desktop app: (A) another publisher's app is installed inside the app's folder (its install location, or for Windows Installer apps the folders of its components' key files, never shared Windows or Common Files folders or a drive or Program Files root); or (B) a Windows Installer app's own `.exe` key file on disk has no version stamp although the installer recorded one. A finding is added once to My forks (manager and exact package ID, note starting `Found automatically:` with the reason), the update is held from Updates and the badge, and a warning names it. The existing gate then refuses it at queue, start and in the elevated worker. Removing the entry in My forks keeps it removed (`packages-forks-detected.json`). The installer database is only read. Acceptance: `maintenance-packages` with owned fake apps and files covers both rules, a same-publisher add-on and a stamped file not flagged, the gate and elevated worker refusal, and removal staying removed. |
| MAINT-68 | Help (Windows apps section) and `whatsnew.txt` (CRLF) top entry `## 1.1.169 | 2026-12-07 | Windows apps fixes and fork detection`; release notes `docs/releases/1.1.169.md`; plan S139 row. Acceptance: repo inspection and the release checks. |

### Windows apps package manager (S138)

Owner direction (2026-12-07, verbatim; private names redacted):
1. "Consider if UnigetUI could fit inside our product and which features would be relevant. The main issue I have with UnigetUI is its tendency to override our custom forks if we don't create exceptions/disable the update pipeline in the tool. And the requirement to leverage UAC permissions which we already have granted in Pathweft."
2. "do you realize that UniGet UI is a package manager that supports around 8 different sournces? How are you suggesting only to uspport WinGet?"
3. "I agree on the Pathweft own page, but I think the UniGetUI layout search/updates/isntalled/bundles (I don't need bundles) and settings structure make it a good candidate not just an inpiration source. I would like you to test the craft anything skill to integrate it following our standard procedure to overhaul `Maintenance - Windows apps` and the settings page."

Owner decisions (2026-12-07): legal "Clear; reuse adapters" (UniGetUI MIT adapters only; UI and settings are Pathweft's own WPF); scope "Accept as proposed"; two releases: **P1a (S138)** covers the Discover / Updates / Installed views, nine package managers, operations queue, typed administrator-session elevation, and a minimal editable fork list with hard gate; **P1b (a later stage; S139 became the 1.1.169 fixes)** covers full fork recognition, native pins, fork release notifications, Settings "Packages" group, and scheduled checks.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-50 | Windows apps gains three views selected from a tab strip at the top of the category in Pathweft's tab style: **Discover**, **Updates** (with a count badge showing the full count of offered updates, hidden at 0 and `99+` above 99), and **Installed** (default). No Bundles. The Overview Windows apps card keeps its meaning and preserves the S137 card-enable fix. Acceptance: tab switch, badge count/hiding/99+, default Installed view, and S137 card behaviour verified in `maintenance-packages`. |
| MAINT-51 | Each view uses the Maintenance virtualized `ListView` with header sort, details well and action row. Columns: checkbox (tri-state select-all over filtered rows), Name, ID, Version, New version (Updates only), Source (manager + bucket/feed); Installed keeps Publisher, Size and Installed. Versions sort numerically, sizes numerically, unknown values last; sort per view persists and resets via Settings Reset. Collapsible left filter pane (remembered open/closed) with Sources tree (cascading parent checkbox, All/Clear), search modes (`Name or ID`, `Name`, `ID`, `Exact`), `Case sensitive`, `Ignore special characters` (on), and `Search as I type` (on; Discover searches on Enter). Details well reports description, homepage, publisher, author, licence, ID, manager/source, installed/available versions, installer type/URL/hash, release notes link, dependencies, and `"Not available"` for missing fields (keeping S47b details for desktop apps). States: loading, empty (`No packages found` / `No updates` + `Everything is up to date` / `No package matches the filter`), no-manager-ready (`No package managers were found` + supported managers list), and partial-failure warning banner; Updates and Installed show last-load time; Enter opens details well. Acceptance: verified in `maintenance-packages` across all states, filters, sorts and details fields. |
| MAINT-52 | Nine package-manager adapters behind one Pathweft interface (`detect`, `search`, `list installed`, `list updates`, `details`, `versions`, `install`, `update`, `uninstall`): **WinGet** (system `winget.exe` CLI only, column-offset table parser), **Scoop**, **Chocolatey**, **npm** (global), **pip** (`python -m pip`, `--user` option), **Cargo** (crates.io source builds only; non-crates.io installs listed without updates), **.NET Tool** (global), **Windows PowerShell 5 modules**, and **PowerShell 7 modules**. Arguments passed strictly as an argument list through `MaintenanceProcess` (job object, tree cancel, UTF-8 capture, 120 s listing timeout, no mutation timeout). Nonzero exit or unparsable output marks that manager incomplete (never an empty accurate list). Never produce any manager's "all" update form (`winget upgrade --all`, `choco upgrade all`, `scoop update *`, `npm update -g` without names, `Update-Module` without `-Name`, `cargo install-update -a`). Acceptance: per-manager fixture parsing, edge cases (localised WinGet, truncated ID, Scoop `<auto-generated>`/global, Chocolatey pinned, npm alias, Cargo git-source, PowerShell 5), and no-`all` assertion in `maintenance-packages`. |
| MAINT-53 | Readiness and enable: managers are detected on page load (no background polling). The Sources pane lists every supported manager with its state (`Ready · version`, `Not found`, `Disabled`) and a per-manager Enabled checkbox saved in Pathweft settings (default enabled when found). Discover provides a **Search in** selector defaulting to all ready managers. Installed keeps S47b rows (desktop programs, Store apps, Scoop, Chocolatey) and attaches matching WinGet IDs/sources without duplicating rows; unmatched WinGet and other manager rows appear with their manager as Source. Acceptance: detection states, enable persistence, `Search in` filtering, and WinGet-to-desktop deduplication verified in `maintenance-packages`. |
| MAINT-54 | Per-view actions only: Discover (`Install`, `Install selected`, supported variants `as administrator`/`interactive`/`skip hash`, `Install options…`); Updates (`Update`, `Update selected` starting checked, variants, `Update options…`, `Ignore updates`, `Skip this version`, `Pause updates…` 1 d..12 mo, `Manage ignored updates…`, `Mark as my fork`, `My forks…`); Installed (`Uninstall…`/`Uninstall selected…` keeping S47b flow for desktop/Store/Chocolatey and `Find leftovers…`, `Update` when offered, `Ignore updates`, `Mark as my fork`/`Unmark`, `My forks…`, `Open install location`). Every mutation requires confirmation naming each package, manager and target version (with S47b no-Restore wording on uninstall). Acceptance: per-view action visibility and confirmation checks in `maintenance-packages`. |
| MAINT-55 | Native Pathweft WPF Options dialog (cloned from Pathweft's dialog/Settings styles in dark and light): scope, version (from manager list where supported or validated text), architecture, Run as administrator, Interactive, Skip hash check, Include pre-releases (each shown only where supported). Chosen options are remembered per package for later updates and cleared by Reset. No custom-argument field and no pre/post commands. Acceptance: options persistence, reuse on later update, Reset, validation, and dark/light captures in `maintenance-packages`. |
| MAINT-56 | Operation queue panel under the table: one row per operation showing package, manager, action, state (`Queued`, `Waiting for Windows Installer`, `Running`, `Succeeded`, `Failed`, `Cancelled`, `Restart required`, `Not run: marked as your fork`, `Not run: updates ignored`) and expandable live output. Serialized one operation at a time per manager and one overall in P1a (configurable concurrency parameter). Cancel stops queued items or kills running process trees. Failed/cancelled items offer `Retry`, `Retry as administrator`, `Retry interactive`, `Retry skipping hash` where applicable; no automatic retry. After a succeeding mutation, the affected manager's list refreshes. Restart-required codes (3010/1641/WinGet restart) show `Restart required` and never restart Windows. Installer-busy (1618) shows `Another installation is running` with Retry; WinGet/Chocolatey wait cancellably up to 10 min with `Waiting for Windows Installer` while MSI is busy. Acceptance: serialisation, cancel queued/running, retry variants, restart-required, installer-busy, and MSI-wait checks in `maintenance-packages`. |
| MAINT-57 | Elevation through Pathweft's existing `AdministratorSession` (`MaintenanceClient().Start(..., elevated: true)`) with typed request `package-operation`. User-scope operations run unelevated; Chocolatey mutations, Scoop `--global`, WinGet machine/admin/admin-retry, PowerShell AllUsers, and explicit admin requests use `package-operation`. Request carries only typed data (manager enum, package id, operation, vetted options); the elevated worker validates every field against allow-lists/regexes, resolves the manager executable itself, builds the argument list itself, runs through `MaintenanceProcess`, and re-applies the fork/ignore gate from the profile before executing. Cancelled UAC reports `Administrator permission cancelled. Nothing changed.` Existing `uninstall-app` stays unchanged. Acceptance: malformed/injection/unknown-field/unknown-source rejections and valid argv checks in `maintenance-packages`. |
| MAINT-58 | Minimal editable **My forks** list stored in the Pathweft profile (`packages-forks.json`, empty by default): entries with manager (or `Any`), exact package ID, and/or install folder (prefix match), plus note. Editable via **My forks…** dialog (cloned from Pathweft's dialog styles in dark and light) and prefilled via `Mark as my fork` / `Unmark`. Forked rows show a `My fork` tag in Installed. Acceptance: fork persistence, UI dialog dark/light captures, and `My fork` tag verified in `maintenance-packages`. |
| MAINT-59 | Shared hard gate for forks and ignores checked at three points: (1) list build (hidden from Updates and badge), (2) queue enqueue, (3) operation start (including inside the elevated worker). Marking a fork, permanent ignore, skip-version or pause immediately drops the row from Updates and recounts the badge. Refuses install and update of matching forks and refused updates for active ignores (permanent, skip exact version, pause until expiry). Queue reports refusals as their own states (`Not run: marked as your fork` / `Not run: updates ignored`), never `Failed`, and a fork refusal gets no Retry. Uninstall of a fork is allowed after confirmation noting it is marked as a fork. Chocolatey natively pinned packages are not offered. Acceptance: UI-level immediate drop/badge recount, queue/start/worker refusals, refusal state & no-Retry, ignore/skip/pause expiry, and fork uninstall confirmation verified in `maintenance-packages`. |
| MAINT-60 | `HelpWindow.xaml.cs` documents the three Windows apps views, nine managers, options, queue, administrator-session elevation, My forks, ignored updates, and that nothing updates by itself. Acceptance: verified by `HelpWindow` source and `--selftest`. |
| MAINT-61 | `whatsnew.txt` top entry (CRLF) headed `## 1.1.168 | 2026-12-07 | Windows apps package manager`; `docs/SPECIFICATION.md` S138 section (`MAINT-50..MAINT-63`); `docs/IMPLEMENTATION-PLAN.md` S138 stage row; `docs/THIRD-PARTY-NOTICES.md` and `vendor/UniGetUI/` (`License.txt` + `source-manifest.json` with SHA-256 hashes of all adapted files). Acceptance: verified by repo inspection, Release `--selftest`, and packaged checks. |
| MAINT-62 | Debug-only fake runner (`PATHWEFT_PACKAGES_FIXTURE`) intercepts every manager call with canned fixture output and records mutations without running real managers; launching any real manager under the fixture fails the test; Release builds exclude the fixture hook (verified by `PackagedChecks`). `MaintenancePackagesVerification.cs` covers all nine adapters, edge cases, WinGet attachment, search/filter/sort, fork/ignore hard gate, elevated request validation, queue serialisation/cancel/retry/restart/MSI-wait, and no-`all` invariant. Acceptance: `maintenance-packages` scenario and `PackagedChecks` pass with exit 0. |
| MAINT-63 | Visual verification captures in dark and light themes at 100% and 150% scale and narrow width: Discover, Updates, Installed, Options dialog (dark & light), My forks dialog (dark & light), and Queue, kept strictly in private scratch (never committed or quoted publicly). Acceptance: captures generated by `maintenance-packages` and visually inspected for contrast, layout, and Pathweft style parity. |

### Read-only MCP expansion (S48)

Owner direction (plan, after S47 and before S12): extend the existing explicit stdio
`--performance-mcp` server so a client can read Maintenance, file metadata and boot and
change history as well as performance. MONITOR-12 and ACTIVITY-05 constraints still apply.
The S48 release also carries the process table corrections MONITOR-24 and the Office
preview fix PREVIEW-39 (issue #4).

| ID | Required behavior and acceptance |
| --- | --- |
| MCP-01 | One server, same entry point (`Pathweft.exe --performance-mcp`), renamed "Pathweft" in serverInfo; existing tool names and results are unchanged. Every new tool is read-only, except the review-gated write tools of MCP-11 (spec 1.177): it never applies, restores, deletes, uninstalls, moves or writes anything outside Pathweft's own temporary review files, which it removes before replying. No elevation prompt, WPF window (except MCP-11's review windows), sampler, network listener, Everything restart or MCP client configuration. Inputs are validated against a closed schema; output is bounded (`limit` 1..500, default 100) with total and truncation reported; failures are structured tool errors, and data that needs administrator rights is read through the administrator session (MCP-06) or, without one, reported as unavailable, never guessed. Requests run one at a time; closing stdin cancels the running one and ends the server. |
| MCP-02 | Maintenance. `get_maintenance(category)` for Startup, Services, Windows tweaks, Windows apps and Security check returns the same rows the Maintenance tab shows: id, name, scope, state, recommendation, goal, risk, publisher/version where present and the one-line summary. Cleanup returns each target with its size and file count from Everything's index (folder sizes where indexed, otherwise the sum of the matching indexed files, e.g. `thumbcache_*.db`), answering in about a second; only a target Everything does not index, or a package-manager cache sized by its own tool, is measured directly, and the row says which method was used. This is a size report, not the exact deletion review the tab performs before cleaning. `get_maintenance_changes` lists Pathweft's journal of applied changes (id, kind, phase, what original settings it saved and whether they can be restored; the journal records no times). No action tools. |
| MCP-03 | Files, metadata only. `list_folder(path)` returns entries (name, folder/file, size, modified, attributes) sorted folders-first then name. `get_file_details(path)` returns size, created/modified/accessed times, attributes, link target, file and product version, product, company and description for executables. `get_folder_size(path)` returns the indexed size when Everything indexes folder sizes, otherwise Pathweft's cached size when it is still current for the folder's modification time, otherwise unknown; it never starts a full scan. `search_files` is at least as capable as the installed everything-search skill (es.exe): the full Everything search syntax passed through unchanged (wildcards, `path:`, `parent:`, `ext:`, `size:`, `dm:`/`dc:`, `regex:`, boolean operators and functions), match-path, case, whole-word and regex switches, sort by name, path, size, extension, created or modified in either direction, `offset` paging over the full result set with the total reported, and per result the full path, file or folder, size (indexed folder sizes for folders), created and modified times and attributes. It reports when Everything is missing, busy or not answering, and never restarts it. File contents are never read. Paths must be absolute local or UNC; access errors are reported per path. |
| MCP-04 | Boot and changes. `get_boots` returns recorded Windows starts (time, seconds to desktop, settled seconds, startup app count, what slowed it and by how much). `get_system_changes` returns Windows updates and driver/feature changes from Windows' logs plus the installed-app changes Pathweft has already saved; it does not take a new installed-app baseline. `get_insights` returns the same derived findings as the Insights view (memory pressure, large memory holders, sustained CPU, slower startup). All three take `last_minutes` or `from`/`to` like the existing tools. |
| MCP-05 | Verify with the real built executable as a subprocess: tools/list contains old and new tools with read-only annotations; each new tool answers on a fixture profile and on this PC; invalid arguments, unknown categories, relative paths and missing files give structured errors; Cleanup measurement leaves no files behind and the Maintenance journal, settings and baseline files are byte-identical before and after; no elevated or windowed process starts; stdin close mid-request exits promptly. Document the tools in PERFORMANCE-MCP.md. |
| MCP-06 | Owner direction 2026-11-15 ("There is no point in restricting read-only operations"): read-only queries that Windows restricts to administrators use the approved administrator session. That covers boot diagnostics (`get_boots`, the boot comparison in `get_insights`, and the Boot diagnostics and Insights views), the Security check, and `list_folder` on a folder only administrators can list. The Pathweft window uses its session when one is running. The MCP server starts its own session through the installed on-demand task (ACCESS-08), which never shows a prompt, and ends it when the server exits. Without a session (portable copy, never approved, or turned off) these read as the signed-in user, as before, and say so. The session adds read-only worker actions only; nothing is changed. Verify that the worker's boot action exists, that an unapproved MCP launches no helper and reports the limit, and that the installed copy's MCP reads boots after the update. |
| MCP-07 | Owner direction 2026-11-21 ("I deleted AppControl to replace it for this. You should have managed with LLM Coordinator the creation of the MCP gate control!"): agents reach the MCP automatically through LLM Coordinator's Pathweft gate (`gate run --tool pathweft`, skill `pathweft-monitor`, Coordinator 0.29.31), never by registering Pathweft.exe directly in a client's configuration. The gate launches the installed `Pathweft.exe --performance-mcp`, binds to the server name "Pathweft" for every version and admits only `get_`/`list_`/`find_`/`search_` tools. Pathweft keeps that argument and server name stable and names every new read tool with one of those prefixes; MCP-11's write tools use `set_`, which the gate admits once LLM Coordinator adds it. This supersedes MONITOR-12's "no client is enabled". Verified 2026-11-21: tools/list of the installed 1.1.87 returns 20 tools, all with those prefixes, and `get_current_usage` through the gate completed and released. docs/PERFORMANCE-MCP.md describes the gate. |
| MCP-08 | Owner request 2026-11-23, relayed by the Pathweft Index service thread from the MCP audit (20261122-pathweft-mcp.md): "Based on your explanation, it seems that your first 3 acknoledgemens are worth adding", then in this thread "Cover also the other issues". Read-only pass-through of what the installed index service (protocol 2) already serves, with no service change: `get_index_status` returns the service's `status` reply (version, protocol, memory and per store name, kind, state, items, folders, error and owner); `get_content_status` returns `content_status` and `content_scopes` (per scope files, pending, current, stale, failed, unsupported, unavailable, reconciled, error, added; store_bytes, waiting) and says when no folder is content-indexed; `get_content_state(folder)` pages `content_state` for the files directly in a folder. `search_files` returns the structured `updating`, `updating_stores` and `elapsed_us`, takes `visible_only`, and takes `locations` (0..10, default 0) returning each file hit's stored chunk locations verbatim, never text or terms (IDX-18). `get_folder_size` also takes `paths` (1..1,024 folders, one index request). Content scopes stay managed only in Settings; no MCP tool adds, removes or rescans anything. `dupe:` stays refused by the service. |
| MCP-09 | Owner, 2026-11-24, after an agent read a full 100-row search page as an index cap: "If you, the owner of this product, couldn't tell the pagination system in the MCP... something needs improvement there". Every paged tool, search_files included, answers in one shape: `status`, `rows`, `total`, `offset`, `limit`, `returned`, `has_more` and `next_offset` (null on the last page), and the status ends with "Rows 1-100 of 247. More rows: call again with offset 100" or "This is the last page". The offset and limit schemas say the default (100), the maximum (500) and that a full page is not a cap. Time-range tools without an offset state when `limit` cut the range short. Acceptance: the performance-analysis scenario pages list_folder with limit 1 and reads has_more, next_offset and the status on the first and last pages; search_files carries the same fields. |
| MONITOR-24 | Owner feedback 2026-11-15 on the live process table. The process filter, Handle types, End process and a compact column chooser sit on a bar directly above the table, not in the graph toolbar. Right-clicking the header row opens the column chooser; right-clicking blank space opens nothing. CPU and RAM keep separate column choices, saved in settings across restarts. The analysis footer shows only a history recording problem; the normal retention summary is not shown. |
| MONITOR-25 | Owner proposal 2026-11-19 ("move the process filter to the top-center area and use it to filter both the graph and the table ... add a pause button? The constant refresh makes it difficult to analyze"); delivered with the S21 release. In the CPU and RAM views the process filter moves from the table bar (MONITOR-24) to the centre of the top toolbar. A non-empty filter applies to the table and to the graph: the graph then plots the summed CPU or memory of the matching processes from the recorded per-process history (the heavier processes sampled every 10 s, so the plot says "recorded matching processes" and never claims full coverage), live and historical ranges alike; clearing it restores the device total. A Pause button beside Now freezes the graph, the table and their values (sampling and history recording continue); Resume or Now catches up to the present. Pause also holds the table's order, so rows do not move while read. Verify filtering of graph and table on live and historical ranges, the coverage label, pause/resume with recording continuing, and the toolbar in dark, light and original themes at 100% and 150%. |
| MONITOR-26 | Owner question 2026-11-23: "Why is pathweft eating constantly 3 to 4 percent of CPU?" Measured on his PC: with the live CPU analysis open, the UI thread used about 46% of one logical processor (the window process about 66%). Each one-second sample refreshed the panel twice and reset the process table's view three times per refresh; while a UI Automation client listens (accessibility, text and capture tools), every reset makes WPF raise automation events for the rebuilt table, 90 to 230 ms per refresh. Live analysis applies samples incrementally: sort and filter are applied only when they change, the CPU and RAM process tables stay ordered by moving only the rows that are out of order (WPF live sorting was measured moving about 160 of 372 rows per sample, 12% of one processor with no client), an unchanged process sample or row leaves the rows untouched, and the GPU and folder I/O tables are replaced only for a new sample. Acceptance: with an actual out-of-process UI Automation client registered on the window, live CPU analysis raises no table reset per sample, keeps its sort order, and the UI thread's cost above the same live table with no client is at most half of that cost with the view resets of 1.1.89 (two refreshes of three resets per sample); after installation, the owner's window is measured again and its window process must use at most half of its 1.1.89 measurement. Revised 2026-11-23 before acceptance (recorded in S61): the earlier absolute bound of 10% of one logical processor in the verification fixture was unattainable because the fixture's live panel alone measured 9.5 to 18.4% with no client, so the absolute check moved to the owner's installed window; the reset comparison first replayed three resets per sample, half of what 1.1.89 did, and now replays its six. |
| MONITOR-27 | Pending issue #13 from the 1.1.90 release (MONITOR-26 acceptance failed: the listening client's added cost fell from 43.0 to 24.5 points of one processor, against at most half, 21.5). The out-of-process client attributed about 29 Name changes per sample to the main window, whose title is static, and most structure changes to row moves (ChildRemoved ListViewItem 360, ChildAdded TextBlock 563 in 20 s). The live process table reuses row containers when rows move, keeping row identity (selection and pins follow the process, MONITOR-24/25), and the source of the window's Name changes is identified by the client and removed when it is avoidable. Acceptance: MONITOR-26's scenario with the out-of-process client, which also records each window Name change with its window and values: the window raises no Name changes, and the client's added UI-thread cost is at most half of the cost with the view resets of 1.1.89; after installation, the owner's window is measured and must use at most half of its 1.1.89 measurement (65.8% of one processor). |
| MONITOR-28 | Owner, 2026-12-02, on 1.1.133: "Pinning a process doesn't work in the disk i/o table, only in CPU and RAM". The live Drive I/O and Folder I/O tables pin and unpin processes as the CPU and RAM tables do: the pin cell beside the process name, a left click on it, Space and the row menu's Pin / unpin process. A pinned process's rows sort first whatever column sorts the table, and a pinned process with no I/O in the shown sample keeps one row, "No I/O in this sample", so it never disappears. Pinning while the view is paused changes only the order of the rows shown. The history item stays for the CPU and RAM tables. Sorting by Read, Write and Total sorts by their values, not their text. | Source: PerformanceProcesses (PerformanceIoTableRow, ioPins, ToggleIoPin, IoTableRows), PerformancePanel ConfigureTable/Refresh, PerformanceAnalysis header sort and ApplyView. Verified by build and the packaged checks. |
| MONITOR-29 | Owner, 2026-12-02, on 1.1.133, with a screenshot of the CPU table (a pinned Windows Update setup process, Command line "Unavailable"): "why is the command line unavailable?". Cause (found by the product thread): the Executable path and Command line columns came only from WMI's Win32_Process, which withholds both for every process of another account, also those Windows lets this user query. When WMI gives no value, Pathweft reads the program file and command line from the process itself with the least access Windows offers (PROCESS_QUERY_LIMITED_INFORMATION; QueryFullProcessImageName; NtQueryInformationProcess ProcessCommandLineInformation), checking the process start time so a reused PID never shows another process's values. A process Windows refuses that access to shows "Needs administrator view", with the reason in its tooltip, instead of "Unavailable"; while administrator view's session is on, those processes are read through it (the read-only process-metadata action of the elevated worker), and rows already shown are read again once it turns on. Nothing is persisted and no privilege is requested. | Source: PerformanceProcessMetadataReader (Native, ReadElevated), PerformanceProcesses ResolveProcessMetadata/LoadProcessMetadata, ElevatedReads.Read, MaintenanceWorker process-metadata. Diagnostic before the change: of 225 processes WMI gave no command line for, 20 opened with limited access and returned both values (the owner's setup process among them) and 205 refused it. |
| CORE-28 | Owner report 2026-11-23 after installing 1.1.90 ("the CPU usage doesn't seem reduced that much"). Measured on his PC: the live analysis's UI thread used about 12% of one logical processor, but a folder-sizing worker used about 80% without end. His panes show C:\; the index service was still loading after the update, so the rows were measured on disk, and a folder changed during its walk was walked again at once, which never ended on C:\Users. A drive-root pane also ignored size changes (its path test treated C:\ as containing nothing). Required: a drive root contains every path on its drive; changes below a row's folder are taken together once a second, and a changed row takes the index service's total after the service has read the change journal past its newest change (measured on disk only where the index does not answer); a walk that a change interrupts is neither remembered nor shown and is not restarted at once (the change starts the next pass); a file changed again and again does not repeat cache deletions until a new size is stored. Acceptance (sizes scenario): drive-root containment; a walk of a continuously changing folder ends; a row whose contents change continuously shows the index's newer totals while the changes go on; existing CORE-18 checks still pass; on the owner's PC with his C:\ panes the window process stays below 10% of one logical processor once the index is ready. Criterion revisions (prospective, assistant-authored): the live-indexed-sizes check "a real write refreshes the row from fresh filesystem metadata" now requires the new total (580) from either source, never a lagging indexed one; the overflow check observes the row dropped and rebuilt and the stale record gone instead of a republished Pathweft record, since the index keeps none. Addendum 2026-11-23 (owner: "If we have the indexer service why is it taking so long in generating the analysis?", Analyze space on C:\ showing every folder Measured, Partially measured or Pending): Analyze space waits for the index service while it is still loading the analysed drive (about 13 s for C:\ after a restart or an update) instead of walking the drive on disk, at most 90 s, and the footer says so; an absent or unresponsive service is not waited for; the administrator analysis takes the index totals like the ordinary one (a full refresh still measures); the index service keeps a new file's size in its folder totals when NTFS reuses a just-deleted file's record for the new folder and the journal lists the file first (the space scenario found its fixture 6,000 bytes short in the installed service). Acceptance: indexed-sizes scenario: an analysis started while the substituted service reports the drive loading waits, then shows the indexed total without walking; index store unit test for record reuse in one batch; space scenario. |
| CORE-29 | Owner report 2026-11-23 after installing 1.1.92 (Analyze space on D:\ showing every folder Measured, Pending, Measuring... or Updating... and none Indexed, "also no indexed?"). D: changes all the time, and each change made the analysis measure the whole changed top-level folder on disk again (a watcher overflow or a change in the drive root measured the whole drive), so the first pass's indexed totals were replaced by disk walks that never ended. Required: a change seen by the analysis's watcher takes the index service's totals once the service has read the change journal past it (as CORE-28 pane rows do): in the changed branch only folders written in the last two seconds (SEARCH-10) and folders the index does not answer are measured on disk; a full refresh caused by a watcher overflow or a drive-root change uses the index too. Ctrl+R and Try again still measure everything on disk. Acceptance (space-refresh scenario, installed index service read-only): after a file in a watched branch grows, the branch shows the new total as Indexed and its unchanged subfolder is not enumerated; the existing refresh, coalescing, rename/removal and explicit-refresh checks still pass. |
| CORE-30 | Owner, 2026-11-23, after the 1.1.93 report: "who cares about the disk analysis be desynced by a couple of minutes at worst? Which disk analyzer measures speed and position?", then "If I want a refresh, allow me to press F5". Supersedes CORE-29's watcher-driven refresh. Analyze space is a snapshot: a change seen by the analysis's watcher (and a non-forced refresh after Pathweft's own operations) reads no folder and measures nothing; it only marks the analysis changed, and the footer says "changed since this snapshot, F5 to refresh". F5 refreshes the whole analysis from the index service's totals (folders written in the last two seconds or not answered by the index are measured on disk, as when the analysis opens); the rows, their values and the selection stay on screen until each is replaced, and F5 pressed again during a refresh adds one more pass. Ctrl+R and Try again measure everything on disk. Rows deleted through Pathweft still leave the analysis at once (S54). Help and What's new describe it. Verified by the space-refresh scenario. |
| CORE-31 | Owner, 2026-11-24, after installing 1.1.94: Analyze space on D:\ measured on disk for about 7 minutes, while F5 in the same analysis was instantaneous; earlier the same day: "as far as I know our indexer runs as admin and we are only filtering out results". Switching between standard and administrator view with an analysis open re-ran it on disk without the index (since the administrator session predated the index service). Required: a view switch takes the index service's totals like F5 (CORE-30), in both views; folders written in the last two seconds or not answered by the index are measured on disk; Ctrl+R and Try again still measure everything on disk. Help and What's new describe it. Verified by the space-refresh scenario (after a view switch the unchanged folder is Indexed with its exact total and none of its folders are read). |
| CORE-32 | Owner, 2026-11-24: "You must have a very complex flow, because with the current index implementation there is no way this behavior makes sense". Analyze space had timed fallbacks to disk walks: a 5-second index wait, a 90-second wait for a loading store and a status timeout, and a disk walk of every folder written in the last two seconds (on a busy drive often a whole top-level folder). Required: Analyze space (opening, F5, view switches, standard and administrator view) reads every folder the index service covers from the index, with no time limit. While the service is still loading that drive it waits, and the footer says so and offers Ctrl+R; Ctrl+R stops the wait and measures on disk. A folder written moments ago is asked for once the index has read the change journal past it (600 ms after its newest write; supersedes SEARCH-10's disk measurement and the "folders written in the last two seconds are measured on disk" clauses of CORE-28 to CORE-31 for Analyze space); likewise F5 after a change the analysis's watcher saw asks the index once 600 ms have passed since that change, since a file's size can change without its folder's write time. Folders the index does not cover are measured on disk, each on its own. An absent or failing service is measured on disk and the footer names the reason. Ctrl+R and Try again still measure everything on disk. Pane folder-size rows are unchanged. Help and What's new describe it. Verified by the space-entry scenario (a loading store is waited for with nothing measured; Ctrl+R measures on disk), the indexed-sizes scenario (a folder written just before is asked for after the catch-up and counted) and the space-refresh, space-ui and space scenarios. |
| CORE-33 | Owner, 2026-11-25: "I am trying to double click in a video and for whatever reason it is considering that I am draging the file to the same folder", "A single click is already raising it. It is a conflict with the preview panel opening and closing in half a second", "This raises 2 bugs, the double click behavior and why ... is it opening a transfer dialogue box when the source and destination are the same". A file drag starts only when the pointer itself moves past the system drag distance on the screen, not when the list moves under a still pointer (the preview panel opening for the clicked file resized the list); the second press of a double-click never starts a drag. Moving items into the folder they are already in does nothing, as in Explorer: no transfer and no failure card, whatever the form of the destination path (with or without a trailing separator). Acceptance: a click and a double-click on a video in a pane with the preview panel start no drag and no transfer; a move onto the items' own folder submits nothing; Ctrl+drop into the same folder still duplicates. | S73 |
| CORE-34 | Owner, 2026-11-26: "Did pathweft crash?" (1.1.103 ended at 23:48:54 with an unhandled ExternalException 0x800401D0, "Requested Clipboard operation did not succeed", from the item menu's Copy path). Another program can hold the Windows clipboard open; a text copy (Copy path, Copy name, Ctrl+Shift+C, copied details and tables, checksums, recognized text, remote addresses, report rows, the search widget) then reports in the status bar that nothing was copied because another program is using the clipboard, and Pathweft keeps running; reading the clipboard's text for a checksum comparison treats a busy clipboard as no text. Acceptance: on the private station, Copy path from the item menu while another thread holds the clipboard open reports it, changes nothing and does not throw; once the clipboard is free it copies the quoted path. | S75 |
| CORE-35 | Owner, 2026-11-26: "Can we make it so the top right area also allows draging?" (with the preview pane open, the strip at its top beside the window's buttons did not move the window). The preview pane's empty header area (above and around the file name and its buttons, beside and under the window's buttons) behaves like the empty part of the tab row: drag moves the window through Windows (Aero Snap, dragging off a maximized window), double-click maximizes or restores, right-click opens the window menu. Clicks on the header's buttons and on the preview below the header are unchanged. Acceptance: source inspection of the hit area; debug build and browse scenario unchanged; release publish and packaged checks; the owner's drag check after install. Revised 2026-11-26 by PREVIEW-41 (S78): the preview no longer reaches the window's top; it sits inside the pane under the tab row, whose empty part (now always the pane's full width, beside and under the window's buttons) moves the window, so the top right area keeps dragging and the preview header no longer does. | S76, S78 |
| CORE-36 | Owner, 2026-11-26: "as soon as I click in a file/folder, the preview opens, the tabs stake and the end click moves to a different list item". A double-click opens the item its first press was on when the list's layout changed between the two presses (a preview appearing or resizing, rows re-wrapping), instead of the item that moved under the pointer. A double-click whose layout did not move is unchanged. Acceptance: the preview check presses one row, changes the list's width, presses a different row as the second press, and the first row opens; release publish and packaged checks. | S78 |
| CORE-37 | Owner, 2026-11-27: "Double click on an html file seems to be opening the code viewer instead of opening it in a browsesr". Double-click and Enter on a web page or drawing Windows opens in a viewer (.html, .htm, .xhtml, .shtml, .svg) use its Windows association, as Explorer does, also with "Open code and text files in the Pathweft editor" on; F4 and Edit still open it in the editor, and other code and text files keep opening in the editor. Revises CORE-06's "supported text/HTML" automatic opening for these types. Acceptance: the open check (PATHWEFT_VERIFY_OPEN1111) double-clicks page.html, page.htm and image.svg with the editor setting on and each goes to the Windows association with no editor, a web page stays editable, and supported text (.css) still opens in the editor; the owner checks an HTML double-click after installing. | S80 |
| CORE-38 | Found 2026-11-27 by the appearance check's real Match path search (the 1.1.110 run): an index search whose first page of hits lies only in hidden folders (for example a scoped path: search in a repository, where .git objects sort first by name) showed an empty list with More results, although visible matches exist further on. When a page adds no visible rows and more results exist, the pane requests the next page itself, until visible hits arrive or the results end; a new search, navigation or Esc cancels it. Applies to the first page and to More results, in panes and widgets. Hidden items stay excluded unless Show hidden is on. Acceptance: the appearance check's real Match path toggle returns scoped hits whose parent path matches; existing scenario passes. | S81 |
| CORE-39 | Found by the owner 2026-11-29 on 1.1.116, with a screenshot of the error "Cannot show Window when ShowActivated is false and WindowState is set to Maximized." and the report "The explorer integration also doesn't work (open with)". Pathweft started at sign-in (Close to the notification area) draws its window off screen without taking focus, then hides it and restores the saved size; it kept "show without focus" on, so when the window was saved maximized the next showing (the notification-area icon, or a folder or file Explorer hands to Pathweft) threw instead of opening, and the folder never opened. After the sign-in start the window shows with focus as any other opening; the Transfers window, which can open without focus, takes focus when it is maximized. Acceptance: in a disposable Windows Sandbox guest, a debug build started with --tray and a saved maximized window opens a folder handed to it by a second launch, maximized and without an error; existing scenario passes. | S84 |
| CORE-40 | Found by the owner 2026-11-29 on 1.1.117, with his Start menu on: "which also freezes my mouse", "That happens with all programs and every other action". The helper's low-level keyboard hook (Win, Win+E, Ctrl+Esc) and the Start menu's low-level mouse hook (the orb) ran on the helper's UI thread; Windows holds every key press and mouse move of the desktop until such a hook returns, so each moment that thread spent building the menu, All Programs or icons, or starting a program, froze the pointer in every program. The hooks run on a thread of their own that only answers them and hands the work to the UI thread. Issue #18 (found by Claude): a start that began hidden at sign-in is not recorded by the startup clock. Acceptance: the helper with the Start menu on, in a disposable Windows Sandbox guest: Win, the orb and Win+E still work and the hooks are on a thread other than the UI thread; existing scenario passes. | S85 |
| CORE-41 | Owner, 2026-11-30: "The windows integration is more time broken than working. Helium open in folder is already working after updating the program", then "The opening action just doens't trigger. It is unlinked from Explorer.exe but it doesn't fall into Pathweft either", then "I will remember you, that it breaks after every Pathweft update". A folder handed to the running Pathweft window (a folder opened from Explorer or another program, Helium's Show in folder, the Start menu, Win+E) never waits without end and never ends in nothing: a launch waits at most 10 s for the running window to take it; one that isn't taken opens in Windows' own explorer instead. The window's listener keeps listening whatever one caller does: a caller that connects and sends nothing for 5 s is let go, and any other failure is logged and listening starts over; a request goes to the main window itself, not to whichever window the app made first. Every request the window receives, and every hand-off that fails (why, and after how long), is written to handoff.log in the settings folder (at most 64 KB, without paths), so the next opening that does nothing shows where it stopped. Found by the S89 investigation (no cause reproduced): the hand-off waited for the window without a time limit, and the listener stopped for good on any failure other than a dropped caller. Acceptance: source inspection of HandOff, OpenUnanswered and Listen; debug build; existing browse scenario unchanged; release publish and packaged checks; the owner's folder openings after installing the update, and handoff.log if one does nothing. | S89 |
| CORE-42 | Owner, 2026-11-30, after CORE-41: "maybe it would be smart to have a helper-service that doesn't need to be replaced on each update and redirect the call into a format that pathweft can understand", then "I mean, we already have the index service, so we may as well, add this feature to a integration service and make both the index and integration helpers be optional update modules since they don't really need to change", then "The first question is why we are stopping and resuming the index service each time", and "ok, lets try it that way". Pathweft gains an integration module in `{app}\services\integration`, beside the index service in `{app}\services\file_index`: the folder handler Windows calls (PathweftShell-x64.dll and -x86.dll, the class both the machine and the user registration name) and the integration helper pathweft-integration.exe. The handler navigates a browser window in place as before; for any other opening it starts the helper with the folder, and the helper starts Pathweft with it (Pathweft hands it to its running window, CORE-41). While Setup installs an update the helper waits for it (at most 10 minutes) instead of starting a half-installed Pathweft; if Pathweft cannot start, the folder opens in Windows' explorer. Pathweft keeps its own copy of the handler beside Pathweft.exe for its own use. Both modules are optional update modules: an update replaces a module only when one of its files differs from the installed copy (SHA-256), so an unchanged module, and the handler Explorer or a browser has loaded, is left in place. The index service is stopped, replaced and installed again only when its files change, or installed when it is not registered from this installation; otherwise it keeps running through the update. Unchanged folder routes are not applied again. The first update to this release moves the user and machine registrations from the handler beside Pathweft.exe to the module's handler, once. The handler and the helper write a line to handoff.log for each opening (what the handler did and in which program, that the helper received a folder, waited for Setup, started Pathweft or fell back), without paths, so an opening that does nothing shows where it stopped. Found by Claude, 2026-11-30: Setup stopped and reinstalled the index service on every update, though LIGHT-03 restarts it only when its files change (the stop was added in S19a, a3fbc83). Acceptance: source inspection of the handler, the helper, WindowsIntegration and Setup's module checks; native build of the handler and helper through the build gate; the router probe through the helper in the package checks, with its handoff.log lines and no paths; debug build with the registration move check; existing scenario; release publish and packaged checks; update-progress checks with the actual installer (an unchanged module loaded by a caller is left in place, a missing one is installed, uninstall removes it); the owner, after installing: the update to 1.1.125, then the next update leaves the index service running, folder openings from Explorer and Helium's Show in folder, and handoff.log if one does nothing. | S93 |
| CORE-43 | Owner, 2026-12-02, on 1.1.130 during a Windows Update: "Check pathweft status, I think that the huge activity generated by Windows Update 26H2 has left the index crazy and I cannot even explore other folders like "[a folder in his Documents]" which have nothing to do with "C:\$WINDOWS.~BT\DUImageSandbox"", then "I think is the same issue as with the previous disk analyzer, it tries to always be on the most recent index sync and that is causing unwanted refresh events", "Remember that this is what F5 is for, real time update dones't make sense. It should show the snapshot as the folder was when I opened it", "The context menu `Quit` also doesn't work" and "You may include live update if you want to keep it, but it should happen no more frequent that every 5 seconds". Found by the product thread (process stacks of his window): the index service was healthy; his pane showed a 40,814-entry update folder under C:\$WINDOWS.~BT that Windows Update kept writing to. Every change re-read the folder at once (CORE-28), with nothing stopping a new read while earlier ones ran, and each read expanded the '~' short name of every row's path through the file system (SizeCache's key used Path.GetFullPath). 374 reads piled up, the thread pool had nothing left for other folders, and the UI thread spent minutes in the same call, so Quit took minutes to end the process. Required: a folder cache key of an already full path is used as it is (no short-name expansion); a change made outside Pathweft re-reads the open folder at most once every 5 seconds, all changes since taken together, and never while an earlier read of that pane is still running (supersedes CORE-28's one-second pace); F5 and Pathweft's own operations (copy, move, delete, rename, new) still re-read at once; Analyze space stays a snapshot (CORE-30); Quit closes Pathweft's other windows too, so the process ends. Help and What's new describe it. Acceptance: debug build; existing scenario; release publish; packaged checks; owner check after install. |
| CORE-44 | Owner on 1.1.152 (2026-12-05), with screenshots of a pane still listing a folder's files after it was gone: "the items were moved/deleted and the app didn't realize it" When the folder a pane shows is moved away, deleted or sent to the Recycle Bin outside Pathweft, the pane notices it (a watch on the folder's own entry in its parent, and the folder watch's error) and shows the nearest folder that still exists, as a missing tab is repaired; when the folder is renamed in place, the pane follows it to the new name. Verification: the browse-120 scenario (a shown folder moved away, renamed and deleted outside Pathweft; the pane shows the parent without it, or the renamed folder) and Help. |
| CORE-45 | Owner on 1.1.152 (2026-12-05): "when I use the keyboard to jump to a file, instead of "tr" jumping first to "t" starting files  and later to "r" starting files. It should jump to "tr" starting files." Type-to-find in the file list: letters typed within one second of each other, measured between the keys' own timestamps rather than when Pathweft reads them, extend one name prefix and select the first name starting with it (case-insensitive, from the current row); a pause starts a new prefix; the same letter repeated steps to the next name starting with it, as in File Explorer. Verification: the browse-120 scenario (t then r selects the first tr name; a third letter narrows; a UI stall longer than the pause between two keys typed together keeps one prefix; a pause starts anew; a repeated letter steps) and Help. |
| MENU-11 | Owner request 2026-11-23 ("I am missing the integration `Send with Tailscale`"; after finding it under More actions: "it should be mapped under Transfer"). In Pathweft's item menu, a taken-in entry (MENU-06) whose label starts with "Send with" (Tailscale's static verb `*\shell\tailscale`, "Send with Tailscale...") is placed in the Transfer group beside Copy to and Move to, with its own text and icon and the shell's invocation, instead of More actions. Other taken-in entries keep their MENU-06/MENU-10 placement. Help lists it. Verified by the menus-organized scenario on a host with Tailscale installed (a file's Send with Tailscale... is under Transfer). |
| MENU-12 | Owner request 2026-11-29 on 1.1.119, with a screenshot of a file menu: "when possible fix all these missing icons and review anything else missing. Also consider applying a filter/mask on any 3rd party icon like Transfer "Send with tailscale"". Found by the S87 review: commands such as Open with, Run with PowerShell, Copy to other pane, Copy name, Select by pattern…, the checksums, the tab menu and the collection rows had an empty icon slot, a program's command without a picture had none, and the menu template drew no tick, so a ticked row (columns, preview modules, sort order, retention) looked like any other. Required: every command and submenu in Pathweft's menus has an icon, from one table of Pathweft's glyphs, filled as each menu or submenu opens; a picture another program gives its command (Send with Tailscale…, Open with entries) is drawn as its shape in the color of Pathweft's glyphs, so it follows light, dark and disabled as they do, and a picture filling its whole square (a tile, which would become a plain square) is shown in grey; a program's command without a picture gets a generic command glyph; a ticked row shows its tick in the icon's place; rows of a choice and disabled notes that run nothing (Recent folders, No templates) keep no icon. The Start menu's menus stay as StartAllBack's (SAB-08). Help and What's new describe it. Acceptance (menu scenario, real shell extensions on the private window station): after the file menu opens, every command and submenu requiring an icon has one; each picture another program supplies is masked or grey; the icon font has every glyph of the table; a shaped test picture becomes a mask and a full tile turns grey. |
| PREVIEW-39 | Issue #4: closing an Office preview tolerates a LibreOffice temporary file that is briefly locked; it never throws; the leftover temporary files are removed when the next preview closes after they are released. |
| PREVIEW-40 | Owner, 2026-11-26: "Can we add a loop button in the playback preview section?" The media preview (side pane, Space and the floating preview, video and audio) has a Loop button beside Mute, in the accent on/off style of the other preview toggles. On, mpv starts the file over at its end without pausing (loop-file); off, the end pauses at the beginning as before. The choice is kept in settings and applies to the next previews until turned off. Acceptance: existing scenario on the real SDR fixture: Loop starts off, the button turns native looping on and shows it, playback passes the end and starts over without pausing or reaching end-of-file, and the button turns it off again; release publish and packaged checks. | S77 |
| PREVIEW-41 | Owner, 2026-11-26: "Due to the tabs stacking instead of extending, when I have the preview column enabled, and I am not selecting anything all the tabs fits in the same row, but as soon as I click in a file/folder, the preview opens, the tabs stake and the end click moves to a different list item"; then: "No, I don't like shrinking. I think that it would be better if the preview instead of being an isolated right column, it opened inside the tab content and pushed left the navigation and content areas. That would allow the tabs section to not be affected. We wouuld still need to make the preview element stylized and not just a cut off"; on two panes: "forcing the PiP mode in each panel and showing both previews would be better". One pane: the docked preview (Alt+P, the toolbar button) opens inside the pane below its tab row; the tab row keeps the pane's full width and its rows and height never change when the preview opens, closes or is resized; the path bar, list, footer and terminal fill the room to its left. The preview is a styled card: rounded corners, the panel edge, an even inset on the pane surface, a short opening slide and fade, the header (renderer icon, name, marks, pin, picture in picture, floating window, close), and a strip on its left edge that resizes it and keeps the width (the list keeps at least 250 px). Picture in picture is a corner card over the pane's list. Two panes: each pane shows its own picture-in-picture card of its own selection, both at the same time, each with its own pin, marks, floating window and close (picture in picture, the only in-app place there, is not offered as a switch); close or Alt+P closes both. The former preview column beside the panes is removed. PREVIEW-37/38 otherwise hold, "sidebar" now meaning the docked card: host changes keep the renderer, content and leases; closing a floating window returns the card to its pane; an empty unpinned selection collapses it. Acceptance: preview check: with nine tabs the tab row's width, rows and height are the same before and after the preview opens and after it is resized; the path bar and list narrow by at least the card width; the card starts below the tabs with its corner, edge and inset; dragging the edge resizes and saves; the list keeps 250 px; two panes show a card in each pane with each pane's own selection, their own pin and window, and one pane docks again; modes scenario (PiP, floating window, restoration to the pane) and packaged checks; release publish. | S78 |
| PREVIEW-42 | Owner, 2026-11-30, with a screenshot of a move of a .glb model out of Downloads that failed because Pathweft.exe held the file: "The previewer shouldn't hold files captive". Before Pathweft moves, renames (one item or several) or deletes items (Recycle Bin or permanently), every preview showing one of them, or a file inside a folder among them (the docked card, picture in picture, the floating window and the Space preview, pinned or not), closes and its renderer lets go of the file; the operation starts once that is done, after at most 5 seconds so a renderer that never finishes can't hold the operation. While the operation runs, those items are not previewed again; afterwards the previews follow the selection as before. Copying leaves previews alone (a preview's read doesn't stop a copy). Acceptance: source inspection of the release before move (Ferry's lane waits for it), rename, batch rename and delete; debug build; existing preview scenarios unchanged; release publish and packaged checks; the owner's move of a previewed 3D model after install. | S89 |
| PREVIEW-43 | Owner on 1.1.152 (2026-12-05), asked whether double-clicking an image opens Pathweft's viewer or the Windows one (it opened the Windows default app): "I would like it to just decouple the image previewer and show it instead, so that the arrows still allow me to browse other files without having to go back and forward" Double-clicking a picture (a file the built-in image module previews) in a local folder shows it in the pane's preview card moved to its floating window, instead of opening the Windows app. The window opens without taking the keyboard, so the file list keeps it; the arrow keys move the selection and the window follows it, with the preview on or off. Closing the window (or its close button) hides it and the card returns to where it was (PREVIEW-45, superseding "ends it"); with the preview off, the card goes away and the preview stays off. Other files keep opening as before. Verification: the browse-120 scenario (double-click on a PNG with the preview off opens the floating window and launches no app; the next selection shows in the same window; closing it ends it) and Help. | S120 |
| PREVIEW-44 | Found by the product thread from the owner's report on 1.1.152 (2026-12-05): "pathweft just died". Windows' Application log: InvalidOperationException "Cannot set Visibility to Visible or call Show ... while a Window is closing" from the preview's selection follow on a keyboard focus change. A floating preview window that is closing is never shown again; the follow skips it until it has closed. Verification: the browse-120 scenario runs the hide and the selection follow inside the window's Closing, which reproduced the exception without the guard. | S120 |
| PREVIEW-45 | Owner on 1.1.153's crash fix (2026-12-05), told the preview's floating window was closing: "why should this window close? Isn't it dependent on the preview pane toggle? It should only hide when nothing is focused, not close" The preview card's floating window follows the preview toggle and is hidden, never closed, while Pathweft runs: its own close (title bar, Alt+F4) and the card's close button turn the preview off and hide the window, and the card stays in its window; turning the preview on shows the same window again, in its place and size, with the current selection; with nothing selected it is hidden. The window button and picture in picture return the card to the pane and hide the window; floating again reuses it. A picture's own window (PREVIEW-43) hides when closed and its card returns to where it was, with the preview on or off as it was. The window really closes only when Pathweft exits or a second pane's card is retired. Verification: the preview-selection scenario (own close hides and turns the preview off, the same window returns with the preview, the toggle hides it, docking and floating again reuse it, never Closed) and the browse-120 scenario (a picture's window hides, with the preview off and on); the modes, tools and specialist preview workflows return the card with the window button; Help. | S124 |
| PREVIEW-46 | Owner, 2026-12-07, on 1.1.165: "Why .glb can be previewed but .blend cannot?", then pointing to the open-source blend-viewer project (alexngai/blend-viewer). With the 3D models module on, Blender .blend files are previewed like GLB: a bundled native converter (Blend\pathweft-blend.exe, built from blend-viewer's Rust crates blend-dna, blend-scene and blend-eval at 300017a, MIT OR Apache-2.0; no web viewer, WASM or Blender install) reads the file and writes its scene's meshes as a GLB in the preview cache (preview-blend, one file per path, size and date; the 24 most recently used conversions are kept), and F3D shows that GLB with the same controls. The converter runs as its own process, only reads the file, and is cancelled with the preview. A scene with no mesh geometry, or a file the converter cannot read, shows the preview image Blender saved in the file with the reason, or the reason alone when there is no image ("no mesh geometry", "cannot be previewed"); that result is remembered for the file version. Acceptance: the existing scenario renders an owned cube fixture, caches its GLB, releases the renderer, and shows the reasons for a camera-only fixture and a broken file; the converter's unit tests cover GLB output, the embedded thumbnail as PNG and the exit codes; the packaged check finds the converter and its licences. |
| ACCESS-10 | Owner, 2026-11-27, with administrator view on and C:\DumpStack.log showing "Preview unavailable / Access to the path 'C:\DumpStack.log' is denied.": "the previewer is not properly wired to use the admin toggle?". With administrator browsing on, a local file the signed-in user may not read is read through the approved administrator session: the preview (docked card, picture in picture, floating window and Quick View) shows it from a copy that session makes, at most the preview limit (64 MB), keeping the file's name so its viewer applies; the editor opens it the same way (at most its 20 MB) and already saves through that session. A folder the user may not list is shown in the folder preview from the session's listing, including its expanded subfolders. The copy lives in its own folder under the cache, made only by the session's fixed read-only copy operation (never outside that folder, never over an existing file, never past the limit, never prompting), and goes when the preview moves on or the editor has read it; copies left at exit go. Files the user can read are read directly, and network files keep standard access (ACCESS-09). Switching administrator view re-shows open previews with the new access. Acceptance: the administrator scenario checks the worker's copy and its refusals (outside its folder, over a copy, past the limit), a refused file previewing from the copy under its own name, the copy going with the preview, the editor reading through the copy and keeping none, and a readable file previewing with no copy; the owner checks C:\DumpStack.log in administrator view after installing. | S79 |
| EBOOK-01 | Owner, 2026-11-24: "Can we consider adding eBook previewers like the PDF ones? (M:\Books\Ebooks)", then "Like before, we can borrow the code from https://github.com/kovidgoyal/calibre" and "I hope that you are also considering EPUB". An eBooks preview module shows EPUB (2 and 3), FB2, MOBI, AZW3 (KF8), AZW and PRC books as native WPF pages (no web rendering, scripts or downloads): a header with the cover, title, author, format, publisher, year and language; the PDF viewer's page controls (previous, "Page x of y · Part c of n", next, page number box); a contents picker from the book's navigation (EPUB nav or NCX, FB2 sections, MOBI/KF8 NCX), or its parts when it has none. Next page past a part's last page opens the next part and Previous on a first page opens the previous part's last page; contents entries and links inside the book open their target place. Chapter markup keeps headings, paragraphs, emphasis, lists, tables, block quotes and the book's images. DRM-protected books show their details and cover and say the text cannot be shown; nothing is decrypted. Reading code adapted from calibre keeps its GPL-3.0 attribution (THIRD-PARTY-NOTICES, vendor/Calibre manifest). LIT is not supported (pending issue #14). Acceptance: the ebook scenario on owner-shaped EPUB, DRM EPUB, FB2 and MOBI fixtures, and a read-only pass over the owner's library in which every EPUB, FB2, MOBI and AZW3 book opens with text or is reported DRM-protected. |

### Maintenance tweaks by goal with risk colours (S47a)

User direction 2026-11-12/13: expand Maintenance before S12, drawing on the
owner-listed open-source tweak projects, with dangerous settings colour coded.
S47 has three separately released parts: S47a tweaks by goal (this section),
S47b the Windows apps tab with Bulk Crap Uninstaller capabilities, and S47c a
read-only security check with opt-in hardening. Donor inventory, licences and the
proposed selection: [research/2026-11-13-s47-donor-inventory.md](research/2026-11-13-s47-donor-inventory.md).
MAINT-08..11 and MAINT-20..23 remain in force; nothing is applied automatically.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-25 | Every Windows tweak rule carries one goal: Debloat, Privacy, Performance, Security or Personalize (appearance, Explorer, Start and taskbar preferences). The existing wrapping filter row gains a goal filter beside the category filter; both filter locally over the same table. Categories stay as group headers. No sidebar, preset or "apply all for this goal" action. |
| MAINT-26 | Every rule carries a risk level separate from its recommendation. Low: reversible preference with no protection or stability cost (no accent). Caution: reduces a Windows feature, recovery path or update behavior the user may not notice (warning colour). High: weakens a security protection or can stop Windows, devices or sign-in working (critical colour). The Windows tweaks table shows the level as a small coloured marker with its word in the Recommendation cell; the explanation shows the level, what is at risk and how to restore. Colours come from theme resources with readable contrast in dark, light and high-contrast modes; symbol and word keep it understandable without colour. A High rule is never Optional (recommended), and Caution/High rules are excluded from the pending-recommendation count. Applying a selection that contains Caution or High rules names those rules in the confirmation. Existing rules are assessed and labelled too. |
| MAINT-27 | Tweak actions stay typed and journaled: registry values (current user or machine, including policy keys) and, new, scheduled-task enabled state by exact task path. The journal records the exact original value or task state and Restore returns exactly that. Catalog data cannot add commands, services, packages or arbitrary write targets. Actions that need administrator rights use the existing administrator session and are unavailable, not silently skipped, without it. |
| MAINT-28 | Adopt individual rules from the selection in the research document: AI (Copilot, Recall, Click to Do, agent features, Notepad/Paint/Edge AI, AI service autostart), Privacy (telemetry scheduled tasks, app permissions, input and speech personalisation, cloud clipboard, activity tracking, feedback, cloud search), Debloat (consumer features, Edge promotions, Widgets, auto-installed apps, Store app archiving), Explorer (navigation-pane items, title-bar path, checkboxes, separate process, empty drives, folder-type discovery, context-menu entries, shortcut arrow and suffix, long paths), Start and taskbar, Performance (Delivery Optimization peers, visual effects, last-access updates, Game Mode and GPU scheduling, hibernation, reserved storage) and Updates (drivers, restart while signed in, active hours). Each rule follows MAINT-08: primary Microsoft source where one exists, donor source, exact targets, build range, feature loss, goal and risk. Definitions come only from MIT/Apache donors or Microsoft documentation, pinned in a vendor source manifest with file hashes and shipped notices; copyleft, source-available and unlicensed donors are pointers only. |
| MAINT-29 | Detect settings locked by other tools: policy values under the machine and user Policies keys that match a catalog target and have no Pathweft journal entry are shown as "Set outside Pathweft" with their current value, what Windows does by default and the rule's risk. Restoring the Windows default is an explicit, journaled action. Unknown policies are listed read-only, never removed. |
| MAINT-30 | Excluded: anything that disables or weakens Defender, SmartScreen, Mark-of-the-Web, UAC or its secure desktop, VBS/HVCI, Smart App Control, exploit mitigations, BitLocker or Windows Update; debugger-hijack app blocking; forced Edge removal; downloaded host lists or remote scripts; install-image changes. Rules that weaken protection may appear only in S47c's read-only check, never as actions here. |
| MAINT-31 | Verify catalog completeness and integrity (every rule has goal, risk, source, targets and build range; manifest hashes match), goal/category/search filtering, the pending count, the confirmation naming Caution/High rules, and scheduled-task journaling. Qualify every new action in a disposable Windows Sandbox guest with apply, readback and exact restore; no tweak changes on the host. Capture the risk markers in dark and light at 100 and 150 percent and narrow width. Ship as a normal release with independent asset verification and clean spent scratch. |

### Windows apps with Bulk Crap Uninstaller capabilities (S47b)

User direction 2026-11-13: "Bulk Crap Uninstaller could be merged into the Windows
App tab and repurposed." The tab grows from a fixed list of 24 Store apps into an
inventory and uninstaller for what is actually installed. Capabilities follow Bulk
Crap Uninstaller (Apache-2.0, re-implemented; its GPL list control and online rating
service are not used). User feedback 2026-11-13 on the tweaks list also applies:
the larger list stays virtualized with smooth scrolling, and the details well can
be closed. MAINT-08..11 and MAINT-20..23 remain in force.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-32 | Inventory: Windows apps lists installed programs from registry uninstall keys (machine 64- and 32-bit, current user), Store packages for the current user through Windows' package manager (main packages only; framework, resource and bundle parts are not rows), Scoop apps and Chocolatey packages where those managers are installed. Entries without a display name, system components, Windows Installer patches and updates with a parent are folded away, not listed. Rows show Name, Publisher, Version, Source, Size and Installed date; details show the uninstall command, install location, registry key or package identity and whether the uninstaller is signed. Reading needs no administrator rights, runs off the UI thread, is cancellable and changes nothing. |
| MAINT-33 | Guidance: Store apps get reviewed guidance by exact package name (Optional, Keep enabled or Not assessed) from MIT donor ratings (Win11Debloat, Bloatynosy), each rule with source, reason and what is lost. Desktop programs are never recommended for removal; they show Not assessed unless protected. Protected rows (Windows system packages, frameworks, entries without an uninstall command or marked NoRemove, and Pathweft itself) show why and cannot be selected for removal. The Windows apps card counts installed Optional apps. |
| MAINT-34 | Uninstall one: Store packages are removed for the current user only (no all-users removal, no deprovisioning). Registry and Windows Installer entries run their own registered uninstaller the way Windows Settings does, letting it request elevation itself; Windows Installer products use msiexec by product code. Scoop and Chocolatey entries use their manager's uninstall command. Quiet uninstall is offered only where the entry declares a quiet command or its installer type has documented silent switches (Windows Installer, Inno Setup); otherwise the uninstaller's own window appears. Pathweft never deletes an install folder as an uninstall and never clicks through an uninstaller's window. After the uninstaller exits, the entry is read again and the result says Removed, Still installed or Cancelled; there is no Restore for an uninstall and the confirmation says so. |
| MAINT-35 | Uninstall several: the Windows apps table allows multiple selection; Uninstall selected names every app in its confirmation, offers a Windows restore point first (on by default when any desktop program is included) and runs one uninstaller at a time in Bulk Crap Uninstaller's order (interactive before quiet, Windows Installer products before others, larger before smaller). It does not start a Windows Installer uninstall while another Windows Installer operation is running (that app is reported and left for a later run), reports each result as it goes, can be cancelled between apps and never retries automatically. |
| MAINT-36 | Leftovers: after an app is removed, Find leftovers looks for what it left: its install folder, folders named after the product or publisher in Program Files, ProgramData and the user's AppData, Start menu and desktop shortcuts pointing into removed locations, the product's Software registry keys and startup entries pointing into removed locations. Each finding has a confidence (Likely, Possible, Unlikely) computed from name, publisher and location matches, and only Likely findings are preselected. Removal sends files and folders to the Recycle Bin and exports registry keys to a .reg backup in Pathweft's data folder before deleting them; Restore imports that backup. Findings outside the user's profile that need administrator rights use the existing administrator session. Nothing in Windows, another app's install location or a folder still in use by a registered program is offered. |
| MAINT-37 | Excluded: online ratings or telemetry, removal of Windows optional features or Windows updates, all-user Store deprovisioning, folder-delete uninstalls, UI automation of uninstallers, editing uninstall entries, and any removal without an explicit confirmation. |
| MAINT-38 | Provenance: Bulk Crap Uninstaller ideas (sources, quiet switches, ordering, leftover scanners and confidence scoring) are re-implemented in Pathweft code with the Apache-2.0 licence and NOTICE kept in vendor with the cited files and their hashes, and listed in the third-party notices. Store app ratings come from MIT donors only, pinned the same way. |
| MAINT-39 | Verify inventory parsing, folding and protection, guidance matching, the bulk order and the leftover confidence rules with owned fixtures. Qualify uninstall in a disposable Windows Sandbox guest: an owned fixture program with interactive, quiet and Windows Installer-style entries, a Store package present in the guest where one is removable, the restore-point option, leftover detection, Recycle Bin removal and .reg backup and Restore. No uninstall or leftover removal runs on the host during verification. Capture the tab in dark and light at 100 and 150 percent and narrow width. Ship as a normal release with independent asset verification and clean spent scratch. |

### Security check and opt-in hardening (S47c)

Selection item 9 of the accepted donor inventory: a read-only posture check plus
a few hardening settings the user can turn on and restore individually. Security
hardening is its own objective, separate from debloat and performance. The check
never changes anything; hardening uses the existing journaled Windows tweaks.
MAINT-08..11, MAINT-20..23, MAINT-26..27, MAINT-30 and ACCESS-07 remain in force.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-40 | Security check: a Maintenance category after Windows apps evaluates the HardeningKitty main machine list (MIT, pinned, shipped with its notice) read-only. Evaluated methods: registry values and registry lists, service start type, Windows optional feature state, scheduled task state, Microsoft Defender status and preferences (including attack surface reduction rules) and BitLocker volume status. Since MAINT-90 the check still only reads; applying a registry recommendation is a separate, journaled action. Rows whose method needs tools Pathweft does not run (audit policy, security and account policy export, user rights, firewall rules, process mitigations, CIM classes, boot configuration) are not listed; the explanation states how many and why. A missing value is judged against the list's Windows default and shown as the Windows default. Operators follow the list (=, !=, >=, <=, contains), numeric when both sides are numbers. Reading uses the shared administrator session's worker when one is approved and otherwise runs as the user; a value the user cannot read shows Needs administrator access, never a guessed result, and the check never requests elevation itself. |
| MAINT-41 | Presentation: rows show Setting, Category, Current, Recommended and Result, grouped High, Medium and Low not met, then Met and Not checked, with the search filter. The card counts not-met findings and the high ones. Details give the exact target, operator, recommended and current values, severity and the list's ID. Where a Pathweft Windows tweak changes the same setting, details name it and Open in Windows tweaks selects it. The category has no apply-all action; Apply recommended and Restore act on the selected rows (MAINT-90), and a Why column follows Result (MAINT-91). |
| MAINT-42 | Opt-in hardening as Security-goal Windows tweaks, each journaled with exact Restore: Defender network protection (block), potentially unwanted app blocking, Defender sandbox, LSA protection without UEFI lock (value 2, so Restore works; Caution), firmware-installed software off (WPBT; Caution), PowerShell 2.0 engine off, WMIC removed and VBScript removed (Caution). Sources: Microsoft documentation plus Harden Windows Security or WinUtil (MIT, pinned). Policy-based Defender settings show in Windows Security as managed by the organisation, and the explanation says so. Rules for components absent from this Windows show as not present and cannot be selected. |
| MAINT-43 | Windows optional features and capabilities are a typed action by exact name fixed in code, applied through the shared administrator session with Windows' servicing API. The journal records the original state; Restore re-enables a feature from its retained payload, while a removed capability is re-added from Windows Update and needs internet, which the explanation states. A change Windows completes after restart is reported as pending restart. MAINT-37's exclusion of optional-feature removal still applies to Windows apps. |
| MAINT-44 | Excluded: apply-all or list-driven hardening, firewall rules, user rights, account, audit and security policies, settings locked in firmware (no exact Restore), anything MAINT-30 excludes, and any change from the Security check category. |
| MAINT-45 | Verify the shipped list's hash, method coverage counts, operator and default-value evaluation and grouping with owned fixtures, and that the check writes nothing. Qualify every new hardening rule in a disposable Windows Sandbox guest with apply, readback and exact Restore, including an optional feature change; a capability that is absent from the guest or needs network is recorded, not claimed. Capture the category in dark and light at 100 and 150 percent and narrow width. Ship as a normal release with independent asset verification and clean spent scratch. |
| MAINT-46 | Owner, 2026-12-02, on 1.1.134: "Also lghub doesn't appear anywhere listed there... we may be missing some sources.", then "lghub keeps launching itself somethow" and "I had to close it because it was tampering with the RBG support". Startup also lists (a) installed packaged apps' startup tasks (the user's AppModel SystemAppData State: 2 enabled, 1 disabled, 0 off, 3/4 policy), with Disable writing State 1 as Task Manager does and Restore returning the saved value; (b) StartupApproved Run, Run32 and StartupFolder records whose Run value or startup-folder file is missing, as "Not registered" (Type "Approval record only", read-only), saying Windows does not start the app from there; (c) automatic services installed by other software (executable outside the Windows folder and not Microsoft's), as "Automatic service", whose Disable and Restore are the Services category's stop-and-disable and saved-configuration restore. Found by the product thread: Logitech G HUB had removed its own Run value while its approval record stayed, and its automatic updater service starts it. |
| MAINT-47 | Owner, 2026-12-02, on 1.1.134: "The text alignment is not right in the input box of Start Up optimization." The filter box of Maintenance and Performance shows its placeholder and the typed text at the same place: the template applies the box's Padding once (WPF applies it inside the text host), not twice. |
| MAINT-48 | Found by the product thread, 2026-12-02: the owner's PC updated to Windows build 26300, above every guidance rule's reviewed range (to 26200), so Services and Windows tweaks guidance read "Not assessed" and tweaks refused Apply ("not qualified for this Windows build"). The catalog's reviewed range extends to build 26300, as it was extended from the 26100 sandbox qualification to 26200; the read-only native checks run on the 26300 host. A later Windows build again shows Not assessed until reviewed. |
| MAINT-49 | Owner, 2026-12-02, on 1.1.135, with a screenshot of the Startup list: "what is the meaning of Not registered? This feels like a workaround... is this behavior at least generalized?", then "Any way we could add a clean button to that not registered type of event? I see quite a few even for uninstalled software" Supersedes MAINT-46 (b)'s read-only "Not registered" row. A StartupApproved Run, Run32 or StartupFolder record (Windows' startup on/off switch) whose Run value or startup-folder file is gone is listed as "Leftover" (Type "Leftover startup record"): it starts nothing. Clean deletes the record after saving its exact value in the maintenance journal; Restore writes it back; a cleaned record stays listed as "Cleaned" until restored. Several leftovers can be selected and cleaned together (all-users records through the administrator session, which asks once). Entries Pathweft disabled (a removed Run value or a moved startup file with a saved original) are not leftovers and keep their record. Found by the product thread: packaged apps whose DisplayName is a resource reference ("ms-resource:...", 51 packages on the owner's PC) showed that reference as their name; it is resolved from the package's resources, with the package name when it cannot be. |
| MAINT-80 | Owner, 2026-12-07, on 1.1.165, with a screenshot of the Maintenance cards: "the widget takes a long wile to load" (Cleanup), and "I cannot directly click on the windows app widget to load the proper page, I have to click on tweaks first since windows apps is not clickable otherwise". When Maintenance opens, the Cleanup sizes are measured while Windows apps and Security check are read, instead of after them, and each card can be clicked as soon as its own rows are loaded. Acceptance: the existing scenario opens Maintenance, holds the Cleanup sizing and finds the Windows apps and Security check cards loaded and enabled (it only reads; the maintenance scenario, which changes startup records, stays off the host). |

### Startup administrator access and process activity recording (S46)

User direction 2026-11-11: request the shared administrator session when
Pathweft starts instead of when the Performance widgets load, and extend
performance data collection so Pathweft's MCP can replace the third-party
AppControl service for app execution history and associated resource usage.
The purpose is performance monitoring, not security: no hashes, signatures,
publishers, alerts or blocking. Program identity is the executable path only;
agentic build activity (thousands of short compiler processes) must stay cheap to
record and readable. Starting after sign-in is acceptable provided Pathweft
starts with priority, not through a registry Run value that Windows starts among
the last items. The user chose an elevated recorder started by Task Scheduler at
sign-in, approved once in Settings, so that no UAC prompt appears at sign-in.
This narrowly supersedes ACCESS-02's "no scheduled task" for that recorder task
only, and supersedes the S26 Performance view's own first permission request.

Revision 1.16 (implementation findings, same day): Windows' stop event already
carries lifetime CPU cycles, I/O and peak commit, so no per-process handle is held;
long-running programs are attributed by one system process snapshot every 30
seconds. The toggle lives in the Settings Startup card and is registered through
the already approved administrator session. User direction: the memory figure is a
target, not a hard limit; the aim is to keep Pathweft optimal at all times.

| ID | Required behavior and acceptance |
| --- | --- |
| ACCESS-04 | An interactive start requests the shared administrator session once, after the main window's first frame; browsing and navigation never wait for it. A notification-area sign-in start defers the request until the window is first shown. The Performance view never requests permission itself: it reuses an approved session and starts folder tracing when approval arrives. Cancelling leaves Standard browsing and no further automatic request in that run; the explicit Enable detailed I/O and drive-health actions remain Performance's retry paths, and the shield remains browsing's. Settings → "Start administrator access with Pathweft" (default on) controls the request; once approved, the installed copy starts the session without a prompt (ACCESS-08). Maintenance uses the same session (ACCESS-07); explicit verification profiles never request it. |
| ACCESS-06 | User direction 2026-11-12: the shield manages file-browsing authority only. It follows TOOLBAR-01: usable whenever the file panes show, disabled ("Explorer only") while a Performance panel or Maintenance category replaces them. Toggling it never starts, ends or retargets Performance's elevated work, which uses the session requested at launch (ACCESS-04) or its own Enable actions. The shield has no End administrator session action; the shared session lasts until Pathweft exits (supersedes that part of ACCESS-02). |
| ACCESS-07 | User direction 2026-11-13: after the launch approval there are no further UAC prompts. Maintenance's protected Cleanup review, machine-scope Startup, Services and tweak actions, restore points, administrator leftovers, and desktop-program and Chocolatey uninstalls run through the shared session approved at launch (ACCESS-04), so uninstallers inherit its elevation instead of asking Windows again. Store and Scoop removal stay with the current user. Leaving Maintenance does not end the session; it lasts until Pathweft exits, and the shield still controls only browsing (ACCESS-06). Only when no session was approved (the launch request declined or turned off in Settings) does the first action that needs it ask once for that shared session. Supersedes MAINT-23's independent Maintenance session and MAINT-34's unelevated uninstaller launch. |
| ACCESS-08 | Owner decision 2026-11-14 (issue #7): administrator access starts automatically, with no UAC prompt and no user action. The owner accepted that other programs running as the same user could in principle drive the session's operations through the standard window. The first approved session of the Program Files installation registers a per-user, on-demand, hidden Task Scheduler task (no trigger, highest available rights, parallel instances) whose only action is the installed executable with `--administrator-session $(Arg0) $(Arg1) $(Arg2)`. Every later request, including a notification-area sign-in start, runs that task with the pipe name and owner identity instead of `runas`. The standard process accepts the pipe client only if its image is the installed executable, observes its exit through a SYNCHRONIZE/limited-query handle, and gives up after 30 s without a connection. The helper keeps every existing check (owner PID, start time and image; pipe server identity; fixed request kinds; no supplied executable, command line or script). A missing, foreign or failing task falls back to the one UAC prompt; a sign-in start never prompts and leaves that to the first window. Turning the Settings option off removes the task through the session it started; uninstall removes it with the other owned tasks. Portable and profile copies keep asking (ACCESS-04). The read-only MCP never uses the session. |
| ACCESS-09 | Owner report 2026-11-24: "M: break when I enable the admin view". The administrator session runs elevated, where the user's mapped network letters do not exist (EnableLinkedConnections is not set) and administrator rights grant nothing on a network share. Network folders (\\server\share paths and mapped network letters such as M: or the Tresorit T:) are therefore always read with standard access, also in administrator view: listing, prefetch, Analyze space and the access-denied prompt, which says that administrator access does not apply to network folders instead of offering it. Local and device paths keep administrator reads. Acceptance: the indexed-sizes scenario checks the classification of a mapped letter, its share and local and device paths; the owner checks M: in administrator view after installing. |
| TOOLBAR-01 | Superseded by TOOLBAR-02 (2026-12-05) for the special modes. User direction 2026-11-12: the command bar follows what is on screen, with one rule. While the file panes show, including when the Performance or Maintenance cards only replace the bottom statistics, every command works as in plain browsing: file commands, Hidden (showing its own setting), the shield, Panes, Preview, Analyze space, and both Performance and Maintenance, which switch between their card strips. While a Performance panel or Maintenance category replaces the panes, every command is disabled except the button owning that view, which leads back; Transfers stays available as a global popup. Disabled commands keep their on/off state, dimmed by the shared style. Supersedes MAINT-23's dimmed Performance icon and Maintenance-wide shield disabling, and the earlier rule that hid Hidden's active state in Performance and Maintenance. |
| TOOLBAR-02 | Superseded by TOOLBAR-03 (2026-12-05) for the cards-only phase. Owner on 1.1.151 (2026-12-05), with screenshots of the toolbar in Performance, Network and Maintenance: "I am asking for complete opossite, when a special mode is enabled, everything else gets disabled.", "Find the 7 differences" and "I don't think it is that difficult to clone a feature to use as template and then rewire the internal logic. Redesigning the wheel each time is a fools herrand. You could even call it a template or interface". Performance, Network and Maintenance are one template of special mode, implemented once (MainWindow SpecialMode, ToggleMode): the button turns the mode on from the folder statistics, swapping them for the mode's cards while the files stay in the main pane; a card opens the mode's view in the main pane; Back returns to the files with the cards kept; the same button again restores the folder statistics; the button shows the on state and is named "Show folder statistics" while on. While any special mode is on, with or without its view, every toolbar command except that mode's own button is disabled, including the other two modes, Transfers, the shield, Hidden, Panes, Preview, Analyze space and Index contents, dimmed by the shared style; all three modes therefore show the same toolbar. Supersedes TOOLBAR-01's rule that file commands, the other modes and Transfers stay usable while the cards show, and ACCESS-06's shield availability during the cards. Verification: the network scenario (Network mode with the files and with its view) and the existing suite's Maintenance and Performance checks (cards and views of each mode, leaving through the mode's button) and Help. |
| TOOLBAR-03 | Owner on 1.1.152 (2026-12-05): "I just updated, it seems I gave you conflictive instructions. Clicking on the buttons while still in the folder explorer shouldn't disable any toolbar button, only when the actual panels load, not during the widgets only phase." The special-mode template of TOOLBAR-02 stays (one implementation for Performance, Network and Maintenance). While only a mode's cards or widgets replace the bottom statistics and the files show, every toolbar command works as in plain browsing, and another mode's button switches straight to that mode. While a mode's view (a Performance panel, the Network view, a Maintenance category) replaces the files, every command except that mode's own button is disabled, including the other two modes, Transfers, the shield, Analyze space and Index contents; Back to files or the mode's button enables them again. Supersedes TOOLBAR-02's disabling while only the cards show. Verification: the network scenario (widgets with the files, the Network view on every tab, switching to Performance from the widgets and back), the existing suite's Maintenance and Performance checks, and Help. |
| LAUNCH-01 | "Start with Windows" uses a current-user Task Scheduler logon task with no delay and normal process priority (not the Task Scheduler default below-normal 7) that starts `Pathweft --tray` with standard rights, replacing the HKCU Run value; an existing Run value is migrated and removed. Task actions reference only the protected Program Files executable; other installations keep the Run value and say why. Disabling or uninstalling removes Pathweft's tasks exactly; Startup in Maintenance identifies them as Pathweft's own. |
| ACTIVITY-01 | Settings → Startup "Record app activity" registers, through the shared administrator session (one approval, no extra UAC), a hidden elevated logon task (highest privileges, no delay, normal priority) for a windowless recorder in the protected executable. It consumes Windows kernel process start/stop events (no polling) and records executable path, PID, parent PID and start/exit time; the stop event supplies lifetime CPU cycles, peak private commit and I/O read/write bytes, and a 30-second system process snapshot attributes running programs' use to time. CPU seconds are derived from cycles at the nominal frequency and say so. Inaccessible values stay explicit. No hashing, signature or publisher lookup, blocking, alerts or network. It runs from sign-in to sign-out independently of the browser window and stops and is unregistered when turned off. The browser stays unelevated. |
| ACTIVITY-02 | Roll process trees up into launching workloads (for example one build command) with process count, CPU time, peak memory, I/O and duration. Processes shorter than one second and below small resource thresholds are counted in their workload but not stored individually. Per-executable totals and time ranges aggregate all observations. Lost or dropped events are counted and reported, never silently omitted. |
| ACTIVITY-03 | The recorder owns a separate transactional activity store under DataFolder.Bulk, read (never written) by Pathweft and MCP; batched writes at most every 30 seconds; retention follows the existing 1/7/30-day setting. The store is limited to 1 GiB (raised from 128 MiB by ACTIVITY-07); when full, the recorder trims the oldest history and retries the batch once, and a batch still not written is counted as dropped. On, off, idle and locked intervals come from recording gaps and the input desktop and last-input time sampled at each batch. Without the recorder, the existing ten-second heavy-app snapshots remain and are labelled incomplete. |
| ACTIVITY-04 | Impact budget: recorder at most 1% normalized CPU and a 32 MiB private memory target (kept as low as practical) averaged over a qualified burst of at least 2,000 process starts per minute (a real parallel build), with lossless start/stop counts at that rate or explicit loss reporting. Idle cost stays within the existing recording off-mode budgets. |
| ACTIVITY-05 | Extend the existing read-only stdio `--performance-mcp` with run history, workload totals, per-application usage, top consumers over a range and on/idle intervals, under MONITOR-12's constraints (no WPF, elevation, sampler, listener or client configuration; validated input, bounded output with truncation, structured errors). |
| ACTIVITY-06 | Qualify real event recording, aggregation, store, retention, task registration/removal and priority, sign-in start order relative to Run entries, UAC approval/cancel, burst budget and MCP protocol. Compare MCP history with AppControl over at least three days of normal agentic work before recommending AppControl's removal. One normal independently verified release. |
| ACTIVITY-07 | Owner request 2026-11-22 ("would it be costly to store the basic process details?", then "don't fall sort of anything that is an improvement"): each recorded run also keeps its command line and starting folder. The command line comes from the kernel process start and rundown events, so short processes are not missed; the starting folder is read once from the new process's parameters, null when it already ended or is protected. Before storing, passwords, tokens, keys, bearer values and URL credentials are masked, and text is capped at 2,048 characters with the original length noted. Texts are stored once and referenced; unreferenced texts are removed with expired history. MCP get_run_history returns command_line and working_directory and its name filter also matches the command line; get_workloads returns the first process's command line. Stores from 1.1.87 and earlier keep answering (nulls for those runs). The recorder's mutex, stop event and session names carry the profile instance when PATHWEFT_PROFILE is set, so a test recorder never replaces the signed-in one. Settings and Help say what is kept. Verified by the release self-test (masking and cap), a packaged check of old and new stores, and a private elevated recorder run. |

### Protected installation and packaged folder callers (S45)

The user's 2026-11-10 instruction to move the program to Program Files supersedes
the earlier per-user installation-location requirement for this correction. A
Codex packaged process sees the opted-in Folder/open DelegateExecute value but
cannot see Pathweft's per-user COM class; its Open in Explorer action fails with
"Class not registered". A diagnostic machine COM registration made that same
action open Playground in Pathweft, but was removed immediately when its target
DLL was found writable by Authenticated Users. The machine class is absent again.

| ID | Required behavior and acceptance |
| --- | --- |
| SHELL-04 | Install the executable and native shell DLLs under an administrator-protected Program Files location, with no writable-user machine COM server path. Register the x64 and x86 native class for packaged callers only through the protected installation, while preserving opt-in per-user Folder/Directory/Drive verbs and exact prior-owner restoration. Migrate the currently enabled route from D:/Tools/Pathweft without losing profile, tabs, settings, Win+E ownership or selected-file reveal. Codex's actual Playground Open in Explorer action and the browser's actual Show in folder request must open the requested folder in Pathweft, with selection preserved where supplied. Disable/uninstall restores prior per-user verbs and removes only Pathweft-owned machine COM entries. Verify protected ACLs, packaged class visibility, normal-user and packaged caller behavior, update/restart and rollback. |
| DELIVERY-04 | The normal updater must elevate the protected installer through Windows consent, retain its original caller/update identity and progress, and never acknowledge a partial replacement as success. Deliver one normal release containing the protected installer and native router, independently retrieve its assets, then install and verify the real Program Files version and both live shell workflows. Keep the previous installation until the protected package, machine class and unchanged data location are verified; then retire it through its own uninstaller, restore the opted-in routes and helper with the new executable, and retain the published prior installer as rollback through that transition. No intermediate release. |

### Npm cache cleanup correction (S44)

The installed 1.1.48 Cleanup review reports Npm's package cache, but Clean ends
at zero completed because Npm creates a diagnostic log under its cache root
during Pathweft's own recheck. The reviewed package cache has not changed.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-24 | Measure and compare only Npm's configured `_cacache` package store, which its installed `cache clean --force` command removes. Npm logs, `_npx`, prebuilds and other siblings must not inflate the preview or cause a false changed-cache rejection; a changed configured root or changed `_cacache` still prevents an unreviewed removal. While the native manager command runs without per-entry progress, show an active indeterminate progress bar and truthful status rather than a frozen zero counter. A preflight failure must be identified as a failure, not a completed cleanup. Verify an owned cache fixture where Npm writes logs between review and Clean, the changed-store rejection, the actual popup and delivered package, then publish and installed-verify a normal corrective 1.1.49 release. |

### Automatic Maintenance freshness and concise Cleanup details (S44)

The user's 2026-11-10 instruction supersedes the manual Refresh and generic
Analyze/re-analysis controls in MAINT-06 and MAINT-18. MAINT-06's automatic
initial review and protected-data boundaries remain; MAINT-18's fast cached
navigation remains. No refresh control is required for prior acceptance.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-20 | Remove the shared Refresh and generic Analyze buttons from every Maintenance category. Entering Maintenance automatically reads all category summaries and reviews Cleanup. Activating a category immediately shows cached rows, then refreshes its Windows state asynchronously when needed; returning to Cleanup automatically updates its review without deleting data or prompting for elevation. Completed actions automatically update their affected rows and summary. Protected Cleanup rows require explicit category-specific administrator review through Maintenance's own backend; standard entry must not request elevation. Preserve cancellation, exact cleanup review safety, selected identity, filters, sorting, and the quick Cleanup-to-Startup transition. No polling timer or blocking tab switch. Verify an owned external Startup change appears after tab activation without a button, refreshed Cleanup after an action, button absence across all five categories, and a normal independently and installed-verified release. |
| MAINT-21 | Cleanup's Details column uses brief, consistent descriptions of the action and its consequence. Move cache paths, unavailable-entry counts, scan examples, and similar diagnostics out of the table summary while retaining them in the selected assessment or operation result when needed to explain scope, partial access or failure. Preserve counts, size, truthful state, and useful failure reporting. Verify manager and built-in Cleanup rows in the actual UI and delivered package. |
| MAINT-22 | Show the Recommendation column only in Windows tweaks, where the reviewed catalog covers the displayed settings. Remove it from Startup, Services, and Windows apps, whose current installed inventories have sparse or no qualified matching rules. Do not infer advice for arbitrary startup entries, services, or apps from a donor preset or a name resemblance. Retain exact matched guidance and source in the selected assessment; keep actual State, identity, sort, filters, and explicit actions. Verify all four non-Cleanup headers and selected detail behavior in the actual UI and delivered package. |
| MAINT-23 | In Maintenance, visually subordinate the inactive Performance icon while keeping its mode-switch action available. The administrator shield belongs only to Explorer browsing: disable and dim it while Maintenance is open, regardless of Explorer's background access mode, and restore its correct state when returning to files. Maintenance must use an independent elevated backend session for its protected Cleanup review and elevated Startup, Services, tweaks and app actions; the shield must neither start nor end that session. Protected Cleanup requires an explicit per-category review before Clean and preserves the exact reviewed scope. Verify mode visuals, backend separation, cancellation and release in the actual UI and delivered package. This current instruction supersedes S30's shared-session routing for Maintenance only. |

### UniGetUI package-manager Cleanup (S43)

The user's UniGetUI configuration lists WinGet, Scoop, Chocolatey, Npm, Pip,
Cargo, vcpkg, .NET Tool, PowerShell, PowerShell7, Installer and Bun as enabled.
Scoop remains governed by MAINT-14..17. User2026-11-09 selected reviewed
regenerable caches where a manager has no safe obsolete-version inventory.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-19 | Review the configured/installed UniGetUI managers above and add Cleanup coverage for every independently qualified obsolete-version, download or regenerable-cache action. Resolve each manager's actual configured location or supported native cleanup command, not a guessed global path. Show a manager-specific preview, scope, useful count and size where safely measurable, and expected loss of cached offline/reuse data; require explicit Clean and recheck the reviewed manager/root/current state before mutation. Preserve installed/current packages, active consumers, shared build dependencies, manager databases/indexes, user downloads and unrelated configuration. Never treat WinGet's configured Downloads folder or a vcpkg/Cargo build tree as a disposable cache. The user's 2026-11-09 correction supersedes the placeholder-row presentation: Cleanup must list only installed managers with a real qualified action; document managers without a safe generic action outside the table. Do not show vague states such as `No safe cleanup` or `HTTP cache present`, or a false `Unavailable` for Pip when the configured Scoop Python is installed. Keep UI responsive, allow cancellation at safe boundaries, and report partial failures honestly. Verify owned manager fixtures and actual installed-manager read-only inventory, then deliver and installed-verify a normal corrective release. |

### Maintenance tab navigation (S42)

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-18 | Switching from Cleanup to Startup displays the Startup view without waiting for a second registry, Startup-folder and Task Scheduler enumeration. Reuse rows already loaded for the Maintenance summary; when rows have not yet loaded, show the selected view and an explicit loading state while enumeration runs asynchronously. A user Refresh and a completed Startup action still obtain fresh Windows state. Preserve the selected row, filters, sorting, action availability, card summaries and existing cancellation/lifecycle behavior. Verify an actual Cleanup-to-Startup transition and fresh Refresh/action results before the combined normal release. |

### Direct Maintenance actions (S40)

User2026-11-09 requires guidance when selecting an entry rather than a second
confirmation after an explicit action. This supersedes earlier inline action
confirmation requirements in MAINT-09 and prior Maintenance criteria.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-12 | Show applicable action effects/guidance in the selected-row explanation before acting, including Cleanup's reviewed-file scope. Explicit Apply/Disable/Clean reviewed/Remove/Restore and Create restore point execute directly without an application confirmation step. Double-clicking a real Startup row disables an enabled entry or restores its Pathweft-saved original state; rows with no supported transition, headers and empty space do nothing. Retain explicit action buttons/keyboard accessibility, unsupported/busy gates, exact-state journal/external-change protection, and shared administrator-session/UAC handling. Do not auto-elevate on selection. Verify real owned Startup fixture double-click round trips, direct buttons/Restore, selected information, ignored header/empty gestures and busy handling without mutating user entries; verify one normal final release independently. |
| MAINT-13 | The selected assessment is read-only but supports mouse/keyboard text selection and Copy of the complete identity, registry value/command, effects and guidance. Preserve the existing themed compact explanation and link, with no white editing surface or mutation. Verify selected text exactly without using the user's clipboard. |

### Package-manager cleanup (S41)

User2026-11-09 requests package-installer leftovers in Cleanup, illustrated by
obsolete Scoop app-version folders beside a current junction. Start with Scoop
download-cache and obsolete-version inventory. Preserve the current target,
persistent app data, active consumers and manager bookkeeping. No age-based
folder sweep or Windows Installer-cache purge. Integrate analysis/review/action
with the existing Cleanup tab/card and verify owned package fixtures and one
combined normal release after S40 and S41 acceptance.

MAINT-16 (S41 responsiveness correction, revised by the user2026-11-09): automatic Cleanup analysis must not
lock the browser's navigation or its read-only Maintenance inspection. Keep
selection, sorting, selected details and already loaded category tabs usable
while analysis runs; mutation and duplicate analysis remain gated. Leaving
Maintenance cancels/drains the original scan without withholding the file view. Observe
cancellation throughout Scoop consumer-check enumeration and between native
registration calls; retain active-package protection and release every native
session/handle on cancellation. Show the category being analyzed in its row.
The brush first replaces the bottom cards only, just like Performance. A card
opens its analysis section; Back to files restores the browser and keeps the
cards. Leaving Maintenance mode cancels/drains its original work without blocking
switching modes or file tabs. Keep the hidden-files eye visible; suppress its
selected square in Maintenance/Performance and restore the preserved browser
state on return. Disk-analysis enabled/selected state has one context-aware
writer and must not oscillate on statistics updates.
Verify actual UI actions during an event-held scan, cancellation during native
Scoop resource registration, original-task drainage and repeat entry. The
published1.1.39 independent popup-search assertion failed; preserve and
investigate that result, without weakening the assertion, before independently
qualifying the corrected release. An unreplicated diagnostic is not evidence of
a repaired production search defect.

Delivery correction2026-11-09: independent1.1.41 and1.1.42 probes reproduce
the real-index search rejection while Everything's notification window is
temporarily marked hung; an independent read-only Everything CLI query succeeds.
The SDK's nonwaiting query is asynchronous and the client already uses a
dedicated dispatcher and correlated reply. Remove the advisory hung-window
preflight that rejects an otherwise available query; retain native IPC error,
engine identity, cancellation and reply checks. Qualify the real index search,
compact popup and Maintenance review from the final downloaded package.

MAINT-14: add Scoop obsolete installed versions and completed obsolete download
cache entries to the existing automatic Cleanup queue. Resolve the current-user
Scoop root/cache from its environment/configuration and defaults. Identify
installed versions using Scoop metadata and a valid current junction; ambiguous
or no-junction installations are preserved. Exclude the Scoop manager itself,
current version/cache, partial downloads, unknown files and persistent data.
User2026-11-09 explicitly replaces the per-file review/deletion contract for
obsolete Scoop versions: inventory candidate version folders and estimate bytes
using Everything only; an absent size remains unknown and never causes recursive
enumeration or excludes an otherwise identified obsolete version. Analysis never registers package files with Restart Manager
or creates per-file deletion manifests. On explicit Clean, recheck current binding
and installation metadata, then remove each obsolete version
folder recursively. Contents added/changed within that obsolete version are
included, as requested; never traverse persistent-data links or other reparse
targets. Current versions and external persistent data remain protected. An
in-use obsolete version can be partially deleted before Windows rejects a
locked member; report that incomplete result. Download-cache cleanup retains
its exact reviewed-file contract.
MAINT-17: correct the reported two-minute analysis and unresponsive/opaque Clean.
User correction2026-11-09: do not run a package-use preflight. The user wants
reviewed obsolete folders deleted directly, letting Windows reject files in
use. Register no individual files or executables with Restart Manager; do not
enumerate package members for a use check or require administrator access for
this action. Preserve current-version binding and persistent links. A lock may
make recursive deletion fail after partial work; report the incomplete version
and retained locked member honestly rather than claim it was cleaned. Verify
that Clean begins deletion without a consumer-query delay, that a locked member
is reported, and that no host Scoop package is deleted as a test.
User-reported installed 1.1.44 regression: 15 reviewed obsolete versions were
skipped because Scoop's persistent-data junction names have the ReadOnly bit.
Remove those junction names during the obsolete-version deletion without
changing their persistent targets or contents. Retain honest failure reporting
for genuine locks and permissions. Verify the exact ReadOnly-junction behavior
in an owned fixture and verify the corrected installed release before retrying
the previously selected host obsolete versions.
Installed 1.1.45 retry removed 14 of those 15 versions but stopped at an
ordinary ReadOnly `msys2/.../cacerts` file in the last partially removed tree.
When direct native deletion fails for this reason, clear ReadOnly only on
ordinary remaining members of that obsolete version and retry deletion once;
never change attributes through a reparse point into persistent data. Preserve
the current binding and genuine lock/permission failure reporting. Verify an
owned ReadOnly regular file and the corrected installed release, then remove
the exact remaining MSYS2 residual without sweeping other Scoop versions.
Clean immediately opens a themed, modeless deletion window with phase/current
folder, completed/total progress and cancellation. Native recursive deletion is
one operation per version; cancellation stops before the next folder and must
not claim that an in-flight native operation has already stopped. Navigation,
selection, sorting and loaded Maintenance categories remain usable during Clean;
duplicate actions stay disabled. Report actual completion, skipped folders and
errors, and auto-close successful work. Verify actual owned deletion/cancellation,
busy/current/persistent preservation, missing-index inventory, held-worker UI
navigation and real phase timings. Never mutate host Scoop packages as a test.
Show candidate names/paths in selectable assessment and aggregate their bytes
in Cleanup. Verify owned fixtures for normal cleanup, current retargeting,
whole-version removal including new/changed members, busy files, hardlink names,
persistent links and active executables; never
clean the host's package installation as a test. Final S41 delivery bundles S40
and MAINT-14 in one normal independently verified release.

User refinements2026-11-09: all Maintenance tables use compact single-line
details and the same selectable selected-item well (including Services).
Expand the sparse guidance using the reviewed donors/primary sources, retaining
exact identity and explicit feature-loss conditions. Repair app-owned Startup
matching after the source-detail format changed. Unknown entries must not be
invented as safe. Configuration qualification is required for disable/apply
recommendations; documented Keep enabled guidance can be verified read-only
against exact installed Windows services and their native dependent features.
Show review coverage clearly; lack of a rule is distinct from a recommendation.

MAINT-15: complete the donor adoption requested again on2026-11-09. Add real,
individually selectable Windows settings from the pinned MIT Win11Debloat source,
covering privacy/suggestions, Explorer, Start/taskbar, appearance and local input/
power preferences. Each action has inspectable exact registry targets, current
state detection, build bounds, specific effects and exact journal-based Restore;
no donor preset/default reset, script execution or automatic application. Keep
network/DNS, app installation, security enforcement and thermal controls excluded.
Verify every new action through the real worker Apply/readback/Restore in the
disposable guest. Expand exact service guidance, repair app-owned Startup identity
matching, retain honest unknowns, and show assessed coverage. Verify compact rows
and the complete selectable detail well for Services and Startup, all themes/
scales/narrow layout, package/source notices and combined independent delivery.

### Maintenance recommendations and categorized settings (S39)

User2026-11-08 authorizes implementation of MAINTENANCE-DONOR-REVIEW.md and
Win11Debloat-like categories. This substantial feature has normal final-release
authorization; S38's prohibition on compiling/releasing that tiny fix alone is
preserved. No automatic optimization or mutation of the host is authorized.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-08 | Bundle an inspectable versioned JSON guidance catalog with stable rule IDs, exact targets, Windows build applicability, suggested action, rationale, lost features, primary/donor sources and review/qualification dates. Startup, Services, Windows tweaks and Windows apps show Keep enabled, Optional, Advanced or Not assessed separately from actual state. Unknown identities remain unassessed; no inference from resource use, broad name patterns or a donor preset. Catalog data cannot introduce executable commands or privileged write targets. |
| MAINT-09 | Group existing Windows tweaks into meaningful categories inspired by Win11Debloat (Privacy and suggestions, Appearance, System, File Explorer, Start and taskbar, AI). Search and category filtering operate locally over the existing rows. Keep the five bottom Maintenance cards, sortable table, keyboard selection, selected identity and exact-state Restore. Expose effect, applicability, source and selected service dependencies/account/executable details in the existing pane and action confirmation. No extra category sidebar, blanket recommended selection or new daemon. |
| MAINT-10 | Gate unsupported tweak actions both in UI and worker, retaining Restore of already saved state. Read native service dependencies and distinguish Manual/Disabled and saved original/Windows default. Exact matching for Pathweft's own startup commands may identify its enabled capabilities; third-party entries without verified identity stay unassessed. Never replace exact journal restoration with donor defaults. |
| MAINT-11 | Verify catalog completeness, exact matching, unsupported builds, source integrity, search/group/sort/selection and disabled/loading states. Qualify adopted actionable rules in a disposable Windows guest with native apply/readback, exact original restoration and dependent-feature configuration checks. No host service/startup/tweak changes. Capture compact dark/light100/150 and narrow evidence under the Huashu contract; independently verify one final normal release and clean spent scratch immediately after consumers exit. |

Huashu contract: retain the app's StatCard surfaces, theme/accent resources,
16-DIP spacing, existing body typography and compact five-card navigation.
Use a wrapping filter row above the table, subtle category headers and a bounded
selected-item explanation below it. Recommendation text plus a small symbol
must remain understandable without color. Source/applicability text belongs in
the explanation, not a wide debug column. At narrow widths filters wrap and the
table scrolls horizontally; no white native controls or inaccessible actions.
Network/DNS, package management, security enforcement, remote features and
hardware/thermal monitoring remain excluded. Existing typed actions are the
adoption boundary; this stage adds guidance/categories, not unreviewed presets.

User refinement2026-11-08: category dropdown text and arrow must share vertical
alignment at100/150-percent scaling. The Tweaks card counts applicable pending
recommendations, not every unapplied setting: qualified Optional actions not yet
applied and Keep enabled settings currently disabled by that tweak. Applied
Optional, Advanced, unassessed, unsupported and inaccessible actions are omitted.
Filtering does not change the whole-category summary; no action is auto-selected.

### Updater scratch lifetime and live analysis disclosure (S38)

User report2026-11-08: Runtime/Temp contains26 successful updater downloads,
while analysis temporarily shows their8.9GB aggregate without the file children
and labels a changing snapshot Incomplete. S38 is source-only per the user's
subsequent explicit instruction: no further compilation and no release for this
fix. Retain the already completed checks; bundle the source in a later release.
Keep the installed per-user/relocated profile binding; the user's question about
beside-binary config is explanatory, not authorization to migrate it.

| ID | Required behavior and acceptance |
| --- | --- |
| STORAGE-01 | Successful updater downloads are owned through the exact installer process exit, then removed. Cancelled, rejected and unlaunched downloads are discarded. Recover abandoned owned downloads on the next normal launch; never delete a running installer, unrelated Temp members or a replaced file. Verify actual process-completion and HTTP/cancel/error workflows. Remove the evidenced obsolete live downloads using reviewed exact-file cleanup after provenance/consumer checks. |
| SPACE-08 | Expanding a branch presents its actual direct files during unrelated root scanning, without another recursive scan, unbounded whole-tree file materialization or premature owner completion. Distinguish changed snapshots from terminal partial coverage; display queued refresh as updating, never Incomplete for ordinary active work. Preserve last known values, typed denial, cancellation, navigation and resource bounds. Verify a held unrelated scan, expansion, invalidation and true denied-child cases with actual UI/native operations. |

Huashu contract: retain existing compact tree columns, palette, typography,
chevrons and widths. Use concise status text with contextual cause details;
no modal or new settings. Final delivery for this request is the verified source
commit and exact legacy cleanup; do not create a package or version bump.

### Drive-scoped performance detail (S37)

User request2026-11-08: adapt SysOptimizer's Disks detail into the existing
Performance > Drive I/O investigation view, scoped to the physical drive backing
the current path. Reuse donor logic where applicable and Pathweft's current
collector/history/layout. Include read/write throughput, latency, active time
and available drive health facts (identity, temperature, remaining life, powered
hours, writes, Windows health). Qualify donor source and Windows support before
adoption; never invent missing health facts or match disks by display-name alone.
No unrelated all-drive dashboard, network features, CPU/motherboard/fan monitoring
or automatic driver installation. Broader THRM/Taskbar Thermals remains deferred.

| ID | Required behavior and acceptance |
| --- | --- |
| DRIVE-01 | Existing Drive I/O investigation shows current backing-drive read/write, latency and active-time details with a shared time range and theme/layout consistent with the current investigation. Reuse qualified donor implementation; preserve path-to-drive identity across navigation and truthful unsupported virtual/network cases. |
| DRIVE-02 | Present only available, correctly attributed drive-health facts with source/unit context and clear unavailable/permission states. Reuse approved shared administrator access where needed, without blanket elevation or driver deployment. Bound background work, collection/storage and lifecycle; verify real native mapping, telemetry, permissions and representative rendered sizes/themes. |

S37 follows S36 source/native/UI acceptance. One combined final release includes
S35/S36/S37 after all implementation criteria pass, followed by independent
download/package checks and installed readback when the user updates.

### Protected-folder presentation and analysis access (S36)

User refinements2026-11-08: a denied folder must not look empty. Status-bar
diagnostics do not constitute the user-facing explanation. Preserve typed read
failures and show an in-pane Access denied explanation, a direct action using
the existing shared administrator session, and a faint red diagonal Access denied
ribbon matching the Read-only stripe. Clear it after successful reads or leaving
the destination. Keep normal empty folders normal and generic I/O failures distinct.

| ID | Required behavior and acceptance |
| --- | --- |
| ACCESS-04 | Protected Standard browsing presents Access denied in the pane, actionable administrator retry, accessible text and faint red edge-reaching ribbon. Use the existing shared session without reopening the app. Denied/cancelled elevation preserves destination and explanation; successful retry clears the state. No stale asynchronous error after navigation, no administrator-only rows exposed after switching to Standard, and no reliance on localized exception text. Inspect actual dark/light100/150-percent layouts and narrow presentation. |
| ACCESS-05 | The same shield controls real filesystem access in the existing disk analysis view. Drain the original scan before replacing its access context. Preserve root, mode, expanded identities and appropriate selection; Standard must not retain privileged-only descendants, totals or saved listings. Verify actual pane analysis and repeated Standard/Administrator changes on a real disposable protected fixture, shared-helper reuse and natural retirement. No changes to user ACLs/data. |

Huashu contract: reuse the existing pane typography, theme resources, compact
button and diagonal Read-only ribbon geometry. Put the explanation and action in
the list content, with diagnostic details secondary. No modal error or white busy
surface. S37 owns final combined delivery after both stages' criteria pass; S35's
instruction prohibits a standalone icon-only release, not this functional repair.

### Toolbar action accents (S35)

User refinement2026-11-08: add restrained blue details to the remaining neutral
toolbar artwork. New file uses a blue plus badge like New folder; Hidden uses a
blue slash only while hidden files are concealed; Terminal accents its C:\
prompt; Performance accents the trace; Delete accents its inner slots. Keep
existing neutral silhouettes,16-DIP canvases, compact hit areas, group spacing,
tooltips, accessible states and actions. The user then clarified: map only blue
icon details to the current application accent; keep neutral outlines unchanged.
Reuse the existing accessible accent tone and system ink in high contrast.
Refresh already-open controls without retaining old accent-color variants.
Further refinement: accent the smaller gear of Diskweft's dual-cog glyph and
the brush collar between bristles and handle. Preserve the original terminal
glyph and its exact lettering; recolor that geometry rather than replacing
the characters with a different font. The two-pane icon also accents only its
middle divider; its outer frame and the one-pane icon remain neutral.
Inspect actual dark/light/original,100/150-percent, narrow and hidden/visible
states. This is a source-only refinement: the user explicitly directed holding
publication until more changes are included. No standalone icon release.

| ID | Required behavior and acceptance |
| --- | --- |
| CORE-25 | Consistent action details for New file, Hidden, Terminal, Performance and Delete. Map the icons' blue detail fills/strokes to the existing application accent, retaining neutral outlines, compact geometry, native/fallback support and system high-contrast ink. Verify actual accent changes, rendered artwork, Hidden toggle and existing actions/themes/scales. Commit the verified source; publication remains held by the user's explicit instruction. |

### Automatic Maintenance review and sortable tables (S34)

User refinements2026-11-08: entering Maintenance queues every Cleanup category
and updates its summary without row-by-row Analyze clicks. Every Maintenance
table must sort, particularly enabled/disabled state. The renewed administrator
toggle request activates the already specified S30 after this cohesive usability
stage; deliver S34 and S30 together in one release, not an intermediate release.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-06 | Entering Maintenance automatically performs one sequential, cancellable read-only Cleanup review of all categories, publishing each completed estimate to its row and bottom summary. Preserve completed exact reviews across category navigation. Initial standard-access analysis never prompts repeatedly or deletes files; protected remainder can be explicitly reviewed through the approved administrator session. Refresh/re-analysis remains available without requiring a selected row. Hide/exit cancels and drains the original work and retires manifests. Partial access and cancellation remain truthful without blocking independent categories; deletion still requires selection and confirmation and preserves new/changed/busy files. |
| MAINT-07 | All displayed Maintenance column headers sort in both directions, with visible/accessibility direction. Size uses numeric bytes, not formatted text. Name/identity break ties deterministically. Retain per-category sort and selected identity through refresh, analysis row replacement, apply/restore and navigation. Exercise actual headers across all five tables, numeric ordering, row replacement and dark/light100/150-percent layouts. |

Huashu contract: preserve existing compact WPF main pane, five bottom cards,
palette, table headers and command spacing. Add only a small header chevron and
concise queued-analysis progress. No white busy surface or extra navigation UI.


### Maintenance coverage and table-state corrections (S33)

User refinement2026-11-08: eliminate the temporary white table in every module;
expand common Windows startup coverage with a visible persistence Type; replace
the inherited ten-service shortlist with actual installed service enumeration;
correct the Performance toolbar command while Maintenance owns the main pane.
The original SysOptimizer shortlist was a tune-up catalogue, not a complete
Windows inventory. Preserve its source/license provenance, not its coverage limit.

| ID | Required behavior and acceptance |
| --- | --- |
| MAINT-01 | List tables retain the current dark/light palette while loading, disabled, confirming and cancelling. Fix the shared template/state causing the white surface; preserve real selection, scrolling, virtualization and keyboard access. Verify actual rendered enabled/disabled/loading states across Maintenance categories and other shared table consumers at100/150-percent scale. |
| MAINT-02 | Startup enumerates current-user/all-user Run and RunOnce registry views, policy Run entries, per-user/common Startup-folder files/shortcuts and registered scheduled tasks with logon or boot triggers. Show Type, scope, current state and location/command; distinguish task triggers and disabled Windows startup approval. Keep stable source identities and existing Run restore journals. Do not claim exhaustive Autoruns/security-hook coverage. Reads never launch entries, tasks or shortcuts and require no elevation; inaccessible sources are explicit without hiding independent readable rows. |
| MAINT-03 | Disable/Restore for the supported startup types preserves exact original state and rejects newer external changes. Registry value type/hive/view, Startup approval, shortcut identity/content and scheduled task enabled state remain source-bound; do not delete tasks or recreate their definitions. Journal durably before mutation; cancellation and readback are honest. Native mutation tests use only task-owned fixtures through the appropriate isolated Windows boundary, never user entries. |
| MAINT-04 | Services lists all installed Win32 services via native SCM, not only the donor catalogue or kernel drivers. Show actual service/display name, running state, startup mode, description and scope; keep unreadable properties explicit. Use native service identity for explicit Stop/disable and exact saved configuration Restore, with protected/dependent-service errors surfaced. Summary reports all installed and automatic counts. No blanket recommendation or automatic service change. |
| MAINT-05 | Performance and Maintenance are mutually exclusive pane modes. Entering either exits the other; only the actual visible mode has an active toolbar/accessibility state. Clicking the active mode or Back restores files and ordinary statistics, without resurfacing a hidden prior analysis. Verify both initial statistics/performance modes, category changes, repeated navigation and browser-state preservation. Complete focused source/native/rendered acceptance and one normal independently verified release with installed readback. |

Huashu contract: retain the current main-pane layout and five bottom card tabs,
existing palette/Muted/Accent/row templates and compact actions. Startup gains a
150-DIP Type column; irrelevant Size is omitted from Startup/Services, and Service
startup mode has its own column. Table content keeps its theme during busy states;
no white placeholder, extra sidebar, new collector, external tool dependency,
network/security module or S30 reusable-admin-session work is introduced.


Release authorization 2026-11-08: the user explicitly lifts the one-time pause
and requests publication. Resume S31's final delivery gate for the integrated
MONITOR-21 and completed S32/ADOPT-01..06 result as normal release 1.1.34.
Verify the actual package and independently downloaded assets through the
established release path. No additional publication confirmation is required.

User authorization 2026-11-08: implement the agreed local SysOptimizer adoption
and brush-led Maintenance, reusing pinned donor source as far as compatible.
All network functionality (not only DNS), remote monitoring, package management,
execution security, blanket optimization/memory trimming and duplicate scanners
are excluded. Hardware sensors/disk health/power/fans/FPS/peripheral monitoring
are deferred to a separate THRM/Taskbar Thermals consolidation assessment; they
are not acceptance requirements of this adoption. Preserve existing Diskweft
expandable largest-first folder tree and existing duplicate finding. Publication
was held for user validation; that hold is now lifted by the release instruction
above. S32 owns the following integrated source outcome.

| ID | Required behavior and acceptance |
| --- | --- |
| ADOPT-01 | Compact 16-DIP brush command opens themed Maintenance in the current main-pane area and replaces the bottom statistics with five summary-card tabs: Cleanup, Startup, Services, Windows tweaks and Windows apps (optional preinstalled apps). No additional category sidebar. Show analyzed recoverable bytes, enabled Run entries, reviewed automatic services, unapplied settings to review and installed optional apps; state each count's scope, do not invent estimates or treat every tweak as recommended. Preserve cleanup reviews across tab switches. Opening a category is read-only and never elevates. Active-state/tooltip/keyboard accessibility, narrow layouts, theme/scale behavior and Back to files/toggle restore the actual browser selection/path/scroll. Preserve transfers, preview and performance state. No standalone donor UI or extra collector. |
| ADOPT-02 | Cleanup analyzes explicit curated categories before action. Show review counts/bytes and apply only that review's unchanged files, skipping replacements, links, live/new files and inaccessible members. No recursive directory deletion or default all-category cleanup. Selection, cancellation and accurate partial/error reports are required; clean transient review storage when the review is replaced/closed. |
| ADOPT-03 | Startup and curated Services show actual state and scope. Explicit apply/restore preserves original registry hive/view/name/type/value and service startup configuration; restore must not overwrite an independently changed value. Journal the exact prior state durably before mutation; surface partial/failing actions honestly. No generic command runner. |
| ADOPT-04 | Borrow curated Windows tweak definitions with exact original-state restoration, current-state readback, restore-point action and validated selection export/import. Built-in app removal is explicit and current-user scoped, does not remove provisioning/all-user packages, and describes Store reinstallation rather than claiming undo. Use a narrow authenticated one-operation helper for privileged actions, preserving the unelevated GUI. S30 reusable admin-profile work remains separate. Real native verification uses task-owned fixtures, never modifies the user's chosen services/tweaks/apps as a test. |
| ADOPT-05 | Extend existing System analysis with local app CPU/RAM/GPU charts, user-requested selected-range CSV/JSON/HTML export, boot diagnostics and Windows/app/driver-change events, and on-demand local performance insights using shared retained observations. Compact Folder I/O shows useful read/write rates instead of the persistent debug-like Incomplete observations label; retain honest lower bounds and coverage detail in its tooltip/analysis. Reuse donor readers/rendering/report logic; preserve identity/gap semantics and bounded storage. No network/sensor fields, automatic reports, new recording setting or duplicate sampler. Missing Windows diagnostic access is explicit; UI queries are cancellable and stale results cannot replace current selection. |
| ADOPT-06 | Retain exact donor source/license/pin mapping and verify the actual in-app navigation, native read/apply/restore/permission/cancel boundaries, malformed inputs, lifecycle, existing browser/performance regressions and representative rendered dark/light/100/150-percent layouts. Publish the completed verified result through the resumed S31 delivery gate. |


S31 corrective reopening, user instruction 2026-11-08: the automatic rolling
hour must include process snapshots for hover, moment and range investigation,
not merely aggregate graph points. The earlier aggregate-only interpretation
did not satisfy the request. Capture recent selected CPU/RAM/GPU app observations
every 10 seconds from the existing shared collector even while hidden/in the
tray, bounded to one hour. Queries combine them with older saved observations
without double counting. Preserve true gaps, PID/start/GPU identities and the
automatic persistent history; no command-line retention, new collector, extra
elevation or MCP activation. Latest direct clarification supersedes the earlier
opt-in persistence policy: REMOVE the recording/saving switch and its setting.
Collection and saving start automatically with Pathweft, even hidden/in the tray.
Ignore legacy performance.record values and stop serializing that obsolete key.
Retain the existing 1/7/30-day retention control (default 7 days), a 256 MiB SQLite
database ceiling with oldest-first capacity pruning and bounded WAL/checkpoint
backpressure. Never erase the history on migration or require a manual enable.
Recent aggregate history keeps its existing 8 MiB qualification budget; the new
one-hour process snapshot ring has a separate 8 MiB budget in the 45-process,
two-adapter workload. Existing steady CPU/private-memory budgets remain unchanged.

MONITOR-21 acceptance: from a fresh profile with no database or recording switch, actual
background sampling -> hover/moment -> contemporaneous apps -> selected-range
top apps/app history -> Now works automatically. Verify CPU/RAM/GPU identities,
overlap with saved facts, durable restart/read-only MCP, gap/empty/cancellation
states, one-hour memory/CPU and database/WAL capacity bounds, tray lifecycle and
existing layout/privacy workflows. Optional column metadata remains demand-driven;
no background command-line/file-I/O logs. User explicitly requests
fix/verification and a pause before the next release; do not publish or install.
Reopen S31 only; S30 remains NOT STARTED. Prior 1.1.33 verification is historical
and does not establish MONITOR-21 acceptance.

### Performance continuity and process inspection (S31)

User refinement2026-11-08: range selection emptied the live graph and restoring
Last hour did not recover it. Recording must not be a prerequisite for inspecting
already-visible observations. Add CPU columns and click-to-pin inspection.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-17 | Analysis automatically combines available rolling-hour aggregate observations with older recorded observations, preferring live observations at overlap without double counting. Range, zoom, presets, reset/Now and navigation retain samples/events without depending on recording. Preserve true gaps, empty/error states and device identity. Live aggregates do not imply retained process snapshots; unavailable historical attribution remains explicit. No recording activation or new collection/retention. |
| MONITOR-18 | CPU process table offers a compact themed Columns chooser including executable path and command line. Resolve metadata asynchronously on demand, bound to PID/start identity; missing/exited/protected metadata is explicit. No elevation or persistent command-line recording. Keep column choices through live refreshes. Clicking a process row pins that identity above changing/sorted rows; clicking again or its unpin action restores ordinary ordering. Preserve pin/selection through refresh and never substitute a reused PID. Keyboard operation and accessible state are required. |
| MONITOR-19 | Verify recording-off range -> presets/Now -> recovered graph/events, mixed recorded/live overlap/gaps, repeated/cancelled queries, actual metadata, pin/unpin through refresh/sort/exit/PID reuse, themed narrow/high-DPI layouts, existing resources/privacy/browser state and one normal independently/package/installed verified release. |
| MONITOR-20 | Before this release, compare performance modules with the locally cloned SysOptimizer source and retain a feature/adoption matrix with exact source pins. Reuse applicable existing behavior rather than duplicate a collector or storage engine. Adopt its live process filtering, row reuse and half-percent stable ordering while preserving PID/start identity and explicit pinning. Filter locally without new sampling; executable/command matching uses only metadata already requested by visible columns. Audit background/tray CPU, memory/ring bounds, recording writes, hidden detail/metadata work, cancellation, native ownership and natural shutdown. Verify actual resource observations and regression workflows; do not activate recording, MCP or new drivers. |

Huashu: preserve the graph-led main pane, AuxiliaryAction/PreviewClipCombo,
Muted/Accent tokens, 32-DIP actions and virtualized GridView. Columns uses a
checked menu; optional long values use tooltip and horizontal scrolling. A small
monochrome pin marks pinned identities. No recording/source selector is added.
The CPU filter uses the existing AuxiliaryField palette/radius with a small
search glyph, "Filter processes" hint and visible keyboard focus border; verify
the rendered input and separate popup surface in dark/light and narrow/high-DPI.
S31 is the single ACTIVE stage, before the unstarted S30 administrator feature.
User clarification2026-11-08: remote-PC monitoring/features are excluded; this
integration concerns only the local computer. Donor comparison does not add
remote agents, listeners, credentials, device selectors or remote history.

### Reusable administrator access session (S30)

User refinement2026-11-08: a bottom application-toolbar toggle switches filesystem
browsing between standard and administrator access without reopening Pathweft.
One native UAC approval creates an app-owned elevated access session; existing
features needing elevation reuse that session while it remains alive. The main
browser stays unelevated. This is an access mode for the current signed-in user,
not a second Windows profile or a permission/ACL change.

| ID | Required behavior and acceptance |
| --- | --- |
| ACCESS-01 | Add a compact UAC shield immediately beside Show/Hide hidden files, using blue internal lines and a neutral outer outline matching the latest user reference and existing toolbar proportions. Expose Standard / Administrator browsing through active state, tooltip and accessible name. Initial mode is Standard; switching can be done without reopening or losing pane/tab/selection/scroll state. UAC denial leaves the previous mode and data intact. |
| ACCESS-02 | Authenticate and bind a narrowly scoped elevated helper to the exact Pathweft owner/session. One approved helper serves protected folder enumeration and existing privileged analysis/I/O requests; standard browsing stops issuing elevated enumeration requests but the approved helper can remain available until explicit End administrator session or full app exit. Stop traces when their ordinary visible scope ends. No scheduled task/service, credential storage, UAC setting changes, ACL changes or blanket privileged shell execution. Existing destructive-action confirmations and actual access failures remain explicit. |
| ACCESS-03 | Qualify real approved/denied/reused UAC lifecycle, standard/admin browsing of task-owned protected fixtures, privilege/mode indication, cancellation, owner exit/crash, non-owner rejection and unchanged standard drag/drop/profile identity. Bound idle cost and cleanly retire the elevated session. One normal independently/installed verified release after integrated acceptance. |

Design refinement2026-11-08: place the shield immediately beside Show/Hide
hidden files. Adapt the user-supplied `uac-shield.svg` silhouette: transparent
quarters, full cyan interior dividers and a neutral outer outline (white in dark
mode, dark in light mode, system foreground in high contrast). This latest
direction replaces the earlier monochrome-quarter rendering, not the session
behavior: Standard browsing leaves other privileged features' approved session
available. Active state, tooltip and accessibility distinguish browsing mode
from session availability. No blue/yellow bitmap or unrelated command recoloring.
The existing protected text-editor save must reuse this session too: retain its
explicit Save as administrator confirmation, hash-bound staged contents and
atomic destination replacement with original ACLs. Do not launch a privileged
shell command for saving, or acknowledge a save before replacement completes.
Windows' split-token model and authenticated IPC inform implementation:
https://learn.microsoft.com/windows/security/application-security/application-control/user-account-control/how-it-works
and https://learn.microsoft.com/windows/win32/ipc/named-pipe-security-and-access-rights.
S30 follows S29; it does not open a concurrent implementation stage.

### Interactive performance investigation (S29)

User reference2026-11-08: keep compact widgets; their expanded main-pane view
should provide graph-led investigation like the supplied SysOptimizer History
capture. Preserve Pathweft styling and existing recording/privacy boundaries.
Reuse and polish the donor's source implementation rather than rebuilding its
existing graph and interaction logic. Retain the selected original, exact pin and
license; adapt its data/theme/window bindings to Pathweft.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-14 | Expanded CPU/RAM/GPU/drive analysis provides a large time-labelled graph, grouped clickable event/spike markers, an overview with range selection, previous/next range and return-to-now controls. Hover shows the observed time/value; click locks a moment and shows contemporaneous recorded heavy apps. Selecting a range updates the summary/top-app facts for that interval. Keyboard access, explicit selection and empty/gapped/loading/error states are required. Compact cards retain their current layout. |
| MONITOR-15 | Derive markers from actual recording/counter/gap events and sampled threshold spikes; name their type, time and grouped count. Do not invent app launches, exact process lifetimes, cause, temperature or unrecorded metrics. Moment attribution must use a bounded neighbouring recorded sample and preserve PID/start/device identity; missing snapshots and historical drive/folder attribution remain explicit. Recording stays opt-in; no new collector, service, tracing scope, retention default or MCP activation. Reuse existing bounded history queries and display coverage/truncation. |
| MONITOR-16 | Verify real graph interactions -> moment/range queries -> linked tables -> reset/navigation/back to unchanged browser, including gaps, unavailable attribution, repeated selection, cancellation and shutdown. Render dark/light100/150%, narrow/wide with readable axes/markers, no clipping and existing theme/control tokens. Deliver one normal release with independent package checks and applicable installed readback. |
| MONITOR-22 | User direction 2026-11-13 (an emulator grew ~1 GB/min to 30 GB and exhausted RAM): RAM analysis derives a "Memory growth" event from the recorded heavy-app snapshots when one process identity gains at least 15% of installed memory (minimum 2 GB) over at least 8 minutes at 0.25 GB/min or more; working-set trims up to a quarter of the gain and stalls under 5 minutes stay in one interval and level periods before growth are excluded, so start-up bursts are not flagged. The row names the app, rate, duration and start/end working set. Spike markers sit at the observed peak and name the largest app there and, for RAM, the app that grew most since the spike began, marked as sampled and not proof of cause. Spike and growth markers use the theme caution colour; lifecycle and gap markers stay neutral. Selecting a spike or growth row investigates the apps at its peak. Computed at query time from existing history and the automatic recent snapshots; no new collection, notifications or MCP payload change. Verify a steady grower with a trim, a start-up burst, the installed-memory threshold, the unsaved recent-snapshot path, peak-placed attributed spikes and RAM-only growth events. |
| MONITOR-23 | Owner direction 2026-11-14 (issue #5; orphaned root-wide searches leaked ~1.5M handles each and crashed Explorer): handle counts live under RAM. Heavy-app samples (MONITOR-11) record each process's handle count, and also keep the top 15 handle holders; the system handle total and kernel paged/non-paged pool are recorded with the aggregate samples and shown in RAM details. RAM analysis derives a "Handle growth" event, one per process identity, when it reaches 250,000 handles or gains 100,000 within 5 minutes while still growing, with the caution presentation, RAM view only. The RAM table gains a sortable Handles column, hidden by default (unknown shows as —); no Handles column in the CPU table. Live CPU, RAM and GPU tables, app details and investigated moments mark a process whose parent has ended (a parent PID that is gone or now belongs to a later process). For a pinned process, Handle types reads a per-type count on demand only (types, never object names, bounded to a 256 MiB handle table) and Open drive I/O opens the drive card for the current folder's volume (not filtered to the process); End process acts only on an explicit confirmed click and rechecks PID and start time through the terminating handle, refusing a reused PID and Pathweft itself. MCP get_top_processes reports Handles and ParentEnded, get_events reports Handle growth; older history without these fields reads as unknown, not zero. Verify synthetic level/grower/stable cases, older-history compatibility, the column, and a real detached fixture holding handles for the parent-ended mark, type breakdown and identity-checked End process. |

Huashu design contract: the graph owns the available main-pane width and about
half the analysis height; a slim event rail above it and an overview below it
share one time scale. Existing Accent/Muted/StatCard resources, 10-DIP spacing,
32-DIP actions and virtualized tables remain. A selected moment has a vertical
cursor and a persistent textual summary; a selected interval has outlined handles
and a tinted band. Narrow layouts wrap compact controls; a finite-height scroll
area keeps the whole 180-DIP-minimum timeline and virtualized table reachable
when the available height cannot fit both. Keep time labels/hints within width.
No donor-specific window chrome, theme picker or maintenance navigation is added.

### Integrated system analysis (S28)

User-authorized first release: performance/history/read-only MCP before S25.
Maintenance, DNS, winget/apps, security enforcement and new hardware drivers
are excluded. Selectively adapt SysOptimizer MIT source at
6ddd104fe4fc3f990bc2a9b376e5795943541d49, preserving provenance/notices;
keep Pathweft's qualified counter, device identity and tracing ownership.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-09 | Widgets open System analysis in the main browser region: large graphs, range controls, themed selectors and sortable process/file tables. Back to files/Escape restore the same pane objects, tabs, selection and scroll; Back to files is the window's caption button left of Minimize, the History button while the files show (issue 112, spec 1.203). Hidden file commands cannot act on underlying selections. Keep cards at statistics height and qualify dark/light100/150% narrow/wide layouts using existing Huashu/Pathweft tokens. Supersedes bottom-only expanded details. |
| MONITOR-10 | Opt-in persistent CPU/physical RAM/per-GPU/per-drive history under DataFolder.Bulk, default off; explicit recording and 1/7/30-day retention. One sampler/writer, transactional persistence, indexed streaming queries, retention pruning and bounded memory. No background folder/file logs or new service/startup entry. Off stops recording/process enumeration but preserves old observations. Missing values/gaps/device identities/storage errors remain explicit. |
| MONITOR-11 | Shared UI/MCP queries provide summaries/peaks, top observed apps, app observations and events/spikes. Record a bounded heavy-app selection every ten seconds with explicit incomplete coverage and PID/start identity. Do not call sampled appearances exact launch/exit events or infer causation. Aggregate all matching observations; detailed output bounds report truncation. Missing/stale data and inaccessible processes are explicit. |
| MONITOR-12 | Bundle explicit stdio --performance-mcp with get_current_usage, get_usage_summary, get_top_processes, find_spikes, get_app_history and get_events. Read recorded history without WPF startup/elevation/another sampler/network listeners/client-configuration writes or activation. Finite version negotiation, input validation, structured errors and EOF exit. Qualify real subprocess protocol/read-only queries, restart persistence, retention/gaps/device/identity boundaries. Current usage is the latest recorded observation plus age, not invented live data when recording is off. |
| MONITOR-13 | Verify complete widget -> analysis -> record/query -> return -> restart -> same MCP facts, actual counters, layouts, tracing lifecycle and resource bounds. Keep existing off-mode budgets; recording adds at most 1% normalized CPU and 32MiB retained private memory in the qualified workload. Deliver one normal release with independent retrieval/package checks and applicable installed readback. |

Design contract: existing StatCard/Muted/Accent/AuxiliaryAction/PreviewClipCombo,
10-DIP gaps, minimum32-DIP actions, flexible graph above virtualized tables,
wrapping controls at narrow widths. Analysis replaces the main browser region,
not bottom cards. MCP is packaged but no client is enabled or reconfigured.

User refinement2026-11-07: S27 COMPLETE through verified1.1.30 for MONITOR-06..08 and supersedes
S18's focus-only folder-collection behavior. Graphs span the actual observed
history across their available width (up to one hour), retain real gaps, and
label the observed duration rather than implying missing time was recorded.
Add physical system RAM separately from GPU dedicated memory. Present CPU,
RAM, GPU, Drive I/O and Folder I/O in one compact row with the same vertical
footprint as ordinary drive/folder statistics. Use existing StatCard, StatSub,
StatValue, Accent and Muted tokens, 10-DIP inter-card gaps, ellipsis/tooltips
for secondary labels at narrow widths and the existing expanded detail region.
Folder collection automatically follows a loaded supported path while the
performance view is visible, after the first Windows permission request;
keyboard focus is not a prerequisite. Cancellation leaves an explicit retry
action and never repeatedly prompts. Hidden/minimized/tray/statistics states
stop folder tracing; a permitted idle app-owned worker may remain connected to
avoid repeated UAC on return, and exits with the browser. Existing global
aggregate/tray history, current-path boundaries, ownership and resource budgets
remain. Verify real RAM/counters, short/full-hour/gapped rendered graphs,
five-card heights at dark/light100/150% and narrow/wide widths, automatic
file-pane-focus collection, navigation, visibility suspension/resumption and
worker exit. Complete one normal independently verified release. S26 COMPLETE;
S25 and unrelated SysOptimizer/MCP research remain unimplemented.

Design constraint2026-11-07: any later SysOptimizer-derived performance/MCP
integration must fit Pathweft's existing native app design and layouts. Reuse
the compact statistics/performance cards, type, spacing, theme tokens and current
expanded-detail region; qualify narrow/wide and high-DPI layouts. The proposed
AppControl replacement covers performance tracking/queries only; DNS, app
management and security enforcement are outside that replacement scope.

User request2026-11-07: synchronize the thirteen upstream commits through
File Labs8ceb281f0145aefe3768a2966a4942bf80f89f44 and assess GitHub code-scanning
alert1. S26 owns this cohesive integration and its next normal verified release,
before S25. Preserve Pathweft identity, established storage/lifecycle, native
integration, transfer correctness and current UI contracts. Reconcile incoming
transfer/undo/rename, recycling, filtering/search and icon changes with their
existing counterparts; do not import upstream promotions or replace the fork's
packaging, monthly banners or versioning. Record each adopted or superseded
change and qualify real affected workflows, rollback/persistence and cancellation.
Retain scanning coverage; resolve the alert from exact source/control/sink and
shipped-runtime evidence, correcting an actionable defect or recording a justified
false-positive disposition. Final acceptance includes ancestry at upstream/main,
normal publication, independent delivered sources/runtime checks and applicable
installed readback. S18 is COMPLETE through independently verified and installed
1.1.28/cc9f0ea. S26 is COMPLETE through normal1.1.29/d66f0c6, final163400 and
independent174916 source/native/application acceptance, installed164052 readback,
upstream ancestry and successful retained CodeQL coverage. No stage is ACTIVE;
no tracked deferral. See docs/verification/2026-11-07-s26-upstream.md.

User refinement2026-11-07: remove the duplicate drive-capacity strip and
free-space label below the address bar. Retain capacity in the sidebar and lower
statistics card. The subsequent explicit refinement replaces archive status
text with a subtle diagonal READ-ONLY ribbon at the file pane's bottom-right,
reaching its right and bottom outer pane edges, with text centered in the
visible stripe. The user selected this ImageGen direction over the detached
stamp. The user's rendered refinement extends it through the footer's unused
space to the pane border, with faint fill/lines/text rather than an opaque badge.
It must not intercept input or obscure footer controls; editable archives need no
label. Preserve actual error reporting and real loading indicators. S18 includes
this same-release refinement, with source and delivered
layout/navigation checks; it does not activate another stage.

Additional user refinement2026-11-07: use the address/search field background
for actual foreground folder/search loading, not the removed capacity strip.
The completed/active region keeps the field's current color and the remaining
track is black in dark mode (theme-appropriate in light mode). Unknown-duration
enumeration/query work uses an indeterminate band, never a fabricated percentage.
Routine background size/metadata refresh is quiet. Operation completion,
cancellation, supersession and errors retire only their own loading state;
never replace text, caret, selection or focus to update the indication. Preserve
reduced-motion behavior and qualify actual pending-work/input/navigation flows.

Resumption2026-11-07: the user returned; S18 is ACTIVE again. Native request
900eaac1ed8541d087aa3a85e1646757/ticket13 is submitted through the supported
broker. The prior rejection below remains evidence, not a current pause.

Earlier qualification checkpoint2026-11-07: S18 was BLOCKED on the native privileged
I/O acceptance workflow. Coordinator request6d675d773db2494aaf8ba495572ef098
launched nothing because fullscreen quiet mode was active. Source layouts,
aggregate/history/resource checks, non-admin denial/connection cancellation,
annual artwork selection and Release self-test pass. Native file attribution,
focus/lifecycle/detailed-cost and final packaged/delivery criteria remain
unmet. Resume S18 after user readiness and broker approval; no automatic retry,
no partial release and no later stage activation. This records an external
execution boundary without changing any acceptance criterion.

Implementation authorization2026-11-07: S18 is ACTIVE for MONITOR-01..05 and
CORE-25. The user directed starting this stage and explicitly requires Huashu
for new UI, consistent with existing Pathweft references. The planning-only
restrictions below are superseded for S18 implementation/testing/delivery;
S25 remains NOT STARTED. Use one app-owned aggregate sampler with a one-second
cadence and a bounded3,600-sample/hour ring. No background file tracing or disk
history logs. Windows PDH/GetSystemTimes and GPU engine/adapter counters supply
aggregate observations; detailed file I/O uses an explicitly enabled app-owned
ETW worker with supported Windows elevation, exact process/pipe ownership and
focus/visibility-scoped tracing. Missing permission is distinct from zero.
Acceptance budgets: aggregate history storage at most8MiB, incremental steady
tray private memory at most32MiB, aggregate sampling at most0.5% total-machine
CPU averaged over a measured representative observation interval. Detailed
collection uses bounded records/buffers and reports dropped observations. Its
representative focused-folder qualification budgets are at most1% total-machine
worker CPU and96MiB worker private memory, measured separately during known
file activity and an idle interval; these are acceptance workloads, not a claim
that arbitrary machine-wide tracing workloads have a hard total-CPU cap.
Cross-integrity qualification exposed a cancellation callback self-join in
worker shutdown. Correct the event-owned join without a timeout and verify
actual focused collection -> stop -> full process/session exit before acceptance.
Confirm actual device/adapter mappings and measured budgets during integrated
qualification rather than asserting them from design.

Huashu design contract: reuse StatCard's10-DIP corners, palette resources,
Segoe UI Variable hierarchy,10-DIP card gaps,20-DIP primary values and11-DIP
supporting labels. Performance uses four compact cards across a wide pane,
reflowing into two columns when needed, with small native line graphs. Use the
16-DIP graph-in-a-square command icon and existing32-DIP command hit area,
active tint and semantic names. Card activation opens direct themed table
details with a clear return action, scoped source/state and GPU selection;
retain browsing focus/drafts and reserve layout space rather than covering
rows. Validate light/dark,100/150%,wide/narrow/two-pane actual rendering.
No S25 animations are introduced in S18.

Planning refinement2026-11-07: S18 remains NOT STARTED. Use the Task Manager
Performance graph-in-a-square icon as the compact Statistics/Performance swap
control, with clear active state and tooltip/accessibility labels. Supersede
the earlier visible-only aggregate collection rule: retain a bounded rolling
hour of CPU, GPU and drive/unit-level I/O samples while Pathweft is running,
including in the tray. Folder I/O is explicitly focus-only: collect it only
while its widget is focused, never as part of the background drive history.
Keep detailed process/file tracing demand-driven. Reuse existing process/helper
ownership, measure the additional idle costs and distinguish observation gaps
from zero. No live collector or configuration change is started by this update.

S25 - UI quality review, refinement and motion (formerly Summary-card motion)
is COMPLETE (release 1.1.53); see its section for UIQA-01..03 and MOTION-01..04.
Cards should enter upward while the upper file pane smoothly yields space; the
Statistics/Performance swap should rotate the card region into view. Keep
ordinary browsing snappy and honor disabled/reduced system animation settings.
S25 owns its full verification and subsequent release. Remaining order:
S18 -> S25 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.

Next-release refinement2026-11-07: CORE-25 records twelve distinct ImageGen
changelog banners, January through December, as a companion to the next planned
release in S18. Use a consistent Pathweft visual style and the existing wide
960:170 presentation, with month-appropriate artwork instead of reusing October's
Halloween image for November. Select artwork by the selected release's month,
not today's date, and provide the complete annual set without year rollover
resource gaps. Inspect every generated image and actual packaged rendering.
This is a specification/plan update only: no generation, runtime change, release
or stage activation is performed now.

Current user-authorized refinement2026-11-07: S24 is COMPLETE for TRANSFER-17,
before S18; S16 remains COMPLETE. Refine the existing transfer popup without
changing transfer, verification, clipboard, conflict or completion semantics.
Remove the empty secondary per-file track; place completed and total file
counts above opposite ends of the single overall progress bar. Show aggregate
processed bytes at the top right beside the combined speed, with a separate
multi-job legend when needed. The user's subsequent refinement removes the
redundant word "processed": render the formatted byte amount alone in both
the header and retained outcomes. Counters read "480 completed" / "1,635 total"
("found" during scanning), without a redundant "files" noun. Keep active-file/current-file context and genuine
errors, partial/skipped outcomes and expandable details. Verification remains
internal: no routine verified/unchecked count in card titles or statistics.
Center the actual visible icon and label ink in Pause/Resume, Cancel and Dismiss
actions: matching text-box centers alone is insufficient across these fonts.
Design contract: retain640-DIP default/460-DIP minimum width,12-DIP card inset,
6-DIP primary bar,11-DIP muted counters,34-DIP minimum actions and6-DIP
icon/label gap. Preserve opaque first layout and content-sized height. Qualify
actual running/paused/conflict/failure/multiple-job layouts in dark/light at
100/150%, normal/minimum widths, actual completion/cancellation, and final
normal release with independent download and applicable installed verification.
Normal1.1.27 is independently downloaded and installed-verified; all assigned
acceptance criteria pass. No S18 or other feature implementation is activated by
this correction.

Implementation authorization2026-11-06: the user directed starting the next
stage, S16, and added advance core text extraction for subsequent content
indexing. S16 and S23 are now COMPLETE through installed1.1.26 acceptance;
no stage is ACTIVE. The existing
source-built DLL/app-owned worker architecture is retained. CRAFT-01..07 below
and CORE-24 define this release; S19 still owns the database/indexer/search UI.
This authorization does not change installed Craft/Coordinator selections or
introduce an MCP/installed application dependency. No OCR implementation is
implied by text extraction; image-only content must be identified honestly.

Next-release refinement2026-11-06: CORE-24 records the requested taskbar icon
adjustment for the next planned release, alongside S16. Increase the visible
folder/compass artwork by approximately10-15% relative to1.1.25, preserving its
design, transparency and Windows application/shortcut/Jump List identity. Fit
within the icon canvas without clipping; compare actual taskbar rendering and
small-size legibility at representative display scales. This records future
work only, without activating S16 or changing the installed icon.

Bug correction2026-11-06: S23 - Missing-folder tab recovery is COMPLETE under the
user's requested fix. CORE-23 requires selectable tabs when an old local folder
has disappeared: resolve confirmed missing descendants to the nearest existing
directory, however many parent levels are needed, and persist the repaired tab.
Preserve tab order/pins/active identity during switching and startup restoration,
normal filesystem/archive navigation, and normal unavailable/access-denied states.
Do not reinterpret a disconnected drive/network provider as a deleted folder or
block the UI on network recovery. Verify actual tab clicks, keyboard/external
activation, restored state and ancestor listing, then deliver one normal verified
release under DELIVERY-01..03. Verified through published/independently retrieved
and installed1.1.25 acceptance; see the S23 verification record. No later feature
stage is activated.

Plan addition2026-11-06: S22 - Focused file workflow enhancements is NOT STARTED,
immediately after Linux-inspired S21 and before S6. OPUS-01..10 register named
project workspaces, paired navigation, expandable/flat browsing, persistent
collections, operation history, listing export and lower-priority aliases,
photo marking and batch embedded-metadata editing. Implement focused behavior
inside Pathweft; use bounded REA only for a concrete unresolved behavior or
interoperability question. No Directory Opus installation/runtime dependency.
This request records future scope only; no implementation, uninstall, settings
change or stage activation. Remaining order:
S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.

Plan addition2026-11-06: S21 - Browsing productivity and smart destinations is
NOT STARTED after S20 and before S22. BROWSE-01..12 register the discussed
Linux-inspired capabilities and browser-style address suggestions, including
recent/pinned folders, open tabs, saved searches and filesystem completions.
The user's latest instruction supersedes the earlier research-only treatment
of those suggestions by adding them to the future plan; it does not authorize
implementation, connection, metadata/source mutation or live configuration.
No implementation stage is ACTIVE. Remaining order:
S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7.

Plan addition2026-11-06: S20 - Integrated PowerToys file tools is NOT STARTED
after S19 and before S21. TOOLS-01..09 register the seven discussed capabilities:
PowerRename, File Locksmith, Image Resizer, Text Extractor/OCR, Registry Preview,
local deterministic Advanced Paste and New+. New+ is included at lower priority.
Borrow focused source implementations and integrate them into Pathweft's own
UI/selection/operation lifecycle; do not require a separate PowerToys installation.
This authorizes documentation only, not implementation, installation, registry
changes or process control. No stage is ACTIVE. The subsequent S21 request
explicitly registers the Linux-inspired findings as future scope.

Plan addition2026-11-06: S19 - Selected-folder content indexing is NOT STARTED,
immediately after S12 and before S20. CONTENT-01..06 record folder opt-in,
qualified Craft/plain-text extraction, searchable strings with source-location
arrays, periodic incremental refresh and current-index icon badges. Retaining
whole extracted documents or offline excerpts is superseded by the user's lean
strings/location design. SQLite FTS5 is the leading candidate, not a qualified
implementation. This is a plan-only request; no reads/downloads, indexing,
schedules, settings changes or implementation are activated.

Plan addition2026-11-06: S18 - Contextual performance monitoring is NOT STARTED,
ordered after S16 and before S12. Remaining execution order is
S16 -> S18 -> S12 -> S19 -> S20 -> S21 -> S22 -> S6 -> S7. This request authorizes specification/plan changes
only; it does not activate monitoring, tracing, privileged helpers or installation.
MONITOR-01..05 below capture the agreed bottom-card and Resource Monitor-inspired
detail behavior. No implementation stage is ACTIVE.

Execution reconciliation2026-11-06: S17 COMPLETE. TRANSFER-16, PREVIEW-38 and
CORE-22 are delivered in normal v1.1.24 at abacf4171f753616dd50ac2233b58df364036692.
Actual source/package, independent retrieval/full consumer57492 and installed
readback35716 verify all assigned criteria, including preserved Windows identity.
No unresolved S17 blocker or tracked deferral remains; no stage is ACTIVE.
Later unrequested stages remain unchanged. See the S17 verification record.
The authorization descriptions below document the scope at implementation start.

Approved branding direction2026-11-05, CORE-22, assigned to ACTIVE S17:
replace the application icon with the user-approved yellow folder and compass.
Use a clear darker compass silhouette at small title/taskbar sizes; retain
polished depth/detail at larger sizes without fine lettering becoming noise.
Provide transparent multiresolution Windows icon assets, verify 16/24/32/48/64/
128/256 sizes on light/dark surfaces and actual embedded WPF/native/package use.
Preserve Darkaxt.Pathweft application/shortcut/Jump List identity and all settings.
This joins TRANSFER-16/PREVIEW-38 in one final next update, not a separate release.

Additional S17 next-update request2026-11-05, PREVIEW-38: PiP and Windowed
previews follow the active file selection instead of keeping the original item
pinned. This explicitly supersedes PREVIEW-37's pin-while-browsing behavior.
The user subsequently requested an explicit pin icon alongside PiP/Windowed/close:
default unpinned follows selection; pinned retains the displayed item while
browsing/no selection, across host changes. Unpin immediately follows the current
selection in the same host. Keep pin state visibly/accessibly distinct and clear
it on explicit preview close; it is a session control, not a new persisted setting.
The user's subsequent approval activates CORE-22's folder/compass replacement.
Preserve the selected host mode/bounds on file changes; replace content/title/
icon and release the previous renderer/source lease correctly. Obsolete async
completions must not overwrite the latest selection. Keep mode-only transitions
state-preserving and floating-window closure restoring the sidebar. Clear stale
content for no selection under the existing preview enablement rules. Scale the
PiP and Windowed glyphs to the close icon's small visual proportion while keeping
accessible tooltips and usable hit targets. Qualify actual selection changes in
both hosts, rapid replacement, renderer/lease teardown and dark/light/scaled UI.
Implement this alongside TRANSFER-16 in S17's one combined next release; no
second stage is ACTIVE and S15 remains delivered.

New authorized next-update scope2026-11-05, TRANSFER-16, assigned to S17:
prioritize existing destination files newer than their incoming replacements at
the top of the conflict table, using readable orange and a textual/accessibility
cue. By default show files whose size or modification timestamp differs, and
render only the differing properties in their Incoming/Existing cells. Hide
matching property values; offer Show matching files with accurate shown/total
counts and explicit action scope. Matching size/date is not a claim of identical
contents: this review uses existing metadata, without additional content reads,
hashing or cloud hydration. Keep the complete conflict set and existing four
resolution choices; filtering must never silently skip files. Display enough
size/time precision to distinguish unequal values, including subsecond changes.
Use the existing compact table/virtualization and application design; qualify
mixed/all-matching conflicts, newer-destination ordering/cues, show-all, actual
resolution outcomes, keyboard and dark/light100/150% rendering. S17 owns the
normal next release, independent retrieval and installed verification. S15 is
already delivered; S17 alone is ACTIVE, with later stages unchanged.

Execution reconciliation2026-11-05: S11/S14/S15 COMPLETE through normal1.1.23
at fc01ce1. Actual final57312, independently downloaded51296 and installed
readback58076 satisfy the assigned behavior, native boundaries and delivery
criteria, including the transfer addition below. No stage is ACTIVE; no required
blocker or tracked deferral remains in this authorized round. Dated execution
checkpoints below retain the original requirements/history, not current status.

This is the authoritative specification. The derived plan must preserve every
requirement and acceptance criterion. Material scope changes require explicit
user direction recorded here; ordinary implementation choices need no new gate.

2026-11-05 resumed S15 correction: the user reports that1.1.22 still leaves an
empty Pending tree. SPACE-01..03 require startup to proceed after cancelled
ordinary sizing, including when its optional index dispatcher is occupied.
Present initial loading activity while startup is genuinely waiting; respect
reduced motion and retain quiet completed values during background refresh.
CORE-11 is amended in S15: healthy disk-capacity bars stay blue independently
of the theme accent; retain amber from80% and red from90% used on every disk
capacity surface. This does not change ordinary accent-based progress controls.
The user's pause is superseded by their subsequent "continue". S15 remains
ACTIVE; the reported Pending bug, final correction delivery and installed
readback remain acceptance blockers. No later stage is activated.

2026-11-05 current S15 regression: the installed1.1.21 analysis button can leave
an empty tree after overlapping delayed entry/exit/re-entry. SPACE-01..03 and
LIFE-01 require the entire admission/startup operation to remain owned until
completion/cancellation, immediate mode presentation and preservation of the
current tree when old operations finish. Qualify repeated real button events,
navigation during held admission, exact restore and corrected final delivery.
This clarifies existing lifecycle acceptance; no later stage is activated.

User-authorized S15 addition2026-11-05, TRANSFER-15: redesign the Transfers
popup using Huashu within the existing WPF auxiliary design. Keep its compact
640-DIP default width and content-sized height; use the existing palette, Segoe
type,12/13-DIP body and18-DIP aggregate heading,12/16-DIP spacing and32-DIP
actions. Conflict content is an actual virtualized comparison table (File,
Incoming, Existing; paired size/date values), with a bounded240-DIP scrollable
viewport, readable full-path tooltips and keyboard navigation. Populate/layout
new content without an opacity-zero entrance; automatic growth must be driven
by actual content, not a speculative blank area. Preserve user resizing,
multiple jobs and100/150% dark/light layouts. Display aggregate speed once for
one job; show per-job legend rates only when several jobs run. Do not confuse
combined copy/verification throughput with copied-payload throughput.
Explicitly cancelling a transfer dismisses it only after actual worker exit,
unless errors require review; preserve other active/adverse jobs and existing
completion/Undo/arrival semantics. This explicitly supersedes TRANSFER-14's
requirement to retain an otherwise clean cancelled card. Cancelling a paste
must preserve its copied/cut clipboard formats and allow another Paste, without
overwriting newer clipboard contents. Reproduce real copy/conflict/cancel/paste
and compare native formats/sequence on an isolated clipboard. Show actual
file-specific failures first; harmless metadata notes belong in Details, not
an error summary that hides the failure. This addition stays in ACTIVE S15 and
the combined final release; S14 is not reopened and no second stage is ACTIVE.

Current authorization2026-11-05: "continue working then" authorizes implementing
the recorded native-category correction, S14 window/update feedback and the
selected current-pane Diskweft integration. Execute S11 -> S14 -> S15 with one
ACTIVE implementation stage. S11/S14 close their complete source/integration
acceptance before advancement; S15 owns one combined normal release and
independent source/package/installed verification for this round. No per-stage
release. Earlier plan-only wording below is historical for these now-authorized
items. S12/S6/S7 remain outside this request. The user confirms an actual native
folder pin survives restarting1.1.18; preserve existing pins during correction.
The user additionally requests automatic dismissal of successful transfers;
TRANSFER-14 belongs to the currently ACTIVE S14. Keep unsuccessful outcomes
available for review and preserve operation completion, Undo and arrival selection.

The user's subsequent "Follow your best recommendation choice" authorizes
Everything-first folder sizing in S15: reuse available indexed folder totals,
retain metadata-only traversal for uncovered scopes, and replace the unbounded
eager text-cache load with a bounded hot cache and disk-backed fallback records.
Do not change the external Everything index/configuration or require an engine
upgrade. Preserve indexed-versus-scanned coverage and last measured UI values.
On2026-11-05 the user explicitly authorized enabling folder-size indexing in
their existing Everything instance. This is a scoped machine-setting exception:
preserve its other settings, service, index scope and version, restart normally
in the background and verify actual indexed sizing. Product fallback remains
required when another user's index is disabled or a path is uncovered.

The user's1.1.19 feedback extends S15's refresh acceptance: the analysis command
must track actual active-folder readiness after asynchronous navigation. Known
size refreshes must remain quiet (no flashing measuring labels or partial-total
suffixes); unknown initial totals still show honest progress. Background listing
or sizing refresh must preserve an in-progress address edit, text, caret/selection
and focus. Explicit navigation, submit and cancel retain their normal behavior.

While1.1.20 publication was already in flight, the user added these S15
acceptance requirements for the following integrated correction: entering
analysis selects/focuses the first available top row once, without stealing
focus on later updates; expansion arrows render unclipped at existing compact
proportions; ordinary background writes refresh affected analysis branches
without repeatedly cancelling/restarting the whole root or resetting completed
unrelated rows to Pending/Measuring. Preserve truthful initial progress, explicit
full refresh, actual invalidation and exact grow/shrink/rename/delete totals.
Audit all bottom-bar toggles: hidden items have an appropriate crossed/open eye,
pane count depicts the current layout, and analysis/preview/hidden/two-pane
states have clear persistent active styling, action tooltips and accessible
state. One final correction release owns these additions and installed readback;
do not request an intermediate1.1.20 installation merely to advance this work.

The user's2026-11-05 Craft maintenance handoff requests consideration of newer
Office cores and additional installed Craft products. The assessment is recorded
in [CRAFT-CORE-REVIEW.md](CRAFT-CORE-REVIEW.md), with proposed S16 NOT STARTED.
It preserves source-built minimal DLLs/owned workers, not external application or
MCP dependencies. This assessment does not expand the current S15 release or
authorize activating a second implementation stage, replacing PDF rendering
without comparison, or changing installed Craft/Coordinator selections.

On2026-11-04 the user authorized implementation of S13, S9 and S11 together.
Execute them in that order with at most one ACTIVE stage. Current execution
checkpoint: S13 and S9's assigned source/integration acceptance is COMPLETE;
S11 is ACTIVE. Advance only after each predecessor's complete
implementation/integration acceptance passes. Deliver one normal release for the complete combined outcome at the end
of S11, with independent package/source retrieval and actual installed-update
verification for all three stages. This shared final delivery assignment
supersedes the earlier per-stage publication sequence without removing any
verification criterion. S13/S9 close against their complete source/integration
criteria; their release verification is explicitly owned by S11, and overall
completion requires it. S12 and S6/S7 remain outside this implementation request.
Preserve the running product, existing user state and completed S8 evidence.

2026-11-05 delivery readback: normal1.1.18 at8191b55972700af87f963f6266c6373f61d64dc2
is published and independently retrieved/qualified. The actual installed update
matches all10672 manifest members; restarted main/helper, readiness,22 folder
route values and the shortcut AppID pass. The user's screenshot confirms native
StartAllBack folder-menu presentation and reports it working. This does not
independently demonstrate every pin/unpin/remove/restart action in JUMP-02.
Their subsequent correction requires Explorer's native Pinned/Frequent category
structure rather than the custom Quick access/Recent folders and Home/Downloads
Tasks in1.1.18. S11 remains ACTIVE for that correction and its qualification;
do not label the requested revision delivered based on the existing release.

The user reiterates S14's outstanding popup unification and manual update-check
confirmation, ahead of unrelated StartAllBack work. They request an evaluation
of borrowing Diskweft's engine, clarifying that it must use Pathweft's own style
and the currently open path, and then selecting a reversible mode in the current
pane: a compact button beside Terminal, expandable folder tree, Space used
column and descending size order; clicking again restores the standard view.
No separate Diskweft UI/window is wanted. See [the assessment](DISKWEFT-INTEGRATION.md).
This evaluation does not activate another implementation stage or authorize a
standalone-app/MCP dependency. S14 remains NOT STARTED; S6/S7 stay postponed.

The user adds planned S14 (NOT STARTED) for consistent auxiliary-window design
and immediate manual update-check feedback, after the currently authorized
combined S13/S9/S11 delivery. Priority becomes
S13 -> S9 -> S11 -> S14 -> S12 -> S6 -> S7. This is a plan addition, not authority
to activate S14 or expand the current combined release. S9's menu work also
includes search-widget result actions: open containing folder in Pathweft while
preserving result selection, and native Properties for the actual selected
file/folder/shortcut, with equivalent keyboard access and truthful eligibility.
S9 clarification from native diagnosis129196: Windows hosts its Properties
sheets through a same-process StubWindow32, rather than directly owning them
with the invoking search widget. Direct GW_OWNER equality was an over-specified
diagnostic condition, not part of the requested QoL behavior. Preserve the actual
native sheet and selected object, including shortcuts. Like opening a result,
successful Properties dispatch dismisses search; the native sheet must survive
that popup hide and close normally. A failed native dispatch keeps search visible
and reports the row error. Pass the main application window to the existing Shell
API; do not reparent or redesign native property sheets. Complete actual native
target/visibility/lifetime and Delete verification before S9 closure and S11.

User additions2026-11-04 to the current S13 interface work: remove the version
from the sidebar header and move Update, What's new, Help and Settings beside
the app name. Keep Drop bin at the bottom. Use compact icon buttons and retain
tooltips, keyboard access, the draggable brand area and existing actions. At a
narrow sidebar, put those four controls immediately below the brand instead of
clipping them; preserve usability at100%/150% text/sidebar scale. About keeps
Pathweft's version and Darkaxt identity, its own project link and existing help,
settings-folder and update actions. Remove upstream-author branding, feedback
and promotional links from About; preserve all distributed source/license notices
and actual optional integrations. Child settings toggles retain their indentation
and use the standard6-DIP vertical separation, including taskbar embedding,
autoscroll direction, compact summary cards and startup options.

User additions2026-11-04: S13 Office recovery feedback must use a concise orange
bottom-right status, such as `Error loading: {filename}`, with full diagnostics
on hover instead of a wrapped technical error paragraph beneath the document.
Retain the actual renderer icon to show successful LibreOffice recovery. S9 also
owns MENU-03: simplify the bottom command area with familiar Explorer-style icons
and tooltips containing command names and shortcuts, preserving accessible names,
keyboard actions, eligibility and the existing Native/Original theme behavior.
Recover the native toolbar and View-menu artwork from the supplied references;
prefer exact scalable system assets over screenshot crops or approximate symbols.
On2026-11-04 the user then explicitly directed implementing the recovered icons
now, preserving Pathweft's proportions rather than Explorer's larger spacing.
Assign that bounded MENU-03 presentation integration to active S13; MENU-01/02
remain in S9 after S13 acceptance, and final release stays in S11. This addition
does not mark the broader context-menu stage active or complete. Keep the bottom
bar at its compact scale:16-DIP command artwork,30x24-DIP buttons,14-DIP pane
view/sort artwork in28x22-DIP buttons, with no new toolbar row. Keep all existing
actions and shortcuts; show names/shortcuts/current view or sort on hover. Preserve
keyboard focus visibility, disabled/toggled states and narrow/100%/150% layouts.
The user's subsequent grouping correction requires coherent compact groups:
New folder/New file; Open/Rename/Delete; Copy/Move/Transfers; Terminal;
Hidden/Panes/Preview. Separate groups with restrained1-DIP dividers and4-DIP
side margins; preserve command semantics and match keyboard order to visual order.
At narrow widths reduce button width only, down to22 DIP, to keep the16-DIP art
and every command on one row at150% text scale; do not enlarge the bar or hide actions.
The terminal command uses the user-selected terminal-window `>_` glyph (Segoe
Fluent Icons U+E756), replacing the folder/play artwork of Explorer's PowerShell
asset. Keep its existing launch action and Ctrl+` tooltip.
Use installed native SVGs without redistributing Windows assets; preserve glyph
compatibility when that Windows resource set is absent.

On2026-11-04 the user added and clarified PREVIEW-37 in active S13: provide two
distinct preview modes through accessible icon controls next to the sidebar's
close button. Windowed moves the preview into its own resizable floating window;
closing that window MUST restore the same preview to the side column. PiP moves
the preview into a compact corner overlay inside Pathweft, freeing the whole
sidebar column; it is not another external floating window. Provide a return-to-
sidebar control in PiP. Preserve the viewed item, page/sheet/slide, media position/
play state and 3D view/animation state; changing hosts must not restart or duplicate
the renderer. Detached modes stay on their item while the browser navigates
elsewhere. Retain the original close-preview action separately from window-close
restoration. Reuse Pathweft's theme, selection/lifetime and floating-window
infrastructure. Implement after Office integration, within the same ACTIVE stage
and combined release; verify actual relevant native surfaces and app-exit cleanup.

The user also clarified that workload gates coordinate agent threads and resource
use. Borrowed source libraries and the shipped Pathweft worker do not require a
Craft application gate identity, Coordinator or MCP. Keep the prescribed managed
routes for actual registered development-tool workloads without turning them into
product dependencies or inventing a library-admission blocker.

Office architecture decision2026-11-04: resume implementation using the pinned
Craft source cores as they currently behave, with minimal native-library bridges.
Preserve their rendering semantics and current limitations; this does not require
reimplementing Microsoft Office or adding missing formats to Craft. Keep our bridge
separate from upstream so reviewed fixes can be incorporated later. No Craft GUI,
CLI application, MCP service or separately installed Office product is required by
the delivered viewer. A small Pathweft-owned preview worker hosts the bundled
libraries; the user explicitly selected this arrangement for native-crash recovery.

LibreOffice is the required bundled fallback for declared Office formats that Craft
does not import, including legacy PPT/ODP and Visio, and for failed Craft imports,
renders or abnormal worker exits. A fallback must actually render inside Pathweft
with the same page/sheet/slide navigation. Use one fallback attempt per failed
request; observe original worker exit and ownership before switching engines.
Cancellation, disabled modules and source/policy limits must not start fallback
work. Preserve source bytes/MOTW and never execute macros or update external links.
If both engines fail, report an explicit preview error with truthful engine context.
Public interest in future Craft Visio/Project/OneNote applications is a monitoring
signal, not evidence of an existing importer. Resolve their actual LibreOffice
coverage before claiming or extending supported formats; do not substitute a
metadata-only view for promised document rendering.

On2026-11-04 the user explicitly chose full Office page/sheet/slide navigation
with an embedded renderer, accepting an additional runtime of several hundred
MB rather than limiting support to installed Windows Office handlers. The user
subsequently directed qualification of Storytold's WordCraft, GridCraft and
DeckCraft renderers and installed their portable candidates. Assess actual
release-pinned rendering, format coverage and renderer-only footprint before
selection; alpha labels or an assumed coverage percentage are not evidence.
LibreOffice remains a candidate where required formats need it. Do not deploy
MCP/gate features: the user owns enabling those identities. Render
the result inside Pathweft with real navigation. Do not open an associated Office
UI or install/change a system Office application. Use an owned isolated profile,
explicit read-only loading, never-execute macro and never-update link policies,
deterministic process/cancellation/cleanup, original byte/Zone.Identifier
preservation and complete native/source/license provenance. Missing/protected
inputs remain explicit. The earlier native-handler-only matrix is superseded
for Office, not a waiver of PREVIEW-22/36. Stage order and one final release stay
unchanged; S13 remains ACTIVE.

On2026-11-04 the user added live folder-size correction to this round after
installing nested Craft release folders left their ancestor rows at zero until
F5. CORE-18 belongs to current S13 and its shared S11 delivery gate: observe
nested creates/writes/deletes/renames, invalidate affected cached ancestors,
and remeasure/update visible rows, selected totals and folder summary together
without manual refresh. Preserve selection/scroll, unchanged sibling cache,
navigation/cancellation ownership, and prevent an obsolete sizing result from
overwriting newer state. Handle watcher overflow explicitly. Unknown or ongoing
measurements must not claim an exact empty-folder result. Verify real external
nested mutations, growth/shrink, both panes/return navigation, and source/state
preservation; do not add timer polling or periodic full-drive rescans.

On 2026-11-02 the user requested a plan stage implementing all fourteen missing
QuickLook viewer categories identified in the preview comparison, and requested
Pathweft improvements before StartAllBack. S13 owns PREVIEW-21..36 below and is
NOT STARTED. Preserve stage IDs and completed evidence; the remaining execution
order is S13 -> S9 -> S11 -> S12 -> S6 -> S7. S6 and its dependent S7 form the
final Windows-search integration block: S7 cannot reduce indexing scope before
S6's replacement workflows pass. No existing SAB/EVERYWHERE acceptance is waived.
This instruction updates specification/plan only; it does not activate a stage,
authorize implementation, restart Sandbox or change the running system. S8 stays
COMPLETE through installed1.1.17. Future implementation delivery belongs to the
stage owning that outcome, not a retrospective reopening of completed S8.

S8 is COMPLETE through installed1.1.17 for PREVIEW-20. The authorized Marked/
FriBidi implementation, source/native workflows, normal publication and
independently downloaded package/source verification pass at5019884. The user
updated/reopened; all879 installed members, fresh main/helper identities,
helper readiness and22 desktop route values pass. Task scratch is removed
without residuals. No stage is ACTIVE and no blocker or tracked deferral remains.
Other review candidates and S12 remain unstarted.

PREVIEW-20: replace the editor's Marked18.0.14 bundle with a source/hash-pinned
patched stable release containing the Unicode-link cubic-backtracking fix.
Replace FriBidi1.0.16 in the embedded media runtime with1.0.18 using a source-bound
native build; retain existing mpv/FFmpeg/libplacebo revisions, WASAPI patch,
Dolby Vision-to-SDR contract and native-window presentation. Preserve the running
product, donor worktree and retained build inputs. Use the existing gated native
toolchain and isolated task output. Provide exact notices, source/build recipes
and packaged runtime identity. Verify ordinary and malformed/Unicode Markdown in
the actual editor, RTL/isolate-heavy subtitles in actual native playback,
SDR/DV P5/P8 color/seek/teardown, and all affected integration boundaries. Publish
one normal1.1.17 release after both integrated workflows pass; independently
retrieve it and verify the user-controlled installed update. All acceptance and
delivery work remains an internal advancement blocker until verified; no tracked
deferral or new integration stage is introduced.

Previous S8 was COMPLETE through installed1.1.16 for PREVIEW-19. Normal publication at
35f01f6, independently downloaded native/app workflows, matching sources and
all878 installed members pass. Main/helper restart/readiness and22 actual
desktop route values pass; the user confirms the reported HTML now renders.
Scratch cleanup is applied without residuals. No stage is ACTIVE and no current
S8 blocker or tracked deferral remains. S12 remains NOT STARTED and plan-only.

PREVIEW-19: correct static HTML preview on legitimate mapped-drive/UNC aliases.
Opened file identity must match the canonical drive/share
root plus the checked relative path; do not authorize a substituted document
directory or relax reparse, traversal, script or network restrictions. Verify
the reported provider-backed file read-only, extended mapped-path access, normal local
and archived assets, true escape rejection and cleanup. Complete normal1.1.16
publication and independent package verification; preserve the user's update
control and verify the actual installed update.
Tresorit's normalized UNC handle name is synthetic: direct reopening of that
name returns ERROR_INVALID_NAME. Qualify its canonical identity through the
working mapped and extended paths; do not claim direct provider UNC access.

Previous S8 was COMPLETE for the authorized GLB/glTF smart timeline and isolated HTML
viewer. Both features, normal1.1.15 publication and independent delivered-package
verification pass at85de43e. The user updated/reopened; all878 installed members,
main/helper restart/readiness and22 actual desktop route values pass. Spent
scratch cleanup is applied without residuals. No stage is ACTIVE and no current
S8 blocker or tracked deferral remains.

PREVIEW-17: default GLB/glTF timelines omit only a trailing held pose using actual
animation samples and scale-aware movement tolerance. Ignore exporter drift without
discarding intentional small/slow motion or internal pauses. Preserve native clip
identity, starts, playback/seek/drag/keyboard semantics, switching and cleanup.
Offer the original full range through the existing themed timeline's context menu;
do not add another toolbar row. Static, uninspectable/unsupported or genuinely
changing clips retain the native full range. Never rewrite the source model.
Verify the reported SNES model (visible motion to6.875s; native end55.416668s),
late/slow motion, small animated parts, pauses, multiple clips, malformed metadata,
and actual native rendered/playing/seeking/teardown results.

PREVIEW-18: add an HTML module above generic text for .html/.htm, available in the
existing Settings > Files preview-module section. Render static HTML/CSS and
allow-listed local images/fonts, including relative assets inside a compressed
folder. Isolate the WebView2 environment from the editor; do not expose messages,
host objects, credentials or unrestricted disk access. JavaScript, network access,
frames, permissions, form submission, downloads, popups and automatic navigation
are disabled/blocked. Serve only checked document-scope resources; reject escapes,
links/reparse paths and external/custom schemes. Sanitize HTML/CSS before browser
parsing to prevent speculative connections. No blanket directory mapping or
whole-archive extraction. Preserve document presentation inside Pathweft's themed
preview frame; script-dependent controls remain inactive. HTML document/resource/
total-resource budgets are16/64/128MiB, with explicit failure at the boundary. Disabled HTML returns
to source preview; missing runtime/load failures are explicit. Observe completion,
selection/module cancellation, archive source/resource lifetimes and browser teardown with
no arbitrary delay. Verify actual WebView2 rendering, local/archive assets and
negative boundary fixtures, source preservation, dark/light layouts and all preview
surfaces, then the actual delivered package and installed updater result.

Design direction: preserve existing Pathweft controls/spacing, using the installed
Huashu production-UI guidance. One S8 stage owns both fully integrated features,
focused source/native/UI acceptance, final reconciliation/commit, one normal release,
independent retrieval and installed verification. No postponed-stage work.

Historical1.1.14 acceptance follows. The previous S8 extension is COMPLETE through1.1.13: all871 installed members,
reopened main/helper readiness and22 desktop route values pass after the user's
update. The following corrections are published and independently qualified in
normal1.1.14 at1d20122f52768c2760dd1f552d37e19f07ca67b0. S8 is COMPLETE:
after the user's update/reopen, fresh2026-11-02 verification passes all871
installed member hashes, main/helper ownership and readiness, and22 actual
desktop route values. No remaining S8 blocker, ACTIVE stage or tracked deferral.

UPDATE-01: the user requests a themed popup reporting deployment progress during
updates. Retain the existing update action and verified per-user installer.
Show actual downloading/checking progress before exit, then an installer-owned
compact progress popup that remains while Pathweft closes and files are replaced.
Report actual deployment, integration/helper restoration and reopening phases;
percentages refer to measured work, never elapsed-time simulation. Preserve
light/dark, accent, readable contrast and DPI scaling using Pathweft's existing
palette, icon and typography. Visual contract: approximately520x240 DIP,20-DIP
insets, concise heading/status, accent progress track and no debug/path dump.
The deployment popup follows the existing updater UI: the same compact heading,
subtitle, low progress track and bottom status row, including its current palette.
Handle failed preparation/installation visibly without reporting completion.
Keep download cancellation, checksum/size checks, active-work blockers, exact
requesting-process wait and existing opt-in/recovery behavior. Do not introduce
another updater service, arbitrary delays, forced exits or a new administrator
requirement. Existing1.1.13 clients must receive deployment progress when they
install this release, despite using the old very-silent launch switch. Verify
real installer progress/phase/error callbacks and hidden dark/light100/150%
layouts without altering the installed identity or taking desktop focus.

PREVIEW-16: clicking the video/audio or3D animation timeline seeks directly to
the clicked position while paused AND while playing. Playback position updates
must not overwrite user seek intent before it is submitted. Dragging and keyboard
seeking remain usable, and a seek while playing continues from the new position
without restarting or pausing playback. Verify actual WPF timeline actions and
native media/animation state with playback events and renderer completion.
Release both corrections together, independently retrieve/check the delivered
package and verify the installed updater result. No postponed-stage work.

Historical1.1.13 requirements follow. The user restarted Helium from Start and confirmed
folder opening works; native tracing verifies class lookup and handler activation
now succeed. The user explicitly requests preserving file highlighting too.
Complete that native selection handoff without taking over Explorer navigation,
preserve opt-out/virtual-folder behavior and verify the real Helium request before
the final release of this extension. The prior process-context lookup failure is
resolved in the restarted caller; its lower-level cause is not inferred.
The user's current sidebar report also requires consistent drive display names:
Folders uses the same fallback label as Drives for an unlabeled volume. Do not
rename the actual filesystem volume. Media-engine alternatives from the user's
VLC/NuvioDesktopDV forks were initially a feasibility review; the user's subsequent
"go ahead, libmpv" explicitly authorizes PREVIEW-15 in this same S8 extension.

PREVIEW-15 (S8, already authorized): replace Video and audio's WPF/installed-codec
backend with a bundled, version/source-pinned libmpv runtime using the user's
VLC/NuvioDesktopDV Dolby Vision work. Keep the existing module enable/disable
setting, Pathweft theme and preview ownership; no standalone installed player,
Kotlin/Qt UI import, extra engine chooser or codec downloads. Render into a
native child window through gpu-next/libplacebo, without PNG/CPU frame roundtrips
or loss of Dolby Vision metadata. Reuse the proven DV pipeline's exact source,
runtime identity, relevant configuration, notices and corresponding sources;
do not assume that merely using libVLC carries the fork's MPV/DV implementation.
Maintain video/audio play/pause, seek, duration/position, Space-window autoplay,
side-pane pause until Play, keyboard controls, errors and deterministic teardown
when changing selection, disabling/closing preview or shutting down. Retain themed
icon controls and accessible labels. Verify real SDR/audio and representative
DV Profile5/8 rendering against the available known-good fork fixtures/reference,
negative color control, actual native playback/events/EOF/teardown and hidden
pane/popup integration. Qualify the known-good SDR/sRGB conversion; native Dolby
Vision display signaling and full Profile7 FEL are not claimed. Include native
runtime/provenance/source in the normal final release and independently verify
the actual downloaded package and installed integration. No intermediate release
or unrelated stage is authorized by this extension.

SHELL-02 clarification (user: "I clicked Show in Folder", followed by permission
to test while away): the actual failing Helium action is Show in folder. Its
observed boundary is SHOpenFolderAndSelectItems, not the separate Open downloads
folder command assumed below. The real Helium action remains a required S8
integration criterion; shipping a Folder/explore mapping or editable JSON alone
does not satisfy it. Preserve the requested file selection where the native
request supplies it. This clarification supersedes the earlier exclusion of
that action from this correction; it does not declare that API implemented.
Live correction 2026-11-10: an earlier failed COM trial left this user's
Folder/open route disabled in the saved opt-in configuration even after the
native selection handler shipped. The installed executable matched the 1.1.49
release and the handler registration pointed to its 1.1.49 native DLL. Applying
the existing Folder/open route through Pathweft's owned registration restored
the real Helium Show in folder action. The user
confirmed that Pathweft opened and highlighted the requested PDF. Preserve the
route's opt-in ownership and exact recovery record; this configuration repair
does not change the default route selection for other users.
Retain the separate Open downloads folder criterion and prior Explorer/virtual
folder protections. The user permits controlled tests while away; preserve
unrelated running applications, browser state and other workflow ownership.
The released1.1.12 dynamic editor remains verified separately. Do not ship a
speculative follow-up or claim the real browser boundary passes.
Publication occurred before the real Helium acceptance criterion passed; that
delivery gap remains explicit. The release is not evidence of SHELL-02 completion.

SHELL-03 (S8 ACTIVE, user-authorized extension before1.1.12 publication): store
folder-class verb routes in folder-routes.json inside the selected settings
directory. Settings > Windows integration includes a themed row editor with
per-route enable checkboxes, class/verb fields, Add/remove and Apply controls;
support editing/reloading the JSON without recompiling. Classes are the existing
filesystem-folder classes Directory, Drive and Folder; verbs are editable Windows
verb identifiers. Seed the existing routes, including Folder/explore. Master
folder integration remains opt-in. Applying disabled/removed routes restores
their prior values; recovery stores the applied route snapshot so later JSON
edits cannot prevent disable/uninstall. Preserve later-manager changes. Validate
duplicates/invalid identifiers and malformed JSON before native changes; keep
existing configuration and binding when applying fails. Verify actual editor
actions, persistence/reload, active/off behavior, old registration migration and
restoration after removing a route, using isolated registry and hidden100/150%
dark/light layouts. Reuse the current settings design; no additional approval
gate or separate release. The unpublished b3f583c package is superseded; publish
one final1.1.12 only after SHELL-02/03 and their integrated gates pass.

SHELL-02 (S8 ACTIVE, already authorized): cover the explicit Folder-class explore
request used by Chromium/Helium's Open downloads folder action through the
existing opt-in native handler. Preserve navigation within Explorer, native
virtual folders, prior handler values and later third-party changes. Upgrade an
intact existing opt-in registration without enabling an opted-out installation.
Verify the exact Folder/explore registration in the shipping assembly,
registration upgrade/disable restoration and hidden32/64-bit native COM/browser
navigation. Live ShellExecute caller checks escaped their process-local fixture
and opened Explorer despite SW_HIDE; the user is closing those popups. Those
results are failures, not acceptance. Stop that host test and use a user-controlled
Helium Open downloads folder click for the final actual browser boundary.
Deliver one normal1.1.12 release, independently retrieve/verify it and verify the
installed registration. No address-bar change: the user confirmed the apparent
blank-folder problem was an unsubmitted address. Direct reveal-file API coverage
and other postponed stages remain outside this correction.

CORE-17 (S8, user-authorized storage correction): initially keep small settings on C:;
place installed bulk archive working copies, folder-size caches, editor WebView2
data, child-process runtime scratch and preview caches on D: under a per-user Pathweft data directory. A small
data-root.txt setting may select another non-system data drive; never silently
fall back to C:. The user's 2026-11-12 decision, after a clean-install crash on a
PC without a D: drive. With no data-root.txt, the first start uses an existing
D:\AppData\Pathweft\<SID>, else the first ready fixed non-system drive, else
%LOCALAPPDATA%\Pathweft only when the Windows drive is the sole local drive, and
records that choice in data-root.txt so a later drive change never moves it. A
recorded drive that is missing is reported in a message, never replaced or crashed
on. Preserve isolated test/explicit portable profiles. Preserve
existing folder-size cache data and legacy working-copy path bindings until
their consumers finish. The user identifies the historical VLC extraction as
abandoned failed-drag output: release that exact copy with reviewed cleanup.
Known failed/cancelled drags automatically release materialized copies;
accepted external handoffs retain their actual consumer lifetime. Verify real
archive extraction/drag outcomes, cache writes/legacy reads, editor profile paths,
legacy-copy release and installed storage migration/cleanup. Migration must wait
for old writers to exit, verify destination content and preserve settings.
The user extends CORE-17 with Settings > Storage > Change location: select a
data folder, move existing settings/runtime data after graceful app/helper exit,
verify copied content before switching the startup pointer, remove only the
verified old members, and reopen with the same settings/integrations. Only a
small location pointer remains in Roaming. Display current location and a concise
success/failure message. Reject nonempty/overlapping/system-drive destinations;
block while transfers, editor tabs or retained external working copies are in
use. Preserve source data and the current binding on pre-commit failure. Verify
the real relocation worker, UI action and themed layouts before final release.

CORE-16 includes the user's requested dynamic Message grid column for file-open
failures, with full-detail tooltip and clearing on successful retry. Do not bury
these errors in the bottom status path. Verify actual row/column rendering.
Root-cause evidence identifies installer-inherited RedirectionGuard enforcement:
the running main rejects the registered Scoop player junction with error448;
Explorer uses audit mode. Inno6.7.4 documents this inheritance for lowest-privilege
installers. Correct desktop application/helper launch ownership while retaining
the installer's protection; do not disable Windows or installer mitigations,
rewrite user associations, or hardcode resolved player executable paths.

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
| TRANSFER-04 | Preserve source data on failed/cancelled operations and failed verification; remove moved sources only after required copy/verification succeeds. Use direct destination writes with normal source sharing. Cancellation cleans up the current incomplete/unverified copied output; completed outputs remain and overwritten old destination contents are not restored. Define and verify links/reparse points, timestamps, attributes, alternate streams and filesystem limitations. Report unsupported preservation. Use disposable fixtures for denied access, destination-full/disappearing and changing-source cases. |
| TRANSFER-05 | Compare many-small-file and large-file workloads across the identified TeraCopy version, inherited baseline and changed implementation under equivalent conditions. Record files/bytes, storage/filesystems, caching/verification, wall time, CPU and memory. Choose concurrency/buffering/scheduling from evidence; no invented speedup promise or unmeasured aggregation mechanism. Adopted performance changes need measured benefit without correctness regression. |
| TRANSFER-06 | State and verify the recovery guarantee precisely. Live pause/resume, device interruption and process-restart recovery differ. Select the required behavior from REA findings in the adoption table; never call an in-memory queue durably resumable. Keep user data outside fixtures untouched. |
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
