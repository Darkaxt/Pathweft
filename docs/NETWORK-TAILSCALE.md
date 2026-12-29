# Network: Tailscale activity and Taildrop history (S284)

Issue 63. Owner direction (2026-12-15): Pathweft takes over the two views its separate Tailscale companion had, **Tailscale activity** and **Taildrop history**, since that Windows program was removed. It continues [NETWORK-MONITOR.md](NETWORK-MONITOR.md) and [NETWORK-PARITY.md](NETWORK-PARITY.md); their rules hold: off until switched on, counts only in diagnostics, names and addresses in no log.

Original: the companion's last Windows version (tree `20066d1d`, private repository). Data: Tailscale's local interface as in release v1.106.7 (`ipn/backend.go`, `ipn/ipnstate/ipnstate.go`, `feature/taildrop`).

## Requirements

| ID | Requirement and acceptance |
| --- | --- |
| TAIL-01 | One switch, "Record Tailscale activity", in Settings, Internet, Tailscale; off at first. Below it while it is on: how many days are kept (1 to 3650, 90 at first; applied at once), the folder received files are saved in (Windows' Downloads folder at first), and Delete history. Off: nothing is asked of Tailscale and nothing is written; what was recorded stays and can be read. The page says when Tailscale is not installed. |
| TAIL-02 | Who records. Pathweft itself, as the signed-in user, while it runs (also with its window closed). As Pathweft does not start with Windows by itself, the line under the switch says so and, while that start is off, offers "Start Pathweft with Windows". Not the network service: it runs as LocalSystem, and a watch that SYSTEM holds open makes Tailscale refuse the signed-in user ("Tailscale already in use"; `ipn/ipnserver/server.go` 255-287). Reads only: status, the current profile and the message stream, over Tailscale's own pipe; no setting of Tailscale is ever changed and no address on the network is contacted. |
| TAIL-03 | Pathweft never keeps Tailscale connected. An open watch counts as a user who is present, so without "Run unattended" Tailscale would stay up after its own window is quit. The watch is therefore held only while Tailscale runs unattended or its own tray program runs in this session (a program other than the service in the folder Tailscale is installed in, or the one its start entry names); when that program ends, the watch is closed within 5 seconds and the time until the next one is a gap. |
| TAIL-04 | No polling for what Tailscale announces: connection, preferences, devices and files come as messages. Only the path to a device (direct or relayed) is never announced; it is read with the status call by the timer the network alerts already have, once a minute while recording is on, and only for devices with traffic in the last two minutes. |
| TAIL-05 | After a lost watch Pathweft connects again after 10 seconds, at once after sleep and after a change of the switch. A watch that Tailscale refuses because another Windows user has it is tried again each minute and shown as such. An unknown or missing field never stops the recording: a message that cannot be read is skipped and counted. |
| TAIL-06 | Storage: a database of its own in the profile folder, like Control D's. Each row keeps its own time, the Tailscale profile and its text parts. Kept as long as TAIL-01 says; cleaned at the start and each hour. A second Pathweft window or process never records twice. |
| TAIL-07 | The page. While the switch is on or rows exist, the Network view has a sixth widget, "Tailscale", like Control D's: connection state, devices online, files today. Its page has two parts, Activity and Taildrop, as segments. In both: search over all of a row's texts as one types; the shared time window up to the days kept, plus a period of choice; the Tailscale profile when there is more than one; newest first, any column sortable; 200 rows and "Show older"; the time of the last reading; the recording state in words (recording, off, paused, connecting, Tailscale is not running, in use by another user, not installed, or "Could not write the history" with the reason); Pause and Resume; a link to the settings; Export as CSV of what the filters show; copy of a row. |
| TAIL-08 | Activity rows: a device came online or went offline; a device joined or left the tailnet; the connection changed (its states in plain words); the exit node changed, by name; the path to a device changed (direct, through a relay with its region, through another device); the DNS resolver's state where this Tailscale reports it; and gaps with their reason. Filters by kind and by device. The state found when the recording begins is "At the start" and hidden until the user asks for it. |
| TAIL-09 | Honest times. A row says when Pathweft saw the change. Nothing is said about a gap: a device is not shown as offline for a time nobody looked, and the first state after a gap is no change of its own, except that a state that differs from the last one known says "changed while nobody looked". |
| TAIL-10 | Taildrop rows: file, direction, device, size and how much of it moved, result, started, ended. Results: Sent, Failed, Received, In progress, Unknown (it vanished, or the watch was interrupted). A sent file counts as Sent only when Tailscale says so and all bytes moved; otherwise Failed. While a file moves its row shows a progress bar. One transfer is one row, however often Tailscale repeats it and across restarts. Names are shown decoded (`my file.txt`). The tooltip of the times has the last news of the transfer with its full time. |
| TAIL-11 | The sender of a received file. Tailscale's message does not name it; the row then says "Not reported by Tailscale". When the message has a `PeerID`, its device is shown. No sender is guessed. |
| TAIL-12 | Open. A received file's row opens the file, shows it in Pathweft, or opens its folder. Tailscale does not say under which name it was saved, so Pathweft looks for it in the folder of TAIL-01 when asked: the same name, also with Windows' or Tailscale's number added, the same size, written after the transfer began. More than one, or none: the folder opens and the page says so. A sent file's row opens nothing, as its place is not reported. The page always has "Open received files" for the folder. |
| TAIL-13 | Delete history: activity, transfers or both, for all profiles or one, after a question that names what goes. Transfers that Tailscale repeats afterwards do not come back. The network recording's own "Clear history" of a period covers these rows too. |
| TAIL-14 | Alerts, each off at first like the others (NET-82), with their own notification switch: Tailscale connected or disconnected; a device came online or went offline, for devices of choice; a file was received; a file could not be sent. They are events of the inbox. A click on the notification of a received file does what TAIL-12 does. They work only while the recording is on, and the switches say so. As events of the inbox they count in "While you were away" (NET-97) and get the graph's marks like the others. |
| TAIL-15 | Automations: "Tailscale connected", "Tailscale disconnected", "A device came online", "A device went offline" (device of choice) and "A file was received" can start one. They use the same watch and are offered only when Tailscale is installed; one that is saved while the recording is off says why it cannot run. |
| TAIL-16 | Agents: `get_tailscale_activity` and `get_taildrop_history`, read only, with the range, kind, device, direction and paging of the other network tools; they say since when there is a recording and where the gaps are. |
| TAIL-17 | The rest of the product: diagnostics hold only the number of rows and of unreadable messages; the switch, days and folder are in the settings backup; Help has a row; the settings search finds the page. |

## The original, row by row

| Original | Here |
| --- | --- |
| Status dot and text with eight source states | TAIL-07, in words |
| Button to the preferences with the switch | TAIL-07 |
| Refresh button, reading every 5 s while open, "Reading local history" | Better here: the page changes when a row is written, as on the Control D page (`Changed`), so there is nothing to refresh |
| Error line | TAIL-07 (state) |
| Filter by profile | TAIL-07 |
| Period of 24 hours, 7 or 30 days | TAIL-07 (more, and only what is kept) |
| Search on Enter, 128 characters, over the whole row | TAIL-07 |
| Fixed order, newest first; 200 rows without more | TAIL-07 |
| Time of the last reading | TAIL-07 |
| "Sources & privacy" text | Help row (TAIL-17) and the line below the switch (TAIL-01) |
| Delete history with a question; repeated transfers stay away | TAIL-13 |
| Online, offline, vanished devices | TAIL-08 |
| Connection states | TAIL-08 |
| Exit node by its ID | TAIL-08, by name |
| Resolver state (only with a Tailscale build that has it) | TAIL-08 |
| Gaps with a reason | TAIL-08, TAIL-09 |
| Checkbox for starting snapshots, and its hint | TAIL-08 |
| Empty texts, footers on times and on "received" | TAIL-07, TAIL-09, TAIL-10 |
| "Open received files" and its error | TAIL-12 |
| File, device, direction, bytes with progress bar, result, last observed with full time in the tooltip | TAIL-10 |
| Collapsed details: profile and start | TAIL-10 (columns), TAIL-07 (profile) |
| Tray: a received file's notification selects it; a failed receive | TAIL-14. A failed receive is not announced by Tailscale (`feature/taildrop/send.go`): the row ends as Unknown |
| Tray: "Receive pending files" and the saving itself | Not part of the two views: Tailscale's own tray program saves the files and keeps doing so. TAIL-02 reads only |
| Retention 1 to 3650 days; "Apply retention now" | TAIL-01; better here, since a change applies at once |
| Pause and resume | TAIL-07 |
| Recording goes on with the window closed | TAIL-02 |
| No export, no copy, no path to a device, no "joined" | New here: TAIL-07, TAIL-08 |

## Where it applies

| Place | |
| --- | --- |
| Network view: widget, page | TAIL-07 to TAIL-13 |
| Inbox, notifications, Windows event log | TAIL-14 (the event log takes every event of the inbox) |
| Automations | TAIL-15 |
| Agents' tools | TAIL-16 |
| Settings page, settings search, settings backup | TAIL-01, TAIL-17 |
| Diagnostics | TAIL-17 |
| Clearing recorded network history | TAIL-13 |
| Help | TAIL-17 |
| Network service | Not applicable: TAIL-02 |
| Command line | Not applicable: no command reads network history (`CommandLine.cs`: `--laptop`, `--lights`, `--automation`) |
| History backup | Not applicable: no recorded network history is in any backup group (`SettingsBackup.cs` 22-33) |

## Decisions

Ruling: issue 63 noted "no polling loop" and "through the network service" - the first cannot give the path to a device and the second would lock the user out of Tailscale - if wrong, the reader moves behind the same interface.
Ruling: a received file is looked for only when the user asks - watching the Downloads folder would add work for files nobody opens - if wrong, a renamed or moved file is not found.

## Review focus

1. Tailscale not installed, stopped, updated while Pathweft records, or an older version that refuses the request: a state in words, no error window, no busy loop.
2. The user quits Tailscale from its tray while Pathweft runs: Tailscale really disconnects (TAIL-03).
3. A flapping device and a tailnet of hundreds of devices: the page stays quick and the database small.
4. A file sent twice under one name, one of 0 bytes, and one whose size is not known.
5. Another Windows user signed in at the same time.
