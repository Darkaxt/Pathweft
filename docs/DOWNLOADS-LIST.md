# Downloads: the saved list and reading it (#732)

One torrent with 14,375 files was in the list 34 times. Each entry was saved with the complete description of the torrent, and each reading of the list sent the names of all files of every entry. The saved list was 530 MB, was rewritten several times a minute, and the Downloads page got no answer within five seconds and stayed empty.

| ID | Requirement and acceptance |
| --- | --- |
| SESS-1 | A torrent's description is on disk once, in a folder beside the session file, and is written only when it is new; the session file holds a reference to it. |
| SESS-2 | In memory the downloads of one torrent share one copy of the description. |
| SESS-3 | Nothing is lost: a description is safely on disk before a session refers to it. An old session with the text inside is read, and changed over at the next save. A missing or damaged description harms neither its entry nor the other downloads; a magnet link fetches it again. |
| SESS-4 | Descriptions that no saved download needs any more are removed, after a save that succeeded. |
| SESS-5 | Measured with 36 downloads of one torrent with a description of 12 MB: the session stays under 1 MB and a second save writes no description. |
| SESS-6 | Every way a list is saved or read follows it: the timed save, the save the app asks for, pause, remove, shutdown, stopped results, restart, link lists with torrents, uploaded torrents. |
| SESS-7 | Reading the list sends of each download only the chosen files, all of them and in a short form, and how many files there are; while the files are still to be chosen it sends only the first. The whole list of files is sent for one download, when its details, its file choice or a program's file list are asked for. With 36 downloads of one chosen file each out of a torrent with 14,000 files a reading is under 200 KB and 200 ms. Rows, details and what programs and agents get stay the same. |
| SESS-8 | Before the first answer the page says that the service has not answered yet and is asked again, not that it shows a list as last read. |

## Where it applies

| Place | What follows from it |
| --- | --- |
| Downloads page, its totals, details and review windows; the taskbar panel and notices | SESS-7, SESS-8 |
| Programs (`--downloads`) and agents | SESS-7: their lists are read the short way and their answers stay as they were |
| The service's own readings: links, finished downloads, places, unpacking, proxy, sign-ins, CAPTCHA pages | SESS-7 |
| Magnet links, uploaded torrents, link lists with torrents, the engine as a program or library of its own | SESS-1 to SESS-4 |
| Start with a list of an earlier version | SESS-3 |
| Downloads without a torrent | SESS-7; SESS-1 to SESS-4 do not apply, as they have no description |
| The allowed-programs list and `links.json` | not applicable: they hold no descriptions |

One row for the torrent instead of one per file is a requirement of its own: DOWNLOADS-TORRENTS.md (#733).
