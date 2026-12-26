# Full parity with Office Ambilight

Owner, 2026-12-26: "I don't care who is running what now, I want full feature parity before moving". Later: "every feature that is left out should be justify as to why. And it should only do it if there is already a better feature in place".

Compared: Office Ambilight 1.1-office.0.9.24 (OpenRGB-Ambient at 2fb7f47) with Pathweft. Every function, value, range, state, message and command of the old program is a row of one of three lists: [page and tray](ambilight-list/page-and-tray.md) (A), [light map and devices](ambilight-list/map-and-devices.md) (B), [day, keep awake and commands](ambilight-list/day-awake-commands.md) (C). 1.1-office.0.9.25 changed no row. This adds AMB-36 to AMB-48 to [AMBILIGHT.md](AMBILIGHT.md). Where the two differ, this document counts. Status is in the stage issue only.

Outcome: every function, value, range and command of the old panel, its tray menu and its mixer is in Pathweft, in Pathweft's design. The change-over is not offered as the next step before that.

## Requirements

| ID | Requirement |
| --- | --- |
| AMB-36 | Nothing is hidden because of which light program answers. A row or command is left out only where the program that answers cannot do it, which is: network lights and the list of keep awake intervals for the OpenRGB program. Settings search never leads to a row that is not shown. |
| AMB-37 | State, on the Lights tab. What the lights do in a word (on, off until, resting with its reason, waiting for input, a test, waiting for a picture); what they follow (the program, the wallpaper, a fullscreen program and whether it has levels of its own); updates a second and how many were sent to the lights; how far the display's brightness dims them, and when it cannot be read. Errors of the capture and of the lights are said on the page. Commands: Start again (`recover`), Stop the test while there is one, Open the log, Details (everything the program tells of itself, to read and copy). |
| AMB-38 | Values. The old ranges and steps: depths 0.1 to 50 by 0.1, blur 0 to 10 by 0.1, scene cut 0 to 255 by 1, least luminance 0 to 255 by 1, day and night temperature 500 to 20000 by 50, length of the change 0 to 180 by 1 minute, share by daylight 0 to 100 by 1. Each slider's value can also be typed. Ready-made values: Balanced, Cinema, Gaming, Calm and Standard. The standby effect is named as what it is, an effect that is shown when asked for. |
| AMB-39 | Light map, selection. One LED can be picked, in the picture (a click on an LED of the group that is picked already) and from a list with number and name; the range with Shift covers groups too; the list marks what is picked, says how many LEDs each entry has and says in words which lights are not connected. The selection card has the name, which can be changed also for a light with one group, the number of LEDs with their first and last number, Identify and Calibrate. |
| AMB-40 | Light map, picture. Colours over it can be switched off; the last choice of what is shown stays. A light whose place is being changed is an outline until it is saved. First and last LED, the light's own upper side and the numbers of a small selection are marked, also for a light that is not connected; a pointer over an area says light, group and LED. Grid from 0.5 to 20 percent, and snapping follows it. Blur is set beside the picture, seen in it before it counts, with the reach of the blur around the selection. The middle of the turning standby effect is dragged in the picture or set by Centre, Top, Bottom, Left and Right. Auto layout places every group as a strip. Discard can be undone. |
| AMB-41 | Animations. The page of moving pictures and sound effects of the old panel (EDAmbilight 1.2.0, MIT) comes with Pathweft and opens in the browser; the lights follow it as any other program. It loads nothing from the internet. |
| AMB-42 | Day and night. Sunrise and sunset with their times at the ring, noon and midnight marked, day and night told apart by more than colour, a sign for the state. Warmer, Cooler, Brighter, Dimmer and Reset are buttons beside the ring, with the present offset in numbers. What the displays can do: how many, which with HDR take brightness only, which built-in ones follow their own backlight, and whether the colours were checked. How far it is to night. 6600 K is not called a temperature where nothing is warmed. A shortcut another program has is named; F13 to F24 and Shift with a function or arrow key are taken. |
| AMB-43 | Keep awake until a date and a time, in Settings, on the Lights tab and in the quick controls; what is kept on is said (the PC, or the PC and the screen). |
| AMB-44 | Devices, for each light: the kind with its sign, LEDs, groups with a switch each, maker, model, firmware, serial number and connection; Show on the map; Identify also for a light that does not follow the screen; a switch there joins a draft of the light map instead of conflicting with it. In all: lights and LEDs, Look again for lights with its progress, Identify all. It never says that a light shows the screen's colours while the lights are dark. |
| AMB-45 | A light's own effects can be reached also while it follows the screen; choosing one ends the following. Speed has as many steps as the light, colours as many as it takes, brightness its range. "A colour for each LED" is offered for every light except the laptop's keyboard, which has Pathweft's own editor. |
| AMB-46 | A light with an effect of its own goes dark with the others on rest, pause, level 0 and Off, and gets its effect back afterwards, without anything being written to its memory. |
| AMB-47 | Profiles of the lights: which follow the screen and which effect the others show, under a name; saved, loaded, removed. |
| AMB-48 | Quick controls: a sign on each level that turns it to 0 and back, the mouse wheel, percent, a pin that keeps the panel open, a way to the Lights page. They are there when only the ambient lights are switched on. A pause can be changed into another one without turning on in between. On and off are told by more than colour. |
| AMB-49 | Keep awake holds for a time, a date and "Always" also while the display is dark; it lets go when the PC is locked or asleep, in a screensaver, until there was input after an automatic one, and without a display. |
| AMB-50 | Tests. Identify, Calibrate and the standby effect show on every light of the map, also on one that does not follow the screen, is switched off there or shows an effect of its own, and the laptop's keyboard too; the effect is back afterwards. While one light is looked for the others are dark. Identify and Calibrate show although the lights are switched off, but not in a rest or a pause. Every one of the eight standby effects can be tried. |
| AMB-51 | Taking over. The change-over brings the effects of lights that did not follow the screen; the first start brings the settings of LightBulb and the times and the screen choice of PowerToys Awake, and Settings says so. A shortcut that cannot be read stops nothing and is named. |
| AMB-52 | Nothing is lost by accident. Pathweft asks before it quits, or closes for good, with an unsaved light map, and before a draft is discarded after the map was changed elsewhere. Settings can go back to the values from before a ready-made set or a change, until the page is left. |
| AMB-53 | The end of the lights. A choice that they end with Pathweft's window, off at first; "End until the next sign-in" beside the other pauses. |
| AMB-54 | The tray. The tooltip says whether the lights and the warm screen are on, with its values; the menu has an entry for the Lights page; quick controls can open with the lights' levels, a choice that is off at first; the levels of the single lights can be folded; each light has the sign of its kind; an error of keep awake is told there. |
| AMB-55 | Entering values. Arrows beside a value, held to repeat; Up, Down and the wheel in it and on a slider that has the focus. Keep awake until a day from a calendar, with the weekday, beginning with the end that is set. Paths of programs can be typed and pasted, several at once. Shortcuts take every key that the engine takes, and a key it does not take is said. |
| AMB-56 | Said where it is needed: which light program answers and that one is starting; the hints of the old panel beside the depth, the share of the new picture, the display's brightness, the programs' levels and the standby effect; which level counts now; which display factor counts when it cannot be read; that night levels need the warm screen. Help says what the lights follow, how the picture is taken, what the animations need, the time zone and the fading of night levels, and leads to the pages it speaks of. The credit for the animations is in About. |
| AMB-57 | Day and night. The warm screen's values and the times of sunrise and sunset can be seen and set while it is off. A preview of a day runs smoothly with its numbers, and at once where Pathweft's animations are off. |
| AMB-58 | Light map and devices. Groups can be switched also on a light that does not follow the screen, and lead to their place in the map; the way of a strip is shown however long it is; sizes from 0.001 percent; the picture can be seen without outlines; it is new five times a second. Details have the number of groups and the description; a table has each group's first LED, number and size as a grid, and its parts. |
| AMB-59 | Hardware of the OpenRGB program, while that one answers: all its devices with a card, also those outside the light map; an effect for one zone alone; the size of a zone that can be changed; the driver's own options, made from its description; saving to the device where a mode asks for it. In Pathweft's own engine each is offered where a driver has it. |
| AMB-60 | The program tells as much of itself as the old one: every value of the old state, the last state as a file, and a log with the same events and values and its health every ten seconds. |

