# Row-by-row parity list - Part C: day and night, keep awake

What was found before the open rows were built. What became of each open row is in [AMBILIGHT-PARITY.md](../AMBILIGHT-PARITY.md), "Open rows".

Old program: Office Ambilight 1.1-office.0.9.24. New program: Pathweft, branch `ambilight-migration`, read at 9a426218.
Both were read from source; nothing was run. "The engine" is Pathweft's own light engine, `native/pathweft-lights/src`.
Rows from C-149 on are in [commands and state](commands-and-state.md).
"Settings" is Pathweft's Settings, Lights. "The day tab" is Lights page, Day and night.

## 1. Day/Night page: frame and state card

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-1 | Page "Day/Night" in the side bar | OfficePanelViews.inc:30-33 | Card "Day and night" under the Lights page (`Ambient/AmbientPage.Tabs.cs`, `TabNames`) | AMB-25, AMB-27 | **same**: a card instead of a side bar entry |
| C-2 | Title "SCREEN" with "DISPLAY TEMPERATURE & BRIGHTNESS"; the second line is hidden below 1200 px | OfficePanelViews.inc:129, OfficeControl.cpp:921 | Title "Day and night" (`Ambient/AmbientPage.Tabs.cs`, `Select`); the card says what is set now | AMB-25 | **same**: other words |
| C-3 | Sunset and sunrise as HH:mm beside the dial, also while the warm screen is off; a dash when not known | OfficeScreenPanel.inc:7,78-79,132-133 | "Sunrise" and "Sunset" with their times at their places on the ring (`Ambient/AmbientSundial.cs`, `OnRender`, `Edge`) | AMB-42 | **differs**: the times are not shown while the warm screen is off (`if (managed)`), though "until sunrise" for the lights still uses them |
| C-4 | Dial of 24 hours with four arcs: night, day and the two changes | OfficeSundial.h:31-37 | Ring with the same four arcs from the engine's `cycle_times` (`Ambient/AmbientSundial.cs`, `OnRender`) | AMB-27, AMB-42 | **same**: noon is at the top, and thickness tells day from night, not only colour |
| C-5 | Marker at the present time on the dial | OfficeSundial.h:38-39 | White marker (`Ambient/AmbientSundial.cs`, `OnRender`) | AMB-27 | **same** |
| C-6 | Sign for day, night, paused, disabled and change | OfficeSundial.h:20-28,41 | Sun, moon, pause, cross, and an arrow up or down for a change (`Ambient/AmbientSundial.cs`, `Show`) | AMB-42 | **same**: a change also says which way it goes |
| C-7 | Temperature and brightness that are applied, "N K" and "N%" | OfficeSundial.h:42-43 | Same numbers in the ring (`Ambient/AmbientSundial.cs`, `tone`) | AMB-42 | **same**: 6600 K, which changes nothing, is left out as AMB-42 asks; the day and night rows show the number |
| C-8 | Word for the state: DAY, NIGHT, PAUSED, DISABLED, TRANSITION | OfficeSundial.h:44 | Day, Night, Paused, Not used, Changing (`Ambient/AmbientSundial.cs`, `said`) | AMB-42 | **same** |
| C-9 | Clock HH:mm in the dial | OfficeSundial.h:45 | Clock in Windows' own format (`Ambient/AmbientSundial.cs`, `OnRender`) | AMB-27 | **same** |
| C-10 | Tooltip and screen reader text: state, K, percent, time | OfficeSundial.h:62-66 | All of it stands in the ring; the screen reader text has it with sunrise and sunset (`Ambient/AmbientSundial.cs`, `SetHelpText`) | AMB-42 | **same**: no tooltip, because nothing is hidden in one |
| C-11 | While a day is previewed the page asks every 100 ms, so temperature, percent, state and marker follow the day | OfficeScreenPanel.inc:80, OfficeSundial.h:53-61 | The page asks once a second (`Ambient/AmbientPage.cs`, `poll`); the marker glides from answer to answer (`Ambient/AmbientSundial.cs`, `Show`) | AMB-27 | **differs**: one second is 100 minutes of the previewed day, so temperature, percent and state jump in about 14 steps, a 40 minute change can pass unseen, and the marker is up to a second late |
| C-12 | The marker jumps, instead of gliding, on a large leap and when a preview begins or ends | OfficeSundial.h:57-60 | Same, above two hours or without a preview (`Ambient/AmbientSundial.cs`, `Show`) | AMB-27 | **same** |
| C-13 | The dial stops moving when it is hidden | OfficeSundial.h:30 | Moves only while `IsVisible`; the page asks nothing while hidden or minimised (`Ambient/AmbientPage.cs`, constructor) | AMB-33 | **same** |
| C-14 | Line "Ready to replace standalone LightBulb" while off | OfficeScreenPanel.inc:83 | "Not used" in the ring, "Off" on the card (`Ambient/AmbientSundial.cs`; `Ambient/AmbientPage.Tabs.cs`, `ShowCards`) | AMB-42 | **same** |
| C-15 | Line "Screen adjustments disabled" while paused by the user | OfficeScreenPanel.inc:83 | "Off until ..." or "Off" on the card and the Lights tab, "Paused" in the ring (`Ambient/AmbientState.cs`, `AmbientScreen.Say`) | AMB-27 | **same**: also says until when |
| C-16 | Line "Paused: fullscreen-application" | OfficeScreenPanel.inc:83, OfficeScreen.h:202 | "Waits for the fullscreen program" (`Ambient/AmbientState.cs`, `AmbientScreen.Say`) | AMB-27 | **same** |
| C-17 | Line "Paused: excluded-application" | OfficeScreenPanel.inc:83, OfficeScreen.h:196 | "Waits for a program you left out" (`Ambient/AmbientState.cs`, `AmbientScreen.Say`) | AMB-27 | **same** |
| C-18 | "Verified on N displays" | OfficeScreenPanel.inc:83 | "Displays N" and "Colours: Set, and read back from the displays" (`Ambient/AmbientDayTab.cs`, `ShowFacts`) | AMB-42 | **same** |
| C-19 | "Waiting for verified display gamma" | OfficeScreenPanel.inc:83 | "Not confirmed by the displays yet" (`Ambient/AmbientDayTab.cs`, `ShowFacts`) | AMB-42 | **same** |
| C-20 | "N HDR: dims SDR content brightness, no colour temperature" | OfficeScreenPanel.inc:83 | "N show HDR and take the brightness only" (`Ambient/AmbientDayTab.cs`, `ShowFacts`) | AMB-42 | **same** |
| C-21 | "N built-in HDR panel follows its own backlight" | OfficeScreenPanel.inc:83 | "N built in follow their own backlight" (`Ambient/AmbientDayTab.cs`, `ShowFacts`) | AMB-42 | **same** |
| C-22 | Switch "Manage screen adjustments", counts at once, default off | OfficeScreenPanel.inc:9,134,159, OfficeScreen.h:267 | "Warm and dim the screen at night" on the day tab and in Settings, default off (`Ambient/AmbientSettings.cs`, `BuildScreen`); the tile "Warm screen" too | AMB-17 | **same** |
| C-23 | Switching on is refused while LightBulb runs: "Close standalone LightBulb before ..." | OfficeScreen.h:359 | "Close LightBulb first, so that only one program changes the screen." (`screen.rs`, `command`) | AMB-17 | **same** |
| C-24 | LightBulb started later: an error is shown and the displays are left alone | OfficeScreen.h:313 | "LightBulb is running; close it, ..." and the engine lets go (`screen.rs`, `tick`); looked for every 3 s | AMB-17 | **same** |
| C-25 | Switching off puts the displays back | OfficeScreen.h:360 | Same (`screen.rs`, `command`, `gamma.restore`) | AMB-17 | **same** |
| C-26 | Button "Preview full day" / "Stop preview", only while managed | OfficeScreenPanel.inc:11,84-85,159 | "Preview a day" / "Stop" on the day tab (`Ambient/AmbientDayTab.cs`), "Stop the preview" in Settings (`Ambient/AmbientSettings.cs`, `BuildScreen`), only while the warm screen is on | AMB-27 | **same** |
| C-27 | The preview takes 14.4 s, colours the real screen without smoothing, works during a pause and ends when a pause is chosen | OfficeScreen.h:302-303,322-328,353 | Same (`screen.rs`, `PREVIEW`, `wanted`, `step`, `command`) | AMB-27 | **same** |
| C-28 | Preview refused while off: "Enable integrated screen adjustment before previewing" | OfficeScreen.h:361 | "Switch the warm screen on to see a day." (`screen.rs`, `command`); the button is not shown then | AMB-27 | **same** |

