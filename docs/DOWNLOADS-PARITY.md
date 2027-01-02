# Programs can do everything the Downloads page can (S283)

Owner, 2026-12-27: "Tell it to stop [...] excluding features from the pipeline, there should be full parity between identical feature types".

The original is Pathweft 1.1.290 itself: the Downloads page, its Add box, its Details and its settings. The other side is `Pathweft.exe --downloads` of [DOWNLOADS-PROGRAMS.md](DOWNLOADS-PROGRAMS.md). The list below has one row for each thing a person can do, set or see there. It decides what is built.

## Requirements

They continue PROG-01 to PROG-12 and replace PROG-03's "Magnets, torrents and downloads through TorBox are not taken" and the last sentence of PROG-10 for a program that asks for more.

| ID | Requirement |
| --- | --- |
| PROG-13 | What goes in. `find` and `submit` take every link the Add box takes: http, https, ftp, sftp and magnet links, `text` with links in any form the box reads, and `file`, the full path of a torrent, metalink or container file (.dlc, .ccf, .rsdf). `submit` takes `password` as `find` does. A link to a torrent or metalink is started as one with `"torrents": "start"`; without that it is saved as a file, as before. All of this is for full requests (Contract 1). |
| PROG-14 | What a full `find` says: all the box shows. For each link its `source`, package, folder, kind, size, state and its reason, whether it can be taken, whether it is a mirror, the time to ask again, what TorBox has, and the files inside a torrent with number, path and size; for the whole the number and the size of what is chosen, with mirrors of one file counted once and unknown sizes named as such. With `"wait": false` it answers at once with a `session`; asking for that gives how many of how many are checked, and `forget` ends it. An answer has 500 links; `from` gives the rest (MEGA-R4). `capabilities` also names the sites whose script has a problem, with that problem. |
| PROG-15 | Choosing. `submit` takes a `session` with `take`: the `source` of each link and, for a torrent or metalink, the numbers of its files, without asking the sites again. What can't be taken in the box can't be taken here. `"choose_files": true` holds a magnet until its files are known; the submission then says `choose_files`, and `change` picks them. Contract 2 and 3. |
| PROG-16 | The folder. Without `folder` the settings' folder with its rules by file type holds, and `subfolders` makes a folder for each package. An allowed program needs no review for that only when every folder that results lies inside one of its own. Contract 5. |
| PROG-17 | TorBox. Without `torbox`, a program with the right—or an unlisted `submit` (named in its review)—uses TorBox; a listed one without the right stays off. `false` turns it off; `true` asks. If TorBox refuses, a program's torrent with upload right or own-host link falls back here (Contract 4). |
| PROG-18 | Options of a submission: name, connections, download and upload limit, referer, user agent, cookies, headers, checksum, sign-in, seeding ratio and time, most peers, order of the pieces, and `start` now, next or paused. They are built by the code the Add box and Details use and all pass the engine's own option check that Details uses, before anything is added or saved; a wrong one is refused with its reason. |
| PROG-19 | `change` on a submission or some of its files: every option Details can change, which files of a torrent are fetched, the place in the queue (top, up, down, bottom) and starting at once. `cancel` with `"delete_files": true` also deletes what was downloaded, by the rules of the page: only files that are proven to be the download's own. Deleting asks like the page does, and what reaches beyond the submission is named: Contract 6. |
| PROG-20 | `status` also has source, mirrors, uploaded bytes, upload speed, time left, seeding, and the note about unpacking. `details` gives all of the Details tabs for one download: pieces, connections, files, mirrors, peers, trackers, servers, options, the speeds of the last five minutes and the link to copy. Contract 7 says where these come from, Contract 8 what is never given back. |
| PROG-21 | The whole list. `list` gives all downloads as the page has them, says whether it is complete, and has the totals of the Downloads card, what has finished since a time, and links a browser has sent that wait for an answer (Contract 9). Pause, resume, cancel, change and details take a download of that list, or all of them, `find` with `again` looks one up once more as Add again does, and `clear_finished` clears the list. A program reaches downloads that are not its own only with the owner's right for it (PROG-23) or after a review. |
| PROG-22 | Settings. `settings` reads every setting of the Downloads pages with its value, default, range, whether it differs from the default and whether it waits for a restart, and the folder of the hosts and the agent's folder as they really are. It changes them, or puts them back to the default, through the same checks, with the actions beside them: check the TorBox account, its sites, update the hosts, restart the service. Passwords and keys can be set or removed and are never given back. While Downloads is off, `settings` may ask to turn it on, always with a review. |
| PROG-23 | What the owner allows. In the review window and in Settings an allowed program has three switches, each off at first: use the TorBox account, upload (a torrent sends to others while it runs), and all downloads and settings. None implies another. What a program asks beyond them opens the review window, which names it; with `"review": "never"` the answer is `needs_owner` and nothing has happened. A program allowed before this release goes on as it was, with all three off. `capabilities` gives a program its own folders and rights; with the third right or after a review `settings` also shows the list of allowed programs, without keys, to read only. |
| PROG-24 | CAPTCHAs. `status` and `list` say how many wait, in their order, and name the kind, the site, the file and the `id` of each, and the program can cancel exactly that one, for a download it reaches. |
| PROG-25 | A site blocked by Control D: `status` names the domain. `allow_domain` opens the same review window as the button on the page, each time, also for an allowed program; the download goes on by itself once the name can be reached, as from the page. |
| PROG-26 | No drift, in both directions. A check compares what the window really binds with what the command really dispatches (Contract 10) and names each function, option or choice that only one of them has, unless it stands in this document as a way of handling the window, as the owner's, or as only of use to a program. |
| PROG-27 | Existing programs. Protocol 1 stays, and a request without `"full": true` is answered as in 1.1.290: 256 links, a `folder` required, no mirrors in `find`, the same members, defaults and order of the checks. `capabilities` lists in `can` what is new. |

