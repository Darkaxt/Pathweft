# Downloads for other programs (S251)

DL-30 and DL-31 of [DOWNLOADS.md](DOWNLOADS.md) in detail: a local program hands links to Pathweft's downloads and follows them, without a chat. Owner (2026-12-24): "since you are gating everything behind the approval "gate", you may as well include a whitelist so I can authorized [a program] to work without my supervision".

From 1.1.292 a program can do everything the Downloads page can: PROG-13 to PROG-27 in [DOWNLOADS-PARITY.md](DOWNLOADS-PARITY.md), with "Full requests" below. The table holds for requests without `"full": true`, which are answered as before.

## Requirements

| ID | Requirement |
| --- | --- |
| PROG-01 | The command. `Pathweft.exe --downloads` reads one JSON request from its input and writes one JSON answer, one line, to its output; it opens no window except a review. It starts the downloads service when it does not run. While Downloads is off the answer is `unavailable`. A request with an unknown member, a wrong type or another protocol number is `bad_request`, and nothing is done. |
| PROG-02 | What can be asked: `capabilities` (version, protocol, limits, the sites Pathweft has a host for, and for a program with a key its folders), `find` (what links lead to: name, size, whether it is there; adds nothing), `submit`, `status`, `pause`, `resume`, `cancel`. |
| PROG-03 | A submission: up to 256 http, https or ftp links, one folder with a full path, and a key the program chooses. The same key with the same links and folder gives the same submission, also after a restart and when the first answer was lost; it never adds a second download and asks no site again. The same key with other links or another folder is refused. Magnets, torrent files and downloads through TorBox need a full request. |
| PROG-04 | All or nothing. When a link is gone or leads to no file (a page without one, an error, a site that does not answer), nothing is added and the answer names it, unless the request says `"partial": true`. |
| PROG-05 | The state of a submission and of each of its files: waiting, downloading, paused, needs_owner (a CAPTCHA waits), complete, failed, cancelled, uncertain; with name, size, bytes done, speed, the path of the file, the error, `with_account` (whether the download used the saved site account), and for a waiting file the time of its next try when there is one. It survives a restart of the service, of Pathweft and of Windows, and follows a file whose link Pathweft had to renew. |
| PROG-06 | Nothing is tried again by itself after an outcome that is not known. A file whose adding was cut off (a crash, a lost answer of the engine) is `uncertain` and stays so; only a new submission with a new key adds it again. |
| PROG-07 | Pause, resume and cancel act on one submission, or on the files of it that are named. Resume also tries a failed file again. Cancel keeps what was downloaded so far. A file of a torrent is paused, resumed and cancelled by itself, and when another submission wants it too it goes on until both have paused it, while the answer about this submission says `paused` (TORR-08). Files that share one download in another way (a link list) are paused and resumed together: named only in part, nothing changes and the answer names the others. What the owner chose himself or another program uses too is paused or resumed only with the owner's word, and cancel only takes this submission's part off. A program with a key reaches only its own submissions. |
| PROG-08 | The review. A program without a key, or a submission outside the program's folders, opens the review window: the program's name as it gives it, the program that started the command with its path, the files with sizes, the folder and why it asks. It offers "Allow … to download without asking", off at first; switched on, it shows the folder this holds for, with everything in it. Apply closes the window once the change went through; a change that failed stays on the screen with its reason (owner, 2026-12-24). Closed or unanswered for 10 minutes, nothing is added. With `"review": "never"` no window opens and the answer is `needs_owner`. A second request with the same key while its window is open does not open another. |
| PROG-09 | Allowed programs. Allowing makes a key that the answer carries once; Pathweft keeps only its SHA-256. Settings, Internet, Downloads lists the allowed programs with their folders, which can be added and removed; Remove ends the program's access at once, also for submissions it made. The section shows only while there is one. No request and no agent tool changes the list. |
| PROG-10 | An allowed program adds without a review only when every link is one Pathweft's own resolver knows and the folder lies inside one of its folders by its real path (DL-11's test). A link to a .torrent or .metalink is saved as a file, unless a full request says `"torrents": "start"`. |
| PROG-11 | Trying it without a network. `"dry_run": true` with `submit` checks the request, the key and the folder, says whether a review would open, asks no site and adds nothing. The answers in this document are the ones the scenario checks. |
| PROG-12 | Folder patterns. A folder of an allowed program may hold `*` in its name, for example `D:\Staging\Job-*`: every folder it matches counts as one of the program's folders, with what is inside them. `*` stands for any part of one folder's name and never for a backslash. A pattern is typed in Settings; one that is no full path, or would open a drive, Windows, the installed programs or the user's own folder, is refused with the reason and asked for again. Matching uses the real path as PROG-10 does. (Owner, 2026-12-24: "Can we also enable folder patterns?") |
| PROG-28 | Agents. The MCP tool `download_request` takes the same full requests, without `protocol`, `full` and `program`. Reading the list and details is free, as with `downloads_list`; every change opens the review window, which does not offer to allow the agent (PROG-09). `downloads_list` has a torrent once with its `files`; `download_status`, `download_pause`, `download_resume` and `download_remove` take the id of a file too, and `download_add` of a torrent that is in the list says in the review and in `joined` how many files are added and how many were there. |

