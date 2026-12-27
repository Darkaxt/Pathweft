# Pathweft index service: pipe protocol, version 3

Pipe: `\\.\pipe\PathweftIndex` (local only; remote clients and network logons
are rejected; SYSTEM and the configured users, by default the user who ran
`install`, may connect).

## Framing

Each message is a 4-byte little-endian payload length followed by that many
bytes of UTF-8 JSON (at most 64 MB). The client sends one request frame and
reads exactly one response frame; a connection may carry any number of
request/response pairs in order. Times are Windows FILETIME values (100 ns
since 1601-01-01 UTC, 0 = unknown); sizes are bytes (-1 = unknown).

The service evaluates visibility with the caller's token, so the client must
allow impersonation: in C# create the stream with
`TokenImpersonationLevel.Impersonation` (or `Identification`). With
`Anonymous` the service cannot identify the caller and refuses the request.

## Requests

```json
{"op":"query","query":"*.cs path:\"D:\\Projects\\\"","offset":0,"count":100,
 "sort":"modified","descending":true,
 "match_path":false,"match_case":false,"whole_word":false,"regex":false,
 "visible_only":false}
{"op":"folder_sizes","paths":["D:\\Projects","C:\\Windows"]}
{"op":"file_kinds","paths":["D:\\Downloads\\setup.exe"]}
{"op":"status"}
{"op":"folder_add","path":"H:\\","rescan_minutes":360}
{"op":"folder_remove","path":"H:\\"}
{"op":"rescan","target":"C:"}
```

Query fields other than `query` are optional (defaults: offset 0, count 0 =
total only, sort `name` ascending, switches off, `visible_only` false). `count` is capped at 100,000;
an `offset` above 1,000,000 is refused. `magic:` and `mismatch:` terms, like
`content:`, return only files the caller may read; `file_kinds` gives a kind
only for files the caller may read.
Sort keys: `name`, `path`, `size`, `extension`, `created`, `modified`.

The expression language is the subset of Everything's syntax Pathweft uses
(SPEC IDX-05): space = AND, `|` = OR, `!` = NOT, `< >` grouping, `"..."`
quoting, `*`/`?` wildcards, substrings, terms containing `\` match the full
path, modifiers `path: nopath: case: nocase: ww: wfn: regex: file: folder:`,
`ext:a;b`, `size:` comparisons, `dm:`/`datemodified:` and `dc:`/`datecreated:`
dates, `parent:<folder>`, `magic:` and `mismatch:` (content kinds, below). `dm:`/`datemodified:` and `dc:`/`datecreated:` take `today`, `yesterday`,
`thisweek`, `lastweek`, `thismonth`, `lastmonth`, `thisyear`, `lastyear`, `YYYY`,
`YYYY-MM` or `YYYY-MM-DD` (`/` also accepted), a range `a..b` (both ends
inclusive) or `>`, `>=`, `<`, `<=`, `=` one of those. Days are local-time days
(daylight saving applied by Windows), weeks start on Monday, and an unknown time
never matches. `parent:<folder>` matches the folder's direct children only
(a drive, a folder-root path or a UNC root also works); a folder that is not
indexed matches nothing.
`ext:` matches files only (never folders); empty entries are ignored
(`ext:md;` = `ext:md`) and an `ext:` with no extension left is an error.
`!` may follow a modifier (`file:!x`, `path:!temp`): it excludes that term, and
the `file:`/`folder:` filter still applies. A `!` with no term directly after it
is an error. `path:wfn:"C:\"` (or a UNC root) returns the root itself; other
terms never return a volume root.
`content:` is described under version 2 below. Anything else (`dupe:` ...) is an
error, never a silently different result.

The service closes a connection that has been idle (no request, or a client
not reading its answer) for 2 minutes; reconnect and retry. An answer larger
than the 64 MB frame limit comes back as an error asking for a smaller `count`
or fewer `locations`. `folder_add` refuses a malformed path, a folder on an
NTFS volume that is already indexed, and a folder inside or around an existing
folder root.

## Response

```json
{"ok":true,"updating":false,"elapsed_us":812,"total":1234,
 "hits":[{"path":"D:\\Projects\\x.cs","visible":true,"folder":false,"size":2048,
          "modified":133700000000000000,"created":133600000000000000,
          "attributes":32}]}
{"ok":true,"sizes":[{"path":"D:\\Projects","size":123456789,"newest":133700000000000000,
          "files":5210,"dirs":431,"hidden_files":12,"hidden_dirs":0},{"path":"X:\\nope"}]}
{"ok":true,"kinds":[{"path":"D:\\Downloads\\setup.exe","kind":"html","label":"HTML","mismatch":"Windows program"},
          {"path":"D:\\Downloads\\new.bin","pending":true}]}
{"ok":false,"error":"..."}
```