## What stays with the owner

- **Starting only one held TorBox candidate (`owner:start_torbox_candidate`, CHO-2).** The desktop confirmation or explicit MCP `download_resume` with `start_candidate: true` and owner Apply claims only the named candidate for the owner. The service revalidates the candidate and the same unresolved submission part when applying. It does not choose for the program or release siblings. The native action uses Pathweft's authenticated local service channel; it is not a CLI request. Ordinary program Resume and bulk Resume cannot use this override; the submitting program chooses with `change`/`take`.
- **Answering a CAPTCHA (CAP-2).** It asks whether a person is there. DL-31 has said so from the start: "A CAPTCHA still waits for the owner".
- **Changing the list of allowed programs and their rights (PROG-3 to PROG-6).** Owner, 2026-12-24: "include a whitelist so I can authorized [a program] to work without my supervision". A program that could change the list would authorize itself. Reading the list is in PROG-23.

## Contract

1. **Old and full requests.** `"full": true` makes a request of an existing kind a full one: `capabilities`, `find`, `submit`, `status`, `pause`, `resume`, `cancel`. New kinds (`details`, `list`, `change`, `settings` and the others) are always full. Without that word everything is as in 1.1.290: the same members, a new one refused as `bad_request`, limits, answers and states. An old `capabilities` only gains `can`, with `full` in it. A full request may hold up to 500 links as in the box, counted before mirrors are joined, and may leave `folder` out. An old `status` of a full submission says `paused` for what waits for its files to be chosen, with a message to ask with `full`; an old `resume` leaves it held.
2. **What was chosen stays chosen.** A submission keeps for every link its `source`, the chosen file numbers and, once known, the downloads that came of it. An empty choice is refused; a missing one means all files only when the request has no `take`. Three numbers stay apart: the `source` of a link, the number of a file inside its torrent or metalink, and the number of a file in the submission. The engine numbers a metalink's files after its own choice by version, language and system; `find` and the box take list and numbers from that same function, with the options of the add. The number is kept with name and size, and when the engine would now give another file for it the add is refused. What may be taken is what the box lets a person tick: also an address that only did not answer as a file, and a mirror alone, which then is the file. The service checks the numbers against the descriptor it adds, and adds nothing when they don't fit.
3. **One link, several downloads.** A metalink with several files and a TorBox job that turns into several each have all their downloads written down in the submission before the first one moves. The engine starts a metalink's downloads before it answers with their ids, so it is given them held, each marked with the id of the submission's link in an option that its session file keeps; a torrent named in a metalink comes as two, and the one that only fetches the description is marked as a helper. The service reads them by the mark, writes them down with the files each one holds, and only then lets them go. After a cut it looks for the mark first: what is there is taken over, still held, and nothing is added twice. Each file has its own path, state, error and number. Files that share one download are paused, resumed and changed together: a request that names only some of them changes none and names the rest; `take` and `cancel` go by file. A helper is never shown as a file. The submission is complete only when all files are. An add whose answer was lost is not sent again. A pause or a limit given while TorBox still works holds for everything that comes of it.
4. **Allowed routes.** A submission holds the routes it may take: directly, through TorBox, as a torrent of this PC. That covers a torrent named inside a metalink too: without the right to upload only its plain addresses are used, and where it has none it is refused. They come from the request and the rights, or from the review. The site list is fetched whenever TorBox covers hosters unless `"torbox": false`; the account is asked about hashes only with the right or after review. The routes are looked at each time a route is chosen: at the start, after a restart, on a new try and when TorBox can't be reached. A torrent that may only go through TorBox waits then and says so; it never starts here by itself. Where the switch of the account is off, what only TorBox opens is refused. The window's own adds keep today's way. When a torrent does change its route, it keeps its limits, its pause and its chosen files.
5. **The folder that results.** The service works out the target folders of all links once, after `find`, and gives them to the review and to the test against the program's folders. The add carries that plan. What a torrent, a metalink or a TorBox job turns out to hold later stays below the folder that was allowed for it. Should a rule or the default folder have changed meanwhile, the add is refused by the service and looked at again, with a new review where one is needed. A dry run asks no site, so it says `"review": true` whenever the folder depends on a file's type or a package and one of the possible folders lies outside the program's own.
6. **Effects beyond the submission.** Before anything changes, the command works out what else a request touches. Each of these needs the third right or a review that names it: a transfer the owner or another program also uses (submissions of one program are its own), a running download that has to give up its place for one that starts at once, a position before downloads that are not the program's, a sign-in saved for a site, any setting. Declined, unanswered or with `"review": "never"`, nothing has changed. `delete_files` on the program's own files needs the third right or a review each time, as the page asks each time; an allowed program without that right gets `needs_owner` with `"review": "never"`, and the row, the data and the control file stay. Files another submission also uses are kept in any case, and the answer says so. `cancel` alone keeps what was downloaded and only lets go of the submission's part.
7. **Who knows what.** The command ends after each answer, so state lives in the service: the speeds of the last five minutes (in memory, gaps after a restart are gaps), the note about unpacking (Pathweft reports it, with the time; it is `unknown` while Pathweft does not run), and the resume after a domain was allowed (written down with the domain, for the five minutes the page gives it). The page reads them from there too. An answer that lacks a part says `"complete": false` and what is missing; `clear_finished` and everything with `all` do nothing on such a list. The id of a CAPTCHA belongs to that one prompt: cancelling one that has been replaced does nothing and says so.
8. **What is never given back.** Passwords, cookies, `Authorization` and other headers, keys in a link, and signed or resolved addresses are write-only. Every full answer passes one place that cuts addresses to what is public. `details` says what is set, not its value; a tracker's address comes without its passkey. The link to copy is the page a download came from, without its key, or a magnet of hash and name; `"link": null` with the reason where there is none. Add again is a `find` with `again` and the number of the download: the service looks up what it holds itself and answers with a session that also has the folder it was in, like the filled Add box. The program may choose, change folder, options and start, and submits it like any other, with the same review; `forget` adds nothing. A change of one option leaves the others as they are and names only what changed.
9. **Links from a browser.** The service keeps each waiting request under an id until it is decided once: add, drop, or expired. The window and the command look without taking it away, and the first decision wins; the second is told so. Dropping takes the ids that were seen, so one that has just come stays.
10. **The check against drift.** The page's menus, buttons, keys, Add box, Details and settings, and the command's requests and options are registered under function ids where they are bound. The scenario builds the real page and the real command and compares both sets in both directions, with the choices of each option and the engine's own catalogue as the service gives it. It has tests of itself: a real menu entry, a real choice and the real handler of a request are each left out once and must be named.

