### Security check settings applied from the list (S154)

Owner on 1.1.183 (2026-12-09, verbatim), with a picture of Maintenance > Security check: "How do I apply the change? I don't see any button. Also the Why is not rendering that nice. The Why value should be a column". Found by the product thread: the Why field had no text colour of its own, so it drew in the dim default while the muted fields below it read brighter. MAINT-90 revises MAINT-40 (the check was read-only) and MAINT-41 (no Apply or Restore); MAINT-91 revises MAINT-41's columns.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

Note on MAINT-91, found by the product thread on the first 1.1.184 build: with fixed widths the Why column started at the table's right edge, hidden behind sideways scrolling. The Why column now takes the table width the other columns leave (at least 220 px), and long setting names are cut with an ellipsis and shown whole as their tooltip; `existing` also checks that the columns fit the table with Why at least 220 px wide.

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.184 | 2026-12-09 | Apply security check settings`, release notes `docs/releases/1.1.184.md` and plan S154 row cover MAINT-90 and MAINT-91.

### Preview loads that take long say what they wait on (S153)

Owner on 1.1.182 (2026-12-09, verbatim), about a picture on a local drive that showed Loading preview: "how come it needs time to render a png file in D:?", then "normally it is instantaneous, but some times it just gets stuck... maybe system overload". Measured by the product thread: such a picture reads in a few milliseconds and decodes in about a tenth of a second, and the 3D module's reader list loads in under 0.3 s the first time; the stuck case was not reproduced, so its cause is not known.

Requirement rows moved to [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.183 | 2026-12-09 | Slow previews say what they wait for`, release notes `docs/releases/1.1.183.md` and plan S153 row cover PREVIEW-53.

### Folder sort carried down to subfolders (S152)

Owner on 1.1.181 (2026-12-09, verbatim): "why do I contantly have to sort each folder I go to? even when browsing down the same window... if I chose sort by modified time it should remember it". The pane remembered a sort only for the exact folder it was chosen in, so every subfolder opened by name again.

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.182 | 2026-12-09 | Sort order carried into subfolders`, release notes `docs/releases/1.1.182.md` and plan S152 row cover BROWSE-16.

### Start menu: pinned programs sorted by dragging (S151)

Owner on 1.1.180 (2026-12-09, verbatim): "I cannot drag&sort start menu pinned items?" The menu showed the pinned programs in the order of Windows' pin list but had no way to change it: Pin added at the end, and nothing moved.

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.181 | 2026-12-09 | Sort pinned Start menu programs`, release notes `docs/releases/1.1.181.md` and plan S151 row cover SAB-31.

### Maintenance details and cards as proper UI (S150)

Owner on 1.1.178 (2026-12-08, verbatim), asking for an audit: "identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit (issue #46) found 15 areas; its first two are the Maintenance details pane, a single text box in every category, and the five overview cards whose summary is a " · " line cut off with "...". 1.1.179 did the Security check details and the Windows apps card; this stage does the rest of both.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.180 | 2026-12-09 | Maintenance details as fields`, release notes `docs/releases/1.1.180.md` and plan S150 row cover MAINT-88 and MAINT-89.

### Security check reasons and the Windows apps card's managers (S149)

Owner on 1.1.178 (2026-12-08, verbatim), with a screenshot of Maintenance > Security check:

- "where does this library comes from and why don't we have a description of why each setting is recommended?"

With a screenshot of the Windows apps card, whose managers line ends in "Store app 13...":

- "you can do much better than this"

Product thread findings: the list is HardeningKitty's machine list (scip ag, MIT, vendor/HardeningKitty); its CSV has an ID, name, method, target, default, recommended value and severity, but no reason, so the details under a selected row showed only how the values were read. The card's line joined every manager into one text line, which the card's width cuts off.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.179 | 2026-12-08 | Why each security setting`, release notes `docs/releases/1.1.179.md` and plan S149 row cover MAINT-86 and MAINT-87.

### Folder preview: Windows' menu, opening, copying and dragging files (S148)

Owner on 1.1.177 (2026-12-08, verbatim):

