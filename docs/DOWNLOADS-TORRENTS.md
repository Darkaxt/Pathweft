# Downloads: a torrent is in the list once (S288)

Owner, 2026-12-29: "there shouldn't be any way to add the same torrent multiple times, unless a subset it selected in each time. And even with that, it makes more sense to have a single torrent and expand it like a tree for the selected ones". Before, about its rows: "it  should show as [torrent]\\{filename} instead".

Why it matters: a program asked for 34 files of one torrent with 14,375 files. The list held 34 rows of the same name, the engine 34 downloads that each knew all files, asked the same peers and saved the same description (#732).

It continues [DOWNLOADS.md](DOWNLOADS.md) (DL-24) and [DOWNLOADS-PROGRAMS.md](DOWNLOADS-PROGRAMS.md) (PROG-07, which TORR-06 replaces for files of a torrent).

## Requirements

| ID | Requirement and acceptance |
| --- | --- |
| TORR-01 | **One download for one torrent.** The torrent is known by its info hash (v1 or v2; a hybrid by both). A magnet link, a .torrent file, an address that leads to one and a torrent out of a link list that name a torrent of the list join that download, also while its description is still being fetched, and also when two arrive at the same moment. No add makes a second download of one info hash (TORR-11 has those an earlier version left). Trackers and web sources of the later one are added; those of a private torrent are not mixed. |
| TORR-02 | **Only what is new is added.** Files that are not chosen yet are added to the choice, without stopping those that run. When all wanted files are there already, nothing is added and the answer says so: the window shows and selects that row, a program gets the files it asked for with their state. |
| TORR-03 | **Known at once.** When the description is here, a later magnet of the same torrent shows its files at once, without asking the network again. |
| TORR-04 | **A tree in the list.** A torrent with several files is one row that opens like a folder: its chosen files under it, in the folders of the torrent when there are any, each with name, size, progress, folder and state. Closed at first; which ones are open is kept while the page is. The torrent's row has the sums of the chosen files. A torrent of which exactly one file is chosen is one line, `torrent\file`, without a tree. A torrent with one file looks as today. While no file is chosen, its row says so. The list stays fast with 14,000 files in the torrent and 500 chosen. |
| TORR-05 | **Search, sort and keys.** Search finds a file under a closed torrent and opens it. Sorting orders the torrents, and the files inside each. Right and Left open and close, as in the folder tree. A new answer of the service keeps the selection, the open rows and the place in the list. |
| TORR-06 | **Acting on one file.** Pause, resume, remove, priority, Open, Show in folder and Copy work on a chosen file as on a torrent. Pausing or removing one leaves the others running; removing the last one removes the torrent. Remove asks what happens to the file as it does today. Everything that belongs to the whole (trackers, peers, speed limit, options) says so when a file is selected. |
| TORR-07 | **Every file at its own place.** Each request may name its own folder and file name. The engine writes each chosen file at the place it was asked for; there is no copying at the end. The same file asked for at two places is fetched once and then copied to the second. Another file that already lies at a place stays, as for any other download (DL-38): the torrent's file gets a number beside it, unless overwriting is allowed; the very same file is taken as it is. Parts of neighbouring files that a piece brings along go into the engine's own part file, never into a folder of the user. |
| TORR-08 | **Programs keep what they rely on.** A program's submissions stay separate: each has its own id, its files, their states and its folder, and its cancel takes away only its own part. A file two submissions want stays until both let go. It is told a file is complete when that file is complete and checked, not when the torrent is. The answers have the form they have today. |
| TORR-09 | **Finishing.** A file that is complete is reported, unpacked, listed under finished and may be cleared by itself. Sending to others follows the torrent as a whole. |
| TORR-10 | **TorBox.** The same torrent goes to TorBox once; its files are fetched from there one by one under the same row. Where TorBox has the torrent only as one packed archive, that is not taken for its files: the torrent is fetched on this PC with the same folder, choice and options, and only your own add of a whole torrent takes the archive. |
| TORR-11 | **What is there already stays as it is.** Downloads of the same info hash that an earlier version left in the list are not joined at the first start; each goes on by itself, keeps its files and can be removed. Adding that torrent again joins one of them and makes no further row. |
| TORR-12 | **Restart, retry, restore.** Choice and places survive a restart, a lost answer and a repeated request. "Again" on a removed or finished file of a torrent that is in the list joins it. |
| TORR-13 | **Way and path stay known.** In a full submission each file keeps whether it came through TorBox and its path inside the torrent as `find` gave it, also when it is complete, after a restart and when the engine has forgotten the download, on both ways and also for a torrent of one file or a name that was changed because another file had it. |
| TORR-14 | **A magnet can name its files.** `so=` in a magnet (BEP 53, counted from 0) starts with exactly these files and waits for no choice, from every way in. A choice given beside the link wins. When the torrent is in the list, just these files are added. |

## Where it applies

| Way in or sibling | Requirement |
| --- | --- |
| Add box, New submenu of a folder, dropped and pasted links, .torrent opened from a folder, Click'n'Load | TORR-01 to 04, 07 |
| `--downloads` of programs, agents' `download_add`, `download_pause`, `download_resume`, `download_remove`, `downloads_list`, `download_status` | TORR-01, 02, 06 to 08, 13, 14 |
| The engine's own port, for programs that speak aria2 | TORR-01, 02: an add of a known torrent answers with that download's id |
| Link lists (metalink) with torrents, addresses that lead to a torrent | TORR-01 |
| Page, Details, review windows, notices, taskbar panel and the count on the card | TORR-04 to 06, 09 |
| TorBox | TORR-10, 13, 14. TorBox numbers files in its own list: when these numbers do not run from 0 without a gap, a magnet with `so=` fails there and says why, instead of fetching another file |
| Unpacking, folders by type, "Clear finished", finished list | TORR-07, 09 |
| Saved list, restart, first start with this version | TORR-11, 12 |
| Link lists without torrents, files of a Mega folder | not applicable: each file is a download of its own with its own address; there is no shared download to join |

## Review focus

- Two programs ask for different files of the same torrent within the same second, before its description is here.
- A file is removed while the piece it shares with a running neighbour is being written.
- The folder of one request is on a drive that is gone; the others go on.
- The PC loses power while the old list is being joined.
- One of 500 chosen files is paused, then the service restarts.