### Program-only exact torrent input

`submit.torrent_select` lets a caller that already knows a torrent member's path name it in the first request. The desktop uses its existing manual chooser instead; the shared program and MCP review names the exact member, with the same destination and route checks as other submits.

**A repeated key.** `find` gives each link a `source`: a keyed hash, made with a secret of this PC that stays in the service, of what the program itself gave (the link with its key, or the bytes of the file) and of the place and name inside it. It is the same in the next session, and two different files never share one. `submit` with a session sends back `source` and file numbers; the first use must match what the session holds, or it is refused. The identity of a full submission is the hash of what was asked: the sources with a session, else the links, text or file as given; file numbers, folder or its absence, routes and options, secrets included as part of the hash only, and is written down with the submission.

- A repeat is looked up before the session, the file or a site is. The same request gives the same submission, also after a restart and when the session has expired; another choice under that key is refused with `key_used`.
- A submission of a `file` also keeps its path. When the file is gone, the path and the other choices decide; when other content lies there now, it is another request: `key_used`.
- A later `change` leaves the identity as it is. A session that expired before its first `submit` is refused with `session_expired`, and nothing is added.
- Submissions of 1.1.290 and before keep their old identity of links and folder.

## Plan

1. **The contract first**: requests, answers, effects and ids as types with their refusals, and the check against drift with its tests of itself. The logic that lives in window classes moves out at the same time (options of a download, starting at once with a fixed number of places, clearing what has finished, putting a link together, checking settings, speeds, notes, resume after a domain) and the page uses it, with today's scenario unchanged.
2. **One whole way, narrow**: a torrent file and a metalink of several files, found, chosen in part, reviewed, handed over, cut off, restarted, repeated with the same key and followed by `status`. The metalink has a file the engine leaves out by language, one plain file, two files of one torrent; the cuts fall after the engine has taken it and before its answer is written down. Nothing else starts before this works.
3. **Routes and options**: TorBox with its rights and its failure, magnets, containers, folders, options, `change`, queue.
4. **List, details, browser links, CAPTCHAs, Control D, settings** and the rights of each program in Settings.
5. Help, the document of the command with examples, audit and release.

Checked by the downloads scenario on this PC only, with made-up services.

## Review focus

- A program that exists sends the same requests as before, also with mirrors and with 257 results: the same answers, TorBox only when it has the right, no upload, a link to a torrent saved as a file.
- File 2 of the second of two torrents is chosen: only that file is written, also after a restart.
- TorBox can't be reached for a program that may use the account and not upload: no torrent starts on this PC.
- File 2 of a metalink whose first file is for another language is chosen: what lies on the disk is the file that was shown as 2.
- A metalink is cut off after the engine took it: nothing had started, nothing is there twice, no torrent runs that was not allowed.
- A new process asks for a magnet that waits for its files, once with `full` and once without.
- Two different torrents, in each file 2: they are never taken for each other, also with the answer and the session lost.
- One of two files of a metalink is complete: the other is still shown and can be paused.
- The answer to `submit` is lost, the service restarts, the session is gone: the same key gives the same submission, with no second add, site or review.
- A type rule changes while the review waits: nothing lands outside the folders that were shown.
- A request is declined, or asked with `"review": "never"`: the program's own files, other downloads, sign-ins and settings are as before.
- Add again of a link that can't be shown: another folder and paused gives just that; `forget` gives nothing.
- Two readers see a browser's links, one adds and one drops: one decision holds, and a request that came meanwhile stays.
- A right taken away while its downloads run: they stop being reachable, and what runs goes on as the owner sees it.
- Marked passwords, cookies and keys in a request are in no answer, log, list or diagnostics file.

## The list

"In place" is a row a program already has. "None" is a way of handling the window whose function has a row of its own.

### Finding links

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| FIND-1 | Resolve HTTP(S), FTP, SFTP, magnet links, pages, shares, and folder listings from text | Free text; up to 500 links, 60 pages, 10 redirects, 8 MB/page, 20 s/conn, 3 min total | partly | PROG-13 |
| FIND-2 | Resolve links from a `.torrent`, `.metalink`, `.meta4`, `.dlc`, `.ccf`, or `.rsdf` file | File path, max 16 MB in service | no | PROG-13 |
| FIND-3 | Supply a share password and look again when a share needs a password | String, max 256 chars for program; default empty | yes | PROG-13, PROG-15 |
| FIND-4 | See live resolution progress (`checked` of `total` checked) while looking | Integers `checked`, `total`; polled every 250 ms | no | PROG-14 |
| FIND-5 | Cancel an in-progress resolution / discard a resolve session | Cancel button, Escape, closing dialog, or typing new input | no | PROG-14 |
| FIND-6 | See resolved links grouped into packages (split archives, share subfolders, torrents) | Package name string or `"Links"` / `"Torrent"` | no | PROG-14 |
| FIND-7 | See each resolved link's name, size, host, state (`online`/`offline`/`unknown`), detail, `retry_at`, mirror status, and TorBox availability (`no`/`yes`/`cached`) | `state`: `online`/`offline`/`unknown`; `torbox`: `no`/`yes`/`cached`; `retry_at`: Unix seconds | partly | PROG-14 |
| FIND-8 | See resolution summary note (e.g. cap hit, nothing found, partial errors) | String or null | yes | PROG-14 |
| FIND-9 | Receive links from a web page via Click'n'Load (`127.0.0.1:9666`: `/jdcheck.js`, `/flash/add`, `/flash/addcrypted2`) | Max 20 waiting requests; 4 MB body limit; port 9666 | no | PROG-21 |
| FIND-10 | Prompt when multiple Click'n'Load requests are waiting ("Show next" / "Drop all") | Two choices: `Show next`, `Drop all` | no | PROG-21 |
| FIND-11 | List supported file hosts (name, sites count, version, origin, problem) | Array of `DownloadHost` | partly | PROG-14 |

