### The rest of Lenovo Legion Toolkit (S238)

Spec 1.229 adds HOST-01 to HOST-07 in [DOWNLOADS-HOSTS.md](../DOWNLOADS-HOSTS.md): file hosts as extensions of the downloads service, their updates, waits and CAPTCHAs.

### Automations (S232)

Spec 1.224 adds [AUTOMATION.md](../AUTOMATION.md) with AUTO-01 to AUTO-10 (LN3: the toolkit's automations and quick actions, for any PC), and splits the rest of the Lenovo list of audit issue 264 over the stages S236, S237 and S238.

### Link resolution, TorBox and the laptop preset fixes (S231)

Spec 1.222 adds DL-16 and DL-17 to [DOWNLOADS.md](../DOWNLOADS.md) beside DL-12..DL-14, LN-13 and the completion rule for parity with Lenovo Legion Toolkit to [LENOVO.md](../LENOVO.md) (audit issue 264), and fixes audit issues 258 to 263. Next: S232 (the rest of the Lenovo features) and S234 (Craft preview cores refresh).

### Folder downloads, the agent folder, link resolution and TorBox (S230, S231)

Owner (2026-12-21): a Download entry in any folder's context menu instead of one fixed download folder; agent adds that skip the review window into one chosen folder; and "a new stage to review JDownloader and extend aria2c support with JDownloader main capabilities (mainly related to resolution ...) ... Torbox integration which we could leverage". Spec 1.219 adds DL-10..DL-15 in [DOWNLOADS.md](../DOWNLOADS.md), their authority: New → Download… and Download here (DL-10), the agent folder (DL-11), download progress bars in the file explorer (DL-15), the JDownloader review (DL-12), the link grabber (DL-13) and TorBox (DL-14). All ship off.

### Downloads service on aria2's Rust source (S229)

GitHub issue 172. Owner (2026-12-18): "yeah aria2c, but lets see if we can add the rusted source code instead of the binary itself (so we can add more modules, integrate byparr support and son on)". Spec 1.218 adds DL-01..DL-09 in [DOWNLOADS.md](../DOWNLOADS.md), which is their authority: the engine built from the vendored aria2-rust crates, a per-user service process with loopback JSON-RPC, its lifecycle and installer handling, Settings, the Downloads view in the Network window, finished downloads in the file explorer, the module interface with Byparr as the first module, MCP tools, and privacy. The option ships off.

### Cooler maintenance, sensor recovery and the debug console (S227)

GitHub issue 66 (its maintenance and diagnostics parts). Owner (2026-12-15): "THRM is open source, there is no reason our replica should not be mimicking all the logic". Owner (2026-12-21): "Implement the next deliverable when possible". Spec 1.216 adds THERM-50 (the controller's maintenance commands: initialize, clear the initialization latch, factory re-initialize, with Pathweft's settings replayed), THERM-51 (testing and recovering the temperature source) and THERM-52 (debug mode: verbose logging, the decoded frame history and the debug console), in docs/THERMALS-COOLER.md. The rest of issue 66 (the BS1 cooler, firmware updates, the cooling-benefit test) follows in later stages.

# Specification history

Revision sections of stages before S227, moved verbatim from [SPECIFICATION.md](../SPECIFICATION.md) (audit issue 165), newest first.
Requirement rows here stay binding unless a later section of SPECIFICATION.md revises them.

### The RTSS fan overlay and accent-colour light swatches (S226)

GitHub issue 67 (its RTSS overlay part) and issue 171. Owner (2026-12-18), on the cooler LEDs following Windows' accent colour: "The wiring should like be a color selector instead of a harcoded color, so that when I click on the color pickers, I get that option." Spec 1.215 adds THERM-48 (the RTSS on-screen display of the cooler fan) and THERM-49 (Windows accent colour per light swatch, with a flash-write budget because every custom light upload is saved to the cooler's flash), in docs/THERMALS-COOLER.md. The release also carries three fixes: Control D filter names in full (owner, 2026-12-19: "Filter: Nrd" => "Filter: New Registered Domains"), files dropped on a tab go into its folder, and archive working copies handed to other apps are released automatically.

### The light editor, power hints, the connection guide and Keep settings (S225)

