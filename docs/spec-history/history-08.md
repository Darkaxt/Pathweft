### Npm cache cleanup correction (S44)

The installed 1.1.48 Cleanup review reports Npm's package cache, but Clean ends
at zero completed because Npm creates a diagnostic log under its cache root
during Pathweft's own recheck. The reviewed package cache has not changed.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Automatic Maintenance freshness and concise Cleanup details (S44)

The user's 2026-11-10 instruction supersedes the manual Refresh and generic
Analyze/re-analysis controls in MAINT-06 and MAINT-18. MAINT-06's automatic
initial review and protected-data boundaries remain; MAINT-18's fast cached
navigation remains. No refresh control is required for prior acceptance.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### UniGetUI package-manager Cleanup (S43)

The user's UniGetUI configuration lists WinGet, Scoop, Chocolatey, Npm, Pip,
Cargo, vcpkg, .NET Tool, PowerShell, PowerShell7, Installer and Bun as enabled.
Scoop remains governed by MAINT-14..17. User2026-11-09 selected reviewed
regenerable caches where a manager has no safe obsolete-version inventory.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Maintenance tab navigation (S42)

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Direct Maintenance actions (S40)

User2026-11-09 requires guidance when selecting an entry rather than a second
confirmation after an explicit action. This supersedes earlier inline action
confirmation requirements in MAINT-09 and prior Maintenance criteria.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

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

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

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

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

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

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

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

Requirement rows moved to [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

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

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md).

### Automatic Maintenance review and sortable tables (S34)

User refinements2026-11-08: entering Maintenance queues every Cleanup category
and updates its summary without row-by-row Analyze clicks. Every Maintenance
table must sort, particularly enabled/disabled state. The renewed administrator
toggle request activates the already specified S30 after this cohesive usability
stage; deliver S34 and S30 together in one release, not an intermediate release.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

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

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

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

Requirement rows moved to [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).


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

Requirement rows moved to [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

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