### Adding (kinds of input)

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| ADD-1 | Add direct HTTP, HTTPS, or FTP file links (and supported file-host links) | Up to 256 links for program; 500 resolved links in service | yes | PROG-13 |
| ADD-2 | Add SFTP links | `sftp://...` | no | PROG-13 |
| ADD-3 | Add magnet links | `magnet:?xt=...` | no | PROG-13 |
| ADD-4 | Add `.torrent` file (toolbar "Add torrent", Add box Browse, or file explorer "Download here") | `.torrent` file path | no | PROG-13 |
| ADD-5 | Add `.metalink` / `.meta4` file (toolbar "Add torrent", Add box Browse, or file explorer "Download here") | `.metalink`, `.meta4` file path | no | PROG-13 |
| ADD-6 | Add container files (`.dlc`, `.ccf`, `.rsdf`) via Add box Browse or file explorer "Download here" | `.dlc`, `.ccf`, `.rsdf` file path | no | PROG-13 |
| ADD-7 | Paste or type arbitrary text containing links (escaped, percent-encoded, Base64-coded, mixed with prose) | Multiline text | no | PROG-13 |
| ADD-8 | Choose target folder (custom full path, or default Settings folder with Folders-by-type rules) | Full path, or empty/null for default folder + rules | partly | PROG-16 |
| ADD-9 | Create a subfolder per package ("A folder for each package" checkbox) | Bool; default `false` | no | PROG-16 |
| ADD-10 | Add links with mirrors (multiple links to the same file in one add) | Automatic grouping by name/folder/size | yes | in place |
| ADD-11 | Partial add when some links are gone or lead to no file | A gone link and a host's link without a file can't be ticked; an address that only did not answer as a file still can, and what is ticked is added | partly | PROG-15 |
| ADD-12 | Idempotent submission with client-chosen `key` and `dry_run` check | `key`: string <= 200 chars; `dry_run`: bool (default `false`) | yes | in place |
| ADD-13 | Add from file explorer folder context menu ("New -> Download…") | Local folder only (refused for archive, search, virtual, remote) | no | PROG-16 |
| ADD-14 | Add from file explorer file context menu ("Download here" on `.torrent`, `.metalink`, `.meta4`, `.dlc`, `.ccf`, `.rsdf`) | File's own parent folder | no | PROG-16 |
| ADD-15 | Keyboard shortcuts in Add box (`Ctrl+Enter` in multiline boxes, `Enter` in single-line boxes to Add; `Enter` in password box to Look again; `Escape` to Cancel) | `Ctrl+Enter`, `Enter`, `Escape` | no | none: keys of the Add box; the functions are ADD-1 to ADD-14 |

### Choice of files

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| FILES-1 | Select/deselect individual resolved links in the Add box (per-link checkboxes + "All" checkbox) | Bool per row; on for all but gone links and a host's links without a file, which can't be ticked; a mirror can be taken alone and then counts as the file | partly | PROG-15 |
| FILES-2 | Select/deselect individual files inside a multi-file `.torrent` or `.metalink` before adding | File indices (1-based `int[]`) per link ID; default all | no | PROG-15 |
| FILES-3 | Pause a magnet link once metadata arrives ("Choose files" state) so user can pick files before downloading | Setting `pause-metadata` = `true`/`false`; row note `"Choose files"`; context menu "Choose files" | no | PROG-15, PROG-19 |
| FILES-4 | View files of an existing download (index, relative path, size, progress %, selected) and change file selection later without losing downloaded data | 1-based file indices (`select-file`), at least 1 required; Apply / Start button | no | PROG-15, PROG-19 |
| FILES-5 | See how many links are chosen and their total size; a mirror counts only with nothing else of its file, an unknown size is said | Count and bytes | no | PROG-14 |

### TorBox

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| TORBOX-1 | Enable/disable TorBox per add ("Through TorBox" checkbox in Add box, shown when any link has `TorBox != "no"`) | Bool; default `true` when shown | no | PROG-17 |
| TORBOX-2 | See whether a resolved link is cached in TorBox (`"Ready in TorBox"`) or will use TorBox | `torbox`: `"no"`, `"yes"`, `"cached"` | no | PROG-17 |
| TORBOX-3 | See TorBox jobs in the downloads list ("Through TorBox" source/tip/note, progress while TorBox fetches) | `job-*` rows with `state`, `size`, `done`, `speed`, `note`, `from.torbox` | no | PROG-17 |
| TORBOX-4 | Check TorBox account / plan status ("Check" button in Settings) | `{ok: bool, message: string}` | no | PROG-17, PROG-22 |
| TORBOX-5 | View TorBox supported sites table (Site, State, Links left, Traffic left) | Array of `TorBoxSite` (`name`, `domains`, `up`, `stream`, `note`, `linksUsed`, `linksLimit`, `bytesUsed`, `bytesLimit`) | no | PROG-17, PROG-22 |
| TORBOX-6 | Save or remove TorBox API key in Windows Credential Manager | Secret string in `Pathweft/TorBox/ApiKey/v1` | no | PROG-22 |