- "For the folder previewer, could we enable context menus and other features?"

Product thread findings: the preview of a folder is a tree of its files and folders that only expands and shows tooltips; right-click, Enter, Ctrl+C and dragging do nothing there, and in the docked preview the window's own Enter and Ctrl+C acted on the pane's selection instead. The preview of an archive's contents uses the same tree, but its rows have no file on disk.

Requirement rows moved to [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.178 | 2026-12-08 | Folder preview actions`, release notes `docs/releases/1.1.178.md` and plan S148 row cover PREVIEW-52.

### Windows apps: toggles that survive a refresh, one row per program, and counts per package manager (S147)

Owner on 1.1.176 (2026-12-08, verbatim):

- "The Windows App widget should likely be updated to show how many binaraies  of each package are installed"
- "not only the toggle still doesn't work for uninstall, the selection gets reset on its own"
- "after the rest the uninstall button got enabled"
- "so something in the refreshing pipeline is interfering with the already installed packages"
- With a screenshot of Installed searched for [a package]: one program listed twice, once as a desktop program with no version and once as its WinGet package with version Unknown.

Product thread findings: the Installed view first shows the Windows scan's rows, and when the package managers' lists arrive (and again after every queue operation) it rebuilds every row with its toggle off, so the toggles and the highlighted rows were lost; while that reading runs, Uninstall is disabled, so it only came on after the reset. WinGet entries attach to a Windows program by product code, registry key, package ID or the same name and version; a program Windows reports without a version, listed by WinGet with an unknown version, matched none of them and showed twice, which also counted it twice. The Windows apps card showed only optional preinstalled apps and the Windows scan's count.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.177 | 2026-12-08 | Toggles that stay`, release notes `docs/releases/1.1.177.md` and plan S147 row cover MAINT-83, MAINT-84 and MAINT-85.

### One queue card per operation, unknown-version updates, and the media seek crash (S146)

Owner on 1.1.174 (2026-12-08, verbatim):

- With a screenshot of the operation queue showing three cards for one package (a failed update, its uninstall and its install): "do we really need multiple lines instead of a single one for [a package]?"
- After a crash while previewing media: "Crash"
- With a screenshot of Discover search results: "which of these packages?"

Product thread findings: the queue gave every follow-up step, retry and resolution its own card, so one update that needed uninstall-then-install showed as three operations and one failure, and the Windows apps status line counted them that way. The crash was the media preview's seek: dragging the seek bar to the very start sent a position such as `1E-05`, which the player refuses (a minus sign after the sign), and the refusal ended Pathweft. In Discover, a result's details called its version "Installed version" although it was not installed. WinGet updates were listed including apps whose installed version WinGet cannot read ("Unknown"), so those apps are offered as an update every time and updating them reinstalls them; one such update left a package uninstalled on 1.1.172.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md), [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.176 | 2026-12-08 | One card per update`, release notes `docs/releases/1.1.176.md` and plan S146 row cover MAINT-81, MAINT-82 and PREVIEW-51.

### Uninstalling toggled and package-manager-only apps (S145)

Owner on 1.1.174 (2026-12-08, verbatim), with a screenshot of Installed showing one npm package toggled on and Uninstall greyed out: "uninstall not available? Winget sync issue".

Product thread findings: not a WinGet issue. Installed's Uninstall followed only the highlighted rows, not the toggles the owner uses to choose them, so a toggled row left it disabled (Ignore updates and Mark as my fork likewise); and Uninstall ran only Windows' uninstallers, so an app known only to a package manager (npm, pip, Cargo, .NET tools, PowerShell modules) had no way to be uninstalled from Pathweft even when highlighted.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Discover after an install, separator searches and the status line (S144)

Owner on 1.1.173 (2026-12-08, verbatim), with screenshots of Discover after searching a hyphenated name and installing a result: "why after a few seconds it updated and now it appears as \"not updated\" or something similar?"; then "I mean, the result I installed still apears in Discover".

Product thread findings from the screenshots: the installed result stays in Discover with nothing saying it is installed; the status line under the table still says "no changes made" after the install; the card reads "Succeeded — Succeeded."; and WinGet matches the query literally, so the hyphenated name found nothing there while the joined name finds the package that had been removed, leaving only npm's loose matches.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Updates that leave the app removed, running apps and WinGet's other update failures (S143)

Owner on 1.1.172 (2026-12-07, verbatim), with a screenshot of the operation queue: "Not sure how critical is [a package] but the installer made me remove the old version and never ran again... so puff!"; then "Yes please, review also the other issues and see how the can be handled. For example, for a running app it should ask between updating and restarting the app or monitor for closure and continue to the next update".

Product thread findings from the owner's WinGet logs for that batch (read only, package names kept private):
1. 0x8A150006: the package's upgrade removes the previous version first; WinGet started the old uninstaller and, a second later, the new installer, which failed (exit 2). The uninstall then finished and nothing was left installed, while the card only offered Retry.
2. Two Store (MSIX) apps were running: the deployment failed with 0x80073D02 ("the following apps need to be closed"), yet WinGet exited with success, so the queue reported them done while the old version stayed installed. For one of them the app to close is a differently named package from the same publisher.
3. 0x8A15005F on an update: WinGet asked for an install folder, which Pathweft knows from the installed app.
4. 0x8A150014 on an update: WinGet found no installed app by the ID it lists for it, while it still finds it by its exact name (by name it then reports a newer version with another installer type, 0x8A15008E, already handled by MAINT-71).
5. 0x8A15008E on three more updates: handled by MAINT-71.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Windows apps says it is checking while the managers list, and the maximized picture window (S142)

Owner on 1.1.171 (2026-12-07, verbatim), with a screenshot of the Updates tab: "Everything is up to date while also saying the it is loading the data"; and later "Pathweft just crashed".

Product thread finding: the Maintenance panel shows the Windows apps table as soon as the Windows scan finishes, while the package managers' lists are still running; the empty Updates list was then reported as "No updates / Everything is up to date". The crash (Windows event log, read only): a double-clicked picture showed the preview's floating window again after it had been hidden while maximized; WPF refuses to show a window that is maximized and not activated (InvalidOperationException in MoveHost), which ended Pathweft.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md), [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

### Operation queue, administrator session, update resolvers and the audit fixes (S141)

Owner on 1.1.169 and 1.1.170 (2026-12-07, verbatim):
1. "When this last release is ready, consider doing a performance & style audit with several Gemini Neon agents at medium effort"
2. With a screenshot of Windows apps' operation queue: "we can do better here, this looks like a blurb of text instead of a proper UI with progress bars, color conding and everything else"
3. "why is the update manager to using the admin pipeline from pathweft? Why do I always have to remember you using it?"
4. "Also, check later the current update bugs and consider adding resolvers ("A newer version was found, but the install technology is different from the current version installed. Please uninstall the package and install the newer version.")"

Product thread findings: WinGet operations went through Pathweft's administrator session only with Run as administrator or machine scope, so each installer raised its own UAC prompt. The owner's WinGet logs (read only, package names kept private) end with 0x8A15008E (an update with another install technology), 0x8A15005F (install location required) and 0x8A150052 (a portable package whose link could not be replaced while the app ran). The audit's 77 findings were checked against the source by the product thread; the confirmed fixes that need no redesign ship here, the rest are tracked in issues #41-#44, and live progress for administrator-session operations in #45.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md), [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

### Resizable picture in picture and browsing arrows (S140)

Owner on 1.1.168 (2026-12-07, verbatim):
1. "When the previewer is in PiP mode, can we make that window resizable?"
2. With a screenshot of the floating preview window: "I am clicking on the back and forward buttons in the image previewer and it is not moving on to the next file"

Product thread findings: the picture-in-picture card's size is computed from its pane (at most 400 by 320) and cannot be changed. The header arrows beside Mark are OPUS-08's previous and next *marked* image; with nothing marked they only report "No marked images", and they are hidden for files that are not images. The owner's earlier direction for the preview window still applies: "so that the arrows still allow me to browse other files without having to go back and forward".

Requirement rows moved to [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

