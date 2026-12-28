# Automations (LN3, issues 62 and 264)

Authority for the AUTO requirements. Origin: the owner's direction to bring Lenovo Legion Toolkit into Pathweft (issue 62) and the
binding completion rule of [LENOVO.md](LENOVO.md); this stage answers rows A01 to A04, T01 to T10 and E01 to E13 of the workflow
list in issue 264. Ported from the toolkit's LenovoLegionToolkit.Lib.Automation, AutoListeners and Listeners
(https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).

An automation is a name, the events that start it and the steps it runs. It works on any PC; Lenovo steps and events are offered only
where the laptop has them.

## Requirements (spec 1.224, stage S232)

| ID | Requirement |
| --- | --- |
| AUTO-01 | Model and storage. Automations are kept in automations.json in the profile, written whole and atomically. Each has an id, a name, On or Off, its events (none: it is run by hand), Any or All of them, "Also at sign-in when it already applies", and its steps in order. One switch, Automations (off by default), covers all. A damaged file is kept beside the new one and reported; nothing runs from it. Acceptance (scenario): a round trip keeps everything; a damaged file gives an empty list and its copy; an unknown event or step from a newer version is kept, shown as unknown and never run. |
| AUTO-02 | Events. Power: adapter connected, adapter disconnected, weak charger, battery at or below, or at or above, a percentage. Laptop: power mode, Custom preset or graphics mode became a chosen one. Programs: a game started, the last game stopped; one of the chosen programs started, the last of them stopped. Session: sign-in, resume, lock, unlock, no input for a chosen time, input again. Displays: lid closed or opened, display off or on, external display connected or disconnected, HDR on or off. Devices: a chosen device connected or disconnected. Wi-Fi: connected (any network or named ones), disconnected. Time: at a time on chosen days, a time range entered or left, sunrise or sunset, every so many minutes. Sources come from Windows' notifications; only what Windows does not announce is read, at most every 5 seconds, and only while an enabled automation needs it. Acceptance (scenario, a fake source): each event starts its automation once, and one that does not match starts nothing; All needs every condition true at that moment. |
| AUTO-03 | Steps. Laptop: power mode, choose or cycle the Custom preset, fans at full speed, each switch of LN-05, keyboard backlight (LN-06). Display: refresh rate, resolution, scaling, brightness, HDR, automatic colour management, turn off displays. Sound: mute or unmute the microphone or speakers, volume, play a sound file. Network: Wi-Fi on or off, airplane mode. Cooler: its mode, curve or gear. Lights: on and off, levels, profiles, warm screen, keep awake and any other setting by name (AMB-63). Programs: run a program with arguments (hidden or shown, wait for it or not), close a program. Pathweft: a notice, wait so many seconds, run another automation. A step this PC cannot do is not offered; one that stops being possible fails with its reason. Acceptance (scenario): every step runs through a recording fake; none reaches the real desktop, sound, network or firmware in a check. |
| AUTO-04 | Running. The helper runs them, one automation at a time. A new event ends what is left of a run that an event started; a run started by hand is not interrupted. A failed step is recorded and the next one runs. The page shows the last run of each: when, by what, and what failed. A step that asks for a restart only says so. Automations never start each other through the changes they make: an event caused by a step within 5 seconds of it starts nothing. Acceptance (scenario): order, interruption, a failing step, two automations that would switch each other for ever run once each. |
| AUTO-05 | Games. A program counts as a game when Windows' game list names it, when it runs full screen while Windows' Game Mode is active for it, or when the user added it; the user can also exclude programs. Launchers and browsers are excluded from the start. Acceptance (scenario with fixtures): already running at start, excluded, two games of which one ends, restarted within 5 seconds counts as still running. |
| AUTO-06 | Page. Settings has an Automation page after Actions: the switch, then the list (name, what starts it, last run, On or Off, Run now), New, Edit, Duplicate, Delete (asked first) and order. The editor has the name, the events with Any or All, and the steps with their choices, moved with their arrows as in Settings, Actions. Everything in Pathweft's own controls. A step that would run at sign-in without anyone watching and can disturb (graphics mode, run a program) is marked. |
| AUTO-07 | Quick controls. An automation without events can be shown in Quick controls, as a tile, and in the icon's menu, as a line (one switch for both); a click runs it. |
| AUTO-08 | AI agents. get_automations lists them with their last run; set_automation turns one on or off or runs one, through the review window. The arguments of Run a program are shown in the review and never in the answers, the diagnostics ZIP or the log. |
| AUTO-09 | Import from Lenovo Legion Toolkit. Reads its automation file, adds every automation switched off, and lists what has no counterpart, by name. Nothing imported runs before it is turned on. |
| AUTO-10 | Safety. Programs run as the signed-in user, never elevated. Close a program asks it to close and never ends it by force. Nothing restarts, signs out or shuts down the PC. While Lenovo Legion Toolkit runs, laptop steps that would fight it are refused with that reason. |

## Stages for the rest of the list in issue 264

| Stage | Rows |
| --- | --- |
| S232 | A01 to A04, T01 to T10, E01 to E13 (E04 as graphics mode only; E07 with S236); D03 to D10 as steps |
| S236 | Lighting: L03, L05, L06, L07, E07 (LN-12: per-key effects, preset banks, LampArray, profile files) |
| S237 | Lenovo updates and information: U01 to U05, B05 to B07, M05 (LN4) |
| S238 | Keys and macros K05 to K08, on-screen display and notices M02 to M04, M06, graphics card G02 to G05, presets P07, P11, P13, P18, other software U06, migration X01 to X09, and a state for every remaining row (LN5) |
| S240 | Performance: discrete graphics overclocking P20, processor tuning P19 (the toolkit's is for AMD processors), Windows power plans P06. Owner (2026-12-23): "the other 3 elements are related and fit in the Perfomance module"; this replaces the manager's earlier rulings to leave them out. The custom boot logo (B12) comes last, only if he asks for it ("less likely to be used") |

## Rulings

- Ruling: automation comes before the lighting editor and the updates - it is the toolkit's largest workflow and the only one useful without a Lenovo laptop - if wrong, the editor comes one release later.
- Ruling: the ITS mode event and step, AI Engine, graphics card overclocking and switching off the graphics card are not in this stage - no gaming-interface equivalent, or disruptive - they get their state in S238.
- Ruling: an event caused by a step starts nothing for 5 seconds - the toolkit has no such guard and two automations can switch each other for ever - a real event in those seconds is missed.
- Ruling: Close a program asks and does not force - unsaved work is the user's - a program that ignores it stays open and the run says so.
- Ruling: an imported time is converted from UTC with today's offset, its days are not - the toolkit saves the picked time in UTC and the picked days as they are - near midnight the toolkit itself ran a day off.
- Ruling: the toolkit's Show app and Close app act on its own window and have no counterpart; Pathweft's own window opens from the notice.

## Review Focus

- The laptop sleeps in the middle of a run, or the helper restarts: no step runs twice, and the rest of an event's run is dropped.
- Forty automations, one of them every minute: the helper stays idle between events (no polling without need).
- A program named in an event starts and ends many times a second.
- The clock changes (daylight saving, time zone) inside a time range.
- An imported automation with a command line: it is off, its command is visible before it is turned on.
