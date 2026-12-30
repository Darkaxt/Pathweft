### Paste as file checks in a Sandbox guest (S172)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". The defect was found by the product thread: issue #32 (the tools scenario's Paste as file checks write test items to the real clipboard, where a clipboard sync app sends them to other devices before they are restored, and fail while the session is locked).

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

No user-facing change: Help, What's new and the version are unchanged; plan S172 row covers TOOLS-12.

### Command lines of short recorded runs (S171)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". The defect was found by the product thread: issue #12 (3 of 124 short runs in the Activity store had no command line). In a Windows Sandbox guest, 6 of 300 runs of about one second were stored without their command line, at the 30-second writes.

Requirement rows moved to [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

Help ("Record app activity"), `whatsnew.txt` (CRLF) top entry `## 1.1.201 | 2026-12-10 | Activity: command lines of short runs`, release notes `docs/releases/1.1.201.md` and plan S171 row cover ACTIVITY-08.

### Network service stop gaps (S170)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". The defect was found by the product thread: issue #30 (the NET-09 daily check, the 1.1.152 update).

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md).

Help (Network), `whatsnew.txt` (CRLF) top entry `## 1.1.200 | 2026-12-10 | Network monitor: short stops recorded`, release notes `docs/releases/1.1.200.md` and plan S170 row cover NET-70.

### Folder-size cache failure, cold right-click submenus (S169)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". Both defects were found by the product thread: issue #40 (S138 Windows Sandbox run, the profile on a folder mapped from the host) and issue #11 (1.1.74 release verification, the cold menu without Send to).

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

Help ("Other apps' commands", "Folder sizes"), `whatsnew.txt` (CRLF) top entry `## 1.1.199 | 2026-12-10 | Two fixes: folder sizes, Send to`, release notes `docs/releases/1.1.199.md` and plan S169 row cover CORE-46 and MENU-13.

### Content of UTF-16 text, Leftovers table width (S168)

Owner (2026-12-10, on 1.1.197, verbatim): "Content detection issue", with a screenshot of a translation .ini file whose Content cell read "MP3 audio". The file is UTF-16 little-endian text: its byte-order mark FF FE also passes the MPEG audio frame-header test, which ran before the text test. Found by the product thread in the 1.1.197 captures: the Leftovers table showed a horizontal scrollbar with nothing to scroll.

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md), [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

Help (Content column), `whatsnew.txt` (CRLF) top entry `## 1.1.198 | 2026-12-10 | Content column fix`, release notes `docs/releases/1.1.198.md` and plan S168 row cover COLS-10 and MAINT-95.

### Firewall rules move, uninstall and package dialogs, metadata review and tag chips (S167)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Items 12 to 14 of the audit, the last ones open: the GlassWire rules move in Network → Protect showed its steps as plain text and its result as one paragraph with the changed outcomes cut to five, and kept the list of missing rules in a tooltip; several uninstalled apps ended in a message box of text lines, the uninstall and package confirmations listed each item as one " · "-joined line with the fork warning appended to the note, and the Leftovers window showed the confidence uncoloured and its skipped items in one muted text block; the Edit metadata review was a bulleted text block with the files left alone cut to four, and Tags and notes listed the tags in use as one muted line.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md), [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md), [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md), [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

Help (Network → Protect, Maintenance → Windows apps, Edit metadata, Tags and notes), `whatsnew.txt` (CRLF) top entry `## 1.1.197 | 2026-12-10 | Firewall move, uninstall and metadata dialogs`, release notes `docs/releases/1.1.197.md` and plan S167 row cover NET-69, MAINT-94, OPUS-12 and BROWSE-17.

### Windows Update manager (S165, S166)

Owner (2026-12-10, verbatim): "I got another idea, maybe we could integrate as well the code from my [fork folder] fork." On the approach (verbatim): "Don't care what our license is. Obviously I want a rebuild not an exact dump since many features don't apply that much to Windows 11 and are somewhat redundant. Either way, my fork is the maintained/updated/fixed version". The owner chose the scope: search and install, hide and unhide, installed updates and history, and update policy controls. Source: the owner's maintained WuMgr fork (github.com/Darkaxt/wumgr, v1.2.2, GPLv3, created by DavidXanatos); code taken from it keeps its attribution in the third-party notices. Issue #48.

Dropped as obsolete or redundant on Windows 11: the WinForms shell and Windows 7 search criteria; WuMgr's Skip UAC task, single-instance pipe, tray mode, auto-search schedule, close hooks, translations and ini (Pathweft's administrator session, tray and settings own these); disabling UsoSvc and WaaSMedicSvc with a Deny-SYSTEM ACL (Windows repairs it and servicing can break); "Block Microsoft servers" through a fake WSUS server (breaks Store and Defender updates); scheduled install day and time (ignored by consumer Windows 11); the ProductName edition check (it reads "Windows 10" on Windows 11); the Store auto-download policy; the Insider and Store service sources; WUA's BeginUninstall (works only for WSUS installs).

