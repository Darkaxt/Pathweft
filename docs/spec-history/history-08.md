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

