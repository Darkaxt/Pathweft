# Pictures out of game files (S279): what the references offer, where it applies, the plan

Owner (2026-12-26): "can you launch a Gemini thread to review that most ROMs that support it gets their banner extracted?" and, for Switch files, the link https://github.com/proconsule/nspindexer. The requirements GAME-09 to GAME-13 are in [GAMES.md](GAMES.md); this document holds the lists they are checked against. Status is in issue 440.

## References

| Part | Reference | Used for |
| --- | --- | --- |
| Switch | nspindexer at 9108bf5f (PHP); the format pages NCA, NACP and Ticket of switchbrew.org | GAME-09 |
| GameCube `.rvz`, `.wia` | Dolphin's description `docs/WiaAndRvz.md` | GAME-10 |
| PSP, Wii U, DS | rom-properties 2.9, as for the readers already here | GAME-11, GAME-13 |

## What nspindexer reads from a file

Its "ROM Info" window and the readers behind it, row by row.

| # | nspindexer | Pathweft |
| --- | --- | --- |
| N1 | Opens `.nsp`, `.nsz` (PFS0) and `.xci`, `.xcz` (HFS0, secure partition); tells the type by content | Already here (GAME-04). The reader then needs positions and sizes of the parts too, not only names |
| N2 | Key file (`prod.keys`) named in its configuration; without one only N12 | GAME-09a |
| N3 | Icon, the first `icon_*.dat`; not shown for DLC | GAME-09b: the icon of the language the title is taken from, else the first |
| N4 | Title and publisher, for American English, British English and Japanese only | GAME-09c: all languages |
| N5 | Version as people read it ("1.2.0") | GAME-09d |
| N6 | Version number ("v131072") | GAME-09d |
| N7 | Title ID from the package's own description, not from a ticket's name | GAME-09d |
| N8 | Base game, update or DLC | GAME-09d |
| N9 | Title ID of the game an update or DLC belongs to (read, not shown) | GAME-09d: shown as "Belongs to" |
| N10 | SDK version | GAME-09d |
| N11 | Title key as the ticket holds it (encrypted), or that there is no ticket | GAME-09d |
| N12 | Without keys: Title ID and version from `.cnmt.xml`, else Title ID from the ticket | GAME-09e; the ticket is already read |
| N13 | "ROM Info could not be read." | The card says "Encrypted" with the reason: no key file, a key missing in it, or a damaged file (GAME-09f) |

Errors in it that are not copied: it takes the entries of an inner PFS0 to be 0x20 bytes long (they are 0x18, so only the first file is found); it always uses the key area and never a ticket's key; it takes the picture from whatever comes first; it reads whole sections into memory.

## What else nspindexer does

A web page over one folder of games. These functions are not about the pictures game files hold; the owner was told on 2026-12-26 that the online list is not planned unless he wants it.

| nspindexer | Pathweft |
| --- | --- |
| List of the titles with picture, refresh, search box | In place and better: every folder's tiles and lists with the game's own picture, refresh, filter, and the index search over all drives |
| Size of each file; download link | In place: the file is there to copy, open or send |
| Names, banner, introduction, release date and newest version from an online list of titles | Not part of this stage; offered to the owner on 2026-12-26 |
| Updates and DLC below their game; files it cannot match | Not part of this stage. N8 and N9 say of each file what it is and what it belongs to |
| Rename after title, ID and version (needs the online list) | Not part of this stage |
| Net install to a console, lists for Tinfoil and DBI | Not part of this stage: a server for a console, not a picture |

## Requirements in detail

| ID | Requirement |
| --- | --- |
| GAME-09a | Settings, Preview, under Game files: "Switch key file" with Choose and Remove, showing the file's name and whether the keys needed were found in it (yes, or which kind is missing, never a value). Off until chosen. Pathweft never looks for one. The file is read when a Switch file is, and again after it changed; its content stays in memory only, and is in no log, message, diagnostics or backup. |
| GAME-09b | With it, `.nsp`, `.nsz`, `.xci` and `.xcz` show the game's icon in lists, tiles, the preview and above an archive's tree. Without it lists read none of these files. |
| GAME-09c | Title and publisher in the order American English, British English, then the first language filled, in both ways of storing titles (plain, and Deflate from system 21 on, where more languages can follow the first 16); the languages as for DS files. |
| GAME-09d | The card's rows: title ID, type (Game, Update, DLC), what it belongs to, version and version number, SDK, key generation, title key as in the ticket or "No ticket". |
| GAME-09e | Without keys: title ID and version number from a `.cnmt.xml` in the package, else what is shown today. |
| GAME-09f | A part whose key is missing or wrong leaves its rows out, and the card says which kind is missing. The header's magic decides whether a key fits. |
| GAME-10 | GameCube `.rvz` and `.wia` show the banner and the region the disc itself states, for every compression the formats have (none, PURGE, bzip2, LZMA, LZMA2, Zstandard) and any chunk size up to 16 MB. Padding the format makes up from a seed is read as zeros: no banner lies in it. Wii discs in them stay as they are (GAMES.md, Not planned). |
| GAME-11 | PSP `PIC1.PNG` as `.iso`, `.cso` and `.chd`; Wii U `bootTvTex.tga` of `.wua`. Large tiles and the preview show the wide picture, lists the icon. A disc without the wide picture stays as today. |
| GAME-12a | A picture read once, by a list, a tile or the preview, is kept on disk with path, size and time of the file, small as the tiles need it, at most 256 MB, the least used go first. A file on a cloud drive then shows it without being read. |
| GAME-12b | Nothing is kept of files on a drive that asks for no traces (VaultDrive, Tresorit), and none from inside archives. Removing the key file removes the kept pictures of Switch files; "Clear" in the same settings section removes all. |
| GAME-12c | "Get game pictures" in the menu of a folder on a cloud drive and of its empty space: reads the game files directly in it whose picture is not kept yet, after saying how many and how much at most (16 MB each); progress and Cancel in the window's own activity line; what was fetched stays when it is cancelled. |
| GAME-13 | A DS game in an archive shows icon and titles also when they lie beyond the first 16 MB, up to 128 MB; one that lies further in keeps today's card. The bytes before are unpacked and dropped, never held. |