GitHub issue 67 (the cooler UI; its light editor, MCP bands and gear speeds, power-limit hints, connection recovery guide and keep-config parts). Owner (2026-12-18): "Focus on finishing all the cooler related issues and jump into the refactoring issue". Owner (2026-12-18), on Smart start/stop's dropdown with Off, At once and Delayed: "The UI controls are now clearer but still suboptimal", with the Alerts switches as the model (toggle + dropdown). Spec 1.214 adds THERM-45, THERM-46 and THERM-47 (docs/THERMALS.md). The release also carries the size splits of audit issues 122 and 143-147 (Help topics, Windows apps, the Start menu window, the Cooling tab, the cooler control and the thermals host), which change no behaviour.

### Cooling tab curves and gears, the Maintenance order, network service memory (S224)

GitHub issue 67 (the cooler UI; its curve management, learned numbers, gear speeds and fixed-speed warning part). Owner (2026-12-17), on the Maintenance cards: "Consider swapping the Maintenace widgets so that they appear as" the order Windows Update, Windows apps, Cleanup, Startup, Services, Windows tweaks, Security check. The network service's memory growth found on the owner's PC is bounded by NET-75. Spec 1.213 adds MAINT-110, NET-75 and THERM-44 (docs/THERMALS.md).

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### THRM parity: learning inertia, the tray, Fn+Q and hotkeys (S223)

GitHub issues 88 (learning follows the cooler's thermal inertia), 67 (the cooler UI; its tray part) and 66 (cooler features; its Lenovo Fn+Q takeover and hotkeys part). Owner: "THRM is open source, there is no reason our replica should not be mimicking all the logic"; new options ship off. Spec 1.212 adds THERM-40, THERM-41, THERM-42 and THERM-43 (docs/THERMALS.md). The rest of issues 66 and 67 stays open for later stages.

### Programs update by themselves, and the drive order (S222)

GitHub issue 125 (a UniGetUI replacement requirement, superseding the earlier manual-only rule): routine program upgrades must not need opening Maintenance, reviewing a list or clicking Update selected; the owner manages fork exceptions, not routine updates. Owner (2026-12-17): "Shouldn't the internal drives appear together on top of the external ones? Proceed with the next issue". Spec 1.211 adds MAINT-109 and THERM-39 (docs/THERMALS.md) and revises MAINT-60's "nothing updates by itself".

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### The USB drive temperature on one more bridge (S221)

Owner (2026-12-17, after installing 1.1.249, with a screenshot of Components showing "--°C" for the USB SSD): "still not resolving after the update?". The drive's bridge (0781:55AF) is not in smartmontools' list, which 1.1.249 used as its only list. Spec 1.210 adds THERM-38 (docs/THERMALS.md).

### USB drive temperatures, drive media errors, fork protection and the Control D settings' look (S220)

Owner (2026-12-17): "When is the temperature measurement fix, and the other requests, going to be integrated? You are just focusing on a single tiny improvement at a time". One release carries the USB drive temperature (GitHub issue 127), the media error watch (issue 128), the fork list failing closed (issue 126), the elevated package path hardening (issue 39) and the Control D settings' theming (owner screenshots: a white token field, stock grey choices, Check wrapping to its own line). Spec 1.209 adds THERM-36 and THERM-37 (docs/THERMALS.md), MAINT-107, MAINT-108 and SERVICES-06.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md), [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### The Start menu's menus with pictures and in its colours (S219)

Owner (2026-12-17, with screenshots of Pathweft's file menu, Pathweft's Start menu item menu and StartAllBack's): "The start menu context button is not using any icon yet leaving icon space (I would prefer to have them in, worst case remove the padding). The context menu is also not following the theme as with the native one". Spec 1.208 adds SAB-33. The commands, their conditions and what they run are unchanged; other programs' menu commands are not added (Pathweft has its own Archive and Tools for them).

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

### Services one at a time (S218)

Owner (2026-12-17): "The Services setting likely need to be rewired again, it already reads like a papyrus dumping everything inside. Likely a subtab system at the top of Services would help". Spec 1.207 adds SERVICES-05.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md).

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

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md).

