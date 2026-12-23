# Lenovo laptop controls (issue 62)

Authority for the LN stages. Owner direction (2026-12-15): "Following on the THRM integration, we should consider
pushing/integrating/importing as well "Lenovo Legion Toolkit" since it has a lot of redundancies and bloat features."
The goal is the one in [THERMALS.md](THERMALS.md): a single manager instead of another resident tool with its own
polling. Each stage's requirements are written here before it starts; THERM-24 (the laptop fans following the
cooler) is the first Lenovo control and lives in THERMALS.md.

## Rules

- The firmware side lives in Pathweft's hardware service (LocalSystem): the firmware's WMI interface in root\WMI
  (LENOVO_GAMEZONE_DATA, LENOVO_OTHER_METHOD, LENOVO_FAN_METHOD, LENOVO_FAN_TABLE_DATA and the classes each stage
  names). Pathweft asks the service through its pipe; nothing elevated runs in Pathweft's window.
- Every control is off until turned on, and a machine without the interface shows none of them.
- While Lenovo Legion Toolkit runs, Pathweft leaves the controls the toolkit owns alone and says so, as with THRM,
  except where a requirement says otherwise (THERM-24 writes the fan table again after the toolkit does).
- The toolkit's code may be ported directly where it helps (rewritten for the service and wired into Pathweft's
  tooling). Ported files keep the toolkit's copyright and license notice; a component may carry its own license.
