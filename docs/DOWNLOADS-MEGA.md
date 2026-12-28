# Mega links: what JDownloader offers, and what Pathweft does

The owner, on leaving Mega out: "this is not an excuse not to fix it". The reference is JDownloader's part for Mega, source of 2026-12-23,
https://jdownloader.org, which has it twice: `MegaConz` (hoster and folders), `RewriteMegaConz`, `MegaEncDecrypter`, `MegaConzConfig`; and the
newer `MegaNz`, `MegaNzFolder`, `MegaNzConfig`, `MegaNzFolderConfig`. Where they differ, the newer one counts, and the row says so. Requirement: HOST-17 in
[DOWNLOADS-HOSTS.md](DOWNLOADS-HOSTS.md). Everything about Mega in the first release is for links without an account; rows marked **Missing** are
not there yet, so that release is a partial one.

| JDownloader | Pathweft |
| --- | --- |
| File links of mega.nz and mega.co.nz: `/file/`, `/embed/`, `#!`, and with `%21` or `%23` | The same |
| Folder links: `/folder/`, `#F!`, also to one file or one folder inside | The same |
| Links of other programs: `mega:#!`, `chrome://mega/content/secure.html#!`, `mega://enc?`, `enc2?`, `fenc?` | The same, also when they stand in pasted text |
| Name and size before the download | The same, in the Add box |
| A link without its key, or with a wrong one: asks for the key, up to three times, or not at all by a setting; the newer part has one such setting for files and one for folders | The Add box shows its password field and looks again as often as wanted (a list sent by a page says to send the link again instead, as the box has no links to look at); a link that has its key keeps it. Nothing pops up by itself, for files or folders, so there is no setting to stop it |
| A folder of any length | At most 500 files at once, as for every page and folder (**Missing**: MEGA-R4). A program's request takes 256 |
| After a folder's list, asks for what changed since (`sc`, from the list's `sn`): the list may come from Mega's cache | **Missing**: MEGA-R5 |
| A link to a file or folder inside a shared folder that is no longer there, or is empty: offers everything in the shared folder instead | Says that it is gone or empty (**Missing**: MEGA-R6) |
| Folders inside a folder; the full path or only the last folder as the package's name, by a setting. The package's name is also its folder on the disk | The folders themselves are made, all of them. Both names are seen at once instead of one by a setting: the list is grouped by the whole path (**Missing**: MEGA-R4) |
| Keeps a folder's list for 0 to 60 minutes, by a setting (5 at first), so that adding it again, or many links into it, asks once | **Missing**: MEGA-R7 |
| Up to ten connections for a file, resuming | The same, with the limits of the Downloads page |
| Downloads the encrypted file and decrypts it afterwards, with a temporary file by a setting, one or several at a time by a setting | Decrypts while it writes: no second pass, no second file, no extra room on the disk |
| Checks the decrypted file against the value in its key. The newer part has a choice for one that does not match: fail and keep the file (at first), fail and delete it, fetch it once more and then either, or ignore it | Checks; keeps the file, the row says so, and Resume fetches it again under a new name. The other choices are **missing**: MEGA-R8. Ignoring is left out: the kept file is there to be used, and the row does not call a damaged file complete |
| Transfer limit: waits as long as Mega says, at most 10 to 360 minutes by a setting (10 at first), for that file or for all of Mega, by a setting | Waits as long as Mega says, at least 30 minutes, also over a restart: better than a longest wait of our own, which only asks again while the limit still holds. Resume tries at once. The choice of all files is **missing**: MEGA-R9 |
| Transfer limit: one of three choices (not the one at first) gets a new internet address (reconnect) and starts again | Left out: see "What is left out" |
| Does not start files over 5 GB in free mode, that is without a paid account, by a setting (on at first) | Starts them; at the limit the row waits and goes on with the same file. The setting is **missing**: MEGA-R9 |
| Busy answers (500, 503, -3, -4, -18): waits 5 or 10 minutes. -6 (too many requests for this file): gone when it is met while the name is asked for, 5 minutes while the address is | The same waits; -6 is a wait in both places, as it says nothing about the file being gone |
| Gone, taken down, no access, expired | The same, in words |
| A file that was taken down but still has a preview picture | Gone, as in JDownloader: its code for the picture (`getPreviewURL`) stands inside `if (false)` with the note "decryption still missing" and never runs, so it offers nothing here |
| Multi-hosters for Mega, by a setting; a file begun by one can start again from the beginning, by a setting | TorBox with its own switch; its bytes are the plain file, as ours are, so nothing has to begin again |
| Always encrypted connections, by a setting; the shared address of the API, by a setting; few headers, by a setting | Always encrypted, the shared address, few headers |
| Takes the account's reserved traffic off what is left, by a setting | **Missing**: MEGA-R1, which shows both figures, so no setting is needed |
| Signing in with a Mega account, free or paid: its larger limit, its type, its subscription's cycle, its end, the traffic left of how much, and how much of it is given to others; an account that gives all of it to others cannot be used, and is told so | **Missing**: MEGA-R1 |
| An account at its limit is left alone until the limit ends | **Missing**: MEGA-R1 |

