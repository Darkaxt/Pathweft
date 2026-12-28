# Pictures out of game files (S279): what the references offer, where it applies, the plan

Owner (2026-12-26): "can you launch a Gemini thread to review that most ROMs that support it gets their banner extracted?" and, for Switch files, the link https://github.com/proconsule/nspindexer. The requirements GAME-09 to GAME-17 are in [GAMES.md](GAMES.md); this document holds the lists they are checked against. Status is in issue 440.

## References

| Part | Reference | Used for |
| --- | --- | --- |
| Switch | nspindexer at 9108bf5f (PHP); the format pages NCA, NACP and Ticket of switchbrew.org | GAME-09 |
| GameCube `.rvz`, `.wia` | Dolphin's description `docs/WiaAndRvz.md` | GAME-10 |
| PSP, Wii U, DS, Dreamcast, Xbox, game.com | rom-properties 2.9, as for the readers already here | GAME-11, GAME-13 to GAME-15, GAME-17 |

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

## Every picture rom-properties 2.9 takes out of a file

All its readers that give an internal picture (`IMGBF_INT_*` in `src/libromdata`), so that none is missed.

| Reader | Pathweft |
| --- | --- |
| Nintendo3DS (and SMDH), NintendoDS | Already here; DS in an archive: GAME-13 |
| GameCube | Already here; `.rvz` and `.wia`: GAME-10 |
| WiiUPackage | The icon of `.wua` is here; the wide picture: GAME-11 |
| PSP | The icon is here; PIC0 (its banner) and PIC1 (it names it as not done yet): GAME-11 |
| Dreamcast | `0GDTEX.PVR`: GAME-14 |
| Xbox_XBE, also for the XBE of a disc (XboxDisc) | Neither the console nor its picture is here: GAME-15 |
| GameCom | Neither the console nor its picture is here: GAME-15 |
| ISO | No picture of its own: it passes on the icon a disc for Windows names. That is no game's file |
| WiiWAD, WiiWIBN | The picture lies in a part encrypted with the console's common key, which Pathweft neither ships nor asks for |
| Xbox360_STFS | Game packages hold a readable picture in their own description: GAME-17. The same container with a saved game, a profile, a theme or a film in it is no game file |
| Xbox360_XDBF | A part of a program (`default.xex`) that is encrypted with console keys |
| iQuePlayer, WiiUAncast | A ticket and a system file, not a game |
| DreamcastSave, GameCubeSave, GameCubeBNR, NintendoDS_BNR, PlayStationSave, WiiSave, NintendoBadge | Saved games and loose picture files, not games |
| AndroidAPK, J2ME, PalmOS, EXE, RpTextureWrapper | Programs and pictures; Windows' or Pathweft's other viewers show them |

## Requirements in detail

