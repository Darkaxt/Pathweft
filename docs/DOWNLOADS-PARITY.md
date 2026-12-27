# Programs can do everything the Downloads page can (S283)

Owner, 2026-12-27: "Tell it to stop [...] excluding features from the pipeline, there should be full parity between identical feature types".

The original is Pathweft 1.1.290 itself: the Downloads page, its Add box, its Details and its settings. The other side is `Pathweft.exe --downloads` of [DOWNLOADS-PROGRAMS.md](DOWNLOADS-PROGRAMS.md). The list below has one row for each thing a person can do, set or see there. It decides what is built.

## Requirements

They continue PROG-01 to PROG-12 and replace PROG-03's "Magnets, torrents and downloads through TorBox are not taken" and the last sentence of PROG-10 for a program that asks for more.

| ID | Requirement |
| --- | --- |
| PROG-13 | What goes in. `find` and `submit` take every link the Add box takes: http, https, ftp, sftp and magnet links, `text` with links in any form the box reads, and `file`, the full path of a torrent, metalink or container file (.dlc, .ccf, .rsdf). `submit` takes `password` as `find` does. A link to a torrent or metalink is started as one with `"torrents": "start"`; without that it is saved as a file, as before. |
| PROG-14 | What `find` says: all the box shows. Package, folder, kind, size, state and its reason, mirrors, the time to ask again, what TorBox has, and the files inside a torrent with number, path and size. With `"wait": false` it answers at once with a `session`; asking for that gives how many of how many are checked, and `forget` ends it. The limit is the box's own 500 links. `capabilities` also names the sites whose script has a problem, with that problem. |
| PROG-15 | Choosing. `submit` takes a `session` with the numbers of the links to take, without asking the sites again, and for a torrent or metalink the numbers of its files. `"choose_files": true` holds a magnet until its files are known; the submission then says `choose_files`, and `change` picks them. |
| PROG-16 | The folder. Without `folder` the settings' folder with its rules by file type holds, and `subfolders` makes a folder for each package. An allowed program needs no review for that only when every folder that results lies inside one of its own. |
| PROG-17 | TorBox. `"torbox": true` sends what TorBox takes through it, as the switch in the box does, also what only TorBox opens. It is off without that word, so no program that exists starts to use the account. The submission shows TorBox's part of the work with its progress. |
| PROG-18 | Options of a submission: name, connections, download and upload limit, referer, user agent, cookies, headers, checksum, sign-in, seeding ratio and time, most peers, order of the pieces, and `start` now, next or paused. They are built and checked by the code the Add box and Details use, and a wrong one is refused with its reason before anything is added. |
| PROG-19 | `change` on a submission or some of its files: every option Details can change, which files of a torrent are fetched, the place in the queue (top, up, down, bottom) and starting at once. `cancel` with `"delete_files": true` also deletes what was downloaded, by the rules of the page: only files that are proven to be the download's own. |
| PROG-20 | `status` also has source, mirrors, uploaded bytes, upload speed, time left, seeding, and the note about unpacking. `details` gives all of the Details tabs for one file: pieces, connections, files, mirrors, peers, trackers, servers, options, the speeds of the last five minutes and the link to copy. |
| PROG-21 | The whole list. `list` gives all downloads as the page has them, with the totals of the Downloads card, what has finished since a time, and links a browser has sent that wait for an answer. Pause, resume, cancel, change and details take a download of that list, or all of them, and `clear_finished` clears it. A program reaches downloads that are not its own only with the owner's right for it (PROG-23) or after a review. |
| PROG-22 | Settings. `settings` reads every setting of the Downloads pages with its range and default, and changes them through the same checks, with the actions beside them: check the TorBox account, its sites, update the hosts, restart the service. Passwords and keys can be set or removed and are never given back. While Downloads is off, `settings` may ask to turn it on, always with a review. |
| PROG-23 | What the owner allows. In the review window and in Settings an allowed program has three switches, each off at first: use the TorBox account, upload (a torrent sends to others while it runs), and all downloads and settings. What a program asks beyond them opens the review window, which names it. A program allowed before this release goes on as it was, with all three off. |
| PROG-24 | CAPTCHAs. `status` names the kind, the site and the file of one that waits, and the program can cancel it. |
| PROG-25 | A site blocked by Control D: `status` names the domain. `allow_domain` opens the same review window as the button on the page, each time, also for an allowed program. |
| PROG-26 | No drift. The operations and options of the page and those of the command come from one table in the source. A check fails when the page, the Add box, Details or a setting has one that the command has not, unless it stands in this document as a way of handling the window or as the owner's. |
| PROG-27 | Existing programs. Protocol 1, its members, answers and defaults stay as they are; `capabilities` lists in `can` what is new. A repeated key gives the same submission; it is refused when links, folder or any option differ. Secrets among them are compared by their hash and not written down. |

## What stays with the owner