The pages use the width they have: the Lights tab with levels beside state and switches, Day and night in three columns (ring, warm screen, night levels), Devices with at most four cards side by side, the map's side column wide enough for the names.

## Open rows

The rows of the lists that were missing or less, and what settles each. All other rows are the same, or a better feature is in place that the row names.

| Rows | Settled by |
| --- | --- |
| C-135, C-139, C-140 | AMB-49 |
| B-58, B-76, A-94 | AMB-50 |
| B-77, C-85, C-91, C-107, C-146 | AMB-51 |
| A-13, A-30, A-89, B-16, B-22 | AMB-52; "Standard" sets the level in fullscreen programs to 50 too |
| A-29, A-32, C-147 | AMB-53 |
| A-85, A-131, A-133, A-134, A-135, A-146, A-154, A-161, C-131 | AMB-54; a double click opens Pathweft as before, the entry leads to the page |
| A-165 | AMB-54; a plain background with high contrast, or with Windows' transparency off |
| A-74, A-75, A-142, C-34, C-71, C-79, C-80, C-125, C-126 | AMB-55 |
| A-7, A-23, A-44, A-46, A-50, A-54, A-58, A-71 to A-73, A-78, A-86, A-93, A-106, A-126, A-129, A-166, C-51, C-52, C-63 | AMB-56 |
| A-177, A-178 | The animations page says "Close this tab" where there is nothing to go back to |
| A-100, C-3, C-11, C-36, C-148 | AMB-57 |
| A-108, A-110, B-25, B-40, B-53, B-56, B-63, B-64, B-78 | AMB-58 |
| B-48, B-60, B-66, B-75, B-79, B-80, C-180 to C-183 | AMB-59 |
| A-119, A-120, A-122, A-123, C-157, C-185, C-195, C-196, C-198 to C-201, C-203 to C-208, C-251 to C-257, C-262, C-265 to C-267 | AMB-60 |
| C-167 | "Start again" looks for every light of the map that is missing |