### Options of one download

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| OPT-1 | Set custom file name (`out`) when adding a single non-torrent/magnet/metalink link | File name string; default empty (server/URL name) | no | PROG-18, PROG-19 |
| OPT-2 | Set connections per server (`max-connection-per-server` and `split`) on add or in Details > Options | Integer 1–16; default from global setting (8) | no | PROG-18, PROG-19 |
| OPT-3 | Set per-download download speed limit (`max-download-limit`) on add, context menu "Limit speed…", or Details > Options | Integer KB/s >= 0 (`0` = unlimited, else `<n>K`); default `0` | no | PROG-18, PROG-19 |
| OPT-4 | Set per-download upload speed limit (`max-upload-limit`) in Details > Options | Integer KB/s >= 0 (`0` = unlimited, else `<n>K`); default `0` | no | PROG-18, PROG-19 |
| OPT-5 | Set `referer` on add or in Details > Options | String; default empty | no | PROG-18, PROG-19 |
| OPT-6 | Set `user-agent` on add or in Details > Options | String; default from global setting | no | PROG-18, PROG-19 |
| OPT-7 | Set `cookies` on add (converted to `Cookie: ...` header) | String `name=value; name2=value2`; default empty | no | PROG-18, PROG-19 |
| OPT-8 | Set additional HTTP headers (`header`, one `Name: value` per line) on add or in Details > Options | Multiline string; default empty | no | PROG-18, PROG-19 |
| OPT-9 | Save a site sign-in (user name + password) for the link's host when adding | User string + Password string (saved to Credential Manager via `DownloadSignIns.Save`; single-host adds only) | no | PROG-18, PROG-19 |
| OPT-10 | Set `checksum` on add (MD5, SHA-1, SHA-256, or SHA-512 hex, or `algo=hex`) | 32/40/64/128 hex chars or `algo=hex`; default empty | no | PROG-18, PROG-19 |
| OPT-11 | Set per-torrent `seed-ratio` in Details > Options | Float >= 0 (`0.0` = no ratio limit) | no | PROG-18, PROG-19 |
| OPT-12 | Set per-torrent `seed-time` in Details > Options | Integer minutes >= 0 (`0` = stop immediately) | no | PROG-18, PROG-19 |
| OPT-13 | Set per-torrent `bt-max-peers` in Details > Options | Integer >= 0 | no | PROG-18, PROG-19 |
| OPT-14 | Set per-torrent piece order (`bt-piece-selection-strategy`) in Details > Options | the engine's seven: `default`, `sequential`, `rarest-first`, `random`, `longest-sequence`, `priority`, `geometric`; default `default` | no | PROG-18, PROG-19 |
| OPT-15 | Validate per-download options before applying | Returns per-option error map `{name: message}` | no | PROG-18 |
| OPT-16 | Read current options of one download | Dictionary of option name -> value | no | PROG-20 |

### Start and order

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| ORDER-1 | Choose start mode when adding ("Start now", "Start next", "Add paused") | `now`, `next`, `paused`; default `now` | no | PROG-18 |
| ORDER-2 | Force start a waiting or paused download (context menu "Force start") | Selected waiting/paused non-job rows; by-speed uses `pathweft.forceStart`, by-number moves those with a place to pos 0, pausing the last active | no | PROG-19 |
| ORDER-3 | Move waiting download(s) to top of queue (context menu "Move to top") | `pos = 0, how = "POS_SET"` | no | PROG-19 |
| ORDER-4 | Move waiting download(s) up in queue (context menu "Move up" or `Alt+Up`) | `pos = -1, how = "POS_CUR"` | no | PROG-19 |
| ORDER-5 | Move waiting download(s) down in queue (context menu "Move down" or `Alt+Down`) | `pos = 1, how = "POS_CUR"` | no | PROG-19 |
| ORDER-6 | Move waiting download(s) to bottom of queue (context menu "Move to bottom") | `pos = 0, how = "POS_END"` | no | PROG-19 |
| ORDER-7 | Change "At once" concurrency mode and value from Downloads toolbar (By number 1–16, or By speed: 1/2/5/10/25/50/100 MB/s or custom KB/s) | Mode: `By number` (1–16, default 5) or `By speed` (KB/s > 0, default 0/off) | no | PROG-22 |

### Changes to a running download

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| RUN-1 | Pause one or more selected active/waiting downloads (toolbar "Pause" or context menu "Pause") | Selected rows (`active` or `waiting`, not `Returning`) | partly | PROG-21 |
| RUN-2 | Pause all downloads (toolbar "Pause all") | All active/waiting downloads and jobs | no | PROG-21 |
| RUN-3 | Resume one or more selected paused/failed/waiting-job downloads (toolbar "Resume" or context menu "Resume") | Selected rows (`paused`, `error`, or `waiting` job/returning) | partly | PROG-21 |
| RUN-4 | Resume all paused or failed downloads (toolbar "Resume all") | All paused/failed downloads, except torrents that wait for a choice of files (CHO-2) | no | PROG-21 |
| RUN-5 | Limit speed of one or more running downloads (context menu "Limit speed…") | Integer KB/s >= 0 (`0` = no limit) | no | PROG-19 |
| RUN-6 | Change non-live per-download options while running (automatic pause -> wait paused -> `aria2.changeOption` -> resume -> move to pos 0) | `select-file`, `max-connection-per-server`, `split`, `referer`, `user-agent`, `header`, `seed-ratio`, `seed-time`, `bt-piece-selection-strategy` | no | PROG-19 |
| RUN-7 | Allow a Control D-blocked download's domain (toolbar "Allow in Control D" or context menu "Allow in Control D…") | Opens `ControlDChangeWindow` review for `block.Endpoint` and `block.Domain`; auto-resumes once DNS resolves (up to 5 min) | no | PROG-25 |