## 2. Tab "Day and night"

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-29 | Day temperature 500 to 20000 K, step 50, default 6600 | OfficeScreenPanel.inc:147, OfficeScreen.h:103,115 | "Day colour temperature", slider 500 to 20000 by 50, default 6600 (`Ambient/AmbientSettings.cs`, `Tone`; `screen.rs`, `defaults`) | AMB-38 | **same** |
| C-30 | Day brightness 10 to 100 %, step 1, default 100 | OfficeScreenPanel.inc:147, OfficeScreen.h:103,115 | "Day brightness", same range, step and default (`Ambient/AmbientSettings.cs`, `Tone`) | AMB-38 | **same** |
| C-31 | Night temperature 500 to 20000 K, step 50, default 3900 | OfficeScreenPanel.inc:147, OfficeScreen.h:103,115 | "Night colour temperature", same range, step and default (`Ambient/AmbientSettings.cs`, `Tone`) | AMB-38 | **same** |
| C-32 | Night brightness 10 to 100 %, step 1, default 85 | OfficeScreenPanel.inc:147, OfficeScreen.h:103,115 | "Night brightness", same range, step and default (`Ambient/AmbientSettings.cs`, `Tone`) | AMB-38 | **same** |
| C-33 | Any whole value between the steps can be typed | OfficeScreenPanel.inc:138 | The number beside the slider is a field; Enter or leaving it counts (`Ambient/AmbientSettings.cs`, `Range`, `Typed`) | AMB-38 | **same** |
| C-34 | Arrows up and down in each number field that repeat while held; Up and Down keys and the mouse wheel change the field; the wheel also moves the sliders | OfficeInputs.h:10-46, OfficeStyle.h:99-115, OfficeScreenPanel.inc:138-141 | Plain text field; the slider takes the arrow and Page keys, no wheel (`Ambient/AmbientSettings.cs`, `Range`) | AMB-38 | **differs**: no arrows in the field, no Up or Down key in it, no wheel on these sliders; the level sliders of the Lights tab have the wheel |
| C-35 | Page keys move a slider by five steps | OfficeScreenPanel.inc:140 | `LargeChange` is five steps (`Ambient/AmbientSettings.cs`, `Range`) | AMB-38 | **same** |
| C-36 | All tabs can be read and changed while the warm screen is off, for example temperatures, times and shortcuts before it is switched on | OfficeScreenPanel.inc:86-100,146-157 | The rows are shown only while the warm screen is on (`Ambient/AmbientSettings.cs`, `BuildScreen`, `Shown(screenOptions, ...)`; `Ambient/AmbientSettings.Lists.cs`, `BuildShortcuts`) | AMB-17, AMB-25 | **differs**: nothing can be seen or set before switching on, which changes the screen at once with the stored values |
| C-37 | "Cooler" +100 K, at once | OfficeScreenPanel.inc:148 | "Cooler" beside the ring, +100 K (`Ambient/AmbientDayTab.cs`; `Ambient/AmbientPage.cs`, `ScreenSteps`) | AMB-42 | **same** |
| C-38 | "Warmer" -100 K, at once | OfficeScreenPanel.inc:148 | "Warmer", -100 K (`Ambient/AmbientDayTab.cs`) | AMB-42 | **same** |
| C-39 | "Brighter" +5 %, at once | OfficeScreenPanel.inc:148 | "Brighter", +5 % (`Ambient/AmbientDayTab.cs`) | AMB-42 | **same** |
| C-40 | "Dimmer" -5 %, at once | OfficeScreenPanel.inc:148 | "Dimmer", -5 % (`Ambient/AmbientDayTab.cs`) | AMB-42 | **same** |
| C-41 | "Reset offsets" | OfficeScreenPanel.inc:148, OfficeScreen.h:362 | "Reset", enabled while there is an offset (`Ambient/AmbientDayTab.cs`) | AMB-42 | **same**: the present offsets stand between the buttons, which the old page never showed |
| C-42 | Offsets stay after a restart; the result stays within 500 to 20000 K and 10 to 100 % | OfficeScreen.h:229,326 | Same (`screen.rs`, `Saved`, `wanted`) | AMB-17 | **same** |
| C-43 | Note that screen and lights are switched off separately, and that the display's brightness counts once for the lights | OfficeScreenPanel.inc:148 | Two rows "Lights" and "Warm screen" on the Lights tab (`Ambient/AmbientPage.cs`, `NewSwitch`), and "Dims the lights to N%" in State (`Ambient/AmbientPage.State.cs`, `ShowDoing`) | AMB-37 | **same**: shown by the controls instead of a note |