Where it applies (S283): the window has all of it already and is the original. This command: PROG-13 to PROG-27. The MCP tools: PROG-28. A submission after a restart of the service, a lost answer or a retry: Contracts 2 to 4 of [DOWNLOADS-PARITY.md](DOWNLOADS-PARITY.md). Links from a browser, New → Download and a torrent's Download here open the window's Add box. Automations and Other PCs have no downloads, and a settings backup leaves the settings of the services with the services, so there is nothing to match.

Ruling: the key keeps programs apart and keeps the owner's choice; it is no wall against a hostile program of the same Windows user, which can read the service's files anyway - the same holds for every program the user starts.
Ruling: the folder offered is the one above the first name that looks made for one job (it starts with a dot, is a GUID or 12 and more hexadecimal digits), else the folder itself; the owner can choose any folder around it, but no drive, not Windows, the programs or his own user folder - four permissions given on 2026-12-24 each held for one job's folder and none was used again - offered too wide, a program could write more places than meant, so the window shows the folder.
Ruling: right under a drive, the user's folder and the like, the first name of a pattern needs three letters or more besides `*` - `D:\*` or `C:\U*` would say nothing about which folders are meant - a shorter name has to be allowed as a plain folder. A pattern never matches the user's folder or one around it, whatever its letters.
Ruling: the review offers plain folders only, patterns are typed in Settings - one submission shows one folder, and which part of its name changes would be a guess.
Ruling: `status` of a submission made without a key needs only its id, which cannot be guessed; pausing, resuming or cancelling it opens the review.
Ruling: the service keeps the last 1,000 submissions; older finished ones are forgotten, and their keys with them.
Ruling: when the service's record of submissions is damaged it is set aside and a new one begun, as for links.json; a program then gets `unknown_submission` for old ones.

Review focus: two requests with the same key at the same moment; the service killed while it adds; a file whose link expires half way and one that Byparr adds again; a program removed from the list while its download runs; a request piped from PowerShell (byte order mark, no console).

## The command

```text
echo {"protocol":1,"request":"capabilities"} | "C:\Program Files\Pathweft\Pathweft.exe" --downloads
```

Input and output are UTF-8; a request is at most 1 MB. A submission can take a few minutes, because each link is looked at first, and up to 10 more while a review is open: do not stop the command early, and when it was stopped, send the same request again.

| `state` | Exit code | Meaning |
| --- | --- | --- |
| `ok` | 0 | Done; the answer holds what was asked. |
| `refused` | 1 | Not done. `reason` is one of the words below, `message` says it in a sentence. |
| `needs_owner` | 1 | A review would be needed and the request said never, or one is already open for this key. |
| `declined` | 1 | The owner closed the review or did not answer. |
| `bad_request` | 2 | The request was not understood. |
| `unavailable` | 4 | Downloads is off, or the service does not answer. Nothing was done. |
| `uncertain` | 5 | The answer of the service was lost. Send the same request again, with the same key: it is not added twice. |

