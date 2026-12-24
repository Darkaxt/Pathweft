# Pathweft index service: plan and reconciliation ledger

Authorization: `already_authorized`. The owner asked for the service on 2026-11-18,
through the Pathweft thread's brief. The scope and location revision of the same
day (owner's setup only, inside the Pathweft repository on branch `index-service`)
is recorded in SPEC.md.

| Stage | Objective | Requirements | Verification evidence |
| --- | --- | --- | --- |
| IS1 source | Complete source: core (store, query, MFT parser, protocol), service (NTFS/USN, scans, pipe, security, status, install), client library + C ABI, CLI, self-test, unit tests | IDX-01..11, IDX-14 (source) | Source inspection; readiness record below |
| IS2 build | First compilation and unit tests through the Rust gate | IDX-05, IDX-06, IDX-08 (unit), all (compiles) | Gate workflow result, test output |
| IS3 disposable | Elevated self-test on a disposable VHDX via the admin broker | IDX-02, IDX-04, IDX-06, IDX-07, IDX-14 | Self-test JSON report; VHDX removed |
| IS4 install + measure | Install through the broker; live status, parity, churn latency, memory | IDX-01, IDX-02, IDX-03, IDX-08, IDX-09, IDX-10, IDX-12 | MEASUREMENTS.md |
| IS5 integration | Integration note; message to the Pathweft thread | IDX-13 | INTEGRATION.md, message sent |
| IS6 folder changes | Follow folder roots with change notifications while running (owner request 2026-11-18) | IDX-03 (live changes) | Unit tests; console-mode test on a local folder root; installed service log on the real roots |
| IS7 adaptive checks | Per-folder adaptive re-listing, 15 min to 6 h, replacing the fixed full rescan (owner request 2026-11-18) | IDX-03 (scheduled checks) | Unit tests; console-mode test with a short schedule; installed service log (schedule summary, changes found by a scheduled check on the share) |
| IS8 query additions | `dm:`/`dc:` date filters and `parent:` (Pathweft thread request 2026-11-19, to replace Everything completely) | IDX-05 (dates, parent) | Unit tests; installed service queries |
| IS10 content index | S19 part b, owner decisions 2026-11-19: service-owned terms store beside the file index on C:, content scopes, change tracking from the name index, worker ops, `content:` with read-access filtering, reference worker in `pwindex` | IDX-15..19 | Unit tests and release build through the gate; console-instance end-to-end with the reference worker; installed service after Pathweft's release |
| IS11 memory reclaim | Owner direction 2026-12-13: reuse dead NTFS record slots, compact names sooner and trim the compacted arena, report the memory breakdown in `status` | IDX-10 (bounded while running) | Unit tests and release build through the gate; installed service breakdown and log after Pathweft's release |
| IS12 QA remainder | Owner direction 2026-12-13 ("if it can be improved, not doing it, is the problem"): every Gemini QA finding not fixed in IS11, each verified against the code first | IDX-02..08, IDX-10, IDX-15..19 | Unit tests and release build through the gate; installed service after Pathweft's release |
| IS13 name garbage in status | Owner direction 2026-12-13 ("if it can be improved, not doing it, is the problem"); found by the IS11 part-2 check: names freed from the shared part are not observable | IDX-10 (bounded while running, observable) | Unit tests and release build through the gate; installed `status` after Pathweft's release |
| IS14 growing files | Pathweft thread request 2026-12-24: a followed folder's size stays behind while a file in it grows | IDX-03 (growing files) | Unit tests and release build through the gate; private console instance on a folder with growing files; installed service after Pathweft's release |
| IS9 install layout | S19 part (a), owner decision 2026-11-19: run in place from `Program Files\Pathweft\services\file_index`, data in `ProgramData\Pathweft\services\file_index`, migrate the old layout, add `stop` | IDX-01 | Unit tests and release build through the gate; the installed upgrade by Pathweft 1.1.83 setup (`sc qc`, `status`, folder roots kept, no `PathweftIndex` folders left) |

## Ledger

| Stage | State | Blockers | Tracked deferrals | Evidence |
| --- | --- | --- | --- | --- |
| IS1 | COMPLETE (source) | – | – | Readiness record below |
| IS2 | COMPLETE | – | – | IS2 record below |
| IS3 | COMPLETE | – | – | IS3 record below |
| IS4 | COMPLETE | – (IDX-10 footprint accepted by the owner 2026-11-18) | – | IS4 record below; `MEASUREMENTS.md` |
| IS5 | COMPLETE | – | – | `INTEGRATION.md`; message sent to the Pathweft thread 2026-11-18 |
| IS6 | COMPLETE | – | – | IS6 record below |
| IS7 | COMPLETE | – | – | IS7 record below |
| IS8 | COMPLETE | – | – | IS8 record below |
| FIX1 | COMPLETE | – | – | FIX1 record below |
| IS9 | COMPLETE | – | – | IS9 record below |
| IS10 | COMPLETE | – | – | IS10 record below; installed via Pathweft 1.1.84 |
| IS11 | COMPLETE | – | – | IS11 record below; installed via Pathweft 1.1.215, memory over time checked 2026-12-14 on 1.1.216 |
| IS12 | COMPLETE | – | – | IS12 record below; installed via Pathweft 1.1.216, checked 2026-12-14 |
| IS13 | COMPLETE | – | – | IS13 record below; released in Pathweft 1.1.221, checked installed 2026-12-23 on the 1.1.263 service build |
| IS14 | ACTIVE: verified before release, awaiting the Pathweft audit and release | Installed check after the release | – | IS14 record below |

## IS1 readiness record (2026-11-18)

Source ready for validation; nothing has been compiled or run yet, so
correctness is unknown.

- Core library `native/pathweft-index/src`: `store.rs` (40-byte records, name
  arena, incremental folder sizes, orphan drop, compaction), `query.rs`
  (IDX-05 language, chunked parallel query with top-k, visibility via the
  `Access` oracle, folder sizes with restricted-directory cache), `mft.rs`
  (fixups, FILE records, runs, attribute lists, USN V2 buffers),
  `protocol.rs` (framing, JSON types), `ffi.rs`, `client.rs`, `capi.rs`
  (`pwi_request`/`pwi_free`). Unit tests in store/query/mft/protocol.
- Service `src/bin/pathweft-indexd/`: `ntfs.rs` (IDX-02 MFT read, USN follow,
  re-read on reset, offline retry, discovery), `scan.rs` (IDX-03 background,
  impersonated, swap on finish), `pipe.rs` (IDX-07 pipe, IDX-04 snapshot
  queries, status IDX-09), `security.rs` (IDX-08 AccessCheck rule and caches,
  pipe DACL), `service.rs` (SCM), `install.rs` (IDX-01), `selftest.rs`
  (IDX-14), `config.rs`, `log.rs`, `state.rs`.
- CLI `src/bin/pwindex.rs` (IDX-09 commands, IDX-12 comparison helpers).
- `scripts/selftest-vhd.ps1` (IDX-14 disposable VHDX wrapper), `PROTOCOL.md`.
- Platform guard: service and CLI are Windows-only (`cfg(windows)`); the core
  modules are platform independent.
- Validation scope: `cargo test` and `cargo build --release` through the Rust
  gate (IS2); then IS3 self-test through the administrator broker.

## IS2 record (2026-11-18)

Rust gate ticket `9dbb5ac8a13bcb74868b9889f715191b`:

- Attempt 1 (`cargo test`, workflow `22a9e301`): failed to compile the
  daemon, E0659 `warn` macro ambiguous with the built-in attribute. Renamed
  to `warning` (6e73143).
- Attempt 3 (workflow `6fa341b8`): all targets compiled; 2 of 17 tests failed.
  Regex terms containing escape backslashes were matched against the full
  path. Regex terms now use the path only with `path:` or an escaped `\`
  (e925788).
- Attempt 5 (workflow `edce8bf0`): 1 of 17 failed; the test expected
  `^n.*e\.exe$` to match `notepad.exe`, a wrong expectation (228dbd9).
- Attempt 7 (workflow `6af2ad6f`): `cargo test` exit 0, 17/17 library tests
  pass; daemon and CLI test harnesses compile (no tests of their own).
- Attempt 8 (workflow `3a45a4ac`): `cargo build --release` exit 0, no
  warnings; tree exit verified. Outputs: `pathweft-indexd.exe` 2,522,112 B,
  `pwindex.exe` 558,080 B, `pathweft_index.dll` 171,520 B.

Unit tests cover the store, query language, MFT parsing and protocol only;
the service's volume, journal, pipe and security paths are first exercised
by the IS3 self-test.

## IS3 record (2026-11-18)

Admin ticket 1 timed out without launching; ticket 5 failed in the wrapper
(Windows PowerShell turned the daemon's first stderr line into a terminating
error; fixed in 2dc545a). Ticket 6 ran `scripts/selftest-vhd.ps1` elevated on a
1 GB VHDX mounted as W: (binary from 228dbd9). All 8 checks passed:

| Check | Result |
| --- | --- |
| load | ready in 2 ms, 14 items, journal read |
| query-after-load | `W:\pwtest\a\alpha.txt` size 100 |
| churn-within-2s | create, rename, move, resize, delete visible after 217 ms |
| folder-sizes | recursive sizes correct; missing folder unknown |
| visibility | entry of an unlistable folder hidden, the folder itself listed |
| bulk-churn | 5000 files; 2063 queries during churn, p50 0 ms, p95 1 ms, max 3 ms |
| forced-reread | re-read in 5 ms; queries answered during and after |
| status-round-trip | status over the pipe, private 4.7 MB |

The VHDX was detached and deleted (`vhdx removed: True`). Limitation: the
visibility check ran with an elevated token; AccessCheck ignores privileges,
so the per-caller rule was still exercised.

## IS4 record (2026-11-18)

Admin ticket 7 installed the service (LocalSystem, automatic start). First
load of C:, D:, E:, G: (11.9 M items) took about 10.4 s in parallel. Service
private memory was 1,132 MB against Everything's working set of 1,127 MB, so
IDX-10 (private at most half of Everything's working set) failed. Cause: record
slots were indexed by MFT record number and sized to the MFT's record count,
about 1.6 slots per live entry. Fix c691a3d keeps records dense behind a key
map, shares repeated names while building and logs a breakdown on install.
Rust gate ticket `1660ee7c9c1130f205f149952f562bbb` (renews the closed
`9dbb5ac8`): attempt 1 `cargo test` 18/18 pass (workflow `a8899256`), attempt 2
release build exit 0, no warnings (workflow `b1d514d0`). The first reinstall
request returned `approval_timeout` (not launched).

Continued (same day):

- c691a3d installed (admin ticket after one `approval_timeout`): 1,014 MB
  private. The service log showed the stores at about 660 MB; the rest was
  vectors doubling on the first USN change after `shrink()` trimmed them.
- 60ac4b6 + db23e27 (ticket `521ccdac`, attempt 1 failed with E0502; corrected
  attempt 3 `cargo test` 19/19, attempt 4 release build): vectors grow by about
  1/64. Installed: 677 MB private, unchanged after 60 s of churn. IDX-10 still
  missed by 112 MB (half of Everything's 1,131 MB working set is 565 MB).
- Owner (2026-11-18): opt in every drive on this laptop, T: included ("I want
  support for everything in my laptop. I don't find much risk in knowing the
  file paths of my files"). H:, J:, T: and a network share were
  added as folder roots (directory listing only).
- Owner revision of IDX-08 (2026-11-18): "Just return a visibility flag so we
  can decide in the client to filter them out or not. But features like the
  disk analyzer should always run with admin view". A machine-wide switch
  committed just before (e7aad12) was reverted in d5d9fc7, which returns every
  hit with `visible`, adds `visible_only` and makes folder sizes the
  administrator view. Ticket `c7328f39` (renews `521ccdac`): `cargo test` 19/19,
  release build exit 0 with one unused-import warning, removed in a3bac6c
  without a rebuild. Installed from d5d9fc7.
- Self-test of d5d9fc7 (admin, disposable VHDX, removed): 8/8 pass; the hidden
  entry is returned with `visible=false`, dropped by `visible_only`, and counted
  in the folder size (43,334 vs 38,334 bytes).
- Measurements: `MEASUREMENTS.md`. During the churn test Everything timed out on
  5 of 9 queries, then stayed busy and unresponsive (no answer within 10 s) for
  the rest of the session, so parity was not re-run on the final build.
- Observed, not changed: the installed service picked up the self-test's W:
  volume and keeps it `offline` until restart, logging a memory line every 15 s
  retry; folder-root rescans after the restart took 6–8× longer than the first
  scans, cause not established.

## IS6 record (2026-11-18)

Owner: folder-root rescans after a restart may stay delayed, "as long as we can
monitor updates while running". Folder modified times were checked first and are
not a usable change signal: on H: `Roms\Nintendo - Switch 2` (2026-11-16 01:02)
is newer than `Roms` (00:03), so changes do not propagate upwards, and every T:
folder reports 1970/1980.

Source: `watch.rs` (watcher thread per root, `ReadDirectoryChangesW` with a 64 KB
buffer, overflow -> rescan, failure -> rescans only; `reconcile` re-lists the
folders containing changed paths and applies additions, removals with their
subtrees, updates and new subtrees), `scan.rs` (shared `list_dir`/`walk`; the
watcher starts before the scan, its changes are applied after it and then as they
arrive). A passive 2-minute probe started watchers on H:, J:, T: and the share
without error but saw no events, so delivery on those drives is not yet observed.

Validation: ticket `134347a3` (renews `c7328f39`). Attempt 1 `cargo test`: 24/24
(5 new `watch::` tests: adds/removals/updates/renames match a rescan, subtree
removal, no-op listing, case-only rename, notification parsing), no warnings.
Attempt 2 release build exit 0, no warnings. Console-mode end-to-end test on a
local folder root (`pathweft-indexd console`, private pipe, no NTFS volumes):
9/9 pass. Created, modified, renamed and deleted files; a folder renamed with
content; a folder moved in with nested content; a folder deleted with its
subtree. All appeared in queries without a rescan; batches were applied about
1.3 s after the changes, and the folder size matched the remaining files.
Installed through the admin broker (exit 0); the installed service logged
"watching for changes" for H:, J:, T: and the share at start-up.
After the install (service restart 22:04 UTC) the first scans finished while
watching: H: 386,708 entries in 163 s, T: 174,700 in 122 s, J: 7, the share
30,204 in 1,098 s (one folder could not be listed). With every root loaded the
service used 713 MB private; the self-test's W: entry was gone.
From the end of the scans to 22:36 UTC no change batch, overflow or watcher
error was logged for any folder root, so delivery of notifications from Google
Drive, Tresorit and the SMB share is still not observed. Resolution condition:
a "changes in" line for that root in `service.log` after a file is saved or
renamed there. Until then those roots are covered at least by the periodic
rescans.
Owner test, 2026-11-18 23:11 UTC: renamed `H:\My Drive\Roms\Nintendo - Switch 2\Pokopia.nup`
to `[0400A3A01EE4C000] Pokopia.nup`. The service logged "H:: 2 changes in 1 folders
(1 added, 1 removed, 0 updated) in 167 ms" and the query returned the new path
only, so Google Drive (H:) delivery is observed. T: and the share remain
unobserved; they keep the periodic-rescan fallback.
Canary test (owner's suggestion, 2026-11-18 23:14 UTC): a small file was created,
renamed and deleted in `T:\`, `T:\Documents`, the share root and `Staging` on the
share. Every step appeared in queries within 1-2 s, and each was logged as a
change batch; no canary file remained. T: and the share therefore deliver
notifications for changes made through them.

Gap found on the share: `.music-lifecycle-recovery\.music-lifecycle-state-checkpoint`
was rewritten at 22:45:04 UTC (178,195 bytes), after the scan, but no batch was
logged and the index still holds 178,192 bytes. That file is written by a process
on the server itself, not over SMB; Samba apparently does not forward those
changes to a subtree watch. Such changes are picked up only by the periodic
rescan (every 360 minutes). Not changed; a shorter `rescan_minutes` for the share
is the owner's choice.

## IS7 record (2026-11-18)

Owner: instead of fixed rescans, "make it learn how often a branch is updated and
refresh that path ... by a minimum of 15 minutes and a maximun of 6 hours".
Source: `sched.rs` (per-folder schedule: interval = half the time since the last
observed change, clamped to 15 min .. `rescan_minutes`; seeded from believable
folder modified times; first checks spread over the second half of the
interval), `watch.rs` (`relist` re-lists folders by key and reports, per folder,
whether it changed, plus new, missing, unlistable and touched subfolders),
`scan.rs` (worker loop: notifications first, then due folders in batches of
256; a full rescan only at start-up, on `rescan` and after an overflow; hourly
summary in the log). Changes found by notifications also mark their folder as
recently changed.

Build and install (Rust gate ticket 8de04be8, renewing 134347a3): attempt 1
(workflow 2758f16f) failed two watch tests because `relist` could not build the
root folder's path (`full_path` does not resolve the root record); correction 1
uses the store name for the root. Attempt 3: `cargo test` 30/30. Attempt 4: the
release build passed but installing failed with a sharing violation (os error
32): the service reports SERVICE_STOPPED before its process has exited while it
frees about 700 MB; correction 2 makes `install` wait for that process
(QueryServiceStatusEx + OpenProcess SYNCHRONIZE) (5c6ed7c). Attempts 5 and 6:
release build and `cargo test` 30/30 (19 lib + 11 daemon), no warnings. Installed
through the admin broker (exit 0: "stopping the running service… installed
binaries… service running"); service started 2026-11-18T23:38:04Z. Schedules
after the first scans: J: 7 folders (0 at least hourly), T: 17,766 (0), H: 86,821
(2).

Real-share evidence (IS8 build, same scheduling code): after the restart the
share scanned 30,381 entries in 1,131 s and scheduled 5,131 folders (35 checked
at least hourly). At 2026-11-19T00:25:54Z scheduled checks found changes that no
notification had reported: "91 changes in 1 folders (11 added, 78 removed, 2
updated) ... (found by a scheduled check)" and "21 changes in 2 folders ...
(found by a scheduled check)". This closes the IS6 gap for changes made on the
share's server itself (now caught within 15 minutes for active folders).

## IS8 record (2026-11-19)

The Pathweft thread asked for `dm:`/`dc:` (today, yesterday, thisweek, lastweek,
thismonth, YYYY-MM-DD, ranges, `>`/`<`) and `parent:<folder>` (direct children
only) so the next Pathweft release can replace Everything completely; `dupe:`
and similar may stay refused. Source: `query.rs` (`Node::Date` with UTC FILETIME
bounds of local midnights, `Node::Parent` resolved like path terms to
`Node::Children`, date parser with an injected "today"; also `lastmonth`,
`thisyear`, `lastyear`, `YYYY`, `YYYY-MM`, `>=`, `<=`, `=` and the long forms
`datemodified:`/`datecreated:`), `ffi.rs` (GetLocalTime,
TzSpecificLocalTimeToSystemTime, SystemTimeToFileTime). Weeks start on Monday;
unknown times never match. Docs: SPEC IDX-05, PROTOCOL, INTEGRATION (also the
install and private-instance facts the Pathweft thread asked about).

Build (Rust gate ticket 0677b660, renewing 8de04be8): attempt 1 (workflow
6e87949d) failed 1 of 22 lib tests: `<dc:2024 | dm:2026-11-19>` read the
group-closing `>` into the date. Correction 1: comparison arguments (`dm:`,
`dc:`, `size:`) take only leading `<`/`>`/`=` characters, then a group-safe
term; new grouped `size:` test. Attempt 3: `cargo test` 33/33 (22 lib + 11
daemon), no warnings; attempt 4: release build, no warnings. Installed through
the admin broker (exit 0). Live checks on the installed service: `dm:today file:`
143 hits in 22 ms, `dc:thisweek ext:rs` 509, `dm:2026-11-18..yesterday *.md`
641, `parent:"D:\Projects\Pathweft-index\docs\index-service"` 5 direct
children, `folder: parent:D:\` 33, `dupe:` refused with the supported list.
Commit ef3f204; merged by the Pathweft thread (2c82aee) for 1.1.80.

## FIX1 record (2026-11-19): folder sizes of new NTFS folders

Reported by the Pathweft thread (blocking 1.1.80; IDX-06): folders created at
01:11 under `D:\Temp\pathweft-s13-s9-s11\...` reported 17,259 / 17,704 / 346,771
bytes for contents of 579 / 0 / 579 bytes, stable for 20 minutes; file sizes were
right. Cause (`store.rs` `set_index`): deleting a record marked it dead but kept
its `size`; when NTFS reused the record number for a new folder, the folder kept
that size as if its children had contributed it, and added it to every
ancestor. D:\Temp's create/delete churn reuses record numbers constantly. Fix: a
deleted file record's size is reset to 0, so a dead record holds only what live
children still contribute (a dead folder's children subtract their sizes when
they are deleted). Regression test `reused_records_do_not_inherit_old_sizes`.
A restart (install) reloads the MFT, which clears sizes already corrupted.

Verification:
- Gate ticket 005fbec6: tests 34/34 (workflow 4f5009e4), release build with 0
  warnings (c22ef6b3).
- Install: Pathweft merged it as ed56333. Its setup installed the bundled
  service (binaries dated 2026-11-19 14:29 local).
- Live check at about 21:45Z, service up 6.6 h:
  - In `D:\Temp\pwfix1-verify`, three rounds each created and deleted 200
    files, then created `rN\empty` and `rN\sub\a.bin` (579 bytes).
  - `pwindex sizes` gave root 1737, r1 579, each `empty` 0, and r3\sub 579.
    These equal `du -sb` (1737).
  - The folder was removed afterwards.
- Limit: these rounds should make NTFS reuse record numbers, but reuse was not
  confirmed. The release binary could not be hash-compared because the build
  output was already gone.

## IS9 record (2026-11-19): install layout (S19 part a)

The owner decided, relayed and confirmed in this thread:

> S19 should move the installer and its dependencies inside
> "C:\Program Files\Pathweft\index\" or better yet
> "C:\Program Files\Pathweft\services\file_index\" in case I add more features in
> the future.

Until now, Pathweft's setup shipped the service in `{app}\index` and `install`
copied it to `%ProgramFiles%\PathweftIndex`. That left two identical copies
(SHA-256 1a9036f2… for both on this machine).

Source changes (`install.rs`, `config.rs`, `main.rs`, `ffi.rs`):
- `install` registers the running executable in place. It must be under
  `%ProgramFiles%`, because a LocalSystem service must not run from a
  user-writable folder.
- `install` re-points an existing registration with `ChangeServiceConfigW`.
- It moves `config.json` and `service.log` from `%ProgramData%\PathweftIndex`
  to `%ProgramData%\Pathweft\services\file_index`, then removes the old
  folder. If a config already exists at the new location, that config wins.
- It removes `%ProgramFiles%\PathweftIndex` after the service is running.
- New `stop` subcommand.
- `uninstall` no longer deletes its own folder, because setup owns those files.
  `--purge` removes the old and new data folders.
- Service name and pipe are unchanged.

Pathweft side (its thread): `Pathweft.iss` (files to
`{app}\services\file_index`, PrepareToInstall `stop`, install, UninstallRun),
`IndexServiceSetup`, verification, PackagedChecks and build.ps1.

Consumer to update when 1.1.83 installs: the everything-search skill's fixed
path `C:\Program Files\PathweftIndex\pwindex.exe`.

Known limit: a non-administrator could create the new ProgramData folder
before the first install. The leaf folder gets the protected descriptor only
when `install` creates it. This matches the old layout's behaviour and is
accepted on the owner's single-user setup.

Gate (ticket cd5fe818, renewing 005fbec6): cargo test 36/36 (workflow
dbe801a3), release build 0 warnings (46722777). Release SHA-256:
pathweft-indexd.exe 963fda5e…c109, pwindex.exe 7a962c84…a5ae,
pathweft_index.dll 3bc7b07c…2112. Still to verify: the installed upgrade from
1.1.82 through Pathweft 1.1.83 setup.

Installed (2026-11-20): the owner upgraded Pathweft 1.1.82 to 1.1.83 (tag
v1.1.83 = 6b62885, which merges 2e46d75). The Pathweft thread reported the
result, and this thread checked it independently:
- `sc qc PathweftIndex`: AUTO_START, binary
  `"C:\Program Files\Pathweft\services\file_index\pathweft-indexd.exe" service`.
- `pwindex status` from the new folder answers (protocol 1). The stores are
  loading and becoming ready.
- `C:\Program Files\PathweftIndex` and `C:\ProgramData\PathweftIndex` are gone.
- `C:\ProgramData\Pathweft\services\file_index` holds config.json and
  service.log.
- The everything-search skill copies (the Claude plugin cache, the marketplace
  and Codex) now point at the new pwindex path. A skill query answered from
  the pathweft-index backend.

## IS10 record (content index, S19 part b)

Specified in SPEC IDX-15..19 and PROTOCOL version 2. The design was agreed with
the Pathweft thread on 2026-11-19/20:
- its schema;
- states 0-5;
- staged publish;
- global scopes;
- SYSTEM/Administrators-only store ACL;
- read-access filtering;
- no terms or snippets in replies.

Change from what was offered: no NTFS file-reference column. The name index does
not keep the reverse key map, so moves use the extension/size/modified
heuristic on all stores.

Source ready for validation (2026-11-20), not yet compiled or tested:
- `src/protocol.rs`: protocol 2, the content ops and types,
  `QueryRequest.locations`, `Hit.locations`.
- `src/query.rs`: the `Content` trait, `content:` terms, the read-access filter
  for content queries, `subtree_files`.
- `src/bin/pathweft-indexd/content.rs`: the SQLite/FTS5 store (rusqlite,
  bundled), the scope rules, reconcile, the worker ops, the protected folder and
  the reconcile thread.
- `state.rs`, `service.rs`, `main.rs`, `pipe.rs`: the store opens in
  `ProgramData\Pathweft\services\file_index\content` for the service and only
  with `--content-dir` for a console instance; the pipe serves the ops.
- `src/bin/pwindex.rs`: `content ...` commands, `query --locations N` and the
  reference plain-text worker `content work`.
- Checks to run through the Rust gate: `cargo test`, `cargo build --release`,
  then an end-to-end console-instance test (scope, work, query, change, move,
  delete, remove) on a scratch folder.

Validation (2026-11-20), Rust gate ticket f8e5e6a3 (renews cd5fe818):
- First `cargo test` (workflow 9f180326) did not compile: `prepare_cached`
  needs rusqlite's cache feature. Corrected in a70b026.
- `cargo test` passed 48/48 (workflow c32d80d3) and the release build had 0
  warnings (4d4aa5c3).
- End-to-end on a private console instance (pipe pwis10, `--volumes ""`,
  `--content-dir` under E:\Temp; `E:\Temp\pwindex-is10\e2e.py`): 27/28.
  Content did not answer right after a restart: the startup reconcile marked
  the files unavailable while the folder root waited for its user, and the
  next reconcile was 60 s away. A first fix (quick retry only while
  "loading", e4b8a06) missed the waiting-for-user state; it failed the same
  way (release 401b2fa3). Fixed in ef02295: the loop reconciles within 2 s of
  any store becoming ready.
- Final: `cargo test` 48/48 (8e9e7d42), release 0 warnings (8740e040), end
  to end 28/28: scope add and covered scope, reconcile, the reference worker
  (4 indexed, 1 unsupported), content: word, prefix, phrase, negation and
  ext: combination, locations, change → stale with old terms answering →
  re-read, move kept without re-read, delete purged, content_state (direct
  files), restart persistence, scope remove purge.
- Not yet verified: integration with Pathweft's worker (S19b) against a console
  instance; the protected store folder and the reconcile under the installed
  service (needs a Pathweft release; no mutation of the installed service from
  here). IS10 stays ACTIVE until the Pathweft integration passes.
- Pathweft integration (2026-11-20, reported by the Pathweft thread, Pathweft
  c817c93): its S19b worker against a private console instance built from
  ef02295 passed 18/18 with no protocol mismatch. Results: txt, jsonl, docx
  (WordCraft) and PDF current, png unsupported; content: word, prefix (PDF page
  location), phrase and ext:; edit re-queued and found after 42 s (next
  minute reconcile); status/state in Settings; scope remove. Pathweft takes
  index-service 5980b69 into release 1.1.84.
- Remaining for IS10 COMPLETE: after 1.1.84 is installed, a read-only check of
  the installed service (protocol 2, the protected content folder and its ACL,
  content_status).

Installed (2026-11-20): the owner upgraded to Pathweft 1.1.84 (tag v1.1.84 =
31bfba4, merging index-service 5980b69 as f0d777e). The Pathweft thread
reported it; this thread checked it read-only:
- `pwindex status`: pathweft-indexd 0.1.0, protocol 2.
- `pwindex content status`: store 0.1 MB, waiting 0, no scopes yet. No content
  ops were sent to the installed service.
- A standard user is refused access to
  `C:\ProgramData\Pathweft\services\file_index\content`. `icacls` through the
  admin broker (approved by the owner) shows only `NT AUTHORITY\SYSTEM:(OI)(CI)(F)`
  and `BUILTIN\Administrators:(OI)(CI)(F)`, with no inherited entries.

Reconciliation against SPEC IDX-15..19: scopes (unit tests, e2e), change
tracking including unavailable stores and restart (unit tests, e2e after the
ef02295 fix), worker protocol (unit tests, e2e, Pathweft's 18/18), content
queries with the read-access rule (unit tests, e2e), the protected store on C:
(installed check). Blockers 0, tracked deferrals 0. Stage-closure assessment:
the store and its rules live in one module (`content.rs`) with one state owner;
no material design debt found. IS10 COMPLETE.
## IDX-03 record (2026-11-24): administrator view keeps folder roots (1.1.95)

- Owner, after installing 1.1.94: switching to administrator view broke the
  indexing status. The elevated client's token replaced the owner's scan token,
  and that logon session has none of the user's drive mappings (service log:
  "cannot list" error 3 on T:, H:, J:).
- Fixed in 1aee118: scan tokens are standard only; visibility cached per SID,
  elevation and security ID. Rust gate: library 28 and service binary 23
  passed, 0 failed (ticket daa39fa5).
- scripts/Test-ElevatedClient.ps1 (subst Q:, elevated side via the
  administrator broker, private console instances): 1.1.94 binary fails with
  "cannot list Q:: error 3", 1.1.95 binary passes.
- Pending: the owner's installed service keeps T:/H:/J: ready after switching
  to administrator view.


## IS11 record (2026-12-13): memory reclaim

Why: the installed service (Pathweft 1.1.84, up 3.3 days) used 982 MB
private. C: took 408 MB for 5.53 M items against 317 MB for 5.63 M right after
a load (MEASUREMENTS.md). Reading the code: deleted records kept their slots
(NTFS reuses record numbers, so `recs` grows towards the MFT's size), names
replaced after the load were appended without sharing, and the arena was
compacted only past 1/3 garbage, into a buffer sized for the unshared length.
The installed build cannot show the split (status reported one total), so this
cause is inferred, not measured.

Source:
- `store.rs`: a free list of internal indices; `slot` reuses one for a new key.
  `reclaim_plan` (read lock) lists dead records no live record has as parent,
  with their keys; `apply_reclaim` (write lock, same writer) clears the key,
  empties the record and frees the slot. Triggered when dead slots grew by
  64 K or 1/64 of the records since the last reclaim. Dead folders that live
  records still hang below are kept (their sizes still carry those children).
  Names are compacted past 4 MB and 1/8 of the arena; the compacted arena is
  trimmed to its length.
- `ntfs.rs`: `compact` runs reclaim, then name compaction, when the journal is
  idle, and logs both. Folder roots keep key = index (watch and schedule
  depend on it), so they get name compaction only.
- `protocol.rs`, `pipe.rs`, `pwindex.rs`: `status` adds an optional `memory`
  object per store (`records_bytes`, `names_bytes`, `key_map_bytes`,
  `dead_slots`, `free_slots`, `unused_name_bytes`; protocol stays 2);
  `pwindex status` prints it when present.
- `security.rs` (found while tracing index holders): an unknown security ID
  was resolved on the folder at the query's index without checking that the
  record still had that ID, so a changed or reused record could store a
  verdict for the wrong ID. The verdict is now kept only when the record's
  security ID still matches; otherwise the caller is treated as denied for
  that request (the conservative existing fallback).
- Unit tests: churn reuses slots with sizes and paths intact; a dead folder
  with live children is kept until they go; a reused slot starts clean and an
  old record number comes back as a new record; compaction shares equal names
  and trims the arena.

- Rebased onto Pathweft 54cb05c (2026-12-13): the free list and reclaim also
  clear the slot's content kind, newest change and counts; `shrink` also trims
  `newest` (requested by the Pathweft thread).

QA review (Gemini thread "Pathweft Index QA", reports of 2026-12-13 against the
earlier base and against 54cb05c; findings checked against the code here):
- Page build re-checks each record against the query (and readability with
  content or kind terms): a record replaced between the scan and the page
  (deleted, number or slot reused) is left out instead of showing another
  file.
- `regex: true` with a multibyte query shorter than six bytes panicked
  (`q[..6]`), and the connection's slot was never given back, so 16 such
  requests refused every client. Fixed the slice; connections now release
  their slot in a Drop guard and a panicking request closes only its own
  connection.
- `offset` above 1,000,000 is refused; `count: 0` no longer builds a heap of
  `offset` entries. `size:<0` no longer matches empty files.
- USN apply removed every changed record without a path to the root at once.
  A folder moved into a folder created in a later journal buffer was removed
  with its whole subtree (its children get no journal entry). Such records
  now get 30 s to become attached before they are removed. (The QA's live
  count of 58,150 unreachable D: records was a timing artifact of its own
  check; the code path is still wrong, so it is fixed.)
- The volume is opened again for every re-read, so a grown MFT is read whole.
- `apply_batch` detaches moved records first as well: a file moved out of a
  folder whose record is reused as a file in the same batch took its size
  and count out through the new file and its parents (live drift of 18 files
  and 5 folders in D:\Temp counts). A moved folder keeps its newest change.
- Folder roots refresh the newest-change clock on every relist; before, after
  a day of uptime every new date counted as "in the future" and was ignored.
- Content kinds: `magic:` and `mismatch:` return only files the caller may
  read (they listed kinds of SYSTEM-only files to any user), and `file_kinds`
  checks the file's own security instead of its folder's. The kind reader
  does not follow a file that became a link; a file that failed to read is
  retried once its size or date changes; only volumes with new kinds are
  saved every 15 minutes (all four, about 84 MB, were rewritten each time).
- Folder watcher opens its root with `FILE_FLAG_OPEN_NO_RECALL`; a watched
  folder that became a link or junction is no longer listed through.

- SPEC IDX-11 amended: header reads for content kinds are the owner's
  COLS-07 decision (2026-12-03, confirmed by the Pathweft thread); the
  amendment states their limits and the readable-only answers above.
- Rust gate, ticket b6e7e6b7 (correction of the release-build external
  failure, re-pinning both checks): unit tests attempt 4, library 48 and
  service binary 25 passed, 0 failed, no warnings (workflow 3dba6e95); release
  build attempt 3 passed, no warnings (workflow fec7aaf8); both with verified
  tree exit. Read-only smoke: the new `pwindex status` against the installed
  1.1.198 service prints no memory line (the service sends none).
- Remaining for IS11 COMPLETE: after Pathweft releases this commit, a
  read-only check of the installed service: the `memory` split in status, the
  reclaim and compaction log lines, store memory staying near the post-load
  size, and `sizes D:\` agreeing with `status` items.

Not changed here: moved to IS12 (2026-12-13). The earlier wording "recorded
for a later stage" named no stage and listed only part of the open findings;
IS12 below lists all of them.

IS11 installed check, part 1 (2026-12-13, Pathweft 1.1.215 installed by the
owner; pathweft-indexd.exe sha256 52469671..., pwindex.exe e8578831...,
matching the release; read-only):
- `status` shows the `memory` split per store (records, dead and free slots,
  names, unused name bytes, key map), and service.log logs it per load.
- `sizes D:\` = 3,255,330 files + 468,415 folders = 3,723,745, the status
  items of D:; E:\ 1,157,372 + 109,932 = 1,267,304 = status. Match.
- `magic:` hides unreadable files: in `C:\Windows\System32\config` the plain
  listing has every file; `magic:binary;empty;text;database` returns only the
  11 the caller can open (BCD-Template*, userdiff*, VSMIDK), not SOFTWARE,
  COMPONENTS or BBI (SOFTWARE confirmed unreadable to the caller).
- Post-load memory: C: 348.8 MB, D: 235.9 MB (the old service after 3.5 days:
  410.1 and 366.1 MB). Part 2, memory staying near these with reclaim and
  compaction lines in the log, needs a day of churn: checked 2026-12-14 at
  14:07 by a scheduled task in this thread.

IS11 installed check, part 2 (2026-12-14 14:07, scheduled task; read-only).
The owner installed 1.1.216 (IS12) at 2026-12-13 23:13 UTC, so the run covers
15.5 h of that build (pid 49712, pathweft-indexd.exe sha256 AE15FA79...,
the release) plus 1.1.215's first hour. Store memory, 1.1.216 post-load
(service.log 23:13) against now:
- C: about 351.0 MB -> 359.4 MB (+2.4%; items 5,535,443 -> 5,544,506).
  Records 250.4 -> 253.9 MB (one `room()` growth step of about 86k slots),
  633 dead, 0 free; names 77.4 -> 82.3 MB with 2.6 MB unused; key 23.2.
- D: about 234.5 MB -> 249.0 MB (+6%; items 3,696,049 slots -> 3,757,183
  items, about 65k files replaced every 30-60 min). Records 161.5 -> 166.2,
  21,283 dead, 5,586 free; names 51.3 -> 60.9, 6.9 unused; key 21.7 -> 22.0.
- E: 76.4 -> 77.2, G: 59.8 -> 61.5, H: 30.6 -> 30.4, T: 11.3 -> 11.5,
  flint-ssd 4.9 -> 4.0 MB (fewer items listed; see below).
- Process: working set 786.7 MB, private 815.6 MB.
Reclaim lines: D: returned 65,636 dead slots at 23:39, 65,541 at 09:33,
65,721 at 10:08 (42-75 ms each); under 1.1.215, 65,590 at 22:34, 66,641 at
23:00 and "names compacted from 57.8 MB to 51.3 MB in 819 ms" at 23:02. No
compaction yet under 1.1.216: name growth on C and D is within the trigger
bound (`needs_compaction`: unique garbage over 4 MB and an eighth of the
arena, or names freed from the shared part over 4 MB and a quarter of it).
That bound is read from the code; the freed shared bytes are not shown in
`status`, so it is not measured (IS13 adds it).
Verdict: PASS. Every store stays near its post-load size allowing for its
item growth, dead slots are returned on schedule, compaction has run, and C:
and D: sit at 359 and 249 MB against the old service's 410 and 366 MB.
Seen, not part of IS11: flint-ssd (network share) logged "change
notifications stopped (error 121); changes are picked up by scheduled
checks" at 09:32, the designed fallback; its listing reports 5 folders it
could not list, which is why its item count moves.

## IS12 record (2026-12-13): QA remainder

Why: the owner asked when "later" is. It was not scheduled, and several QA
findings (B10-B13, B15 part 1, B16, B17, the rest of B18, I1-I3, I5, I6) were
neither fixed nor recorded. The QA reports' text was recovered from the
session history. Each item is checked against the current code before it is
changed; a finding that does not hold is recorded as such, not "fixed".

Scope:
- Query (`query.rs`, `magic.rs`): B14 (`ext:` on folders and empty
  extensions, `modifier:!term`, trailing `!`, exact match on a volume root),
  I1 (`ext:` allocation), I3 (UNC prefixes in `path_term`, empty `content:`
  set, stores and exact records the query cannot reach), I5.5 (sort-key and
  `resolve_paths` allocations, page-build re-scan for an uncached verdict),
  NI3 (`mismatch:` allocation), B18.6 (`ww:` and non-ASCII punctuation),
  NB4 (`folder_sizes` one read lock over a whole store and its walk over every
  unlistable folder).
- Store and NTFS/folder roots (`store.rs`, `ntfs.rs`, `watch.rs`, `scan.rs`,
  `sched.rs`): B6 (`garbage` over-counting shared names), NB7 (counts kept for
  deleted folders), NI2 (one folder-metadata map), I4 (shrink after a churn
  spike, dead-slot reuse on folder roots, load over-allocation, compaction map
  capacity), B11 (extension records and `$MFT` extents), B12 (deleted
  ancestors in relist), B13 (watcher restart and token refresh), B17.4
  (rescan minimum 15 minutes), B18.2 (offline removable volumes), I5.4
  (watch reconcile and relist under the store locks).
- Pipe, security and service (`security.rs`, `pipe.rs`, `protocol.rs`,
  `capi.rs`, `pwindex.rs`, `service.rs`, `kinds.rs`): B15 (`sec == 0` cache
  key, elevated token replacing the interactive one), I2 (access-check
  locking and allocation), B16 (oversized responses, pipe instance errors,
  frame copy), B17.1-3 (`folder_add` validation and overlapping roots), B18.1
  (shutdown joins workers), B18.3 (C ABI panics), B18.4 (`rescan` slice),
  B18.5 (data folder security), NB6 (save races at shutdown, `RESTORED`
  pointer identity), I6 (idle pipe connections, `pwindex --help`, one client
  in `content work`).
- Content index (`content.rs`): B10 (non-ASCII case folding, `scope_add` and
  `scope_remove` races, duplicate folded paths in reconcile), I5.1-3
  (`present` per finished file, quadratic move detection, one store pass per
  scope), I6 (chunk location size, expired staged chunks), B18.5
  (`CONTENT_SDDL` on an existing folder).

Verdicts (each item checked against the code before it was changed):
- B6 fixed: shared names are freed once (`free_name`, `shared_freed`,
  `shared_end`) and `garbage` no longer over-counts them; a second
  compaction trigger covers name garbage.
- B10 fixed: `fold()` does full Unicode case folding; `content.db` schema 2
  adds a folded `files.key` column (migrated from schema 1), scope add/remove
  run under one lock, and reconcile drops duplicate folded paths.
- B11 fixed: extension records merge into their base record
  (`merge_extension`) and `$MFT` extents are read in VCN order.
- B12 fixed: relist removes records below a deleted ancestor
  (`below_removed`, ancestor chains).
- B13 fixed: a failed watcher is retried every 5 minutes (`WATCHER_RETRY`)
  and the token is taken fresh for each pass.
- B14 fixed: `ext:` matches files only and ignores empty entries (an empty
  `ext:` is an error); `modifier:!term` works and a dangling `!` is an error;
  `path:wfn:"C:\"` returns the root.
- B15 part 1 fixed: security ID 0 is never cached and NTFS records with sec 0
  are not listable (fail closed). Part 2 (elevated token replacing the
  interactive one) was already fixed; nothing changed.
- B16 fixed: oversized answers become an error asking for a smaller page;
  pipe instance creation retries with backoff; frames are written without a
  copy.
- B17.1-3 fixed: `folder_add` validates the path form (`folder_path`), refuses
  overlap with indexed volumes and other roots (`overlap`, `within`). B17.4
  fixed: rescan minimum 15 minutes.
- B18.1/NB6 fixed: shutdown joins workers for up to 10 s and saves only
  finished ones; kinds' `RESTORED` holds a `Weak` pointer, so a replaced store
  never passes for the restored one. B18.2 fixed: offline removable volumes
  back off from 15 s to 60 s. B18.3 fixed: `pwi_request` catches panics and
  returns 1359. B18.4 fixed: `rescan` checks an ASCII drive letter before
  slicing (`drive_target`). B18.5 fixed: a missing data or content folder gets
  its protected descriptor (`install::ensure_data_dir`, `SetNamedSecurityInfoW`).
  B18.6 fixed: `ww:` word boundaries treat non-ASCII punctuation as separators.
- NB4 fixed: `folder_sizes` walks only below the requested folders, under
  read locks of 65,536 records at a time. Behaviour change: an undecided
  verdict below an unlistable requested folder is no longer asked about.
- NB7/NI2 fixed: one folder-metadata map (`meta`), cleared for deleted
  folders.
- NI3 fixed: `mismatch:` no longer allocates per record.
- I1 fixed (`ext:` allocation). I2 fixed: one `known()` snapshot per request,
  no lock per verdict. I3 fixed: UNC prefixes in `path_term`; an empty
  `content:` set becomes Never; queries limited to stores or named records
  scan only those.
- I4 fixed: the free tail is trimmed after a churn spike, folder roots reuse
  dead keys (`recycle_keys`/`idle_keys`), loads pre-size from the `$BITMAP`
  in-use count, compaction maps are pre-sized.
- I5.1-3 fixed: `present` uses record hints, move detection uses maps,
  reconcile does one pass per store. I5.4 fixed: watch reconcile and relist
  hold the store locks for short chunks. I5.5 fixed: sort keys and
  `resolve_paths` allocate less, and a page that lacks a parent verdict
  decides just those verdicts (`Access::decide`) and rebuilds the page
  instead of scanning every store again.
- I6 fixed: chunk locations are limited to 4 KiB, expired staged chunks are
  removed (`clean_staged`), idle pipe connections close after 2 minutes
  (`CancelSynchronousIo`), `pwindex --help`, and `pwindex` reuses one
  connection per run.

Known consequence to watch on the installed service: fail-closed sec 0 hides
an NTFS record that has no security ID from non-administrator listing. Such
records are expected to be rare on NTFS 3.x; this is not measured.

Independent review (after the first passing unit tests), findings verified
and fixed in this stage:
- Content file ids could be reused after a purge (SQLite gives the top id
  again) while a worker still held a lease, so its text could be published
  under another file. New ids continue above a high-water mark kept in
  `meta('max_id')`; `content_put` needs a live lease; reconcile drops the
  leases of purged rows.
- A worker started over the pipe after the shutdown join could race the final
  save: workers now start under the same lock that marks the service stopping
  (`start_worker`, `begin_shutdown`), and none start afterwards.
- A panic contained per connection poisoned shared mutexes and failed every
  later request: all service mutexes and condvar waits recover the guard.
- `file_kinds` re-checks, under the lock it reads the kind with, that the
  record is still a file with the security ID that was checked.
- Access verdicts are dropped for an NTFS slot whose USN journal ID changed
  (another volume under that letter).
- The schema-2 content migration runs before RUNNING: the start wait hint is
  300 s (was 30 s) and the migration logs its size and time.
- Not changed: `set_kind` matching only size and time (a reused record with
  the same size and time in the same moment; the kind is a hint, and access
  is checked separately).

Gate (ticket 99de191f, renewed from b6e7e6b7): attempt 1 unit tests failed
(a test's UNC strings lost a backslash; test fixed). Attempt 3 unit tests
passed; the review findings were then recorded against it (`build-fail`).
Attempt 5 unit tests passed (63 library, 43 service, no warnings); attempt 6
release build passed. Process trees verified exited.

After commit 09c907e the Pathweft thread found that `install` waited only
30 s for RUNNING, while start-up may migrate content.db under the 300 s hint.
`install` now waits `START_WAIT_HINT_MS` (300 s, the constant the service
reports) and stops waiting at once if the service stops; Pathweft's outer
wait is 330 s. Recorded against attempt 6 (`build-fail`); attempt 8 unit
tests (63, 43) and attempt 7 release build passed.

Installed check (2026-12-14, Pathweft 1.1.216; pathweft-indexd.exe sha256
AE15FA79..., pwindex.exe 2DECD156..., matching the release; read-only):
- Memory over time: the IS11 part-2 check above ran on this build. PASS.
- `sizes D:\` = 3,281,293 files + 474,822 folders, with 11 files and 6
  folders the caller cannot list; C:\ reports 100,790 files and 39,547
  folders it cannot list. The counts come from the running service.
- `ext:md; folder:` returns 0 (extensions match files only);
  `ext:md; parent:...\docs\index-service` returns the 6 Markdown files.
- A lone `!` is refused with "A '!' must be followed directly by the term it
  excludes"; an empty `ext:;` is refused with "ext: needs an extension".
- `path:wfn:"C:\"` returns the root itself.
- The service started at 23:13 within the start hint, through the schema-2
  content migration.
Verdict: PASS.

## IS13 record (2026-12-14): name garbage in status

Why: the IS11 part-2 check could show the unique unused name bytes but not
the bytes of loaded or compacted (shared) names that records stopped using,
which drive the second compaction trigger. Name growth on C: and D: was
judged within bound from the code only.

Source: `Store::freed_shared_name_bytes()` returns the existing counter;
`status` `memory` gains `freed_shared_name_bytes` (serde default 0, so older
services still parse); `pwindex status` prints it as "up to N more freed from
shared names"; PROTOCOL.md describes it. Unit tests: the B6 test checks the
counter after 39 deletions of a shared name, the compaction test checks it is
0 after a compaction. No behaviour change.

Gate (ticket 40ba5ff7, renewed from 99de191f): attempt 1 unit tests passed
(63 library, 43 service, no warnings), attempt 2 release build passed;
process trees verified exited. The new `pwindex status` against the
installed 1.1.216 service (read-only) parses its status and prints 0 for the
new field, as documented for older services.

Released in Pathweft 1.1.221 (tag v1.1.221 = 6f6790b, merge f5b8018).

Installed check (2026-12-23, read-only): the installed pathweft-indexd.exe is
sha256 3C5508BF..., the build retained by Pathweft for 1.1.263, whose release
v1.1.264 contains 2be7ee9. After 11,085 s up, `pwindex status` prints the
field for every store: C: up to 0.5 MB, D: up to 0.2 MB, the others 0.0 MB.
Verdict: PASS.

That build also has d6f7dc9 (unreadable-file list pruning and measurement
tests), committed on codex/s8-native-delivery and not on index-service:
bring it into index-service before the next change here.

From 2026-12-23 (owner's delegation standard): work here ends at a verified
commit on index-service reported to the Pathweft thread, which audits,
merges and releases it.

## IS14 record (2026-12-24): growing files in followed folders

Cause, measured read-only on the owner's Google Drive (same notification
filter as the service, folder listings alongside): in 150 s, 11 open files
changed size in every listing (75 each) and produced no notification at all.
The index was 100 to 150 MB behind on each. New small files did notify. The
service listed such a folder again only when something else in it notified or
its scheduled check came (15 minutes or more).

Source: `relist` reports folders where a file was added or changed size;
`sched::Growing` has them listed again after 5 s, at gaps doubling to 30 s
while files change size, and lets them go after four looks without growth
(at most 256 folders per root, 64 per pass). A scan seeds it with folders
holding a file modified in the last 10 minutes. d6f7dc9 came in with the
merge of origin/main.

Ruling: four quiet looks (75 s after an added file, 3.5 minutes after growth)
instead of two equal listings - a paused transfer resumes without a
notification - costs two short listings per changed folder.

Review Focus: a transfer paused longer than the quiet looks (falls back to
the 15-minute check); a bulk copy of many folders (cap; real growth takes the
place of merely new files); a share whose server reports an open file's size
only on close (the listing cannot show it); constant changes elsewhere on the
root (growing folders are listed before the notifications are applied).

Not covered, found on the way: on NTFS volumes (USN journal) an open growing
file also keeps its old size until it is closed, in the index and in the
Windows folder listing alike (measured on D: with an owned file: 0 bytes for
30 s, exact 2 s after closing). Reported to the Pathweft thread.

Gate (ticket 53259ebb, renewed from 40ba5ff7): attempts 1 (unit tests) and 2
(release build) passed; the end-to-end run then showed the first look after a
scan coming at 30 s instead of 5 s, because a folder counted once per recent
file. Corrected with a test: attempt 4 unit tests (63 library, 49 service, 3
ignored) and attempt 3 release build passed; process trees verified exited.

End to end (release build, private console instance following only a folder
with 4 growing files on the same drive, 60 s): looks 5, 10, 20 and 30 s
apart, at most 17 s behind; the installed service was 560 to 645 MB behind on
that folder. The earlier build, over 100 s with 30 s gaps, was at most 25 s
behind.

Not observed: one of those large files being closed. All 11 were still
growing after 15 minutes. That the size is exact within 30 s of the last
growth rests on the unit test. Growth on T: and the network share was not
measured.