## 3. Tab "Lights" (night levels)

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-44 | One row for each light in the map, also one that is not connected | OfficeScreenPanel.inc:34-52 | "Night levels" on the day tab and in Settings, all lights of the map (`Ambient/AmbientSettings.cs`, `BuildNightRows`) | AMB-16, AMB-27 | **same** |
| C-45 | Switch "Follow screen" for each light, default on | OfficeScreenPanel.inc:43,48 | "Follows the screen", default on (`Ambient/AmbientSettings.cs`, `BuildNightRows`) | AMB-16 | **same** |
| C-46 | Night level 0 to 100 %, step 1, page step 5, with its percent | OfficeScreenPanel.inc:44-46 | "Level at night" 0 to 100 by 1, page step 5; the number can also be typed (`Ambient/AmbientSettings.cs`, `BuildNightRows`) | AMB-16 | **same** |
| C-47 | While a light follows, its slider is grey and shows the screen's night brightness | OfficeScreenPanel.inc:53-59 | The slider is hidden while it follows; the value stands in "Night brightness" (`Ambient/AmbientSettings.cs`, `Only`) | AMB-27 | **same**: hidden instead of grey |
| C-48 | When following is switched off the level begins at the screen's night brightness | OfficeScreenPanel.inc:48,57 | Same (`Ambient/AmbientSettings.cs`, `Shown`) | AMB-16 | **same** |
| C-49 | A dragged slider is sent when it is let go | OfficeScreenPanel.inc:49-50 | Sent 350 ms after the last change (`Ambient/AmbientSettings.cs`, `Later`) | AMB-06 | **differs**: a slider that is held still for 350 ms is sent before it is let go |
| C-50 | "Now N% of the way to night" | OfficeScreenPanel.inc:61-62 | "Night: Not begun", "N% of the way" or "Fully" under the ring (`Ambient/AmbientDayTab.cs`, `ShowFacts`) | AMB-42 | **same** |
| C-51 | While the warm screen is off: "Turn on screen adjustment above to fade lights with the cycle. Until then every light follows the display brightness." | OfficeScreenPanel.inc:63 | Not found in `AmbientDayTab.cs`, `AmbientSettings.cs`, `AmbientSettings.Lists.cs` or Help | AMB-27 | **missing**: a night level can be set then and does nothing, and nobody says so |
| C-52 | Note: each light fades from full brightness by day to its night level on the screen's curve; a light that follows uses the display's brightness | OfficeScreenPanel.inc:150 | Help, "Day and night", says only "each light's level at night" (`Help/HelpRowsLights.cs`) | AMB-29 | **differs**: that the level fades with sunrise and sunset, and replaces the display's brightness, is not told |
| C-53 | A refused change is said on the page | OfficeScreenPanel.inc:30 | Red note above the rows (`Ambient/AmbientSettings.cs`, `SendAsync`, `ShowState`) | AMB-06 | **same** |