Not built:

| Rows | Why |
| --- | --- |
| A-37, the panel's command line for tests | Already in place and better: Pathweft's check scenarios take pictures of every page in both themes and several sizes, with pretended lights, and Details with Copy gives the state as text |
| A-10, the emblem | A decoration without a function; the page has Pathweft's look |
| A-193, A-195, A-196, A-198, A-199, A-202, the plugin's older settings page | Not part of Office Ambilight: the page is made only when its settings file is missing, and then the panel, the light map and everything else in these lists do not exist |

## Interface

Protocol 1; every addition is optional for the reader.

- `snapshot.status` also has `output_fps` (number), `source` (`{"kind": "fullscreen" | "maximized" | "wallpaper" | "none", "name": "player.exe" or ""}`), `fullscreen_profile` (bool), `detecting` (bool), `detection_percent` (0 to 100).
- `snapshot.lights[]` also has `leds` (number), `info` (`{"maker", "model", "firmware", "serial", "connection"}`, each text, empty when not known), `can_identify` (bool) and `dark` (bool: the light is dark now, for whatever reason).
- `calibrate` and `preview_standby` answer with `test`, a number. `{"command": "keep_test", "test"}` keeps that test and answers `accepted`; one that is not kept for five seconds ends, whatever else is asked. `stop_test` with `test` ends only that one, without it any.
- `identify` and `identify_all` take `except`, a list of lights that are not to be opened: Pathweft's own effects have them.
- `hardware` with `{"action": "profile_load", "name", "check": true}` changes nothing and answers `lights`: those the profile would let follow the screen or give an effect. Pathweft's own effects let go of these before the profile is loaded.
- `snapshot.effect_profiles`: names in order.
- `calibrate` and `preview_standby` take `except` as `identify` does. A light of Pathweft's hardware service is asked for as for the light map (`grid` answers `keyboard`), and `can_identify` is true for every light that is there.
- `screen` in the snapshot also has `imported` (bool: the settings came from LightBulb).
- `hardware` with `{"device"}` also while the light follows the screen: what it can show, without taking it from the screen. `effects[]` has `speeds` (0, or the number of its steps; `speed` stays as it was) and `leds` (0, or how many colours the effect takes, one for each LED). `chosen` and `effect` have `speed` from 1 to `speeds` and `leds` (a list of RRGGBB).
- `hardware` with `{"device", "effect"}` for a light that follows the screen: the light is switched off in the map and shows the effect, in one step.
- `hardware` with `{"action": "rescan"}`; with `{"action": "profile_save" | "profile_load" | "profile_remove", "name"}`; names have 1 to 100 letters.
- The effect "A colour for each LED" has the id `leds` and is held by the engine.

## Stage

| Stage | Outcome | Requirements | Checks |
| --- | --- | --- | --- |
| S281 - Full parity with Office Ambilight | The old panel has nothing that Pathweft does not have | AMB-36 to AMB-60, AMB-29 (Help) | Engine tests with fakes for the new commands, rest with own effects and profiles; lights, thermals and settings scenarios with both fake programs; rendered pictures in the dark and the light theme, wide and narrow; a row-by-row comparison with the old sources at the end |

The order: the engine first (AMB-49 to AMB-51, AMB-60), as no page depends on how it looks; then the pages (AMB-52 to AMB-58); then the hardware of the OpenRGB program (AMB-59), whose commands exist already and are answered in checks by a pretended program with such hardware. One build and one run of all checks at the end, with a comparison of every row and pictures of both.

## Rulings

- Ruling: the lines "Not carried over" (its hardware window) and the rulings on sound effects, on sections only for the own engine and on effects "only where the present program offers them" in AMBILIGHT.md no longer count - the owner asks for full parity - a larger engine.
- Ruling: Pathweft's own effects of the laptop's keyboard stand for the old program's modes of that keyboard - it has the same effects of the firmware and more - none.

## Review Focus

- The laptop's keyboard shows Pathweft's own effect and is looked for: it is white for two seconds and gets the effect back.
- Pathweft is ended by Windows' sign-out with an unsaved light map: the question must not hold the sign-out up.
- "End with the window" is on and only the tray icon is left: the lights are off, and on again with the window.
- The OpenRGB program tells of a driver option that this version cannot draw: it is said, and nothing is changed.
- A draft of the light map is open and a light is switched on the Devices tab: both changes are there afterwards.
- The PC is locked while a light shows its own effect: it is dark, and the same effect is back afterwards.
- A profile names a light that is not connected or no longer there: the others change, and the profile stays whole.
- The OpenRGB program answers: identify, calibrate and the standby effect stay as long as they should, although it ends a test when its client goes.
- A map with a hundred LEDs in one group: one LED can still be found and picked.
