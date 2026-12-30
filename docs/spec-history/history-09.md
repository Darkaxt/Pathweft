### Reusable administrator access session (S30)

User refinement2026-11-08: a bottom application-toolbar toggle switches filesystem
browsing between standard and administrator access without reopening Pathweft.
One native UAC approval creates an app-owned elevated access session; existing
features needing elevation reuse that session while it remains alive. The main
browser stays unelevated. This is an access mode for the current signed-in user,
not a second Windows profile or a permission/ACL change.

| ID | Required behavior and acceptance |
| --- | --- |
| ACCESS-01 | Add a compact UAC shield immediately beside Show/Hide hidden files, using blue internal lines and a neutral outer outline matching the latest user reference and existing toolbar proportions. Expose Standard / Administrator browsing through active state, tooltip and accessible name. Initial mode is Standard; switching can be done without reopening or losing pane/tab/selection/scroll state. UAC denial leaves the previous mode and data intact. |
| ACCESS-02 | Authenticate and bind a narrowly scoped elevated helper to the exact Pathweft owner/session. One approved helper serves protected folder enumeration and existing privileged analysis/I/O requests; standard browsing stops issuing elevated enumeration requests but the approved helper can remain available until explicit End administrator session or full app exit. Stop traces when their ordinary visible scope ends. No scheduled task/service, credential storage, UAC setting changes, ACL changes or blanket privileged shell execution. Existing destructive-action confirmations and actual access failures remain explicit. |
| ACCESS-03 | Qualify real approved/denied/reused UAC lifecycle, standard/admin browsing of task-owned protected fixtures, privilege/mode indication, cancellation, owner exit/crash, non-owner rejection and unchanged standard drag/drop/profile identity. Bound idle cost and cleanly retire the elevated session. One normal independently/installed verified release after integrated acceptance. |

Design refinement2026-11-08: place the shield immediately beside Show/Hide
hidden files. Adapt the user-supplied `uac-shield.svg` silhouette: transparent
quarters, full cyan interior dividers and a neutral outer outline (white in dark
mode, dark in light mode, system foreground in high contrast). This latest
direction replaces the earlier monochrome-quarter rendering, not the session
behavior: Standard browsing leaves other privileged features' approved session
available. Active state, tooltip and accessibility distinguish browsing mode
from session availability. No blue/yellow bitmap or unrelated command recoloring.
The existing protected text-editor save must reuse this session too: retain its
explicit Save as administrator confirmation, hash-bound staged contents and
atomic destination replacement with original ACLs. Do not launch a privileged
shell command for saving, or acknowledge a save before replacement completes.
Windows' split-token model and authenticated IPC inform implementation:
https://learn.microsoft.com/windows/security/application-security/application-control/user-account-control/how-it-works
and https://learn.microsoft.com/windows/win32/ipc/named-pipe-security-and-access-rights.
S30 follows S29; it does not open a concurrent implementation stage.

### Interactive performance investigation (S29)

User reference2026-11-08: keep compact widgets; their expanded main-pane view
should provide graph-led investigation like the supplied SysOptimizer History
capture. Preserve Pathweft styling and existing recording/privacy boundaries.
Reuse and polish the donor's source implementation rather than rebuilding its
existing graph and interaction logic. Retain the selected original, exact pin and
license; adapt its data/theme/window bindings to Pathweft.