- **Answering a CAPTCHA (CAP-2).** It asks whether a person is there. DL-31 has said so from the start: "A CAPTCHA still waits for the owner".
- **The list of allowed programs and their rights (PROG-3 to PROG-6).** Owner, 2026-12-24: "include a whitelist so I can authorized [a program] to work without my supervision". A program that could change the list would authorize itself. It can read its own entry.

Everything else is reachable, by a right the owner has given or by a review.

## Plan

1. One table of operations and options, and the logic that lives in window classes moved out of them: building and checking the options of a download, starting at once with a fixed number of places, clearing what has finished, putting a magnet link together, checking settings. The page uses it first, with the scenario unchanged.
2. The service: `pathweft.programAdd` takes the full plan that `pathweft.addResolved` has. A submission keeps what was asked, follows a torrent and a TorBox job, and takes notes from Pathweft about unpacking.
3. The command: the new requests and members, the rights and the review window.
4. Settings (rights of each program), Help, the document of the command with examples, the check against drift.

Checked by the downloads scenario on this PC only, with a made-up TorBox, tracker, peers, sites and Control D.

## Review focus

- A program that exists sends the same request as before: no TorBox, no upload, a link to a torrent saved as a file.
- A torrent whose files are chosen after a restart, and one whose key is used again with another choice.
- A right taken away while its downloads run: they stop being reachable, and what runs goes on as the owner sees it.
- `all` or `delete_files` by a program without the right touches nothing before Apply.
- A password or cookie in a request is in no answer, log, list or diagnostics file.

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
| ADD-11 | Partial add when some links are gone or lead to no file | In Add box: offline/nofile rows are unchecked (`CanTake = false`), remaining checked rows can be added | yes | in place |
| ADD-12 | Idempotent submission with client-chosen `key` and `dry_run` check | `key`: string <= 200 chars; `dry_run`: bool (default `false`) | yes | in place |
| ADD-13 | Add from file explorer folder context menu ("New -> Download…") | Local folder only (refused for archive, search, virtual, remote) | no | PROG-16 |
| ADD-14 | Add from file explorer file context menu ("Download here" on `.torrent`, `.metalink`, `.meta4`, `.dlc`, `.ccf`, `.rsdf`) | File's own parent folder | no | PROG-16 |
| ADD-15 | Keyboard shortcuts in Add box (`Ctrl+Enter` in multiline boxes, `Enter` in single-line boxes to Add; `Enter` in password box to Look again; `Escape` to Cancel) | `Ctrl+Enter`, `Enter`, `Escape` | no | none: keys of the Add box; the functions are ADD-1 to ADD-14 |

### Choice of files

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| FILES-1 | Select/deselect individual resolved links in the Add box (per-link checkboxes + "All" checkbox) | Bool per row; default `true` for `Wanted` links, `false` and disabled for offline/nofile | partly | PROG-15 |
| FILES-2 | Select/deselect individual files inside a multi-file `.torrent` or `.metalink` before adding | File indices (1-based `int[]`) per link ID; default all | no | PROG-15 |
| FILES-3 | Pause a magnet link once metadata arrives ("Choose files" state) so user can pick files before downloading | Setting `pause-metadata` = `true`/`false`; row note `"Choose files"`; context menu "Choose files" | no | PROG-15, PROG-19 |
| FILES-4 | View files of an existing download (index, relative path, size, progress %, selected) and change file selection later without losing downloaded data | 1-based file indices (`select-file`), at least 1 required; Apply / Start button | no | PROG-15, PROG-19 |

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
| OPT-14 | Set per-torrent piece order (`bt-piece-selection-strategy`) in Details > Options | `default` ("As they come"), `sequential` ("In order (for watching)"), `rarest-first` ("Rarest first"); default `default` | no | PROG-18, PROG-19 |
| OPT-15 | Validate per-download options before applying | Returns per-option error map `{name: message}` | no | PROG-18 |
| OPT-16 | Read current options of one download | Dictionary of option name -> value | no | PROG-20 |

### Start and order

| Row | What a person can do or see | Values | A program in 1.1.290 | Requirement |
| --- | --- | --- | --- | --- |
| ORDER-1 | Choose start mode when adding ("Start now", "Start next", "Add paused") | `now`, `next`, `paused`; default `now` | no | PROG-18 |
| ORDER-2 | Force start a waiting or paused download (context menu "Force start") | Selected waiting/paused non-job rows; by-speed uses `pathweft.forceStart`, by-number moves to pos 0 and pauses/resumes last active | no | PROG-19 |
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
| RUN-4 | Resume all paused or failed downloads (toolbar "Resume all") | All paused/failed downloads | no | PROG-21 |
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
| REM-6 | Open Add box pre-filled with a download's link and folder (context menu "Add again") | Single non-job row | no | PROG-20, PROG-13 |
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
| PROG-2 | View list of allowed programs and their folders/patterns in Settings (shown only while at least one exists; tooltip shows exe path) | Array of `AllowedProgram` | partly | in place |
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