`updating` is true while any store is loading, re-reading or scanning, and
`updating_stores` names them; the answer is what the index has at that moment.
A folder size is absent (`size` missing) when the folder is not indexed; it is
never reported as 0 in that case. `newest` is the newest modified time of the
folder and everything below it (COLS-06). `files` and `dirs` count everything
indexed below the folder at any depth (COLS-07); `hidden_files` and
`hidden_dirs` say how many of those are inside folders the caller cannot list
(all of them when the caller cannot list the folder itself), so a client can
tell an empty tree from one it is not allowed to see.

`status` returns `status`: version, protocol, pid, uptime, working set and
private bytes, the caller's SID, and per store: name, kind (`ntfs`/`folder`),
state (`loading`, `ready`, `reloading`, `scanning`, `waiting-for-user`,
`offline`, `error`), items, folders, journal ID, next USN, load time,
re-reads, applied changes, estimated memory, last error, owner (folders).
Optional since IS11: `memory` with the split of the estimate
(`records_bytes`, `names_bytes`, `key_map_bytes`), `dead_slots`, `free_slots`
and `unused_name_bytes`; absent from older services. Since IS13 `memory`
also has `freed_shared_name_bytes`: bytes of names from the load or the last
compaction that records stopped using since, an upper bound of what a
compaction would return from them (other records may still use some); 0 or
absent from older services.

## Visibility flag

