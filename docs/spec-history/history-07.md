Requirement rows moved to [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md), [`SPEC-PREVIEW.md`](../SPEC-PREVIEW.md).


### Maintenance tweaks by goal with risk colours (S47a)

User direction 2026-11-12/13: expand Maintenance before S12, drawing on the
owner-listed open-source tweak projects, with dangerous settings colour coded.
S47 has three separately released parts: S47a tweaks by goal (this section),
S47b the Windows apps tab with Bulk Crap Uninstaller capabilities, and S47c a
read-only security check with opt-in hardening. Donor inventory, licences and the
proposed selection: [research/2026-11-13-s47-donor-inventory.md](research/2026-11-13-s47-donor-inventory.md).
MAINT-08..11 and MAINT-20..23 remain in force; nothing is applied automatically.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Windows apps with Bulk Crap Uninstaller capabilities (S47b)

User direction 2026-11-13: "Bulk Crap Uninstaller could be merged into the Windows
App tab and repurposed." The tab grows from a fixed list of 24 Store apps into an
inventory and uninstaller for what is actually installed. Capabilities follow Bulk
Crap Uninstaller (Apache-2.0, re-implemented; its GPL list control and online rating
service are not used). User feedback 2026-11-13 on the tweaks list also applies:
the larger list stays virtualized with smooth scrolling, and the details well can
be closed. MAINT-08..11 and MAINT-20..23 remain in force.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Security check and opt-in hardening (S47c)

Selection item 9 of the accepted donor inventory: a read-only posture check plus
a few hardening settings the user can turn on and restore individually. Security
hardening is its own objective, separate from debloat and performance. The check
never changes anything; hardening uses the existing journaled Windows tweaks.
MAINT-08..11, MAINT-20..23, MAINT-26..27, MAINT-30 and ACCESS-07 remain in force.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Startup administrator access and process activity recording (S46)

User direction 2026-11-11: request the shared administrator session when
Pathweft starts instead of when the Performance widgets load, and extend
performance data collection so Pathweft's MCP can replace the third-party
AppControl service for app execution history and associated resource usage.
The purpose is performance monitoring, not security: no hashes, signatures,
publishers, alerts or blocking. Program identity is the executable path only;
agentic build activity (thousands of short compiler processes) must stay cheap to
record and readable. Starting after sign-in is acceptable provided Pathweft
starts with priority, not through a registry Run value that Windows starts among
the last items. The user chose an elevated recorder started by Task Scheduler at
sign-in, approved once in Settings, so that no UAC prompt appears at sign-in.
This narrowly supersedes ACCESS-02's "no scheduled task" for that recorder task
only, and supersedes the S26 Performance view's own first permission request.

Revision 1.16 (implementation findings, same day): Windows' stop event already
carries lifetime CPU cycles, I/O and peak commit, so no per-process handle is held;
long-running programs are attributed by one system process snapshot every 30
seconds. The toggle lives in the Settings Startup card and is registered through
the already approved administrator session. User direction: the memory figure is a
target, not a hard limit; the aim is to keep Pathweft optimal at all times.

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md), [`SPEC-MONITOR.md`](../SPEC-MONITOR.md), [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

### Protected installation and packaged folder callers (S45)

The user's 2026-11-10 instruction to move the program to Program Files supersedes
the earlier per-user installation-location requirement for this correction. A
Codex packaged process sees the opted-in Folder/open DelegateExecute value but
cannot see Pathweft's per-user COM class; its Open in Explorer action fails with
"Class not registered". A diagnostic machine COM registration made that same
action open Playground in Pathweft, but was removed immediately when its target
DLL was found writable by Authenticated Users. The machine class is absent again.

Requirement rows moved to [`SPEC-CORE-REVISIONS.md`](../SPEC-CORE-REVISIONS.md), [`SPEC-PLATFORM.md`](../SPEC-PLATFORM.md).

