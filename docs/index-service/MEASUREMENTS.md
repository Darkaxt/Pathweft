# Pathweft index service: measurements against Everything (SPEC IDX-12)

Measured 2026-11-18 on the owner's PC (32 logical processors), service
`PathweftIndex` running as LocalSystem, against the owner's running Everything
(1.4 GUI process, PID 71256, with its service). Everything was used read-only
through `es.exe` with timeouts: its settings were not changed, it was never
restarted or stopped, and no root-wide query was sent (`pwindex compare`
refuses empty and `*` expressions).

Builds: first install from 228dbd9; memory fixes c691a3d and 60ac4b6/db23e27;
current install d5d9fc7 (per-hit visibility flag, administrator-view folder
sizes). Raw logs: `C:\ProgramData\PathweftIndex\service.log`.

## Summary

| Measure | Pathweft index (d5d9fc7) | Everything |
| --- | --- | --- |
| Items indexed (NTFS C:, D:, E:, G:) | 11.9 M | similar set, plus its own folder indexes |
| Memory | 677 MB private for NTFS only (stable through churn); 718 MB with H:, J:, T: folder roots | 1,131 MB working set, 1,192 MB private at the start; 1,255 / 1,279 MB later while hung |
| Initial index, NTFS (all four in parallel) | about 10.5 s (MFT read) | not measured: would need an Everything restart, which the brief forbids |
| Typical query (round trip) | 85–225 ms p50 | 0.4–1.3 s via `es.exe` including process start, before the hang; then no answer within 10 s |
| Query during heavy churn | 127/127 answered, p50 213 ms, p95 246 ms, max 272 ms | 5 of 9 queries timed out (> 5 s), then no answer within 10 s for the next hour (11:47 to 12:42 local, still hung) |