Requirement rows moved to [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

S165 covers WU-01 to WU-06 and WU-10 for them; S166 covers WU-07 to WU-09 and WU-10 for them.

Help (Maintenance → Windows Update), `whatsnew.txt` (CRLF) top entry `## 1.1.195 | 2026-12-10 | Windows Update`, release notes `docs/releases/1.1.195.md`, the WuMgr notice in docs/THIRD-PARTY-NOTICES.md and vendor/WuMgr, and plan rows S165 and S166 cover WU-01 to WU-06 and WU-10 for them. Help (the same topic), `whatsnew.txt` top entry `## 1.1.196 | 2026-12-10 | Windows Update policies, offline scan, manual download`, release notes `docs/releases/1.1.196.md` and plan row S166 cover WU-07 to WU-09 and WU-10 for them. Specification 1.155: the policy controls are a fifth tab, Policies, with one card per policy (the requirement is unchanged); the Windows tweaks list loses "Drivers in Windows Update", which moves to that tab. Updates found by the offline scan are detected only: Install, Download only and Hide are hidden for that source, and Manual download fetches and installs them.

### Operation history window (S164)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 11 of the audit: the Operation history dialog kept the sources, destination, full time and error in a hover tooltip, the area below the list was one muted sentence, and the state column used the accent colour for every state that was not done.

Requirement rows moved to [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

Help (Operation history), `whatsnew.txt` (CRLF) top entry `## 1.1.194 | 2026-12-10 | Operation history card`, release notes `docs/releases/1.1.194.md` and plan S164 row cover OPUS-11.

### Performance detail bar and investigation table (S163)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 10 of the audit: the System analysis detail line was one muted, ellipsised TextBlock combining the time range, Paused, lost observations, truncated rows and the marker count, so warnings could disappear behind "…"; the investigation table packed start time, handle count, parent-ended and slow-boot contributors into one Details string, and a RAM moment printed working sets as raw bytes.

Requirement rows moved to [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

Help (Performance), `whatsnew.txt` (CRLF) top entry `## 1.1.193 | 2026-12-10 | Performance detail bar and investigation table`, release notes `docs/releases/1.1.193.md` and plan S163 row cover MONITOR-32.

### Maintenance status bar (S162)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 9 of the audit: the Maintenance footer was one muted line for both batch progress ("Cleaning 2 of 6 ...") and multi-count summaries, with no progress indicator and no warning or error colour. Found by the product thread: during Analyze all, each row replaced the step count at once with its own "Analyzing name" line.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

Help (Maintenance), `whatsnew.txt` (CRLF) top entry `## 1.1.192 | 2026-12-09 | Maintenance status bar`, release notes `docs/releases/1.1.192.md` and plan S162 row cover MAINT-93.

### Coloured state and size cells in Maintenance (S161)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 8 of the audit: in the Maintenance table only the Windows tweaks Recommendation column had a styled cell; State, Result (Not met, Met, Needs administrator access), Status and Size were plain uncoloured text in every other category.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

Help (Maintenance), `whatsnew.txt` (CRLF) top entry `## 1.1.191 | 2026-12-09 | Coloured state and size cells in Maintenance`, release notes `docs/releases/1.1.191.md` and plan S161 row cover MAINT-92.

### Network widgets with bars (S160)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 15 of the audit: the Protect and Network Scanner widgets filled the slot of the Traffic Monitor widget's graph with a fixed muted line ("Windows Firewall · Click to Block", the adapter name) and packed their counts into a subtitle. Item 7 of the audit: the New apps panel (NetworkDigest.cs) joined its counts and listed routine apps as comma-separated text; found by the product thread, that panel has had no place in the Network view since the Log tab was dropped (NET-37, NET-42), so it is removed and its count moves to the Protect widget's badge.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md).

Help (Network, New apps), `whatsnew.txt` (CRLF) top entry `## 1.1.190 | 2026-12-09 | Network widgets with bars`, release notes `docs/releases/1.1.190.md` and plan S160 row cover NET-68.

### Memory bar and handle types panel (S159)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 6 of the audit: Performance > RAM's memory summary was one muted line, and Handle types wrote the pinned process's types as a line of text.

Requirement rows moved to [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

Help (RAM summary and handle types), `whatsnew.txt` (CRLF) top entry `## 1.1.189 | 2026-12-09 | Memory bar and handle types panel`, release notes `docs/releases/1.1.189.md` and plan S159 row cover MONITOR-31.

### Firewall rules report as a card (S158)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 5 of the audit: Network > Protect's Rules report was eight lines of text.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md).

Help (Network > Protect), `whatsnew.txt` (CRLF) top entry `## 1.1.188 | 2026-12-09 | Firewall rules report as a card`, release notes `docs/releases/1.1.188.md` and plan S158 row cover NET-67.

### Drive health strip (S157)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 4 of the audit: Performance > Drive I/O showed the physical drive's health as a line of facts joined with dots.

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

Help (Performance), `whatsnew.txt` (CRLF) top entry `## 1.1.187 | 2026-12-09 | Drive health at a glance`, release notes `docs/releases/1.1.187.md` and plan S157 row cover DRIVE-03.

### Services index as proper UI (S156)

Owner (2026-12-09, verbatim): "launch a gemini neon medium agent and identify how many areas in the app are still using blurbs of text instead of proper UIs". The audit is issue #46; the owner on 1.1.184 (verbatim): "Start working on #46". Item 3 of the audit: Settings > Services > Pathweft index and Indexed contents were status sentences joined with dots, and each root and folder a two-line text.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md).

Help (Settings > Services), `whatsnew.txt` (CRLF) top entry `## 1.1.186 | 2026-12-09 | Index services as cards`, release notes `docs/releases/1.1.186.md` and plan S156 row cover SERVICES-03.

### HTML parser security advisory (S155)

Owner on 1.1.184 (2026-12-09, verbatim): "Feel free to fix the security advisory". The advisory is AngleSharp's GHSA-h5fx-ppwm-hhh5, "Quadratic duplicate-attribute scan enables CPU denial of service" (high; AngleSharp 1.0.0 to 1.8.1, fixed in 1.8.2): a start tag with many unique attributes makes the tokenizer's duplicate check quadratic, about 3 s of CPU per parse at 32,000 attributes. Pathweft parsed untrusted HTML with AngleSharp 1.7.2 in the HTML preview (through HtmlSanitizer 9.2.1039) and in the ebook reader.

Requirement rows moved to [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

Help, `whatsnew.txt` (CRLF) top entry `## 1.1.185 | 2026-12-09 | HTML parser security fix`, release notes `docs/releases/1.1.185.md` and plan S155 row cover PREVIEW-54. Help is unchanged: no feature or setting changes.

