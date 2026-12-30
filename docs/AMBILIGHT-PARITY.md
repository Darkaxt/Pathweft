# Full parity with Office Ambilight

Owner, 2026-12-26: "I don't care who is running what now, I want full feature parity before moving". Later: "every feature that is left out should be justify as to why. And it should only do it if there is already a better feature in place".

Compared: Office Ambilight 1.1-office.0.9.24 (OpenRGB-Ambient at 2fb7f47) with Pathweft. Every function, value, range, state, message and command of the old program is a row of one of these lists: [page and tray](ambilight-list/page-and-tray.md) and [animations and what runs by itself](ambilight-list/animations-and-rest.md) (A), [light map and devices](ambilight-list/map-and-devices.md) (B), [day and keep awake](ambilight-list/day-awake.md) and [commands and state](ambilight-list/commands-and-state.md) (C). 1.1-office.0.9.25 changed no row. This adds AMB-36 to AMB-65 to [AMBILIGHT.md](AMBILIGHT.md). Where they or [AMBIENT.md](AMBIENT.md) differ from it, this document counts. Status is in the stage issue only.

Outcome: every function, value, range and command of the old panel, its tray menu and its mixer is in Pathweft, in Pathweft's design. The change-over is not offered as the next step before that.

## Requirements

| ID | Requirement |
| --- | --- |
| AMB-36 | Nothing is hidden because of which light program answers. A row or command is left out only where the program that answers cannot do it, which is: network lights and the list of keep awake intervals for the OpenRGB program. Settings search never leads to a row that is not shown. |
| AMB-37 | State, on the Lights tab, beside the picture of AMB-65. What the lights do in a word (on, off until, resting with its reason, waiting for input, a test, waiting for a picture); what they follow (the program, the wallpaper, a fullscreen program and whether it has levels of its own); updates a second and how many were sent to the lights; how far the display's brightness dims them, and when it cannot be read. Errors of the capture and of the lights are said on the page. Under it in the same card stand Lights, Warm screen and Keep awake, each with its menu of times; the first two have a switch too, which turns them off until they are turned on again. Commands: Start again (`recover`), Stop the test while there is one, Open the log, Details (everything the program tells of itself, to read and copy). |
| AMB-38 | Values. The old ranges and steps: depths 0.1 to 50 by 0.1, blur 0 to 10 by 0.1, scene cut 0 to 255 by 1, least luminance 0 to 255 by 1, day and night temperature 500 to 20000 by 50, length of the change 0 to 180 by 1 minute, share by daylight 0 to 100 by 1. Each slider's value can also be typed. Ready-made values: Balanced, Cinema, Gaming, Calm and Standard. The standby effect is named as what it is, an effect that is shown when asked for. |
| AMB-39 | Light map, selection. One LED can be picked, in the picture (a click on an LED of the group that is picked already) and from a list with number and name; the range with Shift covers groups too; the list marks what is picked, says how many LEDs each entry has and says in words which lights are not connected. The selection card has the name, which can be changed also for a light with one group, the number of LEDs with their first and last number, Identify and Calibrate. |
| AMB-40 | Light map, picture. Colours over it can be switched off; the last choice of what is shown stays. A light whose place is being changed is an outline until it is saved. First and last LED, the light's own upper side and the numbers of a small selection are marked, also for a light that is not connected; a pointer over an area says light, group and LED. Grid from 0.5 to 20 percent, and snapping follows it. Blur is set beside the picture, seen in it before it counts, with the reach of the blur around the selection. The middle of the turning standby effect is dragged in the picture, set by Centre, Top, Bottom, Left and Right, or typed beside the picture from 0 to 100 percent by 0.1. Auto layout places every group as a strip. Discard can be undone. |
| AMB-41 | Animations. The page of moving pictures and sound effects of the old panel (EDAmbilight 1.2.0, MIT) comes with Pathweft and opens in the browser; the lights follow it as any other program. It loads nothing from the internet. A first page says what it is for, that it must fill the main display, and how to go back; it leads to the animations and to the licence, and "Back" there leads to it by an ordinary link, also from fullscreen and where WebGL is not there. All controls, ranges, defaults and messages are those of the original file (A-168 to A-176). |
| AMB-42 | Day and night. Sunrise and sunset with their times at the ring, noon and midnight marked, day and night told apart by more than colour, a sign for the state. Warmer, Cooler, Brighter, Dimmer and Reset are buttons under the ring, with the present offset in numbers. Beside the ring are three choices (Day and night with the lights' levels, Schedule and behaviour, Shortcuts) with all their values; in a wide window two of them stand side by side. Each light has one row with its name, its level at night and the switch Follows the screen, and says when it is not connected; the level is shown, and cannot be moved, while it follows the screen. What the displays can do: how many, which with HDR take brightness only, which built-in ones follow their own backlight, and whether the colours were checked. How far it is to night. 6600 K is not called a temperature where nothing is warmed. A shortcut another program has is named; F13 to F24 and Shift with a function or arrow key are taken. |
| AMB-43 | Keep awake until a date and a time, in Settings, on the Lights tab and in the quick controls; what is kept on is said (the PC, or the PC and the screen). |
| AMB-44 | Devices, for each light: the kind with its sign, LEDs, groups with a switch each, and one window (Hardware…, Effect…) with Device (maker, model, firmware, serial number and connection), Effect, Zones and Driver, which says whose the light is and gives it back to the screen; only Effect asks the light for something, when it is chosen; Show on the map; Identify also for a light that does not follow the screen; a switch there joins a draft of the light map instead of conflicting with it. In all: lights and LEDs, Look again for lights with its progress, Identify all. It never says that a light shows the screen's colours while the lights are dark. |
| AMB-45 | A light's own effects can be reached also while it follows the screen; choosing one ends the following. The window stays open after Apply, and then offers to keep an effect in a light that keeps it only when told to. Speed has as many steps as the light, colours as many as it takes, brightness its range. "A colour for each LED" is offered for every light except the laptop's keyboard, which has Pathweft's own editor. |
| AMB-46 | A light with an effect of its own goes dark with the others on rest, pause, level 0 and Off, and gets its effect back afterwards, without anything being written to its memory. |
| AMB-47 | Profiles of the lights: which follow the screen and which effect the others show, under a name; saved, loaded, removed. |
| AMB-48 | Quick controls: a sign on each level that turns it to 0 and back, the mouse wheel, percent, a pin that keeps the panel open, a way to the Lights page, a picture for each of the seven kinds of light (a light of which nothing tells the kind keeps its sign), full names above the slider when they do not fit, on a second line when they are long, and height growing up to the screen before scrolling. They are there when only the ambient lights are switched on. A pause can be changed into another one without turning on in between. On and off are told by more than colour. |
| AMB-49 | Keep awake chosen by hand (always, an interval, a time or date) with "Keep the screen on" off goes on while the display is dark. Automatic, and every mode that keeps the screen on, lets go while it is dark. All let go when the PC is locked or asleep, in a screensaver, until there was input after an automatic one, and without a display. |
| AMB-50 | Tests. Identify, Calibrate and the standby effect show on every light of the map, also on one that does not follow the screen or shows an effect chosen on the Devices tab, and on the laptop's keyboard; the effect is back afterwards. In the standby test a light that is switched off in the map is dark. A light that an effect of Pathweft's own has is left alone: each request names those lights, and looking for one of them is refused with the reason. While one light is looked for the others are dark. Identify and Calibrate show although the lights are switched off, but not in a rest or a pause. Every one of the eight standby effects can be tried. A test ends with the connection that began it; one that a page keeps by its number ends five seconds after the page was heard last. |
| AMB-51 | Taking over. The change-over brings the effects of lights that did not follow the screen, in the ranges of our drivers; an effect that cannot be brought over exactly, or whose light is another one now or not there, is named with its light and not replaced by another. These are named, and agreed to, before anything is changed, and only what was agreed to is taken over: when an effect or its light was changed meanwhile, nothing is stored and the old program goes on. The first start brings the settings of LightBulb and the times and the screen choice of PowerToys Awake, and Settings says so as long as they are used. A shortcut that cannot be read stops nothing and is named. |
| AMB-52 | Drafts, as "Drafts" below says: nothing of a draft is sent before Save, a draft stays until it is saved or discarded, and Pathweft asks before one is lost. |
| AMB-53 | The end of the lights. "End the lights" stands in both tray menus and beside the pauses: the capture ends, the screen's colours and brightness are put back, keep awake lets go, and the lights go back to what they show by themselves. Nothing starts them again (not the helper after a crash or an update, not a start of Pathweft, not a window that opens) until "Start the lights" is chosen, on the page, in the tray or in the quick controls, or until the next sign-in. It is the same with either light program; the OpenRGB program is ended and started as its own Exit and start task do. A choice that the lights end with Pathweft's window, off at first: closing to the tray ends them in this way, and opening the window starts them. |
| AMB-54 | The tray. The tooltip says whether the lights and the warm screen are on, with its values. Both tray menus have Lights, Warm screen and Keep awake submenus with the same choices and ticks as on the page; that of the lights also opens the Lights page and ends the lights, and once they are ended the menus have Lights and Start the lights. Keep awake there ends with what is kept on and until when, or with its error. A menu that is opened before the light program has answered says so and gets its submenus when the answer comes. A choice, off at first, that a double click on the icon opens the Lights page; there is one icon as before. Quick controls can open with the lights' levels, a choice that is off at first; Esc then closes the panel at once, as a click elsewhere does, and Back is the way to the tiles. The levels of the single lights can be folded. Each light has the picture of its kind there and the sign of its kind in the levels for a program; a level that is not set for a program shows the one that counts, as a number without a slider. An error of keep awake is told there. |
| AMB-55 | Entering values. Arrows beside a value, held to repeat; Up, Down and the wheel in it and on a slider that has the focus. Keep awake until a day from a calendar, with the weekday, not before now; it begins with the end that is set, else exactly one hour from now, and stays open with the reason and the chosen time when it cannot be or the light program refuses it, in the quick controls, on the Lights tab, in Settings and from both tray menus alike. "Keep the screen on" is shown ticked and fixed in Automatic, and shown but not to be used in Off. Paths of programs can be typed and pasted, several at once. Shortcuts take every key that the engine takes, and a key it does not take is said. |
| AMB-56 | Said where it is needed: which light program answers and that one is starting; whether none runs, its record cannot be read, it is of another version, or it does not answer; that Save waits for the connection; the hints of the old panel beside the depth, the share of the new picture, the display's brightness, the programs' levels and the standby effect; which level counts now; the display factor with one decimal and whether it is read now, the last one that could be read, or none; that night levels need the warm screen; the folder of the settings and of the log of the program that answers, with a way to open each; that a setting of Pathweft's own could not be written. Help says what the lights follow, how the picture is taken, what the animations need, the time zone and the fading of night levels, and leads to the pages it speaks of. The credit for the animations is in About. |
| AMB-57 | Day and night. The warm screen's values, shortcuts and left-out programs, and the times of sunrise and sunset, can be seen and set while it is off, without switching it on. The times by clock and the place are both shown and can both be set, whichever counts. A preview of a day runs smoothly with its numbers, and at once where Pathweft's animations are off. |
| AMB-58 | Light map and devices. Each group has its switch, also the only group of a light and also while the light does not follow the screen, and leads to its place in the map; the light's own switch stays beside it. The way of a strip is shown however long it is; sizes from 0.001 percent; the picture can be seen without outlines; it is new five times a second. The grid is on at first; its step has a slider from 0.5 to 20 percent by 0.1 and a value, 1 percent at first, and every line that Snap uses is drawn. The handle of the turning effect's middle has a switch of its own, off at first; its place and the five ready-made ones can be set whichever standby effect is chosen. The window of a light has the number of groups and zones and the description. |
| AMB-59 | Hardware of the lights, as the table "Hardware" below says, for all devices the program has found, also those outside the light map. The Devices tab counts them apart from the lights and LEDs of the map. A program that answers and has no lights says so and offers to look again; that is not the same as one that does not run. |
| AMB-60 | The program tells as much of itself as the old one: every value of the old state, the last state as a file, and a log with the same events and values. The state file is written when something but counters and times has changed: that is looked for each second, and once more at the end, whatever the time. The whole state is in the log every ten seconds, also at rest and when nothing has changed. Every command that changes something is logged; those that only look are not: `snapshot`, `grid`, `keep_test`, the effects of a light, the search for lights on the network, and a profile that is only checked. Pairing keys, tokens, addresses, serial numbers and secrets of drivers are in neither. |
| AMB-61 | A run without anybody, for checks: `Pathweft.exe --lights-export <folder>` writes a picture of each tab of the Lights page, the Settings of the lights, the quick controls, the menus and the dialogs at 1000 x 700, 1440 x 900 and 1920 x 1080, and `export.json` with what the table "Export" says. `--lights-state <folder>` names another program's state folder, `--allow-unavailable` lets it go on without a picture of the screen, and `--exercise-editor` changes the light map as a user does and reads it back, as "Export" says, before any picture is taken. A run opens no light: the effects are pictured only of lights that Pathweft's engine has open because they follow the screen, and of those of the OpenRGB program. Each of the four has an environment variable (`PATHWEFT_LIGHTS_EXPORT`, `_STATE`, `_ALLOW_UNAVAILABLE`, `_EXERCISE_EDITOR`); `--lights-help` prints them and has none. It ends with 0, with 1 for wrong arguments and with 2 when no program answers or the picture is missing; the map is as before in each case. |
| AMB-62 | A change is checked against what it was made on. A light that was exchanged (maker, model, serial number, place or number of LEDs), an effect whose name or number changed, a profile that is gone and a setting that was changed elsewhere are told in words, nothing is written, and what was chosen stays to be tried again. |
| AMB-63 | The lights, the warm screen and keep awake can be read and set by name without the window: `Pathweft.exe --lights list`, `get <name>` and `set <name> <value>` (under the switch and with the exit codes of MOVE-04), steps of automations (AUTO-03), and `get_lights` and `set_lights` for agents, where a change waits for Apply in the review window (LN-10). All three use one list (AmbientControls.cs) and go the way of the page, to the light program whose state was read. The list has the end and the start of the lights, on and off with the page's lengths, the switch for the lights' output, all levels, programs with levels of their own, each light's switch, groups and effect with its colours, speed, brightness and direction (`Breathing: FF0000; speed 2`), profiles (load, save, replace, remove), ready-made values, every value and choice of the settings, the warm screen with its steps, times, place, left-out programs and shortcuts, keep awake with any time and the times to choose from, lights of the network (find, add, pair, remove), and the LEDs of a zone and the driver options of a light outside the light map. Names and profiles that differ by capital letters are told apart. A value a name does not take is refused with what it takes, and nothing changes. A change is made on what is there when it runs, not when it was asked for (AMB-62), and is read back from the program that took it: the command line prints what it reads, an automation step fails when a stored value did not stay, and an agent is told whether it was confirmed. Only light programs that ran when the end was asked for are ended. A palette of more than 200 colours is read and set in parts (`effect_colours`). Only a stored value is said to be so already. Agents, also in the steps and results of automations, are not told the place, programs, addresses and hidden driver options, nor whether a value they offer equals one of these. |
| AMB-64 | Settings backup (MOVE-03) has a group for the lights: the light map, profiles, levels, settings, the warm screen and keep awake of Pathweft's own engine. The keys of paired network lights are not in it. On another PC such a light keeps its place in the map, its levels and its sections and stands in Settings, Lights as "has to be paired on this PC", with Pair and Remove; Pair finds it also at another address, and an effect that waited to be sent still does. |
| AMB-65 | The first tab. The largest card in sight is the picture the lights follow, with the colours of all lights that are connected over it. It is only looked at: nothing is picked, moved or zoomed in it; resting on a light names it, and a click opens the Light map with that light selected. Blur, a switch for the LEDs over it, which is on at first and changes nothing else, and Animations are beside it. Every light is listed in the order of the light map, also one that comes back, with its whole name, on two lines where one is too short, its switch, its number of LEDs and the way to the map: those that are connected with their level, the others in gray without one, under Not connected. A light says how many groups it has, also when it is one, and unfolds them by name, each with its switch and the way to its place in the map. The values of the output stand there too, as cards: first Colours and changes with what the old program shows at once (updates per second, colour of a light with its depth, black bars, colour strength, level in fullscreen programs, smoothing, scene cut, and a way to the levels by program; the depths, the share or the time that do not count with what is chosen stand under them in gray, to read only, with the way the picture is captured), then Brightness and standby with the rest and the ready-made values, and Levels in fullscreen programs: the same rows and the same draft as in Settings, which keeps them. Picture, all lights, State with the switches, and Colours and changes are seen together without scrolling at 1440 x 900 and 1920 x 1080. In the rows of night levels and of levels by program a light that is not connected has a gray name and the words Not connected, and its values can still be set; a network light that is left alone is not asked, so that is not said of it, nor does it stand under Not connected. The picture is asked for only while it is in view: its tab is shown, the window is not minimized, and it is not scrolled away; the state is asked for all the same. On the Light map the lights, the picture and the inspector (name, selection, place and size, turn, reverse, place along, identify) are seen together at those two sizes, under one row of tools; in a narrow window the inspector stands over the lights. |

### Drafts

| Draft | What is in it | Revision | Save and Discard |
| --- | --- | --- | --- |
| Lights | The light map with its switches for lights and groups, also those on the Devices tab, and every output setting: depth and how colours are picked, colour strength, brightness, least brightness, blur, black bars, updates a second, smoothing, scene cut, the standby effect with its middle, following the display's brightness, the level in fullscreen programs, the levels by program, and the ready-made sets | That of the light program's settings, one for both | In the heading of the Lights page and at the top of the output settings; either saves all of it in one request |
| Warm screen | Temperatures, brightness, times, place, length of the change, what happens while it is off, pauses for programs, left-out programs, shortcuts | That of the screen settings | At the top of the warm screen's settings and on Day and night |

- "Unsaved changes" stands beside Save. Save needs a connection. The blur is seen in the picture of the light map before Save, and the areas are too; the lights themselves change with Save only.
- A draft stays while a tab, a page or the Settings window is left, while Pathweft is in the tray, and over a lost connection.
- Discard goes back to what is saved. On the light map it can be undone with Ctrl+Z. Where it cannot, in the Settings, and when the settings were changed elsewhere or another light program took over, it asks first.
- Changed elsewhere: a setting or a light that is not in the draft is taken over in silence. One that is in it is a conflict: it is named, nothing is sent, and the draft stays until it is discarded or "Save all the same" is chosen.
- Pathweft asks before it quits, or closes for good, with a draft. Windows' sign-out is not held up.
- Live, without Save: on and off, pauses, all levels on the Lights tab and in the quick controls, night levels, warmer, cooler, brighter, dimmer, the preview of a day, keep awake with its times, the switch of the warm screen, tests, and an effect or a profile that is applied in its own dialog. A slider of a night level is sent when it is let go; the levels of the mixer follow the hand as before.

### Hardware

What a page offers comes from what the program tells of the light; nothing is offered by guess. "Own" is Pathweft's engine. None of its drivers (AMB-19) has effects for a single zone, a size to set, driver options, or an effect that waits to be told to stay; a driver that gets one tells it in the same fields.

| What | OpenRGB program | Own | Refused with nothing changed, and said |
| --- | --- | --- | --- |
| Effect for the whole light | `mode`, zone -1 | `effect` | Light exchanged; not there; a search is on; effect changed; the program refuses it in a rest, a pause or a test. Own keeps it and shows it after the rest |
| Effect for one zone | `mode` with a zone, where the light has effects by zone | none has it | As above; the effect needs the whole light; no such zone |
| Speed, brightness | The driver's own first and last number, also where it runs the other way; slider and typed | 1 to `speeds`, least to most brightness; slider and typed | A number outside the range |
| Direction | The ways of its flags, up to ten | The names in `directions` | A way it does not have |
| Colours come from | Each LED, a palette, chance, as its flags say | Palette or chance as told, and `leds` | A source it does not have |
| Number of colours | Least to most of the driver, 0 and more than 1000 too; typed, or with + and - | The same | A number outside the range |
| A colour for each LED | As many as the light or the zone has | `leds` | Another number than the light has |
| Keep in the light | `save_mode`, only for an effect of the whole light that is applied, unchanged since and has the flag. It is the one exception from AMB-21: the light's memory is written when this button is pressed, and never otherwise | none has it | Not applied yet; another effect meanwhile |
| Size of a zone | `resize`, only where the zone can be resized and the light is not in the map | none has it | In the map: its areas belong to the present size; outside least and most |
| Driver options | `configuration`, for the light and for a zone, only for a light that is not in the map | none has it | See below |
| Zones | Each with name, kind (single, line, grid), first LED, number, width and height, and its parts | The groups in the same table | - |
| Whose it is | Follows the screen, shows its own effect, or "Not in the light map" | Every light joins the map | - |
| Back to the screen | `ambience`, for a light of the map | The switch in the map | Rest, pause, test |
| Profiles | `profile_save`, `profile_load`: 1 to 100 bytes in UTF-8, none of `\ / : * ? " < > \| .`. No removing: the program cannot | 1 to 100 letters; also removed | Name; a search is on; rest, pause or test; the profile is gone; saving or loading failed. Own loads in a rest and shows it afterwards |
| Look again | `rescan` | `rescan` | A search is on already: said, not begun twice |

Driver options are drawn from the driver's description: a choice, a switch, a whole number, a number, text (hidden for `password` and for names with "token" or "password"), and groups of these. An option that is missing gets its default; required ones, least and most, lengths, patterns and the size of lists are checked before anything is sent. A description with a part that is not known (`oneOf`, `anyOf`, `allOf`, `not`, `if`, `$ref`, `exclusiveMinimum`, `exclusiveMaximum`, `multipleOf`, `uniqueItems`, or a kind that is not in this list) is said to need the maker's own program, and Apply is not offered. A hidden value is never logged, nor shown under Device.

### Where it applies

Every way into Pathweft, and how the lights are there. Nothing is left for later.

| Way in | The lights there | Check |
| --- | --- | --- |
| Window | Lights page, Settings, Lights, search in Settings, Help | lights and settings scenarios |
| Taskbar and tray | Quick controls (AMB-48, AMB-53), tray menu (AMB-53, AMB-54) | lights scenario |
| Command line | `--lights` (AMB-63), `--lights-export` (AMB-61) | lights scenario: every stored value is set and read back; effects, lists and changes that run late have checks of their own |
| Automations, special keys, actions in the toolbar | Steps in the group Lights (AMB-63); a key or an action starts an automation | lights scenario against the made-up program, thermals scenario for every kind of step |
| Agents (MCP) | `get_lights`, `set_lights` (AMB-63) | lights scenario: refused values, Cancel, Apply and what is read back |
| Background service | The engine is started and kept by the helper, with or without a window; the hardware service lends the laptop's keyboard | engine tests, lights and thermals scenarios |
| Export and import | Settings backup (AMB-64); taking over the OpenRGB program's settings (AMB-51) | lights scenario, engine tests |
| Restore and retry | Earlier settings are kept at a restore and at a take-over; a refused change can be tried again (AMB-62); start again after an end (AMB-53) or a crash | lights scenario, engine tests |
| Update | The update ends the engine and starts it again; an end that was asked for holds | lights scenario |
| Remote access | Does not apply: it shares files (Remote/*.cs) and controls no device | read |
| The other light program | Everything above works with the OpenRGB program too, except the backup, as its settings are its own files | lights scenario with both made-up programs |

On the page only, because the picture is what it is about or a person has to answer: the areas in the light map and a colour for each LED (placed by eye; a profile keeps the colours and is chosen by name), the test pictures (they end with the view that shows them), taking over the OpenRGB program's settings (it asks about what does not come along), and buttons that open a folder, the log or the animations.

### Export

What `--lights-export` leaves behind (AMB-61).

| Part of `export.json` | What it holds |
| --- | --- |
| The program | Its revision, the number of lights, whether there was a real picture of the screen (`actual_preview`), the error of the source, the threads of the page and of the output, the process, the application's model, font and icon |
| `editor_save_roundtrip` | True only after: the first area is turned by a quarter and its group renamed, both saved; the revision is one higher, and the name and the turn are read back; the old map is saved again; the revision is two higher and the map equals the old one |
| `multi_selection_save_roundtrip` | True only after: all areas of a light with several are chosen and moved together, and saved; the revision is three higher, the areas are where they were put and are still chosen; the old map is saved again; the revision is four higher and the map equals the old one |
| `views` | For each size and each tab of the Lights page, the Settings of the lights and the quick controls: the file, which page, its title, its size and the place and width of its columns, and whether Save is shown |
| `screen_views` | Each part of Day and night and of the warm screen's settings |
| `screen_cycle_views` | The ring by day, by night, in between, paused and switched off, each with the place of its marker |
| `states` | Advanced options open, an area after a quarter turn, one light chosen, several areas chosen and only these shown, all lights, all lights away, no lights, no program that answers |
| `hardware_views` | Each part of the dialogs of each light the program tells of |
| `tray` | The entries of both tray menus with their parts and separators, and a picture of each menu, alone and with each of its submenus, the pauses and keep awake among them |
| `awake_expiration` | The question for a date and time |
| `caption_controls` | Minimise, maximise and close: name, the name that is read out, place, size, and what Windows is told is there |

Whatever is not the program's real state is marked `fixture`; it is made in the page only and never sent.

The pages use the width they have: the Lights tab in two columns from 980 of room (picture, levels and levels by program; state with the switches, colours and changes, brightness and standby) and in one below that, Day and night with the ring beside three choices (Day and night with the lights' levels, Schedule and behaviour, Shortcuts; two side by side from 1320 of room), Devices with at most four cards side by side and one window per light (Device, Effect, Zones, Driver), the Light map with the lights left and the inspector right of the picture from 980 of room.

## Open rows

The rows of the lists that were missing or less before this work, and what settles each. The lists say what is there now. All other rows are the same, or a better feature is in place that the row names.

| Rows | Settled by |
| --- | --- |
| C-135, C-139, C-140 | AMB-49 |
| B-58, B-76, A-94, C-153 | AMB-50 |
| B-77, C-85, C-91, C-107, C-146, C-248 | AMB-51 |
| A-11 to A-13, A-16, A-17, A-22, A-30, A-87, A-90, A-109, B-16, B-22, B-30, B-46, B-55, C-49, C-86, C-87, C-89, C-117 | AMB-52 and "Drafts" |
| A-89 | "Standard" sets the level in fullscreen programs to 50 too, in the draft |
| A-29, A-32, A-148, C-116, C-147 | AMB-53 |
| A-84, A-85, A-131, A-133 to A-135, A-146, A-154, A-161, A-163, C-108, C-109, C-131 | AMB-54 |
| A-165 | AMB-54; a plain background with high contrast, or with Windows' transparency off |
| A-74, A-75, A-142, A-144, C-34, C-71, C-79, C-80, C-122, C-125, C-126 | AMB-55 |
| A-7, A-15, A-23, A-25, A-44, A-46, A-50, A-54, A-58, A-71 to A-73, A-78, A-86, A-93, A-98, A-106, A-126, A-129, C-51, C-52, C-63, C-193 | AMB-56 |
| A-166, A-167, A-177, A-178 | AMB-41 |
| A-100, C-3, C-11, C-36, C-60, C-148 | AMB-57; the error of a setting that cannot be written: AMB-56 |
| A-60, A-62, A-108, A-110, B-1, B-5, B-12, B-13, B-25, B-31 to B-33, B-40, B-53, B-56, B-63, B-64 | AMB-58 |
| B-48, B-60, B-61, B-65, B-66, B-68, B-69, B-72, B-75, B-78 to B-82, C-156, C-175 to C-183 | AMB-59, AMB-62 and "Hardware" |
| A-119, A-120, A-122, A-123, C-154, C-157, C-185, C-195, C-196, C-198 to C-201, C-203 to C-208, C-251 to C-257, C-262, C-265 to C-267 | AMB-60 |
| A-37 | AMB-61 |
| C-167 | "Start again" looks for every light of the map that is missing |

Not built:

| Rows | Why |
| --- | --- |
| A-10, the emblem | A decoration without a function; the page has Pathweft's look |
| A-193, A-195, A-196, A-198, A-199, A-202, the plugin's older settings page | Not part of Office Ambilight: the page is made only when its settings file is missing, and then the panel, the light map and everything else in these lists do not exist |

## Interface

Protocol 1; every addition is optional for the reader.

- `snapshot.status` also has `output_fps` (number), `source` (`{"kind": "fullscreen" | "maximized" | "wallpaper" | "none", "name": "player.exe" or ""}`), `fullscreen_profile` (bool), `detecting` (bool), `detection_percent` (0 to 100).
- `snapshot.lights[]` also has `leds` (number), `info` (`{"maker", "model", "firmware", "serial", "connection"}`, each text, empty when not known), `can_identify` (bool) and `dark` (bool: the light is dark now, for whatever reason).
- `calibrate` and `preview_standby` answer with `test`, a number. With `numbered: true` the page keeps the test: `{"command": "keep_test", "test"}` answers `accepted`, and one that is not kept for five seconds ends, whatever else is asked. For a test that was begun without `numbered` it answers false. Without it, and for `identify`, the test ends with the connection. `stop_test` with `test` ends only that one, without it any.
- `identify`, `identify_all`, `calibrate` and `preview_standby` take `except`, a list of lights that are not to be opened: Pathweft's own effects have them. Without it a light that neither follows the screen nor has an effect chosen here is left alone.
- `hardware` with `{"action": "profile_load", "name", "check": true}` changes nothing and answers `lights`: those the profile would let follow the screen or give an effect. Pathweft's own effects let go of these before the profile is loaded.
- `snapshot.effect_profiles`: names in order.
- A light of Pathweft's hardware service is asked for as for the light map (`grid` answers `keyboard`), and `can_identify` is true for every light that is there.
- `status.display_brightness_valid` (bool: the display's brightness was read at least once; `display_brightness_error` says whether the last look failed). `awake` has `imported` as `screen` has.
- `snapshot.lights[]` has `identity`, which changes with maker, model, serial number, connection and number of LEDs; `hardware` with `effect` takes it and refuses another one. The serial number itself is only in `info`.
- `screen` in the snapshot also has `imported` (bool: the settings came from LightBulb).
- `hardware` with `{"device"}` also while the light follows the screen: what it can show, without taking it from the screen. `effects[]` has `speeds` (0, or the number of its steps; `speed` stays as it was) and `leds` (0, or how many colours the effect takes, one for each LED). `chosen` and `effect` have `speed` from 1 to `speeds` and `leds` (a list of RRGGBB).
- `hardware` with `{"device", "effect"}` for a light that follows the screen: the light is switched off in the map and shows the effect, in one step.
- `hardware` with `{"action": "rescan"}`; with `{"action": "profile_save" | "profile_load" | "profile_remove", "name"}`; names have 1 to 100 letters.
- The effect "A colour for each LED" has the id `leds` and is held by the engine.

## Stage

| Stage | Outcome | Requirements | Checks |
| --- | --- | --- | --- |
| S281 - Full parity with Office Ambilight | The old panel has nothing that Pathweft does not have | AMB-36 to AMB-64, AMB-29 (Help) | Engine tests with fakes for the new commands, rest with own effects and profiles; lights, thermals and settings scenarios with both fake programs; rendered pictures in the dark and the light theme, wide and narrow; a row-by-row comparison with the old sources at the end |

The order, so that what others build on is proven first:

1. Pretended programs that answer in the real form: for the OpenRGB program a light with every flag, zones of each kind with parts, a zone to resize, driver options with every kind of field and one that is not known, an unmapped light with several zones, an empty answer, a second revision; for the own engine the same answers as its tests see. Both write down every request, and refuse as the real ones do.
2. Who has a light, and what comes over from the other program (AMB-50, AMB-51), and what the program tells (AMB-49, AMB-60). These are engine tests.
3. The two drafts with their revisions, conflicts and questions, without a page (AMB-52, AMB-62).
4. The hardware contract without a page: reading, checks, requests and refusals for both programs (AMB-59).
5. The pages on top: Settings and light map, Devices with its dialogs, day and keep awake, quick controls and tray, the end of the lights (AMB-53 to AMB-59).
6. The run without anybody (AMB-61), Help and About.
7. The ways in beside the window (AMB-63, AMB-64).

One build and one run of all checks at the end, with a comparison of every row and pictures of both programs side by side.

What each check must show, beside the requirement itself:

| For | Shown by |
| --- | --- |
| Drafts | A slider held still for a second, a preset and a program's level that are discarded: the pretended program has got no request. Save: one request with both parts and one revision. The same value changed elsewhere, another value changed elsewhere, a hidden window, a real close, a lost connection, another light program |
| Hardware | The identity, the effect's name, a profile and a rest change between opening the dialog and Apply: the refusal is said and nothing is written. The last number at both ends of a range that runs backwards. More than 1000 colours. Driver options with a missing required one, a wrong pattern and an unknown part |
| Zones | An empty answer with "Look again"; a light of the map with another number of zones than groups; a light outside it with several zones |
| Light map | A light whose only group is off when it is read; it is switched on with the light off, and off again. The grid at 0.5 percent in a picture 600 high: each line that Snap uses is there |
| Animations | The files opened as they are packaged: forward, Back, Back without WebGL, the licence; each control with its range and default as listed |
| The end | Closing to the tray, "End the lights", a crash of the engine afterwards, a start of Pathweft before the next sign-in, "Start the lights"; for both programs with pretended ones |
| Keep awake | By hand and automatic, with the screen kept on and not, with the display on and off; a clock at 10:37 begins with 11:37; a refusal that is corrected in the same question |
| State | A record that is broken, of another version, and missing; the first look at the brightness fails, and one after a good one; settings taken over, then a new start; commands that only look leave the log as it was, a profile that is checked among them; at rest with nothing new the log has the state every ten seconds and the file stays as it is, also at the end; a preview that takes long holds up neither; no key, address or serial number in state file and log |
| Taking over | An effect of a light outside the map, of one that was exchanged or is not there, one without a counterpart, and "Direct" of the laptop's keyboard with as many colours as it has places: each is named before anything is changed, and none of them is stored. The effects are changed after they were agreed to, or the program was started anew: it is asked again, or refused with nothing stored |
| Tests | Through the pipe: a refused test does not take over the one of another connection; a newer one does; one without a number cannot be kept |
| The run without anybody | A private copy of the state with a pretended program, with a picture and without; the exit codes; each line of "Export". A program that says a save was done and drops the turn, the name or the move makes the run fail with 2, and the map is as before |

## Rulings

- Ruling: the lines "Not carried over" (its hardware window) and the rulings on sound effects, on sections only for the own engine and on effects "only where the present program offers them" in AMBILIGHT.md no longer count - the owner asks for full parity - a larger engine.
- Ruling: AMB-07's "a change writes one setting" holds for what is live; the values of the output, the light map and the warm screen are drafts with Save, as in the old panel - the owner asks for its functions, and trying values and dropping them again is one - one more click for a change.
- Ruling: Pathweft's own effects of the laptop's keyboard stand for the old program's modes of that keyboard - it has the same effects of the firmware and more - none.

## Review Focus

- The laptop's keyboard shows Pathweft's own effect and is looked for: it is white for two seconds and gets the effect back.
- Pathweft is ended by Windows' sign-out with an unsaved light map: the question must not hold the sign-out up.
- "End with the window" is on and only the tray icon is left: the lights are off, and on again with the window.
- The OpenRGB program tells of a driver option that this version cannot draw: it is said, and nothing is changed.
- The lights were ended, and Pathweft is updated or its helper starts again: they stay ended until the next sign-in.
- Settings and the Lights page are open at once, and both change the same draft: each shows what the other did.
- A draft of the light map is open and a light is switched on the Devices tab: both changes are there afterwards.
- The PC is locked while a light shows its own effect: it is dark, and the same effect is back afterwards.
- A profile names a light that is not connected or no longer there: the others change, and the profile stays whole.
- The OpenRGB program answers: identify, calibrate and the standby effect stay as long as they should, although it ends a test when its client goes.
- A map with a hundred LEDs in one group: one LED can still be found and picked.
