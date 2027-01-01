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

## Waiting for a choice of files (#762)

Torrents that waited for a choice of files started whole after a time-out, a restart or Resume all, and each submission kept a copy of the torrent's file list.

| ID | Requirement and acceptance |
| --- | --- |
| CHO-1 | The size and the files of a waiting torrent are known as soon as its description is there, also after a restart; a program sees `choose_files` and its choice is carried out. |
| CHO-2 | "Resume all", from the window, a program or an agent, and resuming several selected rows leave torrents that wait for a choice waiting, and say how many. Starting one such row by hand still starts it; the row menu labels the deliberate shortcuts “Resume whole download” and “Force start whole download”. A link list submitted to be chosen from waits in the same way with all its files, plain ones and those from a torrent, also at a restart and a proxy change, until its files are chosen; it counts as one, and a row of it that is started by hand goes alone. |
| CHO-3 | A torrent that waits for a choice comes back waiting after a time-out or a restart, also one from an earlier version whose submission still waits. |
| CHO-4 | Space is reserved only for the chosen files. Pause, stop and remove end it at once; reserving is no reason for a time-out. |
| CHO-5 | A submission that waits keeps no copy of the torrent's file list: the files are read when asked for, and after a choice only the chosen ones are kept. Measured with 35 submissions of a torrent with 14,375 files: `programs.json` stays under 1 MB and is written in under a second. |
| CHO-6 | No add makes a second download of a torrent (TORR-01), and "Again" joins the one that is there (TORR-12). Of two that an earlier version left in the list (TORR-11) one waits while the other runs; it does not fail, and its row says "Another download of this torrent is running". |
| CHO-7 | At the first start after the update nothing that still waits for a choice starts, in whatever state the earlier version saved it. When `programs.json` is there but cannot be read, the engine does not start. Programs see the new behaviour as `torrent_choice` in the capabilities. |

## Where it applies

| Place | What follows from it |
| --- | --- |
| Downloads page, its totals, details and review windows; the taskbar panel and notices | SESS-7, SESS-8; CHO-2 for Resume all, Resume and Force start; CHO-6 |
| Programs (`--downloads`) and agents | SESS-7: their lists are read the short way and their answers stay as they were; CHO-1, CHO-2, CHO-5, CHO-7 |
| The service's own readings: links, finished downloads, places, unpacking, proxy, sign-ins, CAPTCHA pages | SESS-7 |
| Magnet links, uploaded torrents, link lists with torrents, the engine as a program or library of its own | SESS-1 to SESS-4; CHO-1, CHO-3 and CHO-4, but a torrent inside a link list has its files listed at once and does not wait by itself, only with the whole list (CHO-2) |
| Start with a list of an earlier version | SESS-3, CHO-3, CHO-5, CHO-7 |
| Torrents that TorBox fetches | CHO-2: their unchosen files stay paused on ordinary Resume and Resume all; each file has its own row. “Start only this candidate…” confirms one named file, revalidates the candidate when applied, and leaves the program's pending choice and sibling files alone. In MCP `download_resume`, `start_candidate: true` with the exact member ID asks for the same explicit owner approval. |
| Downloads without a torrent | SESS-7; SESS-1 to SESS-4 do not apply, as they have no description |
| The allowed-programs list and `links.json` | not applicable: they hold no descriptions |

One row for the torrent instead of one per file is a requirement of its own: DOWNLOADS-TORRENTS.md (#733).
