# Mega links: what JDownloader offers, and what Pathweft does

The owner, on leaving Mega out: "this is not an excuse not to fix it". The reference is JDownloader's part for Mega (`MegaConz` for files and
folders, `RewriteMegaConz`, `MegaEncDecrypter`, `MegaConzConfig`; source of 2026-12-23, https://jdownloader.org). Requirement: HOST-17 in
[DOWNLOADS-HOSTS.md](DOWNLOADS-HOSTS.md). Everything about Mega in the first release is for links without an account; rows marked **Missing** are
not there yet, so that release is a partial one.

| JDownloader | Pathweft |
| --- | --- |
| File links of mega.nz and mega.co.nz: `/file/`, `/embed/`, `#!`, and with `%21` or `%23` | The same |
| Folder links: `/folder/`, `#F!`, also to one file or one folder inside | The same |
| Links of other programs: `mega:#!`, `chrome://mega/content/secure.html#!`, `mega://enc?`, `enc2?`, `fenc?` | The same, also when they stand in pasted text |
| Name and size before the download | The same, in the Add box |
| A link without its key, or with a wrong one: asks for the key, up to three times, or not at all by a setting | The Add box shows its password field and looks again as often as wanted (a list sent by a page says to send the link again instead, as the box has no links to look at); a link that has its key keeps it. Nothing pops up by itself, so there is no setting to stop it |
| A folder of any length | At most 500 files at once, as for every page and folder; the Add box says how many are missing, and links to the folders inside, where there are any, get more. What one folder has beyond 500 files cannot be reached yet (**Missing**: MEGA-R4). A program's request takes 256 |
| Folders inside a folder; the full path or only the last folder as the package's name | The folders themselves are made; an option gives each package a folder of its own |
| Keeps a folder's list for 0 to 60 minutes, so that adding it again is faster | A folder is read once when it is added, and each file then has what it needs with it; adding it again reads what is in it now |
| Up to ten connections for a file, resuming | The same, with the limits of the Downloads page |
| Downloads the encrypted file and decrypts it afterwards, with a temporary file by a setting, one or several at a time by a setting | Decrypts while it writes: no second pass, no second file, no extra room on the disk |
| Checks the decrypted file against the value in its key | The same; the row says so when it does not match, and Resume then fetches the file again under a new name |
| Transfer limit: waits as long as Mega says, at most 10 to 360 minutes by a setting (10 at first), for that file or for all of Mega | Waits as long as Mega says, at least 30 minutes. Resume tries at once; the other files find out for themselves |
| Transfer limit: gets a new internet address (reconnect), by a setting | **Missing**: MEGA-R2 |
| Does not start files over 5 GB without an account, by a setting | Starts them; at the limit the row waits and goes on with the same file |
| Busy answers (500, 503, -3, -4, -6, -18): waits 5 or 10 minutes | The same |
| Gone, taken down, no access, expired | The same, in words |
| A file that was taken down but still has a preview picture | Gone, as in JDownloader: its code for the picture (`getPreviewURL`) stands inside `if (false)` with the note "decryption still missing" and never runs, so it offers nothing here |
| Multi-hosters for Mega, by a setting; a file begun by one can start again from the beginning, by a setting | TorBox with its own switch; its bytes are the plain file, as ours are, so nothing has to begin again |
| Always encrypted connections, by a setting; the shared address of the API, by a setting; few headers, by a setting | Always encrypted, the shared address, few headers |
| Checks the account's reserved traffic, by a setting | **Missing**: MEGA-R1, which shows it beside the traffic left, so no setting is needed |
| Signing in with a Mega account, free or paid: its larger limit, its type, its end and the traffic left | **Missing**: MEGA-R1 |

## What is still to come

The owner's words of 2026-12-26 hold for these rows too. MEGA-R5 (megaup.net, another site) is in issue 462 and waits for a public link to a harmless file.