Every match is returned. Each hit carries `visible`: whether the caller may
list its parent directory (`FILE_LIST_DIRECTORY`, evaluated with `AccessCheck`
on the caller's token, cached per caller and NTFS security ID for 15 minutes).
Entries of folder roots added by another user are `visible: false`. The client
decides what to show; `"visible_only": true` drops the others before counting
and paging, so `total` and pages stay consistent when the client filters.

Folder sizes are always the administrator view: the recursive size of
everything indexed below the folder, including folders the caller cannot open.
This is what disk analysis needs to find problem folders.

## Content kinds (COLS-07)

The service reads the first 512 bytes of each file on NTFS volumes in the
background (at background priority, a few hundred files a second, pausing while
the CPU is busy; offline, cloud and reparse files are skipped) and keeps what
the content is: `exe`, `elf`, `macho`, `zip`, `pdf`, `html`, `png`, `text` and
so on, `binary` for data it does not recognise and `empty` for 0 bytes. A kind
is kept while the file's size and modified time stay the same, and is saved
per volume across restarts.

`file_kinds` returns, for each path, `kind` (the id), `label` (what Pathweft
shows) and `mismatch` (what the extension names, when the content is something
else: an `.exe` that holds HTML has `"mismatch":"Windows program"`). Only
files whose folder the caller may list get a kind. A file the index has no kind
for yet is read at once, as the caller, for up to 200 ms per request; the rest
come back `"pending":true` and can be asked for again later.

In queries, `magic:html` matches files whose content is HTML; `magic:` takes a
kind id or a family (`program`, `archive`, `document`, `image`, `video`,
`audio`, `text`, `font`, `database`, `shortcut`, `binary`, `empty`), several
separated by `;`. `mismatch:` matches files whose extension names another family
than their content. Files without a kind yet match neither.

## Clients

- Rust: `pathweft_index::client::Client::connect(timeout)?.request(&Request::Status)`.
- C ABI (`pathweft_index.dll`): `int32_t pwi_request(const char *pipe_or_null,
  const char *request_json, uint32_t connect_timeout_ms, char **response)` and
  `void pwi_free(char *response)`.
- C# without the DLL:

```csharp
using var pipe = new NamedPipeClientStream(".", "PathweftIndex", PipeDirection.InOut,
    PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation);
await pipe.ConnectAsync(2000, ct);
byte[] body = JsonSerializer.SerializeToUtf8Bytes(new { op = "query", query = "*.pdf", count = 50 });
await pipe.WriteAsync(BitConverter.GetBytes(body.Length), ct);   // little-endian on x64
await pipe.WriteAsync(body, ct);
var len = new byte[4]; await pipe.ReadExactlyAsync(len, ct);
var reply = new byte[BitConverter.ToInt32(len)]; await pipe.ReadExactlyAsync(reply, ct);
using var doc = JsonDocument.Parse(reply);
```

## Version 2: content index (SPEC IDX-15..19)

`status.protocol` is 2. A version-1 service answers these ops with
`bad request: unknown variant`; clients check the protocol first.

```json
{"op":"content_scope_add","path":"D:\\Docs"}
{"op":"content_scope_remove","path":"D:\\Docs"}
{"op":"content_scopes"}
{"op":"content_next","count":50,"version":3}
{"op":"content_put","id":17,"version":3,
 "read":{"size":2048,"modified":133700000000000000},
 "after":{"size":2048,"modified":133700000000000000},
 "chunks":[{"location":{"line":1,"column":1,"offset":0},"text":"first lines ..."}],
 "final":true}
{"op":"content_fail","id":18,"version":3,"read":{"size":1,"modified":1},
 "error":"encrypted PDF","unsupported":false}
{"op":"content_state","folder":"D:\\Docs"}
{"op":"content_status"}
{"op":"query","query":"content:invoice ext:pdf","count":50,"locations":5}
```

Replies:
- `content_next`: `{"ok":true,"files":[{"id":17,"path":"D:\\Docs\\a.txt","size":2048,"modified":...}]}`.
- `content_scopes`: `{"ok":true,"scopes":[{"path":...,"added":...,"reconciled":...,"error":null}]}`.
- `content_state`: `{"ok":true,"files":[{"path":...,"state":"current","indexed":...,"error":null}]}`.
  States: `pending`, `current`, `stale`, `failed`, `unsupported`, `unavailable`.
- `content_status`:
  `{"ok":true,"content":{"scopes":[{"path":...,"files":N,"pending":N,"current":N,"stale":N,"failed":N,"unsupported":N,"unavailable":N,"reconciled":...,"error":null}],"store_bytes":N,"waiting":N}}`.
- Query hits from a query with `locations` carry `"locations":[{...}, ...]`:
  the stored location objects of up to that many matching chunks.

`content:` arguments:
- `content:word`: the word.
- `content:pre*`: a prefix.
- `content:"two words"`: a phrase.
- A bare `content:two words` takes only `two`; quote phrases.

`content_next` leases each file it hands out for 10 minutes. `content_put` is
accepted only while that lease lasts (an error otherwise; the file is handed
out again), and a file id is never given to another file, even after its file
left the scope.

Matching is case- and diacritic-insensitive. Content matches the caller cannot
read are dropped (IDX-18). A query with `content:` on an instance without a
content index is an error.

Locations are whatever the worker sent. Pathweft's convention:
- text: `{"line":N,"column":N,"offset":bytes}` (1-based line);
- Office and PDF: the Craft fields plus `"engine":1`.

## Version 3: archive contents (SPEC IDX-22..25)

`status.protocol` becomes 3. Older services answer these ops with
`bad request: unknown variant`; clients check the protocol first.

```json
{"op":"archive_scope_pause","path":"Y:\\","paused":true}
{"op":"archive_scopes"}
{"op":"archive_next","count":20,"version":1}
{"op":"archive_begin","id":17,"lease":"5f0c...","version":1,
 "read":{"size":52428800,"modified":133700000000000000}}
{"op":"archive_put","id":17,"lease":"5f0c...","seq":0,"entries":[
 {"stored":"docs/report.pdf","path":"docs\\report.pdf","size":2048,"packed":1100,
  "sum":{"algo":"crc32","value":"9ae0daf8"},
  "modified":133700000000000000,"zone":"local"},
 {"stored":"docs/","path":"docs","folder":true},
 {"stored":"../x.dll","path":"x.dll","size":10,"flags":["unsafe"]}]}
{"op":"archive_commit","id":17,"lease":"5f0c...","batches":1,
 "after":{"size":52428800,"modified":133700000000000000},
 "outcome":"partial","skipped":2,"error":"2 entries without a name"}
{"op":"archive_state","folder":"X:\\Downloads"}
{"op":"archive_status","version":1}
{"op":"query","query":"report ext:pdf","count":50,"archives":"include"}
{"op":"query","query":"crc32:9ae0daf8 size:2048","count":50,"archives":"only"}
```

Replies:
- `archive_next`: `{"ok":true,"archives":[{"id":17,"lease":"5f0c...","path":"X:\\a.7z","size":52428800,"modified":...,"cloud":false}]}`.
  Volumes come before folder roots, small archives before large ones. With
  nothing to hand out: `{"ok":true,"archives":[],"retry_after":2700}`, the seconds
  until a busy archive or an ended lease is due. `retry_after` is absent when
  nothing is due; new or changed archives can still appear, so ask again after a
  minute or more either way.
- `archive_begin`: `{"ok":true,"limits":{"entries":200000,"path_bytes":67108864,"batch":5000,"path_chars":32767}}`.
- `archive_put`: `{"ok":true,"entries":N}`, the number accepted so far.
- `archive_commit`: `{"ok":true,"state":"current"}`, or `stale` when the archive
  changed while it was read or the index has another size or time for it (it is
  handed out again after 10 minutes, or once the index sees it change).
- `archive_scopes`: as `content_scopes`, plus `"paused"`. The service keeps the list
  itself: every indexed volume and local folder root. `archive_scope_add` and
  `archive_scope_remove`, up to 1.1.277, are gone (`bad request: unknown variant`).
- `archive_state`: `{"ok":true,"archives":[{"path":...,"state":"current","outcome":"complete","entries":N,"skipped":0,"indexed":...,"error":null}]}`
  for the archives directly in the folder.
  States: `pending`, `current`, `stale`, `online_only`, `unavailable`.
- `archive_status`: `{"ok":true,"archives":{"scopes":[{"path":...,"archives":N,"pending":N,"current":N,"stale":N,"online_only":N,"unavailable":N,"entries":N,"paused":false,"reconciled":...,"error":null}],"outcomes":{"complete":N,"partial":N,"truncated":N,"names_encrypted":N,"unreadable":N},"store_bytes":N,"memory_bytes":N,"cache":{"listings":N,"bytes":N,"limit":67108864,"expiry_seconds":600},"waiting":N,"extensions":["zip","7z","rar","cbz","cb7","cbr"]}}`.
  Searches read listings from disk. `cache` is what is held in memory: the
  listings of folders and archives that searches were limited to, until nobody
  searched them for `expiry_seconds`; `memory_bytes` is that plus the list of
  archives, itself held only while archives are searched.
  `waiting` counts the archives `archive_next` would hand a worker of the same
  `version`, now or once due. Without `version` (up to 1.1.287) it leaves out
  those only a newer worker reads again.

Worker rules:
- `"cloud":true` marks an archive on a folder root such as Google Drive, where
  reading downloads data: list these one at a time, reading only what the
  listing needs, and never copy the archive first.
- Order: `archive_next`, `archive_begin`, `archive_put` with `seq` 0, 1, 2 ...,
  `archive_commit` with the number of batches. An archive without entries needs
  no `archive_put`. `archive_begin` again starts the listing over.
- `outcome`: `complete`, `partial` (with `skipped`), `truncated`,
  `names_encrypted`, `unreadable`, `busy`. The last three take no batches.
- The lease starts with the `archive_next` answer and lasts 10 minutes; each
  accepted `archive_begin` and `archive_put` renews it. Afterwards, or with
  another token, `archive_begin`, `archive_put` and `archive_commit` answer
  `{"ok":false,"error":"the lease on archive 17 has ended"}` and the archive is
  handed out again: drop it and call `archive_next`. Ask for few archives at a
  time, one when they are `cloud`.
- What is `partial` or `unreadable` goes to a later worker with a higher
  `version` again. A set without its last volume is `partial`, also with 0 batches.
- `path` may be omitted when it is `stored` with `/` replaced by `\` and no
  trailing separator. `flags`: `encrypted`, `link`, `unsafe`, `duplicate`.
- `sum.algo`: `crc32` (8 hex digits) or `blake2sp` (64). Leave `sum` out when
  the archive has none; do not send a 0 for a missing checksum.
- `modified` is a FILETIME. With `"zone":"local"` it holds the stored wall-clock
  time unconverted (zip DOS times); with `"utc"` (default) it is real UTC.

Hits inside an archive have the usual fields plus `archive`:

```json
{"path":"X:\\a.7z\\docs\\report.pdf","visible":true,"folder":false,"size":2048,
 "modified":133700000000000000,"created":0,"attributes":0,
 "archive":{"id":17,"path":"X:\\a.7z","size":52480,
  "modified":133800000000000000,"stored":"docs/report.pdf","index":0,
  "sum":{"algo":"crc32","value":"9ae0daf8"},"zone":"local","flags":[]}}
```

`archive.id` is the id from `archive_next`, not an NTFS file ID. `index` counts
the entries in the order the worker sent them, so duplicate paths stay apart; it
is absent for a folder the archive only implies, as is `stored`. `modified` in a
hit is always UTC; `"zone":"local"` says it was converted from local time.
`archive.size` and `archive.modified` are the size and modified time (FILETIME,
UTC) the archive file had when this listing was read, not what it has now: if the
file differs, the hit is from an older version of it. Both are absent when the
archive changed while it was being read; the hit then says `"unstable": true`,
and a client refuses to open it, as its listing may belong to no version of the
archive at all. An older service sends neither the stamp nor `unstable`.
A client that opens a hit re-reads the archive and must not trust `stored` as a
file system path.