### Removing and retrying

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| REM-1 | Remove one or more downloads from the list, keeping downloaded files (toolbar "Remove" or context menu "Remove"; confirms if any active/waiting/paused) | Selected rows; `deleteFiles = false` | partly | PROG-21 |
| REM-2 | Remove one or more downloads and delete their downloaded files and `.aria2` control files (context menu "Remove and delete files"; always confirms) | Selected rows; `deleteFiles = true`; deletes only proven-owned files, reports kept/failed | no | PROG-19 |
| REM-3 | Clear all finished, removed, and failed rows from the list (toolbar "Clear finished") | All non-job, non-returning rows with status `complete`, `removed`, or `error` | no | PROG-21 |
| REM-4 | Retry a failed download (context menu "Try again" or "Resume") keeping options and partial file | Selected `error` rows | partly | PROG-21 |
| REM-5 | Copy download's link (or constructed magnet URI for torrents) to clipboard (context menu "Copy link") | Single non-job row | no | PROG-20 |
| REM-6 | Open Add box pre-filled with a download's link and folder (context menu "Add again") | Single non-job row | no | PROG-21 |
| REM-7 | Open a completed download with its default program (context menu "Open" or left double-click on completed row) | Single `complete` row whose `FirstFile` exists | no | none: opens a file; the program has its `path` |
| REM-8 | Show a download's file in Pathweft file explorer (context menu "Show in Pathweft") | Single row with `FirstFile` | no | none: opens a folder; the program has its `path` |

### State and columns shown

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| STATE-1 | List all downloads in the Downloads view (refreshed every 1 s while visible and not minimized) | Rows: active, waiting, stopped (complete, error, removed), and service `job-*` rows | partly | PROG-21 |
| STATE-2 | Column: `Name` (file or torrent name, credentials stripped) | String | yes | in place |
| STATE-3 | Column: `Source` (accent chip showing site + mirror count e.g. `host +2`, tooltip showing Direct vs Through TorBox and mirror sites) | String + tooltip | no | PROG-20 |
| STATE-4 | Column: `Folder` (download directory) | Full path string | yes | in place |
| STATE-5 | Column: `Size` (formatted total length, or `"—"`) | Bytes >= 0 | yes | in place |
| STATE-6 | Column: `Progress` (`0.#%`) | 0–100% | yes | in place |
| STATE-7 | Column: `Download` (download speed in Accent color) | Bytes/s formatted as `/s` | yes | in place |
| STATE-8 | Column: `Upload` (upload speed in TransferWarn color, torrents only) | Bytes/s formatted as `/s` | no | PROG-20 |
| STATE-9 | Column: `Time left` (ETA for active downloads) | `Xh Ym` / `Xm Ys` / `Xs` | partly | PROG-20 |
| STATE-10 | Column: `Status` (state + error + module/unpack/state note + retry countdown + Control D block text) | `Downloading`, `Waiting`, `Paused`, `Complete`, `Error: ...`, `Removed`; notes (`Through Byparr`, `Through TorBox`, `Fresh link`, `Signed in`, `Answer the CAPTCHA`, `Checking`, `Choose files`, `Unpacking`, `Unpacked`, `Needs a password`, `Parts missing`, `Starting again`, Control D block) | partly | PROG-20, PROG-25 |
| STATE-11 | Downloads widget card in Network view (active count / total count, speed/failed/waiting/paused summary, CAPTCHA warning, schedule badge) | Polled via `PollDownloadsWidget` | no | PROG-21 |
| STATE-12 | Stopped service banner ("The downloads service stopped." / "not answering" + "Start" button) | Shown when `ListAllPagedAsync` returns null | partly | PROG-22 |
| STATE-13 | Action status message line (slow service warning, command errors, uncertain outcome notices) | Shown above list | yes | in place |
| STATE-14 | File explorer inline download progress bar & tooltip on files being written (details, icon, tile views; 1 s poll while active in visible folder, 15 s discovery) | Percent bar + tooltip (speed, ETA, paused/failed/waiting/blocked) | no | none: a drawing of STATE-6, STATE-7 and STATE-9 |
| STATE-15 | Desktop screen notices for new CAPTCHAs and newly failed job downloads when Downloads view is not open | `Notices.ScreenNotice.Show("downloads", ...)` | no | none: a notice of what `status` says (STATE-10) |
| STATE-16 | Query recently finished downloads since a timestamp (used by history/diagnostics) | `since` (Unix seconds) -> `{time, name, size, dir}[]` | no | PROG-21 |
| STATE-17 | Query total downloads count for diagnostics | Integer count | no | PROG-21 |
| STATE-18 | See that the list is not complete because the service answered only in part; Clear finished then does nothing | Message above the list | no | PROG-21 |

### Details tabs (Overview, Files, Mirrors, Peers, Trackers, Servers, Options)

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| DET-1 | Toggle Details pane open/closed (toolbar "Details" button, close `×` button) and resize splitter (saved to `Settings.DownloadsDetailsHeight`, 120–600 px, default 240) | Bool open/closed; height 120–600 px | no | none: opens and sizes the pane; its content is DET-2 to DET-8 |
| DET-2 | Overview tab: State (including `(seeding)`), Error (full message + error code or Control D block), Folder, Sizes (completed of total + uploaded), Connections (count or peers + seeders), Source (Direct/Through TorBox + link), Pieces (`completed of total`, piece length, piece bitfield bar), Speed graph (last 5 minutes) | Read-only fields; click-to-copy | partly | PROG-20 |
| DET-3 | Files tab: table of files in the download (checkbox, relative path, size, progress %) + Apply / Start button | Non-job downloads only | no | PROG-20 |
| DET-4 | Mirrors tab: table of mirrors for a file (Site, State: `In use`/`Gave the file`/`Failed`/`Makes you wait · h:mm:ss`/`Next`/`Wants a CAPTCHA`/`Not needed`, Address) | Shown when `item.From.Mirrors.Length > 1` | no | PROG-20 |
| DET-5 | Peers tab: table of connected BitTorrent peers (Address `ip:port`, Client, Progress %, Download speed, Upload speed, Flags `D`/`d`/`U`/`u`/`S`/`I`) | Torrents only | no | PROG-20 |
| DET-6 | Trackers tab: table of BitTorrent trackers (Address, State, Last answer, Seeds, Peers) | Torrents only | no | PROG-20 |
| DET-7 | Servers tab: table of HTTP/FTP servers (Address, Speed) | Non-torrent, non-job downloads only | no | PROG-20 |
| DET-8 | Options tab: view and edit per-download options (Download limit, Upload limit, Connections, Referer, User agent, Headers; for torrents: Seeding ratio, Seeding time, Max peers, Piece order) + Apply button | Non-job downloads only; validated via `checkOptions` | no | PROG-19, PROG-20 |

