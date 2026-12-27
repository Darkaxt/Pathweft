# Pathweft index service: specification

Status: authoritative specification for branch `index-service`. Requested by
the owner on 2026-11-18 to replace Everything (voidtools) as Pathweft's
file-name index, because Everything 1.4 on this PC repeatedly hangs: the window
shows "Not Responding", one thread is CPU-bound, the working set is about 1.4 GB
and its IPC queries block, which freezes Pathweft's search.

Scope is the owner's setup, not a general-purpose indexer (owner, 2026-11-18: "just
something build around my setup requirements"). The setup is:

| Drive | Type | Handling |
| --- | --- | --- |
| C:, D:, E:, F:, G:, I: | local NTFS (F: and I: are not always attached) | MFT read once, then the USN journal |
| H:, J: | FAT32 | opt-in simple scan |
| M: | network share | opt-in simple scan |
| T: | Tresorit drive | excluded; opt-in only, listing only |

Out of scope: ReFS, hard-link nuances (each file is indexed under one name), the
full Everything search language, cases the owner's setup does not have.

## Requirements and acceptance criteria

**IDX-01 Windows service.** One executable `pathweft-indexd.exe` runs as the Windows
service `PathweftIndex` (LocalSystem, automatic start, restart on failure).
Pathweft's setup places the binaries in
`%ProgramFiles%\Pathweft\services\file_index` (owner decision 2026-11-19: Pathweft's
services live under `services\<name>`). `install` registers the service to run
from there, with no copy, and refuses an executable outside `%ProgramFiles%`.
It writes a protected config under `%ProgramData%\Pathweft\services\file_index`,
and registers and starts the service. Over an older installation it re-points the
service and removes `%ProgramFiles%\PathweftIndex`. It moves config and log from
`%ProgramData%\PathweftIndex`. `stop` stops the service and waits for its process
to exit, so setup can replace locked binaries. `uninstall` stops and removes the
service.
*Accept:* installed only through the administrator broker or Pathweft's setup;
`sc qc PathweftIndex` shows LocalSystem/auto and the `services\file_index` path;
the service answers `status` after start; an upgrade from the old layout leaves
no `PathweftIndex` folders behind and keeps the folder roots.

**IDX-02 NTFS from the MFT and USN journal.** For every local NTFS volume with a
drive letter (fixed or removable, filtered by config), the service records the
journal position, reads the MFT once by raw volume reads, and then applies
changes from the USN journal. Changes during the MFT read are replayed from the
recorded USN. If the journal wrapped (`ERROR_JOURNAL_ENTRY_DELETED`), was deleted or
replaced (new journal ID), only that volume is re-read; its old index keeps
answering until the new one is swapped in. Volumes that appear later (F:, I:) are
picked up within 30 s; a volume that disappears is reported offline. NTFS volumes
are never scanned with directory listings.
*Accept:* a self-test on a disposable NTFS volume shows created, renamed, moved,
resized and deleted files reflected in queries within 2 s; a forced re-read
completes and swaps; live service reports per-volume `ready` with a moving USN.

