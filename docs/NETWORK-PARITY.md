# Network: the features still missing (S247)

Authority for NET-80 to NET-99. It continues [NETWORK-MONITOR.md](NETWORK-MONITOR.md), whose decisions stay in
force. Issues 25, 27, 28, 33, 34, 35, 36. Owner: "I want all features and panel, the ones that don't represent
discarded integrations, from GlassWire"; and on the settings: "Most of the UI holes make no harm to implement them
and keep them disabled in the settings."

Dropped by the owner and not here: Ask to Connect that holds a connection open, speed limits per app, cloud features,
Log Analysis, Hardware Resources. Remote monitoring of another PC is deferred (issue 37).

## 1. Rules for all of it

- Every alert, recording option and firewall mode is **off** until the owner turns it on. With all of them off the
  service does the same work and Windows Firewall holds the same rules as before the update.
- Nothing is blocked, removed or forgotten by an update or by a default. A block comes only from a switch the owner
  turned on, and turning the switch off gives back what was allowed before.
- Pathweft's own programs, its services, the Tailscale programs, DHCP and DNS stay reachable in every mode.
- The network service detects what can happen while Pathweft is closed; the app detects what belongs to the signed-in
  user (the proxy setting). Both write to one list of events in the service's store.
- Settings live in Settings, Network, in the look of the other pages: a switch, and its choices below it while it is on.

## 2. Alerts (issue 33, 25)

