# Game files (S242)

Owner (2026-12-23), with a picture of a Nintendo 3DS `.cci` shown as hexadecimal bytes: "add metadata parsing for my ROMs [...] You will agree that this is not that useful"; and "in the case of specific ROM extensions (not 7z or similar) we could assign the banner as the binary icon". Issue 342. Ported from rom-properties (https://github.com/GerbilSoft/rom-properties, v2.9, GPL-2.0) into Pathweft's own code; no program of its is shipped or started.

What rom-properties 2.9 has: titles for nearly every console below, icons for 3DS, DS, Wii U and Xbox, banners for GameCube and PSP, compressed 3DS files (Z3DS) and `.wua`; of `.rvz` only the disc header. It has nothing for `.chd` and for Switch files.

## Requirements

| ID | Requirement |
| --- | --- |
| GAME-01 | A game file in the preview shows a card: its own picture where the file holds one, title, console, and what the format has of product code or serial, title ID, region, version, publisher, languages and size. Values the file does not hold are left out. Hexadecimal stays in the preview's view menu. |
| GAME-02 | Nintendo 3DS: `.3ds`, `.cci`, `.cia`, `.cxi`, `.3dsx` and the compressed `.zcci`, `.zcia`, `.zcxi`, `.z3dsx`. Title, publisher and icon from the SMDH. An encrypted file shows what its header holds and says that it is encrypted. |
| GAME-03 | Cartridges: NES and Famicom Disk System, SNES, Game Boy and Color, Game Boy Advance, DS and DSi (icon and titles), Nintendo 64, Virtual Boy, Pokemon Mini, Mega Drive, 32X, Master System, Game Gear, Neo Geo Pocket, WonderSwan, Atari Lynx and 7800. A type without a header of its own shows the console and size. |
| GAME-04 | Discs: GameCube and Wii as `.iso`, `.gcm`, `.wbfs`, `.ciso`, `.gcz` and the header of `.rvz` and `.wia`; Wii U `.wua` and `.wux`; PlayStation, PS2 and PSP as `.iso`, `.cso` and `.chd`; PS3 and Vita packages (`.pkg`, `.vpk`); Dreamcast and Saturn as `.gdi`, `.cdi`, `.cue` and `.chd`; Switch `.nsp` and `.xci` with what is readable without keys. |
| GAME-05 | Patches: `.ips`, `.bps`, `.ups`, `.xdelta`, `.ppf`: what they are, and the source size and checksum where the format holds them. |
| GAME-06 | An archive (7z, ZIP, RAR) that holds one game shows that game above its tree. |
| GAME-07 | Only the parts needed are read, never more than 16 MB of one file unasked. On a cloud drive nothing is read for a whole folder unasked (CORE-51). A damaged or hostile file ends in the hexadecimal view, never in a crash or a hang. |
| GAME-08 | In lists and tiles a game file shows its own icon, in large tiles its banner; without one, the icon of its type. Archives keep theirs. Types shared with other programs (`.bin`, `.iso`, `.img`) only when the content is a game. Read in the background, kept per file version. |

## Rulings

- Ruling: Pathweft's own code reads the files, not rom-properties' command line program - it needs a whole file on disk, so it could read neither inside an archive nor only a part of a cloud file - more code to keep.
- Ruling: no keys are shipped or asked for - what an encrypted file hides stays hidden, and the card says so.
- Ruling: a CHD image is read up to about 10 GB in hunks of 4,096 bytes (a map of 10 MB) - larger maps would use up what may be read of one file - such an image keeps its earlier view.
- Ruling: in an archive a Dreamcast `.cue` set shows no card - which track holds the game stands in the sheet, and unpacking it first is not worth it - a `.gdi` set, and a `.cue` in a folder, do show it.
- Ruling: in an archive a lone `.md`, `.bin`, `.iso` or `.img` counts as a game only when its size is whole blocks (512 or 2,352 bytes) - nearly every README.md is told apart without unpacking - a trimmed dump of odd size shows no card there.
- Ruling: lists read only types whose readers can give a picture, and keep the small pictures within 64 MB - enlarged ones took up to 790 MB for one folder - after more than that a folder is read again.
- Ruling: a header's revision number is shown as it is meant: 0 is "Original release", others "Revision N" - "v0" read like a failure (owner, 2026-12-24) - the number itself is no longer shown for 0.
- Ruling: languages are named from a DS or 3DS file's titles only when each title differs - many files repeat one title in every language - a game translated without a translated title shows no languages.
- Ruling: a file that has only a banner (GameCube) shows it, made smaller, in lists too - its rows had no picture at all - the wide banner is small there.
- Ruling: covers from the internet, No-Intro and Redump names, columns and search are later work.

## Missing pictures (S279)

Pictures the files hold and Pathweft does not show yet, found by a review on 2026-12-26 and checked in the code. What the references offer, each requirement in detail, where it applies and the plan are in [GAMES-PICTURES.md](GAMES-PICTURES.md):

| ID | Requirement |
| --- | --- |
| GAME-09 | Switch `.nsp`, `.xci`, `.nsz` and `.xcz` show the game's own icon, title, publisher and version once the user has named his own key file in Settings. Off until then. Pathweft ships no keys and never looks for any; the file is only read, its content is never kept, logged or exported. This replaces the ruling "no keys are asked for". The control part is not compressed in `.nsz` and `.xcz`. |
| GAME-10 | GameCube `.rvz` and `.wia` show their banner; no keys are needed. |
| GAME-11 | PSP discs show their banner (`PIC0.PNG`, else the wallpaper `PIC1.PNG`) and Wii U `.wua` the wide start picture (`bootTvTex.tga`) in large tiles and the preview; lists keep the icon. |
| GAME-12 | A picture that was read once is kept on disk with the file's version, so that a file on a cloud drive shows it in lists and tiles from then on. Nothing is read for a whole cloud folder unasked (CORE-51); a folder's command "Get game pictures" asks for it, says how much may be downloaded at most and can be cancelled. Nothing is kept of drives that ask for no traces. Clearing holds everywhere at once, and rows far down a folder get their picture when they come into view. |
| GAME-13 | A DS game in an archive shows its icon also when it lies beyond the first 16 MB, up to fixed limits on what is read and unpacked. |
| GAME-14 | Dreamcast discs show the picture they hold (`0GDTEX.PVR`), where there is one. |
| GAME-15 | Xbox discs and programs (`.iso`, `.xiso`, `.xbe`) and game.com cartridges (`.tgc`, `.bin`) show their card with their own picture. |
| GAME-16 | An agent can ask `get_file_details` for the card's rows of a game file; without asking, no content is read, as before. |
| GAME-17 | Xbox 360 game packages, which mostly have no extension, show their card with the title's own picture when they are chosen, and in lists inside the console's own folders. |

Without a picture in the file: PlayStation, PS2, Saturn and Mega CD discs, and the cartridges other than DS, 3DS and game.com. Not planned: Wii (its banner is an animation, not a picture) and encrypted `.cci` files.

## Safety of the checks

Checks use files made by the check itself, with made-up titles; never the owner's games, and none is named in the repository.

## Review Focus

- A file whose header promises more than it has; sizes and offsets near 2^64; a compressed frame that grows without end.
- A 7z with several files, a solid 7z of several GB (it must not be unpacked for a title), a password.
- `.bin`, `.iso`, `.md`, `.sms`, `.gg`, `.vb` and `.min` files that are not games (Markdown, scripts, disc images of Windows).
- A folder of ten thousand games on a hard drive, and one on a cloud drive.
