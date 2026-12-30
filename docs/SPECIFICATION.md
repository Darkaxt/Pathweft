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

### Revision history

Finished stage narratives and earlier revision logs are archived verbatim in [`spec-history/README.md`](spec-history/README.md).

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

Each row specifies required behavior and its acceptance boundary. Cross-cutting criteria apply within the implementing stage and again at the packaged boundary.

Current product requirements are organized by area (every requirement ID and text is preserved verbatim in its area file):

| Area | File | Scope |
|---|---|---|
| Browsing, Identity, Visibility and Productivity Requirements | [`SPEC-BROWSING.md`](SPEC-BROWSING.md) | Core browsing, file visibility, productivity, and file workflow requirements. |
| Search and Content Indexing Requirements | [`SPEC-SEARCH-INDEX.md`](SPEC-SEARCH-INDEX.md) | File-name index search, Everything/Windows indexing, and selected-folder content indexing. |
| Preview Module Requirements | [`SPEC-PREVIEW.md`](SPEC-PREVIEW.md) | Internal and specialist preview modules, Office and Craft preview engines. |
| Archives and Transfer Requirements | [`SPEC-ARCHIVES-TRANSFERS.md`](SPEC-ARCHIVES-TRANSFERS.md) | Native archive browsing/editing, writable RAR, archive parity, and REA-driven transfers. |
| Pathweft Start Menu Requirements | [`SPEC-START-MENU.md`](SPEC-START-MENU.md) | Pathweft Start menu beside StartAllBack (S6). |
| Shell, Window, Performance and Integration Requirements | [`SPEC-SHELL-TOOLS.md`](SPEC-SHELL-TOOLS.md) | Taskbar, windows, disk analysis, context menus, Jump Lists, performance, UI quality, Tresorit, tray/quick controls. |
| PowerTools, Columns, Updates and Lifecycle Requirements | [`SPEC-POWERTOOLS-LIFECYCLE.md`](SPEC-POWERTOOLS-LIFECYCLE.md) | Integrated PowerToys file tools, details columns/hashes, light updates, undo/help, quick controls/refactoring, lifecycle. |
| Network Monitor Requirements | [`SPEC-NETWORK.md`](SPEC-NETWORK.md) | Network monitor, Protect, DNS, scanner and traffic analysis (S106). |
| Thermals and Cooler | [`THERMALS-COOLER.md`](THERMALS-COOLER.md) | Cooler control, curves, lights, sensors and recovery |
| Control D, Network and Services Requirements | [`SPEC-CONTROLD.md`](SPEC-CONTROLD.md) | Control D DNS, network additions, and services requirements (CTRLD-*, NET-*, SERVICES-*). |
| Core, Shell and Tooling Revision Requirements | [`SPEC-CORE-REVISIONS.md`](SPEC-CORE-REVISIONS.md) | Additional binding requirements across core browsing, drives, menus, StartAllBack, toolbar and tooling. |
| Maintenance Requirements | [`SPEC-MAINTENANCE.md`](SPEC-MAINTENANCE.md) | Maintenance, cleanup, packages, and system upkeep requirements (MAINT-*). |
| Maintenance Requirements (Part 2) | [`SPEC-MAINTENANCE-2.md`](SPEC-MAINTENANCE-2.md) | Continuation of Maintenance requirements (MAINT-*). |
| Performance Monitor and Activity Requirements | [`SPEC-MONITOR.md`](SPEC-MONITOR.md) | Performance monitoring, diagnostics, and activity requirements (MONITOR-*, ACTIVITY-*). |
| Windows Update, MCP, Accessibility and Platform Requirements | [`SPEC-PLATFORM.md`](SPEC-PLATFORM.md) | Windows Update, MCP tools, accessibility, adoption and delivery requirements (WU-*, MCP-*, ACCESS-*, ADOPT-*, AUDIT-*, OPUS-*, DELIVERY-*). |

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