## 4. Tab "Schedule"

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-54 | "Use manual sunrise and sunset", default on | OfficeScreenPanel.inc:153, OfficeScreen.h:115 | "Sunrise and sunset at fixed times", default on (`Ambient/AmbientSettings.cs`, `BuildScreen`) | AMB-17 | **same** |
| C-55 | Sunrise HH:mm, default 07:20 | OfficeScreenPanel.inc:154, OfficeScreen.h:115 | "Sunrise", typed, default 07:20 (`Ambient/AmbientSettings.cs`, `Hour`) | AMB-17 | **same**: arrows of the field are in row C-34 |
| C-56 | Sunset HH:mm, default 16:30 | OfficeScreenPanel.inc:154, OfficeScreen.h:115 | "Sunset", typed, default 16:30 (`Ambient/AmbientSettings.cs`, `Hour`) | AMB-17 | **same**: arrows of the field are in row C-34 |
| C-57 | Latitude -90 to 90 with six decimals | OfficeScreenPanel.inc:155,138 | "Latitude", same range, six decimals shown (`Ambient/AmbientSettings.cs`, `Degrees`) | AMB-17 | **same** |
| C-58 | Longitude -180 to 180 with six decimals | OfficeScreenPanel.inc:155,138 | "Longitude", same range, six decimals shown (`Ambient/AmbientSettings.cs`, `Degrees`) | AMB-17 | **same** |
| C-59 | By place needs a valid place: "Enter valid latitude/longitude or use manual times" | OfficeScreen.h:108-111 | "Enter the latitude and longitude of your place."; the fields open, and the second number makes the change (`Ambient/AmbientSettings.cs`, `BuildScreen`) | AMB-17 | **same** |
| C-60 | Fields of both ways are visible at once | OfficeScreenPanel.inc:153-155 | Only those of the chosen way; the others keep their values (`Ambient/AmbientSettings.cs`, `Shown(clock)`, `Shown(place)`) | AMB-25 | **differs**: the times of the way that is not chosen cannot be seen or set |
| C-61 | Transition duration 0 to 180 min, step 1, default 40 | OfficeScreenPanel.inc:155, OfficeScreen.h:105,115 | "Length of the change", 0 to 180 by 1, default 40, typed too (`Ambient/AmbientSettings.cs`, `transition`) | AMB-38 | **same** |
| C-62 | Transition offset 0 to 100 %, step 1, default 0 | OfficeScreenPanel.inc:155, OfficeScreen.h:105,115 | "Part of the change by daylight", 0 to 100 by 1, default 0, in Settings (`Ambient/AmbientSettings.Lists.cs`, `BuildScreenDetails`) | AMB-38 | **same** |
| C-63 | Note: times by place use Windows' time zone; "until sunrise" of both pauses uses this schedule | OfficeScreenPanel.inc:155 | Behaviour is the same (`screen.rs`, `sun`, `next_sunrise`); not told in Settings or Help | AMB-29 | **differs**: the information is not given anywhere |
| C-64 | "Until sunrise" pauses move with a changed schedule, clock or time zone | OfficeScreen.h:130-132,281,357 | Same (`screen.rs`, `with_sunrise`, `clock_changed`) | AMB-17 | **same** |

## 5. Tab "Behavior"

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-65 | "Use day configuration while disabled", default off | OfficeScreenPanel.inc:156, OfficeScreen.h:325 | "Day colours while paused", default off, in Settings (`Ambient/AmbientSettings.Lists.cs`, `BuildScreenDetails`) | AMB-17 | **same** |
| C-66 | "Pause screen adjustments for fullscreen applications", default off | OfficeScreenPanel.inc:156, OfficeScreen.h:200-203 | "Pause in fullscreen programs", default off (`Ambient/AmbientSettings.cs`, `BuildScreen`) | AMB-17 | **same** |
| C-67 | "Smooth display adjustments", default on | OfficeScreenPanel.inc:156, OfficeScreen.h:115 | "Smooth changes", default on (`Ambient/AmbientSettings.cs`, `BuildScreen`) | AMB-17 | **same** |
| C-68 | "Smoothing duration" 0 to 60 s, step 1, default 5 | OfficeScreenPanel.inc:156, OfficeScreen.h:105,115 | "Longest smooth change" 0 to 60 s by 1, default 5, while smoothing is on (`Ambient/AmbientSettings.Lists.cs`, `BuildScreenDetails`) | AMB-17 | **same** |
| C-69 | "Periodically reapply gamma", default off, once a second | OfficeScreenPanel.inc:156, OfficeScreen.h:331 | "Set again when another program changes the screen's colours", default off, once a second (`Ambient/AmbientSettings.Lists.cs`; `screen.rs`, `WATCH`) | AMB-17 | **same** |
| C-70 | "Pause for excluded applications", default off | OfficeScreenPanel.inc:156, OfficeScreen.h:195 | "Pause for chosen programs", default off (`Ambient/AmbientSettings.Lists.cs`, `BuildLeftOut`) | AMB-17 | **same** |
| C-71 | List of excluded programs as text, one full path a line: type, paste several, edit; up to 200 | OfficeScreenPanel.inc:98,121,156, OfficeScreen.h:112 | List with "Add a program..." (a file window) and "Remove"; full path as tooltip; up to 200 (`Ambient/AmbientSettings.Lists.cs`, `BuildLeftOut`, `AskProgram`) | AMB-29 | **differs**: only a file that exists and can be chosen in the window; no path can be typed for a program that is not there now, and several cannot be pasted at once |
| C-72 | Fullscreen wins over exclusion as the reason; Explorer and the Start menu never count; a maximised window with a title bar is not fullscreen | OfficeScreen.h:192-202 | Same (`screen.rs`, `reason`, `Front.covers`) | AMB-17 | **same** |
| C-73 | Note: these pauses touch the screen only, the lights go on | OfficeScreenPanel.inc:156 | The rows stand under "Warm screen"; the lights' levels in programs have their own section (`Ambient/AmbientSettings.cs`; `Ambient/AmbientSettings.Lists.cs`, `BuildPrograms`) | AMB-25 | **same** |