**IDX-10: accepted by the owner over the target.** The target is service private memory at most half of
Everything's working set: 565 MB against 1,131 MB. The service uses 677 MB for
NTFS, 43% below Everything's working set and 2.3× lower than its own first
build, but 112 MB over the target. Getting below it would need less precise
timestamps or dropping attribute bits (cloud-placeholder flags among them).
That trade was not made. The owner then accepted the footprint (2026-11-18:
"as long as it is an improvement over Everything, I accept whatever resources
it may be using"). With every root loaded after the IS6 install: 713 MB private.

## Memory

| Build | Private | Working set | Notes |
| --- | --- | --- | --- |
| 228dbd9 (first install) | 1,132 MB | 840 MB | record slots indexed by MFT record number: about 1.6 slots per live entry |
| c691a3d | 1,014 MB | 670 MB | dense records + key map + shared names; vectors doubled on the first USN change after the trimmed load |
| 60ac4b6 / db23e27 | 677 MB | 671 MB | vectors grow by about 1/64 instead of doubling; unchanged after 60 s of churn |
| d5d9fc7, with H:, J:, T: | 718 MB | 712 MB | folder roots add 24.2 MB (H:) and 10.5 MB (T:) |

Breakdown logged by the service on load (60ac4b6 and later):

| Volume | Items | Records | Names | Key map | Store total |
| --- | --- | --- | --- | --- | --- |
| C: | 5.63 M | 214.8 MB | 76.0 MB | 22.0 MB | 317 MB |
| D: | 4.00 M | 152.5 MB | 46.9 MB | 20.1 MB | 223 MB |
| E: | 1.32 M | 50.5 MB | 20.1 MB | 5.2 MB | 77 MB |
| G: | 0.92 M | 35.3 MB | 14.6 MB | 3.5 MB | 53 MB |

Records are 40 bytes (size, modified, created as 64-bit; parent, name offset,
attributes, security ID as 32-bit).

### With archive contents (installed 1.1.283, 2026-12-25)

Archive search (from 1.1.275) keeps the names inside archives in memory too. Read from the installed service after
3.7 hours, while its first pass over the archives was still running:

| Part | Private memory |
|---|---|
| Names of files and folders | 836 MB (838 MB before archive search) |
| Names inside archives | 468 MB, about 81 bytes per entry |
| Everything else | 96 MB (22 to 27 MB in 1.1.267 and 1.1.273) |
| Total | 1,400 MB (865 MB in 1.1.273); working set 1,354 MB, peak commit 1,638 MB |

The table above compares with Everything without archive contents, which Everything does not have; this one is no
comparison. Why "everything else" grew by about 70 MB is not established. It did not move over 45 seconds.

## Initial index time (NTFS, MFT read, four volumes in parallel)

| Build / conditions | C: | D: | E: | G: |
| --- | --- | --- | --- | --- |
| 228dbd9 | 10.4 s | 8.6 s | 3.9 s | 2.2 s |
| c691a3d | 11.1 s | 9.0 s | 3.2 s | 2.3 s |
| 60ac4b6 / db23e27 | 10.5 s | 9.0 s | 4.0 s | 2.1 s |
| d5d9fc7, while the VHDX self-test ran and Everything used a full core | 41.9 s | 28.0 s | 4.9 s | 4.9 s |

The last row is not a clean measurement; it is recorded because it happened.

## Query latency (d5d9fc7, `pwindex bench`, 20 runs, all stores loaded)

Everything was using a full core (hung) during these runs; the machine has 32
logical processors.

| Query | Matches | p50 | p95 |
| --- | --- | --- | --- |
| `path:"D:\Projects\" *.cs` | 1,293 | 85 ms | 98 ms |
| `notepad.exe` | 20 | 110 ms | 126 ms |
| `pathweft` | 258 | 112 ms | 119 ms |
| `desktop.ini` | 37,881 | 121 ms | 157 ms |
| `ext:pdf` | 4,185 | 158 ms | 187 ms |
| `*.sln` | 868 | 224 ms | 259 ms |

Before d5d9fc7 the caller's access was checked on every candidate; `pathweft`
took 688 ms p50. It is now checked only for the returned page.

`folder_sizes` for `C:\Windows`, `C:\Users` and `D:\Projects`: 298 ms including
the `pwindex` process start (sizes are kept per folder, no traversal).

## Query latency during heavy churn

`pwindex churn`: a writer creates, renames, rewrites and deletes files in
`D:\Temp\pathweft-index\churn` while `*.sln` is queried repeatedly (it cleans up
after itself).

| Run | File operations | Pathweft index | Everything (`es.exe`, 5 s timeout) |
| --- | --- | --- | --- |
| 30 s, with `--es` | 62,340 | 9/9 answered, p50 212 ms, max 261 ms | 4 answered (p50 725 ms, max 2.0 s), 5 timed out |
| 30 s, ours only | 40,479 | 127/127 answered, p50 213 ms, p95 246 ms, max 272 ms | – |

After these runs Everything stayed at about one full core (45–100% of a core in
later samples, no I/O) and answered no query within 10 s from then until the
last check (11:47 to 12:42 local, about an hour). This matches the owner's report that Everything
hangs. The service was idle at 0% between requests.

The elevated self-test (IDX-14) measured the same path on a disposable volume:
5,000 files created with 3,315 queries during the churn, p50 2 ms, p95 25 ms;
changes visible in queries within 235 ms.

## Result parity (`pwindex compare`, 228dbd9, before Everything hung)

At that time the service still filtered by the caller's access; d5d9fc7 returns
every match with a `visible` flag instead.

| Query | Ours | Everything | Common | Only ours | Only Everything |
| --- | --- | --- | --- | --- | --- |
| `notepad.exe` | 17 | 27 | 17 | 0 | 10 |
| `*.sln` | 864 | 868 | 862 | 2 | 6 |
| `pathweft` | 239 | 272 | 239 | 0 | 33 |
| `ext:lnk` | 2,273 | 2,667 | 2,239 | 34 | 428 |
| `*.pdf` | 2,924 | 4,179 | 2,469 | 455 | 1,710 |
| `desktop.ini` | 416 | 37,883 | 409 | 7 | 37,474 |
| `ext:rs` | 114,306 total | 114,364 | – | – | – (ours capped at 100,000 per page) |

Every difference inspected falls into one of these groups:

- **Folder roots not scanned yet.** H: (37,392 of the `desktop.ini` difference)
  and T: were still in their first scan.
- **Folders the normal account cannot list.** Prefetch, other users' profiles,
  container layers, `$Recycle.Bin\S-1-5-18`, `C:\Windows\ServiceProfiles`.
  Everything runs elevated. These are now returned with `visible: false`.
- **Hard links.** For example `C:\Windows\en-US\notepad.exe.mui` (3 links) and
  WinSxS files: the index lists one primary name per file, as the brief allows
  ("no hard-link nuances").
- **Comparison artifacts.** `es.exe` prints in the ANSI code page, so accented
  paths ("Álbum de cámara", "Imágenes") did not line up in the diff and showed
  as "only ours" plus "only Everything".
- **Query syntax.** `folder: node_modules`: Everything returned 0 through
  `es.exe` argument splitting; not a result difference.

With d5d9fc7 and the folder roots loaded, `desktop.ini` returns 37,881 (37,810
visible to the owner's account, 71 flagged `visible: false`) against
Everything's 37,883 from before the hang, and `ext:pdf` returns 4,185 against
4,179. A full re-run of the table was not possible because Everything no longer
answered.

## Folder roots (opt-in scans)

Enumerated with the owner's token at background priority; names and metadata
only, no file contents, no hydration.

| Root | Entries | First scan (10:40 UTC) | After restart (11:25 UTC) |
| --- | --- | --- | --- |
| J: (Google Drive) | 8 | 7 ms | 17 ms |
| T: (Tresorit) | 174,670 | 97 s | 813 s |
| H: (Google Drive) | 386,709 | 136 s | 868 s |
| network share (M:) | 30,178 | 21 min | > 23 min (still running at the time of writing) |

The second scans were 6–8× slower with the same trees. The service was
enumerating steadily (about 3,000 directory operations per second, no errors);
the cause is not established. Those scans overlapped the elevated self-test's
disk activity and Everything's busy core, but Everything did no I/O. Folder
roots are rescanned from scratch after every service restart and every
`rescan_minutes` (default 360). Until a root's first scan finishes, queries
report it in `updating_stores` and return nothing from it.

## Limits of these measurements

- Everything's initial index time was not measured (it would need a restart).
- Everything's latency comes from `es.exe` and includes process start; ours is
  the pipe round trip from `pwindex`.
- Everything hung after the churn test, so parity was not re-run on the final
  build, and Everything's idle latency comes from before the hang only.
- One machine, one session, no repeated cold starts.

## Names on disk instead of in memory (IS22, 2026-12-26)

A prototype outside the service, on a copy of four NTFS volumes (12 million
names) and of the archive index (5.5 million names with implied folders). Names
are sorted by folder and cut into blocks of 4,096, each with the chain of folders
above it, so a branch is a run of blocks and a block can be searched alone.
Blocks are SQLite rows, compressed with LZ4: lowercase names, sizes, and
everything else in separate columns. 8 threads, 50 results, median of 3 to 9
runs. "First read": the file was dropped from Windows' cache before; "again": it
was in that cache. "In memory" is the present search on the same data.

| Search | In memory | Disk, again | Disk, first read |
| --- | --- | --- | --- |
| `readme` | 128 ms | 109 ms | 275 ms |
| `*.dll` | 222 ms | 97 ms | 253 ms |
| two characters | 163 ms | 114 ms | 243 ms |
| common letter in a folder of 52,000 | 55 ms | 9 ms | 19 ms |
| everything, largest first | 39 ms | 60 to 82 ms | 138 to 190 ms |
| archives only, `readme` | 74 ms | 44 to 54 ms | 109 to 128 ms |
| archives only, `*.dll` | 103 ms | 42 to 46 ms | 89 to 101 ms |

- Private memory: 1,143 MB with the present stores, 7 to 13 MB with the
  prototype. It has no cache, no recent changes and no service around it.
- Totals are equal in every search, and the first 50 names (sizes for the last
  sort) agree. For archives the prototype also counted the archives' own names;
  without them the totals are equal.
- On disk: 451 MB for the names (38 bytes each) plus 35 MB for the separate
  sizes, 148 MB for the archives' names. Without compression 1,037 and 435 MB,
  and slower. Blocks of 16,384 save 4 % and are written again at 2 to 2.5 times
  the cost.
- Searching the archive database as it is now, decoding every listing: 844 ms,
  first read 1,008 ms.
- Writing: from the volumes' journals, the blocks changed in each period. For
  the two busy volumes, with folder totals: 358 and 611 MB an hour when saved
  every minute, 115 and 145 every 10 minutes, 61 and 89 every 30; the quiet
  volumes at most 2 MB every 10 minutes. The busy volumes' journals held less
  than an hour, so this is a rough figure.
- Reading all listings into memory took 25 s; the prototype needs no such step.
- Memory that is neither names nor listings: each SQLite connection keeps up to
  16 MB of cache (archives and contents: two), and comparing the archives with
  the name index leaves 26 to 36 MB with the process after the first runs, not
  growing further over 30. That is about 60 to 70 MB of the 104 MB seen in the
  installed service; the rest is not explained yet.

Not measured: searches in full paths and regular expressions, searches while
changes are merged in, the database after weeks of rewriting, a slow disk.

## Archive listings read on demand (IS23, 2026-12-26)

This is the first build, with the images inside the database. The section after it
measures the build that replaced it; its search times are the current ones.

A private console instance of the release build, with the four local NTFS volumes
(12 million names) and a copy of the archive index (69,000 listings), beside the
installed release before it, which holds all listings in memory.

| Private memory of the instance | MB |
| --- | --- |
| After loading, before any search in archives | 759 |
| After 84 searches of everything, archives included | 819 |
| Cache full (64 MB) | 865 to 877 |
| Ten minutes after the last search | 769 |
| Of that, names of files and folders (until IS24) | 752 |

- What is neither names nor listings: about 18 MB, against about 104 MB in the
  installed service. The changes: SQLite's page caches are emptied every minute,
  and so is free memory the heap holds on to. Not separated: how much each saves,
  and what folder roots and days of running add; the instance ran 25 minutes
  without folder roots.
- Making the search images of all 69,000 listings took 8.9 s in the background,
  once. Before, every start read all listings into memory for 25 s. The archive
  database grew to 684 MB, images included.
- 14 searches, in archives only and with files, limited to the same volumes: the
  totals are equal, except a search by size that includes files still being
  written, whose size the installed service had read earlier. Hits with equal
  names can come in another order: by archive now, by order of loading before.
- Searching all archives: 63 to 235 ms, before 60 to 304 ms. Simple names take the
  same time; what no name can rule out (sizes, dates, `!e`) takes 150 to 200 ms
  instead of 60 to 75.
- Searching whole drives, archives only: 97 to 327 ms, before 145 to 423 ms with
  the two instances measured at the same time. With files 262 to 958 ms, before
  235 to 1186 ms. (A first build kept what it read of branches larger than the
  cache and took two to three times as long; it no longer does.)
- Searching one folder, time in the service, four folders with 550 to 5,600
  archives: 26 to 60 ms, before 77 to 105 ms; one with very many entries 111 to
  141 ms, before 346 to 352 ms.

## Search images in a file of their own (IS23, 2026-12-26)

Made-up data, not a real index: 69,000 archives in one folder root with 5.8 million
records (4.8 million entries and the folders they imply). Three private console
instances with the same data, side by side: all listings in memory (1.1.287), the
first build on demand, and this one. Time in the service in ms, archives only,
median of 5 rounds, with other work running on the machine. Totals and pages were
equal in all three.

| Search | In memory | First build | This build |
| --- | --- | --- | --- |
| `readme` | 89 | 380 | 123 |
| `ext:pdf` | 65 | 338 | 98 |
| `report ext:pdf` | 89 | 340 | 110 |
| `size:>100mb` | 35 | 377 | 95 |
| `size:>20kb` | 50 | 387 | 97 |
| `size:1..500` | 39 | 368 | 87 |
| `dm:2024` | 41 | 359 | 86 |
| `dm:2024-03-05` | 32 | 328 | 78 |
| `!e` | 59 | 376 | 101 |
| `!readme` | 110 | 422 | 112 |
| (everything) | 57 | 379 | 91 |
| `readme`, by size | 82 | 356 | 106 |
| `*.png`, by date | 100 | 345 | 110 |
| `regex:^a.*z$` | 169 | 383 | 164 |
| `path:part00 readme` | 354 | 579 | 265 |
| `crc32:` | 30 | 352 | 73 |

- Three to five times as fast as the first build for most searches. Names and
  extensions take 98 to 123 ms, in memory 65 to 100; the pattern and the path search
  are faster than in memory; what no name can rule out (sizes, dates, checksums,
  `!e`) takes 73 to 101 ms instead of 30 to 59.
- What remains: a search of everything reads and unpacks about 256 MB of images,
  and checks access to 69,000 archives, about 15 ms. Only holding the listings in
  memory would remove it, about 370 to 490 MB private memory with this data.
- Cause of the slow first build: SQLite took about 145 of 200 ms per thread when 16
  threads read images from the database at once.
- Not measured again: whole drives and the real index, which need administrator
  rights. The real index took less time than this data in the first build.

| Private memory, MB | In memory | First build | This build |
| --- | --- | --- | --- |
| Idle | 370 | 8.7 | 8.8 |
| List of archives held | 485 | 34 | 26 |
| After 48 searches of everything | 486 | 65 | 32 (peak 103) |
| Cache full (64 MB) | 488 | 167 | 124 (peak 143) |

On disk: 331 MB, 618 MB and 582 MB, of which the images file is 256 MB. Making all
images took 12.6 s in the background, once.
