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
| A folder of any length | At most 500 files at once, as for every page and folder; the Add box says how many are missing, and links to the folders inside, where there are any, get more. What one folder has beyond 500 files cannot be reached yet. A program's request takes 256 |
| Folders inside a folder; the full path or only the last folder as the package's name | The folders themselves are made; an option gives each package a folder of its own |
| Keeps a folder's list for 0 to 60 minutes, so that adding it again is faster | A folder is read once when it is added, and each file then has what it needs with it; adding it again reads what is in it now |
| Up to ten connections for a file, resuming | The same, with the limits of the Downloads page |
| Downloads the encrypted file and decrypts it afterwards, with a temporary file by a setting, one or several at a time by a setting | Decrypts while it writes: no second pass, no second file, no extra room on the disk |
| Checks the decrypted file against the value in its key | The same; the row says so when it does not match, and Resume then fetches the file again under a new name |
| Transfer limit: waits as long as Mega says, at most 10 to 360 minutes by a setting (10 at first), for that file or for all of Mega | Waits as long as Mega says, at least 30 minutes. Resume tries at once; the other files find out for themselves |
| Transfer limit: gets a new internet address (reconnect), by a setting | **Missing** |
| Does not start files over 5 GB without an account, by a setting | Starts them; at the limit the row waits and goes on with the same file |
| Busy answers (500, 503, -3, -4, -6, -18): waits 5 or 10 minutes | The same |
| Gone, taken down, no access, expired | The same, in words |
| A file that was taken down but still has a preview picture: downloads the picture | **Missing** |
| Multi-hosters for Mega, by a setting; a file begun by one can start again from the beginning, by a setting | TorBox with its own switch; its bytes are the plain file, as ours are, so nothing has to begin again |
| Always encrypted connections, by a setting; the shared address of the API, by a setting; few headers, by a setting | Always encrypted, the shared address, few headers |
| Checks the account's reserved traffic, by a setting | **Missing**, with the account |
| Signing in with a Mega account, free or paid: its larger limit, its type, its end and the traffic left | **Missing** |