## 6. Tab "Hotkeys"

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-74 | "Toggle screen adjustments": pause until enabled, or enable; none by default | OfficeScreenPanel.inc:157, OfficeScreen.h:285 | "Warm screen on or off", none by default (`Ambient/AmbientSettings.Lists.cs`, `Shortcuts`; `screen.rs`, `shortcut`) | AMB-29 | **same** |
| C-75 | "Open Ambilight" | OfficeScreenPanel.inc:157, OfficeScreen.h:284 | "Show the Lights page" (`Ambient/AmbientSettings.Lists.cs`; `Ambient/AmbientEngine.cs`) | AMB-29 | **same** |
| C-76 | "Increase temperature" +100 K and "Decrease temperature" -100 K | OfficeScreenPanel.inc:157, OfficeScreen.h:287 | "Cooler" and "Warmer", same steps (`Ambient/AmbientSettings.Lists.cs`) | AMB-29 | **same** |
| C-77 | "Increase brightness" +5 % and "Decrease brightness" -5 % | OfficeScreenPanel.inc:157, OfficeScreen.h:287 | "Brighter" and "Dimmer", same steps (`Ambient/AmbientSettings.Lists.cs`) | AMB-29 | **same** |
| C-78 | "Reset offsets" | OfficeScreenPanel.inc:157, OfficeScreen.h:286 | "Back to the schedule" (`Ambient/AmbientSettings.Lists.cs`) | AMB-29 | **same** |
| C-79 | Letters, digits, arrows, Space and F1 to F24, with any of Ctrl, Alt, Shift, Win or with none | OfficeScreenPanel.inc:157, OfficeScreen.h:216-221 | The engine takes all of these (`shortcuts.rs`). The field takes Ctrl, Alt or Win with a key, Shift with a function or arrow key, and F13 to F24 alone (`Ambient/AmbientShortcut.cs`, `Text`) | AMB-29, AMB-42 | **differs**: F1 to F12 alone, Shift with a letter, digit or Space, and letters, digits, arrows and Space alone cannot be entered |
| C-80 | A key that cannot be used is answered: "Choose a letter, digit, arrow, Space or function key shortcut" | OfficeScreen.h:219 | Nothing happens when such a key is pressed; the tooltip lists what is taken (`Ambient/AmbientSettings.Lists.cs`, `BuildShortcuts`) | AMB-42 | **differs**: no message |
| C-81 | A shortcut can be cleared | OfficeScreenPanel.inc:157 | Backspace (`Ambient/AmbientSettings.Lists.cs`, `BuildShortcuts`) | AMB-29 | **same** |
| C-82 | "Shortcut is in use: name", several in one line | OfficeScreen.h:226-227, OfficeScreenPanel.inc:101-103 | "Another program has the shortcut for: ..." with the rows' names, under the shortcuts (`Ambient/AmbientSettings.Lists.cs`; `Ambient/AmbientShortcut.cs`, `Refused`) | AMB-42 | **same**: two rows with one key are also refused before saving |
| C-83 | Shortcuts work only while the screen is managed, and do not repeat while held | OfficeScreen.h:224,226 | Same (`screen.rs`, `shortcuts`; `events.rs`, `MOD_NOREPEAT`) | AMB-17 | **same** |
| C-84 | A shortcut from LightBulb in its own form works | OfficeScreen.h:205-215 | Read by the engine and shown as text (`shortcuts.rs`, `read`; `Ambient/AmbientShortcut.cs`) | AMB-29, AMB-31 | **same** |
| C-85 | A stored shortcut with a key that is not known is kept until edited, with a tooltip; only that one is reported ("Imported shortcut key requires reassignment"), all else works | OfficeScreen.h:113,210,225-227, OfficeScreenPanel.inc:97 | One such shortcut makes the engine refuse all screen settings (`screen.rs`, `Rules::read`), at its start and in the change-over (`taken_over`) | AMB-31 | **differs**: the whole change-over fails because of one shortcut |