| ID | Requirement |
| --- | --- |
| GAME-09a | Settings, Preview, under Game files: "Switch key file" with Choose and Remove, showing the file's name and whether the keys needed were found in it (yes, or which kind is missing, never a value). Off until chosen. Pathweft never looks for one. The file is read when a Switch file is, and again after it changed; its content stays in memory only, and is in no log, message, diagnostics or backup. |
| GAME-09b | With it, `.nsp`, `.nsz`, `.xci` and `.xcz` show the game's icon in lists, tiles, the preview and above an archive's tree. Without it lists read none of these files. |
| GAME-09c | Title and publisher in the order American English, British English, then the first language filled, in both ways of storing titles (plain, and Deflate from system 21 on, where more languages can follow the first 16); the languages as for DS files. |
| GAME-09d | The card's rows: title ID, type (Game, Update, DLC), what it belongs to, version and version number, SDK, key generation, title key as in the ticket or "No ticket". |
| GAME-09e | Without keys: title ID and version number from a `.cnmt.xml` in the package, else what is shown today. |
| GAME-09f | A part whose key is missing or wrong leaves its rows out, and the card says which kind is missing. The header's magic decides whether a key fits. The card also says when no key file is chosen, why the chosen one cannot be used, and when a part could not be read although its keys are there. Title and picture are those of the game the package describes, for an update and an add-on those of the game they belong to; another game's are never shown in their place. |
| GAME-10 | GameCube `.rvz` and `.wia` show the banner and the region the disc itself states, for every compression the formats have (none, PURGE, bzip2, LZMA, LZMA2, Zstandard) and every chunk size they allow up to 16 MB. The region, the file table and the banner can lie in three chunks: the banner shows when what these chunks take in the file fits in the 16 MB of GAME-07; otherwise the card has everything else. Working memory: one unpacked chunk, one packed one and one still in RVZ's own packing, 64 MB together at most, what the decompressors themselves need included and counted before it is taken, given back with the card. Padding the format makes up from a seed is read as zeros: no banner lies in it. Wii discs in them stay as they are (GAMES.md, Not planned). |
| GAME-11 | PSP: `PSP_GAME/PIC0.PNG` (the banner) and `PIC1.PNG` (the wallpaper); on a film disc `UMD_VIDEO/PIC0.PNG` and `ICON0.PNG`, with the console and the disc's own title. The wide picture is PIC0, else PIC1, also when PIC0 is there but cannot be shown. In every container the reader opens: `.iso`, `.cso`, `.zso`, `.jso`, `.dax`, `.bin`, `.img` and `.chd`, in lists and tiles too. Wii U: `bootTvTex.tga` of `.wua`. Large tiles and the preview show the wide picture, lists the icon. |
| GAME-12a | **Kept.** A picture read once, by a list, a tile, the preview or the command below, is kept on disk with path, size and time of the file (for a sheet also the names, sizes and times of the tracks that were read, so that later the names and attributes in the folder tell whether the answer still holds, without opening the sheet or a track) and the version of the readers, small as the tiles need it (256 pixels), at most 256 MB, the least used go first. That a file has no picture is kept too, so that it is not fetched again. |
| GAME-12b | **Which files.** One rule, `GameSource.Of(original path, attributes)`, asked before anything is read, looked up or written, by the lists, the preview, the command and the MCP tool: see "Which files" below. |
| GAME-12c | **One state.** Memory, disk, reads under way and the panes follow one rule: see "One state" below. |
| GAME-12d | **"Get game pictures"** for a cloud folder: see "The command" below. |
| GAME-12e | Rows and tiles past a folder's first ones get their icons and pictures when they come into view: see "The rows in view" below. |
| GAME-13 | A DS game in an archive shows icon and titles also when they lie beyond the first 16 MB: see "In an archive" below. |
| GAME-14 | Dreamcast: the disc's own picture `0GDTEX.PVR` (at most 4 MB) where the disc has one, for `.gdi`, `.cue` and `.cdi`, a lone data track (`.bin`, `.iso`), `.chd` and the one game of an archive. Colours ARGB1555, RGB565 and ARGB4444; layouts square twiddled, rectangle, VQ and small VQ, each with and without smaller copies, at most 1024 x 1024. Files on the disc are found by the track's true first sector: 45000 for the second area of a GD-ROM, what a `.cdi` states, and for a lone track the one at which the root folder's own entry names its place. A picture in a later data track of a `.gdi` is found through the sheet. A disc without the picture stays as today. |
| GAME-15 | Xbox: `.xbe`, and discs as `.iso` and `.xiso` (whole, or the game's part alone) with `default.xbe`: title, title ID, region, version and publisher code, and the title picture (section `$$XTIMAGE`: XPR0 in the formats rom-properties reads, or PNG). game.com: `.tgc`, and `.bin` by content: title, game ID and the 64 x 64 icon, packed or not. |
| GAME-16 | `get_file_details` takes `game` (true or false, false when left out). Left out, request, reading and answer are as today: no content is opened. With it, the answer gains `game`: `console`, `title`, `encrypted`, `rows` (name and value, as on the card, without the title key), or `reason` when there is none (`not_a_game`, `online_only`, `private_drive`, `unreadable`). At most 16 MB is read of the file and the track of its sheet together. No picture is given or kept. |
| GAME-17 | Xbox 360 game packages (STFS: `LIVE`, `PIRS`, `CON `) whose stated content is a game, a demo or an add-on: Xbox 360 title, installed game, game on demand, Xbox original, demo, game title, arcade, XNA and community game, add-on. Card: title, publisher, type, title ID, media ID, version, disc; picture: the title's thumbnail, else, also when that cannot be shown, the package's own (PNG, at most 16 KB each). Only the package's description is read, at most 64 KB; no program in it. **The files mostly have no extension.** Chosen by the user: the preview looks at the first four bytes of a file without an extension. In lists, tiles, the command and archives: only a file without an extension whose folder is named by one of these content types in eight hexadecimal digits, as the console lays them out (`000D0000`); no other file without an extension is opened there. |
| Fallback | Icon and wide picture have limits of their own: icon 512 x 512 and 1 MB, wide picture 1920 x 1088 and 9 MB, both within the 16 MB. A wide picture that is missing, too large, damaged or over the budget gives way to the icon, and that to the type's icon; the card's text stays in every case. The choice is made after decoding, in one function that lists, tiles, the preview and the card above a tree share. |

Limits for all: at most 16 MB read of one file, a sheet's tracks counted with it (GAME-07); a title area of at most 64 KB once unpacked; file tables of at most 1 MB, a disc's of at most 4 MB.

### Which files

`Original` is the file the user sees, not the copy a preview reads. The first row that fits counts.

| Original | Told by | Lists and tiles | Preview, asked for by a selection | Kept | Command | MCP with `game` |
| --- | --- | --- | --- | --- | --- | --- |
| Inside an archive | the path (`PaneView.ArchiveOf`) | type's icon, as today | yes, from the extracted copy | no | no | no: not a file on disk |
| On an SFTP, FTP or other server | `RemoteAddress.IsRemote` | type's icon, as today | yes, from the downloaded copy, up to today's size limit | no | no | no: not a file on disk |
| On a mounted vault | the volume's file system name "VaultDrive" (VAULT-02) | nothing read (VAULT-05) | yes | no | no | `private_drive` |
| On Tresorit's drive | `CloudVolumes.OnTresorit` | as today | yes | no | no | `private_drive` |
| Online only | `CloudVolumes.OnlineOnly`: a placeholder, or any file on Google Drive's drive | a kept picture; nothing is read | yes: the user chose this file | yes | yes | `online_only` |
| Other: local, USB, mapped drive or share | | as today | yes | yes | no: the list reads it itself | yes |

- **A hit of the index has no attributes.** They, the size and the time are then asked of the folder. A file that does not answer, and a placeholder on Tresorit's drive or on a drive without a name, are read by no list.
- **No thumbnail either.** Of a game that no list may open, Windows is not asked to make a thumbnail, as its own programs for that open the file: a tile shows the one Windows has already, or the type's icon.
- The rule uses the path, the attributes the listing already has and the drive's name; it never opens a file. Whether a file needs administrator rights is not part of it, as finding out opens the file (`AdministratorCopies.Needed`): only the preview of a chosen file asks that, as today, shows the card from the approved session's copy and keeps nothing. To lists, the command and MCP such a file is one that cannot be read (`unreadable`), noticed at the read they were allowed.
  This holds for every type a list may read and for a disc's tracks, `.raw` too whatever lies beside it, and for a file that does not answer.
- **A sheet and each of its tracks are asked about apart**, and a track is opened only when its own row allows it. A track that is a placeholder on a private drive or on one without a name is not opened by a list, nor for a chosen sheet, and what was found without it is not kept. A local sheet beside an online track, or a sheet on Google Drive: choosing the sheet does not download the disc beside it (as today for placeholders, now for Google Drive too); the preview goes on to the sheet's text, lists show the sheet's kept picture or the type's icon, MCP answers `online_only`. Choosing the track itself shows its card.

- The vault's file system name is asked per drive and remembered as long as the drive's volume serial stays the same. A drive whose name cannot be asked is treated as private: nothing is kept.
- The viewer gets the original's answer together with the path to read. A picture is kept only when both paths are the same.
- Tests put each kind behind a fake classifier; no real cloud drive, vault or server is used.

### One state

`KeptPictures` owns memory, disk and a number for each kind (Switch, others) that goes up when that kind is cleared. `GamePictures.For` and the command go through it.

- **A read** takes the number with it. Its answer is stored, in memory or on disk, and shown, only while the number is still the same; checked and written under one lock. A read that was under way when the user pressed Clear or Remove writes nothing.
- **A new picture** (command or preview) tells the panes the path. Those that show the file set its row and tile, also when a shell thumbnail of the same size is there.
- **Clear, Remove, another key file** forget memory (pictures and "none") and what is on disk in one step: the names of the kept files begin with a word that a small file beside them says is valid, and that word changes. The old files are removed after that, those that were there at that moment and no later ones; one that is in use is not found any more, also not after a restart. When that small file is in use too and can be neither removed nor rewritten, an empty file beside it, named after the word, says that it no longer holds; until the small file is free, pictures are kept in memory only. When that cannot be written either and old files remain, Settings says that they were not cleared on disk, and Clear can be pressed again. Then the panes are told. A card on screen stays after Clear, as reading it again could download its file; after a change of the key file the cards of Switch games, above an archive's tree too, are read again. Above a tree the old card goes at once, also when the archive cannot be read any more, and of several reads only the latest shows.
- **An answer for a Switch file** holds for the key file it was found with (path, size and time), also after Pathweft was closed.
- **A rewritten file, or a rewritten track of a sheet,** in the folder on screen: its row and tile are asked again and show the new picture or the type's icon. Rows and tiles that hold a game's picture (`GamePictures.Own`) go back to the type's icon and are asked again: a local file is read again, an online one keeps its type's icon. Choosing a key file forgets the "none" of Switch files, also of online ones.
- **A tab in the background** keeps the numbers its entries were filled with; when it is shown and they differ, the same is done then.
- A rewritten or renamed file has another key; its old picture leaves with the least used. A file that became local, or online, keeps its picture: the content is the same.
- A damaged, unreadable or full disk store counts as empty and never stops a list.

### The rows in view

Today a folder's first 5,000 rows and 3,000 tiles are served, and scrolling asks for more only in a search. Then: the first batch stays as it is; when scrolling comes to rest, the rows or tiles in view that were not served yet get icon, picture and thumbnail, on a second worker that does not stop the first. Nothing is read ahead of the view. Sorting, filtering and a change of view start with the rows then in view, however few a filter leaves.

### The command

"Get game pictures", in the menu of one selected folder and of a folder's empty space, when the folder's files are of the kind "Online only".

1. It makes two lists from names, sizes and attributes alone; nothing is opened. **What may be downloaded:** the files directly in the folder whose type can have a picture, whose kind is "Online only" and which have no kept answer of this version; and, when the folder has a sheet without a kept answer, local or online, every online file there of a track's type (`.bin`, `.iso`, `.img`, `.raw`), as a sheet's tracks are not known before it is read. **What is worked on:** the files of the first list whose own type can have a picture, and every sheet without a kept answer, the local ones too.
2. It asks: "Get the pictures of 38 games? Pathweft reads at most 16 MB of each. The cloud drive may download whole files for it: up to 41.2 GB (44,238,712,832 bytes)." The number of games is that of the second list; the figure is always the sum of the full sizes of the first, each file once. With sheets it can be more than is needed, never less. A folder that does not say in time whether it has online files offers the command as well; it then finds out here. One that is gone or closed to the user has no command, and its menu opens as before. With nothing to do it says so.
3. It works through exactly the second list, one at a time, the sheets first. A track a sheet names is opened only when it is in the first list or is a local file; one that is neither is left out and counted. A track that belongs to a sheet is not read a second time by itself, and one that is only in the first list and that no sheet names is not opened at all. A file or track whose size or time changed since the question, or that is new, gone or no longer of this kind, is left out and counted, also when it is here now. A sheet whose track was there at the question and is gone is left out as well, and nothing is kept of it.
4. Progress, the count and Cancel are in the window's activity line. Cancel stops before the next file is opened, the look at the folder and a sheet's tracks included, and ends the current read; what was stored stays. A read the drive does not give back holds up neither the window nor Cancel. After ten files in a row that cannot be read it stops and says why.
5. A folder has one such run at a time. Closing Pathweft ends it.

Both menus have it, for a selected folder and for the empty space: Pathweft's own, and Windows' (Settings, Browsing, Right-click menu), where it stands at the top through `ShellMenu.Show`'s `top`, as the sidebar's entries already do.

### In an archive

The card above an archive's tree, which the user asked for by choosing the archive. Three things are counted apart:

| | At most |
| --- | --- |
| Read from the archive for the game | 16 MB, local or online, from the first byte read for the game: opening it again, its directory, whether it is solid, earlier files and the game itself |
| Unpacked on the way, a solid archive's earlier files included | 64 MB before the game (as today), then 128 MB of the game |
| Held | the first 16 MB as today, and for DS the banner's part (at most 64 KB) |

**One stream.** The tree's listing (`Archive.Read`) is made first, as today, and is not part of this. For the game the archive file is then opened once, as one stream that counts every byte and ends at 16 MB, and nothing else is opened: today's `Archive.IsSolid` and `Archive.CopyEntry`, which each open the path again, are not used here.

| Kind | On that stream |
| --- | --- |
| ZIP | its directory is read; a member stored without packing is then read in place, as a part of the file, and every format finds a picture anywhere in it. A packed one goes through 7-Zip |
| ZIP, 7z, RAR, TAR and the others | 7-Zip gets the stream instead of the path; whether the archive is solid is asked of the same reader. The member is found by its path and size, not by its number |
| `.tgz`, `.tar.gz` | the unpacker reads from the stream |
| An archive in several volumes | 7-Zip then has the first volume only. A game that lies in it whole shows its card; for any other the tree stands alone, without a second extraction. Which one that is stands in the volume's own headers, read on the same stream: also a game whose first 16 MB are here has no card when it ends in a later volume |

- A packed member is unpacked in order. A DS header names the banner's place; when that lies beyond 16 MB and within 128 MB the unpacking goes on to it, dropping what is between, as long as the 16 MB last.
- This is GAME-07's limit, which this path passed until now. A game behind more than 16 MB of packed earlier files, and one that needs a second volume, lose the card they had and show the tree alone.
- At any ceiling, and when the preview moves on, the unpacking stops at once. The card is made of what is there; without a readable header there is none.
- Other formats show the picture when it lies in the first 16 MB.
- **A GD-ROM in an archive** (a `.gdi` lies beside its tracks): when all tracks have the same name but for a number that counts from 1 on, the third is the game, whatever its type. With other names the sheet is unpacked first, on the same stream (at most 256 KB), and names the track that starts at sector 45000. Only when the sheet cannot be had (far inside a solid archive) the largest track that is no `.raw` is tried; its content decides whether it is a game. The 64 MB unpacked before the game hold for sheet and track together: a solid archive is unpacked from its start for each.
- Lists never open archives.

## Everywhere it applies

| Place | What it gets |
| --- | --- |
| List and details rows, both panes, search results, tabs | `GamePictures.For`, also past the first 5,000 rows; one check per format that a row gets its picture |
| Medium and large tiles | The same call, wide picture first, also past the first 3,000 |
| Preview pane and Quick View | One `PreviewSession`, one `GameViewer`: local, online, server, administrator and extracted copies alike, by the table "Which files". The card shown is read again when the key file changes |
| Archive with one game, above its tree | `GameInArchive`, as above. Switch: the control part must lie in the first 16 MB (in a stored ZIP member: anywhere); otherwise the card stays as today and says nothing of keys |
| A file selected inside an archive opened as a folder | Its card, from the extracted copy; never kept |
| The list of an archive opened as a folder | Not applicable: a picture there would unpack every file of the archive (GAME-08, "Archives keep theirs") |
| List of a folder on a server | Not applicable: each picture would download a file (BROWSE-09 downloads one file when it is chosen) |
| `get_file_details` (MCP) | GAME-16; `list_folder` and `search_files` stay names and sizes only, as their contract says |
| Settings backup | The key file's path is this PC's own line, as other paths are; its content is never in it. Kept pictures are a cache and are not in it |
| Command line, automations, downloads | Not applicable: none shows or reads what a file holds. Looked at the command list, the automation steps and the downloads tools |
| Start menu, taskbar | Not applicable: they show programs' icons, not game files |
| Diagnostics file | Number and size of kept pictures; no path, no name |
| Other formats with an unread picture | The table of rom-properties' readers above |
| Help, What's new, `PERFORMANCE-MCP.md` | The game files topic, the settings topic, the tool's new argument |

## Assumptions to prove first

Each by a check with made-up files, before the pages that depend on it.

1. Control parts are content type 2, with a RomFS under a hierarchical hash (3; 6 from system 14 on) and AES-CTR; the level that holds the files is the sixth. Probe: a made-up package built by the checks from the public description, and nspindexer's reader on the same file.
2. The wide pictures fit the limits and decode. Probe: a made-up `.wua` with a 1280 x 720 picture of 24 bits (2.8 MB) that crosses the archive's blocks, and a square icon: colours at the four corners and the middle, the shape in tile and card, the icon in the list; then the same with a damaged wide picture, which gives the icon.
3. What a cloud drive downloads for a part of a file is **not** assumed: the question always names the full sizes. Probe: a simulated drive that hands over the whole file at the first read, with a count of its bytes.
4. The banner's three chunks. Probe: made-up `.rvz` and `.wia` with file table and banner in different chunks of 16 MB, once well packed (fits: banner shown), once hardly packable (12 MB each: stops, the card keeps title, code and region); the bytes read are counted, and one file without compression goes the same way.
5. A DS banner far inside an archive. Probe: 7z, packed ZIP and `.tar.gz`, each with the banner at 32 MB, once behind data that packs well (shown), once behind 32 MB that hardly pack (stops at 16 MB read, card with title and code but without icon); once stored in a ZIP (read in place). The bytes are counted at the one stream, and that no second one is opened is counted too. A RAR in two volumes that the preview lists: the game in the first volume (card), and across both (tree alone, no other file opened for the game).

## Plan

Order: what bounds reading and keeping comes first, then the readers, then the pages; then one build and one audit.

| Part | Files | Gives |
| --- | --- | --- |
| A. RVZ and WIA | `Games/Discs/RvzReader.cs`, decoders beside it, `DiscImages.cs`, `GameCubeWii.cs`, `DiscsChecks.cs` | `RvzReader.TryOpen(GameBytes, head)` as the other disc readers |
| B. Bounds and state | `Games/GameFormat.cs`, `GameFiles.cs`, `GameSource.cs`, `KeptPictures.cs`, `GamePictures.cs`, `GameInArchive.cs`, their checks | `GameBytes.Optional(read)`: a picture that ends at the budget costs only itself; `GameSource.Of`; `KeptPictures` with `Get`, `Keep`, `Clear(kind)`, `Changed`; the counted archive reader; one choice of picture after decoding |
| C. Wide pictures, Dreamcast | `PlayStation.cs`, `WiiU.cs`, `DreamcastFormat.cs`, `PvrPicture.cs`, `IsoFiles.cs` (first sector), `CdiReader.cs`, `ChdImage.cs` | `GameInfo.Banner`; uses `Optional` from B |
| D. Xbox, Xbox 360 packages, game.com | `Games/Discs/Xbox*.cs`, `Games/Handhelds/GameCom.cs`, their checks | three readers more; uses `Optional` from B |
| E. Switch | `Games/Packages/Switch*.cs`, `PackagesChecks.cs` | `SwitchKeys.Parse(text)` and the reader taking keys as an argument, so that it needs no settings |
| F. Pages | Settings, folder menus, preview, panes (`PaneView`, rows in view, `Changed`), `get_file_details`, backup, Help | after the approach audit; by the manager |

A, C, D and E are bounded work for workers and share no files (the lists of types in `GameFiles.cs` and the calls of the checks are added at integration). B, F, the integration and the final check stay with the manager.

Checks per requirement: every format through `Read` with a made-up file with and without its picture; one row and one tile per format; then for the whole:

- a shared type (`.bin`, `.img`, `.iso`) that is no game keeps its type's icon, and a PSP disc with an icon and PIC0 but no PIC1 shows PIC0 in the preview and a tile, as `.zso` too;
- an online file's picture is fetched while its folder is open: tile and row change; Clear while a slowed read is under way: nothing comes back, also after the folder is opened again and in a second tab, and the file is not read again;
- one kept picture at place 6,000 of a listing, scrolled to in rows and in tiles: shown, with no read of an online file;
- a member chosen in an archive, a server's file and an administrator's copy show the card and leave nothing kept after closing;
- `get_file_details` without `game` on the same file opens no content (opens are counted), with it gives the documented fields; a sheet counts its track;
- a mixed folder (online, local, private, changed after the question; an online sheet, a local sheet with an online track, a sheet that names a file outside the list) through the command: before the answer no file is opened (opens are counted), the figure is the sum of the list, after it only the confirmed ones are read; Cancel in the middle keeps what was stored;
- a local `.gdi` beside its two online `.raw` tracks through the command: both are in the figure, the sheet gains its picture in row and tile, a third `.raw` no sheet names is not opened, and after the folder is opened again the picture is there with no file opened;
- an Xbox 360 game package and a saved game, both without an extension: chosen, the first shows its card and the second does not; in a list only the one in a folder named by its content type is opened;
- both menus' routes to the command.

## Review Focus

- A key file with Windows line endings, comments, upper case, a missing header key, or that is a folder, 2 GB large or gone.
- An update and a DLC package: a DLC has no control part, so title and icon are missing although the keys fit.
- A package with several control parts (a multi-game cartridge): the one of the first described game is shown.
- A chunk that unpacks to more than it says; group tables that point outside the file; a Deflate title area that grows without end; a texture whose size does not match its data.
- A folder on a cloud drive with ten thousand games while "Get game pictures" is cancelled or the drive goes away.
