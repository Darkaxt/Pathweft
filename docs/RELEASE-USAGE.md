# Pathweft 1.1.80

Pathweft 1.1.80 replaces Everything with the Pathweft index service: searches, the search popup, folder sizes, the space analyzer and the MCP server use it alone, and setup installs and updates it. Pathweft no longer ships Everything and never stops, changes or removes an Everything you run yourself.

Pathweft 1.1.69 lets reads that only administrators may make (boot diagnostics, the Security check, protected folders) use administrator access, in the app and the MCP server. 1.1.68 extends the read-only MCP server (`Pathweft.exe --performance-mcp`) to Maintenance rows and Cleanup sizes,
file and folder metadata, indexed search, Windows boots, system changes and insights, and puts the process table's controls on the table. 1.1.67 starts administrator access in the background after one approval, with no further UAC prompts
(Settings › Start administrator access with Pathweft). It also shows handle growth under RAM in System analysis, recovers when the index stops answering,
copies downloaded files to drives without alternate streams, and shows a loading ring in the space analyzer. 1.1.65 runs PowerShell scripts from the context menu
(Run with PowerShell, and Run as administrator under Tools). 1.1.64 adds Maintenance › Security check, a read-only comparison with the
HardeningKitty machine list, eight opt-in hardening tweaks with Restore, and a
Memory growth event in System analysis, and shortcut details in preview. 1.1.62 uses the administrator approval given at launch for Maintenance
and uninstallers too, so no further UAC prompt follows it. 1.1.61 turns Maintenance › Windows apps into an uninstaller for desktop
programs, Store apps, Scoop and Chocolatey packages, with bulk uninstall in Bulk
Crap Uninstaller's order and leftover cleanup with Restore. 1.1.60 organises Maintenance › Windows tweaks by goal (Debloat, Privacy,
Performance, Security, Personalize), adds 81 individually journaled settings from
MIT donors, marks settings with a cost ▲ Caution or ◆ High with a confirmation, and
can return policies set outside Pathweft to the Windows default. 1.1.59 starts on PCs without a D: drive (bulk data takes the first local
data drive, or local app data when Windows' drive is the only one), quotes Copy path
like Explorer and counts hidden items in the footer. 1.1.58 gives the command bar one consistent rule: everything works while
the file panes show, and a Performance panel or Maintenance category that replaces
them leaves only its own button to lead back. 1.1.57 limits the administrator shield to file browsing: it is disabled
in the Performance panels, and Performance uses the access granted at launch.
1.1.56 keeps an interrupted update from leaving Pathweft unable to
start, which stopped every folder from opening. 1.1.55 fixed Settings closing the
app and the missing reopen after an update. 1.1.54 started through a
normal-priority sign-in task, asks for administrator access once when it starts,
and can record app activity for its performance history and MCP tools.

Pathweft installs under Program Files through a Windows administrator-consent
prompt. The desktop app keeps its profile and opt-in folder routes. Packaged
applications can open registered filesystem folders through the protected
native shell class. Helium's Show in folder opens the Downloads folder and
selects the requested file. The updater reports failure if post-install
integration or desktop restart does not finish.

Maintenance refreshes its cards and Cleanup review automatically. Selecting a
category shows cached rows immediately and updates them in the background on
return. There is no Refresh or generic Analyze button. Cleanup Details are brief;
select a row for exact cache paths or partial-access diagnostics. Recommendation
is shown for the fully reviewed Windows tweaks catalog; Startup, Services and
Windows apps show their actual state and selected details without a mostly empty
advice column. Cleaning or changing Windows state still requires the explicit
action button. The administrator shield is for Explorer browsing and is disabled
in Maintenance; protected Cleanup review, elevated actions and desktop uninstallers
use the administrator session approved at launch, so they do not prompt again.
Windows asks only when that launch request was declined or turned off.
Npm Cleanup previews and clears its `_cacache` package store; Npm logs and the
separate `_npx` tool cache remain outside that action. The popup animates while
the native manager command runs and reports its final result after readback.

The brush beside Performance opens five Maintenance summary cards while the
file browser remains usable. The cards select
Cleanup, Startup, Services, Windows tweaks and optional Windows apps. Cleanup
automatically analyzes six categories, including obsolete Scoop versions and
completed old downloads. Temporary files and downloads use exact reviewed-file
removal. Obsolete Scoop versions use Pathweft index size estimates without
recursively enumerating package members. Clean starts removing each reviewed
obsolete version folder directly. It unlinks ReadOnly junction names into
Scoop's persistent data without changing that data. If native deletion stops
at a ReadOnly regular file, it clears that obsolete file's ReadOnly bit and
finishes removal. A locked file or other access failure leaves an incomplete
version and explicit error. Current
installations and ambiguous versions remain protected; downloads and installed
versions are separate categories. Startup covers Run/RunOnce and policy Run entries, Startup-folder
files/shortcuts and scheduled boot/logon tasks, with a Type column identifying the
source. Windows-owned startup approval is read without rewriting its flags.
Services lists installed Windows application services with actual startup modes
and descriptions. All categories use compact single-line summaries with a
complete selectable detail well. 121 individual tweaks, adapted per setting from
MIT donors (Win11Debloat, Sophia Script, SophiApp, WinUtil, Bloatynosy, RemoveWindowsAI,
UnattendedWinstall), are grouped by category and filterable by goal; each shows
its risk, with ▲ Caution and ◆ High marked in colour. Guidance distinguishes reviewed
Keep enabled, Optional and Advanced advice from unknown identities. Selecting
an entry shows its effects before acting. Applying a Caution or High setting asks first (No is
the default); other explicit actions run directly without an extra app confirmation; double-click toggles supported Startup entries. Supported registry/service changes save exact
original values for Restore; supported Startup files and tasks retain their exact
original file/definition and enabled state. Independently changed values or files
are not overwritten. Maintenance and Performance are mutually exclusive views;
switching either off returns to files and ordinary statistics.
Read-only analysis keeps selection, sorting, filtering and already loaded tabs
available. Back returns to files and keeps the cards and scan available. Switching
Maintenance off cancels and drains its original scan without blocking mode
navigation. Mutations and duplicate scans remain gated. Scoop Cleanup does not
scan package members or query their consumers before deletion.
The hidden-files eye remains visible without its active square in Maintenance
and Performance modes; its original state returns with ordinary folder statistics.
Windows apps lists desktop programs, Store apps, Scoop and Chocolatey packages,
grouped by source; select several with Ctrl or Shift. Uninstall runs each app's
own uninstaller one at a time (quietly only where the app supports it), after an
optional restore point, and reads the app again to report Removed, Still installed
or Cancelled; an uninstall has no Restore. Store apps are removed for the current
user only, without removing Windows provisioning; reinstall them through Microsoft
Store. Find leftovers offers what a removed app left behind by confidence; files
go to the Recycle Bin and registry keys are backed up as .reg so Restore can
return them. Protected Windows parts and Pathweft itself cannot be selected.

Ctrl+Z retains Undo history across restarts in the selected bulk-data folder.
Successful transfers still close their cards automatically. Interrupted or
failed transfers offer Undo for accepted arrivals; later additions, modified
files and occupied original locations are left alone. Replaced destination
contents cannot be restored by Undo. Native deletes restore the exact Windows
Recycle Bin item; permanent deletes remain irreversible.

The Performance command beside Analyze space swaps the lower summary region for
CPU, RAM, GPU, current physical-drive and loaded-folder I/O cards. Click a card
for main-pane investigation; Back to files restores the browser. One shared
collector automatically retains the rolling hour and recent app observations
while the browser is in the tray. Saved history uses the configured data folder,
bounded retention and a 256-MiB database cap. No recording switch is required.
Missing sources and collection gaps are not represented as measured zero activity.
App history shows CPU/RAM/GPU charts; boot and system-change readers report actual
Windows events or unavailable access. Selected queries export to CSV/JSON/HTML.

Detailed I/O requires explicit Enable and normal Windows administrator consent.
The bundled app-owned worker traces logical file requests, including cached I/O,
only for the focused folder widget or visible drive details. It is not an
installed service and stops its trace when that scope ends. Physical drive
counters can include other volumes on the same unit. Network, virtual/cloud and
unresolved/spanned device mappings report unavailable physical measurements.
Lost or incomplete file observations are labelled rather than claimed as exact.

Capacity remains in the sidebar and lower statistics card, without a duplicate
strip beneath the address field. Actual foreground folder/search work uses the
field's background as an indeterminate loading band when no useful total exists;
routine background sizing does not trigger it. Read-only archives show a corner
ribbon without changing their actual editing restrictions.

Specialist previews now include bundled Office rendering with page/sheet/slide
navigation and LibreOffice fallback. No Craft application, MCP server or
Coordinator installation is needed by an end user. The complete selected runtime
and its notices ship with Pathweft; matching dependency sources ship separately.
The preview header offers Sidebar, compact in-app PiP and external Windowed
modes. Closing the external window restores its preview to the sidebar.

The taskbar/Start app Jump List uses Windows' Pinned and Frequent filesystem
folders. Windows owns ranking, pinning and removal; history privacy preferences are
respected. Links target Pathweft directly and do not require default-folder
integration. Virtual Shell/archive locations are omitted; offline destinations
remain explicit and report unavailable locations when opened. Portable copies
and explicit profiles use separate application identities. Updates preserve the
installed identity and pinned state; uninstall removes only its owned list.

Analyze space beside Terminal turns the current filesystem folder into an
expandable tree of logical sizes. Toggle it again to restore the original view.
The Pathweft index service provides folder totals; when it is not running, or a
path is not indexed, Pathweft measures the folder from filesystem metadata.
Indexed totals are labelled accordingly. Folder history lives in SQLite under the selected bulk
cache root, with a bounded hot memory cache. Existing text history migrates in
the background; displayed sizes remain visible during a refresh.

Windows 11 x64 is the qualified host. Pathweft runs on the Microsoft .NET 10
Desktop Runtime (x64): Setup installs it from Microsoft when it is missing, and
the portable package needs it installed. Native archive/preview libraries are
included. WebView2 Evergreen is required for the
optional F4 editor; the application reports when that runtime is unavailable.

Setup installs into Program Files and asks for Windows administrator consent.
After installation/update, application and helper activation use the existing
desktop's context so they do not inherit Setup's RedirectionGuard restriction.
Setup retains its protection and user file associations remain unchanged.
Ordinary file-open failures appear in the affected row's Message column, with
full details in its tooltip. Successful retry clears the error and hides the
column when empty. Archive working-copy launch failures follow the same rule.
Folder routing is unchecked during installation. Settings > Windows
owns folder routing, its restoration action, independent Win+E, and taskbar
search. Navigation within an existing Explorer window stays in Explorer.
Folder routes in that section can be enabled, disabled, added or removed, then
applied. Open JSON edits `folder-routes.json` in the selected settings directory;
Reload reads external edits and Apply updates active handlers. When integration
is off, Apply only saves preferences. Classes are Directory (filesystem folders),
Drive (drive roots), and Folder (explicit Shell folder-class requests); verbs
include open, explore and opennewwindow. The same native handler routes each
enabled command; the editor does not change file associations. Recovery retains
the applied snapshot even if the JSON is later edited or a route is removed.
The native 32/64-bit folder handler includes explicit Folder/explore requests,
such as Chromium/Helium's Open downloads folder action, under the same opt-in.
It preserves a calling Shell browser's site;
external filesystem requests launch Pathweft. Settings refreshes the current
handler ownership when activated. An update migrates only an intact old opt-in.
Explicit Explorer launches, virtual Shell locations and Open/Save
dialogs remain in Windows. StartAllBack's Shell/known-folder/library links are
not covered by this release's filesystem registration; their native integration
belongs to the postponed StartAllBack stage. With folder integration enabled,
SHOpenFolderAndSelectItems uses registered filesystem tabs to preserve the
supplied file selection, including an inactive tab whose listing loads later.
Folder-plus-selection requests sent to Pathweft's /select command are supported.
StartAllBack's grouped search results are a later integration; this release does
not change Windows Search.

Settings > Appearance selects Original or Native.
Settings categories are selected from the left column; only that category is
shown and long categories scroll independently. Help's category navigation marks
the section currently being read in bold as you scroll or filter the guide.
Native follows Windows
light/dark and accent preferences, or a selected light/dark/custom accent.
Ctrl+P switches one/two panes. Ctrl+H toggles Windows-hidden and dot-name files.
This PC shows drive capacities, free space, usage bars, filesystems and mapped
network targets. External USB connection rates come from the actual Windows
hub/lane query, not a write benchmark or a device model's maximum. Unknown rates
remain unavailable; older Windows stacks can expose only a speed category.
Detail columns without data are hidden and restored as asynchronous metadata
or results arrive, retaining widths. This PC uses populated drive columns.

Search uses the Pathweft index service (`services\file_index\pathweft-indexd.exe`, registered where it is installed). Setup
installs or updates it silently; uninstalling Pathweft removes it and keeps its
folder-root settings. It indexes the NTFS drives through their change journals and
any folder roots added in Settings > File index, where
Install, Update and Remove remain available as repair. When the service is not
running, searches say so and folder sizes are measured on disk. Pathweft does not
use Everything; an Everything installation of your own keeps running untouched.
Query syntax: wildcards, quotes, space for AND, | for OR, ! for NOT, < > groups,
path:, nopath:, parent:, file:, folder:, ext:, size:, dm:, dc:, case:, ww:, wfn:
and regex:. Other functions are refused with a message.
Content search (1.1.84): the command bar's Index contents button adds the folder shown, with its
subfolders, to the service's content index. A Pathweft worker below normal priority reads text files
and the documents its Craft cores open (Word, PDF and the others) and sends their words to the
service; images, media and binary files are marked not indexable, and cloud placeholders are not
downloaded. content:word, content:"two words" and content:pre* find files by their contents and
combine with every other filter; results show where the match is (near line N, page N, paragraph N)
and Open at line opens a text match at its line. Files show a content badge; Settings lists the
indexed folders with their counts and store size. Pressing the button again removes that folder's
content index; files are never changed. The store is kept by the service in
ProgramData\Pathweft\services\file_index\content.
The single address/search field resolves existing paths first on Enter, then
searches the index in the current folder. Search from This PC for all indexed
files. Four inline switches control case, whole words, path matching and Regex.
There is no separate filesystem-scan mode or second search row.
The optional Ctrl+Alt+Space popup searches all indexed files while typing. It
contains only the query, four match switches and results. Enter opens a result;
folders and archives open in the main manager. Escape dismisses, Down focuses
results, Ctrl+Enter sends the query to a pane, and Space previews a selection.
Clicking outside dismisses the popup and its preview; moving focus into its
preview keeps the interaction open. Downloads in Favorites follows the actual
Windows known-folder location, including redirection to another drive.

This PC's Free space values include the percentage available. Usage bars in the
drive list and sidebar use blue below80% used, amber at80% and red at90%.
Unavailable drives and empty card-reader slots stay hidden until media is ready.
Cloud mounts identified through provider registration show Cloud and their
provider; their raw reported filesystem is available in the tooltip.
Google Drive account quotas come from the desktop client's read-only local
metadata, bound through its account-to-mount registration. They use GiB/TiB to
match the client's binary byte counts without labelling them as decimal GB/TB.
This PC, sidebar and capacity card use those cloud figures.
Mount-reported capacity can be cache constrained and appears separately in the
tooltip. Missing/unknown/unlimited quota records show an unavailable message;
the ready cloud drive remains accessible. Figures refresh when Google updates
its cached account metadata; this does not make a separate authenticated request.
No credentials are read and Google Drive's cache/streaming settings are unchanged.
Empty statistics cards and their layout space collapse automatically, preserving
the Full/Compact/Off preference. This PC counts locations without fake file totals.
PDF and 3D previews use icon actions with tooltips. The animation selector
follows the theme, and models composite directly onto the preview surface.
Mouse orbit uses F3D's default camera behavior: the model stays upright while
you inspect its sides and underside. Right/middle drag or Shift-left drag pans;
the wheel zooms. Native pole limits prevent accidental camera flips.
Camera math processes all ordered input samples before the batch's frame capture;
it does not trigger an extra render for each mouse event.
The Executable details module reads available version resources, architecture,
size and dates without running the selected application.
Folders and virtual archive folders share an expandable tree; native branches
load on expansion. Clearing selection collapses the preview and splitter without
disabling preview. Selecting another item restores its saved width.

Dragging archive entries between Pathweft panes submits their identities directly
to the shared transfer queue. It does not unpack the selection before starting
the drag. External Windows consumers can request extracted CF_HDROP content on
demand through the synchronous OLE data interface.

Internal preview modules are selected in Settings > Previews. The interactive F3D
viewer is opt-in; no standalone QuickLook/F3D application is needed. Drag rotates,
right/middle-drag pans and the wheel zooms. Arrows rotate, +/- zoom, Home resets,
and F fits the model. Animated scenes expose clip/playback/timeline controls.
The bundled readers select model formats; there is no application model-size
cap, and relative external resources stay beside their model. Reader-specific
limits still apply. Archive previews use an expandable metadata-only file tree.
About > Open settings folder opens the profile in Pathweft. Archive edit
capabilities depend on the actual container/variant. Unsupported/read-only
entries keep their filename readable and show a gray icon with a lock and reason.
See the source's docs/ARCHIVES.md and docs/PREVIEW-MODULES.md for exact limits.

To update an installed copy, close active windows/transfers/editor work first
and run the newer installer over the same directory. Automatic update waits for
the actual requesting process to exit. Nothing is force-killed by image name.
Uninstall restores registrations still owned by this installation and preserves
settings/history and other applications' registrations. If restoration fails,
resolve it in Settings > Windows before removing the executable.

The updater reports downloaded bytes, checksum verification and installation
phases in matching themed popups. Installation progress remains visible after
the app exits; closing that popup hides progress without cancelling replacement.
File percentages measure installer file work, not an estimated overall duration.
From 1.1.87 each release also publishes a light update, Pathweft-<version>-update.exe
(from 1.1.265 also Pathweft-<version>-update-older.exe for releases further back),
with only the files changed since the previous release. The updater uses it only
when the installed version is its base and every installed file is unchanged; it
checks that before downloading and the light update checks it again before
changing anything. Otherwise the full installer is used, and the update window
says why. To install by hand, use the full installer.
Video and animated 3D timeline clicks seek immediately during playback and while
paused; dragging and keyboard controls remain available.

For portable use, extract Pathweft/ to a writable directory and launch
Pathweft.exe. Settings live in Data/. Preserve Data/ when replacing the program
files. Disable folder/Win+E/startup integration before moving or deleting a
portable copy. A portable copy has its own application instance and profile.

Settings > Storage > Change location moves settings and runtime data to a chosen
empty non-system folder after the app exits, verifies it, updates the small
Roaming startup pointer and reopens Settings to the result. Finish transfers,
save/close editor tabs and release external archive working copies first.

Initially installed bulk data uses D:\AppData\Pathweft\<user SID>, separate from small
Roaming settings. Archive working copies, folder-size/preview caches and WebView2
runtime data belong there. A data-root.txt file in the settings folder can name
another absolute non-system data directory; unavailable storage is reported
without a system-drive fallback. Close consumers and verify content before
migrating existing data. Cancelled/failed drag exports are discarded
automatically. Copies made for the clipboard or a drag are released
automatically an hour after they were made, and opened files a day after their
last change, never while a program or a Pathweft tab holds them. Previews and
nested archives are released when closed or at exit; a nested archive whose
change could not be written back is kept until you release it in Archive working
copies. To keep an edited opened file, use Save As.

Pathweft binaries/installer are unsigned. Verify SHA256SUMS.txt against the
published assets. release-manifest.json identifies the source commit and each
packaged file. The normal release contains matching application/dependency
source archives and original notices. Pathweft's combined derived application
is GPL-3.0-or-later; dependencies retain their individual terms. You may replace
compatible shared libraries; no signature restriction prevents relinking.

Video and audio previews use bundled libmpv, FFmpeg and libplacebo from the
source-pinned VLC fork, with the isolated FriBidi 1.0.18 subtitle refresh. GPU playback uses D3D11 and gpu-next; media plays directly
in the preview without an installed player or Windows codec dependency. Side
previews begin paused; Space previews autoplay. Icon controls provide play/pause,
mute and seeking. Shader caches use the selected runtime data location.
Dolby Vision Profiles 5 and 8 are qualified for BT.709/sRGB SDR conversion using
the native metadata and the Nuvio fork's BT.2390 curve. Native Dolby Vision display
signaling and full Profile 7 FEL are not claimed. The corresponding-source asset
includes pinned media sources and build recipes; MPV/ contains original notices.

HTML previews display static HTML/CSS and local images/fonts, including resources
inside archives. JavaScript, online content and downloads are disabled. Switch
off HTML under Settings > Previews to see source text instead.
The existing Microsoft Edge WebView2 Runtime is required.

3D GLB/glTF timelines automatically trim held endings when stored curves can be
inspected. Right-click the timeline and uncheck **Trim idle tail** for its complete
original range. The model file is never rewritten.

Source builds also require Visual Studio C++ x86/x64 tools and Windows SDK
10.0.26100.0 for the small native Shell handler. The installed runtime does not
require Visual Studio or a separate Visual C++ redistributable.
