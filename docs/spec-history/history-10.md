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
