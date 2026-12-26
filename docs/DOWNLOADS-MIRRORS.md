# Mirrors and finished downloads

Stage S260. Two requests of the owner, 2026-12-25:

- "How does the mirror capability works? The idea is to add multiple urls for the same file and move to the first available"
- "Could you update this graph to add another event that represents when each file finish downloading?"

## Requirements

| ID | Requirement and acceptance |
|---|---|
| DL-35 | One download, several addresses. Links in one Add that give the same file (name without case, size and folder equal) become one download with mirrors in the order given; MultiUp's mirrors do too. In Add download the first is the file and the others say "Mirror"; ticked, they are used when needed, unticked they are left out. Acceptance: three links of one file make one row and one file on disk. |
| DL-36 | Moving on. When the address in use ends for good (gone, refused, an error of the site, a name that gives no address), the next mirror starts by itself; the row fails only when none is left, and its text names what each site said. A site that wants a wait or a CAPTCHA answered by the user is put behind those that want neither; when all want one, a wait goes first, the shortest one, and then the CAPTCHA. Acceptance: a gone first mirror is passed over without a click; a mirror with a long wait is left for one without; with all gone the row names each. |
| DL-37 | What is there already. The next mirror goes on where the last one stopped only when it reports exactly the same size and answers a range; otherwise the file starts again. Acceptance: both cases end in a file equal to the source. |
| DL-38 | Joined while downloading (owner, 2026-12-25: "you can trigger all the downloads and dynamically classify things as mirrors if the download folder and the file name is the same"). Links whose name or size is not known in Add download start as downloads of their own. When a site gives the name, one with the folder and name of another download in the list becomes a mirror of that one: its row goes and what it had is removed. When the other has finished already, it is dropped. Two known sizes that differ keep both files, the second numbered as before. Acceptance: two links without a name or size that give the same file end as one row and one file, also when the first has finished; two files of one name and different sizes both arrive. |
| DL-39 | Finish times. The downloads service writes down when each file finished, with its name, size and folder, also while Pathweft is closed; at most the last 1,000, kept in the service's own files, never in diagnostics. Files finished before this version have no time. Acceptance: a finished download is there after a restart of the service, once. |
| NET-100 | On the graph. The Traffic Monitor's graph and the navigator under it show a mark in the download colour for each finished file; close ones share one mark with their count, apart from the marks of network events. A click opens the card with name, size and time. Shown when no app filter is set or the filter is the downloads service. Acceptance: two files finished in the shown range give marks at their times, and the card says which. |
| DL-44 | Source in the table (owner, 2026-12-26: "It would be interesting to highlight the download source in the table itself"). The Downloads table has a Source column after Name: the site in use, "Torrent" for torrents, "+2" behind it when there are two more addresses, all of them in its tooltip. Acceptance: a download from a site, a plain link and a torrent each name theirs. |
| DL-45 | Mirrors in Details (owner, 2026-12-26: "I don't think there is any mirror area in the details"). For a download with several addresses Details has Mirrors: each site with its link and its state (in use, gave the file, what it answered when it gave none, its wait, wants a CAPTCHA, not needed yet). It tells what the service knows already and asks no site. Acceptance: after a gone site, a page in place of the file and a working one, the three say so. |
| DL-46 | What passes is tried again by itself (owner, 2026-12-26: "If something is recoverable, it should recover itself..."). A site that is busy (429, 503) or has a fault (408, 500, 502, 504, 520 to 530) is asked again after 2, 5, 10 and then every 15 minutes, for as long as it answers that, as JDownloader does; a site that does not answer at all, up to 100 times. The row waits meanwhile and says what the site said and when it is asked again; the part already downloaded is kept where it can be continued. Another mirror goes first. A refusal (401, 403), a file that is gone, a wrong checksum and a full or unwritable drive stay errors; so do torrents, downloads of several files, and links with a sign-in typed into them, whose password is kept nowhere. Resume asks at once. Acceptance: an address that answers 503 first gives the file later without a click, in one row that never says error. |
| DL-47 | TorBox or direct (owner, 2026-12-26: "Is there any way to know if the downloads are using Torbox or are direct?"). Every download says which: Source shows TorBox for what TorBox fetches and the site for what comes directly, its tooltip and the Source line in Details say "Through TorBox" or "Direct". Acceptance: a TorBox download and a direct one each say so. |

## When the disk or the service is slow

The owner's list said "List incomplete: The request was canceled due to the configured HttpClient.Timeout of 5 seconds elapsing" (2026-12-25). Measured the same day: with other programs writing up to 1 GB/s to the drive, a small write waited up to 10 seconds, and two services that share only the drive went on in the same instant.

| ID | Requirement |
|---|---|
| DL-42 | A drive that makes writes wait does not stop the downloads service. The log file is written by a thread of its own; the engine and its answers go on. Acceptance (service test): with a log write held, a thousand further lines are taken at once, and all are written once it goes on. |
| DL-43 | A list that came only in part changes nothing: the page keeps its rows and says in plain words that the list is as last read, and the line goes with the next whole answer; Unpack when finished and the bars in folders wait for a whole list. Before, the missing rows disappeared, the line stayed until a button was pressed, and Unpack forgot what it had unpacked. Acceptance (downloads scenario): one part of the list unanswered, then answered. |

## Rulings

- Ruling: the other mirrors are not asked before they are needed, beyond the look at name and size that Add download makes anyway - the owner wants no added requests in the download path - a dead mirror is found only when it is its turn.
- Ruling: one address at a time, not pieces from several sites at once - sites count connections and waits per address, and the request is "move to the first available" - a slow mirror stays slow.

- Ruling: no joining by hand - the owner prefers that the downloads tell by themselves - links whose site never gives the real name download twice.
- Ruling: names are compared before the number for a taken name is added - otherwise no two would ever be equal - none known.
- Ruling: measured byte counts must be equal, and only an explicit rounded size label has tolerance (less than its last digit); unknown sizes start separately and an exact size replaces a label when a mirror joins.
- Ruling: headers and a sign-in typed for one address do not go to another site - they were given to that site - a mirror that needs the same ones fails and the next is used.
- Ruling: a plain link whose name the look did not give goes to the engine at once and is not joined later - only a site's link learns its name before the download starts, and asking a plain one again would be an added request - such a file may come twice.
- Ruling: a file that goes through TorBox takes no mirrors - TorBox fetches it itself - none known.
- Ruling: a wait goes before a CAPTCHA even when it is long, and a site whose wait brought another wait comes last - the user is asked only when nothing else is left - a long wait delays a file the user could have had by an answer.
- Ruling: a file of less than half the promised size counts as a page when the download has mirrors, even at the last address; remove it only when its open handle identifies a plain, unlinked file with the engine's completed length and a last write at or after handover (within two seconds). Otherwise leave it and use a new name.
- Ruling: a plain download that has got mirrors is not asked through Byparr; its next mirror is - one rescue at a time - a mirror behind a browser check is passed over.
- Ruling: links added while a download of the same name and folder is in the list become its mirrors at once; one that has finished is left alone at Add and joined only when the name is learned later - adding a known file again is the user's wish to have it again - a second, numbered file.

## Review focus

- The service stops between two mirrors: after the start the download goes on with the one that was next, and none is tried twice in one round.
- Pause or Remove while the next mirror is being asked: nothing starts afterwards.
- The first site gives a page in place of the file with status 200: the size does not match, so the next mirror is used.
- Resume after all have failed: the round starts again with the first.
- A download from another program (DL-30) that changes its mirror keeps its id there.