| ID | Required behavior and acceptance |
| --- | --- |
| MONITOR-14 | Expanded CPU/RAM/GPU/drive analysis provides a large time-labelled graph, grouped clickable event/spike markers, an overview with range selection, previous/next range and return-to-now controls. Hover shows the observed time/value; click locks a moment and shows contemporaneous recorded heavy apps. Selecting a range updates the summary/top-app facts for that interval. Keyboard access, explicit selection and empty/gapped/loading/error states are required. Compact cards retain their current layout. |
| MONITOR-15 | Derive markers from actual recording/counter/gap events and sampled threshold spikes; name their type, time and grouped count. Do not invent app launches, exact process lifetimes, cause, temperature or unrecorded metrics. Moment attribution must use a bounded neighbouring recorded sample and preserve PID/start/device identity; missing snapshots and historical drive/folder attribution remain explicit. Recording stays opt-in; no new collector, service, tracing scope, retention default or MCP activation. Reuse existing bounded history queries and display coverage/truncation. |
| MONITOR-16 | Verify real graph interactions -> moment/range queries -> linked tables -> reset/navigation/back to unchanged browser, including gaps, unavailable attribution, repeated selection, cancellation and shutdown. Render dark/light100/150%, narrow/wide with readable axes/markers, no clipping and existing theme/control tokens. Deliver one normal release with independent package checks and applicable installed readback. |
| MONITOR-22 | User direction 2026-11-13 (an emulator grew ~1 GB/min to 30 GB and exhausted RAM): RAM analysis derives a "Memory growth" event from the recorded heavy-app snapshots when one process identity gains at least 15% of installed memory (minimum 2 GB) over at least 8 minutes at 0.25 GB/min or more; working-set trims up to a quarter of the gain and stalls under 5 minutes stay in one interval and level periods before growth are excluded, so start-up bursts are not flagged. The row names the app, rate, duration and start/end working set. Spike markers sit at the observed peak and name the largest app there and, for RAM, the app that grew most since the spike began, marked as sampled and not proof of cause. Spike and growth markers use the theme caution colour; lifecycle and gap markers stay neutral. Selecting a spike or growth row investigates the apps at its peak. Computed at query time from existing history and the automatic recent snapshots; no new collection, notifications or MCP payload change. Verify a steady grower with a trim, a start-up burst, the installed-memory threshold, the unsaved recent-snapshot path, peak-placed attributed spikes and RAM-only growth events. |
| MONITOR-23 | Owner direction 2026-11-14 (issue #5; orphaned root-wide searches leaked ~1.5M handles each and crashed Explorer): handle counts live under RAM. Heavy-app samples (MONITOR-11) record each process's handle count, and also keep the top 15 handle holders; the system handle total and kernel paged/non-paged pool are recorded with the aggregate samples and shown in RAM details. RAM analysis derives a "Handle growth" event, one per process identity, when it reaches 250,000 handles or gains 100,000 within 5 minutes while still growing, with the caution presentation, RAM view only. The RAM table gains a sortable Handles column, hidden by default (unknown shows as —); no Handles column in the CPU table. Live CPU, RAM and GPU tables, app details and investigated moments mark a process whose parent has ended (a parent PID that is gone or now belongs to a later process). For a pinned process, Handle types reads a per-type count on demand only (types, never object names, bounded to a 256 MiB handle table) and Open drive I/O opens the drive card for the current folder's volume (not filtered to the process); End process acts only on an explicit confirmed click and rechecks PID and start time through the terminating handle, refusing a reused PID and Pathweft itself. MCP get_top_processes reports Handles and ParentEnded, get_events reports Handle growth; older history without these fields reads as unknown, not zero. Verify synthetic level/grower/stable cases, older-history compatibility, the column, and a real detached fixture holding handles for the parent-ended mark, type breakdown and identity-checked End process. |

Huashu design contract: the graph owns the available main-pane width and about
half the analysis height; a slim event rail above it and an overview below it
share one time scale. Existing Accent/Muted/StatCard resources, 10-DIP spacing,
32-DIP actions and virtualized tables remain. A selected moment has a vertical
cursor and a persistent textual summary; a selected interval has outlined handles
and a tinted band. Narrow layouts wrap compact controls; a finite-height scroll
area keeps the whole 180-DIP-minimum timeline and virtualized table reachable
when the available height cannot fit both. Keep time labels/hints within width.
No donor-specific window chrome, theme picker or maintenance navigation is added.

