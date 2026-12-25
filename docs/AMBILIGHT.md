# Ambilight in Pathweft

Owner, 2026-12-25: "do you think you could create a branch in that project and work on fully migrating Ambilight as it is now but matching the design/layout logic of Pathweft?"

Source: Office Ambilight 1.1-office.0.9.24, which is the fork Darkaxt/OpenRGB (3b7f97cd449, after https://github.com/CalcProgrammer1/OpenRGB) with the plugin Darkaxt/OpenRGB-Ambient (2fb7f47, after https://github.com/krojew/OpenRGB-Ambient). Branch `ambilight-migration`, from 409201b9. This replaces S254 and S255 of [AMBIENT.md](AMBIENT.md): Pathweft does not install and start the OpenRGB program, it gets the lighting engine itself. AMB-01 to AMB-09 stay in force for the bulb, the page and the settings, except where a line below changes them.

Outcome: everything Ambilight does today is done by Pathweft, looks like Pathweft, and the OpenRGB program is no longer needed.

## Requirements

### Engine

| ID | Requirement |
| --- | --- |
| AMB-10 | One light program. `pathweft-lights.exe` runs in the user's session, without a window or tray icon, never as administrator. Pathweft's helper starts it at sign-in when ambient lights are switched on, starts it again after a crash, and ends it in order when they are switched off or Pathweft is updated or removed. Two copies never run. While it is off nothing is captured or written. |
| AMB-11 | Local control. It answers on a pipe only the signed-in user can open, with the commands Pathweft's client uses now (protocol 1: state, intensity, screen, awake, configuration with a revision) and new ones for the light map, preview, identify and hardware. A broken or oversized request never ends it. |
| AMB-12 | What the colours come from: the Windows main display, resolved again at every display change. A maximised or fullscreen program on it is captured; otherwise the Wallpaper Engine picture behind the ordinary windows; otherwise the Windows wallpaper picture. A program on another display never takes over. A screensaver started by hand counts as a fullscreen program. The last valid colours stay until a new source has given a frame; real darkness is shown. |
| AMB-13 | Sampling on the graphics card, with today's shader and results: mapped, fixed and adaptive depth, percentile, dominant; blur, black bars, saturation, brightness, luminance floor. Unchanged pictures are not processed again. Only the light row, and a small preview when a page asks for one, are read back. |
| AMB-14 | Output: today's smoothing (time and EMA), scene cuts, updates per second and standby effects. A device gets data only when one of its colours changed, plus the slow keepalive that device needs. A device that hangs or is unplugged never holds up the others. |
| AMB-15 | Rest: lights go black and capture ends on lock, display sleep, suspend, a secure desktop, no main display and the automatic screensaver. After the automatic screensaver they return only once there was real input. A blocked graphics release never freezes the output. |
| AMB-16 | Levels, as now: all lights, each light, the level in fullscreen programs, levels per program and light, night level per light, following the display's brightness; each multiplies the others. |
| AMB-17 | Warm screen, as now: day and night temperature and brightness, sunrise and sunset by clock or place, transition, offsets, pauses, pause in fullscreen programs and for excluded programs, shortcuts, gamma ramps, SDR brightness on HDR displays, everything put back at exit and after a crash. |
| AMB-18 | Keep awake, as now: automatic, intervals, until a time, always, off, screen kept on. |

### Devices

| ID | Requirement |
| --- | --- |
| AMB-19 | Supported device families: Corsair peripherals, QMK keyboards with the SRGBmods module, Lenovo Spectrum keyboards, Logitech HID++ 2.0 mice, Govee LAN lights and Nanoleaf strips. Each driver keeps the light count, order and protocol of the source program. What a PC has is data of that PC and stays out of this repository. |
| AMB-20 | Devices come and go without a restart. Known faults of these protocols are handled: a Corsair keyboard silent at start is asked again (5, 15, 30, 60, 120, 300 s); its software mode and colours are sent again every 30 s; Govee stream mode is entered again after a send failure and after resume; late echoes of QMK keyboards are read away. |
| AMB-21 | A light let go of (switched off for Ambilight, or the engine ends) goes back to its own effect. No firmware, key map or onboard profile is written. |
| AMB-22 | One writer per light (replaces AMB-08). A light is driven either by Ambilight or by Pathweft's own effects, chosen in one place, and the other side lets go before the first colour is sent. While G HUB runs, the page says that it changes the mouse's colours. |
| AMB-23 | Network lights are found on the local network or added by address. The Nanoleaf pairing key is stored protected for this Windows user, and is never shown, logged or exported. |
| AMB-24 | Other PCs: a PC with none of these lights has no bulb and no page, and no engine runs. A light no driver knows is not offered. |

### Pages, in Pathweft's design

| ID | Requirement |
| --- | --- |
| AMB-25 | The bulb opens the page in the main window. It has tabs in the way the Network and Performance pages have: Lights (levels and switches, as AMB-03 and AMB-04), Light map, Day and night, Devices. It uses Pathweft's cards, buttons, menus and colours in all its themes. Commands sit with what they act on, options show only while their switch is on, and there are no explaining paragraphs or empty places. Pathweft's own parts are used again: the Protect pills, PerformanceCard, ThermalsChoice rows, LightMap, ColourPickerDialog. Nothing of the old panel's look comes over. |
| AMB-26 | Light map: the picture the engine sees with every light's area over it in its present colour; select a light, a group or one LED; Ctrl and Shift selection; drag, resize, turn a quarter, reverse; arrow keys; grid and snap, zoom and pan, undo and redo, presets for the edges; show selected, all, or hide the rest. Changes are a draft until Save; Discard drops it. A map changed elsewhere is never overwritten without a word. Disconnected lights are gray and keep their map. |
| AMB-27 | Day and night: the sundial with today's curve and a preview of a day, the temperatures and levels, night level per light, pauses. |
| AMB-28 | Devices: each light with connected or not, switched on or off for Ambilight, identify (one or all, two seconds), who drives it, and the light's own hardware effects where today's program offers them. |
| AMB-29 | Settings, Lights has what is set once: sampling, smoothing, standby effect, levels per program, excluded programs, shortcuts, keep awake intervals, network lights. Settings search finds all of it, and Help describes it in the same release. |
| AMB-30 | Quick controls take the place of Ambilight's tray menu and mixer (owner, 2026-12-25: "Pathweft already has a widget with toggles so our current context menu could expand into it"). Three tiles, each a switch with an arrow to its choices. Ambient lights: on or off; the arrow has the level of all lights and of each connected light as sliders, and off until turned on, until sunrise or for a time. Warm screen: on or off; the arrow has the same times, warmer, cooler, brighter, dimmer, and back to the schedule. Keep awake: on or off; the arrow has automatic, the intervals, until a time, always, and the screen kept on. The second line says what a tile is doing when that is more than on or off. The tiles are there only while the light program or the engine runs, come after the tiles of a saved layout, and can be hidden and ordered like the others. Ambilight has no tray icon and no panel of its own. |

### Move and retirement

| ID | Requirement |
| --- | --- |
| AMB-31 | The first start offers to take over the present Ambilight's settings: map, levels, programs, night levels, warm screen, keep awake, network lights with their key. The originals are only read. |
| AMB-32 | Never both. The engine does not write a light, a gamma ramp or a power request while the OpenRGB program runs. The change-over stops it, switches off its start task and starts the engine; "Go back" does the reverse until the owner removes the old program. |
| AMB-33 | Cost: at 15 updates a second not more processor time and memory than Ambilight 0.9.24 measured on the same picture, and nothing measurable while resting. |
| AMB-35 | The engine is the only reader of the screen while it runs: it also gives the colours for Pathweft's own Screen colours effect (LN-14, LN-16), which `Thermals/LightScreen.cs` reads itself only while the engine is off. |
| AMB-34 | Log: starts, sources, rests, devices and errors with times, limited in size, without pictures, window titles, addresses or keys. |

Not carried over, because nothing in the outcome needs it: OpenRGB's SDK server on port 6742, its generic device window and drivers for other devices, and its monthly upstream merge.

## Interfaces between the parts

- Engine: `native/pathweft-lights` (Rust): `capture` (Windows.Graphics.Capture, D3D11, the HLSL file unchanged), `sample`, `wallpaper`, `eyes` (what the desktop shows), `source` (what of it the lights follow), `events`, `output`, `rest`, `levels`, `engine` (the beat), `screen`, `awake`, `devices/*`, `config`, `pipe`, `log`. Every device implements the same small trait (open, light count and names, set colours, keepalive, release), so all are tested against recorded bytes without hardware.
- Pipe: protocol 1 as documented in OpenRGB-Ambient's OFFICE.md; additions are new commands, so the present `AmbientClient` works against either program.
- Settings: one JSON file with a revision in Pathweft's profile folder. The network key is apart from it, protected with DPAPI.
- Hardware service: gets one request to let go of, or take back, a lamp device or the keyboard's lights.
- Pathweft: `Ambient/*` for pages and client, the helper (`Agent.cs`) for start and end.

## Stages

One stage is active at a time. Each closes with its own build and checks. Handed over as verified commits; Pathweft's main line merges, audits and releases. No new file over 48 KB or 1,000 lines, no function over 150.

| Stage | Outcome | Requirements | Checks |
| --- | --- | --- | --- |
| S270 - Devices | The device part of the engine: the drivers, hotplug, retries, keepalives, release | AMB-19, 20, 21, 23 (storage) | Byte-for-byte packets against the present drivers' output, silent, slow and vanishing fake devices; no real light touched |
| S277 - Quick controls | The three tiles, over the pipe both programs share, so it can be released before the engine | AMB-30 | Lights and thermals scenarios with the fake light program: toggles, choices, sliders, no light program, a saved layout; rendered pictures |
| S271 - Picture to colours | Source choice, capture, sampling, smoothing, standby, rest, levels, journal | AMB-12 to 16, 34, 35 | The present capture tests' pictures through the same shader on WARP with the same results; source and rest decisions from recorded window lists |
| S272 - Screen, awake, control | Warm screen, keep awake, settings, pipe, life cycle, helper start and end | AMB-10, 11, 17, 18 | Policy tables equal to the present program's; the present `AmbientClient` scenario against the engine with fake devices; restart, crash and second copy |
| S273 - One live comparison | The engine drives the real lights once in place of OpenRGB, measured, then OpenRGB is back | AMB-19 to 22, 32, 33 on hardware | One agreed session with the owner: colours, order, sleep and wake, unplugging a keyboard, cost |
| S274 - Pages | Tabs, light map, day and night, devices, settings, Help | AMB-22, 23, 24 to 29 | Lights scenario with fakes, rendered pictures in every theme and at small sizes, twenty lights, none, two windows; new options start off |
| S275 - Change-over | Import, change-over, go back, installer and updater, other PCs | AMB-31, 32, 24, 10 | Sandbox guest without lights; import of a copy of the real settings; update and removal with the engine running |
| S276 - Release and retirement | Released by the Pathweft thread; the owner changes over; OpenRGB program, task and fork maintenance retired after his word | all | Audit, release checks, installed readback |

## Rulings

- Ruling: the engine is a program of its own, not part of Pathweft's window or helper - the graphics driver has blocked captures for good before (0.9.20) and that must not take the tray or files with it - costs one more process.
- Ruling: Rust, as the other native services - capture callbacks at 15 to 60 a second with no garbage collection, small memory, existing build gate and packaging - costs a port of about 3,000 lines of C++ that C# would need just the same.
- Ruling: the engine writes mice and laptop keyboards itself instead of through the hardware service - the source program's protocols are proven, and an extra hop at 15 frames a second gains nothing - costs a request to let go in the service.
- Ruling: colours in the user's session, not in a service - a service cannot see the screen.
- Ruling: only the device families of AMB-19 - the outcome is Ambilight as it is now, and further drivers would be a feature of their own.
- Ruling: a driver names the model it is for (USB numbers, light names and order), because it cannot work without them; documents, commits, tests and issues do not say who owns which.
- Ruling: the shader file is taken over unchanged but for one word in a comment - equal colours are then a property, not a hope.
- Ruling: the quick controls tiles come second, before the engine is finished - they work with the present program and are of use at once - they are checked again with the engine in S272.
- Ruling: real lights are used in one planned session (S273), not during development - the owner asked for an end to repeated light tests and wallpaper restarts.
- Ruling: a light's hardware effects are offered only where the present program offers them - the others cannot be read back.

## Review Focus

- A keyboard does not answer at start: it joins later by itself and nothing else waits for it.
- Sleep, wake and dock changes with the main display changing: capture comes back on the right display, warm screen on all.
- OpenRGB is started by hand while the engine runs: the engine lets go and says so.
- A network light changes its address or is switched off at the wall for days.
- Pathweft is updated while the lights are on.

## Ledger

| Item | State |
| --- | --- |
| Specification and plan | Written 2026-12-25 |
| S270 | VERIFIED 2026-12-25 through the build gate: 62 checks, no failures, no warnings. Corsair (both layouts), QMK, Lenovo, Govee and Nanoleaf send byte for byte what the present program's controllers send; silent, slow, hanging, vanishing, moved and sleeping lights, and lights of another kind, are covered with fakes. Not verified, because no test may touch a real device: listing and opening real USB devices, their notices, and the searches on a real network; all are part of S273. No consolidation needed: each family is one file, and finding, travelling and timing are each in one place |
| Ruling | A light is opened again when a USB device of its own kind came or went - a mouse that gets its cable stops answering under its receiver without an error - an unrelated device of the same maker makes the mouse be taken over once more |
| Ruling | A mouse that does not answer is asked again every 30 s at the latest, not every 300 s - behind a receiver no device arrives when it wakes, and the receiver's own notice comes on a second collection the driver does not open - up to 30 s of delay |
| Ruling | The Nanoleaf strip is asked every 30 s whether it is still under our control - colours sent to it are never answered, so nothing else tells that it had been without power - an effect chosen in its own app is replaced within 30 s while the light is switched on for Ambilight |
| Ruling | A Govee light that does not answer the search is driven with the address and model from the settings - the present program does the same - whether it is switched on cannot be told |
| Ruling | One light of each USB model is driven, the first found - the light map has one place for it - a second keyboard of the same model stays with its own effect |
| Ruling | Byte for byte is checked against a recording of the present program's own controllers for Corsair, QMK, Lenovo, Govee and Nanoleaf; the mouse by tests against its source - its controller works with threads and learned times, which our driver leaves out on purpose - the mouse's order and colours are first seen whole in S273 |
| Tracked deferral | AMB-23, finding and pairing from the page: the calls are in `net` (S270), the page in S274; checked there with the fake lights |
| Ruling | The Logitech driver is a port of one path only (RGB effects 0x8071 with per-key colours, claim, first frame, wake and reconnect), not of the 7,800-line controller for every Logitech device - it is the path for mice with a light for each key - a mouse with another feature set is not offered |
| Ruling | The Logitech driver leaves out the learned waiting time and the changing number of messages under way - both serve keyboards with about a hundred lights - a mouse that is still busy is asked again after 10 ms |
| Approach review | Waiting: Pathweft's main line reviews b73e80a5 |
| S277 prerequisite | Met: main with 1.1.285 is merged. The styles of SettingsWindow.xaml are now in SettingsStyles.xaml |
| Ruling | S277 comes before the rest of S270 - no other Pathweft stage is in work, so the tiles can go out in the next release, and they need nothing of the engine - the drivers wait a few hours; their source is not part of the app's build |
| Ruling | Keep awake switched on by a click is automatic - the light program keeps no earlier mode - always and the times are one arrow away |
| Ruling | A click on dark lights removes whatever keeps them dark: off in Settings, a pause, or level 0, then at the last level seen, else 100 - a switch that stays off after a click is a fault |
| Ruling | The panel waits at most half a second for the light program - its other tiles must not wait - a later answer is shown a second later |
| S277 | VERIFIED 2026-12-25 at 94a174e1 on the gated debug build, against the fake light program: lights 159, no failures (31 for AMB-30); thermals 757, no failures, at 6d48fba3, which differs by one icon, the suggested time and one check. Rendered pictures looked at. Not verified: the tiles with the real light program. Waits for the audit and the release by Pathweft's main line. No consolidation needed: page and tiles share the steps and the times |
| Ruling | The `windows` crate for COM and WinRT, `windows-sys` for the rest - hand-written COM calls would be the larger risk - a longer build |
| Ruling | Without a program and without Wallpaper Engine the Windows wallpaper is shown, and a newly chosen one is picked up - AMB-12 asks for it; the source program keeps the colours of the last program - none |
| Ruling | Without a moving wallpaper the engine looks for one once a second, not at every beat; a wallpaper that cannot be read is tried again after 30 s - it costs less - up to a second of delay |
| Ruling | The colours lie in a place of their own, and a capture and its graphics device are ended on a thread that may be lost - the output never waits for the graphics driver (AMB-15) - a hanging driver keeps one thread and its memory |
| Ruling | Previews are made when a page asks, on the asker's thread, and shared - no page open, no cost - the first one takes a moment |
| Ruling | Pathweft's Screen colours effect gets the picture the lights follow, without Ambilight's saturation and levels; a request in the last 3 s keeps the capture alive while the lights are dark - one reader of the screen (AMB-35) - over a fullscreen program on another display it shows the main display |
| Ruling | Lights switched off go black at once - the source program leaves the last colours standing - none |
| Ruling | After sleep every light is taken over again, after another rest only those that listen in a mode they can fall out of - the lights are black then, so it does not show - none |
| Ruling | While everything is dark a beat lasts 250 ms unless something happens, and the log gets one line of health a minute, none while resting - AMB-33 and AMB-34 - none |
| Ruling | The standby effect shows only in its preview, as in the source program - rest is black by AMB-15 - none |
| Tracked deferral | AMB-19 and AMB-31, the map and names a light starts with when the map does not have it: S272, with the settings; checked there with a light that is new to the map |
| Tracked deferral | AMB-21, letting go of a light that is switched off in the map: `Engine::remove` hands it back (S271), S272 owns the runners and calls it; checked there with fake lights |
| S271 | VERIFIED 2026-12-25 through the build gate: 130 checks (68 of them new), no failures, no warnings. The source program's sampling tests give the same colours through the same shader on the software renderer; source, rest, level and output decisions come from written window lists; a refused, closed, moved and hanging capture is covered with fakes. Not verified, because no test may read the real screen: Windows.Graphics.Capture on real windows, the listing of real windows, the notices of lock, sleep and display power, and the graphics card's own rounding; all are part of S273. No consolidation needed: looking (`eyes`), deciding (`source`, `rest`, `levels`) and acting (`engine`) are each in one place |
| Ruling | One settings file with a revision for each part instead of three files, and one part for lights, settings and layout - a save is then all or nothing, and only what differs from the defaults is stored - a file changed by hand is never overwritten, so it has to be repaired or removed by hand |
| Ruling | The engine does not read LightBulb's or PowerToys Awake's own settings - the present program did that once, and the import of S275 (AMB-31) takes them from it - none |
| Ruling | With HDR on, a display's brightness that is back at its own value was reset by something else and the warm screen is applied again; any other value was set by the owner and is the new starting point - the two cannot be told apart otherwise - moving Windows' slider exactly to the old value is undone |
| Ruling | The crash file keeps the colour tables of displays that are unplugged at that moment - they come back with the table they had - a few hundred bytes for each display |
| Ruling | Default maps, names and groups are generated from the source program; a light's id names its family (corsair, qmk, lenovo, logitech) or its network settings - ids then say nothing about an owner - the import of S275 translates the old ids |
| Ruling | Whether a light that is switched off in the map is there is told by its USB device; a network light then counts as offline - asking it would mean taking it over - none |
| Ruling | A light that is new to the map joins at once and is stored when somebody saves; joining raises the revision - a page that still shows the old map is told so instead of overwriting it - one more click on that page |
| Ruling | Calibration and standby previews end when no page has asked for anything for 5 s - the client opens a connection for each request, so a preview cannot be tied to one - up to 5 s of test colours after a crash of the page |
| Ruling | The engine goes on when only the helper starts anew, and the next helper looks after it; switching off, an update, removal and the end of the session end it, after 10 s by force - lights must not blink because the tray restarts - none |
| Ruling | The engine runs with the helper's rights and never asks for more - it needs none - none |
| Tracked deferral | AMB-29, the shortcut that shows the page: the engine sets `Local\Pathweft-Lights-Page` (S272), Pathweft opens the page on it in S274; checked there with the lights scenario |
| Tracked deferral | AMB-10, the switch for the engine: the setting and the helper's part are in S272, its card in Settings in S274, the change-over in S275; checked there with the lights scenario |
| Tracked deferral | AMB-32, noticing the OpenRGB program and letting go: S275; checked there with a pretended program |
| S272 source readiness | 2026-12-25: warm screen (`screen`, `day`, `gamma`, `displays`), keep awake (`awake`), settings (`store`, `map`), commands (`control`), pipe (`pipe`), shortcuts (`shortcuts`, `events`), life cycle (`life`, `main`), the helper's part (`Ambient/AmbientEngine.cs`, `Agent.cs`), the client (`AmbientClient.cs`) and one screen reader (`LightScreen.cs`) are in source, with tests. The two deferrals from S271 (a light new to the map, a light switched off in the map) are in `control` |
| Ruling | The picture feed for Pathweft's own effect does not count as a page that is open - it asks all the time, and would keep a calibration preview standing after its page is gone - none |
| S272 | VERIFIED 2026-12-25 through the build gates: engine 187 checks (57 of them new), no failures, no warnings, and its release build; gated debug build of the app with the engine in its package; lights 172, no failures (13 against the engine in a process of its own with pretended lights: start, every command of the present client, crash, the next helper, end, the picture for Pathweft's own effect); thermals 757, no failures. The program refuses a wrong start. Not verified, because no test may touch them: real gamma tables, HDR brightness, power requests, shortcuts, the end of a Windows session, and the program with the real parts; all are part of S273. No consolidation needed: each part has one owner of its state, and all of them run on one thread |
| S273 | HELD 2026-12-26 with the owner, with the engine's release build started by hand after its own import, OpenRGB ended before and started after: three USB lights of different families driven by the picture within 3 s, 15 updates a second, no error but those of the unplugging; pulled out and put back, two of them were driven again within 4 s of the notice, showing their own effect until then; dark with the screensaver and back; ended in order. Owner: "good enough". Cost, a minute each: OpenRGB 7.7 % of one core, 182 MB private, 54 MB working set after a day; the engine 4.1 %, 148 MB private, 70 MB working set, 63 MB after twenty minutes; OpenRGB a minute after a start: 188 MB private, 114 MB working set. Not checked: sleep and wake (there was none in the log), whether a held key is dropped, the buttons of the change-over with the real program, warm screen and keep awake beside each other |
| Tracked deferral | Sleep and wake, the buttons of the change-over and of the way back with the real program, and AMB-33's working set after days: S276, on the installed release, read from the engine's log before OpenRGB is retired |
| Ruling | The four cards under the page are its tabs, and the tab last used stays - the Network view works so - none |
| Ruling | A draft of the light map conflicts only with another map, not with another setting, and stays when the tab or the page is left - the revision counts every change, and losing a draft costs more than keeping it - none |
| Ruling | The Day and night tab has the same rows as Settings, not a copy of them - one place for each value's rules - the rows look as they do in Settings |
| Ruling | The theme's accent and muted colours take the place of the old panel's own; the picture is asked for four times a second and only while the map is visible - AMB-25 - the preview moves less smoothly than the lights |
| Ruling | A Corsair keyboard's own effect is written to its memory only on Apply, once, and never sent again at a start or reconnect - its memory wears - an effect lost in the keyboard has to be chosen again |
| Ruling | A mouse shows its own effect only while the engine holds it: the choice is kept and given again after sleep, a reconnect and a start; "As stored in the light" lets go of it - nothing is written to its memory - without the engine the mouse shows what is stored in it |
| Ruling | The laptop keyboard's own effects are Pathweft's own editor, opened from its card; the QMK keyboard has only its own effect, so none is offered - AMB-28 offers what today's program offers - none |
| Ruling | The hardware service leaves the keyboard out of the screen's colours in each request that says so, and the engine waits a second before it opens the keyboard; while nothing needs colours the helper asks the engine every 2 s whether it still has the keyboard - a sender that ends leaves nothing behind - up to 2 s until Pathweft's own effect goes on |
| Ruling | Switching the engine on, or a light to follow the screen, ends Pathweft's own effects on that light first, and choosing one of those ends the following: the last choice wins - AMB-22 - a light plugged in later that both sides claim is named in Settings instead |
| Ruling | A light is opened for its own effects only when Effect is pressed, and a network light that is left alone is not called disconnected - asking it means taking it over - whether it is there shows when Effect is pressed |
| Ruling | The number of sections of a Nanoleaf strip is typed in - the strip does not tell it - a wrong number shows in the map |
| Ruling | The engine's switch is offered where a USB light it knows is plugged in, and hidden while the OpenRGB light program answers - both would drive the same lights - on a PC with only network lights it is not offered, because that would need a search of the network without being asked |
| Ruling | The new sections of Settings are shown only for the own engine; Settings search can still find a hidden one while the OpenRGB light program runs - the search leads to the page - ends with S275 |
| Ruling | The helper hears the shortcut for the page, not the window - it works while Pathweft is closed too - none |
| Ruling | Ready-made values and four details of the warm screen (daylight's share of the change, longest smooth change, day colours while paused, setting the colours again) are carried over; the old panel's page for sound effects is not - it is a web page - none |
| S274 source readiness | 2026-12-25: tabs (`Ambient/AmbientPage.Tabs.cs`), light map (`AmbientMap*.cs`), day (`AmbientDayTab.cs`, `AmbientSundial.cs`), devices and effects (`AmbientDevicesTab.cs`, `AmbientEffects.cs`, `Thermals/LightEffectDialog.cs`; engine `devices/effect.rs`, `control/hardware.rs`), one writer (`AmbientOwner.cs`, `ScreenColours.cs`, `LightScreen.cs`), network lights (`control/network.rs`), Settings (`AmbientSettings.Lists.cs`, `AmbientShortcut.cs`, `AmbientSwitch.cs`), the page's shortcut (`AmbientEngine.cs`, `MainWindow.Routing.cs`) and Help are in source, with tests in `control/pages_tests.rs` and `AmbientVerification.*.cs`. The deferrals of AMB-23, AMB-29 and AMB-10's switch are in it |
| Ruling | On the light map a card with nothing in it is not shown: no list without lights, no numbers and commands without a selection - no empty places in Pathweft - none |
| Ruling | The source of S275 (import, noticing OpenRGB, change-over and back) comes before the live session of S273 - the session is held once, and can then use the imported map and try the change-over itself - a fault found with the real lights is corrected after S275's source instead of before it |
| S274 | VERIFIED 2026-12-25 through the build gates: engine 200 checks (13 of them new), no failures, and its release build; gated debug build of the app and the hardware service; lights 296, no failures (124 new, some against the engine in a process of its own with pretended lights); thermals 757, no failures. Rendered pictures looked at in three themes, at 1400 and 900, with five, twenty and no lights. Not verified, because no test may touch them: identifying and own effects on real lights, letting go of a real keyboard, G HUB, finding real USB lights, a search of a real network, and shortcuts pressed on a keyboard; all are part of S273. No consolidation needed: page and Settings share their rows, the map's rules are apart from its drawing, and who drives a light is decided in one file |
| Ruling | Any `openrgb.exe` on the PC counts as the other light program, and is looked for every 3 s, every second while waiting - it may drive the same lights whoever started it - up to 3 s with both, while OpenRGB still looks for its devices |
| Ruling | While OpenRGB runs the engine has let go of everything and has no pipe - Pathweft then talks to OpenRGB, so its page and tiles go on working - none |
| Ruling | The change-over is offered only where one start task of the old program is found, and it alone is switched off - without it there would be no way back - a program started by hand is closed by hand, and the switch then appears without the import |
| Ruling | The import runs after the old program has ended, and asks the lamps which of them is at which address - the old settings do not say it - one that is left over is known by the others; of several silent ones only the model is taken over, and the engine finds each when it answers - none |
| Ruling | The old program's choice of display and the lights' own effects are not taken over - the engine follows the main display, and the effects have another form - the effect of a light is chosen again |
| Ruling | An import replaces the engine's settings as a whole; when there are some already, a menu asks first - two maps cannot be joined - none |
| S275 source readiness | 2026-12-25: import (`import.rs`, `main.rs --import`), giving way (`life.rs`, `control.rs`), change-over and back (`Ambient/AmbientMove.cs`, `AmbientSwitch.cs`), the end of an engine that waits (`AmbientEngine.cs`) and Help are in source, with tests in `import_tests.rs`, `life_tests.rs` and `AmbientVerification.Move.cs` |
| S275 | VERIFIED 2026-12-25 through the gates: engine 205 checks (5 new), no failures, and its release build; gated debug build of the app and the hardware service; lights 308, no failures (12 new: import answers, change-over, each failing step, back, whole captions). A copy of real settings was imported, with the map equal and the originals unchanged. In a Windows Sandbox guest without lights, with the C runtime and .NET as Setup provides them: no bulb, no engine, no settings of it; with the setting on, `--prepare-update` and `--prepare-uninstall`, as Setup calls them, end the engine while it runs and while it waits for an `openrgb.exe`, its program can then be replaced, `--resume-agent` starts a new one, and after the removal nothing starts at sign-in and the folder can be deleted. Thermals (757 at S274) was not run again: no file it covers changed. Not verified: the change-over with the real light program, part of S273; a complete Setup, part of the release checks. No consolidation needed: the steps are in one file, the engine alone decides who may drive the lights |
| Main with 1.1.287 | Merged 2026-12-25 without conflicts (ff1d2b1c) and checked on a new gated debug build and hardware service: lights 308 and thermals 765, no failures |
| Ruling | The live session of S273 is held with the lights that are connected, three USB lights of different families - they need not wait for the others - the families not in it stay unverified on real lights until then |
| Tracked deferral | AMB-19 and AMB-23 on real lights of the families that were not in the live session, the network lights among them: S276, before the OpenRGB program, its start task and its fork are retired; checked there, once they are connected, by finding each and comparing its colours with the light map |
| S276 | ACTIVE 2026-12-26: merged into Pathweft's main line for 1.1.288 as one commit, with the engine's third-party notice; audited with everything since 1.1.274, then the release checks |