Help (Network: the Lookups view; Control D: looked-up apps, the reason's details, Applies to; Thermals: fans on their parts), `whatsnew.txt` top entry `## 1.1.231 | 2026-12-15 | DNS lookups per app`, release notes `docs/releases/1.1.231.md` and plan S202 row cover them. S202, 1.1.231.

### Thermals: the hardware service and the taskbar-thermals replacement (S194)

Owner (2026-12-14, issue 60): "The end goal with be to have taskbar thermals be another feature similar to the startallback replacement (one less program running)." and "The end goal of Pathweft is to make like PowerToys, to have a single manager instead of 20 different unoptimized tools each one with their own polling and resource requirements." Spec 1.183 adds THERM-01..THERM-13, whose authority is [THERMALS.md](THERMALS.md) (architecture, the hardware service's pipe protocol, the requirements and the taskbar-thermals parity checklist). Stage TH1 (S194) covers THERM-01..13; TH2 (THRM's cooling in the hardware service, the Cooling page and the cooler MCP tools) follows.

Owner (2026-12-14) on the Control D Policy view with All devices: "I can only select one policy? which is likely the one linked to my main device, despite having the dropdown selecting all devices?" CTRLD-06 is revised: the Policy view picks a profile, not a device; a profile picker lists every profile the account's endpoints use, each with the devices using it, the main endpoint's profile first, and hides with one profile; the device picker hides in the Policy view.

### One set of time windows, 3 hours by default (S193)

Owner (2026-12-14): "for the next release consider expanding the ControlD time window settings, and unifiying the values accross most time window selectors. I would like the 3 hours one to be the default sensible value." Spec 1.182 adds MONITOR-46 and CTRLD-11; NET-34's 24 Hours default and the Performance pages' MONITOR-36 last-hour default give way to 3 hours.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md), [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

### The Control D policy, explorer and map (S186)

Owner (2026-12-14): "lets, focus on the value: features and robustness". Spec 1.181 revises CTRLD-06 to what S186 delivers: the Control D tab gets a Log, Explorer, Map and Policy switch beside the decision pill (in the Traffic Monitor's graph, columns and map pill style); the Explorer groups the shown decisions by domain, reason, app, country or device and exports them as CSV; the Map puts the answers' countries on the world map with a country list (Control D's log carries no network or ASN, so the earlier "network list" is dropped); the Policy view lists the profile's Filters (with their levels), Control D's whole Services catalog, the Options (switches and values) and the Rules (on and off too), each state as Protect's pill, applied at once with a read-back like CTRLD-09 instead of a review window (Edit rule… keeps its review). Pathweft-indexd's protocol addition IS13 (freed shared-name bytes in the status) ships in the same release.


### The Control D graph in the Traffic Monitor's style (S192)

Owner (2026-12-14): "The same way we have the Traffic Monitor tab graph with up and down remarks, can we not use the same style for the one in ControlD? The current bar graph is not consistent with anything before itself". Spec 1.180 revises CTRLD-04: the graph draws each decision as an overlaid soft area like the Traffic Monitor's download and upload, shows the hovered slice's time and counts at the top centre with the slice's busiest domains beside it, and narrows to a dragged window. The search box's hint is shortened to fit (from S186).

### All devices in the Control D tab (S191)

Owner (2026-12-14): "Consider adding for ControlD a unified view with all the devices at once and an extra column indicating the device instead". Spec 1.179 adds CTRLD-10 and revises CTRLD-02 to CTRLD-05: every endpoint is collected over the kept days, the endpoint picker starts on All devices, and a Device column names each decision's endpoint.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md).

### Protect's allow rule, Control D pills, widget order (S190)

Owner (2026-12-14), on Protect's In pill of a program Windows Firewall's default blocks: "allow doesn't work", and on the message "Pathweft only adds block rules; allow it in Windows Defender Firewall": "what is this that Pathweft only adds blocks rules and that allow requires using the windows firewall? What BS is that?". On the Control D tab's outlined decision chip and … button: "For the rule allow/block setup, why don't you use a logic like [Protect's In/Out pill]? Actually, why don't you first check which controls are in place before creating new ones that don't follow the preivous design decissions?". And: "Can we also move the ControlD widget to the left of Network Scanner?". Spec 1.178: the block-only limit was Pathweft's own design, not an owner rule; NET-76 removes it, CTRLD-09 reuses Protect's pill, CTRLD-02 is revised for the order.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md).

### Control D and firewall tools on the MCP, network service memory (S189)

Owner (2026-12-13): "Are we wiring MCP for ControlD?" and "I understood this when we were integratin AppControl logic since write tools didn't make much sense, but why forbit using Pathweft for firewall management or ControlD whitelisting?". Spec 1.177: the read-only rule of MCP-01 was Pathweft's own design, not an owner rule; MCP-11 adds write tools that change things only after the owner's Apply in Pathweft's own review window. The network service's memory caps (NET-75) follow the "Network Index service" thread's measurement of the installed service.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md), [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

