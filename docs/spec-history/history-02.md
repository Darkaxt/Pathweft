### Control D in the Network view (S185-S187)

Owner (2026-12-13): "start working on the ControlD integration. Remember to use a similar design to the Network and Perfomance tabs (even if there are still some minor inconsistencies)." Owner on 1.1.214 (2026-12-13): "I don't get this. Read token? It should be write token as well", "working, but the logic needs improving", and the tab's design "is not "very" consistent with" the CPU page "and even less with" the Traffic Monitor. Control D is a DNS filtering service: every DNS question a device asks is answered, blocked or redirected by the profile its endpoint uses, and Control D keeps an activity log of those decisions. Pathweft shows that log beside its own traffic monitor, rebuilt natively in the Network view's style: a fourth widget in the Network view's bottom strip that is also its tab selector, with the Traffic Monitor's toolbar, range picker, pills, chips and graph. New options ship off (owner, 2026-11: "keep them disabled in the settings").

Rules that apply to every Control D stage:

- The API token is read only from Windows Credential Manager (one generic credential, `Pathweft/ControlD/ReadToken/v1`, holding a Read or a Write token; a Write token also reads, and S187's changes need a Write token there), written only when the owner saves one in Settings, and never put in arguments, files, the settings file, logs, diagnostics, the repository or CI.
- Pathweft changes nothing at Control D except a custom rule the owner applies (S187) and, since spec 1.181, a filter, service or option the owner switches in the Policy view (S186); collection and every other view only read.
- Spec 1.176 (2026-12-13): the owner asked for changes with the Write token next, so S187 comes before S186. S187 changes rules from the log's rows (Block, Allow, Edit rule, Remove rule); switching filters, services and options moves to CTRLD-06 with the Policy view S186 creates.
- Requests go to `api.controld.com` and the account's own analytics host (`<instance>.analytics.controld.com`) over HTTPS, with no redirects followed.
- Queried domains, addresses, device names and account IDs stay on this PC: never in public text, fixtures, issues or diagnostics.
- Tests use a fake Control D server on loopback and never reach the real API.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md).

### Terminal as administrator from the Start menu, and the Protect pill menu (S184)

Owner (2026-12-13): "I cannot right click terminal in the start menu to start it as admin". The Start menu's item menu offered Run as administrator only for programs that are files; Terminal and the other packaged apps are Shell items, so their menu had only Open.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md), [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

### Fork build tags (S183)

Owner, through the Feishin thread (2026-12-13): an upstream install had replaced his own build of a music player whose installed version was 1.15.1-ba.42; the package manager matched the installed entry with the upstream package and offered its 1.17.0 as an update, and My forks had no entry for it. He asked to consider whether automatic fork detection should catch versions carrying a fork suffix.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Wrong archive passwords (S182)

Owner (2026-12-12, with screenshots of a password-protected archive inside an archive listed as "This folder is empty"): "When the provided password is wrong, it just loads empty instead of rejecting it, and now it won't ask for a valid one." A wrong password was kept for the session, so the prompt never came back; and when the encrypted entry belonged to a nested archive, the check looked at the outermost archive and found nothing to ask.

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

### Graph gaps and the single-adapter picker (S181)

Owner (2026-12-12, with a screenshot of the GPU page over Last 3 hours showing dark vertical stripes in the last hour): "quite a few gaps isn't it?"; then: "Is there any point in having a dropdown item with just one entry (GPU for example), maybe we should just hide the UI element in those cases". The saved history for that range had no interval longer than 26 seconds; the stripes came from the live 1-second samples, where any pause over 5 seconds broke the line even when one plotted step was 18 seconds.

