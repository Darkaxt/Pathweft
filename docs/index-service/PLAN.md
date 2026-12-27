# Pathweft index service: plan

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
| IS18 names that differ only in case | Two folders or files whose names differ only in case stay apart in a folder root | IDX-03 | Unit tests; replay beside the released service; installed check |
| IS19 archives everywhere | Archive contents follow the name index on every local volume and Google Drive | IDX-22 | Unit tests; private console instance; installed check |
| IS20 one archive held up all others | A stale archive no longer stops the queue | IDX-02, IDX-23 | Unit tests; installed check |
| IS21 audit findings in archive search | What the audit found in archive search | IDX-23, ARCS-01, 02, 03, 08 | Unit tests; `content-index` scenario; comparison with 7-Zip; installed check |
| IS22 memory prototype | Decide the disk format by measurement, outside the installed service: archive listings and names, cold and warm, against today's in-memory search. Explain the memory that is neither names nor archives | IDX-10, IDX-26 (choice of format) | Times, memory, disk size and writes per hour in `MEASUREMENTS.md`; the decision in the stage issue |
| IS23 archives on demand | Archive listings are read from the database when a search asks for them; nothing of them is held before. Reduce the unexplained memory IS22 finds | IDX-10, IDX-25, IDX-26 | Unit tests against the in-memory result; private console instance; installed service |
| IS24 names in the database | File and folder names, sizes and folder totals live in the database; memory holds recent changes and the cache. Volumes continue from the saved journal position at start | IDX-02, 04, 05, 06, 10, 20, 26 | Unit tests against the in-memory result; crash and damage tests; disposable volume self-test; churn measurement; installed service |
| IS9 install layout | S19 part (a), owner decision 2026-11-19: run in place from `Program Files\Pathweft\services\file_index`, data in `ProgramData\Pathweft\services\file_index`, migrate the old layout, add `stop` | IDX-01 | Unit tests and release build through the gate; the installed upgrade by Pathweft 1.1.83 setup (`sc qc`, `status`, folder roots kept, no `PathweftIndex` folders left) |

Status is kept in GitHub issues only (label `stage`), never here. The records of
finished work are in the archives [IS1 to IS13](../plan-archive/INDEX-SERVICE-PLAN-ARCHIVE.md)
and [IS14 to IS21](../plan-archive/INDEX-SERVICE-PLAN-ARCHIVE-2.md).

Work here ends at a verified commit on index-service reported to the Pathweft
thread, which audits, merges and releases it.

## Interfaces between IS22, IS23 and IS24

- IS22 gives the branch format (what is read, tested and cached as one piece)
  and the default limit and expiry of the cache. It is not shipped code.
- IS23 builds the cache (load, pin, expire, evict, report) for archive listings.
  Its key is the store and the branch, so IS24 uses the same one.
- IS24 replaces the in-memory name stores behind the query engine. Search
  language, sorting, totals, access checks and protocol stay as they are.

## Review focus of IS22 to IS24

- The service or the PC stops in the middle of a write: the next start continues
  from the last complete write, or reads the volume again. It never answers from
  half a change.
- The journal was replaced or ran over while the service was off: the volume is
  read again, and until then the saved names answer as `updating`.
- An external drive is unplugged, or another one comes under the same letter:
  its names stop answering and are not mixed with the new drive's.
- The disk of the database is full or the file is damaged: searches keep working
  or say what is wrong, and changes are not lost silently.
- A term of one or two characters, a sort by size over everything, and a very
  large archive: correct totals, and memory stays within its limit.