- Tests use a fake firmware (the service's console mode, `--laptop-fake`); no test calls a Set method on real firmware.
- Public text says "Lenovo laptops", never a model.

## Stages

| Stage | Scope |
| --- | --- |
| LN1 | Power modes and the Custom preset: read and set Quiet, Balance, Performance and Custom (SmartFanMode); the Custom preset (CPU long and short power limits, cross-loading limit, time window and temperature limit, GPU power boost, TGP, temperature limit and TPP offset, dynamic boost, fan table and full speed) with an import of the toolkit's saved preset; mode changes on AC and battery; the Fn+Q mode key; Windows' power mode following the laptop's. |
| LN2 | Device switches: battery conservation and rapid charge, always-on USB, Fn and Windows key locks, touchpad lock, keyboard backlight (white, four-zone and per-key RGB), power button light, display overdrive and refresh rate, hybrid graphics, instant boot. |
| LN3 | Automation: the toolkit's actions (turn off displays, mode changes on events such as AC, display or game start) and game detection, as Pathweft actions. |
| LN4 | Lenovo driver and BIOS updates for the machine in Maintenance, Packages, with the same review as the other package managers. |
| LN5 | Retirement: a parity checklist against the toolkit; retiring it (and Lenovo's other resident helpers) is the owner's call once the list is complete. |

## Completion rule (binding, 2026-12-22)

Owner, on 2026-12-22, when the next stage was announced: "does it means you have finished with Lenovo Legion Toolkit
and I should disable that program?". The same day he asked the auditor to compare the two feature by feature and to
keep Pathweft from ignoring what is missing (request passed on by the auditor).

- The audit compares the toolkit at ab16eb1b with v1.1.260, one item per workflow (not per class or file), and is
  tracked under issue 62. Until it is filed, the parity checklist below is a draft: it missed at least one workflow
  (Fn lock released while a modifier is held, now LN-13).
- Every audited workflow ends in exactly one state: **shipped** (release and evidence), **open** (a named requirement,
  issue or stage), or **excluded** (with the reason and who decided). An exclusion is not a match and is never counted
  as one; a workflow checked only against the fake firmware says so.
- Issue 62 and LN5 stay open, and no text, release note or reply calls Pathweft a replacement for the toolkit or
  suggests retiring it, while any workflow has no state or any required one is open.
- Until then an answer about disabling the toolkit names what would be lost, item by item.
- The audit's reference goes into the brief of S232 and of every later Lenovo stage.

## Requirements (spec 1.220, stage S230)

Owner (2026-12-21): "go ahead with the next deliverable". Ported from Lenovo Legion Toolkit
(https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit, ab16eb1b, the maintained continuation of
https://github.com/BartoszCichecki/LenovoLegionToolkit): Features, Controllers/GodMode, Controllers/RGBKeyboard and
SpectrumKeyboard, System/Management, System/Drivers, Utils/Compatibility.

| ID | Requirement |
| --- | --- |
| LN-01 | Detection. The hardware service finds the laptop's gaming interface (LENOVO_GAMEZONE_DATA), the capability rows (LENOVO_CAPABILITY_DATA_00, 01 and LENOVO_DISCRETE_DATA, or the feature flags on older firmware), Lenovo's energy driver (\\.\EnergyDrv) and the keyboard's lighting device (HID vendor 048D). Each control is offered only when its own interface answers a read. A PC without the gaming interface gets no Laptop tab, tiles or MCP data, and the service makes no further calls there. |
| LN-02 | Power modes. Quiet, Balance, Performance, Extreme (where supported) and Custom are shown with the current one and set with one click. The toolkit's firmware workarounds apply (Quiet to Performance through Balance on J2CN firmware; leaving Custom through an intermediate mode on K1CN). Performance, Extreme and Custom are refused on battery with the reason, unless Allow on battery is on (off by default). The state shown is read back after the change. A change made with Fn+Q shows at once (the firmware's event). |
| LN-03 | Custom presets. The CPU limits (long, short, peak, cross loading, time window, temperature, APU sPPT), the GPU limits (power boost, configurable TGP, temperature limit, total power offset, dynamic boost), the fan table and full speed, each offered only when the firmware lists it, each within the firmware's own range and steps (a value outside is moved to the nearest allowed one; Pathweft never extends the range). Several named presets: add, rename, duplicate, delete, choose. Apply writes the chosen preset when the laptop is in Custom mode; outside it the preset is kept and written on entering Custom when Keep my preset applied is on. That switch (off by default) also writes it at service start, on resume and when Fn+Q enters Custom. Values the firmware refuses are named; the others are still applied. Import from Lenovo Legion Toolkit reads the toolkit's saved presets and adds them. While the laptop fans follow the cooler (THERM-24), the preset's fan table becomes the table restored when following ends, and following keeps the live one. |
| LN-04 | Mode by power source, and Windows' power mode. A switch (off by default) with two dropdowns: on the power adapter, and on battery (a mode, or No change). It acts when the source changes, and at service start or resume when the source changed meanwhile; it does not undo a mode chosen by hand while the source stays the same. A low-wattage adapter counts as neither. A second switch (off by default) sets Windows' power mode with the laptop's: best power efficiency, balanced or best performance, chosen per laptop mode (default: Quiet efficiency, Balance balanced, the others performance); battery saver is left alone. |
| LN-05 | Device switches, one row each, only those the laptop has: battery charging (Conservation, Normal, Rapid), night charging, always-on USB (Off, On while asleep, Always on), instant boot (Off, power adapter, USB-C, both), flip to start, Fn lock, Windows key lock, touchpad lock, display overdrive, graphics mode (Hybrid, Integrated only, Automatic, Discrete), Custom in the Fn+Q cycle, lid logo light, port lights, power button light brightness (1 to 4). A change that needs a restart says so and offers Restart now or Later (PromptDialog.Choose); Pathweft never restarts by itself. |
| LN-06 | Keyboard backlight. White: its levels. Four-zone: Off or an effect (Static, Breathing, Wave left, Wave right, Smooth) with speed, brightness and four colours (ColourPickerDialog). Per-key: brightness 0 to 9, the active profile 1 to 6, the logo, and Reset this profile (asked first). The per-key effects editor is LN-12. |
| LN-07 | Display actions, in Pathweft's own process: the built-in display's refresh rate (the rates Windows lists for its current resolution) and Turn off displays (any PC). |
| LN-08 | Laptop page. Settings has a Laptop page after Thermals (owner, 2026-12-22, on the controls as a tab of Thermals: "are you sure this belongs under Thermals?", "Those are settings in the end"), listed only when LN-01 finds the interface, in one column of headed sections as the other pages: Power mode, Custom mode (preset dropdown, sliders with values, fan table editor, Apply), Power source, Battery, Keyboard, Display and graphics, Lights. Only while shown, it reads the mode and the power source every 2 seconds and the rest every 10 seconds or after a change. While Lenovo Legion Toolkit or Lenovo Vantage runs, a chip names it; mode changes and switches made by hand still work, while the automatic parts (LN-03 Keep my preset applied, LN-04) and Apply wait and say so, because the toolkit writes its own preset on the same events. |
| LN-09 | Quick controls tiles (QUICK-01): Power mode (chevron: the modes), Custom preset (chevron: the presets), Battery charging, Graphics mode, Overdrive, Fn lock, Windows key, Touchpad, Keyboard backlight, Refresh rate, Turn off displays. Each uses the same paths as the tab, appears only when supported, and new tiles are added at the end of a saved layout. |
| LN-10 | MCP: get_laptop (mode, switches, preset values, limits) and set_laptop (mode, one switch, or a preset by name) through the existing review window. No serial number, model or machine type in the answers, the service log or the diagnostics ZIP. |
| LN-11 | Safety. Only the hardware service writes to the firmware, one change at a time on its own thread, each logged by name and result. Nothing is written until the owner clicks or turns an automatic part on. Tests and verification use the fake firmware only (`--laptop-host-fake`), which records each WMI call, driver code and HID report; a console instance without it reports no laptop. |

Stage S231 adds (toolkit: Controllers/SmartFnLockController.cs):

| ID | Requirement |
| --- | --- |
| LN-13 | Fn lock released while a modifier is held. Under Fn lock in Settings, Laptop, a dropdown Release while held (Off by default; Ctrl; Shift; Alt; and their combinations), shown only where Fn lock is supported. While Fn lock is on and a chosen key has been held for 180 ms, Fn lock goes off, so that key works with F1 to F12; releasing it puts Fn lock back within 150 ms. A shorter press changes nothing. Pathweft's helper listens on the key hook it already has and the hardware service writes; Fn lock comes back on by itself when the helper stops, crashes or loses the release (sleep, lock screen, an elevated prompt), and one turned off by hand meanwhile stays off. The choice is a setting of the helper (thermals.txt, `fnhold`), read without the service. It waits while Lenovo Legion Toolkit or Vantage runs (LN-08), and the held changes are not logged one by one. Acceptance (thermals scenario, fake firmware, keys fed to the handler and never sent to Windows): a 100 ms press writes nothing; a held key writes off, then on at release; a helper that goes silent gets it back on; Fn lock off writes nothing; the toolkit running writes nothing. |

Stage S236 adds the lighting (toolkit: Controllers/SpectrumKeyboardBacklightController.cs, RGBKeyboardBacklightController.cs and
LampArrayController.cs, Utils/LampEffects, Controls/KeyboardBacklight, Pages/LampArrayRGBKeyboardPage):

| ID | Requirement |
| --- | --- |
| LN-12 | Per-key effects. Settings, Laptop, Keyboard has Edit effects on a per-key keyboard; it opens the Keyboard lights window: the six profiles, the backlight level, the keyboard drawn with its keys and the laptop's other lights in their live colours, and the profile's effects as a list. Keys are chosen by click, Ctrl-click, a dragged rectangle, All and None. Add effect, Edit, Delete and order; an effect has its type (Always, Spiral rainbow, Rainbow wave, Colour change, Colour wave, Colour pulse, Smooth, Raining, Ripples, Lightning, Audio bounce, Audio ripple, Screen colours, Chase, Breathing, Wave), and, where the type has them, speed, direction, and one, several or random colours. The types a keyboard does not have are not offered (the toolkit's lists for one-zone, 24-zone and newer keyboards). A key belongs to one effect: a later one takes it from an earlier one; the audio and screen effects take the whole keyboard. Every change is written to the profile at once and read back; what the keyboard did not take is said. The drawing follows the detected layout (ANSI, ISO, JIS, 24 zones, one zone, with front, side, rear and logo lights where reported) and can be switched by hand between the three key layouts. Import and Export use the toolkit's profile files both ways, and Reset this profile stays. Acceptance (scenario `lights`, as for LN-14 to LN-16; fake keyboard): the bytes written equal the toolkit's for each type, layout and colour mode; reading back gives the same effects; a file exported by the toolkit is imported and exported again with the same content; a profile that does not fit the keyboard's 960 bytes is refused with the reason and nothing is written. Reset this profile is in this window only. |
| LN-14 | Screen colours (the toolkit's Aurora). While the active profile has the Screen colours effect, the keys show the colours of the main display above them, about 16 times a second. Pathweft's helper reads the screen, only while such an effect is active, the display is on and the session is unlocked, and passes nothing but one colour per key position to the hardware service; no picture is stored or sent anywhere. Stronger colours (off; four values with the toolkit's defaults and Restore defaults) saturates them. The keyboard gets its own effect back when the profile changes, the helper stops or falls silent for 2 seconds, and the feature costs nothing when no profile uses it. Acceptance (fake screen, fake keyboard): each key gets the colour of its place, the start and stop reports are the toolkit's, silence ends it. |
| LN-15 | Four-zone presets. A four-zone keyboard has Off and four presets, each with its effect, speed, brightness and colours; choosing one applies it, editing changes the chosen one, and Same colour copies the first zone's colour to the other three. The setting kept by 1.1.259 to 1.1.263 becomes preset 1 and stays lit as it was. Quick controls' Keyboard backlight tile lists them, a click on it goes to the next one, and they come back after sleep and at service start. Import reads the toolkit's saved presets. |
| LN-16 | Lights that support Windows' Dynamic Lighting (HID LampArray): laptops whose keyboard and ambient lights use it, and any other keyboard, mouse or light bar with it, on any PC. Settings has a Lights page, listed only when such a device is found. Off until turned on per device: Pathweft then sets the lights, and turning it off or stopping the service gives the device back to its own effect. Brightness, speed, smooth changes between effects, and per light or group of lights one of eleven effects: Static, Breathing, Wave, Rainbow, Rainbow wave, Spiral rainbow, Meteor, Ripple, Sparkle, Gradient, Screen colours, with colours and direction where they have them (the toolkit's Custom colours is omitted as a separate type because each light or group already has its own Static row, and is imported as Static per colour). The lights are drawn where the device says they are and are chosen as in LN-12. Import and Export of the whole setting. While Windows' own Dynamic Lighting is on, the page says that it sets the same lights. The service writes at most 30 times a second, only while an effect moves or something changed. Acceptance (fake device): attributes and positions are read by the HID standard's reports, updates carry the colours the toolkit's formulas give, autonomous mode is left on start and given back at the end, a device unplugged and plugged in goes on. |
| LN-17 | Automations: the Keyboard backlight step also takes a four-zone preset, Next preset and a level or profile as before, and a new step loads a keyboard light profile file into the active or a chosen profile. The import from Lenovo Legion Toolkit (AUTO-09) maps the steps it named as without counterpart: RGB keyboard preset and Spectrum profile file. |
| LN-18 | The map of a light device explains itself (owner, 2026-12-23: "what is this image supposed to represent?"): the heading is the product's own name, also behind Windows' virtual HID driver; all lights have one size, inside the device's outline; a line says how many are chosen and how. (S241) |

## Requirements of S237 - updates and information (rows U01 to U05, B05 to B07 and M05 of issue 264)

Ported from the toolkit at ab16eb1b: Lib/PackageDownloader (both catalogues, the detection rules), Lib/Utils/Warranty,
Lib/System/Battery.cs, Lib/Integrations/HWiNFOIntegration.cs and the WPF pages Packages, Battery and Device information.

| ID | Requirement |
| --- | --- |
| LN-19 | Lenovo's updates (U01). On a Lenovo PC, Maintenance, Windows Update has a further source, Lenovo. It lists drivers, software and firmware for the machine type and Windows version from Lenovo's update catalogue (download.lenovo.com) or, chosen in a dropdown, from Lenovo's support site (pcsupport.lenovo.com). Nothing is asked before the source is opened; only the machine type and the Windows version are sent. A machine that is not in the catalogue, no connection and an unreadable answer are three different messages. One unreadable package does not lose the list; the number left out is named. |
| LN-20 | What applies (U01). A package of the update catalogue is Update, Installed or not applicable, or Can't tell, from its own rules: Windows, processor, installed driver version and date, device present, registry, BIOS level, and And, Or and Not. An unknown rule makes the result Can't tell, never Update. The support site gives no rules: its packages show the version only. |
| LN-21 | The list (U02). Tabs Updates, All packages and Hidden with their counts; search over title, description, category and file name; order by name, category or date; Hide and Unhide per package, kept in Pathweft's settings by package and version source. Rows are those of Windows Update: title, version, date, size, category, restart, Read me. |
| LN-22 | Download, then install (U03). Download saves to the chosen folder (the Downloads folder at first) with progress and Stop; a stopped or failed download leaves no file. The file is kept only when its SHA-256 matches the catalogue's or Lenovo's .sha256 file. Installing is a second click on a downloaded package: Pathweft checks the hash again and Lenovo's or the maker's valid signature, says what will start and whether a restart follows, then starts the installer. A BIOS or firmware package has its own question: power adapter connected, nothing else running, no interruption; it is refused on battery. Pathweft never installs, flashes or restarts by itself, and never several packages in one go. |
| LN-23 | Battery (B05 to B07), on any laptop: charge, charging or discharging in watts with the lowest and highest since the last change of direction, temperature where Lenovo's driver gives it, time left, low battery; design, full and present capacity, health, cycles, manufacture and first use dates; on battery since, from Windows' log, with a switch that counts from the last start only. A value the battery does not report is left out. Several batteries are listed one by one. Shown in Performance as its own card; no battery, no card. |
| LN-24 | About this laptop (U04, U05), in Settings, Laptop: maker, model, machine type, serial number (hidden until Show is pressed), BIOS version and date, and what the firmware supports. Warranty is a separate button: it says that the serial number is sent to Lenovo, then shows start, end and state, kept until Refresh, with Open support page. These values stay on this page: never in MCP answers, logs, the diagnostics ZIP or public evidence. |
| LN-25 | Sensors for HWiNFO (M05): a switch, off by default, beside the one for RTSS. While it is on and HWiNFO64 is installed, the fan speeds and the battery temperature are written once a second to HWiNFO's custom sensors in the signed-in user's registry, under Pathweft's own name. Switching off, closing Pathweft and the next start after a crash remove exactly that key. |

Rulings:
- Ruling: Lenovo's external detection programs are not downloaded or run; such a package shows Can't tell - the toolkit runs a downloaded program only to fill a list - some packages lack a definite state.
- Ruling: every catalogue, read-me and download address must be HTTPS on lenovo.com or a subdomain, redirects included; the XML is read without external entities - a changed catalogue must not start another download - a package hosted elsewhere is left out and counted.
- Ruling: without a checksum there is no download (the toolkit refuses too), and the browser link is offered instead - an unverified driver is not worth the risk - a few old packages need the browser.
- Ruling: a package whose dependencies element is missing is Can't tell (the toolkit: no update) - missing data is not an answer - a few more rows in All packages.
- Ruling: the China-only warranty service is used only for the models sold there (the toolkit's list), whatever Windows' language - otherwise the lookup finds nothing.
- Ruling: a driver list Windows does not give, or a version that cannot be compared, makes a rule Can't tell - the toolkit says no update - an update would be hidden without a word.
- Ruling: an empty list from the update catalogue, or from the support site without a product, means the machine type is not known there - both servers answer 200, not 404 - a known type without packages gets the same message.
- Ruling: a BIOS version is read after the four-character prefix, and a level with a wildcard after letters (N32ETA1*) is Can't tell - a ThinkPad's prefix has digits of its own - those BIOS packages have no definite state.
- Ruling: a package of the support site that is not a program is downloaded and its folder opened - only a signed program is started - archives are unpacked by hand.

Review focus: a machine type the catalogue does not know; the connection lost in the middle of a download; a package listed twice under both catalogues; a PC with two batteries or none; a value that Windows reports as unknown (-1 or 0x80000000).

Checks: maintenance-packages (fake catalogue server with made-up machine types, tampered file, redirect to another host, stopped download, unsigned file, BIOS on battery), thermals (fake batteries, fake registry root for HWiNFO, fake warranty server). No check reaches Lenovo's servers, starts an installer or writes under HWiNFO's real key.

Deferred, named and required (the rows of issue 264 per stage are in [AUTOMATION.md](AUTOMATION.md)): macros, the on-screen display and LN5 parity, S238.

### Interface between the service and Pathweft

All through the service's pipe (protocol v1). `laptop_status` {fresh?: bool} answers from the last read (at most 1 second
old) or reads again:

`{ok, supported, modes:["quiet",...], mode, source:"adapter|low_wattage|battery", tools:["Lenovo Legion Toolkit"],
features:[{id, state, states:[...], restart}], limits:[{id, value, min, max, step, steps:[...], default}],
fans:[{id, levels:[10 rpm], points:[10 °C]}], fan_table:[10], fan_minimum:[10], full_speed, keyboard:{kind:"white|zones|keys", ...},
config:{allow_on_battery, keep_preset, source_rule, adapter_mode, battery_mode, windows_mode, windows:{quiet:"efficiency",...},
active, presets:[{id, name, values:{limit id: value}, fan_table, full_speed, revision}]}, preset_state, preset_failed, preset_unverified, last_error}`.

`laptop_set` takes one of `mode`, `feature` with `value`, `keyboard` (object), or any of the config switches, and answers
`{ok, outcome:"applied|saved|waiting|refused|failed", message, status}`. `laptop_preset` takes `action`
(save, delete, choose, apply, import) with `preset`, `id`, `revision`, `write` or `text`. `laptop_hold` takes `{down: bool}` from the helper for LN-13.

Lighting (S236). An effect is `{type, speed:0..3, direction:"none|up|down|left|right", turn:"none|clockwise|counterclockwise",
colours:["RRGGBB"], random, boost, keys:[code]}`; `type` is one of always, spiral_rainbow, rainbow_wave, colour_change, colour_wave,
colour_pulse, smooth, raining, ripples, lightning, audio_bounce, audio_ripple, screen, chase, breathing, wave.

- `laptop_lights {get:"map"}`: `{ok, layout:"full|full_alternative|front|keyboard|zones24|zone1", keys:"ansi|iso|jis", grid:[[code per column] per row], extra:[code], types:[...]}`.
- `laptop_lights {get:"profile", profile:1..6}`: `{ok, profile, effects:[...], revision}`; `laptop_lights {get:"state"}`: `{ok, colours:[[code, rgb], ...]}`; `laptop_lights {get:"active"}`: `{ok, profile, brightness}`, read now.
- `laptop_set {keyboard:{write_profile:{profile, effects:[...], revision}}}`: refused when `revision` is not the profile's current one (null: no check).
- `laptop_status` keyboard kind `keys` adds `screen:"off|waiting|running"`; kind `zones` is `{kind, active:0..4, presets:[{effect, speed, brightness, colours}] (four), zones: the active one or null}`,
  and `laptop_set {keyboard:{...}}` takes `preset:0..4`, `next:true`, `same_colour:true`, `on:true` (the last one used, when off), `import:"text of rgb_keyboard.json"`; effect, speed, brightness and colours edit the active preset, or the last one used when off.
- `laptop_battery {}`: `{ok, batteries:[{temperature_c, manufactured, first_used}]}` from Lenovo's energy driver, at most 10 seconds old (LN-23).
- `lights_screen {columns, rows, colours:"base64 RGB, row by row"}` from the helper, answered `{ok, wanted:{columns, rows, boost}|null}`; sent with no colours it only asks what is wanted.
- `lamps_status {}`: `{ok, devices:[{id, name, kind:"keyboard|mouse|game_controller|peripheral|scene|notification|chassis|wearable|furniture|art|other", lamps, on, connected, error}], brightness:0..100, speed:10..500, smooth}`.
- `lamps_get {id, get:"map"|"effects"|"state"}`: map `{ok, width, height, lamps:[{n, x, y, key}]}` in millimetres; effects `{ok, effects:[{type, colours, direction, lamps:[n]}], rest:{type, colours, direction}}`; state `{ok, colours:[rgb per lamp]}`.
- `lamps_set` takes `brightness`, `speed`, `smooth`, or `id` with `on` or `effects` and `rest`; `lamps_file {id, text}` imports; answers as `laptop_set`, without `status`.
  Lamp effect types (eleven): static, breathing, wave, rainbow, rainbow_wave, spiral_rainbow, meteor, ripple, sparkle, gradient, screen.

### Rulings

- Ruling: the toolkit's rule "leave its controls alone while it runs" is narrowed to the automatic parts and Apply - a hand-made switch or mode change is one write the toolkit simply shows, while presets and power-source rules would fight its own - if wrong, a control flips back once.
- Ruling: only the gaming interface (LENOVO_GAMEZONE_DATA) is supported; IdeaPad and ThinkBook's ITS modes and ThinkPad charge thresholds are listed in the parity checklist as not included - no such machine to serve - a later stage can add them.
- Ruling: the toolkit's range offsets, CPU undervolting and GPU overclocking are left out - Pathweft keeps to the ranges the firmware lists - someone who relies on them keeps the toolkit.
- Ruling: choosing a preset in Settings, Laptop writes it at once when the laptop is in Custom mode and Keep my preset applied is on - that is what the switch beside it says - Quick controls and MCP, where the switch is not in sight, ask to apply or only select.
- Ruling: what is read back after Apply must equal what was sent - the firmware lists its own steps and Pathweft sends only those - a laptop that rounds would show "except" at every Apply; this has run on the fake only.
- Ruling: Windows power plans are not switched, only the power mode overlay - the toolkit's default mapping does the same.

- Ruling: the dynamic lighting devices are driven by the HID LampArray reports from the hardware service, not by Windows' LampArray class as in the toolkit - that class sets lights in the background only for apps with a package identity, which the toolkit's separate package exists for - a device that Windows holds on to would refuse, and the page says so.
- Ruling: the Lights page is for any PC and any such device, not only Lenovo laptops - the standard is the same and the toolkit's fixed drawings are replaced by the positions the device reports - the toolkit's own LampArray files name lamps by number and are read for the laptop's keyboard only.
- Ruling: the toolkit multiplies the stronger colours' brightness value (50) where a share (50%) is meant, and swaps green and blue for the additional lights of its screen effect - Pathweft uses the share and the right order - colours differ slightly from the toolkit's.
- Ruling: a light device's settings are kept by vendor, product and a number for equal ones, without its serial number - serial numbers stay out of Pathweft's files - with two equal devices, unplugging the first gives its settings to the second until it is back.
- Ruling: writing keyboard effects is refused while Lenovo Vantage, Legion Zone or Legion Space runs, as in the toolkit, and Screen colours waits also for the toolkit itself - two programs would send pictures to one keyboard.

### Review Focus

- The Keyboard lights window is open while the profile is changed with the keyboard's own key: the drawing and the list follow within 2 seconds, and an edit started on the old profile is refused instead of written into the new one.
- Screen colours with a game in exclusive full screen, a protected video, HDR, or the display turned off: black or the last colours, no error loop, no processor load worth naming.
- A light device is unplugged in the middle of a write, or the PC sleeps: no error loop, it goes on afterwards.
- The adapter is unplugged while a preset is being applied: the rule's battery mode wins, no half-applied preset is reported as applied.
- A firmware call hangs or fails: the pipe and the cooler control keep working, the row shows the error.
- The toolkit starts while Keep my preset applied is on: the automatic parts stop within 10 seconds and say so.
- The saved presets file is damaged or empty: defaults, the damaged file kept beside it, nothing written to the firmware.
- The laptop fans follow the cooler and a preset is applied: the live fan table stays the cooler's.

## Parity checklist

Draft, ticked as the stages land; the feature audit under issue 62 replaces it (see Completion rule). Nothing here has been confirmed on real
firmware yet beyond reads. Compared with the toolkit's Features, Controllers and Automation at ab16eb1b.

| Toolkit | Pathweft |
| --- | --- |
| Fan speeds; fans with the cooler | THERM-23 (1.1.230), THERM-24 (1.1.232) |
| Power modes, Custom presets, their import, battery rule | LN-02, LN-03 (1.1.259) |
| Mode on AC and battery (its most used automation) | LN-04 (1.1.259) |
| Windows power mode mapping | LN-04 (1.1.259); switching power plans: not included |
| Battery, USB, boot, locks, overdrive, hybrid graphics, logo, ports and power button light | LN-05 (1.1.259); flip to start through UEFI variables and ThinkPad charge thresholds: not included |
| White, four-zone and per-key keyboards | LN-06 (1.1.259); per-key effects, screen colours, four-zone presets and Dynamic Lighting devices: LN-12, LN-14 to LN-17 (1.1.264), checked with fakes only |
| Refresh rate, turn off displays | LN-07 (1.1.259); dynamic refresh rate, HDR, resolution and scaling: Windows' own settings |
| Quick actions | LN-09 tiles (1.1.259) |
| Fn lock released while Ctrl, Shift or Alt is held | LN-13 (1.1.261) |
| Other automation, game detection | LN3 (1.1.263, AUTOMATION.md), checked with fakes only; macros: S238 |
| Driver and BIOS updates | LN4, S237 |
| GPU overclock, CPU undervolt, range offsets, boot logo | not included |
| IdeaPad, YOGA and ThinkBook modes (ITS) | not included |