## 7. Foot of the page, saving and errors

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-86 | "Save screen settings", enabled when something was changed; "Unsaved screen settings" | OfficeScreenPanel.inc:10,66,108-126,158 | Each change is saved at once (`Ambient/AmbientSettings.cs`, `Send`, `Later`) | AMB-07 | **differs**: no draft of the screen settings |
| C-87 | "Reload screen settings" throws the draft away | OfficeScreenPanel.inc:158-159 | The rows are read again every second; there is no draft (`Ambient/AmbientSettings.cs`, `poll`) | AMB-07 | **differs**: nothing to drop |
| C-88 | Editing is not disturbed by the regular look | OfficeScreenPanel.inc:86 | A row that is being changed is not overwritten (`Ambient/AmbientSettings.cs`, `ShowState`) | AMB-06 | **same** |
| C-89 | "Screen settings changed; reload before saving" | OfficeScreen.h:355 | Read and tried once more by itself, then "The settings were changed in another window; look at them again." (`Ambient/AmbientClient.cs`, `SaveWithAsync`) | AMB-26 | **differs**: a change of the same value elsewhere is overwritten by the second try |
| C-90 | "Screen settings saved separately from RGB topology" | OfficeScreenPanel.inc:104 | The light map alone has a draft with Save; these rows have none | AMB-07, AMB-26 | **same**: seen from the controls |
| C-91 | "Imported LightBulb settings - original file preserved" | OfficeScreenPanel.inc:104 | Not found: the engine does not send `imported`, and no page has the words | AMB-31 | **missing**: see row C-107 |
| C-92 | Error: the original gamma of a display cannot be read, or a display cannot be inspected | OfficeScreen.h:173,176 | "The gamma table of a display cannot be read: ..." (`displays.rs`), on the Lights page and in Settings | AMB-17 | **same** |
| C-93 | Error: Windows rejected the gamma, with its number | OfficeScreen.h:256 | "Windows did not take a gamma table: ..." with Windows' text and number (`gamma.rs`) | AMB-17 | **same** |
| C-94 | Errors: gamma cannot be read back, or differs | OfficeScreen.h:259-260 | "A gamma table could not be read back" and "a display shows another gamma table than it was given" (`gamma.rs`) | AMB-17 | **same** |
| C-95 | Errors: HDR brightness rejected, or differs when read back | OfficeScreen.h:242,245 | Both, in own words (`gamma.rs`) | AMB-17 | **same** |
| C-96 | Errors: gamma or HDR brightness could not be restored | OfficeScreen.h:160-161 | "A display could not be put back: ..." (`gamma.rs`) | AMB-17 | **same** |
| C-97 | Error: original gamma cannot be recorded for a crash | OfficeScreen.h:155 | "The tables of the displays could not be kept: ..." (`gamma.rs`) | AMB-17 | **same** |
| C-98 | Errors: settings file changed from outside, or cannot be saved | OfficeScreen.h:84,86 | "The settings file was changed by another program; ..." and Windows' own text (`store.rs`, `set`) | AMB-11 | **same** |
| C-99 | Errors for impossible values: temperature, brightness, times, place, options, exclusions | OfficeScreen.h:93-113 | One sentence for each with the range (`screen.rs`, `Rules::read`) | AMB-17 | **same** |

## 8. What the warm screen does by itself

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-100 | After a crash the original gamma and HDR brightness are put back | OfficeScreen.h:143-156,179-181 | Same (`gamma.rs`, `put_back`; `displays.json`) | AMB-17 | **same** |
| C-101 | Exit, switching off and the end of the Windows session put everything back | OfficeScreen.h:157-165,275,279 | Same (`control.rs`, `end`; `screen.rs`, `end`) | AMB-17 | **same** |
| C-102 | Set again after a display change, wake, unlock, another desktop and another program in front | OfficeScreen.h:277-282, OfficeAmbience.cpp:1071 | Same (`events.rs`, `note`, `event`) | AMB-17 | **same** |
| C-103 | Once a second it is checked whether another program changed the gamma | OfficeScreen.h:317-321 | Same (`gamma.rs`, `watch`) | AMB-17 | **same** |
| C-104 | A moved Windows slider for SDR brightness becomes the new normal | OfficeScreen.h:318-320 | Same (`gamma.rs`, `watch`) | AMB-17 | **same** |
| C-105 | Smoothing speed: the set time, but at least 600 K and 160 % a second | OfficeScreen.h:328 | Same (`screen.rs`, `step`) | AMB-17 | **same** |
| C-106 | Sunrise and sunset by place and date, with the time zone and summer time | OfficeScreen.h:116-121, OfficeScreenPolicy.h:34-47 | Same formula (`day.rs`, `sun`) | AMB-17 | **same** |
| C-107 | The first start takes over LightBulb's own settings by itself; the original file stays | OfficeScreen.h:269 | Searched `import.rs`, `screen.rs`, `Ambient/*.cs` and the whole repository: only the old program's files are read | AMB-31 | **missing**: somebody who comes from LightBulb begins with the defaults |

