# Full parity with Office Ambilight

Owner, 2026-12-26: "I don't care who is running what now, I want full feature parity before moving".

Compared: Office Ambilight 1.1-office.0.9.24 (OpenRGB-Ambient at 2fb7f47) with Pathweft 1.1.288, item by item, from both sources and from pictures of both. This adds AMB-36 to AMB-48 to [AMBILIGHT.md](AMBILIGHT.md). Where the two differ, this document counts. Status is in the stage issue only.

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

The pages use the width they have: the Lights tab with levels beside state and switches, Day and night in three columns (ring, warm screen, night levels), Devices with at most four cards side by side, the map's side column wide enough for the names.

## What the old program offers and none of its lights has

Read from the program with its lights present: no light has driver options, effects for one zone alone, zones that can be resized, or a mode that is saved by a separate command. The rows of the old hardware window for these are empty there and are not made. Hardware the old program finds beside the lights in the map is the same lights a second time.

## Interface

Protocol 1; every addition is optional for the reader.

- `snapshot.status` also has `output_fps` (number), `source` (`{"kind": "fullscreen" | "maximized" | "wallpaper" | "none", "name": "player.exe" or ""}`), `fullscreen_profile` (bool), `detecting` (bool), `detection_percent` (0 to 100).
- `snapshot.lights[]` also has `leds` (number), `info` (`{"maker", "model", "firmware", "serial", "connection"}`, each text, empty when not known), `can_identify` (bool) and `dark` (bool: the light is dark now, for whatever reason).
- `calibrate` and `preview_standby` answer with `test`, a number. `{"command": "keep_test", "test"}` keeps that test and answers `accepted`; one that is not kept for five seconds ends, whatever else is asked. `stop_test` with `test` ends only that one, without it any.
- `identify` and `identify_all` take `except`, a list of lights that are not to be opened: Pathweft's own effects have them.
- `hardware` with `{"action": "profile_load", "name", "check": true}` changes nothing and answers `lights`: those the profile would let follow the screen or give an effect. Pathweft's own effects let go of these before the profile is loaded.
- `snapshot.effect_profiles`: names in order.
- `hardware` with `{"device"}` also while the light follows the screen: what it can show, without taking it from the screen. `effects[]` has `speeds` (0, or the number of its steps; `speed` stays as it was) and `leds` (0, or how many colours the effect takes, one for each LED). `chosen` and `effect` have `speed` from 1 to `speeds` and `leds` (a list of RRGGBB).
- `hardware` with `{"device", "effect"}` for a light that follows the screen: the light is switched off in the map and shows the effect, in one step.
- `hardware` with `{"action": "rescan"}`; with `{"action": "profile_save" | "profile_load" | "profile_remove", "name"}`; names have 1 to 100 letters.
- The effect "A colour for each LED" has the id `leds` and is held by the engine.

## Stage

| Stage | Outcome | Requirements | Checks |
| --- | --- | --- | --- |
| S281 - Full parity with Office Ambilight | The old panel has nothing that Pathweft does not have | AMB-36 to AMB-48, AMB-29 (Help) | Engine tests with fakes for the new commands, rest with own effects and profiles; lights, thermals and settings scenarios with both fake programs; rendered pictures in the dark and the light theme, wide and narrow; a row-by-row comparison with the old sources at the end |

## Rulings

- Ruling: the lines "Not carried over" (its hardware window) and the rulings on sound effects, on sections only for the own engine and on effects "only where the present program offers them" in AMBILIGHT.md no longer count - the owner asks for full parity - a larger engine.
- Ruling: Pathweft's own effects of the laptop's keyboard stand for the old program's modes of that keyboard - it has the same effects of the firmware and more - none.
- Ruling: the old "Keep running when the window is closed", "Reduce motion", "Check engine" and the save buttons for settings have no row - the engine is not tied to a window, Windows' own setting for motion is followed, the page asks every second, and each change counts at once - none.

## Review Focus

- A draft of the light map is open and a light is switched on the Devices tab: both changes are there afterwards.
- The PC is locked while a light shows its own effect: it is dark, and the same effect is back afterwards.
- A profile names a light that is not connected or no longer there: the others change, and the profile stays whole.
- The OpenRGB program answers: identify, calibrate and the standby effect stay as long as they should, although it ends a test when its client goes.
- A map with a hundred LEDs in one group: one LED can still be found and picked.
