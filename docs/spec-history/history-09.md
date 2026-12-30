### Reusable administrator access session (S30)

User refinement2026-11-08: a bottom application-toolbar toggle switches filesystem
browsing between standard and administrator access without reopening Pathweft.
One native UAC approval creates an app-owned elevated access session; existing
features needing elevation reuse that session while it remains alive. The main
browser stays unelevated. This is an access mode for the current signed-in user,
not a second Windows profile or a permission/ACL change.

Requirement rows moved to [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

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

Requirement rows moved to [`SPEC-MONITOR.md`](../SPEC-MONITOR.md).

Huashu design contract: the graph owns the available main-pane width and about
half the analysis height; a slim event rail above it and an overview below it
share one time scale. Existing Accent/Muted/StatCard resources, 10-DIP spacing,
32-DIP actions and virtualized tables remain. A selected moment has a vertical
cursor and a persistent textual summary; a selected interval has outlined handles
and a tinted band. Narrow layouts wrap compact controls; a finite-height scroll
area keeps the whole 180-DIP-minimum timeline and virtualized table reachable
when the available height cannot fit both. Keep time labels/hints within width.
No donor-specific window chrome, theme picker or maintenance navigation is added.