### CAPTCHA

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| CAP-1 | See waiting CAPTCHAs (picture-in-picture panel over Downloads list, one at a time, with host, file name, and queue count `· N more`; double-click a row to jump to its CAPTCHA) | Kinds: `recaptcha2`, `recaptcha3`, `hcaptcha`, `turnstile`, `image`, `text` | partly | PROG-24 |
| CAP-2 | Answer a CAPTCHA (solve widget in WebView2 `CaptchaPage`, or type answer for `image`/`text` CAPTCHA and click "Send" or press `Enter`) | Answer string / token | no | stays with the owner, see below |
| CAP-3 | Cancel/close a CAPTCHA (close button `×` in panel header; stops the download until Try again) | CAPTCHA `id` | no | PROG-24 |
| CAP-4 | Reload a failed CAPTCHA widget ("Load again" button) or resize the CAPTCHA panel (drag grip) | UI-only | no | none: loads the picture again in the window and sizes it |

### Unpacking

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| UNPACK-1 | Automatic unpacking of finished archives (`.zip`, `.7z`, `.rar`, `.tar`, `.tgz`, `.gz`, `.bz2`, `.xz`, `.lzma`, `.zst`, `.partN.rar`, `.rNN`, `.zNN`, `.001` numeric splits) into a unique folder beside the archive via Transfers panel | Controlled by `settings.Unpack.Enabled` (default `false`); polled every 15 s while Pathweft runs | no | PROG-22 |
| UNPACK-2 | Move unpacked archive parts to Recycle Bin afterwards (never for torrents) | Controlled by `settings.Unpack.Recycle` (default `false`) | no | PROG-22 |
| UNPACK-3 | See unpacking status notes on the download row (`"Unpacking"`, `"Unpacked"`, `"Needs a password"`, `"Parts missing"`, `"Unpacking stopped"`, or error message) | In-memory `DownloadUnpack.Notes` per GID | no | PROG-20 |

### Allowed programs

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| PROG-1 | Review window for unallowed program or out-of-scope folder: shows caller exe/path, why Pathweft asks, folder (and real path if junction), total size, file list, mirrors, gone count, optional checkbox "Allow \<Name\> to download without asking" with folder picker, Apply/Cancel (10 min timeout) | Checkbox default off; folder dropdown from `AllowedPrograms.Around(folder)`, default `AllowedPrograms.Lasting(folders)` | yes | in place, PROG-23 |
| PROG-2 | View list of allowed programs and their folders/patterns in Settings (shown only while at least one exists; tooltip shows exe path) | Array of `AllowedProgram` | partly | PROG-23 |
| PROG-3 | Remove an allowed program from the list (ends access immediately, including for its existing submissions) | Button "Remove" per program | no | stays with the owner, see below |
| PROG-4 | Add a plain folder to an allowed program ("Add folder…" button -> `OpenFolderDialog`) | Full path passing `AllowedPrograms.RealScope` | no | stays with the owner, see below |
| PROG-5 | Add a folder pattern with `*` to an allowed program ("Add pattern…" button -> `PromptDialog.Ask` loop with validation) | Full path pattern passing `FolderPattern.Read` | no | stays with the owner, see below |
| PROG-6 | Remove a folder or pattern from an allowed program ("Remove folder" button) | Removes entry from `Folders` | no | stays with the owner, see below |