`reason`: `not_allowed` (the key is not, or no longer, on the list, or the submission is another program's), `key_used` (the key belongs to other links or another folder), `links_gone` (gone, no file behind them, or they could not be looked up, for example because the proxy cannot be used; with `links`, whose `detail` says which), `nothing_found`, `not_supported`, `too_many`, `unknown_submission`, `not_added`.

### Requests

Every request may carry `"program": {"name": "Example", "key": "pwp_…"}`; `submit` and changes need at least the name. The key is left out until the program has one.

```json
{"protocol":1,"request":"capabilities"}
{"protocol":1,"request":"find","links":["https://files.example/set.part1.rar"],"password":"optional, for a protected share"}
{"protocol":1,"request":"submit","program":{"name":"Example"},"key":"set-42","folder":"D:\\Staging\\set-42","links":["https://files.example/set.part1.rar","https://files.example/set.part2.rar"],"partial":false,"review":"ask","dry_run":false}
{"protocol":1,"request":"status","program":{"name":"Example","key":"pwp_…"},"submission":"sub-…"}
{"protocol":1,"request":"status","program":{"name":"Example","key":"pwp_…"},"key":"set-42"}
{"protocol":1,"request":"pause","program":{"name":"Example","key":"pwp_…"},"submission":"sub-…","files":[1]}
```

`"mirrors":true` in the answer to `capabilities` (1.1.284; mirrors work from 1.1.283): several links of one file in one submission are one file with mirrors ([DOWNLOADS-MIRRORS.md](DOWNLOADS-MIRRORS.md), DL-35). The name without case, the folder and the size must agree; a space and an underscore differ. `files` lists files, not links. A gone link refuses the submission also when it would have been a mirror: send mirrors with `"partial":true` and check that every file expected is in the answer.

A share or a page can hold many files: `find` gives each with its own `url`, and submitting those takes exactly the files chosen. The `url` of a Mega link comes back without its key (1.1.290): put the key of the link you had behind it again, as `https://mega.nz/file/<id>#<key>` or, for a file of a folder, `https://mega.nz/folder/<id>#<key>/file/<node>`. `resume` and `cancel` look like `pause`; without `files` they mean the whole submission. `status` by the submission's `key` needs the program's own key; without one, ask by `submission`.

### Answers

```json
{"protocol":1,"state":"ok","version":"1.1.274","folders":["D:\\Staging"],"allowed":true,"max_files":256,"mirrors":true,"schemes":["http","https","ftp"],"hosts":[{"name":"MediaFire","sites":1}]}
{"protocol":1,"state":"ok","files":[{"url":"https://files.example/set.part1.rar","name":"set.part1.rar","folder":null,"size":1048576,"found":"online","host":"Direct link","detail":null}],"note":null}
{"protocol":1,"state":"ok","repeated":false,"program":{"name":"Example","key":"pwp_…"},"submission":{"id":"sub-…","key":"set-42","folder":"D:\\Staging\\set-42","created":1798070400,"state":"downloading","files":[{"number":1,"url":"https://files.example/set.part1.rar","name":"set.part1.rar","state":"downloading","size":1048576,"done":524288,"speed":131072,"path":"D:\\Staging\\set-42\\set.part1.rar","error":null,"note":null}]}}
{"protocol":1,"state":"refused","reason":"links_gone","message":"Nothing was added: 1 of 2 links is gone.","links":[{"url":"https://files.example/set.part2.rar","name":null,"detail":"HTTP 404"}]}
{"protocol":1,"state":"ok","dry_run":true,"review":true,"message":"This program is not on the list of allowed programs."}
```

`program` with a `key` stands in the answer to `submit` only when the owner has just allowed the program, whatever became of the files: keep it, it is not shown again. `account_trouble` stands in the answer to `submit` only when a saved sign-in needs attention (with the way to Settings), and is absent otherwise. Each file in `submission.files` carries `with_account` (boolean: whether it used the saved site account). A program that lost its key asks without one; allowing it again gives a new key, and its earlier submissions stay its own. The state of a submission is the first of these that holds for any of its files: uncertain, needs_owner, downloading, waiting, paused, failed, cancelled, complete. `note` says in words what a file waits for, `error` why it failed. In the answers of `find` and in the `links` of a refusal `retry_at` (Unix seconds, 1.1.290) is when the site wants to be asked again. In a submission `retry_at` is set only for a `waiting` file with a future automatic attempt or check. A `failed` file is not tried again until the owner or the program resumes it, and `needs_owner` ends only with the owner's answer. `path` is set once the file has its final name; a file is whole only when its state is `complete`. The answer to `pause`, `resume` and `cancel` is the submission after it, with `errors` (`[{"number":1,"message":"…"}]`, empty when all went well) in place of `repeated`. A dry run of something submitted before answers with `"review": false`. Unknown members may be added to answers later.

A waiting TorBox file can also include `phase`: `remote_fetching` (processing remotely, not local payload), `remote_wait` (no remote rate or scheduled deadline), `retry`, or `recheck`. Its state stays `waiting`. For a timed action, use the existing absolute `retry_at` with the separate `note` reason; a `retry` or `recheck` phase without a future `retry_at` means the action is due, not that the file is waiting for a turn. Ordinary queue and choice waits have no such phase.

For a saved torrent or web download that TorBox previously accepted, disappearance is a recovery hold, not an ordinary failure. Pathweft keeps the saved identity, local work, and existing shared requests with their choices, pauses, and destinations. `remote_missing` means the association has not been restored; a queue entry can indicate presence, but supplies no file list. `remote_recovered` means a complete list unambiguously identified the saved item and the association was restored; work is still held. Neither reconciliation nor ordinary `resume` releases this hold, starts files, resubmits the job, or switches to direct downloading. Older stores can retain the specific missing-item reason without enough identity to match, and previously detached shared requests are not reconstructed.

## Full requests

`"full": true` in a request gives a program what the Downloads page has. `capabilities` lists in `can` what this Pathweft knows; without `full` in it, only the requests above work. Unknown members are refused, so nothing is left out in silence.

What the owner allows a program besides its folders stands in `rights` of a full `capabilities`: `torbox` (use the account), `upload` (torrents send to others while they run) and `all` (every download and the settings). Each is off at first and is switched on in the review window or in Settings, Downloads, Allowed programs. What goes beyond them opens the review window, or answers `needs_owner` with `"review": "never"`. Three things are asked each time: turning Downloads on, a rule in Control D, and deleting files without the right `all`.

### Find, choose, submit

```json
{"protocol":1,"request":"find","full":true,"file":"D:\\Staging\\pack.torrent"}
{"protocol":1,"request":"find","full":true,"text":"any text with links, also magnet links","wait":false}
{"protocol":1,"request":"find","full":true,"session":"…","from":500}
{"protocol":1,"request":"submit","full":true,"program":{"name":"Example","key":"pwp_…"},"key":"set-43","folder":"D:\\Staging\\set-43","session":"…","take":[{"source":"…","files":[1,3]}],"start":"paused","options":{"download_limit_kb":500}}
{"protocol":1,"request":"submit","full":true,"program":{"name":"Example","key":"pwp_…"},"key":"set-44","links":["magnet:?xt=urn:btih:…"],"choose_files":true}
{"protocol":1,"request":"change","full":true,"program":{"name":"Example","key":"pwp_…"},"submission":"sub-…","take":[{"source":"…","files":[2]}]}
```

- `find` takes one of `links` (up to 500: http, https, ftp, sftp, magnet), `text`, `file` (the full path of a .torrent, .metalink, .meta4, .dlc, .ccf or .rsdf) and `session`, or `again` with the id of a download in the list. It answers with a `session`, which is kept for 30 minutes, and for each link its `source`, name, size, `found`, `can_take`, `mirror`, `torbox` and the `files` inside a torrent or link list. `"wait": false` answers at once with `done`, `checked` and `total`; ask again with the session. `"forget": true` ends it; `forgotten` is false when it was no longer there, and links a web page has sent are dropped with that, which takes `program` and the right `all` or the owner's word. `"torbox": true` also asks the account what it has ready: `torbox_ready` is null where it was not asked or did not answer.
- Long lists (1.1.295; `from`, `keep` and `fresh` in `can`): an answer has at most 500 links. `links_total` says how many there are, and `next_from`, unless it is null, is the `from` that gives the next part with the same `session`; `chosen` above the links counts all of them. A shared folder of Mega is kept for some minutes (setting `mega.folderMinutes`); `"fresh": true` asks the site again. In a link, `chosen` is false for what is there instead of a place in a shared folder that is gone; it is added only by name, with `take`. `taken` is true for one that was submitted from this list before.
- `submit` takes a `session` with `take`, or `links`, `text` or `file` as they are. `files` in `take` are the numbers `find` gave; a torrent or link list needs them, also one behind a link that is started. Without `take` everything found is taken whole; more than 500 files are refused with `too_many`, never cut off. `"keep": true` with a `session` and `take` keeps the list for another submission with its own `key`: each file once, a second time is refused with `taken_already`. A list that is kept belongs to the program that took from it. For a linked one send `"choose_files": true` and name its files with `change`. `"torrents": "start"` starts a link to a torrent or metalink instead of saving it. `"torbox": true` sends what TorBox takes through it. `"choose_files": true` holds a torrent until `change` names its files, see "Waiting for a choice of files" below. Without `folder` the download folder of the settings holds, with its rules by file type; `"subfolders": true` makes one for each package. `start` is `now`, `next` or `paused`.
- `options`: `name` (one file), `connections`, `download_limit_kb`, `upload_limit_kb`, `referer`, `user_agent`, `cookies`, `headers` (a list of `Name: value`), `checksum`, `sign_in` (`{"user":"…","password":"…"}`, saved for the site; for Mega it is checked once on save and reports any trouble in `account_trouble`), and for torrents `seed_ratio`, `seed_minutes`, `max_peers` and `piece_order` (`default`, `sequential`, `rarest-first`, `random`, `longest-sequence`, `priority` or `geometric`).

### Select one exact member in the initial submission

`torrent_select` in `can` advertises this input, independently of the `torrent_paths` output capability.

```json
{"protocol":1,"full":true,"request":"submit","program":{"name":"Example","key":"pwp_…"},"key":"exact-1","links":["magnet:?xt=urn:btih:…"],"torrent_select":{"path":"Set/B/report.bin","size":4096}}
```

- Give one magnet in `links` or `text`, or an absolute `.torrent` path in `file`. No `find` is needed. If you already have a `session` and the torrent's `source`, send `take: [{"source":"…"}]` with the selector; no member numbers are needed.
- `torrent_select.path` is the exact case-sensitive `torrent_path`, relative to the torrent, not the output folder. Use `/`, no empty, `.` or `..` segments, and no backslash, colon or control characters. Dot-prefixed names are allowed. Paths are not normalized and patterns are not expanded. Optional `size` is a nonnegative integer in bytes.
- Do not combine the selector with `choose_files: true`, numbered or whole-torrent choices, or a magnet's `so=` selection. The review shows the intended member and any expected size, not the whole torrent. Folder, start, TorBox and upload permissions still apply.
- The submission receipt gives an ID without needing a second `change`/`take`. Follow it with `status`: payload stays held while the service verifies the member. A missing or ambiguous path or a size mismatch fails rather than downloading a substitute. When TorBox only offers the whole archive, any direct fallback must be allowed to upload and still selects only the verified member. The desktop reports verification or failure, and does not offer a file chooser or start controls on an engine hold owned by the exact selection.
- An older local downloads service cannot accept an exact selection. Both preview and Apply use a dedicated internal method; if the service does not support it, the request fails rather than falling back to an ordinary add.
- MCP `download_request` accepts the same selector inside its nested `request` object. Omit `protocol`, `full` and `program` there; Pathweft supplies them and requires Apply for the submission.

### Waiting for a choice of files

`torrent_choice` in `can` (1.1.297) says that this holds.

- A torrent submitted with `"choose_files": true` has one file in its submission until its description is there. Then the state is `choose_files`, also after a restart, and `files` of `status` holds every file of the torrent with its `number`, `file`, `name` and `size`. The list is never cut off; a torrent can have more than 20,000 files. An answer that is only just being read says `waiting` with the note "Its files are being read"; ask again. When TorBox has the torrent only as one packed archive (1.1.302), it is fetched on this PC instead, as after any refusal of TorBox, and its own files are listed; without the right `upload` it fails and the error says so.
- A file is meant by its `number`, not by its place in `files`: after a choice the list has only the chosen files, each with the number it had before. A number that a submission has given out once never means another file, also after a restart. A submission of one torrent counts from 1; with several links the numbers of a torrent's files begin above those that were given out before, so take them from the last answer.
- Choose with `change` and `take`: `source`, and in `files` the `file` numbers, as many as you like. Afterwards the submission has only the chosen files and the download goes on. Another choice later works the same way. For a file of a link list `take` means its `list_file` (1.1.301), the number in the list; once the choice is made its `file` is the number in its torrent, and null while that is not known or when it is in none. With `take` a `change` can give `options`, `queue` or `start` for `files` in the same request: these are the numbers from before the choice, and one that was not chosen is an entry in `errors`.
- A number that is not there or was not chosen is refused with `unknown_submission` and named in `message`, and nothing is changed. While the files of a torrent are not known yet or could not be read a number is refused with `not_ready` ("Its files could not be read; ask again").
- Until then a single file is nothing by itself: `pause`, `resume` or `cancel` with the numbers of some of the files answers "Its files are still to be chosen" in `errors`. Without `files`, `pause` and `cancel` mean the torrent, and `cancel` takes it off the list; `resume` of the `source` answers the same error, as its files are chosen with `change`.
- Listed TorBox candidates are not committed files. In full submission status, `choice_actor: "requesting_program"` identifies these rows while they wait for `change` with `take`. Downloads lists the candidates but has no desktop chooser for them. The torrent or folder's Size excludes the candidates until chosen; a candidate's own size is descriptive. Seeing the candidates does not confirm that any choice was received.
- `resume` with `"all": true` leaves such torrents waiting, and one entry of `errors` without a `download` says how many, or that it could not be read. With several `downloads` each held download is named in `errors`. Desktop Resume keeps TorBox candidates held, including when a candidate row is selected by itself. A local torrent still offers its desktop file chooser and an explicit whole-download action. To choose only some files from a program, use `change` with `take`, not `resume`. Files that are already in the folder and were not chosen are never deleted by a choice; space that an earlier version reserved for them stays until somebody deletes it, and the size of such a file says nothing about its content.

### One torrent, several programs

The list has one download for a torrent, whoever asked for it. A program notices nothing of that: its submission has its own id, files, numbers and folder.

- `complete` means that this file is complete and checked and lies in the folder of this submission, whatever the rest of the torrent does. Wanted at two places, a file is fetched once and copied to the second.
- `cancel` takes away the files that no other submission wants and the owner did not choose himself. With `delete_files` the same files are deleted; the others are in `kept`.
- `download` is the id of the torrent's row in the list; the files of one torrent have the same. Limits, options and the place in the queue are those of the whole torrent.
- `file_ids` in `can` (1.1.301): a file of a torrent has an id of its own, `<download>#<number>`, for example `0123456789abcdef#3`, with the number it has in the torrent, from 1. In the list a torrent stands once, and `torrent_files` has its chosen files, each with `id`, `name`, `folder`, `size`, `done`, `priority` and `state` (`waiting`, `active`, `paused`, `complete`, `error`); `files` stays the number of them. A torrent whose files TorBox fetches stands once too, as `torbox:<number>`: its `torrent_files` are downloads with ids of their own, and its own id in `downloads` means all of them. `torrent_files` is null for anything else.
  - `pause`, `resume`, `cancel` and `details` take such an id in `downloads`, and `find` takes it in `again`; the id without a number means the whole torrent. `details` of a file is its row with `torrent_id`.
  - `change` with `options`, `queue`, `start` or `files` is for the whole torrent and refuses the id of a file with `whole_torrent`. A number that is not there or not chosen is refused with `unknown_download`, and `message` names the files that are there.
  - `cancel` with `delete_files` deletes the file only when nobody else, another submission or the owner, uses the torrent; otherwise it stays on the disk and stands in `kept`.
- `torrent_paths` in `can` (1.1.301) says that each file of a full submission has these two, also in state `complete`, after a restart and when the list no longer has the download:
  - `torbox`: true when it came through TorBox, false when it did not, null only when that was never known, as before the way is settled.
  - `torrent_path`: its path inside the torrent exactly as `find` gives it, with `/`, on both ways and whatever its name in the folder is. Null for a file that is not of a torrent, and until the files of a magnet are known.
- `magnet_files` in `can` (1.1.301): a magnet takes `files` in `take` too, before its files are known. The numbers count from 1 in the order of the torrent. A magnet that names files itself (`so=`, BEP 53, counted from 0) starts with exactly those and does not wait for a choice, also with `choose_files`; `files` beside it win. A number that the torrent does not have becomes a failed file that says so.
- `file_priority` in `can` (1.1.301): `change` takes `priority` (`high`, `normal`, `low`) for files inside a torrent: those of the submission that `files` names, all of its unfinished ones without `files`, or the ids of files in `downloads`. It says which files of the torrent are fetched first; `queue` stays the place of the whole torrent. The last one who sets it counts, whoever else wants the file, and it needs the same rights as `queue`. A file that is a download of its own, also one that TorBox fetches, stands in `errors`. `priority` of each file tells it in every full answer about a submission, in `torrent_files` and in `details` of a file; null for anything else.

### Follow and change

```json
{"protocol":1,"request":"details","full":true,"program":{"name":"Example","key":"pwp_…"},"submission":"sub-…","files":[1]}
{"protocol":1,"request":"change","full":true,"program":{"name":"Example","key":"pwp_…"},"submission":"sub-…","options":{"download_limit_kb":0},"queue":"top"}
{"protocol":1,"request":"change","full":true,"program":{"name":"Example","key":"pwp_…"},"submission":"sub-…","files":[2],"priority":"high"}
{"protocol":1,"request":"cancel","full":true,"program":{"name":"Example","key":"pwp_…"},"submission":"sub-…","delete_files":true}
{"protocol":1,"request":"list","full":true,"program":{"name":"Example","key":"pwp_…"},"since":1798070400}
{"protocol":1,"request":"pause","full":true,"program":{"name":"Example","key":"pwp_…"},"downloads":["0123456789abcdef"]}
{"protocol":1,"request":"resume","full":true,"program":{"name":"Example","key":"pwp_…"},"all":true}
```

- A full `status` also has `downloads`, the rows of the page behind the submission (also returned by `list` and `details`): upload speed, uploaded bytes, time left, seeding, source, `with_account` (boolean: whether it used the saved site account), mirrors, unpacking, the name Control D blocks; and the `captchas` they wait for.
- `details` adds the tabs of Details: `pieces`, `connections`, `speeds` (`[time, down, up]` of the last five minutes), `file_list`, `mirror_states`, `options`, the `link` to copy, and while it runs `servers`, or `peers` and `trackers` of a torrent.
- In full answers an address (`url`, also inside a text) comes without sign-in, query and fragment, and a magnet as its hash and name. Submit what was chosen by `session` and `source`, not by that `url`.
- `change` takes `options` (not `name`, `checksum` and `sign_in`; an empty text takes one away), `queue` (`top`, `up`, `down`, `bottom`), `"start": "now"`, `priority` for files inside a torrent, and `take` with other files of a torrent. When a choice of files fails, that torrent gets nothing else of the same request: no options, no place and no start; it stays as it was, with that error. Options and places belong to a download as a whole: name all its unfinished files, or none.
- `list` is the whole page: `downloads`, `totals`, `captchas`, `browser_links`, and with `since` (Unix seconds) what has `finished`: `time`, `name`, `size`, `folder` and `path`, the file itself; the only file of a torrent can have another name there than in `name`. `pause`, `resume`, `cancel`, `change` and `details` take `downloads`, ids of that list, or `"all": true` in place of a submission; without the right `all` that means those that were there when the owner was asked, and `arrived_later` names the others; `change` with one download and `files` chooses its files. Files chosen this way or in Details read the same in every submission that has the download.
- `"complete": false` means that a part could not be read; `missing` names it, a tab of `details` as `<download id>.<part>`, and in a full `status` also `submission_downloads`. Nothing is done with `all` then.
- Passwords, cookies, keys of links and signed addresses are never given back; where a link holds one, `link` is null and `link_note` says why.

### The rest of the page

```json
{"protocol":1,"request":"clear_finished","program":{"name":"Example","key":"pwp_…"}}
{"protocol":1,"request":"drop_links","program":{"name":"Example","key":"pwp_…"},"sessions":["…"]}
{"protocol":1,"request":"cancel_captcha","program":{"name":"Example","key":"pwp_…"},"captcha":"…"}
{"protocol":1,"request":"allow_domain","program":{"name":"Example","key":"pwp_…"},"domain":"files.example"}
{"protocol":1,"request":"settings"}
{"protocol":1,"request":"settings","program":{"name":"Example","key":"pwp_…"},"set":{"max_concurrent":3,"max-tries":10},"reset":["max_download_kbps"],"do":["update_hosts"]}
{"protocol":1,"request":"settings","program":{"name":"Example","key":"pwp_…"},"secrets":{"proxy_password":"…","sign_ins":[{"host":"files.example","user":"…","password":null}]}}
```

- `settings` alone reads all of them, each with value, default, `values` or range and `after_restart`; the engine's own options stand in `engine` under their names. `set` and `reset` take the same names. All are checked before one is changed. `do`: `start`, `restart`, `update_hosts`, `check_torbox`, `torbox_sites`, `check_sign_ins` (asks Mega what the account there is and has left). In `secrets.sign_ins` a sign-in that its site refused has `needs_attention` and the `reason`; `needs_attention` is null while the service cannot be asked. A code of a second factor is typed by the owner, in Settings. The settings of Mega are `mega.allWait`, `mega.largeNeedPaid`, `mega.folderMinutes` and `mega.damaged`. `secrets` are only written; `null` removes one. `"programs": true` also shows the list of allowed programs, without keys; without the right `all` the owner is asked, also when `set` changes nothing.
- `clear_finished` clears what had finished when the owner was asked. Files that several submissions use stay with `delete_files` too, and stand in `kept`.
- `cancel_captcha` cancels exactly the one that is named. Answering a CAPTCHA and changing the list of allowed programs stay with the owner.
- Links a browser has sent (`browser_links` of `list`) are looked at with `find` and their `session`, and then submitted or dropped; whoever decides first, the window or a program, has decided.

More words in `reason`: `nothing_chosen`, `session_expired`, `taken_already`, `bad_option`, `needs_upload`, `folder_changed`, `route_changed`, `changed_meanwhile`, `unknown_download`, `whole_torrent`, `no_link`, `captcha_gone`, `not_blocked`, `no_token`, `control_d`, `not_saved`.