Limits for all: at most 16 MB read of one file (GAME-07), a title area of at most 64 KB once unpacked, an icon of at most 1 MB, file tables of at most 1 MB.

## Everywhere it applies

| Place | What it gets |
| --- | --- |
| List and details rows, both panes, search results, tabs | All through `GamePictures.For`; one check per format that a row gets its picture |
| Medium and large tiles | The same call, banner first |
| Preview, card and its restore after a key file was chosen | `GameViewer`; the card shown is read again when the key file changes |
| Archive with one game | `GameInArchive`; Switch: the control part must lie in the first 16 MB, otherwise the card stays as today and says nothing of keys |
| Archive opened as a folder | Not applicable: a picture there would unpack every file of the archive (GAME-08, "Archives keep theirs") |
| `get_file_details` (MCP) | Gains the same rows as the card for a game file, without the picture and without the title key; nothing is read of an online-only file |
| Settings backup | The key file's path is this PC's own line, as other paths are; its content is never in it |
| Command line, automations, downloads, remote access | Not applicable: none shows or reads what a file holds. Looked at the command list, the automation steps and the downloads tools |
| Start menu, taskbar | Not applicable: they show programs' icons, not game files |
| Other formats with an unread picture | Listed in GAMES.md under "Without a picture in the file" and "Not planned" |
| Help, What's new | The game files topic, the settings topic |

## Assumptions to prove first

1. Control parts are content type 2, with a RomFS under a hierarchical hash (3; 6 from system 14 on) and AES-CTR; the level that holds the files is the sixth. Probe: a made-up package built by the checks from the public description, and nspindexer's reader on the same file.
2. The wide pictures fit the limits: `bootTvTex.tga` is 1280 x 720 at 24 bits, 2.8 MB. Probe: size from the header before reading.
3. Google Drive's drive gives parts of a file without downloading all of it. Probe: only with a file made for it, never the owner's; until then the command names the whole size as the most that may be read.

## Plan

Bounded parts that share no files, each checked with made-up files, then the pages, then one build and one audit.

| Part | Files | Gives |
| --- | --- | --- |
| A. RVZ and WIA | `Games/Discs/RvzReader.cs`, decoders beside it, `DiscImages.cs`, `GameCubeWii.cs`, `DiscsChecks.cs` | `RvzReader.TryOpen(GameBytes, head)` as the other disc readers |
| B. Wide pictures and DS | `PlayStation.cs`, `WiiU.cs`, `GameInArchive.cs`, their checks | `GameInfo.Banner`; a two-range `GameBytes` |
| C. Switch | `Games/Packages/Switch*.cs`, `PackagesChecks.cs` | `SwitchKeys.Parse(text)` and the reader taking keys as an argument, so that it needs no settings |
| D. Kept pictures | `Games/KeptPictures.cs`, `GamePictures.cs` | `Get(key)`, `Keep(key, images)`, `Clear(kind)` |
| E. Pages | Settings, folder menu, preview, `get_file_details`, backup, Help | after the approach audit; by the manager |

A to C are bounded work for workers; D, E, the integration and the final check stay with the manager.

## Review Focus

- A key file with Windows line endings, comments, upper case, a missing header key, or that is a folder, 2 GB large or gone.
- An update and a DLC package: a DLC has no control part, so title and icon are missing although the keys fit.
- A package with several control parts (a multi-game cartridge): the one of the first described game is shown.
- A chunk that unpacks to more than it says; group tables that point outside the file; a Deflate title area that grows without end.
- A folder on a cloud drive with ten thousand games while "Get game pictures" is cancelled or the drive goes away.