### Global settings

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| SET-1 | Enable / disable Downloads service ("Downloads service" switch; also manages HKCU Run startup entry and starts/stops `pathweft-downloadd.exe`) | Bool; default `false` | no | PROG-22 |
| SET-2 | View service state chips (Off / Running / Stopped, engine version, Restart needed, Schedule active + until, Refused options, Click'n'Load port problem, damaged settings notice, save errors) + "Refresh" and "Restart" buttons | Read-only chips + Refresh / Restart actions | no | PROG-22 |
| SET-3 | Folders: Download folder (`dir`) + Browse button | Full path; default Windows Downloads folder (`DownloadsSettings.DefaultDir()`) | no | PROG-22 |
| SET-4 | Folders: Sort downloads into folders by file type (`folders.enabled`) and manage rules (name, comma-separated file endings, relative/absolute dir, Browse, Move up, Move down, Remove, Add rule) | Bool (default `false`); default 7 rules: Video, Audio, Images, Documents, Archives, Programs, Torrents | no | PROG-22 |
| SET-5 | Transfers: Simultaneous downloads (`max_concurrent`, `concurrent_below_kbps`) | Mode: By number (1–16, default 5) or By speed (KB/s > 0, default 0) | no | PROG-22 |
| SET-6 | Transfers: Connections per server (`connections_per_server`) | Integer 1–16; default `8` | no | PROG-22 |
| SET-7 | Transfers: Smallest part per connection (`engine["min-split-size"]`) | `1M`, `5M`, `10M`, `20M`, `50M`; engine default | no | PROG-22 |
| SET-8 | Transfers: Tries (`engine["max-tries"]`) | Integer >= 0 (`0` = unlimited); engine default | no | PROG-22 |
| SET-9 | Transfers: Wait between tries (`engine["retry-wait"]`) | Integer seconds >= 0; engine default | no | PROG-22 |
| SET-10 | Transfers: Give up after no answer (`engine["timeout"]`) | Integer seconds; engine default | no | PROG-22 |
| SET-11 | Transfers: Drop servers slower than (`engine["lowest-speed-limit"]`) | Integer KB/s >= 0 (`0` or `<n>K`); engine default | no | PROG-22 |
| SET-12 | Transfers: Keep the server's file date (`engine["remote-time"]`) | Bool; engine default | no | PROG-22 |
| SET-13 | Transfers: When the file exists (`engine["allow-overwrite"]`, `engine["auto-file-renaming"]`) | `"New name"` (`false`/`true`) or `"Overwrite"` (`true`/`false`) | no | PROG-22 |
| SET-14 | Speed: Global download limit (`max_download_kbps`) | Presets 0, 256, 512, 1024, 2048, 5120, 10240, 25600, 51200, 102400 KB/s or custom KB/s >= 0; default `0` | no | PROG-22 |
| SET-15 | Speed: Global upload limit (`max_upload_kbps`) | Same presets or custom KB/s >= 0; default `0` | no | PROG-22 |
| SET-16 | Speed: Limit per download, down (`engine["max-download-limit"]`) | Same presets or custom KB/s >= 0; default `0` | no | PROG-22 |
| SET-17 | Speed: Limit per download, up (`engine["max-upload-limit"]`) | Same presets or custom KB/s >= 0; default `0` | no | PROG-22 |
| SET-18 | Speed: Speed schedule (`schedule`: `enabled`, `days` 1–7 Mon–Sun, `from` HH:mm, `to` HH:mm, `max_download_kbps`, `max_upload_kbps`) | `enabled`: `false`; `days`: `[1,2,3,4,5]`; `from`: `"08:00"`; `to`: `"18:00"`; down: `1024`; up: `256` | no | PROG-22 |
| SET-19 | BitTorrent: Seeding mode (`seeding`, `seed_ratio`, `seed_minutes`) | `none` ("Don't seed", default), `until` ("Until a limit": `seed_ratio` default `1.0`, `seed_minutes` default `60`; 0 = no limit), `always` ("Always"); legacy `ratio1`/`hour1` supported | no | PROG-22 |
| SET-20 | BitTorrent: Peers per torrent (`engine["bt-max-peers"]`) | Integer; engine default | no | PROG-22 |
| SET-21 | BitTorrent: Upload slots (`engine["bt-max-upload-slots"]`, after restart) | Integer; engine default | no | PROG-22 |
| SET-22 | BitTorrent: Peer listening ports (`engine["listen-port"]`, after restart) | Port or range string; engine default | no | PROG-22 |
| SET-23 | BitTorrent: DHT listening port (`engine["dht-listen-port"]`, after restart) | Port or range string; engine default | no | PROG-22 |
| SET-24 | BitTorrent: Feature toggles (`enable-dht`, `enable-dht6`, `enable-peer-exchange`, `bt-enable-lpd`, `enable-utp`, `enable-public-trackers`, `pause-metadata`) | Bool each; engine defaults | no | PROG-22 |
| SET-25 | BitTorrent: More trackers (`engine["bt-tracker"]`) | Comma-separated tracker URLs; default empty | no | PROG-22 |
| SET-26 | BitTorrent: Encryption (`bt-require-crypto`, `bt-force-encryption`) | `allowed` (`false`/`false`), `required` (`true`/`false`), `full` (`true`/`true`) | no | PROG-22 |
| SET-27 | Connection: Proxy (`proxy`: `enabled`, `address`, `user`, `bypass`, plus password in Credential Manager `Pathweft/Downloads/Proxy/v1`) | `enabled`: `false`; `address`: `""` (`http://`, `https://`, `socks5://`); `user`: `""`; `bypass`: `[]` | no | PROG-22 |
| SET-28 | Connection: User agent (`engine["user-agent"]`) | String; engine default | no | PROG-22 |
| SET-29 | Links: Byparr (`byparr.enabled`, `byparr.url`) | `enabled`: `false`; `url`: `"http://localhost:8191"` | no | PROG-22 |
| SET-30 | Links: TorBox (`torbox.enabled`, `torbox.use`, API key in Credential Manager, Check, supported sites table) | `enabled`: `false`; `use`: `both` (default), `torrents`, `hosters` | no | PROG-22 |
| SET-31 | Links: Click'n'Load (`clicknload.enabled`) | Bool; default `false` (port 9666) | no | PROG-22 |
| SET-32 | File hosts: View hosts table, toggle daily update (`hosts.dailyUpdate`), "Update hosts" button, "Open the hosts folder" button | `dailyUpdate`: default `false`; folder: `<profile>\downloads\hosts` | partly | PROG-22 |
| SET-33 | Site sign-ins: List hosts + users (`sites`), Add sign-in (host, user, password in Credential Manager `Pathweft/Downloads/Site/<host>/v1`), Remove sign-in | Host (supports `*.host`), user, password | no | PROG-22 |
| SET-34 | When finished: Unpack finished archives (`unpack.enabled`) and Move archive to Recycle Bin (`unpack.recycle`) | `enabled`: `false`; `recycle`: `false` | no | PROG-22 |
| SET-35 | Agent downloads: Enable (`agent.enabled`) and Agent folder (`agent.dir`) + Browse | `enabled`: `false`; `dir`: `""` (effective `<Downloads folder>\Agent`) | no | PROG-22 |
| SET-36 | Advanced: Browse/filter all non-friendly engine options grouped by category (`general`, `http`, `bittorrent`, `metalink`, `performance`), edit by type (`bool`, `enum`, text/number/size/path/range/list), see "After a restart" chip, validate, and Reset to default | Dynamic catalogue from `pathweft.engineOptions` | no | PROG-22 |
| SET-37 | See which advanced options differ from the default ("Changed") and put one back | Per option | no | PROG-22 |
