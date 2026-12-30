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


## Revision notes moved here with 1.256

Spec 1.237 adds NET-80 to NET-99 in [NETWORK-PARITY.md](../NETWORK-PARITY.md): network alerts, recording settings, filters and ranges, data plan, Protect modes and profiles, VirusTotal for start-up programs. Everything is off at first.

Spec 1.236 adds ARCS-01 to ARCS-08 in [ARCHIVE-SEARCH.md](../ARCHIVE-SEARCH.md): searching inside zip, 7z and rar archives, with IDX-22 to IDX-25 of the index service.

Spec 1.235 adds PROG-01 to PROG-11 in [DOWNLOADS-PROGRAMS.md](../DOWNLOADS-PROGRAMS.md): downloads for other programs and the list of allowed ones.

Spec 1.233 adds HOST-08 to HOST-11 in [DOWNLOADS-HOSTS.md](../DOWNLOADS-HOSTS.md): the sites of the shared file host scripts, and typed digits under HOST-05; and IS14 of the index service (index-service/SPEC.md): folders with growing files stay current.

Spec 1.232 adds NET-78 in [NETWORK-MONITOR.md](../NETWORK-MONITOR.md): the live network rate is the traffic of now.

Spec 1.231 adds GAME-01 to GAME-08 in [GAMES.md](../GAMES.md): game files in the preview, inside archives, and with their own icon in lists and tiles.

Spec 1.230 adds TUNE-01 to TUNE-06 in [TUNING.md](../TUNING.md): Windows power plans, plans by power mode, processor values and graphics overclocking in Performance. TUNE-07 (AMD processors) is a later stage.

Spec 1.228 adds KEY-01 to KEY-04, OSD-01 to OSD-04, GPU-01 to GPU-05, MODE-01 to MODE-04, MOVE-01 to MOVE-05 and TK-01 in [TOOLKIT.md](../TOOLKIT.md): special keys, macros, notices, the on-screen display, the graphics card, presets, refresh rate and brightness, Lenovo's own programs, import, backup and command line.

### Pathweft on other PCs (S241)

Spec 1.227 adds PC-01 to PC-29 in [OTHER-PCS.md](../OTHER-PCS.md): what Pathweft does on PCs that differ from the one it was written on.

### Settings in groups and the full downloader (S239)

Spec 1.226 adds SETTINGS-01 to SETTINGS-04 in [SETTINGS.md](../SETTINGS.md) (pages in groups, search, one place per setting; replaces the Services page of SERVICES-01 and SERVICES-05) and DL-18 to DL-29 in [DOWNLOADS.md](../DOWNLOADS.md) (every engine option, proxy, sign-ins, details, file choice, queue, schedule, folders by type, unpacking).

### Keyboard and device lighting (S236)

Spec 1.225 adds LN-12 and LN-14 to LN-17 in [LENOVO.md](../LENOVO.md): the per-key effects editor, screen colours, four-zone presets, lights with Windows' Dynamic Lighting on any PC, and their automation steps.
