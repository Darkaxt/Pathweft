# Downloads for other programs (S251)

DL-30 and DL-31 of [DOWNLOADS.md](DOWNLOADS.md) in detail: a local program hands links to Pathweft's downloads and follows them, without a chat. Owner (2026-12-24): "since you are gating everything behind the approval "gate", you may as well include a whitelist so I can authorized [a program] to work without my supervision".

Planned next: everything the Downloads page can do, PROG-13 to PROG-27 in [DOWNLOADS-PARITY.md](DOWNLOADS-PARITY.md). Until that is released the table below holds.

## Requirements

| ID | Requirement |
| --- | --- |
| PROG-01 | The command. `Pathweft.exe --downloads` reads one JSON request from its input and writes one JSON answer, one line, to its output; it opens no window except a review. It starts the downloads service when it does not run. While Downloads is off the answer is `unavailable`. A request with an unknown member, a wrong type or another protocol number is `bad_request`, and nothing is done. |
| PROG-02 | What can be asked: `capabilities` (version, protocol, limits, the sites Pathweft has a host for, and for a program with a key its folders), `find` (what links lead to: name, size, whether it is there; adds nothing), `submit`, `status`, `pause`, `resume`, `cancel`. |
| PROG-03 | A submission: up to 256 http, https or ftp links, one folder with a full path, and a key the program chooses. The same key with the same links and folder gives the same submission, also after a restart and when the first answer was lost; it never adds a second download and asks no site again. The same key with other links or another folder is refused. Magnets, torrents and downloads through TorBox are not taken. |
| PROG-04 | All or nothing. When a link is gone or leads to no file (a page without one, an error, a site that does not answer), nothing is added and the answer names it, unless the request says `"partial": true`. |
| PROG-05 | The state of a submission and of each of its files: waiting, downloading, paused, needs_owner (a CAPTCHA waits), complete, failed, cancelled, uncertain; with name, size, bytes done, speed, the path of the file, the error, and for a waiting file the time of its next try when there is one. It survives a restart of the service, of Pathweft and of Windows, and follows a file whose link Pathweft had to renew. |
| PROG-06 | Nothing is tried again by itself after an outcome that is not known. A file whose adding was cut off (a crash, a lost answer of the engine) is `uncertain` and stays so; only a new submission with a new key adds it again. |
| PROG-07 | Pause, resume and cancel act on one submission, or on the files of it that are named. Resume also tries a failed file again. Cancel keeps what was downloaded so far. A program with a key reaches only its own submissions. |
| PROG-08 | The review. A program without a key, or a submission outside the program's folders, opens the review window: the program's name as it gives it, the program that started the command with its path, the files with sizes, the folder and why it asks. It offers "Allow … to download without asking", off at first; switched on, it shows the folder this holds for, with everything in it. Apply closes the window once the change went through; a change that failed stays on the screen with its reason (owner, 2026-12-24). Closed or unanswered for 10 minutes, nothing is added. With `"review": "never"` no window opens and the answer is `needs_owner`. A second request with the same key while its window is open does not open another. |
| PROG-09 | Allowed programs. Allowing makes a key that the answer carries once; Pathweft keeps only its SHA-256. Settings, Internet, Downloads lists the allowed programs with their folders, which can be added and removed; Remove ends the program's access at once, also for submissions it made. The section shows only while there is one. No request and no agent tool changes the list. |
| PROG-10 | An allowed program adds without a review only when every link is one Pathweft's own resolver knows and the folder lies inside one of its folders by its real path (DL-11's test). A link to a .torrent or .metalink is saved as a file. |
| PROG-11 | Trying it without a network. `"dry_run": true` with `submit` checks the request, the key and the folder, says whether a review would open, asks no site and adds nothing. The answers in this document are the ones the scenario checks. |
| PROG-12 | Folder patterns. A folder of an allowed program may hold `*` in its name, for example `D:\Staging\Job-*`: every folder it matches counts as one of the program's folders, with what is inside them. `*` stands for any part of one folder's name and never for a backslash. A pattern is typed in Settings; one that is no full path, or would open a drive, Windows, the installed programs or the user's own folder, is refused with the reason and asked for again. Matching uses the real path as PROG-10 does. (Owner, 2026-12-24: "Can we also enable folder patterns?") |

Ruling: the key keeps programs apart and keeps the owner's choice; it is no wall against a hostile program of the same Windows user, which can read the service's files anyway - the same holds for every program the user starts.
Ruling: the folder offered is the one above the first name that looks made for one job (it starts with a dot, is a GUID or 12 and more hexadecimal digits), else the folder itself; the owner can choose any folder around it, but no drive, not Windows, the programs or his own user folder - four permissions given on 2026-12-24 each held for one job's folder and none was used again - offered too wide, a program could write more places than meant, so the window shows the folder.
Ruling: right under a drive, the user's folder and the like, the first name of a pattern needs three letters or more besides `*` - `D:\*` or `C:\U*` would say nothing about which folders are meant - a shorter name has to be allowed as a plain folder. A pattern never matches the user's folder or one around it, whatever its letters.
Ruling: the review offers plain folders only, patterns are typed in Settings - one submission shows one folder, and which part of its name changes would be a guess.
Ruling: no TorBox and no torrents by this route - TorBox spends the owner's account and a torrent uploads - a program that needs them asks for it, and it becomes a requirement of its own.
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

`program` with a `key` stands in the answer to `submit` only when the owner has just allowed the program, whatever became of the files: keep it, it is not shown again. A program that lost its key asks without one; allowing it again gives a new key, and its earlier submissions stay its own. The state of a submission is the first of these that holds for any of its files: uncertain, needs_owner, downloading, waiting, paused, failed, cancelled, complete. `note` says in words what a file waits for, `error` why it failed. In the answers of `find` and in the `links` of a refusal `retry_at` (Unix seconds, 1.1.290) is when the site wants to be asked again. In a submission `retry_at` stands only in a `waiting` file that is tried again by itself then; without it the file waits for its turn. A `failed` file is not tried again until the owner or the program resumes it, and `needs_owner` ends only with the owner's answer. `path` is set once the file has its final name; a file is whole only when its state is `complete`. The answer to `pause`, `resume` and `cancel` is the submission after it, with `errors` (`[{"number":1,"message":"…"}]`, empty when all went well) in place of `repeated`. A dry run of something submitted before answers with `"review": false`. Unknown members may be added to answers later.