| ID | Requirement |
| --- | --- |
| MEGA-R1 | **A Mega account.** A site sign-in for `mega.nz` (Settings, Downloads, Site sign-ins; DL-21) signs in to Mega as the reference does, for accounts of both kinds (`v` 1 and 2). The address of a file is then asked for with the account; names, sizes and folder lists as before without it. The line of the sign-in says the type of the account, its end, and the traffic left of how much, with what running transfers have reserved; Check asks again. An account with a second factor asks for its code there, and only there: a download never waits for a code. |
| | The session is kept in Credential Manager (`Pathweft/Downloads/Site/mega.nz/session/v1`), as the reference keeps it, so that no code is asked for again after a restart. Password, session, keys and code are in no file, log, notice, diagnostics or answer. Removing the sign-in signs out at Mega and forgets the session. |
| | What goes wrong with the account stops no download: a refused sign-in, a missing code or a blocked account is said at the sign-in's line and once as a notice, and files go on without the account. At the account's limit a file is tried once without the account, and waits for the earlier of both ends when that is limited too. An expired session is renewed once by itself. |
| MEGA-R2 | **A new internet address at a limit.** A setting, off at first: at a limit that a site sets per internet address, Pathweft gets a new address, in one of two ways the user picks: the router is asked to connect again (UPnP, `ForceTermination`), or a program the user names is run. It happens when no download is running that would have to begin again, at most once at a time, and at most three times an hour. Afterwards the public address is compared with the one before: when it changed, the files that waited for that limit start at once; when it did not, they wait as they do today and the page says so. With an account's limit it does nothing, as a new address changes nothing there. |
| | It holds for every site whose limit is per address, not for Mega alone: the sites' own files say which of their waits is one, as the reference tells them apart (`ERROR_IP_BLOCKED`). |
| MEGA-R4 | **Folders of any length.** A folder's list shows all its files, up to 20,000 of one folder, in the Add box and for programs. The Add box stays usable with that many: its list draws only what is in view, and all, none and the filter work on the whole list. A program reads a long list in parts and sends its choice in several requests of at most 256 files. The limit of 500 stays for what is gathered from pages, where each link costs a request. |

### Where it applies

| Way | MEGA-R1 | MEGA-R2 | MEGA-R4 |
| --- | --- | --- | --- |
| Settings, Downloads | sign-in line, Check, code, remove | the setting, the way, Try it | not applicable: nothing to set |
| Add box, Downloads page | the row says "with your account" in Details | the row says "for a new internet address" | the list, all, none, filter, the count |
| Programs with the third switch | `sites` tells the state; adding and removing a sign-in as today (SET-33), with `code` | the setting as every other one | `find` in parts, `submit` in several requests |
| Other programs | their files use the sign-in as with every site today | the same | the same |
| Agents (`download_request`) | the same requests, a change waits for Apply | the same | the same |
| Restart of the service, settings backup | session kept on this PC, not in the backup; the sign-in as today | setting in the backup, not the program's path | the chosen files are kept as today |
| Other sites | their sign-ins are as today: this is Mega's own procedure | every site with a limit per address | every site that gives a folder's list in one answer |

### Plan

1. The account: keys and sign-in in `src/mega/account.rs` with made-up accounts; session, renewal and fall-back in the resolver; the line in Settings; the programs' requests.
2. The long folders: the limit per list, the Add box, the parts for programs.
3. The new address: UPnP and program behind one trait, the rule when it may run, the setting; then the sites' files that name such a limit.
4. Service tests with made-up servers, the downloads scenario, Help, audit, release.

### Limits of the checks

- No check asks mega.nz, a real router or a real address service, and none ends the owner's connection. A real account, a real limit and a real new address are tried by the owner only.

### Review Focus

- The password was changed at Mega while a session is kept.
- The service restarts between the address and the first byte of a file asked for with the account.
- The limit is reached while an ordinary download without resume is running.
- A folder with 20,000 files is added, filtered and stopped half-way.
- Two PCs behind one router: the address changes although this one did not ask.