## What is left out

| What | Why |
| --- | --- |
| A new internet address at the limit | It gets round a limit that the site sets, and HOST-17 says: "there is no way round the limit". It also cuts every other connection of the house. The better feature that is there: the row waits as long as Mega says and goes on by itself with the same partial file. JDownloader does not do it unless the user chooses it. The owner is told about this row with the release. |
| Ignoring a damaged file | The row above. |

## What is still to come

The owner's words of 2026-12-26 hold for these rows too. megaup.net, another site, is in issue 462 and waits for a public link to a harmless file.

| ID | Requirement |
| --- | --- |
| MEGA-R1 | **A Mega account.** A site sign-in for `mega.nz` (DL-21) signs in to Mega as the reference does, for accounts of both kinds (`v` 1 and 2). The address of a file is then asked for with the account; names, sizes and folder lists as before without it. |
| | **Check** asks Mega once and shows: the kind of account, the subscription's cycle and its end, the traffic in all, used, reserved by running transfers, and what can be used (all less used, and less reserved, each taken off once); the part given to others, in per cent and reserved. A figure Mega did not send is shown as not known, never as 0. An account that gives 100 % of its traffic to others says that it cannot be used for downloads, however much is left. Nothing of this is asked for a file. |
| | **One state for every way in.** Settings, the Add box, `submit` with `sign_in`, `settings` with `secrets.sign_ins` and an agent's approved request all save through one place (`DownloadSignIns`), and the service has one account state. The newest save or removal wins: an answer to a Check or a sign-in that began before it is thrown away, and its session is ended and not kept. Removing the sign-in ends the session at Mega and forgets it here, also when Mega cannot be reached. |
| | **The code of a second factor** is typed by the user in Settings, after Check or saving. Programs and agents cannot send one: their answer and the row in Settings say `needs_attention` with the reason. A download never asks for a code and never waits for one. |
| | **The session** is kept in Credential Manager (`Pathweft/Downloads/Site/mega.nz/session/v1`), so no code is asked for again after a restart. It is never sent through Byparr. Password, session, keys and code are in no file, log, notice, diagnostics or answer. An ended session is renewed once by itself. |
| | **A sign-in that does not work** (refused, a code needed, blocked, all traffic given to others) stops no download: it is said at the sign-in and once as a notice, Mega is not asked again with it until the user changes or checks it, and files go on without the account. |
| | **At the account's limit** a file waits as long as Mega says, as without an account. It is not tried without the account, and no other file asks with the account before that time. The time and the partial file are kept over a restart. Removing or changing the sign-in does not end a file's wait; Resume does, as today. |
| MEGA-R4 | **Folders of any length.** What a site gives in one answer is listed whole, however many files it has; only the size of the answer bounds it (256 MB for Mega), and an answer that is too large is an error that says so. The limit of 500 stays for links that are each looked at with a request, and counts only those, so that a long folder takes no place away from the links beside it. |
| | The Add box stays usable: its list draws only what is in view, is grouped by the whole path, and gets a search field; All and None then work on what the search shows, the rest keeps its state, and the count is of all that is chosen. Cancel works while it is read. |
| | Programs read a list in parts: an answer to `find` with `"full": true` holds at most 500 links, with `links_total` and `next_from`; `find` with the session and `from` gives the next part without asking the site. `submit` with `"keep": true` keeps the list for another request with a key of its own. Each file of a list can be taken once: one that was taken already is refused by name. A repeated key gets its first answer, also when that answer was lost. Without `keep` the list ends with the first submission, as today; 256 files for each submission, 500 for `take` and all other limits stay. A list sent by a page stays with the program that took its first part until it takes the last one, forgets it, or the half hour is over. |
| MEGA-R5 | **The folder as it is now.** After the list, what changed since it is asked for as the reference does: new files are added, changed names are used, deleted files are left out. It ends when an answer brings nothing new. When this fails, the list is shown with a note. |
| MEGA-R6 | **A place in a folder that is gone or empty.** The Add box says so and lists the whole shared folder, with nothing chosen. A program gets the same, each link with `"chosen": false`, and a `submit` without `take` takes none of them. |
| MEGA-R7 | **A folder's list for a while.** The answer of a folder is kept in memory for 0 to 60 minutes, by a setting (5 at first, as in the reference), for the same folder; "Look again" always asks. Several links into one folder that are added together ask once. At most 64 MB are kept, the oldest goes first. |
| MEGA-R8 | **A file that does not match its key**, by a setting: keep it (at first), delete it, or fetch it once more and then keep or delete it. The check itself always happens. |
| MEGA-R9 | **At the limit, and large files.** Two settings, off at first: at the limit all files of Mega wait, and not only the one that met it; files over 5 GB are not started without a paid account, and the row says why. The size known from the list is used, nothing is asked for it. |

