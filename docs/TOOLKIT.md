# The rest of Lenovo Legion Toolkit (LN5, issues 62 and 264)

Authority for the KEY, OSD, GPU, MODE and MOVE requirements of stage S238. Origin: the owner's direction to bring Lenovo Legion Toolkit
into Pathweft (issue 62) and the workflow list in issue 264. Ported from the toolkit
(https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b); each new file names its source in its header.
What does not need a Lenovo laptop works on any PC. Everything new is off, or does nothing, until it is turned on or used.

## Requirements (spec 1.228, stage S238)

| ID | Requirement |
| --- | --- |
| KEY-01 | Special keys (K05). On a laptop whose firmware reports them (LENOVO_UTILITY_EVENT), the hardware service passes each key's number to Pathweft's helper. Settings, Laptop, Special keys has a switch, off by default. While it is on, a key does its usual job (Fn+R next refresh rate, Fn+PrtSc screen snip, Fn+F4 microphone, Fn+F8 airplane mode) or what is chosen for it: nothing, any of these actions, or an automation, for one press and for two presses within 500 ms; the page heads the two choices One press and Two presses. Add key waits for the next press and lists it by its known name or number. While Lenovo Hotkeys or Lenovo Legion Toolkit runs, Pathweft leaves the keys alone and the page names the program. Acceptance (scenario, fake service): one press, two presses, a key with only a two-press action, an unknown number, either program running, the switch off. |
| KEY-02 | Macros (K06), any PC. Settings, Actions has Macros: a switch, off by default, and the ten numpad digits. Each can have a recording of keys and, if chosen, mouse clicks and movement; steps can be deleted and their waits edited; repeat 1 to 10, keep or skip the waits, stop when another key is pressed. Recording ends with Esc, Stop, the lock screen or a disconnected session. A key pressed at the end of a recording is always released. Pressing the digit again, turning macros off, locking or closing Pathweft stops a playing macro and releases every key it holds. The digit itself does not reach the program. Play macro is also an automation step. Acceptance (scenario): recording and playing through fakes; no check sends real input. |
| KEY-03 | Microphone and speakers (K07, K08). Quick controls has tiles for both, on any PC: a click mutes or unmutes, the state follows Windows. On laptops with a light in those keys (the toolkit's list of series) the light follows, also when the sound is muted elsewhere. Acceptance (scenario, fake sound and firmware). |
| KEY-04 | Notices (M06). Settings, Notices, a switch, off by default: a small notice on screen for Caps Lock, Num Lock, Fn lock, microphone, camera, touchpad, airplane mode, keyboard light, power mode, power adapter (also a weak one), refresh rate and automations, each with its own switch; position (nine places), time (1 to 10 seconds) and display (the main one, the one with the pointer, all) for all of them. A notice never takes the focus or clicks, and replaces the earlier one. None over a full-screen program unless chosen. Acceptance (scenario): each kind once, the place on a second display at another scale, never activated. |
| OSD-01 | On-screen display (M04), any PC. Settings, Thermals, On-screen display, a switch, off by default: a bar or a panel over other windows with the chosen values. Clicks pass through it while its position is locked; unlocked, it can be dragged and keeps its place per display. Options: values and their order, bar or panel, text size, opacity, colours of the normal, warm and hot values with their limits, update every 0.5 to 5 seconds, only while a game runs (AUTO-05), and a shortcut that shows or hides it. It never takes the focus, is not in Alt+Tab and stops updating while the display is off. Automation steps: show, hide. Acceptance (scenario): the window styles, no activation, a moved or removed display, all values missing. |
| OSD-02 | Values (M02). CPU: usage, temperature, power, clock (also of performance and efficiency cores), voltage. Graphics: usage, temperature, power, clock, memory usage and temperature, and which card when there are several. Memory usage and temperature, drive temperatures, mainboard temperature, laptop and cooler fans, network rates. One dropdown sets Celsius or Fahrenheit for the display and the taskbar readout. A value the PC does not give is not offered. |
| OSD-03 | Frames per second (M04). FPS, the 1% low and the frame time of the program in front, from Windows' own present events, read by the hardware service only while the display shows one of them. The service gets the process number and returns three numbers; it names no program in its log. Stopping the display, the helper or the service ends the trace session, and a session left by a crash is ended at the next start. Acceptance: the arithmetic with recorded times; start, stop and a leftover session through a fake; a real session only in a Sandbox guest. |
| OSD-04 | Dashboard (M03). Quick controls and the Performance cards are Pathweft's dashboard. The Performance cards can be hidden and reordered from their right-click menu, with Reset; the choice is kept. |
| GPU-01 | Graphics card (G03). In Performance, the graphics page of an NVIDIA card in a laptop shows whether the card is on, off or active, its performance state, and the programs that use it, and whether a display is connected to it. Reading never wakes a card that is off. |
| GPU-02 | Stop using it (G04). Two buttons, only in Hybrid mode and with no display on the card. Close programs lists them, asks, and asks each to close; one that stays open is named and is ended only after a second question. Restart card asks first, restarts the device once through the administrator session and reports the result. Never offered while a display depends on the card. |
| GPU-03 | Keep it awake (G05). A switch, off by default: keeps the card on while the PC is on mains power (or also on battery, chosen), with the lowest or highest performance state or none. It ends with the switch, on battery and when Pathweft closes, and the card's automatic state returns. |
| GPU-04 | Graphics choice per program (G03). The list of GPU-01 has Windows' own preference per program: let Windows decide, power saving, high performance. |
| GPU-05 | Integrated only (G02). After a change to Integrated only the service checks that the card has left and tells the firmware again if it has not, by the interface the laptop has, at most three times; the result is shown. |
| MODE-01 | Balance with games (P07). On laptops with the AI mode: a switch, off by default. In Balance on mains power, while a game runs, the service sets the sub-mode the firmware lists for that game, else the first; it goes back when the game ends, the mode or the power source changes, or the switch goes off. |
| MODE-02 | Presets (P11, P13, P18). A Custom preset can start from the values of Quiet, Balance or Performance where the firmware lists them, and its fan table can go back to the default by itself. A fan table keeps the minimum of its platform, also the zeros of older laptops when the toolkit's own rule names the platform. Values outside the firmware's range, and the toolkit's alternative graphics power field, are named at import and not applied. |
| MODE-03 | Refresh rate (D03, D04). Windows' dynamic refresh rate is offered beside the fixed rates where the built-in display supports it, in Settings, the tile and the automation step. Rates can be left out of the tile and of Fn+R; at least one stays. However many rates a display has, their switches wrap under their label and stay inside the page. |
| MODE-04 | Brightness (D10). A display brightness slider in Quick controls where the display takes it, and a switch, off by default, that keeps one brightness for all power plans and for mains and battery. |
| MOVE-01 | Lenovo's own programs (U06). Settings, Laptop shows Vantage, Legion Zone, Legion Space and Lenovo Hotkeys, each installed ones only, with its state. Turn off lists what will be stopped (services, tasks, start entries), asks, and notes the earlier state of each; Turn on restores exactly that. It runs through the administrator session. A part that did not change is named. Nothing is uninstalled. |
| MOVE-02 | Take over the toolkit's settings (X03). Settings, Laptop, Import from Lenovo Legion Toolkit lists what was found: automations, macros, special keys, Custom presets, keyboard lights, display values, notices, hidden updates, left-out refresh rates. The chosen parts are copied, switched off where they can act by themselves; what has no counterpart is listed by name. The toolkit's files are only read. |
| MOVE-03 | Backup. Settings has Back up and Restore: the chosen groups of Pathweft's settings in one file, without passwords, tokens or keys. Restore lists the groups in the file, asks, and keeps the earlier settings beside it. |
| MOVE-04 | Command line (X01, X02). A switch, off by default, in Settings, Automation. `Pathweft.exe --laptop list`, `get <name>`, `set <name> <value>`, the same three under `--lights` (AMB-63), `--automation list` and `--automation run <name>` answer on the console and by exit code, for the signed-in user only, through the paths of the page. The names are those of get_laptop and get_lights; an agent is not told private values of the lights, the console is. The page has a table of the toolkit's commands and Pathweft's. |
| MOVE-05 | Every row of issue 264 has a state in the table below: in Pathweft, planned with its stage, or not included with the reason. Only then may a text say what Pathweft replaces, and it names what is not included. |
| TK-01 | Safety. Only the hardware service talks to the firmware, one change at a time. Checks use fakes: no real firmware, input, sound, service, task, driver, registry policy or display change, and no trace session on the host. The laptop's model, serial number and the names of programs never enter logs, MCP answers or the diagnostics ZIP. |

## The table of the toolkit's other parts

| Rows | State |
| --- | --- |
| K05 special keys, K06 macros, K07 and K08 microphone and speakers | In Pathweft: Settings, Laptop, Special keys; Settings, Actions, Macros; Quick controls (KEY-01..03) |
| M02 sensor values, M03 dashboard, M04 on-screen display, M06 notices | In Pathweft: Settings, Thermals, On-screen display; Quick controls and the Performance cards; Settings, Notices (OSD-01..04, KEY-04) |
| G02 to G05 graphics card | In Pathweft: Performance, the graphics page; Settings, Laptop (GPU-01..05) |
| P07, P11, P13, P18 Balance with games and presets | In Pathweft: Settings, Laptop (MODE-01, MODE-02) |
| D03, D04, D10 refresh rate and brightness | In Pathweft: Settings, Laptop and Quick controls (MODE-03, MODE-04) |
| U06 Lenovo's own programs | In Pathweft: Settings, Laptop, Lenovo's programs (MOVE-01) |
| A03 combined events | In Pathweft: all or any of the events. Not included: groups inside groups; two automations with the same steps do the same |
| A04 game detection | In Pathweft: Windows' list of games, Game Mode, own lists of programs. Not included: every program on the discrete card counts as a game |
| T02, E01 | In Pathweft: power mode, preset, graphics mode, full fan speed, Balance with games. ITS mode belongs to P08 |
| E03 | In Pathweft: the locks and Play a macro. Not included: a step that turns all macros on or off |
| E04 | In Pathweft: the graphics mode. Not included: closing programs on the card and restarting it from an automation; both ask first (GPU-02). Overclocking is in Performance, GPU (TUNE-04), not a step |
| E10 | In Pathweft: show and hide the on-screen display. Not included: sensor reading on or off (it runs only while something shows it), locking the position |
| E12 | In Pathweft: Run a program, wait, only when it is not running, `{output}` in a notice. Not included: the toolkit's LLT_ environment values; a script asks `Pathweft.exe --laptop get` |
| E13 | Not included: the toolkit's own window |
| M05, U01 to U05 | In Pathweft since 1.1.265 to 1.1.267 (docs/LENOVO.md) |
| X01, X02 command line | In Pathweft: Settings, Automation, Command line (MOVE-04). HDR, resolution, microphone and speakers go through an automation |
| X03 settings | In Pathweft: Settings, Laptop, Lenovo Legion Toolkit takes them over; Settings, Data and reset, Settings backup (MOVE-02, MOVE-03) |
| X04 start-up, tray, window, diagnostics, reset | In Pathweft: Settings, General and Services; the diagnostics ZIP. Minimise-to-tray of the toolkit's own window has no counterpart: Pathweft's helper stays without a window |
| X05 language, theme, accent, background | In Pathweft: Settings, Appearance. Languages other than English and the toolkit's window backgrounds: not included |
| X06 update channel and frequency | In Pathweft: Help and Settings; one release channel |
| X07 extensions | Not included: Pathweft loads no foreign code; Run a program and the command line cover scripts |
| X08 launch arguments, script console | Not included: tools for the toolkit's own development |
| X09 About and Donate | Not included: the toolkit's own pages. Its authors are named in the acknowledgements |
| P01 to P05, P10, P12, P15 modes, presets and fan table | In Pathweft since 1.1.259: Settings, Laptop (LN-01 to LN-04) |
| P09, P14, P16, P17 presets that keep their identity, say what took effect, wait for another program and import with its gaps named | In Pathweft since 1.1.261 (LN-03, audit issues 258 to 263) |
| K01, K03, K04, G01, D01, L08 to L10, B01, B02, B08 to B10 switches | In Pathweft since 1.1.259 (LN-05) |
| K02 Fn lock released while a key is held | In Pathweft since 1.1.261 (LN-13) |
| D02, D05 refresh rate, turn off displays | In Pathweft since 1.1.259 (LN-07) |
| D06 to D09, E05 HDR, colour management, resolution, scaling | In Pathweft since 1.1.263 as steps of an automation, which Quick controls can show as a tile (AUTO-03, AUTO-07). No page of their own: Windows has it |
| L01, L02, L04 keyboards | In Pathweft since 1.1.259 (LN-06) |
| L03, L05 to L07, E07 four-zone presets, per-key effects, Dynamic Lighting, profile files | In Pathweft since 1.1.264 (LN-12, LN-14 to LN-17), checked with fakes only; one-zone Spectrum keyboards (L06) not checked at all |
| B04 to B07 battery | In Pathweft: the basic values since 1.1.259, temperature, power, capacity, health, cycles, dates and time on battery since 1.1.267 |
| M01 readings | In Pathweft: Performance and Thermals; not the same set of sensors |
| A01, A02 quick actions and automations | In Pathweft since 1.1.263 (AUTO-01, AUTO-04, AUTO-06, AUTO-07) |
| T01, T03 to T10 events | In Pathweft since 1.1.263 (AUTO-02) |
| E02, E06, E08, E09 device switches, lights, sound, Wi-Fi and airplane mode | In Pathweft since 1.1.263 (AUTO-03) |
| E11 wait, another automation, a notice | In Pathweft since 1.1.263 (AUTO-03, AUTO-04) |
| P06, P20 Windows power plans, graphics overclocking | In Pathweft since 1.1.270: Performance, CPU and GPU, and Settings, Laptop (docs/TUNING.md) |
| P19 processor tuning | Windows' own processor settings since 1.1.270 (TUNE-03); AMD processors: planned, S245 |
| B12 boot logo | Not included unless the owner asks |
| P08, B03, B11 | Not included: machines without the gaming interface |

## Interfaces between the parts

- Service requests (named pipe, as laptop_status): `laptop_keys` (waits up to 10 s, returns the numbers since a sequence), `laptop_key_light` {key, on}, `frames_start` {pid}, `frames` (fps, low, ms), `frames_stop`, `laptop_ai` {on, game}.
- `ScreenNotice.Show(kind, title, text)` in Notices/ScreenNotice.cs is the only way to show a notice of KEY-04; the parts call it with the kind's id.
- `MacroStore`, `SpecialKeyStore` and `OsdSettings` read and write their own file in the profile, whole and atomically, and keep a damaged file beside the new one; MOVE-02 and MOVE-03 use only these.
- New automation steps: `macro.play`, `osd.show`, `osd.hide`, `display.rate` with the value `dynamic`.

## Rulings

- Ruling: macros play in the helper only, and only while the Macros switch is on, also for Play a macro of an automation - only there can the digit, the lock screen, the switch and closing Pathweft stop them - an automation with that step needs the switch on.
- Ruling: a macro ends when a window of an administrator's program or the lock screen comes to the front, and a key it holds is released once Windows takes input from Pathweft again - Windows drops such input without an error - the rest of that macro is not played.
- Ruling: the notices for Fn lock, camera, touchpad, airplane mode and keyboard light follow the Notices switch alone - they need the laptop's key reports, not the Special keys switch - while Lenovo Hotkeys or Lenovo Legion Toolkit runs, it shows its own.
- Ruling: a notice is a nearly opaque panel without blur - only a layered window lets clicks through, and Windows gives those no glass.
- Ruling: a settings backup leaves out the services' own settings (cooler, laptop presets, lights, network, downloads) and what belongs to this PC (Windows integration, window size, recent folders) - the services keep them under an administrator's folder - a second PC needs those set again.
- Ruling: macros are a group of their own in a backup, not ticked at first - a recording can hold a typed password - someone who wants them ticks one box.
- Ruling: an import turns the switches for macros and special keys off, and adds no digit or key that already has a choice - nothing new acts by itself and nothing of the owner's is replaced - he turns one switch on again.
- Ruling: an automation never closes the programs on the graphics card or restarts it - both can lose work or a display, and nobody is there to answer - someone who had that step presses the button.
- Ruling: a program on the discrete card is no sign of a game - browsers and editors use it too, and asking the card every few seconds costs power - a game Windows does not know goes into the automation's own list.
- Ruling: the notices and macros are for any PC and off at first - they need no Lenovo part - a Lenovo owner coming from the toolkit has to turn them on.
- Ruling: Close programs asks each program to close before anything is ended; the toolkit ends them at once - unsaved work is the user's - it takes one more click.
- Ruling: frames are measured in the service, not in the helper - Windows gives present events to administrators only - without the service the display has no FPS.
- Ruling: extensions and the script console are left out - they load foreign code into the program - a script uses the command line.
- Ruling: the toolkit's per-kind position and time of a notice become one position and time for all - one row instead of forty - someone with different places loses that.

## Review Focus

- A macro is playing when the screen locks, the helper restarts or an administrator window has the focus: no key stays pressed.
- The on-screen display while a display is unplugged, the scale changes, or a game changes the resolution.
- The card goes off between the reading and the click on Close programs or Restart card.
- Turn off for Lenovo's programs is interrupted half way, or Lenovo updates its program in between: Turn on restores what was noted.
- The import meets a file of a newer or damaged toolkit.