Requirement rows moved to [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

### System analysis in real units, the second clutter round (S180)

Owner (2026-12-12, on 1.1.208): "much cleaner"; then, with a screenshot of the RAM window table showing averages such as 2775489331.2: "can we translate the metrics into actual units?". The second round takes the remaining clutter seen in the 1.1.208 captures.

Requirement rows moved to [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

Earlier: version 1.168 - 2026-12-12.

### Analysis pages that follow now, the network layout and boot times in Maintenance (S179)

Owner (2026-12-12, verbatim, with screenshots of Last 3 hours showing one CPU row, Rolling hour showing a minute of graph over a live process list, and App history failing with "App name is required"): "WHe I select "last 3 hours" I don't see any process information in the linked table, not any metrics of the activity during those 3 hours window... Nothing. But when I select "Rolling hour", the graph shows the last hour but the process table just the last second? And why the "last 3 hours" shows an static capture? then those are no longer the last 3 hours one second later. I find the interface a bit unintuitive, to the point that the dropdown is actually a tab selector that offers "unavailable" options?" Then: "I think the network design in much more intuitive and consistent. For example, showing 3 export buttons at the top is a bit too much, there are better ways to implement that information. And the network graph allows selecting any time range while keeping the graph working. What is boot diagnostic supposed to show?" After the proposed redesign: "go ahead with this first round, but the CPU tab is so overloaded that it will likely take a few rounds".

This first round supersedes MONITOR-35's range list (Rolling hour and Selected interval are gone) and the analysis-section drop-down.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md), [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

### What caused a spike, in-between ranges and top apps in the traffic graph (S178)

Owner (2026-12-12, verbatim, with a screenshot of the CPU graph over 24 hours whose spike row read only a total and a small share of one process with "sampled; not proof of cause"): "Would it be possible to do in the network graph what we do already in the cpu graph? Showing which process was triggering most of the acitivty at a given time? Also the CPU graph is a bit aggresive, it goes as: 15m. 1h, 24h ... No 30m or 3h 8h... nothing in between? And in the cpu graph when I click on a info bullet, instead of having the network style popup, it just reroutes the process table. With the adition of being quite useless ... ok, I have an spike but I cannot see what caused it."

Cause found in the code and a copy of the owner's history: the saved CPU total is a one-second reading, while process usage was read every 10 seconds as an average, only for processes Pathweft could open, and only the heaviest were kept, so a spike's processes added up to a small part of it.

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md), [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

Help (Performance and Network entries), `whatsnew.txt` (CRLF) top entry `## 1.1.207 | 2026-12-12 | What caused a CPU spike, and top apps in the traffic graph`, release notes `docs/releases/1.1.207.md` and plan S178 row cover these. Tests run in the host-safe `performance-timeline` scenario (the analysis timeline without the elevated reads of `performance-analysis`) and the `network` scenario.


### Folder preview on huge folders (S177)

Owner (2026-12-11): a screenshot of Pathweft 1.1.205 "Not Responding" while a folder with tens of thousands of items (30,085) was selected with the preview open, captioned "freeze". A dump of the hung process showed the UI thread adding one tree row per item to the folder preview.

Requirement rows moved to [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

Help (Space, the built-in preview), `whatsnew.txt` (CRLF) top entry `## 1.1.206 | 2026-12-11 | Folder preview no longer freezes on huge folders`, release notes `docs/releases/1.1.206.md` and plan S177 row cover PREVIEW-58.


### Chips instead of sentences: queue, Traffic Monitor, Protect, and Startup fixes (S176)

Owner (2026-12-11, verbatim): "I like the subtle UI changes to get rid, or integrate, the blurbs of text, keep working on the remanining" (issue #50 items 6 to 9 and its three small items). On the Startup list (verbatim): "desktop.ini is probably not a valid entry", "[a startup shortcut] is not checked for valid resolution? Can you check that locally?" (the product thread found locally, read-only, that the shortcut points to a Store app ID that is not installed for the account, and the old check skipped it because its file path is empty).

Requirement rows moved to [`SPEC-CONTROLD.md`](../SPEC-CONTROLD.md), [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md), [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

Help (A preview that takes long, Windows apps, Services, Startup, Traffic Monitor, Protect), `whatsnew.txt` (CRLF) top entry `## 1.1.205 | 2026-12-11 | Chips instead of sentences: queue, Traffic Monitor, Protect`, release notes `docs/releases/1.1.205.md` and plan S176 row cover MAINT-100 to MAINT-103, NET-71, NET-72, PREVIEW-57 and SERVICES-04.

### Startup clean-up and dead entries, Windows Update modes and update downloads (S175)

Owner (2026-12-11, verbatim, on the Startup list): "can we add a clean all button? Also, why a cleaned button is not deleted?", "What is the purpose of an entry that we know points to nothing?", "Also, the column Details should better be replaced to the actual item reference", "The explanation field in the popup is ok, but the table should show the path (and even allow to inspect the element)", "The program is also missing to identify broken shortcuts" and "or scheduled tasks pointing to deleted binaries". On the Windows Update page (verbatim): "I don't see here how I can manage the updates from automatic to disabled but manual like WUMR" and "The way windows update works is a bit more wasteful since the installers are kept in the system using disk for longer". Standing (verbatim): "I like the subtle UI changes to get rid, or integrate, the blurbs of text, keep working on the remanining": items 1 to 5 of the second-pass audit, issue #50, are the Windows Update page. Found by the product thread: the Round118 appearance check still expected ten Settings categories after the eleventh was added.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md), [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

The Round118 appearance check expects the eleven Settings categories the packaged checks already expect.

Help (Windows Update, Maintenance actions), `whatsnew.txt` (CRLF) top entry `## 1.1.204 | 2026-12-11 | Startup clean-up, Windows Update modes`, release notes `docs/releases/1.1.204.md` and plan S175 row cover MAINT-96 to MAINT-99 and WU-11 to WU-15.

### Preview work off the UI thread (S174)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". The findings P2, P10, P13 and P14 of issue #43 (follow-up from the S141 performance and style audit, found by the product thread): ebook chapters are parsed and their images decoded on the UI thread; the 3D viewer allocates a new RGBA buffer per frame; Markdown is parsed on the UI thread; archive preview content is released on the UI thread, and extraction takes no cancellation token.

Requirement rows moved to [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

Help ("A preview that takes long"), `whatsnew.txt` (CRLF) top entry `## 1.1.203 | 2026-12-10 | Previews: a responsive window while long files open`, release notes `docs/releases/1.1.203.md` and plan S174 row cover PREVIEW-56. #43 keeps P5, P9, P18 and P20 (P12 and P19 were already in place).

### Previews independent of other background work (S173)

Owner (2026-12-10, verbatim): "Continue fixing the bugs". Earlier report on 1.1.182 (verbatim): "normally it is instantaneous, but some times it just gets stuck... maybe system overload". The defect was found by the product thread in `preview-timing.log` (PREVIEW-53): issue #49 (a video preview waited 2.4 s for a worker thread before its first step, with 55 worker threads busy and 13 work items queued).

Requirement rows moved to [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).

Help ("A preview that takes long"), `whatsnew.txt` (CRLF) top entry `## 1.1.202 | 2026-12-10 | Previews: no waiting behind background work`, release notes `docs/releases/1.1.202.md` and plan S173 row cover PREVIEW-55.