### Where it applies

| Way | Account (R1) | Long lists (R4 to R6) | Settings (R7 to R9) |
| --- | --- | --- | --- |
| Settings, Downloads | list, Add, Check, code, remove | not applicable: nothing to set | a part "Mega" |
| Add box | its sign-in fields save there; no code, "needs your attention" with the way to Settings | list, search, grouping, count, nothing chosen for R6 | obeyed |
| Downloads page | Details say "with your account"; the wait's text | the rows as today | the reasons in the row |
| Lists sent by a page (Click'n'Load) | as the Add box | the same box; a program that takes one, see R4 | obeyed |
| Programs, plain requests | their files use the account | `find` and `submit` keep their contract of 256; a longer list is refused as today and says that a full request can read it | obeyed |
| Programs, full requests | `secrets.sign_ins` lists the state without secrets, saves and removes with the right for it; `submit` with `sign_in` | `from`, `next_from`, `keep` | `settings` reads and changes them as every other one |
| Agents: `download_request` | the same, each change waits for Apply | the same | the same |
| Agents: `find_download_links`, `download_add` | their files use the account | they keep 64 files and say how many there are, and that `download_request` reads the rest | obeyed |
| Restart of the service | session, time of the limit and partial file are kept; nothing asks for a code | chosen files are kept as today; a list that was not added yet ends, as today | kept |
| Settings backup | not applicable: it leaves out the downloads service's settings and all secrets (`SettingsBackup.cs`) | not applicable | the same |
| Other sites with a list in one answer | not applicable: the sign-in is Mega's own | every one: web folders, Filemail, Smash, Internet Archive and the script hosts lose their own cut | not applicable: Mega's own |

### Plan

1. The service, with made-up servers: account, sign-in and its one state; the wait at the limit; the list without a cut, in parts and in several submissions; changes since the list; the place that is gone; the four settings. Its tests come here and not at the end.
2. The app: Settings, Add box, the row's texts, the programs' and agents' requests.
3. The downloads scenario, Help, audit, release.

### Checks before the pages are built (step 1)

- Account: both kinds against another implementation's values; a paid plan with reservations, all traffic given to others, missing figures; replaced and removed while a delayed Check runs; a restart before the first byte.
- Limit: with a clock of its own, no request before the time is over, then the original file goes on once.
- Lists: 20,001 files and one ordinary link beside them; the last file is found, chosen and added; stopped half-way; the same names when listed again; a sibling site with more than 500 files.
- Two submissions from one list, the first answer lost: exactly the chosen files, once, and no second question to the site.

### Limits of the checks

- No check asks mega.nz. A real account and a real limit are tried by the owner only.

### Review Focus

- The password was changed at Mega while a session is kept.
- The service restarts between the address and the first byte of a file asked for with the account.
- The sign-in is removed while files download with it.
- A folder with 20,001 files is added, searched and stopped half-way.
- A program takes the first part of a list that a page sent and never comes back.
