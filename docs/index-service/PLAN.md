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
| IS15 changes during a rescan | Found by the installed check of IS14 (2026-12-24): while a followed root is rescanned, no change shows until the scan ends | IDX-03 (live changes, growing files) | Unit tests and release build through the gate; private console instance; installed service after Pathweft's release |
| IS16 archive contents | Owner request 2026-12-24: files inside zip, 7z and rar archives searchable, with their stored checksums and times. Local volumes and the Google Drive root; worker and search window by the Pathweft thread | IDX-22..25 | Unit tests and release build through the gate; private console instance with the reference lister; query times with and without archives; installed service after Pathweft's release |
| IS17 archives on Google Drive | Measure on a few files how much a listing downloads, then turn it on as a paced pass after the local volumes (owner decision 2026-12-24) | IDX-22 (Google Drive) | Measured download per archive; installed service |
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
| IS14 | COMPLETE | – | – | IS14 record below; released in Pathweft 1.1.272 (v1.1.272 = dd70754); installed check passed |
| IS15 | COMPLETE | – | – | IS15 record below; released in Pathweft 1.1.274, corrected in 1.1.276 |
| IS16 | ACTIVE (released in Pathweft 1.1.275; installed check passed as far as possible without an archive scope; left: the application's worker on the installed service) | – | – | IS16 record below |
| IS17 | PLANNED (download measured; the pass starts by itself with IS19) | – | – | IS17 record below |
| IS21 what the audit found in archive search | ACTIVE: source, unit tests, release build and the application's checks passed; installed check after the next release | IDX-23, ARCS-01, 02, 03, 08 | unit tests, `content-index` scenario, comparison with 7-Zip, installed check | IS21 record |
| IS20 one archive held up all others | ACTIVE: unit tests and release build passed; installed check after the next release | IDX-02, IDX-23 | unit tests, installed check | IS20 record |
| IS19 archives everywhere | ACTIVE: released in 1.1.280; roots right on the installed service, the pass stopped (IS20) | IDX-22 | unit tests, private console instance, installed check | IS19 record |
| IS18 names that differ only in case | ACTIVE: verified on private instances; installed check after the next release | IDX-03 | unit tests, replay beside the released service, installed check | IS18 record |

The records of IS1 to IS13, FIX1 and IDX-03 named above are in
[the archive](../plan-archive/INDEX-SERVICE-PLAN-ARCHIVE.md).

From 2026-12-23 (owner's delegation standard): work here ends at a verified
commit on index-service reported to the Pathweft thread, which audits,
merges and releases it.

## IS14 record (2026-12-24): growing files in followed folders

Cause, measured read-only on a Google Drive (same notification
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

Bounds, as intended: of more than 256 recently changed folders found by a scan
any 256 are followed and the others wait for their scheduled check, where real
growth takes a place; a listing that fails counts as a look without growth, so
an unreachable folder is let go after four looks.

Not covered, found on the way: on NTFS volumes (USN journal) an open growing
file also keeps its old size until it is closed, in the index and in the
Windows folder listing alike (measured with an owned file: 0 bytes for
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
growth rests on the unit test. Growth on another cloud drive and on a network share
was not measured.

Installed check (1.1.272, read-only, 2026-12-24): on Google Drive the 40 files
changed last were compared with folder listings for a minute. 36 had their exact
size. Four were growing, by 0.4 MB a second each; the index took up their new
size every 25 to 35 s and was at most 12 MB behind. None closed meanwhile.

## IS15 record (2026-12-24): changes during a rescan

Cause: a root's worker thread ran the scan itself, so notifications, growing
files and scheduled checks all waited for its end. After the update to 1.1.272
the rescan of the owner's Google Drive was still running after 25 minutes (160 s
two days before) while Google Drive's own process used 2 to 2.6 processor
cores; the index answered with its state from before the restart. Files that
grow also dropped out of IS14 there: "modified in the last 10 minutes" counted
from the end of the scan, not from when it listed the folder.

Source: `scan_and_follow` scans on its own thread while the worker follows
notifications and growing files on the tree that answers. The same changes are
applied to the new tree before it is installed (up to three rounds; the rest
right after). Recent files count from 10 minutes before the scan started.

Ruling: scheduled checks stay off during a rescan - the scan lists every folder
anyway - costs a change that no notification reports showing at its end.

Review Focus: a change in a folder the scan had already passed (in the new tree
too); growth without notifications during a scan; a rescan asked for during a
rescan (no busy loop); notifications lost or stopped during a scan (warned and
started again as before); a root's first scan (nothing to follow yet).

Gate (ticket dce58844, renewed from 53259ebb): attempt 1 unit tests (63
library, 52 service, 3 ignored) and attempt 2 release build passed.

End to end (private console instances on a folder of 1.3 million entries, one
file created and one deleted early in a 40 s rescan): this build showed the new
file after 0.6 s and the removal after 0.5 s, both while `scanning`; the 1.1.272
service build showed the new file after 39 s, when the rescan ended. After the
new tree took over, both changes were still right. Rescan time did not differ
(39.5 s and 40.6 s).

Not verified: a cloud drive or a network share, and the installed service.
Growth without a notification during a rescan rests on the unit test.

Installed check (1.1.275, read-only, 2026-12-24): failed for the scan after a
start. Changes were applied while two roots were scanned, but one folder "added"
the same files at every look. Cause: `watch` uses a record's index as its key,
which holds for a scanned tree but not for one loaded from the saved index, whose
keys had gaps where entries were deleted. New files got a wrong parent and updates
could overwrite other entries, until the scan's own tree took over; a service
stopped before that could save the wrong tree, which the next completed scan
replaced. Before IS15 nothing was applied to a loaded tree while the scan ran.

Correction: `Store::import` gives entries new keys equal to their indices, so
images saved earlier load correctly too. Gate (ticket 1f5545be, renewed from
bab84e4a): attempts 1 (63 library, 67 service, 3 ignored) and 2 (release build)
passed. Replayed side by side on a folder of 1.3 million entries (entries deleted,
service restarted, 30 files created during the 38 s scan): the released service
showed none of them until the scan ended, the corrected one all 30 in the right
folder. After the scan both were right.

After the scan the installed service is right: of the 60 files changed last on
Google Drive 58 had their exact size and two growing ones were at most 9 MB
behind over 45 s.

Installed check of the correction (1.1.277, the same service file as 1.1.276,
read-only, 2026-12-24): nothing wrong found, but no file changed on any folder
root while it was scanned, so the correction itself was only exercised by the
replay above. Right after the Google Drive scan its 80 files changed last all had
their exact size.

Found on the way (IS18): on a network share a new tree had fewer entries than the
one before it. The first reading, that folders the scan could not list had lost
their contents, was wrong: see the IS18 record.

## IS21 record (2026-12-26): what the audit found in archive search

All six findings were right. Each has a check that fails with its repair undone
(tried on a throwaway copy).

| Issue | Repair |
| --- | --- |
| #406 | One marker file per worker run and reading, held open until the reading really ends; a Pathweft counts only its own workers' markers, under the count file's lock. |
| #408 | `archive_status` takes the worker's `version` and counts by the same condition as `archive_next`. |
| #409 | A set (.001) whose last volume is missing is `partial`, also with no entry; a file cut short stays `unreadable`. |
| #411 | 7z properties are read from 7-Zip directly, so an absent time or checksum is absent and a future time stays; packed size; device names and names Windows cannot store are `unsafe`. |
| #433 | The archive option is shown only when the service can search archives; hidden, it keeps the choice. |
| #437 | No commit without a look at the file after the reading. |

Rulings:
- a set counts as lacking its end when its last part is as long as the first one, or
  is the first one - splitters cut equal parts and leave the rest in the last - if
  wrong, a damaged set whose size divides evenly reads partial instead of unreadable;
- the reader's version is 3, so partial and unreadable archives are read again;
  complete ones are not, and keep what version 2 stored (7z without packed sizes and
  future times, device names unmarked) until they change - nothing searched for is
  missing from them;
- a worker that ends with a late reading beside the next one counts both archives -
  which of the two ended it cannot be known; the late one then waits as busy, so the
  other is read by itself.

Gate: ticket 6ddfecc9 (renewed from 4310df02) attempts 1 (63 library, 72 service, 3
ignored) and 2 (release build) passed; application debug build 3ba7c48d. Scenarios
without a failure: content-index 82, index-service 32, settings 45, full. The new 7z
reader gave the same names, sizes, checksums and packed sizes as 7-Zip for all local
archives compared but one, where a folder's packed size is absent instead of 0, and
the same times as the reader before it.

## IS20 record (2026-12-25): one archive held up all others

Installed check of 1.1.280 (read-only): every NTFS volume and local folder root,
Google Drive included, had its scope without being asked; the network share and
Tresorit had none. The pass then stopped after about a tenth of the archives, with
the worker busy: one archive was handed out and listed again about every two seconds.

What had been listed was right: of 45 small zip, 7z and rar files compared with
7-Zip, 43 had the same paths, sizes and CRC32s, and two rar files the same paths and
sizes with a BLAKE2sp checksum in place of the CRC32. Less than one in a hundred was
unreadable.

Cause: the index had 0 bytes for that finished download of 7 GB, with the right
modified time. Its listing never matched the index, so it was stale, and a stale
archive was due again at once. With the smallest first, a size of 0 put it before
all others.

Correction:
- a stale archive waits 10 minutes, or until the index sees it change;
- a changed file whose record reads as empty or without a name is read again after
  10 seconds and after 2 minutes.

Not proven: why the size was 0. The file has thousands of fragments, so its size is
found through an attribute list outside its record, which may not have been on disk
yet when it was read. 50 fragmented files of my own (300 to 12,000 fragments, some
renamed and dated at once) all got the right size. Of some 9,000 recently changed
files compared, no other finished file was wrong.

Gate (ticket 4310df02, renewed from abf8414a): attempts 1 (63 library, 71 service, 3
ignored) and 2 (release build) passed. The second look is tested as a schedule only;
reading a real volume needs the installed service.

## IS19 record (2026-12-24): archives follow the name index

Owner, 2026-12-24: "I don't think archive search per folder makes sense. The content
indexing made sense, but the archives are just paths following the same general
logic".

Source: `follow_index` in `archives.rs` gives every indexed volume and local folder
root its scope before each comparison with the name index; removing a folder root
removes its lists. `archive_scope_add` and `archive_scope_remove` are gone from the
protocol, the pipe and `pwindex`. Pausing a scope stays.

Rulings:
- the drive type is asked with the token of the folder root's owner - the same rule
  as before, so Tresorit and network shares stay out - a root waits until its owner
  has connected once;
- no protocol number of its own - the application and the service are installed
  together - an older application's switch would answer with an error;
- the Google Drive pass (IS17) starts by itself after the local volumes, so its
  download is compared with the measurement while it runs, not before.

Gate: ticket cd67ea46 attempt 1 (unit tests) passed; an unused method was removed
afterwards, so ticket abf8414a (renewed from it) ran both again: attempts 1 (63
library, 69 service, 3 ignored) and 2 (release build) passed.

End to end (release build, private console instance, reference lister): the archives
of a newly indexed folder were queued within 3 s without any scope op and their
entries found after listing; a pause outlasted a restart; removing the folder
removed its lists. With a second root of 300,000 entries the idle service used
0.06 s of processor time in a minute, comparisons included.

Not verified: NTFS volumes and Google Drive outside the unit test, and the installed
service.

## IS18 record (2026-12-24): names that differ only in case

Cause: `relist` kept the stored children of a folder by lower-cased name, one per
name. A Linux share can hold names that differ only in case. Of such a pair the listing renamed the one kept and added the other
again, at every look ("1 added, 0 removed, 1 updated" in the log), and nothing
removed the copies until the next full scan. `reconcile` could also take the wrong
folder of a pair.

Source: `pair` in `watch.rs` gives each listed entry the stored child with exactly
its name, then one left over that differs only in case (a rename); all others go,
so copies in a saved index go too. The path lookup prefers the exact name. A scan
logs the folders it could not list by Win32 error.

The folders a scan could not list: of all folders without entries in the index,
listed again as the owner, nine failed (six "path not found", three "access
denied") and two had gained one entry each. No contents are lost, so nothing is
kept from the previous tree.

Known limit: a search limited to a folder (`parent:` or a path) takes one folder of
such a pair.

Gate (ticket fa8ea2a6, renewed from 1f5545be): attempts 1 (63 library, 68 service,
3 ignored) and 2 (release build) passed. Replayed side by side on a case-sensitive
local folder holding `Makefile`, `makefile` and a file changed six times: the
released service (1.1.277) ended with seven copies of `Makefile`, this one with the
three files on disk; after `makefile` was deleted, eight copies against one.

Not verified: a network share (the replay was on a local folder) and the installed
service. Installed check: on the share, no duplicate paths some hours after a scan.

## IS16 record (2026-12-24): archive contents

Source: `archives.rs` (queue, leases, commit, packed store, the in-memory store
queries search), `query.rs` (`archives` modes, `crc32:`, `blake2sp:`, entry
hits), the archive ops in `pipe.rs`, and `pwindex archives` with a reference zip
lister. The pass over the name index is shared with the content index.

Rulings:
- a folder root is refused unless Windows reports its drive to the caller as a
  fixed or removable disk - this keeps out network shares and Tresorit without
  naming a drive letter - costs a cloud drive that presents itself as a network
  drive;
- an archive answers only while the name index has it at its path - a renamed
  or moved one is quiet until the next reconcile, which such a search brings
  forward (at most every 5 s);
- paths deeper than 200 folders keep the rest as one name - they are still found
  by name and path.

Review Focus: an archive the caller may not read (dropped, unit test); a worker
that dies mid-listing; an archive replaced while it is read; a service killed
with listings committed; a name search with `hide` while a million entries are
loaded.

Gate (ticket a4e6245d, renewed from dce58844): attempt 1 failed to compile
(rusqlite is built without its statement cache) and attempt 3 failed on two
wrong expectations in the new tests; attempt 5 unit tests (63 library, 66
service, 3 ignored) and attempt 6 release build passed.

Split afterwards for the audit's size limits, by moving code only: `archives.rs`
into the store, `archives/entries.rs` and `archives/memory.rs`; `query.rs` gave
up `query/archives.rs` and `query/dates.rs`. The unit tests ran again; the end to
end run below is from before the split.

End to end (release build, private console instance over a large index,
reference lister, a million entries of real zip files):
- 150 random zips (21,515 entries) compared with Python's zipfile by stored path,
  size and checksum: no difference. 40 of 40 `crc32:` lookups found their entry.
- 7z and rar files were handed out too and ended `unreadable`, as the reference
  lister reads only zip; nothing was handed out twice.
- The service was killed and started again: same answers to three searches, ready
  after 2.7 s, entries loaded in 2.2 s.
- In the service, best of three medians of 30 runs, in ms:

| Search | `hide` before | `hide` after | `include` | `only` |
|---|---|---|---|---|
| `readme` | 14.2 | 12.1 | 28.3 | 20.9 |
| `*.dll` | 20.6 | 18.6 | 40.7 | 20.5 |
| `data ext:txt` | 14.0 | 12.5 | 32.3 | 16.3 |
| `path:mod` | 59.3 | 48.5 | 146.5 | 61.6 |
| `size:>1mb` | 4.2 | 4.4 | 14.0 | 8.2 |

Not verified: a worker that lists 7z and rar; an archive scope on Google Drive
(IS17); a real Tresorit root (the refusal is tested with a network path only);
the installed service and its folder's permissions.

Installed check (1.1.275, read-only, 2026-12-24): protocol 3; the archive ops
answer; no scope is set, so nothing is queued and a search in archives finds
nothing; `crc32:` without archives is refused with its explanation. The archive
folder gives full control to SYSTEM and Administrators only, and a normal user
cannot open it.

## IS17 record (2026-12-24): what listing on Google Drive downloads

Ten archives of 3 to 900 MB, none in Google Drive's cache as far as known, each
listed twice with 7-Zip's command line while the PC's received bytes were
counted (nothing else was downloading):
- first listing: 1 to 3.5 s and 3 to 8 MB for 7z and zip, 11 to 12 MB for rar,
  whatever the size of the archive (0.4 % of the largest, all of the smallest);
- second listing: at most 0.35 s and 0.7 MB, from the cache.

So an archive up to about 5 MB is downloaded whole and a larger one costs about
5 MB. The existing order (smallest first, after the local volumes, one at a
time) stands. RAR's quick-open records are not worth reading for their own sake:
rar files are too few on this drive.

Not measured: the application's own lister, which may read in other places than
7-Zip's command line, a long run, and any limit Google sets on many small
downloads. The first real pass should be paused after a few hundred archives and
its download compared with this.