**IDX-03 Opt-in scans for non-NTFS and network folders.** Roots added with
`folder add` (FAT32 H:, J:, the M: share, or T: if the owner opts it in) are
listed recursively on a background thread in Windows background-priority mode,
impersonating the user who added them (so the user's drive mappings and
credentials apply). That is the user's standard token: an elevated connection
from the same user (Pathweft's administrator view) belongs to another logon
session, without the user's mappings or share credentials, and never replaces
it; a user seen only elevated waits (`waiting-for-user`) for a standard
connection (owner, 2026-11-24: switching to administrator view "broke the
indexing status ... we are only filtering out results, so the filtering
shouldn't just break"; the log showed `T:: cannot list T:: error 3`).
*Accept (elevated owner):* unit test that an elevated connection neither
replaces nor supplies the scan token; `scripts/Test-ElevatedClient.ps1` on a
private elevated console instance: a root on a drive mapped only in the
standard session, rescanned at an elevated client's request, scans without
`cannot list` (the 1.1.94 binary is the failing baseline). A rescan builds a new tree and swaps it in; the old tree keeps
answering. Reparse points are not followed. A full rescan runs at start-up, on an
explicit `rescan` and after a notification overflow. Nothing is scanned by default; T: is never indexed unless the
owner adds it.
While the service runs, each folder root is followed through Windows change
notifications (`ReadDirectoryChangesW` on the whole tree, opened as the same
user): the folders containing changed paths are re-listed and the difference is
applied, so additions, deletions, renames and size or date changes appear without
a rescan. Notifications start before the scan. While a rescan runs, the tree that
answers keeps following notifications and growing files, and the new tree takes
over the same changes before it replaces the old one (2026-12-24: a rescan of a
busy Google Drive ran for over 25 minutes, during which no change showed). During
a root's first scan, with no tree to answer from, changes are applied when it
finishes. A lost-notification overflow triggers a full rescan; a
root whose notifications cannot start or stop working keeps the scheduled checks.
Notifications miss some changes (a share does not forward changes made on the
server itself), so every folder is also listed again on its own adaptive
schedule: after half the time since it last changed, at least every 15 minutes
and at most every `rescan_minutes` (default 6 h). The folder's own modified time
seeds the schedule when it is believable (after 2000, not in the future); a check
that finds a change resets the folder to 15 minutes; a subfolder whose entry
changed is checked at once (owner, 2026-11-18: "make it learn how often a branch
is updated and refresh that path ... by a minimum of 15 minutes and a maximun of 6
hours"). Names in one folder that differ only in case (a Linux share) are separate
entries, and listing such a folder again without a change changes nothing.
An open file that grows produces no notification on
Google Drive (measured 2026-12-24), so a folder where a file was added or changed
size, or where a scan finds a file modified since 10 minutes before it started, is also
listed again after 5 seconds, then at doubling gaps: at most 30 seconds while its
files change size, and let go after four looks without growth. At most 256
folders per root are followed this way; only their listings are read.
Known limit: on NTFS volumes a file that is open and growing keeps its old size
until it is closed, because Windows' own folder listing shows the same value; the
index is exact within seconds of the close (measured 2026-12-24).
After a service restart the first scan still runs from scratch (owner, 2026-11-18:
"lets assume that challenge, delayed update for cloud services after a restart.
As long as we can monitor updates while running").
*Accept:* a folder root added through the CLI reaches `ready` with items, queries
return its entries, and queries stay responsive while it scans. While running,
files created, modified, renamed and deleted below a folder root, and a folder
created with content, are reflected in queries within seconds without a rescan.
A file that grows without notifications is at most a minute behind while it grows
(if the listing shows its size), and its folder is not listed again this way once
it is quiet. Any other change that produces no notification is picked up by the folder's scheduled
check: within 15 minutes for a folder that changed recently, within 6 hours at
most.

**IDX-04 Queries never wait on indexing.** Each volume or folder root is a separate
store with its own lock. Indexing holds a store's write lock only to apply a
bounded batch (one USN read buffer) or to swap in a finished store; MFT reads,
scans, record fetches and name-arena compaction preparation happen without it.
Queries read each store in chunks of 65,536 records under a read lock and release
it between chunks. A store that is loading or rescanning answers with what it has
(nothing, if it has no previous tree) and the response says `updating: true` with
per-store states.
*Accept:* measured query latency while heavy file churn runs on an indexed volume
(p95 and maximum reported); no query fails or stalls because of indexing.

**IDX-05 Search features Pathweft uses.** A query has an expression, offset, count
(max 100,000), sort (name, path, size, extension, created, modified; ascending or
descending) and the switches match-path, match-case, whole-word and regex. It
returns the total number of matches and the requested page with full path,
folder flag, size, modified, created and attributes. Expression language (the
subset Pathweft composes and the MCP tool passes): space = AND, `|` = OR (binds
tighter than AND), `!` = NOT, `< >` grouping, `"..."` quoting (with `""` for a
literal quote), `*`/`?` wildcards (whole-name match), substring otherwise; a term
containing `\` matches the full path; modifiers `path:` `nopath:` `case:` `nocase:`
`ww:` `wfn:` `regex:` `file:` `folder:` applied to a term or a group, standalone
`file:`/`folder:`, `ext:a;b`, `size:` comparisons, dates and `parent:` (Pathweft
request 2026-11-19). `dm:`/`datemodified:` and `dc:`/`datecreated:` take `today`, `yesterday`,
`thisweek`, `lastweek`, `thismonth`, `lastmonth`, `thisyear`, `lastyear`, `YYYY`,
`YYYY-MM` or `YYYY-MM-DD` (`/` also accepted), a range `a..b` (both ends
inclusive) or `>`, `>=`, `<`, `<=`, `=` one of those. Days are local-time days
(daylight saving applied by Windows), weeks start on Monday, and an unknown time
never matches. `parent:<folder>` matches the folder's direct children only
(a drive, a folder-root path or a UNC root also works); a folder that is not
indexed matches nothing.
`content:` is described in IDX-18. Unsupported functions (`dupe:`, ...) return an
explicit error, never a silently different result.
*Accept:* unit tests cover parsing and matching for every listed construct,
including `IndexedQuery.Compose` output and `FolderExpression`; live parity on
sample queries against Everything.

**IDX-06 Folder sizes.** A `folder_sizes` request takes exact folder paths and
returns each indexed folder's recursive size (sum of file sizes in the subtree,
reparse points not followed); missing or unindexed folders are absent, never 0.
*Accept:* unit tests; live comparison with Everything's folder sizes on sample
folders.

**IDX-07 Client IPC.** Local named pipe `\\.\pipe\PathweftIndex`, created as first
instance, rejecting remote clients, with a protected DACL: SYSTEM plus the
configured user SIDs (default: the user who ran `install`), network logons
denied. Protocol: 4-byte little-endian length + UTF-8 JSON, versioned, documented
for direct use from C# (`NamedPipeClientStream`). A Rust client library and a C ABI
DLL (`pwi_request`/`pwi_free`) wrap it. No network listeners.
*Accept:* CLI round trip as the interactive user; documented protocol.

**IDX-08 Per-result visibility flag; the client filters.** Revised by the
owner on 2026-11-18 ("Just return a visibility flag so we can decide in the
client to filter them out or not. But features like the disk analyzer should
always run with admin view, since its purpose is to enumerate problematic
folders"). Every match is returned with `visible`: whether the caller's token
is granted `FILE_LIST_DIRECTORY` on the entry's parent directory (`AccessCheck`
of the caller's impersonation token against the parent's security descriptor,
cached per caller SID, elevation and NTFS security ID, so the standard and
administrator views of the same user never share answers). Entries of a scanned root added by
another SID are `visible: false`. The request option `visible_only` filters
before counting and paging. Folder sizes are always the administrator view
(everything indexed). Only names and metadata are exposed; raw volume handles
never leave the service and the pipe still admits only the configured users.
*Accept:* unit test of the flag, `visible_only` and full folder sizes with a
fake access oracle; live self-test that an entry of a folder the user cannot
list is returned with `visible: false`, dropped by `visible_only`, and counted
in its ancestors' sizes.

**IDX-09 Health and CLI.** `status` reports per store: kind, state
(loading/ready/reloading/scanning/waiting-for-user/offline/error), items, folders,
journal ID, next USN, load time, re-reads, last error, estimated memory; and the
process working set and private bytes. `pwindex.exe` provides status, query,
sizes, folder add/remove, rescan, bench, churn and Everything comparison.
*Accept:* each command exercised against the running service.

**IDX-10 Memory is a cache, not the store.** Owner, 2026-12-26: "we shouldn't be
storing everything in memory, it makes sense to keep a cache with commonly
queried folder branches, but not everything, the rest could perfectly be stored
in the database and queired when needed (and pin the selected branches in memory
for until the cache expires)." This replaces the all-in-memory design and the
acceptance of its footprint of 2026-11-18. How it works is IDX-26. *Accept:* the
service's private bytes measured idle, during searches and after the cache
expired, compared with the release before. Working target (set here, not by the
owner): under a quarter of the earlier figure when idle.
Until IS24 is done, the volumes' names are still held as a fixed 40-byte record
plus the UTF-8 name, and this applies to them:
Owner direction (2026-12-13, "if it can be improved, not doing it, is the
problem"): memory must not creep while the service follows changes. Slots of
deleted NTFS records are returned for reuse once nothing hangs below them,
unused name bytes are compacted away (sharing equal names again), and `status`
reports the per-store breakdown (records, names, key map, dead and free slots,
unused name bytes). *Accept:* unit tests of reuse and compaction; after a
release, the installed service's breakdown and log show reclaim and compaction
running and the stores staying near their post-load size.

**IDX-11 Metadata only.** The service never reads file contents and never opens a
file for data access. Volume reads cover only MFT records. Directory and security
lookups use `FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS |
FILE_FLAG_OPEN_NO_RECALL` with no data access, so cloud placeholders are never
hydrated. Scans use directory enumeration only. Content terms come only from
the user's worker over the pipe (IDX-17). *Accept:* source inspection.

*Amended 2026-12-13 (owner decision for Pathweft COLS-07, 2026-12-03: "I am
thinking that the indexing service can handle the header analysis"):* the one
exception is content kinds. The service reads the first 512 bytes of indexed
NTFS files in the background, at low priority and throttled, opening them with
`FILE_FLAG_OPEN_NO_RECALL | FILE_FLAG_OPEN_REPARSE_POINT` and skipping
reparse points, offline files and recall-on-access placeholders, so cloud
placeholders and offline files are never recalled. It keeps only the detected
kind, never the bytes. Kinds are answered only for files the caller may read:
`magic:` and `mismatch:` return only such files, and `file_kinds` checks the
file's own security; files without a kind are read on demand in the caller's
identity.

**IDX-12 Measured comparison.** Report for the owner's drives: initial index time,
memory, query latency during heavy churn, and result parity on sample queries,
against Everything (read-only, with timeouts, no root-wide searches, no changes to
Everything or its settings). *Accept:* `docs/index-service/MEASUREMENTS.md`.

**IDX-13 Integration note.** `docs/index-service/INTEGRATION.md` describes what
wiring the service into Pathweft needs. *Accept:* note present; the Pathweft
thread is told the integration point is ready.

**IDX-14 Disposable test before install.** Before installing on real volumes the
`selftest` runs elevated against a disposable VHDX NTFS volume under
`D:\Temp\pathweft-index`, exercising load, churn, USN application, forced
re-read, folder sizes and a pipe round trip. *Accept:* self-test report all checks
passed; VHDX detached and deleted afterwards.

**IDX-20 Folder roots answer at once after a restart.** Owner, 2026-11-24: "Why
is browsing M: so slow and lagging? Isn't everything indexed?" Before this, the
service kept a folder root's tree in memory only, so every restart (each update)
scanned it again from nothing; the network share took about 30 minutes (8,000
folders listed one at a time), unindexed all that time. Now a folder root's
tree is saved under `%ProgramData%\Pathweft\services\file_index\folders` (SYSTEM
and Administrators only; one file per root and owner, written whole and then
renamed into place) after each full scan, at most every 10 minutes while changes
arrive, and at stop. At start the saved tree is loaded and the root is `ready`
at once; the full scan then runs as `scanning`, answering from the loaded tree,
and replaces it. A damaged or foreign file is deleted and the root is scanned.
Removing the root deletes its file. A full scan of a network root (`\\server\share`)
lists up to 8 folders at once, each listing impersonating the owner at
background priority; local folder roots stay one at a time. Pathweft treats
`scanning` like `ready` (it already answers from the current tree).
*Accept:* unit test: an exported tree imports with the same records, paths and
sizes, and a damaged, truncated or foreign image is refused; a private console
instance with `--folder-cache` loads a saved folder root as `ready` in well under
a second after a restart, answers its folder sizes before the rescan ends, and
deletes the file when the root is removed; the owner's installed service shows
the share `ready` right after an update.

**IDX-21 Mapped network drives use the share's index.** Same owner report. The
service runs as SYSTEM and knows a share by its UNC path; a mapped letter (M:)
exists only in the user's session, so Pathweft's `M:\...` folder sizes and
searches never matched the `\\server\share` store and every folder on M: was
measured over the network. Pathweft now sends a mapped drive's paths as the
share's UNC path whenever the service indexes that share and has no store for
the letter itself (a letter added as such, like T:, stays as it is), in folder
sizes, query expressions and the Analyze space coverage check, and shows the
returned paths under the drive letter again. *Accept:* scenario with a
substituted mapping and service: a pane on the mapped letter takes indexed
sizes (no disk measurement), a search scoped to it is sent with the UNC path
and its hits come back under the letter, and a letter with its own store is not
translated; the owner's M:\ rows show indexed sizes.

## Content index (IS10, S19 part b)

Owner decisions (2026-11-19):
- "Service owns what runs in the service side, you own what runs in your side"
  (relayed by the Pathweft thread).
- "the database with the file paths and the file contents should be stored
  together. For speed C: makes more sense if we can keep, as per our design, the
  contents index under control."

Split:
- Pathweft's worker (`Pathweft.exe` in worker mode, running as the user) reads
  files, hydrating cloud files when needed (Pathweft CONTENT-04), and pushes
  text chunks with source locations.
- The service tracks which files need work, keeps the terms index and answers
  `content:` inside its ordinary queries.
- The service never opens a file for data access beyond the content-kind
  headers of IDX-11's amendment. Text reaches
  it only over the pipe, and it stores terms, not text.

**IDX-15 Content scopes.**
- `content_scope_add {path}` adds a folder that is indexed by a store (an NTFS
  volume or a folder root). Scopes are global (one owner on this setup).
- A scope inside an existing scope is already covered. A new scope absorbs the
  scopes below it.
- `content_scope_remove {path}` removes an exact scope. It purges the terms of
  every file that no remaining scope covers.
- `content_scopes` lists the scopes.
- *Accept:* unit tests for absorb, covered and purge-with-overlap.

**IDX-16 Change tracking from the name index.**
- About once a minute, and right after a scope is added, each scope is compared
  with the name index: path, size and modified time of every file below it.
- New file: pending.
- Changed stamp:
  - a current file becomes stale, and its previous terms keep answering;
  - a failed or unsupported file becomes pending.
- File gone while its store is ready: if exactly one new file has the same
  extension, size and modified time, it is treated as a move and keeps its
  terms. Otherwise its terms are purged.
- Store not ready (loading or its first scan, offline, in error, waiting for
  its user): the scope's files become unavailable and keep their data.
  Unavailable is never deleted. They return to their previous state once the
  store is ready and the stamp is unchanged. A store that is re-reading or
  rescanning still serves its previous tree and counts as ready. A scope folder
  missing from a ready store makes its files unavailable with an error; it is
  not a purge.
- The comparison also runs within about 2 s of a store becoming ready (after a
  start, its user's sign-in or a volume's return), so unavailable files answer
  again without waiting for the minute.
- Scopes are disjoint, so removing a scope purges exactly its files.
- `content_state {folder}` lists the files directly in the folder, not
  subfolders. `waiting` in the status counts pending files and stale files
  without an error.
- The content ops are open to every user the pipe admits; on this single-user
  PC that is the owner (accepted).
- *Accept:* unit tests for every transition; a console-instance test on a
  folder root.

**IDX-17 Worker protocol.**
- `content_next {count, version}` returns files to read, each with
  `{id, path, size, modified}`:
  - pending and stale files;
  - failed and unsupported files whose recorded extractor version is lower than
    `version`.
  A file handed out is not handed out again for 10 minutes unless it is
  answered.
- `content_put {id, version, read, after, chunks:[{location, text}], final}`:
  - chunks are staged until `final`;
  - on `final` the file's previous terms are replaced in one transaction, and the
    stamp the worker read (`read`) is recorded as published;
  - the file is current if `read`, `after` and the index's present stamp are all
    equal, otherwise stale.
  - Limits: 64 KiB per chunk, 64 MiB of text per file.
- `content_fail {id, version, read, error, unsupported}`: a previously
  published file stays stale with the error; otherwise it is failed or
  unsupported.
- *Accept:* unit tests for staging, publish, stale-on-change, fail and retry by
  version; an end-to-end run with the reference worker in `pwindex`.

**IDX-18 Content query and visibility.**
- `content:` in the query language takes a word, a `prefix*` or a "phrase".
  Several `content:` terms combine like other terms.
- Matching uses SQLite FTS5 (unicode61, diacritics removed) over the chunks of
  current and stale files.
- A content match is returned only if the caller may read that file:
  - NTFS: `FILE_READ_DATA` by `AccessCheck` on the file's own descriptor, cached
    per security ID like IDX-08;
  - folder roots: the root's owner only.
  Content results are dropped, not flagged.
- With `locations: N`, each hit carries up to N matching locations, as stored.
  Text and terms are never returned.
- `content_state {folder}` gives badge states for the folder's direct children
  in scopes: pending, current, stale, failed, unsupported or unavailable, with
  indexed time and error. It follows the folder's list access.
- `content_status` reports, per scope, the counts per state, the last reconcile
  and any error; also the store size in bytes and `waiting` (files ready for
  the worker).
- *Accept:* unit tests for term translation (no FTS syntax injection) and
  visibility; a live query through a console instance.

**IDX-19 Store.**
- One SQLite database, `content\content.db`, in the service's data folder
  (`%ProgramData%\Pathweft\services\file_index`, on C: by owner decision).
- The `content` folder has a protected DACL: SYSTEM and Administrators only.
- Tables, from Pathweft's draft: `scopes`, `files` (path, stamp, state, error,
  published stamp, extractor version, indexed time), `chunks` (file, location
  JSON) and a contentless FTS5 table `terms` with `contentless_delete=1`.
- Bounded memory (16 MB page cache).
- The private console instance uses `--content-dir` or has no content index.
- *Accept:* status shows the size; ACL inspected on the installed service.

## Archive contents (IS16)

Owner, 2026-12-24: "analyzing the file metadata we could extract that information
and feed it into the database, we can use the crc32 hash, or whatever internal
hash the metadata usually stores, and the internal timestamps". The files inside
zip, 7z and rar archives become searchable without unpacking anything. As with
the content index, Pathweft's worker reads the archives as the user and sends
the listing; the service never opens or parses an archive (IDX-11). Split agreed
with the Pathweft thread the same day: listing, submission and search window
there; queue, store, protocol, queries and read-access filtering here.

A typical archive holds a handful of files and a few hold tens of thousands, so
the total number of files inside is not known before the archives are read. All
three formats store a checksum and a time for nearly every file.

**IDX-22 Archive scopes and queue.**
- What is inside archives follows the name index (owner, 2026-12-24: "the archives
  are just paths following the same general logic"): every indexed volume and local
  folder root is a scope by itself, with nothing to turn on or choose. A folder
  root's scope goes when the root is removed from the index. Until 1.1.277 scopes
  were added and removed one by one.
- Google Drive is included (owner decision, 2026-12-24), although reading an
  archive there makes Google Drive download data. Its archives are handed out
  after the local ones, marked `cloud` so the worker lists them one at a time,
  and `archive_scope_pause` stops and resumes a scope; a pause outlasts restarts.
- Tresorit and network shares are left out: Tresorit is indexed by
  metadata only, and neither was part of the owner's decision.
- Queued by name: `.zip .7z .rar .cbz .cb7 .cbr`, and the first volume of a set
  (`.zip.001`, `.7z.001`, `.part1.rar` with any number of zeros). Later volumes
  (`.002`, `.part2.rar`, `.r00`, `.z01`) are not.
- Compressed tars are left out: listing one means unpacking it. Program packages
  (`.jar`, `.apk`, `.nupkg`) are left out too: they
  are numerous and would drown the rest.
- A file with `OFFLINE`, `RECALL_ON_OPEN` or `RECALL_ON_DATA_ACCESS` is never
  queued; its state is `online_only` until the attribute clears. Google Drive's
  files carry none of these, so the `cloud` mark covers them.
- Changes, moves and unavailable stores follow IDX-16: an archive is listed once
  and again only when its size or modified time changes. A changed archive keeps
  answering with its previous entries until the new listing is committed; one
  whose store is unavailable keeps them but does not answer.
- For a volume set only the first volume's size and time are watched.
- *Accept:* unit tests for the name rules, the attributes, which roots are followed,
  the order, pause and every state transition.

**IDX-23 Archive worker protocol.** One archive is one unit.
- `archive_next` hands out archives with a lease; `archive_begin` starts a
  listing, `archive_put` adds numbered batches, `archive_commit` ends it.
- A lease starts when `archive_next` hands the archive out and lasts 10 minutes;
  `archive_begin` and every accepted batch renew it. After that every operation
  on it, `archive_begin` included, answers with an error saying the lease ended. Its token is required, so
  a worker that lost its lease cannot write. An unfinished listing is dropped
  when the lease ends, when it is begun again and at start.
- `archive_commit` replaces the previous entries in one transaction. The archive
  is current if the stamps before and after reading and the index's present
  stamp are equal, otherwise stale. A stale one is handed out again after 10
  minutes, or as soon as the index sees it change, so it cannot hold up the rest.
- With nothing to hand out, `archive_next` answers an empty list and the seconds
  until the next archive is due, so the worker need not poll.
- Outcomes: `complete`; `partial` with the number of entries skipped;
  `truncated` (the entry limit was reached); `names_encrypted` and `unreadable`,
  which leave no entries; `busy` (in use by another program), which keeps the
  previous entries and is tried again after an hour.
- Every outcome but `busy` stands until the size or time changes. `unreadable`
  and `partial` are also tried again when the worker's `version` rises;
  `archive_status` counts them as waiting for a worker that names its version.
- Limits, given in the answer to `archive_begin`: 200,000 entries and 64 MiB of
  paths per archive, 5,000 entries per batch, 32,767 characters per path. A
  batch over a limit is refused whole.
- Per entry: the path exactly as stored, the path for searching (backslashes),
  folder, size, optional packed size, optional checksum (algorithm and value),
  optional modified time with "UTC" or "local time without zone", and the flags
  encrypted, link, unsafe path and duplicate path. The worker decides the flags.
- Entry paths are untrusted text: the service checks their length and rejects
  NUL characters, and never uses one to open anything.
- An archive inside an archive is an entry like any other.
- *Accept:* unit tests for commit, a dead worker, a stale token, batches out of
  order, each limit, each outcome and retry by version; an end-to-end run with a
  reference zip lister in `pwindex`.

**IDX-24 Searching archive contents.**
- A query takes `archives`: `hide` (default, so existing clients see no change),
  `include` or `only`.
- Entries are matched by the same engine as files, as
  `D:\Backup\old.7z\docs\report.pdf`: names, `path:`, `ext:`, `size:`, `dm:`,
  `parent:`, `file:`, `folder:`, wildcards, regular expressions, sorting and
  paging. Folders that an archive only implies are added as folders. `dc:`,
  `content:`, `magic:` and `mismatch:` never match an entry.
- `crc32:9AE0DAF8` finds the entries with that stored checksum (`blake2sp:` for
  RAR archives that hold it instead). Files outside archives have no stored
  checksum, so with `archives: hide` such a term is an error, not an empty
  result. Different files can share a CRC32: a match is a candidate, not proof,
  and gets much stronger with an equal size.
- Each hit has the archive's path and id, the stored path, the entry's number
  in the listing, checksum, time zone flag and the worker's flags, and the size
  and modified time the archive file had when it was listed (absent if it changed
  while being read), so a client can tell that it was replaced.
- A local time is converted with this PC's time zone for `dm:` and sorting, by
  the rules for its year. Zone, rules and today's date are read once per search
  and used for all its times and for the limits of its dates.
- Hits with equal sort values, whatever the sort: files and folders come before
  archive entries. Entries come in the order in which their archives were first
  found, and within an archive in the order in which their paths first occur in
  its listing. A folder also occurs in the path of an entry below it: it comes
  just before the first such entry unless it is listed earlier itself, and keeps
  that place when it is listed later. All entries are equal when sorted by
  creation time, which archives do not have. Descending is the exact
  reverse. (Before 1.1.290 the same held after each start of the service, but
  archives listed since then came in the places of others or last.)
- An entry is returned only if the caller may read the archive (IDX-18);
  otherwise it is dropped, not flagged. Entries never count in folder sizes.
- *Accept:* unit tests per term and for visibility. Measured on real
  archives, median of 30 runs each: with `hide`, name searches take as long as
  before archives were indexed (within 5%); `include` and `only` are reported.

**IDX-25 Archive store.**
- `archives\archives.db` (SQLite) in the service's data folder, protected like the
  content store: scopes, archives with stamp, state and outcome, and the entries
  packed one row per batch. A damaged database is set aside and rebuilt.
- For searching, listings are read from the database when a query asks for
  archives and kept by the cache of IDX-26. A query with `hide` reads none, and
  none is loaded at start (owner, 2026-12-26; before, all entries were in memory).
- For searching, each listing also has an image: its lowercase names, and apart
  from them everything else a search reads. Images lie in a file of their own
  beside the database (`images-N.bin`), which can be made again at any time. The
  database points to an image only once it is written whole. Images are made
  after the listing is committed, and in the background for listings without one;
  the file is written anew when most of it is out of date.
- Both parts of an image carry a check value bound to the archive and to the time
  it was listed. It is verified before the part is used, also before the names
  rule a listing out. A missing, foreign or damaged image is replaced by the
  packed entries, never by a missing result, and made again.
- Each row of packed entries has a check value too, bound to the archive, the time
  it was listed and its place in the listing. They are written together with the
  image and from the same rows, so rows that pass are those of the image. They are
  verified whenever a row is read, for the details of a hit or for making an image.
  The table in which `blake2sp:` looks must hold exactly the checksum the row has.
  If any of this fails, the hit has no details and the archive is listed again.
  Listings of a version without check values get them with their image, in the
  background; until then their rows only have to be readable.
- Images are made one listing at a time: only one is held unpacked for it.
- Images hold local times as the archive has them; they are converted when read.
  A changed time zone applies from the next search on, which waits for those
  still running, so that each search uses one zone.
- One search sees one state of the listings: its total, page, details, sums and
  stamp agree, also while listings change.
- A search limited to a folder or an archive keeps the listings it reads in the
  cache; a search of everything keeps none.
- Measured with a million entries of real zip files: 107 bytes per entry on disk
  for the packed entries.
- *Accept:* restart test with the same answers before and after; `archive_status`
  shows entries, bytes on disk and memory; ACL inspected on the installed service.

## Names in the database (IS22 to IS24)

**IDX-26 Branches are cached, everything else is on disk.**
- The database is the home of every name: files and folders of the volumes and
  folder roots, and entries of archives. It lies in the service's data folder,
  protected like the content store.
- A branch is a folder with what is below it, or an archive's listing. A branch
  is loaded into memory when a query is limited to it or keeps reading it, and
  stays pinned until nobody has queried it for a set time. The cache has a total
  size limit (64 MiB). That is a limit of what is kept between searches, not of
  the memory of the service: a running search also holds the listings it is
  reading. Past the limit, the branch unused the longest goes first, but none that a
  search is using. A branch larger than the limit is read from disk, not loaded,
  and drops nothing from the cache; its size is known before it is read.
- Besides the cache, memory holds changes not written yet and small fixed
  structures. `status` reports each part, the limit and the disk size.
- Changes are written in batches, together with the journal position they reach,
  in one transaction. After a restart a volume continues from there and is read
  whole only when the journal no longer reaches back. After a crash at any moment
  the store is complete up to some saved position.
- A damaged store is set aside and built again.
- Unchanged: results, order and totals for every search of IDX-05 and IDX-24;
  access checks per caller; an archive answers only at its indexed place; queries
  never wait on indexing (IDX-04); folder sizes (IDX-06).
- *Accept:* the same queries on the in-memory and the on-disk store give equal
  results, totals and order, also while changes are applied; tests of expiry,
  the limit, a stop in the middle of a write, and damage; search times cold and
  warm against the release before, for a common word, an extension, a term of two
  characters and a search in one folder; disk writes per hour under normal use.
  If a search without a folder becomes clearly slower, the owner decides with the
  figures before it is built. For archive listings (IDX-25) that is the case for
  searches no name can narrow, such as sizes and dates: `MEASUREMENTS.md`,
  "Search images in a file of their own", has the figures.

## Constraints carried from the brief

Builds only through the Coordinator Rust gate; administrator actions only through
the broker, each approved by the owner; build trees under `D:\Temp\pathweft-index`,
disposable scratch under `E:\Temp\pathweft-index`, cleaned through
transactional-cleanup; Everything is never restarted, killed or reconfigured; no
Tresorit internals, credentials or content; no GitHub publication; any future UI is
native WPF.
