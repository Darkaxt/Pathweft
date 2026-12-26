# Searching inside archives (Pathweft's part)

Owner, 2026-12-24: "analyzing the file metadata we could extract that information and feed it into the database, we
can use the crc32 hash, or whatever internal hash the metadata usually stores, and the internal timestamps". The index
service keeps the queue, the store and the queries (index-service/SPEC.md, IDX-22 to IDX-25; the protocol is
index-service/PROTOCOL.md, version 3). Pathweft reads the archives as the user, sends their lists, and shows the
switches and the results. Nothing is unpacked and no archive is ever changed by this.

## Requirements

**ARCS-01 Reading the list.** zip and cbz, 7z and cb7, rar and cbr (RAR 4 and RAR 5) are listed from their headers
alone, with small reads and without a copy, so a cloud file downloads only what its list needs. Each entry carries its
stored name, whether it is a folder, size, packed size, checksum, time (UTC where the archive has it, otherwise its
wall-clock time marked local) and the flags encrypted, link, unsafe and duplicate. A missing checksum or time is left
out, never sent as 0; a time in the future is kept as it is. Files packed together in a 7z have one packed size, on
the first of them. Unsafe also marks device names and names Windows cannot store. Split sets are read across their
volumes from the first one.

**ARCS-02 What cannot be read says so.** Encrypted names, a damaged list, a missing volume, more entries than the
service takes and an archive in use each end in their own outcome (names_encrypted, unreadable, partial, truncated,
busy). A hostile or damaged archive never stops the others: header sizes are bounded, and an archive whose reading
ended the worker three times is reported unreadable instead of being tried again. The three are counted for the worker
that read it, whatever other sessions of the account do, and also when it was read on after its time limit. A split
set whose last volume is missing is partial, also when nothing could be read from the volumes that are there.

**ARCS-03 The worker.** The content index's worker (background priority, 2 GB, one per session, ends with Pathweft)
lists archives after the files waiting for content. It takes one archive at a time, waits until a file has been still
for two seconds, sends batches the service accepts, and stops when nothing is due. Pathweft starts it when the number
waiting changes, and at most every ten minutes while it does not. What an older reader could not read, or not wholly,
counts as waiting for a newer one. An archive that cannot be looked at after its reading is not reported; it is
handed out again when its lease ends.

**ARCS-04 Settings.** Settings → File index → Files inside archives: a card for every local drive and folder
of the file index, Google Drive included, with progress, what could not be read, an error in words, Pause and Resume.
There is nothing to switch on: archives follow the file index (owner, 2026-12-24: "the archives are just paths following
the same general logic"). Network shares, network drives and Tresorit are left out.

**ARCS-05 Search.** The search box gets one more option once the archives of a drive are followed: files only (as before),
also inside archives, only inside archives. Saved searches keep it. `crc32:` and `blake2sp:` search inside archives
by themselves. A result names the archive in its folder, and shows size and time like any file. A result whose archive
is gone from the disk is left out, like any other.

**ARCS-06 Acting on a result.** Enter opens a file as from the open archive, a folder or an archive inside it in
place. Open file location, Show the archive, Quick View, Copy, Copy to the other pane, dragging it out, copying the path and Find files
with the same checksum work. Cut, Move, Delete, Rename and Edit are refused with a line that says the file lies inside
that archive; they stay available after opening its location. Comic archives (cbz, cb7, cbr) can be entered
this way, and still open in their reader from a folder.

**ARCS-07 Other programs.** `search_files` (MCP) takes `archives` (hide, include, only; hide by default) and gives the
archive, the checksum and the flags of each entry found. Whether a result exists is asked of its archive.

**ARCS-08 An older index service** (protocol 1 or 2) shows none of this and is asked nothing of it. A search saved
with archives then searches files and says so; its choice is kept for a service that can do it.

## Rulings

- Ruling: compressed tars, program packages, disc images and archives inside archives are not listed - the service
  does not queue them (IDX-22); an archive inside an archive is one entry. Cost if wrong: they are missing from results.
- Ruling: names as 7-Zip decodes them: UTF-8 when marked, the Unicode extra field, otherwise the PC's OEM code page.
  Cost if wrong: an old foreign zip shows wrong letters, as it does in the pane.
- Ruling: only the first volume's change is watched (IDX-22), so a volume added later is found when the first changes.
- Ruling: an archive the pane refuses to open (one path twice, a path that leads outside, links) is still searched:
  its files are found, and Enter says why it cannot be opened. Cost if wrong: a result that only informs.
- Ruling: split sets (.001) can be searched but not entered: the pane has never opened them and says so.

## Review focus

1. A huge or hostile archive: the worker ends or runs out of memory. Expected: the others are still listed, that one says why.
2. An archive changed or deleted while it is listed or between the search and Enter. Expected: listed again; a message.
3. Two entries with one path, or a path with `..`, a drive or a device name. Expected: both shown, never written outside.
4. Pathweft is closed while an archive is listed. Expected: nothing half-listed appears; it is listed at the next start.
5. A selection that mixes ordinary files with files in archives. Expected: Copy takes both; Delete refuses, touching nothing.

## Checks

Scenario `content-index` with a made-up service and archives made by the check itself; `index-service` for the client;
packaged checks for the page. The installed service is never asked to change anything.
