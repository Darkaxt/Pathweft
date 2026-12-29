# VaultDrive vaults (S282)

Issue 506. Owner direction (2026-12-26, passed on by VaultDrive's manager): Pathweft shows the real size of an encrypted vault and integrates [VaultDrive](https://github.com/Darkaxt/VaultDrive) natively. VaultDrive opens Cryptomator vaults as a Windows drive. Its program, tray and password windows stay its own; Pathweft is a file manager that knows what such a drive and such a folder are.

Interface: VaultDrive's [host protocol, version 1](https://github.com/Darkaxt/VaultDrive/blob/main/docs/protocol.md), the status pipe only.

## Requirements

| ID | Requirement and acceptance |
| --- | --- |
| VAULT-01 | **A vault folder is recognised** by `vault.cryptomator`, `masterkey.cryptomator` and `d` in one folder, whichever program made it and also when VaultDrive is not installed. Its Properties, its size column, the preview card and the status bar say real size, size as stored and number of files. They are worked out from the sizes of the stored files, in the index or by listing where the folder is not indexed; no file is opened. The rule for one file is the protocol's (`stored-size.json`; both ciphers, the header, the last chunk). A size that no stored file can have counts as stored only, and is named with its number. VaultDrive's unfinished saves (`.vdtmp`) are named apart. It works while the vault is locked. |
| VAULT-02 | **A mounted vault** (file system name exactly `VaultDrive`) shows the vault's own size in the sidebar, on This PC and in Properties. While the host has not counted everything (`figures.complete` false) the last figures are shown with "counting", never the used space of the volume below as if it were the vault's. A total over several drives counts the vault once: as the folder that holds it, not again as the drive. |
| VAULT-03 | **The sidebar** shows the state in words: unlocked, read-only, locks when free, changes from other devices come late, files to check (with their number). Its menu, the drive's menu on This PC and the vault folder's menu offer Lock. Lock asks for `if_free`. When it is busy a window names the programs and their number of files, with "Lock when free", "Lock now" (which says that unsaved changes may be lost) and Cancel; one that waits can be taken back. |
| VAULT-04 | **Nothing of the contents stays.** Names, paths, contents, pictures, sizes per folder, tags read from files and search results of the mounted drive are never written to the index, the content index, archive listings, hash and size caches, preview caches, recent files, operation history, the last session's tabs or diagnostics. What is in memory goes at `locking`, or when the drive disappears without it. A pin the user makes by hand is kept, as he asked for it. |
| VAULT-05 | **The stored files are left alone.** Nothing opens or hashes files below a vault's `d` in the background. Cleanup, duplicates, synchronising by content, bulk rename, tags and the drop bin skip it and say so once. In `d` itself rename, move, delete, new file, paste and drop are not offered; copying out is. The vault folder as a whole can be moved, copied and deleted like any other folder; deleting it says that it is a vault and what is lost. |
| VAULT-06 | **The drive may go at any moment.** Its tabs in both panes, a preview, a search and a running copy end without a freeze: tabs go to This PC, a copy stops with "The vault was locked" and what it had finished. No error window. When the same vault comes back within the session, its tabs are not reopened by themselves. |
| VAULT-07 | **Unlock and check.** A vault folder's menu offers "Unlock with VaultDrive" (`--unlock`, with `--open`) and "Unlock read-only"; a vault with files to check offers "Files to check" (`--check`). The program is found where the protocol says. Without it the entry is "Get VaultDrive", which opens its page. A double click on the folder opens the folder as today. Pathweft never asks for, receives or passes on a password or key, and never connects to the control pipe. |
| VAULT-08 | **The connection.** Pathweft connects to the status pipe of its own Windows session only while a drive of that file system exists or a vault folder is shown, says `hello`, then `subscribe`, and reads what comes. Before the first word it checks that the pipe belongs to the same user. It never waits for the host on the window's thread; an answer has 5 seconds, a lock as long as it takes with a Cancel that only stops the waiting. No host, an older or newer protocol, a broken or oversized line, or a host that ends: the drive is shown like any other drive, still under VAULT-04 to VAULT-06, and connects again when it can. Unknown fields and events are passed over. |
| VAULT-09 | **The way between both sides.** An item on the drive offers "Show the encrypted file", and an item below `d` "Show on the drive" while the vault is unlocked. `known: false` is said in words. A stand-in name (`aliased`) is told in Properties. |
| VAULT-10 | **Copying.** Creation time and the attributes that the vault does not keep are no failure and no difference; modification times count as equal within 2 seconds on such a drive. This holds for copy, move, synchronise, compare folders, verification after a copy and undo. |
| VAULT-11 | **Agents and automations.** `list_vaults` gives folder, drive, state and figures. `get_folder_size` and `get_file_details` give a vault folder's three figures. `list_folder`, `search_files` and `get_file_details` answer nothing about a mounted vault unless "Agents may look into unlocked vaults" is on (Settings, Privacy; off at first); the refusal says so. `set_vault_locked` locks with `if_free` through the usual review window; there is no unlocking. Automations: "A vault was unlocked", "A vault was locked", and the step "Lock vaults" (`if_free`). |
| VAULT-12 | **The rest.** Help has a page; the settings search finds the switch; the settings backup holds it. Diagnostics hold the number of vaults and the protocol's version. The other computers' browsing (paired Pathwefts) treats a mounted vault as VAULT-11 treats agents: not listed unless its owner's switch for it is on. |

## Where it applies

| Way in or sibling | |
| --- | --- |
| Both panes, all views, This PC, the sidebar, folder tree, tabs, saved workspaces, pins | VAULT-01 to 07, 09 |
| Preview, Quick view, thumbnails | VAULT-04, 06: shown, nothing kept |
| Start menu search, taskbar panels, Pathweft index and content search, archive search | VAULT-04 |
| Copy, move, synchronise, compare, undo, drop bin | VAULT-05, 06, 10 |
| Disk space page, Cleanup, Duplicates | VAULT-02, 05 |
| Downloads into a mounted vault | The file is written there; the list keeps its name and folder, as the user chose the place. Named in Help. A lock while one runs is VAULT-06 |
| Agents (MCP), automations, paired computers | VAULT-11, 12 |
| Command line `Pathweft.exe <folder>` | A vault folder or its drive opens like any other; VAULT-01 to 07 follow |
| Other vault programs (Cryptomator's own drive) | VAULT-01 and VAULT-05 hold for the folder. Its drive has no fixed file system name and no way to ask it: it stays a drive like any other |

## The protocol, row by row

Used: `hello`, `list`, `subscribe` with all five events, `lock` in its three modes, `stay_unlocked`, `encrypted_path`, `real_path`, `--unlock`, `--read-only`, `--open`, `--check`, the registered program, the file system name, `stored-size.json`. `--drive` is not offered: VaultDrive's own window has that choice. The control pipe belongs to VaultDrive's tray and carries secrets: Pathweft has no use of it by VAULT-07.

## Review focus

1. A vault of several hundred thousand stored files on a slow cloud folder: sizes come step by step and the window stays usable.
2. The drive goes in the middle of a copy, a preview of a video and a search at the same time.
3. A program that made a pipe of the host's name first, or a host that never answers.
4. The profile folder, searched for a file name that only existed on the mounted drive: not found, also after a crash.
5. A folder that only looks like a vault (the three names, but no stored files, or a `d` with ordinary files in it).