## 9. Tray menu: pauses

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-108 | Tooltip of the tray icon: lighting on or off; screen K, percent, enabled, paused or disabled | OfficeScreenPanel.inc:105 | Second lines of the tiles "Ambient lights" and "Warm screen" (`Thermals/QuickControlsModel.Ambient.cs`, `AddAmbientTiles`); the toolbar bulb's tooltip says the lights' state (`MainWindow.Ambient.cs`) | AMB-30 | **differs**: as A-134 |
| C-109 | "Open" and double click open the panel | OfficeScreenPanel.inc:164, OfficePanelViews.inc:145 | The bulb in the toolbar, the button in an open tile, the shortcut (`Thermals/QuickControlsWindow.cs`, `pageButton`) | AMB-02, AMB-48 | **differs**: as A-133 and A-135 |
| C-110 | "Enable lighting" while paused | OfficeScreenPanel.inc:166 | Tile "Ambient lights", choice "On"; "Turn on" in the menu of the Lights tab (`Ambient/AmbientPage.cs`, `AddPause`) | AMB-30 | **same** |
| C-111 | "Enable screen adjustments" while paused | OfficeScreenPanel.inc:166 | Tile "Warm screen", choice "On"; "Turn on" on the Lights and day tabs | AMB-30 | **same** |
| C-112 | "Disable lighting": until enabled again, until sunrise, 1, 5, 15, 30 minutes, 1, 3, 6, 12 hours, 1 day | OfficeScreenPanel.inc:165-172 | The same eleven choices in the tile and on the Lights tab (`Ambient/AmbientPage.cs`, `PauseMinutes`, `AddPause`) | AMB-30 | **same** |
| C-113 | "Disable screen adjustments": the same eleven choices | OfficeScreenPanel.inc:165-172 | The same eleven in the tile, on the Lights tab and the day tab | AMB-30 | **same** |
| C-114 | Another pause can be chosen only after enabling first | OfficeScreenPanel.inc:76 | One pause can be changed into another (`Ambient/AmbientPage.cs`, `AddPause`) | AMB-48 | **better, replaces it**: one step instead of two, and the running kind is marked |
| C-115 | A pause ends by itself, survives a restart, and ends also when it cannot be saved | OfficeScreen.h:307-310 | Same (`screen.rs`, `end_pauses`) | AMB-17 | **same** |
| C-116 | "Exit" ends the program and lets go of the lights and the screen | OfficeScreenPanel.inc:172, OfficeControl.cpp:911-920 | Settings, "Ambient lights" off (`Ambient/AmbientSwitch.cs`, `UseAsync`; `control.rs`, `end`) | AMB-10 | **differs**: as A-32 |
| C-117 | Exit with unsaved screen settings asks "Close without saving your changes?" | OfficeControl.cpp:917 | Not needed: every change of these settings is saved at once | AMB-07 | **differs**: with a draft there is something to ask about |

## 10. Tray menu: keep awake

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-118 | "Automatic (maximized / fullscreen apps)", the default | OfficeAwakePanel.inc:37, OfficeAwake.h:18 | "Automatic" on the Lights tab and in the tile, "While a program fills the screen" in Settings; the default (`Ambient/AmbientPage.cs`, `AwakeMenu`; `awake.rs`, `defaults`) | AMB-18 | **same** |
| C-119 | "Keep awake on interval": 30 minutes, 1 hour, 2 hours | OfficeAwakePanel.inc:16-21,38, OfficeAwake.h:19 | "For a time" with the same three on the Lights tab, "For ..." in the tile (`Ambient/AmbientPage.cs`, `AwakeMenu`; `Thermals/QuickControlsModel.Ambient.cs`) | AMB-18 | **same** |
| C-120 | "Keep awake indefinitely" | OfficeAwakePanel.inc:40 | "Always" in the menu, the tile and Settings | AMB-18 | **same** |
| C-121 | "Off (keep using the selected power plan)" | OfficeAwakePanel.inc:41 | "Off (Windows' power plan decides)" (`Ambient/AmbientPage.cs`, `AwakeMenu`) | AMB-18 | **same** |
| C-122 | "Keep screen on"; ticked and grey in automatic, grey while off; default off | OfficeAwakePanel.inc:15,43, OfficeAwake.h:18 | "Keep the screen on too", same marks and default (`Ambient/AmbientPage.cs`, `AwakeMenu`; `Ambient/AmbientSettings.cs`, `BuildAwake`) | AMB-18 | **differs**: hidden where the old menu shows it fixed |
| C-123 | Ticks show the running mode and the running interval | OfficeAwakePanel.inc:14,21 | Same (`Ambient/AmbientPage.cs`, `AwakeMenu`; `Thermals/QuickControlsModel.Ambient.cs`, `Selected`) | AMB-18 | **same** |
| C-124 | "Keep awake until expiration date and time" | OfficeAwakePanel.inc:39 | "Until a time or a date..." on the Lights tab and in Settings, "Until" in the tile (`Ambient/AmbientPage.State.cs`, `AskAwake`; `Ambient/AmbientSettings.cs`, `ChooseAwake`; `Thermals/QuickControlsWindow.Levels.cs`, `TimeRow`) | AMB-43 | **same** |
| C-125 | The dialog has a field with a calendar to pick the day, arrows for each part, and shows the weekday | OfficeAwakePanel.inc:28 | A text field for a time, or a date and a time (`Ambient/AmbientTime.cs`) | AMB-43 | **differs**: no calendar and no weekday; the date has to be typed |
| C-126 | The dialog begins with the running end, or one hour from now | OfficeAwakePanel.inc:29 | Always begins with the full hour one to two hours from now (`Ambient/AmbientTime.cs`, `Start`) | AMB-43 | **differs**: a running end is not offered, so moving it means typing all of it again |
| C-127 | A time that is over is refused: "Choose a future awake expiration" | OfficeAwakePanel.inc:7,28, OfficeAwake.h:86 | "... is not a time ahead. Write it as ..." (`Ambient/AmbientTime.cs`, `Refused`) | AMB-43 | **same** |
| C-128 | Line "Until ddd d MMM HH:mm" | OfficeAwakePanel.inc:23 | "Until 18:30", "Until tomorrow 18:30" or date and time (`Ambient/AmbientState.cs`, `When`, `AwakeSay`) | AMB-43 | **same** |
| C-129 | Lines "System and display kept awake", "System kept awake; display follows power plan" | OfficeAwakePanel.inc:23 | "the PC and the screen stay on", "the PC stays on" (`Ambient/AmbientState.cs`, `AwakeSay`) | AMB-43 | **same**: also said together with an end |
| C-130 | Lines "Automatic: main-display maximized / fullscreen apps", "Using the selected power plan" | OfficeAwakePanel.inc:23 | "Automatic" with what is kept on, or "no program needs it now"; "Off" (`Ambient/AmbientState.cs`, `AwakeSay`) | AMB-43 | **same** |
| C-131 | An error of keep awake stands in the tray menu | OfficeAwakePanel.inc:22-23 | On the Lights page and in Settings (`Ambient/AmbientPage.cs`, `ShowState`; `Ambient/AmbientSettings.cs`, `ShowState`), not in the tile (`Thermals/QuickControlsModel.Ambient.cs`) | AMB-18, AMB-30 | **differs**: the tile shows the mode as if it worked |
| C-132 | "Waiting for the lighting owner" before there is a connection | OfficeAwakePanel.inc:44 | The tile is "Unavailable" with the reason as tooltip (`Thermals/QuickControlsWindow.cs`) | AMB-30 | **same** |
| C-133 | A refused choice is told and the ticks go back | OfficeAwakePanel.inc:7 | Said in the panel or on the page, and the state is read again | AMB-30 | **same** |