| ID | Requirement and acceptance |
| --- | --- |
| NET-80 | Events. The service keeps a table of events: time, kind, severity (notice or warning), app, text parts, read or not. Kept as long as the hourly history, at most 20,000. Calls: list (kind, severity, unread, app, after), mark read, remove. Acceptance: a made-up event is listed, marked and removed; a full table drops the oldest; an older client keeps working. |
| NET-81 | Inbox. The Network view gets a bell with the number of unread events; it opens a list with filters by kind and severity, search, and sort by time, app or kind. Clicking an event goes to its app and time in the Traffic Monitor. Mark all read. Acceptance: rendered pictures with none, one and 500 events; the bell is absent while no alert is on and the list is empty. |
| NET-82 | Alerts page. One switch per kind, each with "Show a notification" below it, and one switch "Also write to the Windows event log" (source Pathweft, Application log). Acceptance: a kind that is off writes nothing; the event log is tested through a fake writer. |
| NET-83 | App changed. A known program has another version, publisher or file contents, or is no longer signed (the service's record of program files). A signed program with a new version from the same publisher is a notice; a changed publisher or a lost signature is a warning. The graph shows a pin at the time. Acceptance: each of the four changes from fixture files; an ordinary update of a build folder's program gives none. |
| NET-84 | Remote Desktop: somebody connected to or left this PC, from Windows' own session log, with the address. Acceptance: fixture log entries. |
| NET-85 | Firewall changed by another program: a rule added, changed or removed, or a profile switched off, with the program that did it, from Windows' firewall log. Changes by Pathweft itself are left out. Several changes within a minute are one event. Acceptance: fixture entries of both Windows 10's and Windows 11's event numbers. |
| NET-86 | Connection settings: DNS servers, the proxy or the hosts file changed; the router's hardware address changed while its IP address stayed (ARP). The old and new values are shown. Acceptance: fixture states; joining another network is one notice, not a warning per value. |
| NET-87 | Internet lost and back, with how long it was away. Judged by Windows' own connectivity state, never by asking a site. Acceptance: fixture states; sleep and wake give no event. |
| NET-88 | Wi-Fi: connected to an open network; a known network name now has weaker protection than before. Acceptance: fixture networks. |
| NET-89 | Suspicious host: an app reached an address of a list the owner turned on. The list is downloaded only then, from one named source, with its date shown. Acceptance: a fixture list and fixture rows; without a list nothing is compared. |
| NET-90 | Devices: a device joined or left the local network, with "Only new, unknown devices". The scanner's interval (5 minutes to 1 day) and how many addresses it asks at once can be set. Acceptance: fixture scans; a phone that sleeps for less than the chosen interval gives no event. |

## 3. Recording (issue 34)

| ID | Requirement and acceptance |
| --- | --- |
| NET-91 | Not recorded: apps the owner names (incognito), and traffic inside the local network. Both are left out from that moment on; totals say that something is left out. Reading names of addresses by reverse DNS is a switch of its own. Acceptance: collector tests with an excluded app and a local address; nothing about an excluded app is written, names included. |
| NET-92 | Clear history: the last hour, day, a chosen period or all, for all apps or one. A question states the period first; afterwards the space is given back. Acceptance: every tier, the names and the events of the period are gone, the rest is unchanged, and recording goes on during it. |
| NET-93 | How long history is kept, per detail level, and the size limit, in Settings, with the size in use now. The service checks the values. Acceptance: a shorter time removes the older rows at the next clean-up; a wrong value is refused and the old one stays. |

## 4. Traffic Monitor (issue 35)

| ID | Requirement and acceptance |
| --- | --- |
| NET-94 | Filter by publisher, country, traffic type and unsigned programs, beside the app filter, with one search box over all of them; the active filters show as chips. Direction: both, download or upload. A click on the chart shows the apps and hosts of that moment. Acceptance: each filter's sums equal the rows it names. |
| NET-95 | Ranges 3 hours, 6 months, All and a period of the owner's choice. Acceptance: totals equal the service's tiers; a range older than the history says from when there is any. |
| NET-96 | Mini viewer: a small graph window that stays on top, with a transparency setting, moved by dragging and remembered. Off at first; opened from the Traffic Monitor's graph, beside Pause (owner, 2026-12-25, on the button in the title row of every network page: "This doesn't follow at all how other tabs are designed"). Acceptance: one window, never takes the keyboard, comes back on a screen that still exists. |
| NET-97 | Data plan: a limit, the day it starts again, and which connections count. A bar in the Network view, events at 75 % and 100 %. "While you were away": what was new and what used most since the last look, once per return after 1 hour or more. Acceptance: months of 28 to 31 days; each warning once per period. |

## 5. Protect (issues 27, 28, 36)

| ID | Requirement and acceptance |
| --- | --- |
| NET-98 | Modes and profiles. **Click to block** stays the default. **Ask to connect**: a new program is blocked and an event asks to allow it; programs known when the mode starts are not touched. **Block all**: everything is blocked except the programs of section 1, shown in red with one button to end it, and ended by itself after a restart. A profile is a named set of app blocks and a mode; changing the profile changes only Pathweft's own rules. Acceptance in a Sandbox guest: each mode on, off, over a service restart and an uninstall, with the rules before and after compared. |
| NET-99 | Protect details. Snooze for 1, 3 or 12 hours, 1 day, 7 days or 1 month. Rules of apps with no traffic for a chosen number of days can be removed (off; allow rules only, since removing a block would open something). A removed program's rules are kept and apply again when it is installed again. VirusTotal: only for programs with a start-up entry, by their hash, with the owner's own key in Credential Manager, 4 a minute and 500 a day, each file once until it changes; files are never uploaded. Acceptance: a fake VirusTotal for found, not found, limit reached and wrong key; the key is in no file. |
| NET-101 | Control D decision filter pill. The decision filter pill (All, Blocked, Allowed, Redirected) sits at the right end of the chips row directly above the table (aligned with the table's right edge, never covering wrapped chips) in Log, Explorer and Map, and shows icon-only segments with tooltips and automation names. The view switch stays in the top bar. Acceptance: icon-only, named, right-aligned with the table on the chips row. |

## 6. Order of the work

1. Service: events, alert detection, recording settings, clearing, filters and ranges (NET-80, 83 to 88, 91 to 95).
2. App: inbox, Alerts and Recording pages, filters, ranges, devices, data plan, mini viewer (NET-81, 82, 90, 94 to 97).
3. Protect: snooze, clean-up, VirusTotal, suspicious hosts, modes and profiles (NET-89, 98, 99).

One release. The service's new calls are added; none changes, so an app and a service of different versions still work.

New calls (`ops.rs`; changes only from the installed Pathweft): `options`, `options_set`, `events`, `events_read`,
`events_remove`, `event_add`, `clear_period`, `clear`, `suspicious_set`, `protect_modes`, `protect_mode(mode)`,
`protect_ask(app, allow)`, `protect_profile(action, name)`. `usage`, `series`, `hosts`, `ports` and `app_hosts` take
`filter: {apps, ips, ports}`; `usage` and `live` say what is `left_out`.

## 7. Rulings

- Ruling: clearing keeps the list of programs and their names - blocks, known programs and "app changed" hang on it - the question must say so.
- Ruling: clearing takes whole hours, days or months where the finer history is already gone, since nothing finer can be taken off - `clear_period` returns the real period, which the question shows - somewhat more goes than was asked.
- Ruling: a left-out program is recognised by its identity or its file; one that changes both is a new program and is recorded - the owner adds it again.
- Ruling: Ask to connect blocks a new program after its first traffic was seen, so its first seconds pass - holding a connection open was dropped by the owner - a program that sends once and ends is only reported.
- Ruling: Ask to connect leaves Windows' own signed programs alone - blocking a new part of Windows could stop updates or sign-in - such a program is not asked about.
- Ruling: turning Ask to connect off allows every program that still waits; a refused one stays blocked as the owner's own block. Protect switched off suspends Ask to connect.
- Ruling: Block all is a filter set of the Windows Filtering Platform held by the service, not firewall rules - Windows drops it by itself when the service ends, so an uninstall or a crash leaves nothing blocked - it is not in force between a service stop and the next start. A restart ends it; Fast Startup's shutdown is no restart.
- Ruling: Block all lets every program reach DNS ports, since programs may resolve names themselves - a program can still send over port 53. A local DNS-over-HTTPS program is blocked with the rest, and a Remote Desktop session ends; the question says so.
- Ruling: a profile never holds Block all, and applying one while Block all is on changes only the rules.
- Ruling: address and traffic-type filters answer only for the detailed (per-second) history; an older range is refused with a reason instead of a sum that would be wrong.
- Ruling: country, publisher and "unsigned" are turned into addresses and programs by the app, which already knows them; reading names by reverse DNS is a setting of the app, whose scanner does it.
- Ruling: `clean_allow_rules` waits as many days longer as the service did not record - a program cannot be called unused for a time nobody looked.
- Ruling: a click on the graph shows the slice as drawn (5 seconds, a minute, an hour or a day), not a finer one.
- Ruling: a country filter covers the whole range, also while the graph is zoomed, so it means the same before and after a zoom.
- Ruling: rates of the moment are not shown while a filter narrows, since the service knows them only for whole programs.
- Ruling: hours of a filtered range of more than two weeks are shown as days, as without a filter.
- Ruling: the data plan counts decimal gigabytes, as providers sell them.
- Ruling: the first scan in another network gives no device events, and a device counts as gone after two scans without it - one missed answer is common - a device's leaving is told one interval later.
- Ruling: the suspicious list is Spamhaus DROP, downloaded once a day and only while both its switch and its alert are on.
- Ruling: the app's own events (proxy, devices, data plan) need Pathweft to run; the service cannot see a user's proxy, and the scanner is part of the app.
- Ruling: an alert starts from how things are at its first look, up to ten seconds after it is switched on, and a program's rule changes are told together once twenty seconds pass without another - a change made in the first seconds is not told.

## 8. Review focus

- Block all or Ask to connect is on and Pathweft is uninstalled, crashes or its service stops: nothing stays blocked
  that the owner cannot undo from Windows, and the uninstaller removes the mode's rules.
- An alert that repeats: a program that rewrites a firewall rule every few seconds gives one event with a count.
- History is cleared while the graph is open: the graph shows the gap, no error.
- An excluded app is also in the data plan: its traffic is not counted, and the plan says so.
- A PC that wakes in another network: no burst of warnings.
