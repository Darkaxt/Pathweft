# Ambient lights in Pathweft (S243)

Owner (2026-12-23): "Since you have integrated mouse lights in the tool, maybe we should consider as a lower priority task, to integrate Ambilight project as well and use a light bulb as a toolbar icon to manage it." Issue 344. The project is OpenRGB-Ambient, a plugin inside OpenRGB (https://github.com/CalcProgrammer1/OpenRGB) that gives connected lights the colours of the screen, dims and warms the screen at night (after LightBulb, https://github.com/Tyrrrz/LightBulb) and keeps the PC awake. Pathweft drives it over its own local pipe; it stays the only program that writes to those lights.

## Requirements

| ID | Requirement |
| --- | --- |
| AMB-01 | Finding it. Pathweft finds the running light program by itself: an OpenRGB process of this Windows session whose folder has the plugin's control record, and the record's process, its pipe's process and that process are the same. Nothing found: no bulb, no page, no message. A record left by a crash, a protocol other than 1 or an unreadable record counts as nothing found. The record's token is never shown, logged or kept on disk. |
| AMB-02 | The light bulb in the toolbar, next to Maintenance, present only while the light program runs. Lit in the accent colour while the lights are on, plain while they are off; the tooltip says which. It appears and disappears without a restart of Pathweft. A click opens the Lights page in the main window in place of the files, as Performance, Network and Maintenance do with their views; the bulb again, Back to files or Esc leads back. Four cards under the page are its tabs: Lights, Light map, Day and night, Devices (AMB-25 to AMB-28 in [AMBILIGHT.md](AMBILIGHT.md)). (Owner, 2026-12-24: "Since when a toggle in this toolbar open a taskbar widget instead of its own page?") |
| AMB-03 | The page's lights. One slider for all lights and one for each connected light, with the level as a number. The icon at the left turns that light to 0 and back to the level it had. The wheel moves a slider by 2. A light that is not connected is not listed and keeps its level. While a slider is dragged only its newest value is sent, and an older answer never moves it back. |
| AMB-04 | The page's switches. Lights, warm screen and keep awake each have a line with their state and a menu. Lights and warm screen: off until turned on again, until sunrise, or for 1, 5, 15 or 30 minutes, 1, 3, 6 or 12 hours or a day. Warm screen also: warmer, cooler, brighter, dimmer, and back to the schedule. Keep awake: automatic (while a program is maximised or fullscreen), one of its intervals, always, off, and the screen kept on. |
| AMB-05 | An error is shown on the page in words and the controls return to the values the light program has. If the light program ends while the page is open, the page says so and offers nothing to change, and the bulb stays until the page is left. |
| AMB-06 | Settings, Lights. The page is listed when the light program runs, also without a Dynamic Lighting device, and has four sections for it: Screen colours on your lights (on or off, level in fullscreen programs, following the display's brightness, colour strength, brightness, how colours are picked, black bars, updates per second, smoothing, what the lights do when the picture stands still), Night levels per light, Warm screen (on or off, day and night temperature and brightness, sunrise and sunset by the clock or by place, length of the change, pause in fullscreen programs, smooth changes, preview of a day), Keep awake (mode, until a time, screen kept on). A change applies at once. Settings search finds them. |
| AMB-07 | A change writes one setting only. Everything else the light program has stored (light map, fullscreen levels per program, shortcuts, excluded programs, values Pathweft does not know) stays as it is, also when its own window changed something a moment before. |
| AMB-08 | One writer. Pathweft writes no colour to a light the light program drives. With Pathweft's own engine AMB-22 of [AMBILIGHT.md](AMBILIGHT.md) applies: the side that has a light lets go before the other begins. With the OpenRGB light program that is not possible: when Pathweft's own effects are on for a device while the light program runs, the Lights page says that a light both of them set will flicker, and that one of the two should let go of it. |
| AMB-09 | Cost. Pathweft asks for the state once a second while the Lights page of the main window or of Settings is visible and never otherwise, apart from one look when its window is activated, at most every 15 seconds. The screen is read only by the light program. Its picture is asked for only while the place that shows it is in view (AMB-65). |
| AMB-30 | Quick controls (owner, 2026-12-25: "Pathweft already has a widget with toggles so our current context menu could expand into it"). Three tiles, each a switch with an arrow to its choices. Ambient lights: on or off; the arrow has the level of all lights and of each connected light as sliders, and off until turned on, until sunrise or for a time. Warm screen: on or off; the arrow has the same times, warmer, cooler, brighter, dimmer, and back to the schedule. Keep awake: on or off; the arrow has automatic, the intervals, until a time, always, and the screen kept on. The second line says what a tile is doing when that is more than on or off. The tiles are there only while the light program runs, come after the tiles of a saved layout, and can be hidden and ordered like the others. |

The light map, levels per fullscreen program, shortcuts, excluded programs and the end of the light program's own window and tray icon come with Pathweft's own engine ([AMBILIGHT.md](AMBILIGHT.md), which replaces S254 and S255).

## Rulings

- Ruling: a connection per request, not a kept one - the light program may restart at any time and a kept connection can hold an answer of an earlier question - costs a few milliseconds a second while the page is open.
- Ruling: only `snapshot` is used for polling - every other command is written to the light program's journal.
- Ruling: once a request has been sent and its answer is lost, it is not sent again; the page says the answer is missing and reads the state - a repeated "warmer" would act twice.
- Ruling: Settings reads the state before each save and changes one key in it; if the light program answers that its settings changed in between, this is done once more - its save takes the whole settings object with a revision.
- Ruling: Pathweft with a test profile never looks for the real light program - checks must not touch real lights.
- Ruling: sliders in Settings cover 1,000 to 10,000 K, the light program allows 500 to 20,000 - values outside are shown at the end of the slider and stay stored until the slider is moved.
- Ruling: the button opens the page at once, and the cards under it are its tabs - the lights are what it is opened for - unlike the other three it does not show its cards under the files.
- Ruling: only OpenRGB processes of the same session are looked at, and the token is sent only after Windows names that same process as the pipe's owner - another program could otherwise put a record beside it and collect the token.
- Ruling: keep awake switched on by a click on its tile is automatic - the light program keeps no earlier mode - always and the times are one arrow away.
- Ruling: a click on the tile of dark lights removes whatever keeps them dark: off in Settings, a pause, or level 0, then at the last level seen, else 100 - a switch that stays off after a click is a fault.
- Ruling: Quick controls wait at most half a second for the light program - the other tiles must not wait - a later answer is shown a second later.

## Safety of the checks

The checks use a fake light program: a pipe of their own with made-up lights. They never look for, read or change the real one, the screen, its colours or the power settings.

## Review Focus

- The light program restarts while the page is open (new pipe, new token).
- A slider dragged quickly from end to end while the once-a-second state arrives.
- No lights connected at all; twenty lights on a low screen.
- The light program's own window saves settings between Pathweft's read and its save.
- Two Pathweft windows open at once.
- Quick controls: a state read before a change arrives after it; a choice is clicked, or the panel closed, while a slider is still sending; the light program hangs or restarts while the choices are open; a time typed in another regional format.