## 11. What keep awake does by itself

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-134 | Automatic holds the PC and the screen while a maximised or fullscreen program is on the main display, also while the lights are off | OfficeAmbience.cpp:1303-1312, OfficeAwake.h:70-72 | Same (`engine.rs`, `choose`; `awake.rs`, `tick`) | AMB-18 | **same** |
| C-135 | A time, a date or "indefinitely" without "Keep screen on" keeps the PC awake also while the display is off | OfficeAmbience.cpp:1375, OfficeAwake.h:70-72, AWAKE.md:32-34 | The request is dropped when the display goes off: `House::context` counts `DisplayOff` as nobody there (`control.rs`:392-397), so `awake.rs` `tick` asks for nothing. The check in `awake.rs` passes only because it gives a context that `control.rs` never makes | AMB-18 | **differs**: the PC can go to sleep during a download or a long job once the display is off, though "Always" or a time is chosen |
| C-136 | Automatic, and a choice with the screen kept on, let go while the display is off | OfficeAwake.h:71 | Same (`awake.rs`, `tick`) | AMB-18 | **same**: also for every mode that keeps the screen on |
| C-137 | Lock, sleep, the secure desktop and the automatic screensaver let go | OfficeAmbience.cpp:787-794,1300,1374 | Same (`control.rs`, `context`) | AMB-18 | **same** |
| C-138 | A screensaver started by hand lets go | OfficeAmbience.cpp:1307 | Same (`control.rs`, `context`, `seen.saver`) | AMB-18 | **same** |
| C-139 | After the automatic screensaver keep awake stays released until there was real input | OfficeAmbience.cpp:1300,1374, AWAKE.md:42-45 | `AwaitingInput` is not in the list of `context` (`control.rs`:394) | AMB-15, AMB-18 | **differs**: a time, a date or "Always" holds the PC again though nobody came back |
| C-140 | Without a main display keep awake is released | OfficeAmbience.cpp:1300 | `NoDisplay` is not in the list of `context` (`control.rs`:394) | AMB-18 | **differs**: a time, a date or "Always" goes on holding the PC |
| C-141 | A time that has ended goes to Off, also when it cannot be saved, and does not begin again after a restart | OfficeAwake.h:62-69 | Same (`awake.rs`, `tick`) | AMB-18 | **same** |
| C-142 | A running time survives a restart | OfficeAwake.h:45,62-73 | Same (`awake.rs`, `new`) | AMB-18 | **same** |
| C-143 | `powercfg /requests` names the program that keeps the PC awake | OfficeAwake.h:37 | "Pathweft keeps the PC awake" (`awake.rs`, `ask`) | AMB-18 | **same** |
| C-144 | Error "Cannot keep awake (Win32 N)" | OfficeAwake.h:41 | "Windows does not keep the PC awake: ..." (`awake.rs`, `ask`) | AMB-18 | **same** |
| C-145 | Other intervals only by editing the file by hand | OfficeAwake.h:19,56-57 | "Times to choose from" in Settings: add from 1 minute to 7 days, remove (`Ambient/AmbientSettings.Lists.cs`, `BuildIntervals`) | AMB-29 | **better, replaces it**: a list on the page instead of a file |
| C-146 | The first start takes over "keep display on" and the custom times of PowerToys Awake | OfficeAwake.h:46-54 | Searched `import.rs`, `awake.rs`, `Ambient/*.cs` and the whole repository | AMB-31 | **missing** |

## 12. Window and program options that belong here

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-147 | `close_to_tray` in the panel's file, "Keep lighting running when closing the window", default on. Off: closing the window ends the program | OfficePanelViews.inc:115, OfficeControl.cpp:916-919 | The engine always goes on; searched Settings and `Ambient/*.cs` | AMB-10 | **missing**: the choice that the lights end with the window; the default behaviour is the same |
| C-148 | `reduced_motion` in the panel's file, "Reduce interface motion", default off: the dial does not glide | OfficePanelViews.inc:116, OfficeControl.cpp:898, OfficeSundial.h:55 | Pathweft has its own setting for animations beside Windows' (`Motion.cs`, `On`); the ring asks only Windows (`Ambient/AmbientSundial.cs`, `Show`) | AMB-25 | **differs**: with Pathweft's animations off the ring still glides in a preview |
